using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using GameDataEditor;
using RecordKeys = I2.Loc.ScriptRecordLocalization.RecordKeys;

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
            var special = beforeRew.special;
            if (special != null && !special.CanVerify)
                return WorldTriggerResult.Reject(409, "ITEM_DELIVERY_UNAVAILABLE",
                    "Cannot verify the special reward on the active run or save.", before);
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
            RewardClaimSnapshot afterTransfer = null;
            bool specialDelivered = special == null;
            try
            {
                // Match the native E action. An empty panel destroys itself. No second Delete.
                if (confirmOnly) creditWindow.MyInven.ToInventory();
                else routePrimitives.InvokeRewardClaimAllRaw();
                if (beforeRew.expectedTimeMoneyGain.HasValue || special != null)
                {
                    // Credit and special effects are synchronous. Later unrelated changes cannot establish delivery.
                    afterTransfer = routePrimitives.ReadRewardClaimState(null);
                    if (special != null && afterTransfer != null)
                        specialDelivered = special.Delivered(afterTransfer.run, afterTransfer.timeMoneySave as NewSaveData);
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
            if (special != null) baseDetail += ",special=" + special.Count;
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
                    if (afterTransfer == null
                        || !ReferenceEquals(beforeRew.timeMoneySave, afterTransfer.timeMoneySave)
                        || !ReferenceEquals(beforeRew.timeMoneySave, afterRew.timeMoneySave))
                    {
                        return CustomSettleDecision.Unknown(500, "REWARD_CLAIM_UNVERIFIED",
                            "The active save became unavailable or changed after claiming time money.",
                            "REWARD_CLAIM_UNVERIFIED", baseDetail);
                    }
                    timeMoneyDelta = (long)afterTransfer.timeMoney - beforeRew.timeMoney;
                    timeMoneyDetail = string.Format(", timeMoney={0}->{1}(delta={2}/{3})",
                        beforeRew.timeMoney, afterTransfer.timeMoney, timeMoneyDelta, beforeRew.expectedTimeMoneyGain.Value);
                }
                bool timeMoneyExact = !beforeRew.expectedTimeMoneyGain.HasValue
                    || timeMoneyDelta == beforeRew.expectedTimeMoneyGain.Value;
                if (confirmOnly && timeMoneyExact)
                    timeMoneyExact = afterRew.timeMoney == afterTransfer.timeMoney;
                bool specialExact = special == null || (specialDelivered &&
                    special.Delivered(afterRew.run, afterRew.timeMoneySave as NewSaveData));

                int nonCurrRefGained = afterRew.matchingNonCurrencyRefsInPlayer - beforeRew.matchingNonCurrencyRefsInPlayer;
                bool sameBag = beforeRew.nonCurrencyItemCount == 0 ||
                    (ReferenceEquals(beforeRew.run, afterRew.run) && ReferenceEquals(beforeRew.partySlots, afterRew.partySlots));
                bool allExpectedKeysDelivered = sameBag &&
                    (long)afterRew.invTotalStack - beforeRew.invTotalStack == beforeRew.nonCurrencyTotalStack;
                var keyDeficits = new List<string>();
                if (!allExpectedKeysDelivered) keyDeficits.Add(sameBag ? "quantity_mismatch" : "inventory_changed");
                var expected = beforeRew.expectedNonCurrencyKeyStacks;
                foreach (var key in beforeRew.playerKeyStacks.Keys.Union(afterRew.playerKeyStacks.Keys).Union(expected.Keys))
                {
                    int amount = Quantity(expected, key);
                    int delta = Quantity(afterRew.playerKeyStacks, key) - Quantity(beforeRew.playerKeyStacks, key);
                    if (delta == amount) continue;
                    allExpectedKeysDelivered = false;
                    if (beforeRew.publicRewardKeys.Contains(key))
                        keyDeficits.Add(key + "(expected=" + amount + ",actual=" + delta + ")");
                    else if (!keyDeficits.Contains("unidentified")) keyDeficits.Add("unidentified");
                }
                if (expected.Values.Sum() < beforeRew.nonCurrencyTotalStack)
                {
                    // Any unkeyed non-currency items must also be accounted for by exact object reference delivery.
                    if (nonCurrRefGained < beforeRew.nonCurrencyItemCount)
                    {
                        allExpectedKeysDelivered = false;
                        keyDeficits.Add("refs(expected>=" + beforeRew.nonCurrencyItemCount + ",actual=" + nonCurrRefGained + ")");
                    }
                }

                if (afterRew.rewardItemCount == 0 && !afterRew.rewardActive && goldExact && soulExact
                    && timeMoneyExact && specialExact && allExpectedKeysDelivered)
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

                var fullBag = sameBag && specialExact
                    ? RewardPartialInventoryFull(beforeRew, afterRew, goldDelta, soulDelta, timeMoneyDelta) : null;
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
                if (special != null && specialExact) rewardFacts.Add("special_rewards_delivered:" + special.Count);
                bool initialBatchFullyDelivered = goldExact && soulExact && timeMoneyExact && specialExact && allExpectedKeysDelivered;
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
                    || (special != null && specialExact)
                    || afterRew.rewardItemCount < beforeRew.rewardItemCount
                    || goldDelta > 0 || soulDelta > 0 || timeMoneyDelta > 0 || nonCurrRefGained > 0 || someKeyDelivered;

                string diag = string.Format("remaining={0}/{1}, rewardActive={2}, goldDelta={3}/{4}, soulDelta={5}/{6}, allKeysOk={7}, deficits=[{8}]",
                    afterRew.rewardItemCount, beforeRew.rewardItemCount, afterRew.rewardActive,
                    goldDelta, beforeRew.expectedGoldGain, soulDelta, beforeRew.expectedSoulGain,
                    allExpectedKeysDelivered, string.Join(",", keyDeficits.ToArray())) + timeMoneyDetail;
                if (special != null) diag += ", specialDelivered=" + specialExact;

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
            if ((long)after.invTotalStack - before.invTotalStack != delivered.Values.Sum()) return null;
            if (before.special != null) facts.Add("special_rewards_delivered:" + before.special.Count);
            else if (goldDelta <= 0 && soulDelta <= 0 && timeMoneyDelta <= 0 && !delivered.Values.Any(count => count > 0))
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

        // InventoryManager.AddNewItem calls RecordUnlock with these identifiers,
        // not the item keys. Unknown Record_* keys still require bag delivery.
        internal static string RewardRecordKey(string key)
        {
            if (key == GDEItemKeys.Item_Misc_Record_1) return RecordKeys.ProjectProgress_Key;
            if (key == GDEItemKeys.Item_Misc_Record_2) return RecordKeys.Project2_Key;
            if (key == GDEItemKeys.Item_Misc_Record_3) return RecordKeys.WarmDay_Key;
            if (key == GDEItemKeys.Item_Misc_Record_4) return RecordKeys.With66as7JWI_Key;
            if (key == GDEItemKeys.Item_Misc_Record_5) return RecordKeys.OldPicture_Key;
            if (key == GDEItemKeys.Item_Misc_Record_6) return RecordKeys.LucyDiary_Key;
            if (key == GDEItemKeys.Item_Misc_Record_7) return RecordKeys.Betrayal_Key;
            if (key == GDEItemKeys.Item_Misc_Record_8) return RecordKeys.OldDiary_Key;
            if (key == GDEItemKeys.Item_Misc_Record_9) return RecordKeys.News_Key;
            return null;
        }

        private static bool IsSpecialReward(string key)
        {
            return key == GDEItemKeys.Item_Misc_BlackironMoru || key == GDEItemKeys.Item_Misc_ArtifactPlusInven ||
                key == GDEItemKeys.Item_Misc_VoiceRecording_0 || RewardRecordKey(key) != null;
        }

        // Bind the actual source slots before ToInventory. Closing a panel alone
        // cannot prove delivery, especially for an already unlocked record.
        internal sealed class SpecialRewardDelivery
        {
            private readonly List<ItemBase> source;
            private readonly Dictionary<int, ItemBase> tracked = new Dictionary<int, ItemBase>();
            private readonly TempSaveData run;
            private readonly NewSaveData save;
            private readonly int initialPlus;
            private readonly int initialSlots;
            private readonly HashSet<string> records = new HashSet<string>(StringComparer.Ordinal);
            private bool anvil;
            private int extraSlots;

            internal SpecialRewardDelivery(List<ItemBase> source, TempSaveData run, NewSaveData save)
            {
                this.source = source;
                this.run = run;
                this.save = save;
                initialPlus = run != null ? run.ArkPassivePlus : 0;
                initialSlots = run != null && run.Passive_Itembase != null ? run.Passive_Itembase.Count : -1;
            }

            internal void Track(int index)
            {
                var item = source[index];
                tracked.Add(index, item);
                if (item.itemkey == GDEItemKeys.Item_Misc_BlackironMoru) anvil = true;
                // One AddNewItem call per source, irrespective of StackCount.
                else if (item.itemkey == GDEItemKeys.Item_Misc_ArtifactPlusInven) extraSlots += 2;
                else if (item.itemkey != GDEItemKeys.Item_Misc_VoiceRecording_0)
                    records.Add(RewardRecordKey(item.itemkey));
                // VoiceRecording_0 is consumed without calling RecordUnlock.
            }

            internal int Count { get { return tracked.Count; } }

            internal bool CanVerify
            {
                get
                {
                    return run != null && (extraSlots == 0 || initialSlots >= 0) &&
                        (records.Count == 0 || (save != null && save.unlockList.UnlockRecord != null));
                }
            }

            internal bool Delivered(TempSaveData currentRun, NewSaveData currentSave)
            {
                if (!CanVerify || !ReferenceEquals(currentRun, run) || (anvil && !run.CampAnvilPlus)) return false;
                if (extraSlots != 0 && (!run.ArkKeyOn || run.Passive_Itembase == null ||
                    run.ArkPassivePlus - initialPlus != extraSlots || run.Passive_Itembase.Count - initialSlots != extraSlots))
                    return false;
                if (records.Count != 0 && (!ReferenceEquals(save, currentSave) ||
                    !records.All(key => save.unlockList.UnlockRecord.Contains(key)))) return false;
                foreach (var pair in tracked)
                    if (pair.Key >= source.Count || source[pair.Key] != null ||
                        source.Exists(item => ReferenceEquals(item, pair.Value))) return false;
                return true;
            }
        }

        internal static bool AllRewardsBlockedByFullBag(List<ItemBase> slots, List<ItemBase> rewards)
        {
            return rewards != null && rewards.Exists(item => item != null) &&
                rewards.TrueForAll(item => item == null || BlockedByFullBag(slots, item, true));
        }

        internal static bool BlockedByFullBag(List<ItemBase> slots, ItemBase item, bool allowPartialStack)
        {
            return slots != null && slots.Count > 0 && !CreditsCurrency(item.itemkey) && !IsSpecialReward(item.itemkey) &&
                LacksBagSpace(slots, item.itemkey, allowPartialStack ? 1 : item.StackCount);
        }

        private static bool LacksBagSpace(List<ItemBase> slots, string key, int needed)
        {
            if (slots == null) return false;
            foreach (var slot in slots)
            {
                if (slot == null) return false;
                if (slot.itemkey == key && slot.MaxStack > 1 && slot.MaxStack > slot.StackCount)
                    needed -= slot.MaxStack - slot.StackCount;
                if (needed <= 0) return false;
            }
            return needed > 0;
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
            if (IsSpecialReward(item.itemkey))
                return ClaimSpecialReward(before, ui.MyInven, p.itemIndex.Value, item);
            return ClaimSingleItem(before, ui.MyInven, p.itemIndex.Value, item, "REWARD_ITEM_CLAIMED",
                "REWARD_ITEM_CLAIM_UNVERIFIED");
        }

        internal static WorldTriggerResult ClaimSpecialReward(WorldSnapshotDto before, InventoryManager source, int index, ItemBase item)
        {
            var bag = PartyInventory.InvenM;
            var manager = SaveManager.savemanager;
            var special = new SpecialRewardDelivery(source.InventoryItems, PlayData.TSavedata, manager != null ? manager._NowData : null);
            special.Track(index);
            if (bag == null || bag.InventoryItems == null || source == bag || item.StackCount <= 0 || !special.CanVerify)
                return WorldTriggerResult.Reject(409, "ITEM_DELIVERY_UNAVAILABLE", "Cannot verify this special reward.", before);

            Func<bool> delivered = () => special.Delivered(PlayData.TSavedata,
                SaveManager.savemanager != null ? SaveManager.savemanager._NowData : null);
            bool accepted = bag.AddNewItem(item);
            if (accepted) source.DelItem(index);
            bool observed = accepted && delivered();
            return VerifyTransition(before, "Transfer special reward from slot " + index,
                "REWARD_ITEM_CLAIMED", "REWARD_ITEM_CLAIM_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT",
                latest => observed && latest.sessionId == before.sessionId && bag != null &&
                    ReferenceEquals(bag, PartyInventory.InvenM) && delivered(),
                new List<string> { "REWARD_ITEM_CLAIMED", "source_slot_emptied:" + index, "special_rewards_delivered:1" });
        }

        internal const string AbandonRewards = "abandon_remaining";

        internal static bool CanResolveRewardCancel(WorldSnapshotDto before, CommandRequest request)
        {
            string mode = request.payload == null ? null : request.payload.mode;
            if (request.payload != null && typeof(CommandPayload).GetProperties().Any(
                field => field.Name != "mode" && field.GetValue(request.payload, null) != null)) return false;
            return before.sceneMode == "reward" && before.rewardDetail != null &&
                before.rewardDetail.cancelConfirmOpen && before.rewardDetail.confirmOnly != true &&
                before.endgameInputInstance != 0 && WorldStateReader.IsValidStateHash(request.expectedStateHash) &&
                request.expectedStateHash == before.stateHash &&
                ((request.commandType == "world_cancel_ui" && mode == null) ||
                 (request.commandType == "reward_close" && mode == AbandonRewards && before.rewardDetail.itemCount > 0)) &&
                before.availableWorldActions.Exists(a => a != null && a.enabled && string.IsNullOrEmpty(a.blockedReason) &&
                    a.commandType == request.commandType && a.payload != null &&
                    (mode == null ? a.payload.Count == 0 : a.payload.Count == 1 && a.payload.ContainsKey("mode") &&
                        Equals(a.payload["mode"], mode)));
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
