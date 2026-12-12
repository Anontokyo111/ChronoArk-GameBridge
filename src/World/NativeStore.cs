using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using GameDataEditor;

namespace ChronoArkGameBridge
{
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

        private sealed class UnityNativeStorePrimitives : INativeStorePrimitives
        {
            internal static readonly UnityNativeStorePrimitives Instance = new UnityNativeStorePrimitives();

            public bool IsStoreBuyActive()
            {
                BuyWindow buyUi = WorldStateReader.FindActive<BuyWindow>();
                return buyUi != null && (buyUi.Identify == null || !buyUi.Identify.isActiveAndEnabled);
            }

            public int GetActiveStoreItemCount()
            {
                BuyWindow buyUi = WorldStateReader.FindActive<BuyWindow>();
                if (buyUi == null) return 0;
                return CollectActiveSellButtons(buyUi).Count;
            }

            public bool TryReadStoreItem(int optionIndex, out StoreItemSnapshot item, out string error)
            {
                item = null;
                error = null;
                BuyWindow buyUi = WorldStateReader.FindActive<BuyWindow>();
                if (buyUi == null)
                {
                    error = "BuyWindow unavailable.";
                    return false;
                }
                List<StoreItemButton> active = CollectActiveSellButtons(buyUi);
                if (optionIndex < 0 || optionIndex >= active.Count)
                {
                    error = "optionIndex out of range.";
                    return false;
                }
                StoreItemButton btn = active[optionIndex];
                if (btn == null || btn.Item == null)
                {
                    error = "StoreItemButton or Item is null.";
                    return false;
                }
                string dlcKind = null;
                if (string.Equals(btn.Item.itemkey, GameDataEditor.GDEItemKeys.Item_Consume_DLC_Ticket_SwimDLC, StringComparison.Ordinal))
                {
                    dlcKind = "swim";
                }
                else if (string.Equals(btn.Item.itemkey, GameDataEditor.GDEItemKeys.Item_Consume_DLC_Ticket_CasinoDLC, StringComparison.Ordinal))
                {
                    dlcKind = "casino";
                }
                item = new StoreItemSnapshot
                {
                    optionIndex = optionIndex,
                    itemKey = btn.Item.itemkey,
                    dlcTicketKind = dlcKind,
                    unitPrice = WorldStateReader.StoreCheckoutPrice(buyUi, btn.Item),
                    stackCount = btn.Item.StackCount,
                    soldOut = btn.SoldOut,
                    nativeBuyWindow = buyUi,
                    nativeItemButton = btn,
                    nativeItemRef = btn.Item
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
                if (buyUi == null || btn == null)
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
                if (buyUi == null) return active;
                StoreItemButton[] btns = buyUi.ItemList != null
                    ? buyUi.ItemList.GetComponentsInChildren<StoreItemButton>(false)
                    : buyUi.GetComponentsInChildren<StoreItemButton>(false);
                if (btns == null) return active;
                for (int i = 0; i < btns.Length; i++)
                {
                    if (btns[i] != null && btns[i].gameObject.activeInHierarchy && !btns[i].CashDesk && btns[i].Item != null)
                    {
                        active.Add(btns[i]);
                    }
                }
                return active;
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
