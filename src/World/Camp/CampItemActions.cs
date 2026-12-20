using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using GameDataEditor;
using Result = ChronoArkGameBridge.WorldActionExecutor.WorldTriggerResult;

namespace ChronoArkGameBridge
{
    internal sealed class CampItemsDto
    {
        public string modalSessionId;
        public List<CampItemTargetDto> targets = new List<CampItemTargetDto>();
    }

    internal sealed class CampItemTargetDto
    {
        public string modalOptionId, name;
        public int itemIndex, stackCount;
    }

    internal static class CampItemActions
    {
        internal const string Select = "camp_item_select";
        private static readonly ConditionalWeakTable<object, string> ids = new ConditionalWeakTable<object, string>();
        private static string Id(object instance) { return ids.GetValue(instance, _ => Guid.NewGuid().ToString("N")); }

        private static string RoastResult(string key)
        {
            if (key == GDEItemKeys.Item_Equip_SweetPotato) return GDEItemKeys.Item_Equip_SweetPotato_0;
            if (key == GDEItemKeys.Item_Equip_SweetPotato_0) return GDEItemKeys.Item_Equip_SweetPotato_1;
            return null;
        }

        private static bool Ready(UI_Camp ui, TempSaveData run)
        {
            return ui != null && !ui.Destoryed && ui.isActiveAndEnabled && ui.Main != null &&
                ui.Inven != null && ui.Inven.InventoryItems != null && run != null && run.Inventory != null &&
                ui.Inven.InventoryItems.Count == run.Inventory.Count && ReferenceEquals(UIManager.NowActiveUI, ui) &&
                BattleSystem.instance == null && FieldSystem.instance != null && !FieldSystem.instance.BattleStartFlag;
        }

        private static IEnumerable<ScrollItemSlots.Target> Options(UI_Camp ui, TempSaveData run)
        {
            foreach (var slot in ScrollItemSlots.Targets(ui, ui.Inven, null, run, null))
            {
                var item = slot.control.Item;
                var key = item.itemkey;
                // The fire displays a shallow copy. UI_Camp.Delete refreshes the party
                // manager before ItemUse resolves item.MyManager for the native debit.
                var party = PartyInventory.InvenM;
                if (item.StackCount <= 0 || party == null || party.Nomanager ||
                    !ReferenceEquals(party.InventoryItems, run.Inventory) ||
                    (!ReferenceEquals(item.MyManager, ui.Inven) && !ReferenceEquals(item.MyManager, party)) ||
                    run.Inventory.Count(x => ReferenceEquals(x, item)) != 1) continue;
                if (item is Item_Scroll || key == GDEItemKeys.Item_Consume_Bread ||
                    key == GDEItemKeys.Item_Consume_GoldenBread || key == GDEItemKeys.Item_Consume_Herb ||
                    key == GDEItemKeys.Item_Consume_GoldenApple || key == GDEItemKeys.Item_Misc_Item_Skill ||
                    (item is Item_Equip && RoastResult(key) != null &&
                     slot.publicItem.equipLocked == false && ui.Main.MainCampScript != null &&
                     ui.Main.MainCampScript.Save != null && !ui.Main.MainCampScript.SweetPotato))
                    yield return slot;
            }
        }

        internal static void Publish(WorldSnapshotDto snapshot, UI_Camp ui)
        {
            var run = PlayData.TSavedata;
            if (!Ready(ui, run)) return;
            var view = snapshot.campItems = new CampItemsDto { modalSessionId = Id(ui) };
            foreach (var slot in Options(ui, run))
            {
                var target = new CampItemTargetDto { modalOptionId = Id(slot.control.Item), itemIndex = slot.index,
                    name = slot.publicItem.name, stackCount = slot.publicItem.stackCount };
                view.targets.Add(target);
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction(Select, "Use at camp: " + target.name,
                    "Consume one item immediately at this fire.", new Dictionary<string, object> {
                        { "modalSessionId", view.modalSessionId }, { "modalOptionId", target.modalOptionId },
                        { "itemIndex", slot.index } }));
            }
        }

        internal static bool Offered(CampItemsDto view, CommandPayload p)
        {
            return view != null && p != null && !string.IsNullOrEmpty(p.modalSessionId) &&
                view.modalSessionId == p.modalSessionId && !string.IsNullOrEmpty(p.modalOptionId) &&
                p.itemIndex >= 0 && view.targets.Any(t => t.modalOptionId == p.modalOptionId &&
                    t.itemIndex == p.itemIndex && t.stackCount > 0);
        }

        internal sealed class UseProbe
        {
            private readonly TempSaveData run;
            private readonly List<ItemBase> inventory;
            private readonly List<string> useKeys;
            private readonly ItemBase item;
            private readonly int index, count, used;
            private readonly string key, upgrade;
            private readonly CampSave fire;
            private readonly ItemEnchant enchant;
            private readonly EquipCurse curse;
            private int rewardId;
            private Item_Equip output;

            internal bool Roasting { get { return upgrade != null; } }

            internal UseProbe(TempSaveData run, int index, CampSave camp)
            {
                this.run = run;
                this.index = index;
                inventory = run.Inventory;
                item = inventory[index];
                key = item.itemkey;
                count = item.StackCount;
                useKeys = run.UseItemKeys;
                used = useKeys.Count;
                upgrade = RoastResult(key);
                var equip = item as Item_Equip;
                if (Roasting && equip != null && camp != null && !camp.SweetPotato)
                {
                    fire = camp;
                    enchant = equip.Enchant;
                    curse = equip.Curse;
                }
            }

