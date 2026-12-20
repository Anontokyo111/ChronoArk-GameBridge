using System;
using System.Collections.Generic;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        // Reuse the observer's full pass (including prices and sealed artwork).
        // Never reconstruct a buyable row from a partial or compacted shelf.
        internal static StoreStateDto ReadCheckoutShelf(BuyWindow window, out List<ItemBase> shelf)
        {
            var detail = ReadStore(window, 0, out shelf);
            return detail.subMode == "buy" && ShelfMatches(detail, shelf) ? detail : null;
        }
    }

    internal sealed partial class WorldActionExecutor
    {
        // ==================== Low-Level Native Store Primitives Seam ====================

        internal sealed class StoreItemSnapshot
        {
            internal int optionIndex;
            internal string itemKey;
            internal string dlcTicketKind; // null for normal items; "swim" or "casino" for DLC tickets only
            internal int unitPrice;
            internal int stackCount;
            internal bool soldOut;
            internal bool inventoryFull;
            internal object nativeBuyWindow;
            internal object nativeItemButton;
            internal object nativeItemRef;
        }

        internal sealed class StoreDeliverySnapshot
        {
            internal int gold;
            internal int targetStock;
            internal int matchingKeyTotalStack;
            internal bool targetSoldOut;
            internal bool targetStillActiveInSellList;
            internal int deskItemCount;
            internal bool swimDlcTicketAcquired;
            internal bool casinoDlcTicketAcquired;
        }

        /// <summary>
        /// Strictly low-level native store primitives. Implementations MUST NOT perform purchase
        /// outcome verification; production WorldActionExecutor owns delivery/gold/consumption verification.
        /// </summary>
        internal interface INativeStorePrimitives
        {
            bool IsStoreBuyActive();
            int GetActiveStoreItemCount();
            bool TryReadStoreItem(int optionIndex, out StoreItemSnapshot item, out string error);
            bool TryReadGold(out int gold, out string error);
            bool TryReadDeliverySnapshot(StoreItemSnapshot target, out StoreDeliverySnapshot snap, out string error);
            void InvokeNativeStoreBuyRaw(StoreItemSnapshot target);
        }

        // BuyWindow.InventoryCheck stages a single unit on a scratch inventory.
        // Occupied desks are rejected separately. Scratch inventories do not
        // apply the party's currency / reward branches of AddNewItem.
        internal static bool StoreInventoryFull(List<ItemBase> slots, ItemBase item)
        {
            if (!item.GetisEquip && item.OutInventory) return false;
            return item.itemkey == GDEItemKeys.Item_Active_LucysNecklace ||
                LacksBagSpace(slots, item.itemkey, 1);
        }

        private sealed class UnityNativeStorePrimitives : INativeStorePrimitives
        {
            internal static readonly UnityNativeStorePrimitives Instance = new UnityNativeStorePrimitives();

            private static BuyWindow ActiveShelf()
            {
                BuyWindow buyUi = WorldStateReader.ForegroundWindow<BuyWindow>(UIManager.NowActiveUI);
                return buyUi != null && !WorldStateReader.StoreIdentificationActive(buyUi) ? buyUi : null;
            }

            public bool IsStoreBuyActive() { return ActiveShelf() != null; }

            public int GetActiveStoreItemCount()
            {
                BuyWindow buyUi = ActiveShelf();
                if (buyUi == null) return 0;
                var buttons = CollectActiveSellButtons(buyUi);
                return buttons != null ? buttons.Count : -1;
            }

            public bool TryReadStoreItem(int optionIndex, out StoreItemSnapshot item, out string error)
            {
                item = null;
                error = null;
                BuyWindow buyUi = ActiveShelf();
                if (buyUi == null)
                {
                    error = "BuyWindow unavailable.";
                    return false;
                }
                List<ItemBase> shelf;
                var detail = WorldStateReader.ReadCheckoutShelf(buyUi, out shelf);
                var active = CollectActiveSellButtons(buyUi);
                if (detail == null || active == null || active.Count != shelf.Count ||
                    optionIndex < 0 || optionIndex >= active.Count)
                {
                    error = "Shelf incomplete or index unavailable.";
                    return false;
                }
                for (int i = 0; i < active.Count; i++)
                {
                    if (!ReferenceEquals(active[i].Item, shelf[i]))
                    {
                        error = "Shelf changed during observation.";
                        return false;
                    }
                }
                StoreItemButton btn = active[optionIndex];
                var bound = shelf[optionIndex];
                var quote = detail.items[optionIndex];
                bool full = StoreInventoryFull(WorldStateReader.PartySlots(), bound);
                if (!quote.price.HasValue || quote.soldOut != btn.SoldOut ||
                    !ReferenceEquals(btn.Item, bound) || !ReferenceEquals(buyUi, ActiveShelf())) return false;
                string dlcKind = null;
                if (string.Equals(bound.itemkey, GDEItemKeys.Item_Consume_DLC_Ticket_SwimDLC, StringComparison.Ordinal))
                {
                    dlcKind = "swim";
                }
                else if (string.Equals(bound.itemkey, GDEItemKeys.Item_Consume_DLC_Ticket_CasinoDLC, StringComparison.Ordinal))
                {
                    dlcKind = "casino";
                }
                item = new StoreItemSnapshot
                {
                    optionIndex = optionIndex,
                    itemKey = bound.itemkey,
                    dlcTicketKind = dlcKind,
                    unitPrice = quote.price.Value,
                    stackCount = bound.StackCount,
                    soldOut = btn.SoldOut,
                    inventoryFull = full,
                    nativeBuyWindow = buyUi,
                    nativeItemButton = btn,
                    nativeItemRef = bound
                };
                return true;
            }

            public bool TryReadGold(out int gold, out string error)
            {
                gold = 0;
                error = null;
                if (PlayData.TSavedata == null)
                {
                    error = "PlayData.TSavedata unavailable.";
                    return false;
                }
                gold = PlayData.Gold;
                return true;
            }

            public bool TryReadDeliverySnapshot(StoreItemSnapshot target, out StoreDeliverySnapshot snap, out string error)
            {
                snap = null;
                error = null;
                if (PlayData.TSavedata == null)
                {
                    error = "PlayData.TSavedata unavailable.";
                    return false;
                }
                TempSaveData ts = PlayData.TSavedata;
                int keyStack = 0;
                var visitedLists = new List<object>();

                CountMatchingItems(ts.Inventory, target, visitedLists, ref keyStack);
                if (PartyInventory.InvenM != null && PartyInventory.InvenM.InventoryItems != null)
                {
                    CountMatchingItems(PartyInventory.InvenM.InventoryItems, target, visitedLists, ref keyStack);
                }
                CountMatchingItems(ts.ActiveInventory, target, visitedLists, ref keyStack);
                CountMatchingItems(ts.Passive_Itembase, target, visitedLists, ref keyStack);

                BuyWindow buyUi = target.nativeBuyWindow as BuyWindow;
                StoreItemButton targetBtn = target.nativeItemButton as StoreItemButton;
                if (buyUi == null || !buyUi.isActiveAndEnabled || buyUi.SellItems == null || buyUi.DeskItems == null)
                {
                    error = "Original store window unavailable.";
                    return false;
                }
                // SellItems.Remove is synchronous even when Unity defers destruction of the button.
                bool stillActive = buyUi.SellItems.Exists(b => ReferenceEquals(b, targetBtn));
                if (stillActive && (targetBtn == null || !ReferenceEquals(targetBtn.Item, target.nativeItemRef)))
                {
                    error = "Shelf item binding changed.";
                    return false;
                }

                snap = new StoreDeliverySnapshot
                {
                    gold = PlayData.Gold,
                    targetStock = stillActive ? targetBtn.Item.StackCount : 0,
                    matchingKeyTotalStack = keyStack,
                    targetSoldOut = stillActive && targetBtn.SoldOut,
                    targetStillActiveInSellList = stillActive,
                    deskItemCount = buyUi.DeskItems.Count,
                    swimDlcTicketAcquired = ts.IsGetDLCTicket,
                    casinoDlcTicketAcquired = ts.IsGetDLCTicket_Casino
                };
                return true;
            }

            public void InvokeNativeStoreBuyRaw(StoreItemSnapshot target)
            {
                BuyWindow buyUi = target != null ? target.nativeBuyWindow as BuyWindow : null;
                StoreItemButton btn = target != null ? target.nativeItemButton as StoreItemButton : null;
                if (buyUi == null || btn == null || !ReferenceEquals(buyUi, ActiveShelf()) ||
                    !ReferenceEquals(btn.Item, target.nativeItemRef))
                {
                    throw new InvalidOperationException("Native BuyWindow or StoreItemButton handle is unavailable.");
                }
                buyUi.ToCashDesk(btn);
                if (buyUi.DeskItems.Count == 0) return; // InventoryCheck refused the selection.
                var staged = buyUi.DeskItems[0];
                if (buyUi.DeskItems.Count != 1 || staged == null || staged.Item == null ||
                    staged.Item.itemkey != target.itemKey || staged.Item.StackCount != 1 || staged.priceNum != target.unitPrice)
                    throw new InvalidOperationException("Staged purchase differs from the quoted unit.");
                buyUi.BuyButtonClick();
            }

            private static List<StoreItemButton> CollectActiveSellButtons(BuyWindow buyUi)
            {
                var active = new List<StoreItemButton>();
                if (buyUi == null) return null;
                StoreItemButton[] btns = buyUi.ItemList != null
                    ? buyUi.ItemList.GetComponentsInChildren<StoreItemButton>(false)
                    : buyUi.GetComponentsInChildren<StoreItemButton>(false);
                if (btns == null) return null;
                bool complete = WorldStateReader.ReadShelfRows(btns.Length, i =>
                {
                    var button = btns[i];
                    if (button == null) return false;
                    if (!button.gameObject.activeInHierarchy || button.CashDesk) return true;
                    if (button.Item == null) return false;
                    active.Add(button);
                    return true;
                });
                return complete ? active : null;
            }

            private static void CountMatchingItems(
                List<ItemBase> list,
                StoreItemSnapshot target,
                List<object> visitedLists,
                ref int keyStack)
            {
                if (list == null || target == null) return;
                for (int v = 0; v < visitedLists.Count; v++)
                {
                    if (ReferenceEquals(visitedLists[v], list)) return;
                }
                visitedLists.Add(list);
                for (int i = 0; i < list.Count; i++)
                {
                    ItemBase it = list[i];
                    if (it == null) continue;
                    if (!string.IsNullOrEmpty(target.itemKey) && string.Equals(it.itemkey, target.itemKey, StringComparison.Ordinal))
                    {
                        keyStack += it.StackCount;
                    }
                }
            }
        }
    }
}
