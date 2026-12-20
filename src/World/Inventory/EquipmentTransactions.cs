using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        internal static bool CanEquipFromInventory(WorldSnapshotDto snap, FieldInput input)
        {
            // A window can own input before its pad layout is installed. Conversely,
            // direct CharEquipInven swaps never enter PadUse2's stale layout branch.
            return input != FieldInput.Blocked && snap.sceneMode != "reward" && snap.sceneMode != "event"
                && snap.activeUiType != typeof(RewardInven).Name && snap.activeUiType != typeof(RandomEventUI).Name;
        }

        internal WorldTriggerResult ExecEquipInventoryItem(WorldSnapshotDto before, CommandPayload p, FieldInput input)
        {
            // Even resolving the native inventory can call AllyWindow.EquipUpdate().
            if (!CanEquipFromInventory(before, input))
                return WorldTriggerResult.Reject(409, "PAD_INPUT_OWNER", "An item selector owns input.", before);

            // If a prior equip transaction could not prove full restoration or suffered post-compensation drift,
            // block subsequent equip writes until reconciliation/operator inspection clears it.
            CheckPostCompensationEquipDrift();
            if (!string.IsNullOrEmpty(equipReconciliationReason))
            {
                return WorldTriggerResult.Reject(409, "EQUIP_RECONCILIATION_REQUIRED",
                    "Equip writes are blocked pending reconciliation: " + equipReconciliationReason, before);
            }
            if (equipPrimitives.IsInBattle())
            {
                return WorldTriggerResult.Reject(409, "CANNOT_EQUIP_IN_BATTLE", "Cannot change equipment while in battle.", before);
            }
            if (!p.itemIndex.HasValue)
            {
                return WorldTriggerResult.Reject(400, "MISSING_ITEM_INDEX", "payload.itemIndex is required.", before);
            }

            int itemIndex = p.itemIndex.Value;
            if (!equipPrimitives.IsInventoryAvailable())
            {
                return WorldTriggerResult.Reject(409, "INVENTORY_UNAVAILABLE", "Party inventory manager is unavailable.", before);
            }
            int beforeInvCount = equipPrimitives.GetInventoryCount();
            if (itemIndex < 0 || itemIndex >= beforeInvCount)
            {
                return WorldTriggerResult.Reject(400, "INVALID_ITEM_INDEX", "Inventory item index out of range.", before);
            }

            object incomingItem = equipPrimitives.ReadInventorySlot(itemIndex);
            if (incomingItem == null)
            {
                return WorldTriggerResult.Reject(400, "EMPTY_INVENTORY_SLOT", "Selected inventory slot is empty.", before);
            }
            if (!equipPrimitives.IsEquipItem(incomingItem))
            {
                return WorldTriggerResult.Reject(400, "NOT_EQUIP_ITEM", "Selected item is not equipment.", before);
            }

            // P1 Fail-Closed lock check on source item: getter exception MUST reject 409 EQUIP_LOCK_STATE_UNKNOWN.
            bool srcLocked;
            string srcLockErr;
            if (!equipPrimitives.TryReadUnchangeable(incomingItem, out srcLocked, out srcLockErr))
            {
                return WorldTriggerResult.Reject(409, "EQUIP_LOCK_STATE_UNKNOWN",
                    "Could not verify lock state (UnChangeable) of source equipment: " + (srcLockErr ?? "unknown"), before);
            }
            if (srcLocked)
            {
                return WorldTriggerResult.Reject(409, "ITEM_UNCHANGEABLE", "Selected equipment item is locked/unchangeable.", before);
            }

            int charIdx = p.charIndex.HasValue ? p.charIndex.Value : 0;
            if (!equipPrimitives.IsCharacterValid(charIdx))
            {
                return WorldTriggerResult.Reject(400, "INVALID_CHAR_INDEX", "Party member index out of range.", before);
            }
            if (!equipPrimitives.IsEquipListAvailable(charIdx))
            {
                return WorldTriggerResult.Reject(409, "EQUIP_LIST_UNAVAILABLE", "Character equip list is unavailable.", before);
            }

            int beforeEquipCount = equipPrimitives.GetEquipSlotCount(charIdx);
            if (beforeEquipCount <= 0)
            {
                return WorldTriggerResult.Reject(409, "NO_EQUIP_SLOTS", "Character has no equipment slots.", before);
            }

            int slot;
            if (p.equipSlot.HasValue)
            {
                slot = p.equipSlot.Value;
                if (slot < 0 || slot >= beforeEquipCount)
                {
                    return WorldTriggerResult.Reject(400, "INVALID_EQUIP_SLOT",
                        "payload.equipSlot=" + slot + " is out of bounds for character equipSlotCount=" + beforeEquipCount + " (expanding equip slots is forbidden).",
                        before);
                }
            }
            else
            {
                slot = -1;
                for (int s = 0; s < beforeEquipCount; s++)
                {
                    if (equipPrimitives.ReadEquipSlot(charIdx, s) == null) { slot = s; break; }
                }
                if (slot < 0) slot = 0;
            }

            object previousItem = equipPrimitives.ReadEquipSlot(charIdx, slot);
            if (previousItem != null)
            {
                // P1 Fail-Closed lock check on target slot item: getter exception MUST reject 409 EQUIP_LOCK_STATE_UNKNOWN.
                bool dstLocked;
                string dstLockErr;
                if (!equipPrimitives.TryReadUnchangeable(previousItem, out dstLocked, out dstLockErr))
                {
                    return WorldTriggerResult.Reject(409, "EQUIP_LOCK_STATE_UNKNOWN",
                        "Could not verify lock state (UnChangeable) of existing equipped item: " + (dstLockErr ?? "unknown"), before);
                }
                if (dstLocked)
                {
                    return WorldTriggerResult.Reject(409, "EQUIP_SLOT_UNCHANGEABLE", "Existing equipment in target slot is locked/unchangeable (e.g. cursed).", before);
                }
            }

            if (!equipPrimitives.HasNativeEquipInven(charIdx))
            {
                return WorldTriggerResult.Reject(409, "EQUIP_INVEN_UNAVAILABLE",
                    "Native CharEquipInven is unavailable for character " + charIdx + "; raw Character.Equip writes are forbidden.",
                    before);
            }

            int asyncListenerCount = equipPrimitives.CountAsyncEquipListeners(charIdx, incomingItem);
            if (asyncListenerCount > 0 && !equipPrimitives.IsUiManagerAvailable())
            {
                return WorldTriggerResult.Reject(409, "UI_MANAGER_UNAVAILABLE",
                    "UIManager.inst is required to run IP_EquipItem.ItemEquip coroutines.", before);
            }

            // Native CharEquipInven.OnDropSlot(item) returns TRUE when BLOCKED/RESTRICTED and FALSE when ALLOWED.
            bool blockedByNative;
            string checkError;
            if (!equipPrimitives.TryCheckNativeOnDropSlot(charIdx, incomingItem, out blockedByNative, out checkError))
            {
                return WorldTriggerResult.Reject(409, "EQUIP_CHECK_FAILED",
                    "Native CharEquipInven.OnDropSlot threw an exception (fail-closed): " + (checkError ?? "unknown"),
                    before);
            }
            if (blockedByNative)
            {
                return WorldTriggerResult.Reject(409, "EQUIP_RESTRICTED",
                    "Character cannot equip this item per native CharEquipInven.OnDropSlot (role/gender/duplicate/type restriction).",
                    before);
            }

            // Capture complete pre-commit state snapshot BEFORE any mutation (P0 transactional integrity).
            int beforeHp, beforeMaxHp, beforeAtk;
            string statErr;
            if (!equipPrimitives.TryReadCharacterStats(charIdx, out beforeHp, out beforeMaxHp, out beforeAtk, out statErr))
            {
                return WorldTriggerResult.Reject(409, "CHAR_STATS_UNAVAILABLE",
                    "Cannot capture pre-equip character stats: " + (statErr ?? "unknown"), before);
            }
            int beforeIncomingOccurrences = CountItemReferenceOccurrences(charIdx, incomingItem);
            int beforePreviousOccurrences = previousItem != null ? CountItemReferenceOccurrences(charIdx, previousItem) : 0;

            var tx = new EquipTransactionSnapshot
            {
                charIndex = charIdx,
                slotIndex = slot,
                itemIndex = itemIndex,
                previousItem = previousItem,
                incomingItem = incomingItem,
                beforeEquipCount = beforeEquipCount,
                beforeInvCount = beforeInvCount,
                beforeHp = beforeHp,
                beforeMaxHp = beforeMaxHp,
                beforeAtk = beforeAtk,
                beforeIncomingOccurrences = beforeIncomingOccurrences,
                beforePreviousOccurrences = beforePreviousOccurrences,
                asyncListenerCount = asyncListenerCount
            };

            // Step 1: Commit native CharEquipInven.AddNewItem(slot, incomingItem).
            try
            {
                equipPrimitives.InvokeNativeEquipAddNewItem(charIdx, slot, incomingItem);
            }
            catch (Exception ex)
            {
                return CompensateEquipTransaction(before, tx, "EQUIP_EXECUTION_FAILED",
                    "CharEquipInven.AddNewItem threw " + ex.GetType().Name + ": " + ex.Message);
            }

            if (!ReferenceEquals(equipPrimitives.ReadEquipSlot(charIdx, slot), incomingItem))
            {
                return CompensateEquipTransaction(before, tx, "EQUIP_SLOT_NOT_UPDATED",
                    "CharEquipInven.AddNewItem returned without installing equipment in target slot.");
            }

            // Step 2: Commit PartyInventory source-slot swap/clear (production owns commit AND post-write compensation!).
            try
            {
                if (previousItem != null)
                {
                    equipPrimitives.InvokeNativeInventoryPut(itemIndex, previousItem);
                }
                else
                {
                    equipPrimitives.InvokeNativeInventoryClear(itemIndex);
                }
            }
            catch (Exception ex)
            {
                return CompensateEquipTransaction(before, tx, "EQUIP_INVENTORY_SYNC_FAILED",
                    "PartyInventory sync threw " + ex.GetType().Name + ": " + ex.Message);
            }

            // Best-effort UI mirror refresh after both data writes succeeded.
            try { equipPrimitives.RefreshEquipAndInventoryUiBestEffort(charIdx); } catch (Exception) { }

            // Verify post-commit dual-slot placement AND total item conservation.
            int afterEquipCount = equipPrimitives.GetEquipSlotCount(charIdx);
            int afterInvCount = equipPrimitives.GetInventoryCount();
            bool slotInstalled = ReferenceEquals(equipPrimitives.ReadEquipSlot(charIdx, slot), incomingItem);
            bool invConsistent = previousItem != null
                ? ReferenceEquals(equipPrimitives.ReadInventorySlot(itemIndex), previousItem)
                : (equipPrimitives.ReadInventorySlot(itemIndex) == null);
            int afterIncomingOccurrences = CountItemReferenceOccurrences(charIdx, incomingItem);
            int afterPreviousOccurrences = previousItem != null ? CountItemReferenceOccurrences(charIdx, previousItem) : 0;
            bool conserved = (afterEquipCount == beforeEquipCount)
                && (afterInvCount == beforeInvCount)
                && (afterIncomingOccurrences == beforeIncomingOccurrences)
                && (previousItem == null || afterPreviousOccurrences == beforePreviousOccurrences);

            if (!slotInstalled || !invConsistent || !conserved)
            {
                return CompensateEquipTransaction(before, tx, "EQUIP_POSTCONDITION_MISMATCH",
                    string.Format("Post-commit conservation/placement failed: installed={0}, invConsistent={1}, eqSlots={2}->{3}, invSlots={4}->{5}, incomingRefs={6}->{7}, prevRefs={8}->{9}.",
                        slotInstalled, invConsistent, beforeEquipCount, afterEquipCount, beforeInvCount, afterInvCount,
                        beforeIncomingOccurrences, afterIncomingOccurrences, beforePreviousOccurrences, afterPreviousOccurrences));
            }

            int syncAfterHp, syncAfterMaxHp, syncAfterAtk;
            string syncStatErr;
            if (!equipPrimitives.TryReadCharacterStats(charIdx, out syncAfterHp, out syncAfterMaxHp, out syncAfterAtk, out syncStatErr))
            {
                equipReconciliationReason = "EQUIP_POST_STATS_UNREADABLE:" + (syncStatErr ?? "unknown");
                blockedEquipBaseline = tx;
                return WorldTriggerResult.OutcomeUnknown(500, "EQUIP_OUTCOME_UNKNOWN",
                    "Equip applied but character stats could not be read: " + (syncStatErr ?? "unknown"), before,
                    new CommandVerificationDto { accepted = true, executed = true, effectObserved = false, lifecyclePhase = "EQUIP_OUTCOME_UNKNOWN" });
            }
            tx.hasSyncAfterStats = true;
            tx.syncAfterHp = syncAfterHp;
            tx.syncAfterMaxHp = syncAfterMaxHp;
            tx.syncAfterAtk = syncAfterAtk;

            // Fast path: ZERO IP_EquipItem async listeners -> synchronous swap + ForceGetStat + HP rescale is fully confirmed!
            if (asyncListenerCount == 0)
            {
                string detail = string.Format("equipped_on_char={0}_slot={1}_replaced={2}_hp={3}/{4}->{5}/{6}_atk={7}->{8}",
                    charIdx, slot, previousItem != null ? "true" : "false",
                    beforeHp, beforeMaxHp, syncAfterHp, syncAfterMaxHp, beforeAtk, syncAfterAtk);
                return WorldTriggerResult.Verified(before, detail, new CommandVerificationDto
                {
                    accepted = true,
                    executed = true,
                    effectObserved = true,
                    evidenceType = "EQUIP_CONSERVATION_FASTPATH",
                    lifecyclePhase = "EQUIP_EFFECT_CONFIRMED"
                });
            }

            // Async listener path: IP_EquipItem coroutines were launched (may yield across frames and mutate stats).
            // E004-HF3: Latch server equip write protection BEFORE entering the common settle poll loop!
            // That way even if captureWorldOnMainThread or dispatcher throws BEFORE customSettleEvaluator executes
            // (SETTLE_POLL_EXCEPTION), server equip writes remain locked; the lock is cleared ONLY upon verified
            // AsyncEffectStatus.Completed + readable post-async character stats.
            string appliedDetail = string.Format("equipped_on_char={0}_slot={1}_listeners={2}", charIdx, slot, asyncListenerCount);
            equipReconciliationReason = "EQUIP_ASYNC_EFFECT_PENDING_SETTLE:" + appliedDetail;
            blockedEquipBaseline = tx;
            var asyncInitVerif = new CommandVerificationDto
            {
                accepted = true,
                executed = true,
                effectObserved = false,
                evidenceType = "NONE_UNVERIFIED",
                lifecyclePhase = "EQUIP_APPLIED"
            };
            return WorldTriggerResult.PendingEvaluation(before, appliedDetail, (snap, isTimeout) =>
            {
                AsyncEffectObservation obs = equipPrimitives.ObserveAsyncEquipListeners(charIdx, incomingItem);
                if (obs == null || obs.status == AsyncEffectStatus.UnobservableHandle)
                {
                    // Real Unity discards StartCoroutine() handle inside CharEquipInven.AddNewItem:
                    // do NOT sleep/fake completion; latch server equip write lock and immediately report EQUIP_EFFECT_PENDING!
                    equipReconciliationReason = "EQUIP_ASYNC_HANDLE_UNOBSERVABLE:" + (obs != null ? (obs.detail ?? "unobservable") : "null");
                    blockedEquipBaseline = tx;
                    return CustomSettleDecision.Unknown(
                        500,
                        "EQUIP_EFFECT_PENDING",
                        "Equipment reference swap applied (EQUIP_APPLIED), but native IP_EquipItem coroutine handle is unobservable; completion cannot be confirmed.",
                        "EQUIP_EFFECT_PENDING",
                        appliedDetail);
                }
                if (obs.status == AsyncEffectStatus.Faulted)
                {
                    equipReconciliationReason = "EQUIP_ASYNC_LISTENER_FAULT:" + (obs.detail ?? "unknown");
                    blockedEquipBaseline = tx;
                    return CustomSettleDecision.Unknown(
                        500,
                        "EQUIP_OUTCOME_UNKNOWN",
                        "Async IP_EquipItem listener faulted: " + (obs.detail ?? "unknown"),
                        "EQUIP_OUTCOME_UNKNOWN",
                        appliedDetail);
                }
                if (obs.status == AsyncEffectStatus.Completed)
                {
                    int finalHp, finalMaxHp, finalAtk;
                    string finalStatErr;
                    if (!equipPrimitives.TryReadCharacterStats(charIdx, out finalHp, out finalMaxHp, out finalAtk, out finalStatErr))
                    {
                        equipReconciliationReason = "EQUIP_POST_ASYNC_STATS_UNREADABLE";
                        blockedEquipBaseline = tx;
                        return CustomSettleDecision.Unknown(500, "EQUIP_OUTCOME_UNKNOWN",
                            "Async IP_EquipItem completed but stats unreadable: " + (finalStatErr ?? "unknown"),
                            "EQUIP_OUTCOME_UNKNOWN", appliedDetail);
                    }
                    // Verified Completed + readable stats: safe to release pre-poll async lock!
                    equipReconciliationReason = null;
                    blockedEquipBaseline = null;
                    string confirmedDetail = string.Format("equipped_on_char={0}_slot={1}_replaced={2}_hp={3}/{4}->{5}/{6}_atk={7}->{8}_asyncCompleted=true",
                        charIdx, slot, previousItem != null ? "true" : "false",
                        beforeHp, beforeMaxHp, finalHp, finalMaxHp, beforeAtk, finalAtk);
                    return CustomSettleDecision.Succeeded(
                        CommandStatus.Succeeded,
                        "EQUIP_EFFECT_CONFIRMED",
                        "Equipment swap and async IP_EquipItem listeners confirmed: " + confirmedDetail,
                        confirmedDetail,
                        null,
                        "EQUIP_ASYNC_CONFIRMED");
                }
                // Still Pending across frames:
                if (isTimeout)
                {
                    equipReconciliationReason = "EQUIP_ASYNC_EFFECT_PENDING_TIMEOUT:" + appliedDetail;
                    blockedEquipBaseline = tx;
                    return CustomSettleDecision.Unknown(
                        504,
                        "EQUIP_EFFECT_PENDING",
                        "Equipment swap applied (EQUIP_APPLIED), but async IP_EquipItem listeners did not finish within settle window.",
                        "EQUIP_EFFECT_PENDING",
                        appliedDetail);
                }
                return CustomSettleDecision.Continue();
            }, asyncInitVerif);
        }

        private WorldTriggerResult CompensateEquipTransaction(
            WorldSnapshotDto before,
            EquipTransactionSnapshot tx,
            string triggerErrorCode,
            string triggerErrorMessage)
        {
            var compErrors = new List<string>();

            // 1. Restore character equipment slot directly to original reference.
            try
            {
                equipPrimitives.RestoreEquipSlotDirect(tx.charIndex, tx.slotIndex, tx.previousItem);
            }
            catch (Exception ex)
            {
                compErrors.Add("restoreEquipSlot:" + ex.GetType().Name + ":" + ex.Message);
            }

            // 2. Restore party inventory source slot directly to original incoming equipment reference.
            // (Critical for item conservation when AddNewItem/DelItem wrote InventoryItems before UI refresh threw!)
            try
            {
                equipPrimitives.RestoreInventorySlotDirect(tx.itemIndex, tx.incomingItem);
            }
            catch (Exception ex)
            {
                compErrors.Add("restoreInventorySlot:" + ex.GetType().Name + ":" + ex.Message);
            }

            // 3. Restore character HP and recompute stats.
            try
            {
                equipPrimitives.RestoreCharacterHpAndRecomputeStats(tx.charIndex, tx.beforeHp);
            }
            catch (Exception ex)
            {
                compErrors.Add("restoreHpStats:" + ex.GetType().Name + ":" + ex.Message);
            }

            // 4. Best-effort UI refresh (recorded, never hides data conservation check).
            try
            {
                equipPrimitives.RefreshEquipAndInventoryUiBestEffort(tx.charIndex);
            }
            catch (Exception ex)
            {
                compErrors.Add("refreshUi:" + ex.GetType().Name + ":" + ex.Message);
            }

            // 5. Re-read BOTH slots, slot counts, total reference conservation, and stats/HP!
            object afterEquip = null;
            object afterInv = null;
            int afterEquipCount = -1;
            int afterInvCount = -1;
            int afterIncomingRefs = -1;
            int afterPreviousRefs = -1;
            int afterHp = -1, afterMaxHp = -1, afterAtk = -1;
            bool statsOk = false;

            try
            {
                afterEquip = equipPrimitives.ReadEquipSlot(tx.charIndex, tx.slotIndex);
                afterInv = equipPrimitives.ReadInventorySlot(tx.itemIndex);
                afterEquipCount = equipPrimitives.GetEquipSlotCount(tx.charIndex);
                afterInvCount = equipPrimitives.GetInventoryCount();
                afterIncomingRefs = CountItemReferenceOccurrences(tx.charIndex, tx.incomingItem);
                afterPreviousRefs = tx.previousItem != null ? CountItemReferenceOccurrences(tx.charIndex, tx.previousItem) : 0;
                string statErr;
                statsOk = equipPrimitives.TryReadCharacterStats(tx.charIndex, out afterHp, out afterMaxHp, out afterAtk, out statErr);
                if (!statsOk && !string.IsNullOrEmpty(statErr))
                {
                    compErrors.Add("reReadStats:" + statErr);
                }
            }
            catch (Exception ex)
            {
                compErrors.Add("reReadVerification:" + ex.GetType().Name + ":" + ex.Message);
            }

            bool equipRestored = ReferenceEquals(afterEquip, tx.previousItem);
            bool invRestored = ReferenceEquals(afterInv, tx.incomingItem);
            bool countsMatch = (afterEquipCount == tx.beforeEquipCount) && (afterInvCount == tx.beforeInvCount);
            bool conserved = (afterIncomingRefs == tx.beforeIncomingOccurrences)
                && (tx.previousItem == null || afterPreviousRefs == tx.beforePreviousOccurrences);
            bool statsRestored = statsOk && (afterHp == tx.beforeHp) && (afterMaxHp == tx.beforeMaxHp) && (afterAtk == tx.beforeAtk);

            // Check whether only non-data UI refresh failed vs actual data compensation failure.
            bool hasDataCompError = false;
            for (int i = 0; i < compErrors.Count; i++)
            {
                if (!compErrors[i].StartsWith("refreshUi:", StringComparison.Ordinal))
                {
                    hasDataCompError = true;
                    break;
                }
            }

            bool dataVerified = !hasDataCompError && equipRestored && invRestored && countsMatch && conserved && statsRestored;
            string compErrorSummary = compErrors.Count > 0 ? string.Join("; ", compErrors.ToArray()) : null;

            // Record post-compensation watch so if a delayed async callback mutates stats on a later frame, we catch it!
            if (tx.asyncListenerCount > 0)
            {
                compensatedEquipWatch = new CompensatedEquipWatch
                {
                    charIndex = tx.charIndex,
                    expectedHp = tx.beforeHp,
                    expectedMaxHp = tx.beforeMaxHp,
                    expectedAtk = tx.beforeAtk,
                    incomingItem = tx.incomingItem,
                    baselineTx = tx
                };
            }

            // If async IP_EquipItem listeners were already launched before the fault, we CANNOT declare clean rollback
            // immediately if any listener is still pending, unobservable, faulted, or mutates stats after rollback!
            if (dataVerified && tx.asyncListenerCount > 0)
            {
                AsyncEffectObservation obs = equipPrimitives.ObserveAsyncEquipListeners(tx.charIndex, tx.incomingItem);
                if (obs == null || obs.status != AsyncEffectStatus.Completed)
                {
                    string asyncReason = obs != null ? (obs.status.ToString() + ":" + (obs.detail ?? "")) : "Unobservable";
                    equipReconciliationReason = "EQUIP_COMPENSATION_CONTAMINATED_BY_ASYNC_LISTENER:" + asyncReason;
                    blockedEquipBaseline = tx;
                    var asyncVerif = new CommandVerificationDto
                    {
                        accepted = true,
                        executed = true,
                        effectObserved = false,
                        lifecyclePhase = "EQUIP_OUTCOME_UNKNOWN",
                        compensationAttempted = true,
                        compensationVerified = false,
                        compensationError = "Slots restored, but async IP_EquipItem listener already launched (" + asyncReason + "); delayed mutation possible."
                    };
                    return WorldTriggerResult.OutcomeUnknown(500, "EQUIP_OUTCOME_UNKNOWN",
                        triggerErrorMessage + " | Compensation restored slots, but async listener (" + asyncReason + ") prevents certifying clean state.",
                        before, asyncVerif);
                }
                // Listener already completed: re-check stats in case it mutated after rollback.
                int reHp, reMaxHp, reAtk;
                string reErr;
                if (!equipPrimitives.TryReadCharacterStats(tx.charIndex, out reHp, out reMaxHp, out reAtk, out reErr)
                    || reHp != tx.beforeHp || reMaxHp != tx.beforeMaxHp || reAtk != tx.beforeAtk)
                {
                    equipReconciliationReason = "EQUIP_ASYNC_MUTATION_AFTER_COMPENSATION";
                    blockedEquipBaseline = tx;
                    var driftVerif = new CommandVerificationDto
                    {
                        accepted = true,
                        executed = true,
                        effectObserved = false,
                        lifecyclePhase = "EQUIP_OUTCOME_UNKNOWN",
                        compensationAttempted = true,
                        compensationVerified = false,
                        compensationError = "Async listener mutated stats after compensation."
                    };
                    return WorldTriggerResult.OutcomeUnknown(500, "EQUIP_OUTCOME_UNKNOWN",
                        triggerErrorMessage + " | Delayed async listener mutated character stats after compensation.",
                        before, driftVerif);
                }
            }

            if (dataVerified)
            {
                var compVerif = new CommandVerificationDto
                {
                    accepted = true,
                    executed = true,
                    effectObserved = false,
                    lifecyclePhase = "EQUIP_COMPENSATED",
                    compensationAttempted = true,
                    compensationVerified = true,
                    compensationError = compErrorSummary
                };
                return WorldTriggerResult.FailClean(500, "EQUIP_ROLLED_BACK_AFTER_FAULT",
                    triggerErrorMessage + " | Dual-slot compensation verified: both equip slot and inventory source slot restored with item conservation.",
                    before, compVerif);
            }

            // Compensation FAILED or conservation could NOT be verified -> retain original transaction baseline,
            // block subsequent writes, and return OUTCOME_UNKNOWN!
            string mismatchDetail = string.Format(
                "equipRestored={0}, invRestored={1}, countsMatch={2}, conserved={3} (in:{4}->{5}, prev:{6}->{7}), statsRestored={8} (hp:{9}->{10}, maxHp:{11}->{12}, atk:{13}->{14}), errors={15}",
                equipRestored, invRestored, countsMatch, conserved,
                tx.beforeIncomingOccurrences, afterIncomingRefs,
                tx.beforePreviousOccurrences, afterPreviousRefs,
                statsRestored, tx.beforeHp, afterHp, tx.beforeMaxHp, afterMaxHp, tx.beforeAtk, afterAtk,
                compErrorSummary ?? "none");
            equipReconciliationReason = "EQUIP_COMPENSATION_FAILED:" + mismatchDetail;
            blockedEquipBaseline = tx;

            var failVerif = new CommandVerificationDto
            {
                accepted = true,
                executed = true,
                effectObserved = false,
                lifecyclePhase = "EQUIP_COMPENSATION_FAILED",
                compensationAttempted = true,
                compensationVerified = false,
                compensationError = mismatchDetail
            };
            return WorldTriggerResult.OutcomeUnknown(500, "EQUIP_COMPENSATION_FAILED",
                triggerErrorMessage + " | Compensation failed or conservation unverified: " + mismatchDetail,
                before, failVerif);
        }

        internal bool CheckPostCompensationEquipDrift()
        {
            if (compensatedEquipWatch == null) return false;
            var w = compensatedEquipWatch;
            int hp, maxHp, atk;
            string err;
            bool ok = equipPrimitives.TryReadCharacterStats(w.charIndex, out hp, out maxHp, out atk, out err);
            if (!ok || hp != w.expectedHp || maxHp != w.expectedMaxHp || atk != w.expectedAtk)
            {
                equipReconciliationReason = string.Format(
                    "POST_COMPENSATION_ASYNC_DRIFT: char={0} expected=({1}/{2},atk={3}) actual=({4}/{5},atk={6}) err={7}",
                    w.charIndex, w.expectedHp, w.expectedMaxHp, w.expectedAtk, hp, maxHp, atk, err ?? "none");
                if (w.baselineTx != null) blockedEquipBaseline = w.baselineTx;
                return true;
            }
            AsyncEffectObservation obs = equipPrimitives.ObserveAsyncEquipListeners(w.charIndex, w.incomingItem);
            if (obs != null && obs.status == AsyncEffectStatus.Faulted)
            {
                equipReconciliationReason = "POST_COMPENSATION_ASYNC_FAULT:" + (obs.detail ?? "unknown");
                if (w.baselineTx != null) blockedEquipBaseline = w.baselineTx;
                return true;
            }
            return false;
        }

        private WorldTriggerResult ExecEquipReconcileVerify(WorldSnapshotDto before, CommandPayload p)
        {
            CheckPostCompensationEquipDrift();
            if (p == null || string.IsNullOrWhiteSpace(p.operatorReason))
            {
                return WorldTriggerResult.Reject(400, "MISSING_OPERATOR_REASON",
                    "payload.operatorReason is required for equip_reconcile_verify.", before);
            }

            string mode = string.IsNullOrWhiteSpace(p.mode) ? "inspect" : p.mode.Trim();
            if (string.Equals(mode, "inspect", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(equipReconciliationReason))
                {
                    return WorldTriggerResult.Reject(409, "EQUIP_RECONCILIATION_REQUIRED",
                        "Equip writes remain blocked pending server integrity verification: " + equipReconciliationReason,
                        before,
                        new CommandVerificationDto
                        {
                            accepted = false,
                            executed = false,
                            effectObserved = false,
                            evidenceType = "EQUIP_WRITE_STILL_BLOCKED",
                            lifecyclePhase = "EQUIP_WRITE_BLOCKED"
                        });
                }
                return WorldTriggerResult.Verified(before, "equip_write_unblocked", new CommandVerificationDto
                {
                    accepted = true,
                    executed = true,
                    effectObserved = true,
                    evidenceType = "EQUIP_RECONCILE_VERIFIED",
                    lifecyclePhase = "EQUIP_WRITE_RESTORED"
                });
            }

            if (!string.Equals(mode, "verify_and_clear", StringComparison.OrdinalIgnoreCase))
            {
                return WorldTriggerResult.Reject(400, "INVALID_RECONCILE_MODE",
                    "Unsupported equip_reconcile_verify mode '" + mode + "'; expected 'inspect' or 'verify_and_clear'.", before);
            }

            if (equipPrimitives.IsInBattle())
            {
                return WorldTriggerResult.Reject(409, "CANNOT_RECONCILE_EQUIP_IN_BATTLE",
                    "Cannot verify and clear equip write lock while in battle.", before);
            }

            // Server-side live integrity audit: MUST verify inventory/equip readability, global reference uniqueness
            // (zero duplicate item references across all party equips + inventory), readable character stats,
            // and absence of active/faulted compensated async listeners before clearing equipReconciliationReason.
            var defects = new List<string>();
            if (!equipPrimitives.IsInventoryAvailable())
            {
                defects.Add("inventory_unavailable");
            }
            else
            {
                var seenRefs = new List<object>();
                int invCount = equipPrimitives.GetInventoryCount();
                for (int i = 0; i < invCount; i++)
                {
                    object item = equipPrimitives.ReadInventorySlot(i);
                    if (item == null) continue;
                    bool dup = false;
                    for (int s = 0; s < seenRefs.Count; s++)
                    {
                        if (ReferenceEquals(seenRefs[s], item)) { dup = true; break; }
                    }
                    if (dup)
                    {
                        defects.Add("duplicate_ref_in_inventory_slot_" + i + "(" + (equipPrimitives.GetItemKey(item) ?? "unknown") + ")");
                    }
                    else
                    {
                        seenRefs.Add(item);
                    }
                }

                int partyCount = equipPrimitives.GetPartyCount();
                if (partyCount <= 0)
                {
                    defects.Add("party_unavailable");
                }
                for (int c = 0; c < partyCount; c++)
                {
                    if (!equipPrimitives.IsCharacterValid(c) || !equipPrimitives.IsEquipListAvailable(c))
                    {
                        defects.Add("char_" + c + "_equip_unavailable");
                        continue;
                    }
                    int hp, maxHp, atk;
                    string statErr;
                    if (!equipPrimitives.TryReadCharacterStats(c, out hp, out maxHp, out atk, out statErr))
                    {
                        defects.Add("char_" + c + "_stats_unreadable(" + (statErr ?? "err") + ")");
                    }
                    int eqCount = equipPrimitives.GetEquipSlotCount(c);
                    for (int s = 0; s < eqCount; s++)
                    {
                        object eq = equipPrimitives.ReadEquipSlot(c, s);
                        if (eq == null) continue;
                        bool dup = false;
                        for (int k = 0; k < seenRefs.Count; k++)
                        {
                            if (ReferenceEquals(seenRefs[k], eq)) { dup = true; break; }
                        }
                        if (dup)
                        {
                            defects.Add("duplicate_ref_in_char_" + c + "_slot_" + s + "(" + (equipPrimitives.GetItemKey(eq) ?? "unknown") + ")");
                        }
                        else
                        {
                            seenRefs.Add(eq);
                        }
                    }
                }
            }

            if (compensatedEquipWatch != null)
            {
                AsyncEffectObservation obs = equipPrimitives.ObserveAsyncEquipListeners(compensatedEquipWatch.charIndex, compensatedEquipWatch.incomingItem);
                if (obs != null && (obs.status == AsyncEffectStatus.Faulted || obs.status == AsyncEffectStatus.Pending || obs.status == AsyncEffectStatus.UnobservableHandle))
                {
                    defects.Add("async_watch_status_" + obs.status);
                }
            }

            // P0-1 Baseline Conservation Audit: NEVER clear equip write lock merely because remaining refs are unique!
            // Verify against the original faulted transaction baseline so missing/disappeared items (ref count 1 -> 0),
            // corrupted slot counts, unreconciled dual slots, or mismatched character stats MUST remain blocked!
            if (blockedEquipBaseline != null && equipPrimitives.IsInventoryAvailable())
            {
                EquipTransactionSnapshot b = blockedEquipBaseline;
                int curInvCount = equipPrimitives.GetInventoryCount();
                if (curInvCount != b.beforeInvCount)
                {
                    defects.Add(string.Format("baseline_inv_count_mismatch({0}!={1})", curInvCount, b.beforeInvCount));
                }
                if (!equipPrimitives.IsCharacterValid(b.charIndex) || !equipPrimitives.IsEquipListAvailable(b.charIndex))
                {
                    defects.Add("baseline_char_" + b.charIndex + "_unavailable");
                }
                else
                {
                    int curEqCount = equipPrimitives.GetEquipSlotCount(b.charIndex);
                    if (curEqCount != b.beforeEquipCount)
                    {
                        defects.Add(string.Format("baseline_equip_count_mismatch({0}!={1})", curEqCount, b.beforeEquipCount));
                    }

                    // Global reference conservation check (catches BOTH duplication 1->2 AND disappearance 1->0!):
                    if (b.incomingItem != null)
                    {
                        int curInRefs = CountGlobalItemReferenceOccurrences(b.incomingItem);
                        if (curInRefs != b.beforeIncomingOccurrences)
                        {
                            defects.Add(string.Format("baseline_incoming_item_conservation_failed(key={0},expected={1},actual={2})",
                                equipPrimitives.GetItemKey(b.incomingItem) ?? "unknown", b.beforeIncomingOccurrences, curInRefs));
                        }
                    }
                    if (b.previousItem != null)
                    {
                        int curPrevRefs = CountGlobalItemReferenceOccurrences(b.previousItem);
                        if (curPrevRefs != b.beforePreviousOccurrences)
                        {
                            defects.Add(string.Format("baseline_previous_item_conservation_failed(key={0},expected={1},actual={2})",
                                equipPrimitives.GetItemKey(b.previousItem) ?? "unknown", b.beforePreviousOccurrences, curPrevRefs));
                        }
                    }

                    // Dual-slot placement must match either the fully restored pre-tx state OR the cleanly completed swap state:
                    object curEquipSlot = (b.slotIndex >= 0 && b.slotIndex < curEqCount) ? equipPrimitives.ReadEquipSlot(b.charIndex, b.slotIndex) : null;
                    object curInvSlot = (b.itemIndex >= 0 && b.itemIndex < curInvCount) ? equipPrimitives.ReadInventorySlot(b.itemIndex) : null;
                    bool isRestoredState = ReferenceEquals(curEquipSlot, b.previousItem) && ReferenceEquals(curInvSlot, b.incomingItem);
                    bool isCompletedSwapState = ReferenceEquals(curEquipSlot, b.incomingItem)
                        && (b.previousItem != null ? ReferenceEquals(curInvSlot, b.previousItem) : (curInvSlot == null));

                    if (!isRestoredState && !isCompletedSwapState)
                    {
                        defects.Add(string.Format("baseline_slots_unreconciled(char={0},slot={1},invIdx={2})", b.charIndex, b.slotIndex, b.itemIndex));
                    }

                    // E004-HF2: Never conflate "items conserved & slots swapped" with "native async IP_EquipItem effects completed"!
                    // Whenever the blocked transaction launched async IP_EquipItem listeners, completion MUST be
                    // positively observed (Completed) before clearing the equip write lock. UnobservableHandle / Pending / Faulted
                    // MUST stay blocked with 409 EQUIP_INTEGRITY_NOT_RESTORED!
                    if (b.asyncListenerCount > 0)
                    {
                        AsyncEffectObservation baseObs = equipPrimitives.ObserveAsyncEquipListeners(b.charIndex, b.incomingItem);
                        if (baseObs == null || baseObs.status != AsyncEffectStatus.Completed)
                        {
                            string stName = baseObs != null ? baseObs.status.ToString() : "NullObservation";
                            defects.Add("baseline_async_effect_unconfirmed(" + stName + ")");
                        }
                    }

                    // Character stats must match baseline (if restored) or verified post-swap stats (if swap completed):
                    int curHp, curMaxHp, curAtk;
                    string baseStatErr;
                    if (!equipPrimitives.TryReadCharacterStats(b.charIndex, out curHp, out curMaxHp, out curAtk, out baseStatErr))
                    {
                        defects.Add("baseline_stats_unreadable(" + (baseStatErr ?? "err") + ")");
                    }
                    else if (isRestoredState)
                    {
                        if (curHp != b.beforeHp || curMaxHp != b.beforeMaxHp || curAtk != b.beforeAtk)
                        {
                            defects.Add(string.Format("baseline_restored_stats_mismatch(expected={0}/{1},atk={2},actual={3}/{4},atk={5})",
                                b.beforeHp, b.beforeMaxHp, b.beforeAtk, curHp, curMaxHp, curAtk));
                        }
                    }
                    else if (isCompletedSwapState)
                    {
                        if (curMaxHp <= 0 || curHp < 0 || curHp > curMaxHp)
                        {
                            defects.Add(string.Format("baseline_completed_stats_invalid(hp={0},maxHp={1})", curHp, curMaxHp));
                        }
                        else if (b.asyncListenerCount == 0)
                        {
                            // E004-HF3: If initial post-equip stat read failed (hasSyncAfterStats=false),
                            // we lack an authoritative expected ATK/HP baseline for the completed swap state:
                            // refuse to certify completed-swap unlock (must restore to pre-tx baseline instead!).
                            if (!b.hasSyncAfterStats)
                            {
                                defects.Add("baseline_completed_stats_unverified(first_post_equip_stat_read_failed)");
                            }
                            else if (curHp != b.syncAfterHp || curMaxHp != b.syncAfterMaxHp || curAtk != b.syncAfterAtk)
                            {
                                defects.Add(string.Format("baseline_completed_stats_mismatch(expected={0}/{1},atk={2},actual={3}/{4},atk={5})",
                                    b.syncAfterHp, b.syncAfterMaxHp, b.syncAfterAtk, curHp, curMaxHp, curAtk));
                            }
                        }
                    }
                }
            }

            if (defects.Count > 0)
            {
                string defectSummary = string.Join("; ", defects.ToArray());
                return WorldTriggerResult.Reject(409, "EQUIP_INTEGRITY_NOT_RESTORED",
                    "Server-side equip integrity check failed; equip writes remain blocked: " + defectSummary,
                    before,
                    new CommandVerificationDto
                    {
                        accepted = false,
                        executed = false,
                        effectObserved = false,
                        evidenceType = "EQUIP_INTEGRITY_DEFECT_PRESENT",
                        lifecyclePhase = "EQUIP_WRITE_BLOCKED"
                    });
            }

            string prevReason = equipReconciliationReason;
            equipReconciliationReason = null;
            blockedEquipBaseline = null;
            compensatedEquipWatch = null;
            return WorldTriggerResult.Verified(
                before,
                "equip_reconcile_verified:" + p.operatorReason.Trim() + (string.IsNullOrEmpty(prevReason) ? "" : " (cleared)"),
                new CommandVerificationDto
                {
                    accepted = true,
                    executed = true,
                    effectObserved = true,
                    evidenceType = "EQUIP_RECONCILE_VERIFIED",
                    lifecyclePhase = "EQUIP_WRITE_RESTORED"
                });
        }

        private int CountGlobalItemReferenceOccurrences(object targetRef)
        {
            if (targetRef == null) return 0;
            int count = 0;
            int invCount = equipPrimitives.GetInventoryCount();
            for (int i = 0; i < invCount; i++)
            {
                if (ReferenceEquals(equipPrimitives.ReadInventorySlot(i), targetRef)) count++;
            }
            int partyCount = equipPrimitives.GetPartyCount();
            for (int c = 0; c < partyCount; c++)
            {
                if (!equipPrimitives.IsCharacterValid(c) || !equipPrimitives.IsEquipListAvailable(c)) continue;
                int eqCount = equipPrimitives.GetEquipSlotCount(c);
                for (int s = 0; s < eqCount; s++)
                {
                    if (ReferenceEquals(equipPrimitives.ReadEquipSlot(c, s), targetRef)) count++;
                }
            }
            return count;
        }

        private int CountItemReferenceOccurrences(int charIndex, object targetRef)
        {
            if (targetRef == null) return 0;
            int count = 0;
            int eqCount = equipPrimitives.GetEquipSlotCount(charIndex);
            for (int i = 0; i < eqCount; i++)
            {
                if (ReferenceEquals(equipPrimitives.ReadEquipSlot(charIndex, i), targetRef)) count++;
            }
            int invCount = equipPrimitives.GetInventoryCount();
            for (int i = 0; i < invCount; i++)
            {
                if (ReferenceEquals(equipPrimitives.ReadInventorySlot(i), targetRef)) count++;
            }
            return count;
        }

        private sealed class EquipTransactionSnapshot
        {
            internal int charIndex;
            internal int slotIndex;
            internal int itemIndex;
            internal object previousItem;
            internal object incomingItem;
            internal int beforeEquipCount;
            internal int beforeInvCount;
            internal int beforeHp;
            internal int beforeMaxHp;
            internal int beforeAtk;
            internal int beforeIncomingOccurrences;
            internal int beforePreviousOccurrences;
            internal int asyncListenerCount;
            internal bool hasSyncAfterStats;
            internal int syncAfterHp;
            internal int syncAfterMaxHp;
            internal int syncAfterAtk;
        }

        private sealed class CompensatedEquipWatch
        {
            internal int charIndex;
            internal int expectedHp;
            internal int expectedMaxHp;
            internal int expectedAtk;
            internal object incomingItem;
            internal EquipTransactionSnapshot baselineTx;
        }
    }
}
