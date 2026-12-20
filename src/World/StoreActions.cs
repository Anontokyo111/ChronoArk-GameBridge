using System;
using System.Collections.Generic;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        private WorldTriggerResult ExecStoreOpenBuy(WorldSnapshotDto before)
        {
            StoreUIMain ui = WorldStateReader.ForegroundWindow<StoreUIMain>(UIManager.NowActiveUI);
            if (ui == null) return WorldTriggerResult.Reject(409, "STORE_NOT_ACTIVE", "StoreUIMain is not active.", before);
            ui.BuyBtn();
            return VerifyTransition(before, "StoreUIMain.BuyBtn", "STORE_BUY_OPENED", "STORE_OPEN_BUY_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                latest => latest.sceneMode == "store" && latest.storeDetail != null && latest.storeDetail.subMode == "buy",
                new List<string> { "ui_opened:BuyWindow" });
        }

        private WorldTriggerResult ExecStoreShowTab(WorldSnapshotDto before, bool identify)
        {
            BuyWindow buyUi = WorldStateReader.ForegroundWindow<BuyWindow>(UIManager.NowActiveUI);
            string from = identify ? "buy" : "identify";
            string to = identify ? "identify" : "buy";
            if (before.sceneMode != "store" || before.storeDetail == null || before.storeDetail.subMode != from ||
                !WorldStateReader.HasStoreTabs(buyUi))
                return WorldTriggerResult.Reject(409, "STORE_TAB_NOT_AVAILABLE", "Expected an active store tab switch.", before);
            buyUi.Click(identify ? 1 : 0);
            return VerifyTransition(before, "BuyWindow.Click(" + (identify ? 1 : 0) + ")",
                "STORE_TAB_CHANGED", "STORE_TAB_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                latest => latest.sceneMode == "store" && latest.storeDetail != null && latest.storeDetail.subMode == to &&
                    ReferenceEquals(WorldStateReader.ForegroundWindow<BuyWindow>(UIManager.NowActiveUI), buyUi),
                new List<string> { "store_tab:" + to });
        }

        private static bool CompleteStoreShelf(StoreStateDto detail)
        {
            if (detail == null || detail.subMode != "buy" || detail.items == null || detail.items.Count == 0)
                return false;
            return WorldStateReader.ReadShelfRows(detail.items.Count, i =>
            {
                var row = detail.items[i];
                return row != null && row.index == i && row.price.HasValue && row.price.Value >= 0 &&
                    row.stackCount > 0 && (!row.identified || !string.IsNullOrEmpty(row.key));
            });
        }

        private bool TryBindStoreItem(StoreStateDto detail, int index, out StoreItemSnapshot item)
        {
            item = null;
            try
            {
                string error;
                if (storePrimitives.GetActiveStoreItemCount() != detail.items.Count ||
                    !storePrimitives.TryReadStoreItem(index, out item, out error) || item == null) return false;
                var row = detail.items[index];
                return item.optionIndex == index && item.nativeBuyWindow != null && item.nativeItemButton != null &&
                    item.nativeItemRef != null && item.unitPrice == row.price && item.soldOut == row.soldOut &&
                    item.stackCount == row.stackCount && (row.key == null || row.key == item.itemKey);
            }
            catch (Exception) { return false; } // Still strictly before ToCashDesk.
        }

        private WorldTriggerResult ExecStoreBuyItem(WorldSnapshotDto before, CommandPayload p)
        {
            if (before.sceneMode != "store" || !storePrimitives.IsStoreBuyActive())
            {
                return WorldTriggerResult.Reject(409, "BUY_WINDOW_NOT_ACTIVE", "BuyWindow is not active; call store_open_buy first.", before);
            }
            if (!p.optionIndex.HasValue)
            {
                return WorldTriggerResult.Reject(400, "MISSING_OPTION_INDEX", "payload.optionIndex is required.", before);
            }
            int index = p.optionIndex.Value;
            var detail = before.storeDetail;
            if (!CompleteStoreShelf(detail))
                return WorldTriggerResult.Reject(409, "STORE_SHELF_INCOMPLETE",
                    "The public purchase list is incomplete. Refresh the store.", before);
            if (index < 0 || index >= detail.items.Count)
            {
                return WorldTriggerResult.Reject(400, "INVALID_OPTION_INDEX", "Store item index out of range.", before);
            }

            StoreItemSnapshot target;
            if (!TryBindStoreItem(detail, index, out target))
            {
                return WorldTriggerResult.Reject(409, "STORE_ITEM_UNREADABLE",
                    "Failed to read store item at optionIndex=" + p.optionIndex.Value + ".", before);
            }
            if (target.soldOut)
            {
                return WorldTriggerResult.Reject(409, "SOLD_OUT", "Item is already sold out.", before);
            }

            int beforeGold;
            string goldErr;
            if (!storePrimitives.TryReadGold(out beforeGold, out goldErr))
            {
                return WorldTriggerResult.Reject(409, "GOLD_UNAVAILABLE",
                    "Failed to read authoritative gold before purchase: " + (goldErr ?? "unknown"), before);
            }
            const int expectedQuantity = 1; // One ToCashDesk click stages one unit.
            int expectedCost = target.unitPrice;
            if (expectedCost > beforeGold)
            {
                return WorldTriggerResult.Reject(409, "INSUFFICIENT_GOLD",
                    "Not enough gold (" + beforeGold + " < " + expectedCost + ").", before);
            }

            StoreDeliverySnapshot beforeDelivery;
            string beforeDelErr;
            if (!storePrimitives.TryReadDeliverySnapshot(target, out beforeDelivery, out beforeDelErr) || beforeDelivery == null)
            {
                return WorldTriggerResult.Reject(409, "STORE_DELIVERY_STATE_UNAVAILABLE",
                    "Failed to capture pre-purchase delivery baseline.", before);
            }

            if (beforeDelivery.deskItemCount != 0)
                return WorldTriggerResult.Reject(409, "STORE_DESK_NOT_EMPTY",
                    "The checkout already contains other selections.", before);
            if (!beforeDelivery.targetStillActiveInSellList || beforeDelivery.targetSoldOut ||
                target.stackCount <= 0 || beforeDelivery.targetStock != target.stackCount ||
                string.IsNullOrEmpty(target.itemKey) || expectedCost < 0)
                return WorldTriggerResult.Reject(409, "STORE_ITEM_UNREADABLE",
                    "Cannot verify the selected shelf item before purchase.", before);
            if (target.inventoryFull)
                return WorldTriggerResult.Reject(409, "INVENTORY_FULL",
                    "There is no room for one unit of the selected item.", before);

            // Baseline reads can outlive the original binding. Recheck the same
            // window, button and item even for indistinguishable sealed goods.
            StoreItemSnapshot current;
            if (!TryBindStoreItem(detail, index, out current) ||
                !ReferenceEquals(current.nativeBuyWindow, target.nativeBuyWindow) ||
                !ReferenceEquals(current.nativeItemButton, target.nativeItemButton) ||
                !ReferenceEquals(current.nativeItemRef, target.nativeItemRef) ||
                current.itemKey != target.itemKey || current.unitPrice != expectedCost ||
                current.stackCount != target.stackCount || current.soldOut || current.inventoryFull)
                return WorldTriggerResult.Reject(409, "STORE_ITEM_UNREADABLE",
                    "The selected shelf item or its quote changed before checkout.", before);

            try
            {
                storePrimitives.InvokeNativeStoreBuyRaw(target);
            }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, "STORE_BUY_EXCEPTION",
                    "Native BuyWindow purchase threw after possible side effect: " + ex.GetType().Name + ".",
                    before,
                    new CommandVerificationDto
                    {
                        accepted = true,
                        executed = true,
                        effectObserved = false,
                        evidenceType = "NONE_UNVERIFIED",
                        lifecyclePhase = "STORE_BUY_UNVERIFIED"
                    });
            }

            // The item key and key-based inventory totals are private evidence, even after buying a sealed item.
            string baseDetail = string.Format("store_buy={0}_cost={1}_quantity={2}",
                p.optionIndex.Value, expectedCost, expectedQuantity);

            // Synchronous action-specific delivery verification:
            // Returning from ToCashDesk + BuyButtonClick OR an unrelated world stateHash change MUST NEVER
            // be treated as purchase completion. Require positive delivery + store consumption + gold match!
            var initVerif = new CommandVerificationDto
            {
                accepted = true,
                executed = true,
                effectObserved = false,
                evidenceType = "NONE_UNVERIFIED",
                lifecyclePhase = "STORE_BUY_TRIGGERED"
            };
            return WorldTriggerResult.PendingEvaluation(before, baseDetail, (snap, isTimeout) =>
            {
                StoreDeliverySnapshot afterDelivery;
                string afterDelErr;
                if (!storePrimitives.TryReadDeliverySnapshot(target, out afterDelivery, out afterDelErr) || afterDelivery == null)
                {
                    if (isTimeout)
                    {
                        return CustomSettleDecision.Unknown(500, "STORE_BUY_DELIVERY_UNVERIFIED",
                            "Store purchase invoked, but post-purchase delivery state is unreadable.",
                            "STORE_BUY_UNVERIFIED", baseDetail);
                    }
                    return CustomSettleDecision.Continue();
                }

                int goldDelta = beforeDelivery.gold - afterDelivery.gold;
                int deliveredQuantity = afterDelivery.matchingKeyTotalStack - beforeDelivery.matchingKeyTotalStack;
                bool deliveredByDlcTicket =
                    (string.Equals(target.dlcTicketKind, "swim", StringComparison.Ordinal)
                        && afterDelivery.swimDlcTicketAcquired && !beforeDelivery.swimDlcTicketAcquired)
                    || (string.Equals(target.dlcTicketKind, "casino", StringComparison.Ordinal)
                        && afterDelivery.casinoDlcTicketAcquired && !beforeDelivery.casinoDlcTicketAcquired);
                bool itemDelivered = deliveredQuantity == expectedQuantity || (deliveredQuantity == 0 && deliveredByDlcTicket);
                bool storeConsumed = target.stackCount == expectedQuantity
                    ? !afterDelivery.targetStillActiveInSellList || (afterDelivery.targetSoldOut && afterDelivery.targetStock == 0)
                    : afterDelivery.targetStillActiveInSellList && !afterDelivery.targetSoldOut &&
                        afterDelivery.targetStock == target.stackCount - expectedQuantity;
                bool deskCleared = afterDelivery.deskItemCount == 0;
                bool goldMatches = goldDelta == expectedCost;

                if (itemDelivered && storeConsumed && deskCleared && goldMatches)
                {
                    string okDetail = string.Format("{0}_gold={1}->{2}_soldOut={3}",
                        baseDetail, beforeDelivery.gold, afterDelivery.gold,
                        afterDelivery.targetSoldOut ? "true" : "false");
                    return CustomSettleDecision.Succeeded(
                        CommandStatus.Succeeded,
                        "STORE_BUY_CONFIRMED",
                        "Store purchase verified (item delivered, store item consumed, gold deducted): " + okDetail,
                        okDetail,
                        null,
                        "STORE_BUY_DELIVERY");
                }

                // Native BuyWindow.BuyButtonClick() is synchronous; do NOT mistake unrelated snapshot drift for delivery.
                string failCode = (goldDelta != 0 || storeConsumed || afterDelivery.deskItemCount != beforeDelivery.deskItemCount)
                    ? "STORE_BUY_DELIVERY_UNVERIFIED"
                    : "STORE_BUY_NOT_DELIVERED";
                string diag = string.Format("itemDelivered={0}, storeConsumed={1}, deskCleared={2} (desk={3}), goldDelta={4} (expected={5})",
                    itemDelivered, storeConsumed, deskCleared, afterDelivery.deskItemCount,
                    goldDelta, expectedCost);
                return CustomSettleDecision.Unknown(
                    500,
                    failCode,
                    "Native store purchase returned without verified item delivery (" + diag + ").",
                    "STORE_BUY_UNVERIFIED",
                    baseDetail + " [" + diag + "]");
            }, initVerif);
        }

        private WorldTriggerResult ExecStoreClose(WorldSnapshotDto before)
        {
            BuyWindow buyUi = WorldStateReader.ForegroundWindow<BuyWindow>(UIManager.NowActiveUI);
            if (buyUi != null)
            {
                buyUi.Delete();
                return VerifyTransition(before, "BuyWindow.Delete", "STORE_BUY_CLOSED", "STORE_CLOSE_UNVERIFIED",
                    "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                    latest => !WindowActive(buyUi),
                    new List<string> { "ui_closed:BuyWindow" });
            }
            StoreUIMain storeUi = WorldStateReader.ForegroundWindow<StoreUIMain>(UIManager.NowActiveUI);
            if (storeUi != null)
            {
                storeUi.Delete();
                return VerifyTransition(before, "StoreUIMain.Delete", "STORE_CLOSED", "STORE_CLOSE_UNVERIFIED",
                    "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                    latest => !WindowActive(storeUi) && latest.sceneMode != "store",
                    new List<string> { "ui_closed:StoreUIMain" });
            }
            return WorldTriggerResult.Reject(409, "STORE_NOT_ACTIVE", "No store UI is active.", before);
        }
    }
}
