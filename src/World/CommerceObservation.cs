using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        // ToCashDesk calls SetInfo again on a one-unit clone. In particular, passive/active
        // prices can change after another purchase while the shelf button keeps its old price.
        internal static int StoreCheckoutPrice(BuyWindow window, ItemBase item)
        {
            int price = -1;
            foreach (var sale in window.SaleList)
            {
                if (sale.ItemKey == item.itemkey) { price = sale.Price; break; }
            }
            if (price == -1) price = item.Price();
            var run = PlayData.TSavedata;
            var rule = run.SpRule;
            if (!string.IsNullOrEmpty(PlayData.SpalcialRule) && rule != null && rule.OpenSpecialStore)
            {
                var special = UnityEngine.Object.FindObjectOfType<SpecialStore>();
                if (special != null && special.SpecialRuleStore)
                {
                    int overridePrice = rule.StoreItemPrice(item);
                    if (overridePrice != -1) price = overridePrice;
                }
            }
            return ApplyStorePercentages(price, rule == null ? 0 : rule.RuleChange.StorePricePer,
                run.bMist == null ? 0 : run.bMist.RuleChange.StorePricePer);
        }

        internal static int ApplyStorePercentages(int price, int rulePercent, int mistPercent)
        {
            if (rulePercent != 0) price += (int)Misc.PerToNum(price, rulePercent);
            if (mistPercent != 0) price += (int)Misc.PerToNum(price, mistPercent);
            return price;
        }

        private static StoreStateDto ReadStore(BuyWindow buyUi, StoreUIMain storeUi, int gold)
        {
            var dto = new StoreStateDto
            {
                gold = gold,
                subMode = buyUi != null ? "buy" : "menu"
            };
            if (buyUi != null)
            {
                try
                {
                    StoreIdentifyUI identify = buyUi.Identify;
                    if (identify != null && identify.isActiveAndEnabled)
                    {
                        dto.subMode = "identify";
                        dto.identification = new StoreIdentificationDto
                        {
                            priceText = identify.Gold != null && identify.Gold.isActiveAndEnabled
                                ? Clean(identify.Gold.text) : null,
                            stagedItem = identify.InventoryItems != null && identify.InventoryItems.Count > 0
                                ? ReadItem(identify.InventoryItems[0], "store_identify", 0, PlayData.TSavedata) : null
                        };
                        return dto;
                    }
                    StoreItemButton[] btns = buyUi.ItemList != null
                        ? buyUi.ItemList.GetComponentsInChildren<StoreItemButton>(false)
                        : buyUi.GetComponentsInChildren<StoreItemButton>(false);
                    var shelfSprites = new List<Sprite>();
                    int idx = 0;
                    for (int i = 0; i < btns.Length; i++)
                    {
                        StoreItemButton btn = btns[i];
                        if (btn == null || !btn.gameObject.activeInHierarchy || btn.CashDesk) continue;
                        if (btn.Item == null) continue;
                        WorldItemDto itemDto = ReadItem(btn.Item, "store", idx, PlayData.TSavedata);
                        if (itemDto != null)
                        {
                            itemDto.price = StoreCheckoutPrice(buyUi, btn.Item);
                            itemDto.soldOut = btn.SoldOut;
                            if (!itemDto.identified)
                                itemDto.shelfAppearance = ReadVisibleArtwork(btn.Icon, shelfSprites);
                            dto.items.Add(itemDto);
                            idx++;
                        }
                    }
                }
                catch (Exception) { }
            }
            return dto;
        }

        internal static int? ReadVisibleArtwork(Image image, List<Sprite> sprites)
        {
            Sprite sprite = ReadVisibleSprite(image);
            if (sprite == null) return null;

            // Group the currently displayed artwork without exporting asset identifiers.
            int index = sprites.FindIndex(other =>
                other == sprite || (other.texture == sprite.texture && other.rect == sprite.rect));
            if (index >= 0) return index + 1;
            sprites.Add(sprite);
            return sprites.Count;
        }

        private static Sprite ReadVisibleSprite(Image image)
        {
            return image != null && image.isActiveAndEnabled && image.color.a > 0f &&
                !image.canvasRenderer.cull && image.canvasRenderer.GetInheritedAlpha() > 0f
                ? image.overrideSprite : null;
        }

        private static RewardStateDto ReadRewardDetail(RewardInven ui)
        {
            var dto = new RewardStateDto
            {
                cancelConfirmOpen = ui.CancelWindow != null && ui.CancelWindow.activeInHierarchy
            };
            if (ui.MyInven != null && ui.MyInven.InventoryItems != null)
            {
                ReadItemList(ui.MyInven.InventoryItems, dto.items, "reward");
            }
            dto.itemCount = dto.items.Count;
            return dto;
        }

        private static void PopulateStoreActions(WorldSnapshotDto snap)
        {
            if (snap.storeDetail == null) return;
            BuyWindow buyUi = FindActive<BuyWindow>();
            if (snap.storeDetail.subMode == "menu")
            {
                snap.availableWorldActions.Add(MakeAction("store_open_buy", "Open Buy List", "Open shop purchase window"));
            }
            else if (snap.storeDetail.subMode == "buy")
            {
                bool deskOccupied = buyUi != null && (buyUi.DeskItems == null || buyUi.DeskItems.Count != 0);
                for (int i = 0; i < snap.storeDetail.items.Count; i++)
                {
                    var item = snap.storeDetail.items[i];
                    bool canAfford = item.price.HasValue && item.price.Value >= 0 && item.price.Value <= snap.storeDetail.gold;
                    snap.availableWorldActions.Add(MakeAction(
                        "store_buy_item",
                        "Buy " + (item.name ?? ("Item " + item.index)) + (item.price.HasValue ? (" (" + item.price.Value + "G)") : ""),
                        item.description ?? "Purchase item",
                        new Dictionary<string, object> { { "optionIndex", item.index } },
                        !deskOccupied && !item.soldOut && canAfford,
                        item.soldOut ? "SOLD_OUT" : deskOccupied ? "STORE_DESK_NOT_EMPTY" : (!canAfford ? "INSUFFICIENT_GOLD" : null)));
                }
            }
            if (HasStoreTabs(buyUi))
            {
                if (snap.storeDetail.subMode == "buy")
                    snap.availableWorldActions.Add(MakeAction("store_show_identify", "Show Identify Tab", "View the identification quote and slot"));
                else if (snap.storeDetail.subMode == "identify")
                    snap.availableWorldActions.Add(MakeAction("store_show_shelf", "Show Store Shelf", "Return to the purchase list"));
            }
            snap.availableWorldActions.Add(MakeAction("store_close", "Leave Store", "Close store UI"));
        }

        internal static bool HasStoreTabs(BuyWindow buyUi)
        {
            return buyUi != null && buyUi.Identify != null && buyUi.Windows != null && buyUi.Windows.Count > 1 &&
                buyUi.Windows[0] != null && buyUi.Windows[1] == buyUi.Identify.gameObject &&
                buyUi.Titles != null && buyUi.Titles.Count > 1 && buyUi.Titles[0] != null &&
                buyUi.Titles[0].gameObject.activeInHierarchy && buyUi.Titles[1] != null &&
                buyUi.Titles[1].gameObject.activeInHierarchy && buyUi.SelectEffect != null;
        }

        internal static bool CreditOnly(RewardStateDto detail)
        {
            return detail != null && detail.itemCount == 1 && detail.items != null && detail.items.Count == 1 &&
                detail.items[0] != null && detail.items[0].key == GameDataEditor.GDEItemKeys.Item_Misc_TimeMoney &&
                detail.items[0].stackCount > 0;
        }

        private static readonly System.Reflection.FieldInfo rewardOn = typeof(RewardInven).GetField("On",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        internal static bool CreditConfirmReady(RewardInven ui)
        {
            // RewardInven.InputKeyAction gates ToInventory() behind On. The reward is
            // on the separate NonUICheck stack, independent of NowActiveUI.
            if (ui == null || ui.Destoryed || !ui.isActiveAndEnabled || !ui.NonUICheck || !ui.GetThisActive_NonUI ||
                rewardOn == null || rewardOn.FieldType != typeof(bool) || !(bool)rewardOn.GetValue(ui) ||
                ui.CancelWindow != null && ui.CancelWindow.activeInHierarchy ||
                ui.Buttons == null || ui.Buttons.Count == 0 || ui.Buttons[0] == null ||
                !ReferenceEquals(WorldActionExecutor.SingleActiveReward(), ui)) return false;
            var button = ui.Buttons[0].GetComponent<Button>();
            if (button == null || !button.isActiveAndEnabled || !button.IsInteractable()) return false;
            var clicks = button.onClick;
            return clicks != null && clicks.GetPersistentEventCount() == 2 &&
                clicks.GetPersistentTarget(0) == ui.MyInven && clicks.GetPersistentMethodName(0) == "ToInventory" &&
                clicks.GetPersistentTarget(1) == ui && clicks.GetPersistentMethodName(1) == "LayoutUpdate_void";
        }

        internal static void PublishCreditConfirmation(WorldSnapshotDto snap, bool ready)
        {
            snap.rewardDetail.confirmOnly = true;
            if (!ready || snap.rewardDetail.cancelConfirmOpen || !CreditOnly(snap.rewardDetail))
            {
                snap.decisionReadiness = "TRANSITIONING";
                return;
            }
            snap.availableWorldActions.Add(MakeAction("reward_claim_all", "确定",
                "确认领取 " + snap.rewardDetail.items[0].stackCount + " 信用点"));
        }

        // UI2_RewardInven/RewardCancel has two distinct native click sequences.
        // Never guess from child order or localized labels.
        internal static Button RewardCancelButton(RewardInven ui, bool abandon)
        {
            if (ui == null || ui.CancelWindow == null || !ui.CancelWindow.activeInHierarchy ||
                !ui.GetThisActive_NonUI || !ReferenceEquals(WorldActionExecutor.SingleActiveReward(), ui)) return null;
            Button match = null;
            foreach (var button in ui.CancelWindow.GetComponentsInChildren<Button>())
            {
                if (!button.isActiveAndEnabled || !button.IsInteractable()) continue;
                var click = button.onClick;
                if (click.GetPersistentEventCount() != (abandon ? 2 : 1) ||
                    click.GetPersistentTarget(0) != ui ||
                    click.GetPersistentMethodName(0) != (abandon ? "SelfDestroy" : "Delete") ||
                    abandon && (click.GetPersistentTarget(1) != ui ||
                        click.GetPersistentMethodName(1) != "LayoutUpdate_void")) continue;
                if (match != null) return null;
                match = button;
            }
            return match;
        }

        internal static void PublishRewardCancel(WorldSnapshotDto snap, bool back, bool abandon)
        {
            if (back)
                snap.availableWorldActions.Add(MakeAction("world_cancel_ui", "Return to Rewards",
                    "Keep the remaining rewards available"));
            if (abandon && snap.rewardDetail.itemCount > 0)
                snap.availableWorldActions.Add(MakeAction("reward_close", "Abandon Remaining Rewards",
                    "Permanently forfeit all remaining rewards",
                    new Dictionary<string, object> { { "mode", WorldActionExecutor.AbandonRewards } }));
            if (snap.availableWorldActions.Count == 0) snap.decisionReadiness = "TRANSITIONING";
        }

        private static void PopulateRewardActions(WorldSnapshotDto snap)
        {
            if (snap.rewardDetail != null && snap.rewardDetail.itemCount > 0)
            {
                snap.availableWorldActions.Add(MakeAction("reward_claim_all", "Claim All Rewards", "Claim rewards that fit in the inventory"));
                if (snap.inventoryFreeSlots == 0)
                {
                    foreach (var item in snap.inventory)
                        snap.availableWorldActions.Add(MakeAction("discard_inventory_item",
                            "Discard " + (item.name ?? item.key), "Free this inventory slot",
                            new Dictionary<string, object> { { "itemIndex", item.index } }));
                }
                for (int i = 0; i < snap.rewardDetail.items.Count; i++)
                {
                    var item = snap.rewardDetail.items[i];
                    snap.availableWorldActions.Add(MakeAction(
                        "reward_claim_item",
                        "Take " + (item.name ?? ("Reward " + item.index)),
                        "Take single reward item",
                        new Dictionary<string, object> { { "itemIndex", item.index } }));
                }
            }
            snap.availableWorldActions.Add(MakeAction("reward_close", "Close Reward",
                snap.rewardDetail != null && snap.rewardDetail.itemCount > 0
                    ? "Open the confirmation for unclaimed rewards" : "Close reward screen"));
        }
    }
}