            // Reward(ItemBase) creates a one-item inventory synchronously, before
            // CampButton reopens the fire. Bind the actual result before the next frame.
            internal void BindReward(int previousId, int openedId, List<ItemBase> items)
            {
                if (!Roasting || openedId == 0 || openedId == previousId || items == null || items.Count != 1) return;
                var equip = items[0] as Item_Equip;
                if (equip == null || ReferenceEquals(item, equip) || equip.itemkey != upgrade ||
                    equip.StackCount != 1 || !equip._Isidentify || !ReferenceEquals(enchant, equip.Enchant) ||
                    !ReferenceEquals(curse, equip.Curse)) return;
                rewardId = openedId;
                output = equip;
            }

            internal bool Observed(TempSaveData live, CampSave currentFire, WorldSnapshotDto latest,
                bool reopened, List<ItemBase> rewardItems)
            {
                if (!ReferenceEquals(run, live) || !ReferenceEquals(inventory, live.Inventory) ||
                    !ReferenceEquals(useKeys, live.UseItemKeys) || useKeys.Count != used + 1 || useKeys[used] != key ||
                    !WorldActionExecutor.MapInventoryItemConsumed(inventory, index, item, count)) return false;
                if (!Roasting) return reopened;
                if (fire == null || !ReferenceEquals(fire, currentFire) || !fire.SweetPotato) return false;
                if (latest.sceneMode != "reward") return reopened;
                var detail = latest.rewardDetail;
                return output != null && latest.endgameInputInstance == rewardId &&
                    rewardItems != null && rewardItems.Count == 1 && ReferenceEquals(output, rewardItems[0]) &&
                    detail != null && detail.itemCount == 1 && detail.items != null && detail.items.Count == 1 &&
                    detail.items[0] != null && detail.items[0].key == upgrade && detail.items[0].stackCount == 1;
            }
        }

        internal static Result Execute(WorldSnapshotDto before, CommandPayload p, string hash)
        {
            var ui = WorldStateReader.ResolveActivePopupRoot() as UI_Camp;
            var run = PlayData.TSavedata;
            if (!WorldStateReader.IsPopupSnapshot(before, "UI_Camp") || !WorldStateReader.IsValidStateHash(hash) ||
                before.stateHash != hash || !Offered(before.campItems, p) || !Ready(ui, run) || Id(ui) != p.modalSessionId ||
                run.UseItemKeys == null || (ItemObject.itemBeingDragged != null && ItemObject.itemBeingDragged.DragItemData != null))
                return Result.Reject(409, "CAMP_ITEM_STALE", "Read the current fire panel.", before);
            var slot = Options(ui, run).FirstOrDefault(t => t.index == p.itemIndex && Id(t.control.Item) == p.modalOptionId);
            if (slot == null || !before.campItems.targets.Any(t => t.modalOptionId == p.modalOptionId &&
                t.stackCount == slot.control.Item.StackCount))
                return Result.Reject(409, "CAMP_ITEM_STALE", "The camp item changed.", before);
            var owner = ui.Main;
            var camp = owner.MainCampScript;
            var probe = new UseProbe(run, slot.index, camp != null ? camp.Save : null);
            var prior = probe.Roasting ? WorldStateReader.FindActive<RewardInven>() : null;
            int priorId = prior != null ? prior.GetInstanceID() : 0;
            RewardInven reward = null;
            try
            {
                ui.ItemUse(slot.control);
                if (probe.Roasting)
                {
                    reward = WorldStateReader.FindActive<RewardInven>();
                    if (reward != null && reward.MyInven != null)
                        probe.BindReward(priorId, reward.GetInstanceID(), reward.MyInven.InventoryItems);
                }
            }
            catch (Exception e)
            {
                return Result.OutcomeUnknown(500, "CAMP_ITEM_UNVERIFIED", "Camp use raised " + e.GetType().Name, before);
            }
            var facts = new List<string> { "camp_item_consumed:1" };
            return WorldActionExecutor.VerifyTransition(before, "UI_Camp.ItemUse", "CAMP_ITEM_CONSUMED",
                "CAMP_ITEM_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (latest.sessionId != before.sessionId || !ReferenceEquals(run, PlayData.TSavedata)) return false;
                    var next = latest.sceneMode == "reward" ? null : WorldStateReader.ResolveActivePopupRoot() as UI_Camp;
                    bool reopened = Ready(next, run) && latest.campItems != null && latest.campItems.modalSessionId == Id(next) &&
                        WorldActionExecutor.IsCampItemPanelObserved(latest, owner, ui, next, next.Main);
                    var fire = probe.Roasting && owner != null && camp != null && ReferenceEquals(owner.MainCampScript, camp)
                        ? camp.Save : null;
                    var items = reward != null && reward.MyInven != null ? reward.MyInven.InventoryItems : null;
                    if (!probe.Observed(PlayData.TSavedata, fire, latest, reopened, items)) return false;
                    if (probe.Roasting) facts.Add("camp_sweet_potato_roasted");
                    facts.Add(reopened ? "camp_panel_reopened" : "camp_upgrade_reward_opened");
                    return true;
                }, facts);
        }
    }
}
