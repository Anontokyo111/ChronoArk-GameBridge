using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        private WorldTriggerResult ExecModeSelect(WorldSnapshotDto before, CommandPayload p)
        {
            UI_ModeSelect ui = WorldStateReader.FindActive<UI_ModeSelect>();
            if (ui == null) return WorldTriggerResult.Reject(409, "MODE_SELECT_NOT_ACTIVE", "UI_ModeSelect is not active.", before);
            string mode = p.mode != null ? p.mode.ToLowerInvariant() : "normal";
            bool hope = mode == "hope";
            var save = SaveManager.NowData;
            bool wasCasual = save.GameOptions.CasualMode;
            if (hope) ui.HopeSelect();
            else ui.NomalSelect();
            return VerifyTransition(before, "mode=" + mode, "MODE_SELECTED", "MODE_SELECT_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                    ReferenceEquals(SaveManager.NowData, save) && save.GameOptions.CasualMode == hope
                    && (wasCasual != hope || !WindowActive(ui) || ui.Destoryed));
        }

        private WorldTriggerResult ExecPreRunToggleChar(WorldSnapshotDto before, CommandPayload p)
        {
            PreRunCharSelectSnapshot beforePre = routePrimitives.ReadPreRunCharSelectState();
            if (beforePre == null || !beforePre.isActive)
            {
                return WorldTriggerResult.Reject(409, "CHAR_SELECT_NOT_ACTIVE", "CharSelectMainUIV2 is not active.", before);
            }
            if (!beforePre.buttonsReadable || beforePre.characters == null || beforePre.characters.Count == 0)
            {
                return WorldTriggerResult.Reject(409, "CHAR_SELECT_UNREADABLE",
                    "CharSelectMainUIV2 button list is unreadable (" + (beforePre.readError ?? "empty") + "); refusing before click.", before);
            }
            bool hasKeyArg = !string.IsNullOrWhiteSpace(p.characterKey);
            bool hasIdxArg = p.charIndex.HasValue;
            if (!hasKeyArg && !hasIdxArg)
            {
                return WorldTriggerResult.Reject(400, "MISSING_CHAR_TARGET", "payload.characterKey or payload.charIndex is required.", before);
            }

            PreRunCharEntry target = null;
            if (hasKeyArg)
            {
                string reqKey = p.characterKey.Trim();
                for (int i = 0; i < beforePre.characters.Count; i++)
                {
                    PreRunCharEntry e = beforePre.characters[i];
                    if (e != null && string.Equals(e.key, reqKey, StringComparison.Ordinal))
                    {
                        target = e;
                        break;
                    }
                }
                if (target == null)
                {
                    return WorldTriggerResult.Reject(400, "INVALID_CHAR_KEY", "Character key not found in CharSelectMainUIV2: " + reqKey, before);
                }
                if (hasIdxArg && target.index != p.charIndex.Value)
                {
                    return WorldTriggerResult.Reject(409, "CHAR_SELECT_TARGET_MISMATCH",
                        "Requested charIndex=" + p.charIndex.Value + " does not match characterKey=" + reqKey
                        + " (actual index=" + target.index + "); refusing before click.", before);
                }
            }
            else
            {
                for (int i = 0; i < beforePre.characters.Count; i++)
                {
                    PreRunCharEntry e = beforePre.characters[i];
                    if (e != null && e.index == p.charIndex.Value)
                    {
                        target = e;
                        break;
                    }
                }
                if (target == null)
                {
                    return WorldTriggerResult.Reject(400, "INVALID_CHAR_INDEX", "Character index not found: " + p.charIndex.Value, before);
                }
            }

            if (string.IsNullOrEmpty(target.key))
            {
                return WorldTriggerResult.Reject(409, "CHAR_SELECT_KEY_UNAVAILABLE", "Target character button has no character key.", before);
            }
            if (target.locked)
            {
                return WorldTriggerResult.Reject(409, "CHARACTER_LOCKED", "Character is locked: " + target.key, before);
            }
            if (target.unselectable)
            {
                return WorldTriggerResult.Reject(409, "CHARACTER_NOT_SELECTABLE", "Character button is not selectable: " + target.key, before);
            }

            // Capture full pre-click characterKey -> selected baseline so we verify:
            // 1) target key flipped selected: before -> !before
            // 2) selectedCount changed by exact +1 / -1
            // 3) EVERY other character's selected flag stayed identical!
            string targetKey = target.key;
            bool beforeTargetSelected = target.selected;
            bool expectedTargetSelected = !beforeTargetSelected;
            int expectedSelectedCount = beforePre.selectedCount + (expectedTargetSelected ? 1 : -1);
            var beforeSelectedByKey = new Dictionary<string, bool>(StringComparer.Ordinal);
            for (int i = 0; i < beforePre.characters.Count; i++)
            {
                PreRunCharEntry e = beforePre.characters[i];
                if (e != null && !string.IsNullOrEmpty(e.key))
                {
                    beforeSelectedByKey[e.key] = e.selected;
                }
            }

            try
            {
                routePrimitives.InvokePreRunToggleCharRaw(target);
            }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, "PRE_RUN_TOGGLE_EXCEPTION",
                    "CharSelectButtonV2.Click(" + targetKey + ") threw: " + ex.GetType().Name + ": " + ex.Message, before,
                    new CommandVerificationDto
                    {
                        accepted = true,
                        executed = true,
                        effectObserved = false,
                        evidenceType = "NONE_UNVERIFIED",
                        lifecyclePhase = "PRE_RUN_TOGGLE_UNVERIFIED"
                    });
            }

            string baseDetail = string.Format("pre_run_toggle_char(key={0},idx={1},expectedSelected={2},expectedCount={3}->{4})",
                targetKey, target.index, expectedTargetSelected, beforePre.selectedCount, expectedSelectedCount);
            var initVerif = new CommandVerificationDto
            {
                accepted = true,
                executed = true,
                effectObserved = false,
                evidenceType = "NONE_UNVERIFIED",
                lifecyclePhase = "PRE_RUN_TOGGLE_TRIGGERED"
            };
            return WorldTriggerResult.PendingEvaluation(before, baseDetail, (snap, isTimeout) =>
            {
                PreRunCharSelectSnapshot afterPre = routePrimitives.ReadPreRunCharSelectState();
                if (afterPre == null || !afterPre.isActive || !afterPre.buttonsReadable || afterPre.characters == null)
                {
                    if (!isTimeout) return CustomSettleDecision.Continue();
                    return CustomSettleDecision.Unknown(500, "PRE_RUN_TOGGLE_UNVERIFIED",
                        "CharSelectMainUIV2 became unreadable after clicking " + targetKey + ".",
                        "PRE_RUN_TOGGLE_UNVERIFIED", baseDetail);
                }

                PreRunCharEntry afterTarget = null;
                var afterSelectedByKey = new Dictionary<string, bool>(StringComparer.Ordinal);
                for (int i = 0; i < afterPre.characters.Count; i++)
                {
                    PreRunCharEntry e = afterPre.characters[i];
                    if (e == null || string.IsNullOrEmpty(e.key)) continue;
                    afterSelectedByKey[e.key] = e.selected;
                    if (string.Equals(e.key, targetKey, StringComparison.Ordinal))
                    {
                        afterTarget = e;
                    }
                }

                bool targetMatchesExpected = (afterTarget != null && afterTarget.selected == expectedTargetSelected);
                bool countMatchesExpected = (afterPre.selectedCount == expectedSelectedCount);

                // Cross-check ui.Selected slot keys when populated to match selectedCount.
                bool inSlotsAfter = false;
                bool slotListAvailable = (afterPre.selectedSlotKeys != null && afterPre.selectedSlotKeys.Count == afterPre.selectedCount);
                if (slotListAvailable)
                {
                    for (int s = 0; s < afterPre.selectedSlotKeys.Count; s++)
                    {
                        if (string.Equals(afterPre.selectedSlotKeys[s], targetKey, StringComparison.Ordinal))
                        {
                            inSlotsAfter = true;
                            break;
                        }
                    }
                }
                bool slotKeyConsistent = !slotListAvailable || (inSlotsAfter == expectedTargetSelected);

                bool otherSelectionsUnchanged = true;
                var driftedKeys = new List<string>();
                foreach (var kv in beforeSelectedByKey)
                {
                    if (string.Equals(kv.Key, targetKey, StringComparison.Ordinal)) continue;
                    bool afterSel;
                    if (!afterSelectedByKey.TryGetValue(kv.Key, out afterSel) || afterSel != kv.Value)
                    {
                        otherSelectionsUnchanged = false;
                        driftedKeys.Add(kv.Key + ":" + kv.Value + "->" + (afterSelectedByKey.ContainsKey(kv.Key) ? afterSel.ToString() : "missing"));
                    }
                }
                foreach (var kv in afterSelectedByKey)
                {
                    if (string.Equals(kv.Key, targetKey, StringComparison.Ordinal)) continue;
                    if (!beforeSelectedByKey.ContainsKey(kv.Key) && kv.Value)
                    {
                        otherSelectionsUnchanged = false;
                        driftedKeys.Add(kv.Key + ":new->True");
                    }
                }

                if (targetMatchesExpected && countMatchesExpected && slotKeyConsistent && otherSelectionsUnchanged)
                {
                    string okDetail = string.Format("toggle_char={0} selected:{1}->{2} count:{3}->{4} othersUnchanged=true",
                        targetKey, beforeTargetSelected, afterTarget.selected, beforePre.selectedCount, afterPre.selectedCount);
                    return CustomSettleDecision.Succeeded(
                        CommandStatus.Succeeded,
                        "PRE_RUN_TOGGLE_CONFIRMED",
                        "Pre-run character toggle verified: " + okDetail,
                        okDetail,
                        null,
                        "PRE_RUN_CHAR_TOGGLED");
                }

                if (!isTimeout)
                {
                    return CustomSettleDecision.Continue();
                }

                bool slotMutatedFromBefore = slotListAvailable && (inSlotsAfter != beforeTargetSelected);
                bool anySelectionMutated = !otherSelectionsUnchanged
                    || afterPre.selectedCount != beforePre.selectedCount
                    || (afterTarget != null && afterTarget.selected != beforeTargetSelected)
                    || slotMutatedFromBefore;

                string diag = string.Format("target={0} selected={1}->{2}(expected={3}) count={4}->{5}(expected={6}) slotOk={7} drifted=[{8}]",
                    targetKey,
                    beforeTargetSelected,
                    afterTarget != null ? afterTarget.selected.ToString() : "missing",
                    expectedTargetSelected,
                    beforePre.selectedCount,
                    afterPre.selectedCount,
                    expectedSelectedCount,
                    slotKeyConsistent,
                    string.Join(",", driftedKeys.ToArray()));

                if (anySelectionMutated)
                {
                    return CustomSettleDecision.Unknown(
                        500,
                        "PRE_RUN_TOGGLE_MISMATCH",
                        "Pre-run character selection changed inconsistently with target (" + diag + ").",
                        "PRE_RUN_TOGGLE_MISMATCH",
                        baseDetail + " [" + diag + "]");
                }

                return CustomSettleDecision.Unknown(
                    500,
                    "PRE_RUN_TOGGLE_UNVERIFIED",
                    "CharSelectButtonV2.Click returned without toggling target character (" + diag + ").",
                    "PRE_RUN_TOGGLE_UNVERIFIED",
                    baseDetail + " [" + diag + "]");
            }, initVerif);
        }

        private WorldTriggerResult ExecStarterSkillSelect(WorldSnapshotDto before, CommandPayload payload)
        {
            var ui = WorldStateReader.FindActive<SkinSkillSelectWindow>();
            int index = payload.optionIndex.GetValueOrDefault(-1);
            var option = before.starterSkills != null && index >= 0 && index < before.starterSkills.options.Count
                ? before.starterSkills.options[index] : null;
            var row = option != null ? option.nativeRow : null;
            if (before.sceneMode != "skin_skill_select" || !WorldStateReader.IsStarterSkillCard(ui, row)
                || row == ui._nowSelectSkill)
                return WorldTriggerResult.Reject(409, "STARTER_SKILL_CARD_UNAVAILABLE", "The starter skill action is unavailable.", before);

            row.Click();
            return VerifyTransition(before, "SkinSkillElement.Click",
                "STARTER_SKILL_SELECTED", "STARTER_SKILL_CARD_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest =>
                {
                    var options = latest.starterSkills != null ? latest.starterSkills.options : null;
                    var observed = options != null && index < options.Count ? options[index] : null;
                    return latest.sceneMode == "skin_skill_select" && observed != null && observed.nativeRow == row
                        && observed.selected;
                });
        }

        private WorldTriggerResult ExecSkinSkillConfirm(WorldSnapshotDto before)
        {
            SkinSkillSelectWindow ui = WorldStateReader.FindActive<SkinSkillSelectWindow>();
            if (ui == null || before.sceneMode != "skin_skill_select")
                return WorldTriggerResult.Reject(409, "SKIN_SKILL_UI_NOT_ACTIVE", "SkinSkillSelectWindow is not active.", before);
            if (!WorldStateReader.CanConfirmStarterSkill(ui, before.starterSkills))
                return WorldTriggerResult.Reject(409, "SKIN_SKILL_SELECTION_UNREADABLE", "A visible starter skill selection is required.", before);
            SaveManager manager = SaveManager.savemanager;
            NewSaveData save = manager != null ? manager._NowData : null;
            TempSaveData run = PlayData.TSavedata;
            string skill = ui._nowSelectSkill != null && ui._nowSelectSkill._data != null ? ui._nowSelectSkill._data.Key : null;
            CharSelectMainUIV2 partyWindow = WorldStateReader.FindActive<CharSelectMainUIV2>();
            List<string> selected = ReadSelectedPartyKeys(partyWindow);
            if (save == null || run == null || string.IsNullOrEmpty(skill) || selected.Count == 0)
            {
                return WorldTriggerResult.Reject(409, "SKIN_SKILL_SELECTION_UNREADABLE",
                    "The selected starter skill or pending party could not be read.", before);
            }
            ui.Apply();
            bool wroteSelectedSkill = ReferenceEquals(SaveManager.savemanager, manager) && ReferenceEquals(manager._NowData, save)
                && string.Equals(save._lucyBasicSkillKey, skill, StringComparison.Ordinal);
            return VerifyStartup(before, "SkinSkillSelectWindow.Apply skill=" + skill, "STARTER_SKILL_CONFIRMED", latest =>
                wroteSelectedSkill && !WindowActive(ui) && !WindowActive(partyWindow)
                && WorldStateReader.FindActive<SkinSkillSelectWindow>() == null
                && ReferenceEquals(SaveManager.savemanager, manager) && ReferenceEquals(manager._NowData, save)
                && string.Equals(save._lucyBasicSkillKey, skill, StringComparison.Ordinal)
                && ReferenceEquals(PlayData.TSavedata, run) && run.LucySkills != null && run.LucySkills.Contains(skill)
                && ExpeditionFieldReady(latest) && PartyMatches(latest.party, selected));
        }

        private WorldTriggerResult ExecPreRunRandomSelect(WorldSnapshotDto before)
        {
            CharSelectMainUIV2 ui = WorldStateReader.FindActive<CharSelectMainUIV2>();
            if (ui == null) return WorldTriggerResult.Reject(409, "CHAR_SELECT_NOT_ACTIVE", "CharSelectMainUIV2 is not active.", before);
            var selected = ReadSelectedPartyKeys(ui);
            ui.RandomSelect();
            return VerifyTransition(before, "RandomSelect", "PRE_RUN_PARTY_CHANGED", "PRE_RUN_RANDOM_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest =>
                    WindowActive(ui) && ReferenceEquals(WorldStateReader.FindActive<CharSelectMainUIV2>(), ui)
                    && !ReadSelectedPartyKeys(ui).SequenceEqual(selected));
        }

        private WorldTriggerResult ExecPreRunToggleDifficulty(WorldSnapshotDto before, string target = null)
        {
            CharSelectMainUIV2 ui = WorldStateReader.FindActive<CharSelectMainUIV2>();
            if (ui == null) return WorldTriggerResult.Reject(409, "CHAR_SELECT_NOT_ACTIVE", "CharSelectMainUIV2 is not active.", before);
            var save = SaveManager.NowData;
            var state = WorldStateReader.ReadDifficulty(ui);
            if (before.sceneMode != "pre_run_char_select" || before.preRun == null || before.preRun.difficulty == null ||
                state.current == null || state.current != before.preRun.difficulty.current || !WindowActive(ui))
                return WorldTriggerResult.Reject(409, "DIFFICULTY_UNAVAILABLE", "Difficulty is unavailable.", before);
            bool satisfied = target == state.current;
            if (!satisfied && !state.canChange)
                return WorldTriggerResult.Reject(409, "DIFFICULTY_LOCKED", "Difficulty cannot be changed.", before);
            target = target ?? (state.current == "normal" ? "expert" : "normal");
            int expected = target == "normal" ? 0 : 2;
            if (!satisfied) ui.DifficultyChange();
            return VerifyTransition(before, target, satisfied ? "ALREADY_SATISFIED" : "PRE_RUN_DIFFICULTY_CHANGED", "PRE_RUN_DIFFICULTY_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest =>
                    WindowActive(ui) && ReferenceEquals(WorldStateReader.FindActive<CharSelectMainUIV2>(), ui)
                    && latest.preRun != null && latest.preRun.difficulty != null && latest.preRun.difficulty.current == target
                    && ReferenceEquals(SaveManager.NowData, save) && save.GameOptions.Difficulty == expected);
        }

        private WorldTriggerResult ExecPreRunToggleMode(WorldSnapshotDto before)
        {
            CharSelectMainUIV2 ui = WorldStateReader.FindActive<CharSelectMainUIV2>();
            if (ui == null) return WorldTriggerResult.Reject(409, "CHAR_SELECT_NOT_ACTIVE", "CharSelectMainUIV2 is not active.", before);
            var previous = WorldStateReader.FindActive<UI_ModeSelect>();
            ui.ModeChange();
            return VerifyTransition(before, "ModeChange", "PRE_RUN_MODE_SELECTOR_OPENED", "PRE_RUN_MODE_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest =>
                {
                    var selector = WorldStateReader.FindActive<UI_ModeSelect>();
                    return !WindowActive(ui) && selector != null && !selector.Destoryed
                        && !ReferenceEquals(selector, previous);
                });
        }

        private WorldTriggerResult ExecPreRunStart(WorldSnapshotDto before)
        {
            CharSelectMainUIV2 ui = WorldStateReader.FindActive<CharSelectMainUIV2>();
            if (ui == null || before.sceneMode != "pre_run_char_select")
                return WorldTriggerResult.Reject(409, "CHAR_SELECT_NOT_ACTIVE", "CharSelectMainUIV2 is not active.", before);
            TempSaveData run = PlayData.TSavedata;
            List<string> selected = ReadSelectedPartyKeys(ui);
            if (!ui.ApplyOn || run == null || selected.Count == 0 || WorldStateReader.FindActive<SkinSkillSelectWindow>() != null)
            {
                return WorldTriggerResult.Reject(409, "PRE_RUN_SELECTION_NOT_READY",
                    "The native character selection is not ready to start.", before);
            }
            ui.Apply();
            SkinSkillSelectWindow opened = WorldStateReader.FindActive<SkinSkillSelectWindow>();
            return VerifyStartup(before, "CharSelectMainUIV2.Apply party=" + string.Join(",", selected.ToArray()),
                opened != null ? "STARTER_SKILL_SELECTION_OPENED" : "STARTING_PARTY_READY", latest =>
                {
                    if (!ReferenceEquals(PlayData.TSavedata, run)) return false;
                    if (opened != null)
                        return latest.sceneMode == "skin_skill_select" && WindowActive(opened)
                            && ReferenceEquals(WorldStateReader.FindActive<SkinSkillSelectWindow>(), opened);
                    return !WindowActive(ui) && ExpeditionFieldReady(latest) && PartyMatches(latest.party, selected);
                });
        }

        private static List<string> ReadSelectedPartyKeys(CharSelectMainUIV2 ui)
        {
            var keys = new List<string>();
            if (ui != null && ui.Selected != null)
            {
                foreach (var slot in ui.Selected)
                {
                    if (slot != null && slot.data != null && !string.IsNullOrEmpty(slot.data.Key))
                        keys.Add(slot.data.Key);
                }
            }
            return keys;
        }

        internal static bool PartyMatches(List<PartyMemberDto> party, List<string> selected)
        {
            if (selected == null || selected.Count == 0 || party == null || party.Count != selected.Count) return false;
            var missing = new List<string>(selected);
            foreach (var member in party)
            {
                if (member == null || !missing.Remove(member.key)) return false;
            }
            return true;
        }
    }
}
