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
        private WorldTriggerResult ExecSkillSelection(CommandRequest request, WorldSnapshotDto before, CommandPayload p)
        {
            return HasDrawSelectionFields(p) ? SelectDraw(request, before).SettleOnLegacyPath()
                : ExecWorldSelectSkill(before, p);
        }

        private static Button ActiveSelection(SelectButtons ui, int index, int expectedCount)
        {
            var buttons = ui.GetComponentsInChildren<SelectButton_Btn>(false);
            int count = 0;
            Button selected = null;
            foreach (var row in buttons)
            {
                if (row == null || !row.gameObject.activeInHierarchy) continue;
                if (count++ == index) selected = row.mybtn;
            }
            return count == expectedCount ? selected : null;
        }

        internal static WorldTriggerResult ValidateSelection(WorldSnapshotDto before, CommandPayload p)
        {
            if (before.sceneMode != "select_buttons" || before.selectButtons == null)
                return WorldTriggerResult.Reject(409, "SELECT_BUTTONS_NOT_ACTIVE", "SelectButtons is not active.", before);
            if (!p.optionIndex.HasValue) return WorldTriggerResult.Reject(400, "MISSING_OPTION_INDEX", "payload.optionIndex is required.", before);
            int index = p.optionIndex.Value;
            if (index < 0 || before.selectButtons.options == null || index >= before.selectButtons.options.Count)
                return WorldTriggerResult.Reject(400, "INVALID_OPTION_INDEX", "SelectButtons index out of range.", before);
            var option = before.selectButtons.options[index];
            if (option == null || option.index != index || !option.interactable)
                return WorldTriggerResult.Reject(409, "BUTTON_NOT_INTERACTABLE", "No enabled option at this index.", before);
            return null;
        }

        private WorldTriggerResult ExecSelectButtonClick(WorldSnapshotDto before, CommandPayload p)
        {
            var rejection = ValidateSelection(before, p);
            if (rejection != null) return rejection;
            SelectButtons ui = WorldStateReader.FindActive<SelectButtons>();
            if (ui == null) return WorldTriggerResult.Reject(409, "SELECT_BUTTONS_NOT_ACTIVE", "SelectButtons is not active.", before);
            UI foreground = ActiveForeground();
            var button = ActiveSelection(ui, p.optionIndex.Value, before.selectButtons.options.Count);
            if (!WorldStateReader.SelectionReady(button))
            {
                return WorldTriggerResult.Reject(409, "BUTTON_NOT_INTERACTABLE", "Button is not interactable.", before);
            }
            button.onClick.Invoke();
            return VerifyTransition(before, "select_button=" + p.optionIndex.Value,
                "SELECT_BUTTON_TRANSITION", "SELECT_BUTTON_CLICK_UNVERIFIED",
                "UNKNOWN", "DO_NOT_RETRY_SAME_INTENT", latest =>
                    ButtonWindowChanged(!WindowActive(ui) || ui.Destoryed, SceneChanged(before, latest),
                        foreground, ActiveForeground()));
        }

        internal WorldTriggerResult ExecWorldSelectSkill(WorldSnapshotDto before, CommandPayload p)
        {
            PendingUpgradeState activePending = pendingUpgrade;
            if (p.modalSessionId != null && (before.selectSkill == null || before.selectSkill.modalSessionId != p.modalSessionId) ||
                p.modalRevision.HasValue && (before.selectSkill == null || before.selectSkill.modalRevision != p.modalRevision))
                return WorldTriggerResult.Reject(409, "STALE_MODAL_OPTION", "Refresh the current skill selector.", before);
            if (p.modalCancel == true)
                return before.selectSkill == null
                    ? WorldTriggerResult.Reject(409, "SELECT_SKILL_NOT_ACTIVE", "No active skill selector.", before)
                    : CancelNativeSkillSelector(before, WorldStateReader.FindActiveSelectSkillList());
            SkillSelectModalObservation preSelObs = null;
            int skillsBefore = -1;
            List<string> skillKeysBefore = null;
            Action<List<string>> upgradeAutoTrim = null;
            if (activePending != null && p.modalCancel != true)
            {
                preSelObs = levelUpPrimitives.InspectSkillSelectionModal();
                string preAttrErr;
                if (!IsAttributedUpgradeModal(preSelObs, before, activePending, out preAttrErr))
                {
                    return WorldTriggerResult.Reject(409, "UPGRADE_MODAL_ATTRIBUTION_MISMATCH",
                        "Active SelectSkillList cannot be attributed to pending upgrade for charIndex="
                        + activePending.charIndex + ": " + (preAttrErr ?? "unattributed modal") + ".",
                        before,
                        new CommandVerificationDto
                        {
                            accepted = false,
                            executed = false,
                            effectObserved = false,
                            evidenceType = "NONE_UNVERIFIED",
                            lifecyclePhase = activePending.phase
                        });
                }
                if (levelUpPrimitives.TryReadCharacterSkills(activePending.charIndex, out skillsBefore, out skillKeysBefore))
                    upgradeAutoTrim = levelUpPrimitives.CaptureSkillAutoTrim(activePending.charIndex);
            }

            CampEnforceActions.Application enforcement = null;
            var option = p.modalCancel != true && before.selectSkill != null
                ? RequestedWorldSkill(before.selectSkill, p) : null;
            var effect = option != null ? CampEnforceActions.TargetEffect(option.worldSkill) : null;
            if (effect != null)
            {
                var shown = before.selectSkill.enforcement;
                enforcement = CampEnforceActions.Application.Capture(option.worldSkill, effect);
                if (activePending != null || shown == null || shown.options[0].button != effect || enforcement == null)
                    return WorldTriggerResult.Reject(409, "ENFORCEMENT_TARGET_UNAVAILABLE",
                        "Cannot bind the effect to the intended party skill.", before);
            }

            var bookOption = activePending == null && option != null && !string.IsNullOrEmpty(option.bookLearnerKey)
                ? option : null;
            List<string> bookBaseline = bookOption == null ? null :
                WorldBookLearning.Skills(before, bookOption.bookLearnerKey, definitionKeys: true);
            var bookRun = bookOption == null ? null : PlayData.TSavedata;
            if (bookOption != null && (bookRun == null || bookBaseline == null))
                return WorldTriggerResult.Reject(409, "BOOK_OWNER_UNAVAILABLE", "Cannot read the skill book recipient.", before);

            // Native upgrades can also originate from gameplay, such as fourth-member recruitment.
            Character nativeLearner = activePending == null && option != null && enforcement == null && bookOption == null
                ? ReadNativeUpgradeLearner(option) : null;
            TempSaveData nativeRun = nativeLearner != null ? PlayData.TSavedata : null;
            var nativeBaseline = nativeLearner != null ? WorldBookLearning.Skills(before, nativeLearner.KeyData) : null;
            if (nativeLearner != null && (nativeRun == null || nativeRun.Party == null ||
                !nativeRun.Party.Exists(member => ReferenceEquals(member, nativeLearner)) || nativeBaseline == null))
                return WorldTriggerResult.Reject(409, "NATIVE_UPGRADE_OWNER_UNAVAILABLE",
                    "Cannot read the native upgrade recipient.", before);

            int? mistChoice = option == null ? null : BloodyMistChoiceIndex(option.WorldSkillDefinitionKey);
            var callback = ReadMidgameSkillCallback(option, mistChoice);
            var midgameRun = callback != null ? PlayData.TSavedata : null;
            bool sacrifice = callback != null && callback.Target is RE_SacrificeSkill;
            var sacrificeOwner = sacrifice ? option.worldLearner : null;
            var displayedSkill = sacrifice ? option.worldSkill.CharinfoSkilldata : null;
            var sacrificeBefore = sacrifice && sacrificeOwner != null && sacrificeOwner.SkillDatas != null
                ? new List<CharInfoSkillData>(sacrificeOwner.SkillDatas) : null;
            if (callback != null && (midgameRun == null ||
                (sacrifice && (!ReferenceEquals(sacrificeOwner, option.worldSkill.Master != null ? option.worldSkill.Master.Info : null) ||
                    sacrificeOwner == null || midgameRun.Party == null ||
                    !midgameRun.Party.Exists(member => ReferenceEquals(member, sacrificeOwner)) ||
                    displayedSkill == null || sacrificeBefore == null ||
                    sacrificeBefore.Count(skill => skill == displayedSkill) != 1)) ||
                (callback.Target is UI_BloodyMistUp && (midgameRun.bMist == null || midgameRun.bMist.Level != 3))))
                return WorldTriggerResult.Reject(409, "MIDGAME_SKILL_CHOICE_UNAVAILABLE",
                    "The native skill choice no longer matches its owner.", before);

            // ButtonDel uses CharInfoSkillData.operator ==, which equates runtime copies by Seed.
            // Bind that native match to the exact saved object before invoking the callback.
            var sacrificedSkill = sacrifice ? sacrificeBefore.Find(skill => skill == displayedSkill) : null;
            int? autoPruneMinimum = sacrifice && SaveManager.savemanager != null && !SaveManager.NowData.GameOptions.DefultSkillDelete
                ? (int?)midgameRun.SkillMinNum : null;

            WorldTriggerResult nativeSettlement = null;
            if (activePending == null && enforcement == null && bookOption == null &&
                nativeLearner == null && callback == null && option != null && option.interactable)
            {
                var selector = WorldStateReader.FindActiveSelectSkillList();
                nativeSettlement = selector != null ? CaptureNativeSkillChoice(before, selector, option) : null;
                if (nativeSettlement == null)
                    return WorldTriggerResult.Reject(409, "SKILL_CHOICE_EVIDENCE_UNAVAILABLE",
                        "Cannot bind this option to an audited native effect.", before);
            }

            string selectedSkillKey;
            int errHttpCode;
            string errCode;
            string errMsg;
            if (!levelUpPrimitives.TryExecuteWorldSelectSkillRaw(before, p, out selectedSkillKey, out errHttpCode, out errCode, out errMsg))
            {
                return WorldTriggerResult.Reject(errHttpCode > 0 ? errHttpCode : 409, errCode ?? "SELECT_SKILL_FAILED", errMsg ?? "Failed to select skill.", before);
            }

            if (enforcement != null) return VerifyEnforcement(before, enforcement);
            if (callback != null)
            {
                return VerifyTransition(before, callback.Method.Name,
                    sacrifice ? "KNOWLEDGE_SACRIFICED" : "BLOODY_MIST_OPTION_APPLIED",
                    "MIDGAME_SKILL_CHOICE_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                    {
                        if (!ReferenceEquals(PlayData.TSavedata, midgameRun) || latest.sessionId != before.sessionId ||
                            (latest.selectSkill != null && latest.selectSkill.modalSessionId == before.selectSkill.modalSessionId))
                            return false;
                        if (sacrifice)
                            return midgameRun.Party != null && midgameRun.Party.Exists(member => ReferenceEquals(member, sacrificeOwner)) &&
                                KnowledgeSacrificeObserved(sacrificeBefore, sacrificeOwner.SkillDatas, sacrificedSkill, autoPruneMinimum);
                        var offer = (UI_BloodyMistUp)callback.Target;
                        return BloodyMistChoiceApplied(mistChoice, latest.sceneMode,
                            () => WorldStateReader.IsCampUiVisible(offer.Main),
                            midgameRun.bMist == null ? (int?)null : midgameRun.bMist.Level,
                            midgameRun.bMist == null ? (int?)null : midgameRun.bMist.Level3_Option);
                    });
            }
            if (bookOption != null)
                return VerifyBookChoice(before, bookOption, bookBaseline,
                    () => ReferenceEquals(bookRun, PlayData.TSavedata) && WorldBookLearning.SameLearner(bookOption));
            if (nativeLearner != null)
                return VerifyNativeUpgradeChoice(before, option, nativeRun, nativeLearner, nativeBaseline);
            if (nativeSettlement != null) return nativeSettlement;
            if (activePending == null)
                return WorldTriggerResult.OutcomeUnknown(500, "NATIVE_CHOICE_UNVERIFIED",
                    "The native choice returned without bound evidence.", before);

            // Stage C (UPGRADE_COMPLETED) or chained bonus skill choice (Difficulty 2 LV 2):
            // Independently verify via multiset key diff that the EXACT selectedSkillKey entered Character.SkillDatas!
            // Choosing skill A while character actually receives skill B MUST NOT pass!
            int skillsAfter = -1;
            List<string> skillKeysAfter = null;
            bool skillsReadable = levelUpPrimitives.TryReadCharacterSkills(activePending.charIndex, out skillsAfter, out skillKeysAfter);
            string skillMismatchReason = null;
            bool exactSkillAdded = skillsReadable
                && skillsBefore >= 0
                && VerifySelectedSkillAdded(selectedSkillKey, skillKeysBefore, skillKeysAfter, upgradeAutoTrim, out skillMismatchReason);
            if (!exactSkillAdded)
            {
                // Keep pendingUpgrade armed in UPGRADE_UNKNOWN so duplicate char_stat_level_up remains blocked!
                activePending.phase = "UPGRADE_UNKNOWN";
                activePending.faultDetail = "UPGRADE_SKILL_ADD_NOT_VERIFIED:" + (skillMismatchReason ?? "unreadable");
                return WorldTriggerResult.OutcomeUnknown(
                    500,
                    "UPGRADE_SKILL_ADD_NOT_VERIFIED",
                    string.Format("Selected skill ({0}) for pending upgrade on char {1} was not verified in Character.SkillDatas ({2}->{3}): {4}.",
                        selectedSkillKey ?? "unknown", activePending.charIndex, skillsBefore, skillsAfter,
                        skillMismatchReason ?? "skill list unreadable"),
                    before,
                    new CommandVerificationDto
                    {
                        accepted = true,
                        executed = true,
                        effectObserved = false,
                        evidenceType = "NONE_UNVERIFIED",
                        lifecyclePhase = "UPGRADE_UNKNOWN"
                    });
            }

            if (preSelObs != null && !string.IsNullOrEmpty(preSelObs.modalInstanceId))
            {
                activePending.consumedModalInstanceIds.Add(preSelObs.modalInstanceId);
            }
            activePending.completedSkillSelections += 1;
            activePending.baselineSkillCount = skillsAfter;
            string choiceDetail = string.Format("world_select_skill={0}_char={1}_skills={2}->{3}_choice={4}/{5}",
                selectedSkillKey ?? "selected", activePending.charIndex, skillsBefore, skillsAfter,
                activePending.completedSkillSelections, activePending.expectedSkillSelections);

            // Chained 2nd skill selection (e.g., Difficulty 2 upgrading to LV 2): wait for a NEW attributed SelectSkillList!
            if (activePending.completedSkillSelections < activePending.expectedSkillSelections)
            {
                activePending.phase = "UPGRADE_TRIGGERED";
                var chainVerif = new CommandVerificationDto
                {
                    accepted = true,
                    executed = true,
                    effectObserved = true,
                    evidenceType = "UPGRADE_SKILL_KEY_ADDED",
                    lifecyclePhase = "UPGRADE_TRIGGERED"
                };
                return WorldTriggerResult.PendingEvaluation(before, choiceDetail, (snap, isTimeout) =>
                {
                    SkillSelectModalObservation obs = levelUpPrimitives.InspectSkillSelectionModal();
                    string nextMismatch;
                    if (IsAttributedUpgradeModal(obs, snap, activePending, out nextMismatch))
                    {
                        activePending.phase = "UPGRADE_READY";
                        return CustomSettleDecision.Succeeded(
                            CommandStatus.SucceededAwaitingModalChoice,
                            "UPGRADE_READY",
                            "Skill choice " + activePending.completedSkillSelections + "/" + activePending.expectedSkillSelections + " verified; next attributed SelectSkillList (" + obs.modalInstanceId + ") is ready.",
                            choiceDetail + "_nextModal=" + obs.modalInstanceId + "_nextOptions=" + obs.interactableOptionCount,
                            "SelectSkillList",
                            "UPGRADE_MODAL_ATTRIBUTED");
                    }
                    if (isTimeout)
                    {
                        return CustomSettleDecision.Unknown(
                            504,
                            "UPGRADE_SKILL_SELECT_PENDING",
                            "Skill choice " + activePending.completedSkillSelections + "/" + activePending.expectedSkillSelections + " verified, but next attributed SelectSkillList is still pending: " + (nextMismatch ?? "timeout"),
                            "UPGRADE_TRIGGERED",
                            choiceDetail);
                    }
                    return CustomSettleDecision.Continue();
                }, chainVerif);
            }

            // All expected skill selections verified by exact skill key -> Stage C UPGRADE_COMPLETED!
            pendingUpgrade = null;
            return WorldTriggerResult.Verified(before, choiceDetail, new CommandVerificationDto
            {
                accepted = true,
                executed = true,
                effectObserved = true,
                evidenceType = "UPGRADE_SKILL_KEY_ADDED",
                lifecyclePhase = "UPGRADE_COMPLETED"
            });
        }

        internal static int? BloodyMistChoiceIndex(string definitionKey)
        {
            if (definitionKey == GDEItemKeys.Skill_S_BloodyMist3_0) return 0;
            if (definitionKey == GDEItemKeys.Skill_S_BloodyMist3_1) return 1;
            return null;
        }

        internal static bool BloodyMistChoiceApplied(int? expected, string sceneMode, Func<bool> campVisible,
            int? level, int? appliedOption)
        {
            return expected.HasValue && sceneMode == "camp" && campVisible() &&
                level == 3 && appliedOption == expected;
        }

        internal static bool IsBloodyMistChoiceCallback(Delegate callback, int? mistChoice)
        {
            return mistChoice.HasValue && callback.Target is UI_BloodyMistUp &&
                callback.Method.Name == "BloodyMist3Option";
        }

        private static Delegate ReadMidgameSkillCallback(ModalOptionDto option, int? mistChoice)
        {
            var button = option != null && option.worldSkill != null ? option.worldSkill.MyButton : null;
            var callbacks = button != null ? button.ClickDelegate : null;
            if (callbacks == null) return null;
            return callbacks.GetInvocationList().FirstOrDefault(callback =>
                (callback.Target is RE_SacrificeSkill && callback.Method.Name == "ButtonDel") ||
                IsBloodyMistChoiceCallback(callback, mistChoice));
        }

        private static bool IsSacrificePlaceholder(CharInfoSkillData skill)
        {
            return skill != null && skill.SkillInfo != null &&
                (skill.SkillInfo.Key == GameDataEditor.GDEItemKeys.Skill_S_SacrificeSkill ||
                 skill.SkillInfo.KeyID == GameDataEditor.GDEItemKeys.Skill_S_SacrificeSkill);
        }

        internal static bool KnowledgeSacrificeObserved(List<CharInfoSkillData> before, List<CharInfoSkillData> after,
            CharInfoSkillData selected, int? autoPruneMinimum = null)
        {
            if (before == null || after == null || selected == null || after.Exists(skill => ReferenceEquals(skill, selected)))
                return false;
            var unmatched = new List<CharInfoSkillData>(before);
            int index = unmatched.FindIndex(skill => ReferenceEquals(skill, selected));
            if (index < 0) return false;
            unmatched.RemoveAt(index);

            // SkillAdd may remove the first Sacrificed Knowledge above the native minimum.
            // If none existed before the click, the new placeholder itself was pruned.
            bool expectReplacement = true;
            int allowedDefaultRemovals = 0;
            if (autoPruneMinimum.HasValue && before.Count > autoPruneMinimum.Value)
            {
                index = unmatched.FindIndex(IsSacrificePlaceholder);
                if (index < 0) expectReplacement = false;
                else unmatched.RemoveAt(index);
                allowedDefaultRemovals = Math.Min(before.Count - 1 - autoPruneMinimum.Value,
                    unmatched.Count(skill => skill != null && skill.SkillInfo != null &&
                        skill.SkillInfo.Category != null && skill.SkillInfo.Category.Key == GameDataEditor.GDEItemKeys.SkillCategory_DefultSkill));
            }

            bool replacementObserved = false;
            foreach (var skill in after)
            {
                index = unmatched.FindIndex(old => ReferenceEquals(old, skill));
                if (index >= 0) unmatched.RemoveAt(index);
                else if (expectReplacement && !replacementObserved && IsSacrificePlaceholder(skill) &&
                    !before.Exists(old => ReferenceEquals(old, skill)))
                    replacementObserved = true;
                else return false;
            }
            return replacementObserved == expectReplacement && unmatched.Count == allowedDefaultRemovals &&
                unmatched.All(skill => skill != null && skill.SkillInfo != null && skill.SkillInfo.Category != null &&
                    skill.SkillInfo.Category.Key == GameDataEditor.GDEItemKeys.SkillCategory_DefultSkill);
        }

        internal static bool IsForegroundItemSelector(SelectItemUI selector)
        {
            return ForegroundMapInventoryModal(selector, null);
        }

        internal static bool CanCancelItemSelector(SelectItemUI selector)
        {
            return IsForegroundItemSelector(selector) && selector.BackButton != null &&
                selector.BackButton.activeInHierarchy && selector.BackButtonFunc != null;
        }

        private WorldTriggerResult ExecWorldSelectItem(WorldSnapshotDto before, CommandPayload p, string expectedStateHash)
        {
            SelectItemUI ui = WorldStateReader.FindActive<SelectItemUI>();
            if (!IsForegroundItemSelector(ui))
                return WorldTriggerResult.Reject(409, "SELECT_ITEM_NOT_ACTIVE", "SelectItemUI is not in the foreground.", before);
            if (!p.optionIndex.HasValue) return WorldTriggerResult.Reject(400, "MISSING_OPTION_INDEX", "payload.optionIndex is required.", before);

            List<RandomItemBtn> active = CampAnvilActions.ResultButtons(ui);
            if (p.optionIndex.Value < 0 || p.optionIndex.Value >= active.Count)
            {
                return WorldTriggerResult.Reject(400, "INVALID_OPTION_INDEX", "SelectItemUI option index out of range.", before);
            }
            RandomItemBtn choice = active[p.optionIndex.Value];
            WorldTriggerResult verifiedChoice = TrySelectItemIntoReward(before, ui, choice, p.optionIndex.Value, expectedStateHash);
            if (verifiedChoice != null) return verifiedChoice;

            return SelectItemWithNativeCallback(before, ui, choice, p.optionIndex.Value, expectedStateHash);
        }

        internal static bool ConfirmBoundUnlock(WorldSnapshotDto before, int foregroundId, Action confirm)
        {
            if (!WorldStateReader.IsPopupSnapshot(before, typeof(UnlockWindow).Name) ||
                before.eventOutcomeWindowInstanceId != foregroundId) return false;
            confirm();
            return true;
        }

        internal static WorldTriggerResult CancelPopupByBack(WorldSnapshotDto before, string uiName,
            bool disableBack, Action back, Func<bool> closed)
        {
            if (disableBack)
                return WorldTriggerResult.Reject(409, "CANCEL_UNAVAILABLE", "The popup disables Back.", before);
            back();
            return VerifyTransition(before, "UIManager.BackButton", "UI_CANCELLED", "UI_CANCEL_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest => closed(),
                new List<string> { "ui_closed:" + uiName });
        }

        private WorldTriggerResult ExecWorldCancelUi(WorldSnapshotDto before)
        {
            if (WorldStateReader.IsPopupSnapshot(before, typeof(UnlockWindow).Name))
            {
                var unlock = WorldStateReader.ForegroundUnlock();
                if (unlock == null || !ConfirmBoundUnlock(before, unlock.GetInstanceID(), unlock.Delete))
                    return WorldTriggerResult.Reject(409, "STALE_STATE", "The unlock window has changed.", before);
                return VerifyTransition(before, "UnlockWindow.Delete", "UI_CANCELLED", "UI_CANCEL_UNVERIFIED",
                    "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest => !WindowActive(unlock));
            }
            if (before.sceneMode == ItemIdentificationActions.Scene) return ExecCancelIdentification(before);
            if (before.sceneMode == "use_necklace")
            {
                var ui = WorldStateReader.FindActive<UseNecklaceUI>();
                if (!EndgameTrueEndingActions.CanCancelNecklace(ui)) return EndgameUnavailable(before);
                ui.ESC();
                return SettleEndgame(before, "Close necklace window", (latest, deadline) =>
                    latest != null && !WindowActive(ui)
                        ? EndgameFrameBinding.Verified("NECKLACE_WINDOW_CLOSED", "The necklace window closed.")
                        : EndgameFrameBinding.Pending(deadline, "NECKLACE_CANCEL_UNVERIFIED", "The necklace window is still active."));
            }
            if (before.sceneMode == "bloody_mist")
            {
                var mist = WorldStateReader.FindActive<UI_BloodyMistUp>();
                if (mist == null || mist.DisableBack || !ReferenceEquals(UIManager.NowActiveUI, mist))
                    return WorldTriggerResult.Reject(409, "BLOODY_MIST_CANCEL_UNAVAILABLE",
                        "Blood Mist is applying or awaiting acknowledgement.", before);
                mist.ESC();
                return VerifyTransition(before, "UI_BloodyMistUp.ESC", "BLOODY_MIST_OFFER_CLOSED",
                    "BLOODY_MIST_CANCEL_UNVERIFIED", "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                    latest => latest.sceneMode == "camp" && !WindowActive(mist));
            }
            if (before.sceneMode == "enforce_complete")
            {
                var enfComp = WorldStateReader.ResolveActivePopupRoot() as UI_EnforceComplete;
                if (enfComp == null || before.eventOutcomeWindowInstanceId != enfComp.GetInstanceID())
                    return WorldTriggerResult.Reject(409, "STALE_STATE", "The enforcement confirmation has changed.", before);
                enfComp.SelfDestroy();
                return VerifyTransition(before, "UI_EnforceComplete.SelfDestroy", "UI_CANCELLED", "UI_CANCEL_UNVERIFIED",
                    "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest => !WindowActive(enfComp),
                    new List<string> { "ui_closed:UI_EnforceComplete" });
            }
            if (before.sceneMode == "modal_popup" || before.sceneMode == "hope_mode")
            {
                UI popup = WorldStateReader.ResolveActivePopupRoot();
                if (popup == null || !WorldStateReader.IsPopupSnapshot(before, popup.GetType().Name) ||
                    before.eventOutcomeWindowInstanceId != popup.GetInstanceID())
                    return WorldTriggerResult.Reject(409, "STALE_STATE", "The popup has changed.", before);
                var campItems = popup as UI_Camp;
                if (campItems != null)
                {
                    if (campItems.DisableBack)
                        return WorldTriggerResult.Reject(409, "CANCEL_UNAVAILABLE", "The camp panel disables Back.", before);
                    campItems.Delete();
                    return VerifyTransition(before, "UI_Camp.Delete", "UI_CANCELLED", "UI_CANCEL_UNVERIFIED",
                        "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                        latest => !WorldStateReader.IsPopupSnapshot(latest, typeof(UI_Camp).Name)
                            && (!WindowActive(campItems) || campItems.Destoryed),
                        new List<string> { "ui_closed:UI_Camp" });
                }
                if (!ReferenceEquals(popup, UIManager.NowActiveUI))
                    return WorldTriggerResult.Reject(409, "STALE_STATE", "The popup lost focus.", before);
                return CancelPopupByBack(before, popup.GetType().Name, popup.DisableBack,
                    () => UIManager.BackButton(), () => !WindowActive(popup));
            }
            SelectSkillList ssl = WorldStateReader.FindActive<SelectSkillList>();
            if (ssl != null && !ssl.Destoryed)
                return CancelNativeSkillSelector(before, ssl);
            SelectItemUI si = WorldStateReader.FindActive<SelectItemUI>();
            if (si != null)
            {
                if (before.sceneMode != "select_item" || before.selectItem == null ||
                    !before.selectItem.canCancel || !CanCancelItemSelector(si))
                    return WorldTriggerResult.Reject(409, "CANCEL_UNAVAILABLE", "The item chooser has no usable Back action.", before);
                var run = PlayData.TSavedata;
                si.ESC();
                return VerifyNativeChoice(before, "SelectItemUI.ESC", "UI_CANCELLED",
                    () => !WindowActive(si), () => ReferenceEquals(PlayData.TSavedata, run), reversible: true);
            }
            if (before.sceneMode == "camp_recruit") return ExecCampRecruitCancel(before);
            CampAnvilEvent ca = WorldStateReader.FindActive<CampAnvilEvent>();
            if (ca != null)
            {
                ca.ESC();
                return VerifyTransition(before, "CampAnvilEvent.ESC", "UI_CANCELLED", "UI_CANCEL_UNVERIFIED",
                    "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest => !WindowActive(ca),
                    new List<string> { "ui_closed:CampAnvilEvent" });
            }
            SelectButtons sb = WorldStateReader.FindActive<SelectButtons>();
            if (sb != null && !sb.ClickNoCancel)
            {
                sb.Delete();
                return VerifyTransition(before, "SelectButtons.Delete", "UI_CANCELLED", "UI_CANCEL_UNVERIFIED",
                    "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest => !WindowActive(sb),
                    new List<string> { "ui_closed:SelectButtons" });
            }
            if (UIManager.NowActiveUI != null && !UIManager.NowActiveUI.Destoryed)
            {
                UI activeUi = UIManager.NowActiveUI;
                return CancelPopupByBack(before, activeUi.GetType().Name, activeUi.DisableBack,
                    () => UIManager.BackButton(), () => !WindowActive(activeUi));
            }
            return WorldTriggerResult.Reject(409, "NO_CANCELLABLE_UI", "No cancellable UI is active.", before);
        }
    }
}
