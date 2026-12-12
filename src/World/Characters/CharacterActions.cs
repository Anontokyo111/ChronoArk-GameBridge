using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        private WorldTriggerResult ExecOpenCharStat(WorldSnapshotDto before)
        {
            if (UIManager.inst == null) return WorldTriggerResult.Reject(409, "UI_MANAGER_UNAVAILABLE", "UIManager is unavailable.", before);
            UIManager.CharstatOpen();
            return VerifyTransition(before, "CharstatOpen", "CHAR_STAT_OPENED", "CHAR_STAT_OPEN_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                latest => latest.sceneMode == "char_stat" && latest.charStat != null,
                new List<string> { "ui_opened:CharStatV4" });
        }

        private WorldTriggerResult ExecCharStatSelectChar(WorldSnapshotDto before, CommandPayload p)
        {
            CharStatV4 ui = WorldStateReader.FindActive<CharStatV4>();
            if (ui == null || before.sceneMode != "char_stat")
                return WorldTriggerResult.Reject(409, "CHAR_STAT_NOT_ACTIVE", "CharStatV4 is not active.", before);
            int idx = p.charIndex.HasValue ? p.charIndex.Value : 0;
            CharFace face = ResolvePartyFace(ui, idx);
            if (face == null)
            {
                return WorldTriggerResult.Reject(400, "INVALID_CHAR_INDEX", "Character face index out of range.", before);
            }
            Character target = face.AllyCharacter.Info;
            if (ItemObject.itemBeingDragged != null && ItemObject.itemBeingDragged.DragItemData != null)
                return WorldTriggerResult.Reject(409, "ITEM_DRAG_ACTIVE", "Finish dragging the item before switching tabs.", before);
            face.Click();
            return VerifyTransition(before, "charStat_select=" + idx, "CHAR_STAT_SELECTED", "CHAR_STAT_SELECT_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                latest =>
                {
                    if (!WindowActive(ui) || ui.Destoryed || latest.sceneMode != "char_stat") return false;
                    CharFace selected = ReadSelectedPartyFace(ui);
                    return IsCharStatSelectionObserved(latest, idx, target,
                        selected != null ? selected.AllyCharacter.Info : null);
                },
                new List<string> { "char_stat_selected:" + idx });
        }

        internal static bool IsCharStatSelectionObserved(WorldSnapshotDto latest, int partyIndex,
            object targetCharacter, object selectedCharacter)
        {
            return latest.sceneMode == "char_stat" && latest.charStat != null
                && latest.charStat.selectedPage == "character"
                && latest.charStat.selectedCharIndex == partyIndex
                && targetCharacter != null && ReferenceEquals(targetCharacter, selectedCharacter);
        }

        private WorldTriggerResult ExecCharStatLevelUp(WorldSnapshotDto before, CommandPayload p, string commandId)
        {
            if (levelUpPrimitives.IsInBattle())
            {
                return WorldTriggerResult.Reject(409, "CANNOT_LEVEL_UP_IN_BATTLE", "Cannot level up characters while in battle.", before);
            }
            if (!levelUpPrimitives.IsCharStatActive())
            {
                return WorldTriggerResult.Reject(409, "CHAR_STAT_NOT_ACTIVE", "CharStatV4 is not active.", before);
            }

            // Duplicate-charge protection independent of commandId: block new upgrades while a prior upgrade is pending or unknown!
            if (pendingUpgrade != null)
            {
                if (string.Equals(pendingUpgrade.phase, "UPGRADE_UNKNOWN", StringComparison.Ordinal))
                {
                    return WorldTriggerResult.Reject(409, "UPGRADE_RECONCILIATION_REQUIRED",
                        "Previous upgrade (" + pendingUpgrade.originCommandId + " on char " + pendingUpgrade.charIndex + ") has unknown outcome; cannot charge soulstones again without reconciliation.",
                        before,
                        new CommandVerificationDto { lifecyclePhase = "UPGRADE_UNKNOWN" });
                }

                SkillSelectModalObservation liveObs = levelUpPrimitives.InspectSkillSelectionModal();
                string attrReason;
                if (IsAttributedUpgradeModal(liveObs, before, pendingUpgrade, out attrReason))
                {
                    pendingUpgrade.phase = "UPGRADE_READY";
                }
                return WorldTriggerResult.Reject(409, "UPGRADE_ALREADY_PENDING",
                    string.Format("Upgrade already pending for charIndex={0} (originCommandId={1}, phase={2}, skillChoices={3}/{4}); resolve pending skill selection before leveling up again.",
                        pendingUpgrade.charIndex, pendingUpgrade.originCommandId, pendingUpgrade.phase,
                        pendingUpgrade.completedSkillSelections, pendingUpgrade.expectedSkillSelections),
                    before,
                    new CommandVerificationDto { lifecyclePhase = pendingUpgrade.phase });
            }

            SkillSelectModalObservation preObs = levelUpPrimitives.InspectSkillSelectionModal();
            if (preObs != null && (preObs.selectSkillOpen || preObs.unrelatedModalOpen))
            {
                return WorldTriggerResult.Reject(409, "UPGRADE_MODAL_PENDING",
                    "A skill-selection or blocking modal (" + (preObs.selectSkillOpen ? "SelectSkillList" : (preObs.unrelatedModalType ?? "modal")) + ") is already active; resolve it before leveling up.",
                    before);
            }
            if (!levelUpPrimitives.IsFieldEffectQueueReady())
            {
                return WorldTriggerResult.Reject(409, "FIELD_SYSTEM_UNAVAILABLE",
                    "FieldSystem.EffectDelays is unavailable; native CharFace.Upgrade() cannot queue skill selection.",
                    before);
            }

            LevelUpTargetSnapshot target;
            string resolveErrorCode;
            string resolveErrorMessage;
            if (!levelUpPrimitives.TryResolveTarget(p.charIndex, out target, out resolveErrorCode, out resolveErrorMessage) || target == null)
            {
                int status = string.Equals(resolveErrorCode, "INVALID_CHAR_INDEX", StringComparison.Ordinal) ? 400 : 409;
                return WorldTriggerResult.Reject(status, resolveErrorCode ?? "NO_CHAR_SELECTED",
                    resolveErrorMessage ?? "Cannot confirm target character for upgrade.", before);
            }

            if (target.isLucy || !target.hasValidCharacter)
            {
                return WorldTriggerResult.Reject(409, "INVALID_CHAR_STATE", "Target face is not a valid upgradeable party member.", before);
            }
            if (target.level >= target.maxLevel)
            {
                return WorldTriggerResult.Reject(409, "MAX_LEVEL_REACHED",
                    "Character is already at max level (" + target.level + "/" + target.maxLevel + ").", before);
            }
            if (target.upgradeStoneCost <= 0)
            {
                return WorldTriggerResult.Reject(409, "UPGRADE_NOT_AVAILABLE",
                    "Character upgrade soulstone cost is unavailable or non-positive (" + target.upgradeStoneCost + ").", before);
            }
            if (target.currentSoul < target.upgradeStoneCost)
            {
                return WorldTriggerResult.Reject(409, "INSUFFICIENT_SOULSTONES",
                    "Insufficient soulstones: have " + target.currentSoul + ", need " + target.upgradeStoneCost + ".", before);
            }

            // Stage A (UPGRADE_TRIGGERED): Execute native CharFace.Upgrade() and verify resource/level/queue postconditions.
            NativeLevelUpExecOutcome outcome = levelUpPrimitives.InvokeNativeUpgradeRaw(target);
            if (!outcome.invokedCleanly)
            {
                if (!outcome.sideEffectPossible)
                {
                    return WorldTriggerResult.Reject(409, outcome.errorCode ?? "UPGRADE_FAILED",
                        outcome.message ?? "Native upgrade could not start.", before);
                }
                pendingUpgrade = new PendingUpgradeState
                {
                    originCommandId = commandId,
                    charIndex = target.resolvedIndex,
                    charKey = target.charKey,
                    beforeLevel = target.level,
                    afterLevel = outcome.afterLevel,
                    soulCost = target.upgradeStoneCost,
                    expectedSkillSelections = 1,
                    completedSkillSelections = 0,
                    baselineSkillCount = target.skillCount,
                    phase = "UPGRADE_UNKNOWN",
                    faultDetail = outcome.message
                };
                return WorldTriggerResult.OutcomeUnknown(500, outcome.errorCode ?? "UPGRADE_EXCEPTION",
                    outcome.message ?? "Native CharFace.Upgrade() threw after possible side effect.", before,
                    new CommandVerificationDto { accepted = true, executed = true, effectObserved = false, lifecyclePhase = "UPGRADE_UNKNOWN" });
            }

            int lvDelta = outcome.afterLevel - target.level;
            int soulSpent = target.currentSoul - outcome.afterSoul;
            int inputSoulDelta = outcome.afterInputSoul - target.inputSoul;
            bool skillSelectQueuedOrOpen = (outcome.afterDelayQueueCount > target.delayQueueCount) || outcome.selectSkillModalOpen;

            if (lvDelta == 0 && soulSpent == 0 && inputSoulDelta == 0 && !skillSelectQueuedOrOpen)
            {
                return WorldTriggerResult.Reject(409, "UPGRADE_REJECTED_BY_NATIVE",
                    "Native CharFace.Upgrade() returned without modifying level, soulstones, or skill selection queue.", before);
            }

            if (lvDelta != 1 || soulSpent != target.upgradeStoneCost || inputSoulDelta != target.upgradeStoneCost || !skillSelectQueuedOrOpen)
            {
                pendingUpgrade = new PendingUpgradeState
                {
                    originCommandId = commandId,
                    charIndex = target.resolvedIndex,
                    charKey = target.charKey,
                    beforeLevel = target.level,
                    afterLevel = outcome.afterLevel,
                    soulCost = target.upgradeStoneCost,
                    expectedSkillSelections = 1,
                    completedSkillSelections = 0,
                    baselineSkillCount = target.skillCount,
                    phase = "UPGRADE_UNKNOWN",
                    faultDetail = "UPGRADE_POSTCONDITION_MISMATCH"
                };
                return WorldTriggerResult.OutcomeUnknown(500, "UPGRADE_POSTCONDITION_MISMATCH",
                    string.Format("Native CharFace.Upgrade() postcondition mismatch: lv {0}->{1}, soul {2}->{3} (cost {4}), inputSoul {5}->{6}, skillSelectQueuedOrOpen={7}.",
                        target.level, outcome.afterLevel, target.currentSoul, outcome.afterSoul, target.upgradeStoneCost,
                        target.inputSoul, outcome.afterInputSoul, skillSelectQueuedOrOpen),
                    before,
                    new CommandVerificationDto { accepted = true, executed = true, effectObserved = false, lifecyclePhase = "UPGRADE_UNKNOWN" });
            }

            // Difficulty 2 (SaveManager.Difficalty == 2) upgrading to LV 2 enqueues TWO I_OtherSkillSelect coroutines (IL verified).
            int expectedChoices = (target.difficulty == 2 && outcome.afterLevel == 2) ? 2 : 1;
            PendingUpgradeState activePending = new PendingUpgradeState
            {
                originCommandId = commandId,
                charIndex = target.resolvedIndex,
                charKey = target.charKey,
                targetNativeHandle = target.nativeHandle,
                sessionId = before.sessionId,
                charStatGeneration = before.charStatGeneration,
                passiveUnlockInstanceId = outcome.passiveUnlockModalOpen ? outcome.passiveUnlockInstanceId : null,
                beforeLevel = target.level,
                afterLevel = outcome.afterLevel,
                soulCost = target.upgradeStoneCost,
                expectedSkillSelections = expectedChoices,
                completedSkillSelections = 0,
                baselineSkillCount = target.skillCount,
                phase = "UPGRADE_TRIGGERED"
            };
            pendingUpgrade = activePending;

            string baseDetail = string.Format("char={0}_lv={1}->{2}_soul={3}->{4}_maxHp={5}->{6}_expectedChoices={7}",
                target.resolvedIndex, target.level, outcome.afterLevel, target.currentSoul, outcome.afterSoul,
                target.maxHp, outcome.afterMaxHp, expectedChoices);

            // Stage A -> Stage B (UPGRADE_READY): Wait for an interactable SelectSkillList explicitly
            // attributed to THIS upgrade (CharFace.SkillAdd delegate bound to target char & unconsumed modalInstanceId).
            // Unrelated modals OR same-type SelectSkillList modals from another source/character MUST NOT claim ready!
            var initVerif = new CommandVerificationDto
            {
                accepted = true,
                executed = true,
                effectObserved = false,
                evidenceType = "NONE_UNVERIFIED",
                lifecyclePhase = "UPGRADE_TRIGGERED"
            };
            return WorldTriggerResult.PendingEvaluation(before, baseDetail, (snap, isTimeout) =>
            {
                var passive = MatchUpgradePassiveUnlock(snap, activePending, baseDetail);
                if (passive != null) return passive;

                SkillSelectModalObservation obs = levelUpPrimitives.InspectSkillSelectionModal();
                string mismatchReason;
                if (IsAttributedUpgradeModal(obs, snap, activePending, out mismatchReason) && snap != null)
                {
                    activePending.phase = "UPGRADE_READY";
                    return CustomSettleDecision.Succeeded(
                        CommandStatus.SucceededAwaitingModalChoice,
                        "UPGRADE_READY",
                        "Upgrade triggered and attributed SelectSkillList (" + obs.modalInstanceId + ") is ready for choice 1/" + activePending.expectedSkillSelections + ": " + baseDetail,
                        baseDetail + "_modal=" + obs.modalInstanceId + "_options=" + obs.interactableOptionCount,
                        "SelectSkillList",
                        "UPGRADE_MODAL_ATTRIBUTED");
                }
                if (isTimeout)
                {
                    // Keep activePending armed in UPGRADE_TRIGGERED so duplicate char_stat_level_up requests are rejected!
                    string why = !string.IsNullOrEmpty(mismatchReason)
                        ? mismatchReason
                        : ((obs != null && obs.unrelatedModalOpen)
                            ? ("unrelated modal active (" + (obs.unrelatedModalType ?? "unknown") + ") instead of attributed SelectSkillList")
                            : "attributed SelectSkillList did not appear with interactable options within settle window");
                    return CustomSettleDecision.Unknown(
                        504,
                        "UPGRADE_SKILL_SELECT_PENDING",
                        "Upgrade resources deducted (UPGRADE_TRIGGERED), but attributed skill selection is not ready: " + why + ". Do not re-submit char_stat_level_up.",
                        "UPGRADE_TRIGGERED",
                        baseDetail);
                }
                return CustomSettleDecision.Continue();
            }, initVerif);
        }

        private static bool IsAttributedUpgradeModal(
            SkillSelectModalObservation obs,
            WorldSnapshotDto snap,
            PendingUpgradeState activePending,
            out string mismatchReason)
        {
            mismatchReason = null;
            if (activePending == null)
            {
                mismatchReason = "no pending upgrade";
                return false;
            }
            if (obs == null || !obs.selectSkillOpen)
            {
                if (obs != null && obs.unrelatedModalOpen)
                {
                    mismatchReason = "unrelated modal active (" + (obs.unrelatedModalType ?? "unknown") + ")";
                }
                return false;
            }
            if (obs.optionCount <= 0 || obs.interactableOptionCount <= 0)
            {
                mismatchReason = "SelectSkillList has no interactable options";
                return false;
            }
            if (snap != null && !string.Equals(snap.sceneMode, "select_skill", StringComparison.Ordinal))
            {
                mismatchReason = "sceneMode is '" + (snap.sceneMode ?? "null") + "' instead of 'select_skill'";
                return false;
            }
            if (string.IsNullOrEmpty(obs.modalInstanceId))
            {
                mismatchReason = "SelectSkillList is missing modalInstanceId attribution";
                return false;
            }
            if (activePending.consumedModalInstanceIds != null && activePending.consumedModalInstanceIds.Contains(obs.modalInstanceId))
            {
                mismatchReason = "SelectSkillList modalInstanceId '" + obs.modalInstanceId + "' was already consumed by a prior choice";
                return false;
            }
            if (!obs.isCharFaceSkillAddBound)
            {
                mismatchReason = "active SelectSkillList ('" + obs.modalInstanceId + "') is not bound to CharFace.SkillAdd (foreign same-type modal)";
                return false;
            }
            if (!obs.boundCharIndex.HasValue || obs.boundCharIndex.Value != activePending.charIndex)
            {
                mismatchReason = "active SelectSkillList ('" + obs.modalInstanceId + "') belongs to charIndex="
                    + (obs.boundCharIndex.HasValue ? obs.boundCharIndex.Value.ToString() : "unknown")
                    + " instead of expected charIndex=" + activePending.charIndex;
                return false;
            }
            if (!string.IsNullOrEmpty(activePending.charKey)
                && !string.Equals(obs.boundCharKey, activePending.charKey, StringComparison.Ordinal))
            {
                mismatchReason = "active SelectSkillList ('" + obs.modalInstanceId + "') belongs to charKey='"
                    + (obs.boundCharKey ?? "null") + "' instead of expected '" + activePending.charKey + "'";
                return false;
            }
            if (activePending.targetNativeHandle != null
                && obs.boundNativeHandle != null
                && !ReferenceEquals(obs.boundNativeHandle, activePending.targetNativeHandle))
            {
                mismatchReason = "active SelectSkillList ('" + obs.modalInstanceId + "') callback target does not match upgraded CharFace handle";
                return false;
            }
            return true;
        }

        private static bool VerifySelectedSkillAdded(
            string selectedSkillKey,
            List<string> skillKeysBefore,
            List<string> skillKeysAfter,
            Action<List<string>> autoTrim,
            out string mismatchReason)
        {
            mismatchReason = null;
            if (string.IsNullOrEmpty(selectedSkillKey))
            {
                mismatchReason = "selectedSkillKey was empty";
                return false;
            }
            if (skillKeysBefore == null || skillKeysAfter == null)
            {
                mismatchReason = "before/after Character.SkillDatas key lists unreadable";
                return false;
            }

            var beforeCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < skillKeysBefore.Count; i++)
            {
                string k = skillKeysBefore[i] ?? "<null>";
                int cur;
                beforeCounts.TryGetValue(k, out cur);
                beforeCounts[k] = cur + 1;
            }

            var afterCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < skillKeysAfter.Count; i++)
            {
                string k = skillKeysAfter[i] ?? "<null>";
                int cur;
                afterCounts.TryGetValue(k, out cur);
                afterCounts[k] = cur + 1;
            }

            var added = new List<string>();
            foreach (var kv in afterCounts)
            {
                int prev;
                beforeCounts.TryGetValue(kv.Key, out prev);
                int delta = kv.Value - prev;
                for (int d = 0; d < delta; d++) added.Add(kv.Key);
            }

            var removed = new List<string>();
            foreach (var kv in beforeCounts)
            {
                int next;
                afterCounts.TryGetValue(kv.Key, out next);
                int delta = kv.Value - next;
                for (int d = 0; d < delta; d++) removed.Add(kv.Key);
            }

            if (added.Count != 1)
            {
                mismatchReason = "expected exactly 1 added skill ('" + selectedSkillKey + "'), observed " + added.Count
                    + " added [" + string.Join(",", added.ToArray()) + "]";
                return false;
            }
            if (!string.Equals(added[0], selectedSkillKey, StringComparison.Ordinal))
            {
                mismatchReason = "selected skill '" + selectedSkillKey + "' was NOT added; character instead received '" + added[0] + "'";
                return false;
            }
            if (removed.Count == 0) return true;

            if (autoTrim != null)
            {
                var expected = new List<string>(skillKeysBefore) { selectedSkillKey };
                autoTrim(expected);
                if (expected.OrderBy(key => key, StringComparer.Ordinal)
                    .SequenceEqual(skillKeysAfter.OrderBy(key => key, StringComparer.Ordinal))) return true;
            }

            mismatchReason = "unexpected skill removal(s) [" + string.Join(",", removed.ToArray()) + "] during upgrade selection";
            return false;
        }

        internal static int UniquePartyIndex<T>(IList<T> party, T member) where T : class
        {
            if (party == null || member == null) return -1;
            int result = -1;
            for (int i = 0; i < party.Count; i++)
            {
                if (!ReferenceEquals(party[i], member)) continue;
                if (result != -1) return -1;
                result = i;
            }
            return result;
        }

        // FaceInfos omits inactive faces. Its position is not a party index.
        internal static CharFace ResolvePartyFace(CharStatV4 ui, int partyIdx)
        {
            var save = PlayData.TSavedata;
            if (ui == null || ui.Destoryed || save == null || save.Party == null ||
                partyIdx < 0 || partyIdx >= save.Party.Count) return null;
            Character target = save.Party[partyIdx];
            if (UniquePartyIndex(save.Party, target) != partyIdx) return null;
            IEnumerable<CharFace> faces = ui.FaceInfos;
            if (faces == null || !faces.Any(f => f != null && !f.IsLucy && f.AllyCharacter != null))
                faces = ui.GetComponentsInChildren<CharFace>(false);
            CharFace match = null;
            foreach (var face in faces)
            {
                if (face == null || face.IsLucy || !face.gameObject.activeInHierarchy ||
                    face.AllyCharacter == null || !ReferenceEquals(face.AllyCharacter.Info, target)) continue;
                if (match != null) return null;
                match = face;
            }
            return match;
        }

        internal interface INativePartyMpPrimitives
        {
            object ResolveButtonOwner();
            object CurrentRun();
            PartyMpStateDto ReadState(object run);
            int? ReadCost(int upgradeCount);
            void Invoke(object buttonOwner);
        }

        private sealed class UnityNativePartyMpPrimitives : INativePartyMpPrimitives
        {
            public object ResolveButtonOwner()
            {
                if (BattleSystem.instance != null) return null;
                var ui = WorldStateReader.FindActive<CharStatV4>();
                var button = ui != null ? ui.IncreaseManaBtn : null;
                return button != null && button.isActiveAndEnabled && button.IsInteractable() ? ui : null;
            }

            public object CurrentRun() { return PlayData.TSavedata; }

            public PartyMpStateDto ReadState(object run)
            {
                if (run == null || !ReferenceEquals(run, PlayData.TSavedata)) return null;
                return new PartyMpStateDto
                {
                    soulstones = PlayData.Soul,
                    upgradeCount = PlayData.TSavedata.SoulUpgrade.AP,
                    effectiveAp = PlayData.AP
                };
            }

            public int? ReadCost(int upgradeCount)
            {
                int[] costs = PlayData.MPUpgradeNum;
                return costs != null && upgradeCount >= 0 && upgradeCount < costs.Length
                    ? (int?)costs[upgradeCount] : null;
            }

            public void Invoke(object buttonOwner) { ((CharStatV4)buttonOwner).MPUpgrade(); }
        }

        private WorldTriggerResult ExecCharStatUpgradeMp(WorldSnapshotDto before, CommandPayload payload)
        {
            if (payload.charIndex.HasValue || !string.IsNullOrEmpty(payload.characterKey))
                return WorldTriggerResult.Reject(409, "PARTY_MP_TARGET_MISMATCH", "MP upgrade applies to the whole party.", before);

            object owner;
            object run;
            PartyMpStateDto start;
            int? cost;
            try
            {
                owner = partyMpPrimitives.ResolveButtonOwner();
                if (owner == null)
                    return WorldTriggerResult.Reject(409, "UPGRADE_NOT_AVAILABLE", "MP upgrade button is unavailable.", before);
                run = partyMpPrimitives.CurrentRun();
                start = partyMpPrimitives.ReadState(run);
                cost = start != null ? partyMpPrimitives.ReadCost(start.upgradeCount) : null;
            }
            catch (Exception)
            {
                return WorldTriggerResult.Reject(409, "PARTY_MP_BASELINE_UNREADABLE", "Cannot read native party MP baseline.", before);
            }
            // MPUpgrade's cap is on purchased levels, independently of other effective AP modifiers.
            if (run == null || start == null || start.upgradeCount < 0 || start.upgradeCount >= 5
                || !cost.HasValue || cost.Value < 0 || start.soulstones < cost.Value)
                return WorldTriggerResult.Reject(409, "UPGRADE_NOT_AVAILABLE", "Cannot verify MP cap, cost or affordability.", before);

            bool raised = false;
            try { partyMpPrimitives.Invoke(owner); }
            catch (Exception) { raised = true; }

            var evidence = new PartyMpEvidenceDto { before = start, expectedCost = cost.Value };
            var verification = new CommandVerificationDto
            {
                accepted = true, executed = true, partyMp = evidence,
                evidenceType = "PARTY_MP_NATIVE_STATE", lifecyclePhase = "PARTY_MP_CHECKED"
            };
            try
            {
                if (ReferenceEquals(run, partyMpPrimitives.CurrentRun()))
                    evidence.after = partyMpPrimitives.ReadState(run);
            }
            catch (Exception) { }

            PartyMpStateDto end = evidence.after;
            if (end == null || ReferenceEquals(start, end) || end.soulstones < 0 || end.upgradeCount < 0)
            {
                evidence.after = null;
                evidence.outcome = "UNKNOWN";
                evidence.reason = "AFTER_STATE_UNAVAILABLE";
            }
            else
            {
                long apDelta = (long)end.effectiveAp - start.effectiveAp;
                long countDelta = (long)end.upgradeCount - start.upgradeCount;
                long charge = (long)start.soulstones - end.soulstones;
                bool exact = apDelta == 1 && countDelta == 1 && charge == cost.Value;
                bool unchanged = apDelta == 0 && countDelta == 0 && charge == 0;
                evidence.outcome = raised && (exact || unchanged) ? "UNKNOWN"
                    : exact ? "CONFIRMED_APPLIED"
                    : unchanged ? "CONFIRMED_NOT_APPLIED" : "CONFIRMED_PARTIAL_EFFECT";
                evidence.reason = raised ? "NATIVE_EXCEPTION"
                    : exact ? "EXACT_NATIVE_DELTA"
                    : unchanged ? "NO_NATIVE_DELTA" : "UNEXPECTED_NATIVE_DELTA";
            }

            switch (evidence.outcome)
            {
                case "CONFIRMED_APPLIED":
                    verification.effectObserved = true;
                    return WorldTriggerResult.Verified(before, "party MP purchase", verification);
                case "CONFIRMED_NOT_APPLIED":
                    return WorldTriggerResult.FailClean(409, "PARTY_MP_NOT_APPLIED", evidence.reason, before, verification);
                case "CONFIRMED_PARTIAL_EFFECT":
                    return WorldTriggerResult.OutcomeUnknown(500, "PARTY_MP_PARTIAL_EFFECT", evidence.reason, before, verification);
                default:
                    return WorldTriggerResult.OutcomeUnknown(500, "PARTY_MP_UNVERIFIED", evidence.reason, before, verification);
            }
        }

        private WorldTriggerResult ExecCharStatClose(WorldSnapshotDto before, CommandRequest request)
        {
            if (UIManager.inst != null && UIManager.inst.CharstatUI != null && UIManager.inst.CharstatUI.activeInHierarchy)
            {
                var sheet = UIManager.inst.CharstatUI.GetComponent<CharStatV4>();
                if (sheet == null || sheet.DeleteFunc != null)
                    return WorldTriggerResult.Reject(409, "ACTION_EVIDENCE_UNVERIFIED", "Sheet closure has an unclassified callback.", before);
                var source = UIManager.NowActiveUI as CharStatV4;
                if (source != null && AllowsCharStatHandoff(request.commandType, ReferenceEquals(source, sheet) && sheet.GetType() == typeof(CharStatV4),
                    before.sceneMode == "char_stat" && !source.Destoryed))
                    return CloseBoundCharStat(before, request, source);
                UIManager.CharstatClose();
                return VerifyTransition(before, "CharstatClose", "CHAR_STAT_CLOSED", "CHAR_STAT_CLOSE_UNVERIFIED",
                    "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                    latest => latest.sceneMode != "char_stat" && latest.charStat == null,
                    new List<string> { "ui_closed:CharStatV4" });
            }
            CharStatV4 ui = WorldStateReader.FindActive<CharStatV4>();
            if (ui != null)
            {
                if (ui.DeleteFunc != null)
                    return WorldTriggerResult.Reject(409, "ACTION_EVIDENCE_UNVERIFIED", "Sheet closure has an unclassified callback.", before);
                ui.SelfDestroy();
                return VerifyTransition(before, "CharStatV4.SelfDestroy", "CHAR_STAT_CLOSED", "CHAR_STAT_CLOSE_UNVERIFIED",
                    "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                    latest => !WindowActive(ui) && latest.sceneMode != "char_stat",
                    new List<string> { "ui_closed:CharStatV4" });
            }
            return WorldTriggerResult.Reject(409, "CHAR_STAT_NOT_ACTIVE", "CharStatV4 is not open.", before);
        }

        private sealed class PendingUpgradeState
        {
            internal string originCommandId;
            internal int charIndex;
            internal string charKey;
            internal object targetNativeHandle;
            internal string sessionId;
            internal long charStatGeneration;
            internal int? passiveUnlockInstanceId;
            internal int beforeLevel;
            internal int afterLevel;
            internal int soulCost;
            internal int expectedSkillSelections;
            internal int completedSkillSelections;
            internal int baselineSkillCount;
            internal string phase; // UPGRADE_TRIGGERED | UPGRADE_READY | UPGRADE_UNKNOWN
            internal string faultDetail;
            internal HashSet<string> consumedModalInstanceIds = new HashSet<string>(StringComparer.Ordinal);
        }
    }
}
