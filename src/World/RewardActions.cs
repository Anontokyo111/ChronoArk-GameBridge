using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        // ==================== Reward, Store, Camp ====================

        internal static RewardInven SingleActiveReward()
        {
            var windows = UnityEngine.Object.FindObjectsOfType<RewardInven>().Where(ui =>
                ui != null && ui.isActiveAndEnabled && !ui.Destoryed).Take(2).ToArray();
            return windows.Length == 1 ? windows[0] : null;
        }

        internal static bool CanConfirmCredit(WorldSnapshotDto before, CommandRequest request)
        {
            return before.sceneMode == "reward" && before.endgameInputInstance != 0 &&
                request.commandType == "reward_claim_all" && WorldStateReader.IsValidStateHash(request.expectedStateHash) &&
                request.expectedStateHash == before.stateHash && WorldStateReader.CreditOnly(before.rewardDetail) &&
                before.rewardDetail.confirmOnly == true && !before.rewardDetail.cancelConfirmOpen &&
                before.availableWorldActions.Count == 1 && before.availableWorldActions[0].enabled &&
                before.availableWorldActions[0].commandType == request.commandType;
        }

        private WorldTriggerResult ExecRewardClaimAll(WorldSnapshotDto before)
        {
            if (!ReferenceEquals(anvilRelicReward, null))
            {
                var anvilClaim = TryClaimAnvilRelic(before, null, true);
                if (anvilClaim != null) return anvilClaim;
            }
            RewardClaimSnapshot beforeRew = routePrimitives.ReadRewardClaimState(null);
            if (beforeRew == null || !beforeRew.rewardActive)
            {
                return WorldTriggerResult.Reject(409, "REWARD_NOT_ACTIVE", "RewardInven is not active.", before);
            }
            // E005-HF2: Distinguish "read and empty" from "unreadable container" (MyInven / InventoryItems null)!
            // MUST refuse BEFORE calling ToInventory or Delete so unreadable panels can never be deleted as empty!
            if (!beforeRew.rewardContainerReadable)
            {
                return WorldTriggerResult.Reject(409, "REWARD_CONTAINER_UNREADABLE",
                    "RewardInven is active but its item container is unreadable (" + (beforeRew.rewardReadError ?? "null container")
                    + "); refusing before ToInventory/Delete.", before);
            }

            beforeRew.BindVisibleRewards(before.rewardDetail);
            if (beforeRew.expectedTimeMoneyGain.HasValue && beforeRew.timeMoneySave == null)
            {
                return WorldTriggerResult.Reject(409, "REWARD_TIME_MONEY_UNREADABLE",
                    "The active save is unavailable for verifying time money rewards.", before);
            }

            if (beforeRew.inventoryFreeSlots == 0 && beforeRew.rewardItemCount > 0 &&
                beforeRew.allRewardsBlockedByFullBag)
                return InventoryFull(before);

            bool confirmOnly = before.rewardDetail != null && before.rewardDetail.confirmOnly == true;
            RewardInven creditWindow = null;
            if (confirmOnly)
            {
                creditWindow = beforeRew.rewardPanel as RewardInven;
                if (!WorldStateReader.CreditConfirmReady(creditWindow) ||
                    creditWindow.GetInstanceID() != before.endgameInputInstance ||
                    !BattleTerminalSettlement.ScriptedRewardVisible(BattleSystem.instance, creditWindow) ||
                    beforeRew.rewardItemCount != 1 || beforeRew.expectedTimeMoneyGain != before.rewardDetail.items[0].stackCount)
                    return WorldTriggerResult.Reject(409, "CREDIT_CONFIRM_CHANGED", "Credit confirmation changed.", before);
            }
            RewardClaimSnapshot timeMoneyAfterTransfer = null;
            try
            {
                // Match the native E action. An empty panel destroys itself. No second Delete.
                if (confirmOnly) creditWindow.MyInven.ToInventory();
                else routePrimitives.InvokeRewardClaimAllRaw();
                if (beforeRew.expectedTimeMoneyGain.HasValue)
                {
                    // Native credit is synchronous. A later balance delta could belong to another action.
                    timeMoneyAfterTransfer = routePrimitives.ReadRewardClaimState(null);
                }
            }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, "REWARD_CLAIM_EXCEPTION",
                    "RewardInven claim threw after possible side effect: " + ex.GetType().Name, before,
                    new CommandVerificationDto
                    {
                        accepted = true,
                        executed = true,
                        effectObserved = false,
                        evidenceType = "NONE_UNVERIFIED",
                        lifecyclePhase = "REWARD_CLAIM_UNVERIFIED"
                    });
            }

            string baseDetail = string.Format("reward_claim_all(items={0},nonCurrency={1},currency={2})",
                beforeRew.rewardItemCount, beforeRew.nonCurrencyItemCount, beforeRew.currencyItemCount);
            var initVerif = new CommandVerificationDto
            {
                accepted = true,
                executed = true,
                effectObserved = false,
                evidenceType = "NONE_UNVERIFIED",
                lifecyclePhase = "REWARD_CLAIM_TRIGGERED"
            };
            return WorldTriggerResult.PendingEvaluation(before, baseDetail, (snap, isTimeout) =>
            {
                RewardClaimSnapshot afterRew = routePrimitives.ReadRewardClaimState(beforeRew.nonCurrencyItemRefs);
                if (afterRew == null || (afterRew.rewardActive && !afterRew.rewardContainerReadable))
                {
                    if (isTimeout)
                    {
                        string reason = afterRew == null ? "Reward state unreadable after claim."
                            : ("Reward container became unreadable while still active (" + (afterRew.rewardReadError ?? "null container") + ").");
                        return CustomSettleDecision.Unknown(500, "REWARD_CLAIM_UNVERIFIED",
                            reason, "REWARD_CLAIM_UNVERIFIED", baseDetail);
                    }
                    return CustomSettleDecision.Continue();
                }

                // Case 1: Reward panel was already empty -> require clean close!
                if (beforeRew.rewardItemCount == 0)
                {
                    if (!afterRew.rewardActive)
                    {
                        return CustomSettleDecision.Succeeded(
                            CommandStatus.Succeeded,
                            "REWARD_CLAIM_CONFIRMED",
                            "Empty reward panel closed cleanly.",
                            baseDetail + "->closed",
                            null,
                            "REWARD_CLAIM_VERIFIED");
                    }
                    if (!isTimeout) return CustomSettleDecision.Continue();
                    return CustomSettleDecision.Unknown(500, "REWARD_CLAIM_UNVERIFIED",
                        "Empty reward panel remained open after reward_claim_all.", "REWARD_CLAIM_UNVERIFIED", baseDetail);
                }

                // Case 2 (E005-HF P0-2): Exact item-by-item and currency-by-currency delivery verification!
                // NEVER pass on partial currency (e.g. +1 gold out of 150 or missing soulstones) and NEVER
                // pass on global container stack delta when the target item vanished and an unrelated item arrived!
                int goldDelta = afterRew.gold - beforeRew.gold;
                int soulDelta = afterRew.soulstones - beforeRew.soulstones;
                bool goldExact = (goldDelta == beforeRew.expectedGoldGain);
                bool soulExact = (soulDelta == beforeRew.expectedSoulGain);

                long timeMoneyDelta = 0;
                string timeMoneyDetail = "";
                if (beforeRew.expectedTimeMoneyGain.HasValue)
                {
                    if (timeMoneyAfterTransfer == null
                        || !ReferenceEquals(beforeRew.timeMoneySave, timeMoneyAfterTransfer.timeMoneySave)
                        || !ReferenceEquals(beforeRew.timeMoneySave, afterRew.timeMoneySave))
                    {
                        return CustomSettleDecision.Unknown(500, "REWARD_CLAIM_UNVERIFIED",
                            "The active save became unavailable or changed after claiming time money.",
                            "REWARD_CLAIM_UNVERIFIED", baseDetail);
                    }
                    timeMoneyDelta = (long)timeMoneyAfterTransfer.timeMoney - beforeRew.timeMoney;
                    timeMoneyDetail = string.Format(", timeMoney={0}->{1}(delta={2}/{3})",
                        beforeRew.timeMoney, timeMoneyAfterTransfer.timeMoney, timeMoneyDelta, beforeRew.expectedTimeMoneyGain.Value);
                }
                bool timeMoneyExact = !beforeRew.expectedTimeMoneyGain.HasValue
                    || timeMoneyDelta == beforeRew.expectedTimeMoneyGain.Value;
                if (confirmOnly && timeMoneyExact)
                    timeMoneyExact = afterRew.timeMoney == timeMoneyAfterTransfer.timeMoney;

                int nonCurrRefGained = afterRew.matchingNonCurrencyRefsInPlayer - beforeRew.matchingNonCurrencyRefsInPlayer;
                bool allExpectedKeysDelivered = true;
                var keyDeficits = new List<string>();
                int expectedKeyTotalStack = 0;
                if (beforeRew.expectedNonCurrencyKeyStacks != null && beforeRew.expectedNonCurrencyKeyStacks.Count > 0)
                {
                    foreach (var kv in beforeRew.expectedNonCurrencyKeyStacks)
                    {
                        expectedKeyTotalStack += kv.Value;
                        int beforeKeyQty = 0;
                        int afterKeyQty = 0;
                        if (beforeRew.playerKeyStacks != null) beforeRew.playerKeyStacks.TryGetValue(kv.Key, out beforeKeyQty);
                        if (afterRew.playerKeyStacks != null) afterRew.playerKeyStacks.TryGetValue(kv.Key, out afterKeyQty);
                        int keyDelta = afterKeyQty - beforeKeyQty;
                        if (keyDelta < kv.Value)
                        {
                            allExpectedKeysDelivered = false;
                            if (beforeRew.publicRewardKeys.Contains(kv.Key))
                                keyDeficits.Add(kv.Key + "(expected>=" + kv.Value + ",actual=" + keyDelta + ")");
                            else if (!keyDeficits.Contains("unidentified")) keyDeficits.Add("unidentified");
                        }
                    }
                }
                if (beforeRew.nonCurrencyItemCount > 0 && expectedKeyTotalStack < beforeRew.nonCurrencyTotalStack)
                {
                    // Any unkeyed non-currency items must also be accounted for by exact object reference delivery.
                    if (nonCurrRefGained < beforeRew.nonCurrencyItemCount)
                    {
                        allExpectedKeysDelivered = false;
                        keyDeficits.Add("refs(expected>=" + beforeRew.nonCurrencyItemCount + ",actual=" + nonCurrRefGained + ")");
                    }
                }

                if (afterRew.rewardItemCount == 0 && !afterRew.rewardActive && goldExact && soulExact
                    && timeMoneyExact && allExpectedKeysDelivered)
                {
                    string okDetail = string.Format("{0}_gold={1}->{2}(+{3}/{4})_soul={5}->{6}(+{7}/{8})_refsGained={9}",
                        baseDetail,
                        beforeRew.gold, afterRew.gold, goldDelta, beforeRew.expectedGoldGain,
                        beforeRew.soulstones, afterRew.soulstones, soulDelta, beforeRew.expectedSoulGain,
                        nonCurrRefGained) + timeMoneyDetail;
                    return CustomSettleDecision.Succeeded(
                        CommandStatus.Succeeded,
                        "REWARD_CLAIM_CONFIRMED",
                        "All reward items and currencies verified exact-delivered and RewardInven closed: " + okDetail,
                        okDetail,
                        null,
                        "REWARD_CLAIM_VERIFIED");
                }

                var fullBag = RewardPartialInventoryFull(beforeRew, afterRew, goldDelta, soulDelta, timeMoneyDelta);
                if (fullBag != null && snap != null && snap.sessionId == before.sessionId && snap.sceneMode == "reward" &&
                    snap.rewardDetail != null && snap.rewardDetail.itemCount == afterRew.rewardItemCount &&
                    snap.inventoryFreeSlots == 0 && WorldStateReader.IsValidStateHash(snap.stateHash))
                    return fullBag;
                if (!isTimeout)
                {
                    return CustomSettleDecision.Continue();
                }

                bool someKeyDelivered = false;
                var rewardFacts = new List<string>();
                if (beforeRew.expectedGoldGain > 0 && goldDelta > 0)
                    rewardFacts.Add("gold_gain:" + goldDelta + "/" + beforeRew.expectedGoldGain);
                if (beforeRew.expectedSoulGain > 0 && soulDelta > 0)
                    rewardFacts.Add("soul_gain:" + soulDelta + "/" + beforeRew.expectedSoulGain);
                if (beforeRew.expectedTimeMoneyGain.GetValueOrDefault() > 0 && timeMoneyDelta > 0)
                    rewardFacts.Add("time_money_gain:" + timeMoneyDelta + "/" + beforeRew.expectedTimeMoneyGain.Value);
                if (beforeRew.expectedNonCurrencyKeyStacks != null)
                {
                    foreach (var kv in beforeRew.expectedNonCurrencyKeyStacks)
                    {
                        int bq = 0, aq = 0;
                        if (beforeRew.playerKeyStacks != null) beforeRew.playerKeyStacks.TryGetValue(kv.Key, out bq);
                        if (afterRew.playerKeyStacks != null) afterRew.playerKeyStacks.TryGetValue(kv.Key, out aq);
                        int kd = aq - bq;
                        if (kd > 0)
                        {
                            someKeyDelivered = true;
                            AddRewardFact(rewardFacts, beforeRew, "delivered:", kv.Key, kd);
                        }
                    }
                }
                bool initialBatchFullyDelivered = goldExact && soulExact && timeMoneyExact && allExpectedKeysDelivered;
                if (initialBatchFullyDelivered && rewardFacts.Count > 0) rewardFacts.Add("initial_batch_delivered");

                var rewardQuestions = new List<string>();
                if (initialBatchFullyDelivered && afterRew.rewardActive && afterRew.rewardItemCount > 0)
                {
                    // Alchemist's House pattern: original reward batch was delivered cleanly, while new item(s)
                    // subsequently appeared on the reward panel -> DO NOT retry reward_claim_all automatically;
                    // hand the newly appeared items back to PlayAgent as a fresh decision.
                    rewardQuestions.Add("new_reward_items_appeared_after_claim:count=" + afterRew.rewardItemCount);
                }
                else if (afterRew.rewardActive)
                {
                    rewardQuestions.Add("reward_panel_still_open:remaining=" + afterRew.rewardItemCount);
                }
                if (!initialBatchFullyDelivered)
                {
                    rewardQuestions.Add("delivery_incomplete");
                }

                bool anyPartialDelivery = initialBatchFullyDelivered
                    || afterRew.rewardItemCount < beforeRew.rewardItemCount
                    || goldDelta > 0 || soulDelta > 0 || timeMoneyDelta > 0 || nonCurrRefGained > 0 || someKeyDelivered;

                string diag = string.Format("remaining={0}/{1}, rewardActive={2}, goldDelta={3}/{4}, soulDelta={5}/{6}, allKeysOk={7}, deficits=[{8}]",
                    afterRew.rewardItemCount, beforeRew.rewardItemCount, afterRew.rewardActive,
                    goldDelta, beforeRew.expectedGoldGain, soulDelta, beforeRew.expectedSoulGain,
                    allExpectedKeysDelivered, string.Join(",", keyDeficits.ToArray())) + timeMoneyDetail;

                if (anyPartialDelivery)
                {
                    var partialDec = CustomSettleDecision.Unknown(
                        500,
                        "REWARD_CLAIM_PARTIAL",
                        initialBatchFullyDelivered && afterRew.rewardActive && afterRew.rewardItemCount > 0
                            ? "Initial reward batch fully delivered, but new reward item(s) appeared on panel; do not retry claim_all (" + diag + ")."
                            : "Reward claim only partially delivered (" + diag + ").",
                        "REWARD_CLAIM_PARTIAL",
                        baseDetail + " [" + diag + "]");
                    partialDec.riskTier = "IRREVERSIBLE";
                    if (rewardFacts.Count > 0 && rewardQuestions.Count > 0)
                        partialDec.evidenceType = "FACTORED_PARTIAL_EFFECT";
                    partialDec.provenFacts = rewardFacts;
                    partialDec.openQuestions = rewardQuestions;
                    partialDec.retryPolicy = "DO_NOT_RETRY_SAME_INTENT";
                    return partialDec;
                }

                var unverifiedDec = CustomSettleDecision.Unknown(
                    500,
                    "REWARD_CLAIM_UNVERIFIED",
                    "reward_claim_all returned without verified delivery of expected reward items/currencies (" + diag + ").",
                    "REWARD_CLAIM_UNVERIFIED",
                    baseDetail + " [" + diag + "]");
                unverifiedDec.riskTier = "IRREVERSIBLE";
                unverifiedDec.openQuestions = rewardQuestions;
                unverifiedDec.retryPolicy = "REOBSERVE_AND_DECIDE";
                return unverifiedDec;
            }, initVerif);
        }

        // Reconcile private stack identities internally. Even the grouping of
        // unidentified stacks by true key would disclose information to a client.
        internal static void AddRewardFact(List<string> facts, RewardClaimSnapshot before, string prefix, string key, int count)
        {
            if (before.publicRewardKeys.Contains(key))
                facts.Add(prefix + key + "x" + count);
            else if (!facts.Contains(prefix + "unidentified"))
                facts.Add(prefix + "unidentified");
        }

        internal static CustomSettleDecision RewardPartialInventoryFull(RewardClaimSnapshot before, RewardClaimSnapshot after,
            int goldDelta, int soulDelta, long timeMoneyDelta)
        {
            if (!after.rewardActive || !after.rewardContainerReadable || before.rewardPanel == null ||
                !ReferenceEquals(before.rewardPanel, after.rewardPanel) || after.inventoryFreeSlots != 0 ||
                after.rewardItemCount == 0 || after.currencyItemCount != 0 ||
                goldDelta != before.expectedGoldGain || soulDelta != before.expectedSoulGain ||
                timeMoneyDelta != before.expectedTimeMoneyGain.GetValueOrDefault() ||
                before.rewardStacks.Count != before.nonCurrencyItemCount ||
                after.rewardStacks.Count != after.rewardItemCount)
                return null;

            var delivered = new Dictionary<string, int>(before.expectedNonCurrencyKeyStacks, StringComparer.Ordinal);
            var facts = new List<string> { "REWARD_PARTIAL_INVENTORY_FULL", "inventory_free_slots:0" };
            foreach (var remaining in after.rewardStacks)
            {
                RewardStack original;
                if (!before.rewardStacks.TryGetValue(remaining.Key, out original) ||
                    remaining.Value.key != original.key || remaining.Value.quantity <= 0 ||
                    remaining.Value.quantity > original.quantity || string.IsNullOrEmpty(original.key))
                    return null;
                delivered[original.key] -= remaining.Value.quantity;
                AddRewardFact(facts, before, "remaining:", original.key, remaining.Value.quantity);
            }
            foreach (var key in before.playerKeyStacks.Keys.Union(after.playerKeyStacks.Keys).Union(delivered.Keys))
            {
                int expected;
                delivered.TryGetValue(key, out expected);
                if (expected < 0 || Quantity(after.playerKeyStacks, key) - Quantity(before.playerKeyStacks, key) != expected)
                    return null;
                if (expected > 0) AddRewardFact(facts, before, "delivered:", key, expected);
            }
            if (goldDelta <= 0 && soulDelta <= 0 && timeMoneyDelta <= 0 && !delivered.Values.Any(count => count > 0))
                return null;

            facts.Add("gold_gain:" + goldDelta);
            facts.Add("soul_gain:" + soulDelta);
            facts.Add("time_money_gain:" + timeMoneyDelta);
            var result = CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "REWARD_PARTIAL_INVENTORY_FULL",
                "Verified the delivered rewards. The bag is full and remaining rewards are still on the panel. Free a slot, then claim again.",
                "Verified " + after.rewardItemCount + " remaining reward stack(s).", null, "REWARD_PARTIAL_INVENTORY_FULL");
            result.riskTier = "IRREVERSIBLE";
            result.retryPolicy = "DO_NOT_RETRY_SAME_INTENT";
            result.provenFacts = facts;
            return result;
        }

        private static int Quantity(Dictionary<string, int> quantities, string key)
        {
            int quantity;
            return quantities.TryGetValue(key, out quantity) ? quantity : 0;
        }

        private static bool CreditsCurrency(string key)
        {
            return key == GameDataEditor.GDEItemKeys.Item_Misc_Gold ||
                key == GameDataEditor.GDEItemKeys.Item_Misc_Soul ||
                key == GameDataEditor.GDEItemKeys.Item_Misc_TimeMoney;
        }

        private static bool BlockedByFullBag(List<ItemBase> slots, ItemBase item, bool allowPartialStack)
        {
            // These native AddNewItem routes consume the source without using a bag slot.
            string key = item.itemkey;
            if (CreditsCurrency(key) || key == GameDataEditor.GDEItemKeys.Item_Misc_BlackironMoru ||
                key == GameDataEditor.GDEItemKeys.Item_Misc_ArtifactPlusInven ||
                key == GameDataEditor.GDEItemKeys.Item_Misc_VoiceRecording_0 ||
                key == GameDataEditor.GDEItemKeys.Item_Misc_Record_1 || key == GameDataEditor.GDEItemKeys.Item_Misc_Record_2 ||
                key == GameDataEditor.GDEItemKeys.Item_Misc_Record_3 || key == GameDataEditor.GDEItemKeys.Item_Misc_Record_4 ||
                key == GameDataEditor.GDEItemKeys.Item_Misc_Record_5 || key == GameDataEditor.GDEItemKeys.Item_Misc_Record_6 ||
                key == GameDataEditor.GDEItemKeys.Item_Misc_Record_7 || key == GameDataEditor.GDEItemKeys.Item_Misc_Record_8 ||
                key == GameDataEditor.GDEItemKeys.Item_Misc_Record_9)
                return false;
            if (slots == null || slots.Count == 0 || slots.Exists(slot => slot == null)) return false;
            int stackSpace = slots.Where(slot => slot.itemkey == key && slot.MaxStack > 1 && slot.MaxStack > slot.StackCount)
                .Sum(slot => Math.Max(0, slot.MaxStack - slot.StackCount));
            return stackSpace < (allowPartialStack ? 1 : item.StackCount);
        }

        private static WorldTriggerResult InventoryFull(WorldSnapshotDto before)
        {
            return WorldTriggerResult.Reject(409, "INVENTORY_FULL", "Free an inventory slot, then claim the remaining item(s).", before);
        }

        private WorldTriggerResult ExecRewardClaimItem(WorldSnapshotDto before, CommandPayload p)
        {
            if (!ReferenceEquals(anvilRelicReward, null))
            {
                var anvilClaim = TryClaimAnvilRelic(before, p.itemIndex, false);
                if (anvilClaim != null) return anvilClaim;
            }
            RewardInven ui = WorldStateReader.FindActive<RewardInven>();
            if (ui == null || ui.MyInven == null || ui.MyInven.InventoryItems == null)
            {
                return WorldTriggerResult.Reject(409, "REWARD_NOT_ACTIVE", "RewardInven is not active.", before);
            }
            if (!p.itemIndex.HasValue || p.itemIndex.Value < 0 || p.itemIndex.Value >= ui.MyInven.InventoryItems.Count)
            {
                return WorldTriggerResult.Reject(400, "INVALID_ITEM_INDEX", "Reward item index out of range.", before);
            }
            ItemBase item = ui.MyInven.InventoryItems[p.itemIndex.Value];
            if (item == null) return WorldTriggerResult.Reject(409, "EMPTY_REWARD_SLOT", "Reward item slot is empty.", before);
            return ClaimSingleItem(before, ui.MyInven, p.itemIndex.Value, item, "REWARD_ITEM_CLAIMED",
                "REWARD_ITEM_CLAIM_UNVERIFIED");
        }

        internal const string AbandonRewards = "abandon_remaining";

        internal static bool CanResolveRewardCancel(WorldSnapshotDto before, CommandRequest request)
        {
            string mode = request.payload == null ? null : request.payload.mode;
            return before.sceneMode == "reward" && before.rewardDetail != null &&
                before.rewardDetail.cancelConfirmOpen && before.rewardDetail.confirmOnly != true &&
                before.endgameInputInstance != 0 && WorldStateReader.IsValidStateHash(request.expectedStateHash) &&
                request.expectedStateHash == before.stateHash &&
                ((request.commandType == "world_cancel_ui" && string.IsNullOrEmpty(mode)) ||
                 (request.commandType == "reward_close" && mode == AbandonRewards && before.rewardDetail.itemCount > 0)) &&
                before.availableWorldActions.Exists(a => a != null && a.enabled && a.commandType == request.commandType);
        }

        internal static bool RewardCancelChanged(WorldSnapshotDto before, WorldSnapshotDto latest)
        {
            var prev = before.rewardDetail;
            var next = latest.rewardDetail;
            return latest.sceneMode == "reward" && before.endgameInputInstance != 0 &&
                latest.endgameInputInstance == before.endgameInputInstance &&
                !string.IsNullOrEmpty(before.sessionId) && before.sessionId == latest.sessionId &&
                next != null && next.confirmOnly != true && prev.cancelConfirmOpen != next.cancelConfirmOpen &&
                prev.itemCount > 0 && prev.itemCount == next.itemCount && prev.items.Count == prev.itemCount &&
                next.items.Count == next.itemCount && prev.items.Zip(next.items, (a, b) =>
                    a != null && b != null && a.index == b.index && a.key == b.key &&
                    a.stackCount == b.stackCount && a.stackCount > 0).All(same => same);
        }

        private WorldTriggerResult ExecRewardClose(WorldSnapshotDto before, bool abandon = false)
        {
            RewardInven ui = SingleActiveReward();
            var reward = before.rewardDetail;
            if (ui == null || reward == null || ui.GetInstanceID() != before.endgameInputInstance ||
                ui.CancelWindow == null || ui.CancelWindow.activeSelf != reward.cancelConfirmOpen ||
                ui.MyInven == null || ui.MyInven.InventoryItems == null || !ui.GetThisActive_NonUI ||
                ui.MyInven.InventoryItems.Count(x => x != null) != reward.itemCount)
                return WorldTriggerResult.Reject(409, "REWARD_NOT_ACTIVE", "Reward owner or items changed.", before);

            var inventory = ui.MyInven;
            var items = inventory.InventoryItems.ToArray();
            if (reward.cancelConfirmOpen)
            {
                var button = WorldStateReader.RewardCancelButton(ui, abandon);
                if (button == null)
                    return WorldTriggerResult.Reject(409, "REWARD_CONFIRM_CHANGED", "Confirmation changed.", before);
                button.onClick.Invoke();
            }
            else ui.Delete();

            if (!abandon && reward.itemCount > 0)
                return VerifyTransition(before, "RewardInven.Delete",
                    reward.cancelConfirmOpen ? "REWARD_CONFIRM_DISMISSED" : "REWARD_CONFIRM_OPENED",
                    "REWARD_CONFIRM_UNVERIFIED", "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                    latest => RewardCancelChanged(before, latest) && ReferenceEquals(SingleActiveReward(), ui) &&
                        ReferenceEquals(ui.MyInven, inventory) && inventory.InventoryItems != null &&
                        inventory.InventoryItems.Count == items.Length &&
                        items.Zip(inventory.InventoryItems, (a, b) => ReferenceEquals(a, b)).All(same => same));

            return VerifyTransition(before, abandon ? "RewardCancel.SelfDestroy" : "RewardInven.Delete",
                abandon ? "REWARD_ABANDONED" : "REWARD_CLOSED", "REWARD_CLOSE_UNVERIFIED",
                abandon ? "IRREVERSIBLE" : "REVERSIBLE", abandon ? "DO_NOT_RETRY_SAME_INTENT" : "REOBSERVE_AND_DECIDE",
                latest => !WindowActive(ui) && latest.sceneMode != "reward" && latest.sessionId == before.sessionId,
                new List<string> { "ui_closed:RewardInven" });
        }
    }
}
