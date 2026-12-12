using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        internal const string SetFixedSkillCommand = "char_stat_set_fixed_skill";
        internal const string ForgetSkillCommand = "char_stat_forget_skill";

        private static CustomSettleDecision MatchUpgradePassiveUnlock(WorldSnapshotDto latest,
            PendingUpgradeState pending, string detail)
        {
            if (pending.beforeLevel != 1 || !pending.passiveUnlockInstanceId.HasValue ||
                !WorldStateReader.IsPopupSnapshot(latest, typeof(PassiveUnlock).Name) ||
                latest.sessionId != pending.sessionId || latest.passiveUnlockInstanceId != pending.passiveUnlockInstanceId)
                return null;

            pending.phase = "UPGRADE_PASSIVE_UNLOCK_PENDING";
            var result = CustomSettleDecision.Succeeded(CommandStatus.SucceededAwaitingModalChoice,
                pending.phase, "Level and soulstone cost verified. Confirm the unlocked passive before choosing a skill.",
                detail, typeof(PassiveUnlock).Name, "UPGRADE_PASSIVE_UNLOCK_ATTRIBUTED");
            result.riskTier = "IRREVERSIBLE";
            result.retryPolicy = "DO_NOT_RETRY_SAME_INTENT";
            return result;
        }

        private WorldTriggerResult ExecDismissPassiveUnlock(WorldSnapshotDto before)
        {
            var popup = WorldStateReader.ResolveActivePopupRoot() as PassiveUnlock;
            return DismissPassiveUnlock(before, popup != null ? (int?)popup.GetInstanceID() : null,
                () => popup.ESC(), () => popup == null || popup.Destoryed || !WindowActive(popup));
        }

        internal WorldTriggerResult DismissPassiveUnlock(WorldSnapshotDto before, int? activeInstanceId,
            Action dismiss, Func<bool> closed)
        {
            if (!activeInstanceId.HasValue || before.passiveUnlockInstanceId != activeInstanceId)
                return WorldTriggerResult.Reject(409, "STALE_STATE", "The passive unlock popup has changed.", before);

            var pending = pendingUpgrade;
            bool fromUpgrade = pending != null && pending.passiveUnlockInstanceId.HasValue;
            if (fromUpgrade && (pending.passiveUnlockInstanceId != activeInstanceId || pending.sessionId != before.sessionId))
                return WorldTriggerResult.Reject(409, "UPGRADE_PASSIVE_UNLOCK_MISMATCH",
                    "This passive unlock popup does not belong to the pending upgrade.", before);

            // The native ESC handler releases the popup's gamepad layout.
            dismiss();
            return VerifyPassiveUnlockDismissal(before, closed, fromUpgrade ? latest =>
            {
                if (!ReferenceEquals(pendingUpgrade, pending)) return false;
                if (latest.sceneMode == "char_stat")
                {
                    if (pending.charStatGeneration <= 0 || latest.charStatGeneration != pending.charStatGeneration)
                        return false;
                    pending.phase = "UPGRADE_TRIGGERED";
                }
                else
                {
                    var modal = levelUpPrimitives.InspectSkillSelectionModal();
                    string reason;
                    if (!IsAttributedUpgradeModal(modal, latest, pending, out reason) ||
                        pending.targetNativeHandle == null || !ReferenceEquals(modal.boundNativeHandle, pending.targetNativeHandle))
                        return false;
                    pending.phase = "UPGRADE_READY";
                }
                pending.passiveUnlockInstanceId = null;
                return true;
            } : (Func<WorldSnapshotDto, bool>)null);
        }

        internal static WorldTriggerResult VerifyPassiveUnlockDismissal(WorldSnapshotDto before,
            Func<bool> closed, Func<WorldSnapshotDto, bool> resumed)
        {
            return VerifyTransition(before, "PassiveUnlock.ESC", "PASSIVE_UNLOCK_DISMISSED",
                "PASSIVE_UNLOCK_DISMISS_UNVERIFIED", "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                latest => latest.sessionId == before.sessionId &&
                    !WorldStateReader.IsPopupSnapshot(latest, typeof(PassiveUnlock).Name) &&
                    closed() && (resumed == null || resumed(latest)),
                new List<string> { "ui_closed:PassiveUnlock" });
        }

        private static Character ReadNativeUpgradeLearner(ModalOptionDto option)
        {
            SkillButton button = option.worldSkill != null ? option.worldSkill.MyButton : null;
            var callback = button != null ? button.ClickDelegate : null;
            if (callback == null || option.worldLearner == null) return null;
            foreach (Delegate handler in callback.GetInvocationList())
            {
                var face = handler.Target as CharFace;
                if (face != null && handler.Method.DeclaringType == typeof(CharFace) &&
                    handler.Method.Name == "SkillAdd" && face.AllyCharacter != null &&
                    ReferenceEquals(face.AllyCharacter.Info, option.worldLearner))
                    return option.worldLearner;
            }
            return null;
        }

        private static WorldTriggerResult VerifyNativeUpgradeChoice(WorldSnapshotDto before,
            ModalOptionDto option, TempSaveData run, Character learner, List<string> baseline)
        {
            string owner = learner.KeyData;
            var result = VerifyTransition(before, "learn " + option.key + " on " + owner,
                "NATIVE_UPGRADE_SKILL_LEARNED", "NATIVE_UPGRADE_SKILL_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    bool closed = latest.selectSkill == null ||
                        latest.selectSkill.modalSessionId != before.selectSkill.modalSessionId;
                    return closed && latest.sessionId == before.sessionId && ReferenceEquals(PlayData.TSavedata, run) &&
                        run.Party != null && run.Party.Exists(member => ReferenceEquals(member, learner)) &&
                        WorldBookLearning.HasLearned(baseline, WorldBookLearning.Skills(latest, owner), option.key);
                },
                new List<string> { "skill_added_to:" + owner, "chosen_skill:" + option.key });
            result.settleThroughRequestTimeout = true;
            return result;
        }

        internal static CharFace ReadSelectedPartyFace(CharStatV4 panel)
        {
            if (panel == null || panel.Destoryed || !panel.gameObject.activeInHierarchy
                || panel.NowSelectNum != 1 || panel.CharacterPage == null || !panel.CharacterPage.activeInHierarchy
                || panel.CharInfos == null || panel.NowCharIndex < 0 || panel.NowCharIndex >= panel.CharInfos.Count)
                return null;
            CharFace selected = panel.CharInfos[panel.NowCharIndex];
            return selected != null && !selected.IsLucy && selected.Index == panel.FaceNum
                && selected.gameObject.activeInHierarchy && selected.AllyCharacter != null
                && selected.AllyCharacter.Info != null ? selected : null;
        }

        internal static Character ReadSkillEditCharacter(CharStatV4 panel)
        {
            CharFace selected = ReadSelectedPartyFace(panel);
            return selected != null && panel.ChangeWindow != null && !panel.ChangeWindow.activeInHierarchy
                && (panel.ChangeWindow_CharSkill == null || !panel.ChangeWindow_CharSkill.activeInHierarchy)
                && BattleSystem.instance == null ? selected.AllyCharacter.Info : null;
        }

        internal static int CountVisibleCharacterSkills(CharStatV4 panel, Character character)
        {
            return panel.CharSkillAlign != null && character != null
                ? Array.FindAll(panel.CharSkillAlign.GetComponentsInChildren<SkillButton>(), button => IsVisibleCharacterCard(button, character)).Length
                : 0;
        }

        internal static void ReadCharacterSheetCards(CharStatV4 panel, Character character, CharStatStateDto output)
        {
            if (character == null || character.SkillDatas == null || panel.CharSkillAlign == null) return;
            SkillButton[] cards = panel.CharSkillAlign.GetComponentsInChildren<SkillButton>();
            for (int slot = 0; slot < character.SkillDatas.Count; slot++)
            {
                CharInfoSkillData entry = character.SkillDatas[slot];
                if (entry == null || character.SkillDatas.FindAll(it => it == entry).Count != 1) continue;
                var shown = Array.FindAll(cards, button => MatchesSkillButton(button, character, entry));
                CharStatSkillCardDto card = shown.Length == 1 ? DescribeSheetCard(shown[0], slot) : null;
                if (card != null) output.skillCards.Add(card);
            }
            if (panel.FixedSkillAlign == null || character.BasicSkill == null) return;
            var fixedCards = Array.FindAll(panel.FixedSkillAlign.GetComponentsInChildren<SkillButton>(),
                button => MatchesSkillButton(button, character, character.BasicSkill));
            if (fixedCards.Length == 1) output.fixedAbilityCard = DescribeSheetCard(fixedCards[0], -1);
        }

        private static CharStatSkillCardDto DescribeSheetCard(SkillButton button, int slot)
        {
            if (!button.isActiveAndEnabled || button.Name == null || !button.Name.isActiveAndEnabled) return null;
            return new CharStatSkillCardDto
            {
                slotIndex = slot,
                name = WorldStateReader.Clean(button.Name.text),
                costText = button.MP != null && button.MP.isActiveAndEnabled ? WorldStateReader.Clean(button.MP.text) : null,
                skill = button.Myskill
            };
        }

        internal static bool CanEditVisibleSkill(CharStatV4 panel, Character character, int index, bool forget)
        {
            if (character == null || character.SkillDatas == null || index < 0 || index >= character.SkillDatas.Count) return false;
            CharInfoSkillData data = character.SkillDatas[index];
            if (data == null || data.SkillInfo == null || data.SKillExtended != null) return false;
            if (character.SkillDatas.FindAll(candidate => candidate == data).Count != 1) return false;
            SkillButton[] visible = panel.CharSkillAlign != null ? panel.CharSkillAlign.GetComponentsInChildren<SkillButton>() : null;
            SkillButton card = visible != null ? Array.Find(visible, button => MatchesSkillButton(button, character, data)) : null;
            if (card == null) return false;

            if (!forget) return panel.BasicBtnOn && IsReadyButton(panel.BasicBtn) && !data.SkillInfo.NoBasicSkill;
            TempSaveData save = PlayData.TSavedata;
            if (!IsReadyButton(panel.ForgetBtn) || !panel.ForgetBtnOn || save == null || character.SkillDatas.Count <= save.SkillMinNum)
                return false;
            var randomRule = save.SpRule as SR_AllRandom;
            return randomRule == null || !randomRule.IsExistSkill(card.Myskill);
        }

        internal static bool IsReadyButton(Button button)
        {
            return button != null && button.isActiveAndEnabled && button.IsInteractable();
        }

        private static bool IsVisibleCharacterCard(SkillButton button, Character character)
        {
            return button != null && button.gameObject.activeInHierarchy && button.CharData != null
                && ReferenceEquals(button.CharData.Info, character) && button.Myskill != null && button.Myskill.MySkill != null;
        }

        private static bool MatchesSkillButton(SkillButton button, Character character, CharInfoSkillData data)
        {
            // CharToSkills clones the runtime card and copies the save skill's
            // Seed. The generated GDE key can differ from the save descriptor.
            return IsVisibleCharacterCard(button, character)
                && button.Myskill.CharinfoSkilldata != null && button.Myskill.CharinfoSkilldata == data;
        }

        private WorldTriggerResult ExecCharStatEditSkill(CommandRequest request, WorldSnapshotDto before, CommandPayload payload, bool forget)
        {
            if (string.IsNullOrEmpty(request.expectedStateHash))
                return WorldTriggerResult.Reject(409, "CHAR_SKILL_SNAPSHOT_REQUIRED", "Bind the skill edit to a fresh character sheet state hash.", before);
            if (!payload.charIndex.HasValue || !payload.slotIndex.HasValue)
                return WorldTriggerResult.Reject(400, "MISSING_CHAR_SKILL_SLOT", "payload.charIndex and payload.slotIndex are required.", before);
            if (before.sceneMode != "char_stat")
                return WorldTriggerResult.Reject(409, "CHAR_SKILL_EDIT_UNAVAILABLE", "Open the character sheet before editing skills.", before);

            return EditSkillInCharacterSheet(before, payload.charIndex.Value, payload.slotIndex.Value, forget);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private WorldTriggerResult EditSkillInCharacterSheet(WorldSnapshotDto before, int charIndex, int skillIndex, bool forget)
        {
            CharStatV4 panel = WorldStateReader.FindActive<CharStatV4>();
            Character character = ReadSkillEditCharacter(panel);
            TempSaveData save = PlayData.TSavedata;
            if (character == null || save == null || save.Party == null || charIndex < 0 || charIndex >= save.Party.Count
                || !ReferenceEquals(character, save.Party[charIndex]) || !CanEditVisibleSkill(panel, character, skillIndex, forget))
                return WorldTriggerResult.Reject(409, "CHAR_SKILL_EDIT_UNAVAILABLE", "The requested skill is unavailable in the selected character sheet.", before);

            CharInfoSkillData skill = character.SkillDatas[skillIndex];
            CharInfoSkillData oldFixed = character.BasicSkill;
            var expectedDeck = new List<CharInfoSkillData>(character.SkillDatas);
            expectedDeck.RemoveAt(skillIndex);
            if (!forget && oldFixed != null) expectedDeck.Add(oldFixed);
            string detail = "charIndex=" + charIndex + "; slotIndex=" + skillIndex;

            if (forget) panel.ForgetSkillChangeBtn();
            else panel.BasicSkillChangeBtn();
            string handler = forget ? "ForgetSkill" : "ToBasicSkill";
            SkillButton[] choices = panel.ChangeWindowAlign != null ? panel.ChangeWindowAlign.GetComponentsInChildren<SkillButton>() : null;
            SkillButton choice = choices != null ? Array.Find(choices, button => MatchesSkillButton(button, character, skill)
                && button.ClickDelegate != null && Array.Exists(button.ClickDelegate.GetInvocationList(), callback =>
                    ReferenceEquals(callback.Target, panel) && callback.Method.Name == handler)) : null;
            if (!panel.ChangeWindow.activeInHierarchy || choice == null)
                return WorldTriggerResult.OutcomeUnknown(500, "CHAR_SKILL_CHOOSER_UNVERIFIED",
                    "The native skill chooser did not expose the selected skill.", before);

            choice.Click();
            if (forget && panel.ChangeWindow_CharSkill != null && panel.ChangeWindow_CharSkill.activeInHierarchy)
            {
                Button confirmation = panel.ChangeWindow_ForgetBtn != null
                    ? panel.ChangeWindow_ForgetBtn.GetComponent<Button>() : null;
                if (!ReferenceEquals(panel.NowSelectButton, choice) || !IsReadyButton(confirmation))
                    return WorldTriggerResult.OutcomeUnknown(500, "CHAR_SKILL_CONFIRMATION_UNVERIFIED",
                        "The native confirmation did not bind to the selected skill.", before);
                confirmation.onClick.Invoke();
            }

            return WorldTriggerResult.PendingEvaluation(before, detail, (after, isTimeout) =>
            {
                bool sameRun = ReferenceEquals(PlayData.TSavedata, save) && save.Party != null && charIndex < save.Party.Count
                    && ReferenceEquals(save.Party[charIndex], character) && after != null && after.sceneMode == "char_stat"
                    && string.Equals(before.sessionId, after.sessionId, StringComparison.Ordinal);
                bool chooserClosed = panel != null && !panel.ChangeWindow.activeInHierarchy
                    && (panel.ChangeWindow_CharSkill == null || !panel.ChangeWindow_CharSkill.activeInHierarchy);
                if (sameRun && chooserClosed && MatchSkillDeck(expectedDeck, character.SkillDatas)
                    && SameSkillData(character.BasicSkill, forget ? oldFixed : skill))
                    return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "CHAR_SKILL_EDIT_COMPLETED",
                        forget ? "The selected skill was forgotten." : "The selected skill became the fixed ability.", detail,
                        evidenceType: forget ? "CHAR_SKILL_FORGOTTEN" : "CHAR_FIXED_SKILL_CHANGED");

                return isTimeout
                    ? CustomSettleDecision.Unknown(500, "CHAR_SKILL_EDIT_UNVERIFIED",
                        "The character sheet did not show the expected fixed ability and skill list.", "CHAR_SKILL_EDIT_UNVERIFIED", detail)
                    : CustomSettleDecision.Continue();
            });
        }

        private static bool SameSkillData(CharInfoSkillData actual, CharInfoSkillData expected)
        {
            if (ReferenceEquals(actual, expected)) return true;
            return actual != null && expected != null && actual == expected && actual.SkillInfo != null
                && expected.SkillInfo != null && actual.SkillInfo.Key == expected.SkillInfo.Key;
        }

        private static bool MatchSkillDeck(List<CharInfoSkillData> expected, List<CharInfoSkillData> actual)
        {
            if (actual == null || expected.Count != actual.Count) return false;
            for (int index = 0; index < expected.Count; index++)
            {
                if (!SameSkillData(actual[index], expected[index])) return false;
            }
            return true;
        }
    }
}
