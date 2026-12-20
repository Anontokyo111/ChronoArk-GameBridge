using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        // ==================== Dialogue & Run Result ====================

        private WorldTriggerResult ExecDialogueAdvance(WorldSnapshotDto before)
        {
            return AdvanceDialogue(before, routePrimitives.ReadDialogueState(),
                routePrimitives.InvokeDialogueNextRaw, routePrimitives.ReadDialogueState);
        }

        internal static WorldTriggerResult AdvanceDialogue(WorldSnapshotDto before, DialogueProgressSnapshot beforeDiag,
            Action<DialogueProgressSnapshot> next, Func<DialogueProgressSnapshot> read)
        {
            if (beforeDiag == null || !beforeDiag.isActive)
            {
                return WorldTriggerResult.Reject(409, "DIALOGUE_NOT_ACTIVE", "No active dialogue.", before);
            }
            if (beforeDiag.isChoice)
            {
                if (beforeDiag.choiceCount > 0)
                {
                    return WorldTriggerResult.Reject(409, "DIALOGUE_AWAITING_CHOICE",
                        "Active dialogue is awaiting player choice (" + beforeDiag.choiceCount + " option(s)); use dialogue_choose instead of dialogue_advance.", before);
                }
                return WorldTriggerResult.Reject(409, "DIALOGUE_CHOICE_UNREADABLE",
                    "Active dialogue signals a player choice, but no ChoiceButton options are currently readable; refusing blind dialogue_advance.", before);
            }

            var ui = beforeDiag.nativeHandle as DialogueUI;
            bool native = !ReferenceEquals(ui, null);
            string blockedReason;
            if (!WorldStateReader.CanAdvanceDialogue(native && ui.KeyDelayB, beforeDiag.nowPrinting,
                native && ui.NoSkip, beforeDiag.maxText, out blockedReason))
                return WorldTriggerResult.Reject(409, blockedReason, blockedReason == "DIALOGUE_KEY_DELAY" ?
                    "Dialogue input is cooling down." : "Wait for this line to finish printing.", before);

            bool accelerated = false;
            try
            {
                next(beforeDiag);
                if (beforeDiag.nowPrinting)
                {
                    // Capture the acknowledgement before KeyDelay clears it. A route without
                    // a native UI can demonstrate only a synchronous finish at dispatch.
                    if (native) accelerated = ui.FastText && ui.KeyDelayB;
                    else
                    {
                        var immediate = read();
                        accelerated = immediate != null && immediate.isActive && !immediate.nowPrinting;
                    }
                }
            }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, "DIALOGUE_ADVANCE_EXCEPTION",
                    "DialogueUI.NextClick(false) threw: " + ex.GetType().Name + ": " + ex.Message, before,
                    new CommandVerificationDto
                    {
                        accepted = true,
                        executed = true,
                        effectObserved = false,
                        evidenceType = "NONE_UNVERIFIED",
                        lifecyclePhase = "DIALOGUE_ADVANCE_UNVERIFIED"
                    });
            }

            string baseDetail = "dialogue_advance(idx=" + beforeDiag.textIndex + ",printing=" + beforeDiag.nowPrinting + ")";
            var initVerif = new CommandVerificationDto
            {
                accepted = true,
                executed = true,
                effectObserved = false,
                evidenceType = "NONE_UNVERIFIED",
                lifecyclePhase = "DIALOGUE_ADVANCE_TRIGGERED"
            };
            return WorldTriggerResult.PendingEvaluation(before, baseDetail, (snap, isTimeout) =>
            {
                DialogueProgressSnapshot afterDiag = read();
                if (afterDiag == null || !afterDiag.isActive)
                {
                    return CustomSettleDecision.Succeeded(
                        CommandStatus.Succeeded,
                        "DIALOGUE_CLOSED",
                        "Dialogue finished and closed cleanly.",
                        baseDetail + "->closed",
                        null,
                        "DIALOGUE_PROGRESSED");
                }
                bool printFinished = accelerated && !afterDiag.nowPrinting &&
                    ReferenceEquals(beforeDiag.nativeHandle, afterDiag.nativeHandle);
                // Both MainText and TextIndex change as the same line is revealed.
                bool lineChanged = !string.Equals(beforeDiag.maxText, afterDiag.maxText, StringComparison.Ordinal)
                    || !string.Equals(beforeDiag.speaker, afterDiag.speaker, StringComparison.Ordinal);
                bool enteredChoice = !beforeDiag.isChoice && afterDiag.isChoice && afterDiag.choiceCount > 0;

                if (printFinished || lineChanged || enteredChoice)
                {
                    string reason = enteredChoice ? "choice_opened"
                        : (lineChanged ? "line_changed" : "print_completed");
                    return CustomSettleDecision.Succeeded(
                        CommandStatus.Succeeded,
                        "DIALOGUE_ADVANCED",
                        "Dialogue advance verified (" + reason + ").",
                        baseDetail + "->" + reason,
                        null,
                        "DIALOGUE_PROGRESSED");
                }

                if (isTimeout)
                {
                    return CustomSettleDecision.Unknown(
                        500,
                        "DIALOGUE_ADVANCE_UNVERIFIED",
                        "DialogueUI.NextClick returned without changing the dialogue line, printing state, choice state, or closing dialogue.",
                        "DIALOGUE_ADVANCE_UNVERIFIED",
                        baseDetail);
                }
                return CustomSettleDecision.Continue();
            }, initVerif);
        }

        private WorldTriggerResult ExecDialogueSkip(WorldSnapshotDto before, bool enable)
        {
            DialogueProgressSnapshot beforeDiag = routePrimitives.ReadDialogueState();
            if (beforeDiag == null || !beforeDiag.isActive)
            {
                return WorldTriggerResult.Reject(409, "DIALOGUE_NOT_ACTIVE", "No active dialogue.", before);
            }
            if (beforeDiag.isChoice)
            {
                string code = beforeDiag.choiceCount > 0 ? "DIALOGUE_AWAITING_CHOICE" : "DIALOGUE_CHOICE_UNREADABLE";
                return WorldTriggerResult.Reject(409, code,
                    "Active dialogue is awaiting a player choice; refusing dialogue_skip so a choice is never bypassed.", before);
            }
            DialogueUI d = beforeDiag.nativeHandle as DialogueUI;
            if (d == null || !d.IsUseing) return WorldTriggerResult.Reject(409, "DIALOGUE_NOT_ACTIVE", "No active dialogue.", before);
            if (enable && !WorldStateReader.CanEnableDialogueSkip(d))
                return WorldTriggerResult.Reject(409, "DIALOGUE_NOT_SKIPPABLE", "Current dialogue cannot be skipped.", before);
            if (d.SkipButtonToggle == enable)
                return WorldTriggerResult.Reject(409, "DIALOGUE_SKIP_ALREADY_SET", "Dialogue fast-forward is already in the requested state.", before);
            d.SkipButtonClick();
            // The native method synchronously flips SkipButtonToggle. Update can
            // clear it again at the next story boundary, before settlement runs.
            return VerifyDialogueToggle(before, enable, d != null && d.SkipButtonToggle == enable);
        }

        internal static WorldTriggerResult VerifyDialogueToggle(WorldSnapshotDto before, bool enable, bool toggled)
        {
            var facts = new List<string>();
            return VerifyTransition(
                before,
                enable ? "dialogue_skip" : "dialogue_stop_skip",
                enable ? "DIALOGUE_SKIP_VERIFIED" : "DIALOGUE_STOP_SKIP_VERIFIED",
                "DIALOGUE_SKIP_UNVERIFIED",
                "REVERSIBLE",
                "REOBSERVE_AND_DECIDE",
                latest =>
                {
                    if (!toggled || latest.sessionId != before.sessionId || latest.sequence <= before.sequence)
                        return false;
                    facts.Clear();
                    facts.Add(enable ? "dialogue_fast_forward_enabled_at_dispatch" : "dialogue_fast_forward_disabled_at_dispatch");
                    if (latest.dialogue == null) facts.Add("dialogue_not_in_foreground_after_dispatch");
                    else facts.Add(latest.dialogue.skipActive ? "dialogue_fast_forward_enabled" : "dialogue_fast_forward_disabled");
                    return true;
                }, facts);
        }

        private WorldTriggerResult ExecDialogueChoose(WorldSnapshotDto before, CommandPayload p)
        {
            DialogueUI d = (UIManager.inst != null && UIManager.inst.TextDialogue != null && UIManager.inst.TextDialogue.IsUseing)
                ? UIManager.inst.TextDialogue
                : WorldStateReader.FindActive<DialogueUI>();
            if (d == null || !d.IsUseing) return WorldTriggerResult.Reject(409, "DIALOGUE_NOT_ACTIVE", "No active dialogue.", before);
            bool isChoice = d.UseChoice || (d.ChoiceObject != null && d.ChoiceObject.activeInHierarchy);
            if (!isChoice)
            {
                return WorldTriggerResult.Reject(409, "DIALOGUE_NOT_CHOICE", "Active dialogue is not presenting choices.", before);
            }
            List<ChoiceButton> active = WorldStateReader.ReadActiveDialogueChoiceButtons(d);
            if (active.Count == 0)
            {
                return WorldTriggerResult.Reject(409, "DIALOGUE_CHOICE_UNREADABLE",
                    "Dialogue signals choices, but no ChoiceButton instances are currently readable.", before);
            }
            int idx = p.optionIndex.HasValue ? p.optionIndex.Value : 0;
            if (idx < 0 || idx >= active.Count)
            {
                return WorldTriggerResult.Reject(400, "INVALID_OPTION_INDEX",
                    "Dialogue choice optionIndex=" + idx + " out of range (count=" + active.Count + ").", before);
            }
            ChoiceButton chosen = active[idx];
            if (!WorldStateReader.IsDialogueChoiceInteractable(chosen))
            {
                return WorldTriggerResult.Reject(409, "DIALOGUE_CHOICE_DISABLED",
                    "Dialogue choice optionIndex=" + idx + " is disabled or already consumed.", before);
            }

            string label = WorldStateReader.ReadDialogueChoiceLabel(chosen, idx);
            int beforeIdx = d.TextIndex;
            string beforeMaxText = d.MaxText;
            chosen.CallOption();
            bool endFlagSet = chosen.EndFlag;
            var facts = new List<string> { "dialogue_choice_invoked:" + idx + ":" + label };
            if (endFlagSet) facts.Add("choice_button_consumed:true");

            return VerifyTransition(
                before,
                "dialogue_choice=" + idx + "(" + label + ")",
                "DIALOGUE_CHOICE_VERIFIED",
                "DIALOGUE_CHOICE_UNVERIFIED",
                "IRREVERSIBLE",
                "DO_NOT_RETRY_SAME_INTENT",
                latest =>
                {
                    if (!chosen.EndFlag) return false;
                    if (d == null || !d.IsUseing || latest.sceneMode != "dialogue") return true;
                    if (!d.UseChoice && (d.ChoiceObject == null || !d.ChoiceObject.activeInHierarchy)) return true;
                    return d.TextIndex != beforeIdx || !string.Equals(d.MaxText, beforeMaxText, StringComparison.Ordinal);
                },
                facts,
                new List<string> { "dialogue_transition_pending" },
                facts);
        }

        private WorldTriggerResult ExecResultContinue(WorldSnapshotDto before)
        {
            if (before.sceneMode != "run_result" || before.runResult == null || !before.runResult.canContinue)
                return WorldTriggerResult.Reject(409, "RESULT_UI_NOT_ACTIVE", "A readable run result is required.", before);
            ResultUI r = WorldStateReader.FindActive<ResultUI>();
            if (r != null)
            {
                var run = PlayData.TSavedata;
                r.ContinueClick();
                return VerifyResultContinue(before, "ResultUI.ContinueClick",
                    latest => ResultContinueObserved(!WindowActive(r), SceneChanged(before, latest))
                        && run != null && run.IsResult);
            }
            LoopScript loop = LoopScript.NowOn ? WorldStateReader.FindActive<LoopScript>() : null;
            if (loop != null)
            {
                if (loop.LastBossClear) loop.EndingRestart_LastBossClear();
                else if (loop.FirstEnding) loop.FirstEndingRestart();
                else if (loop.ClearTemp) loop.EndingRestart_Nomal();
                else loop.GameoverEnd();
                return VerifyResultContinue(before, "LoopScript.End",
                    latest => ResultContinueObserved(!WindowActive(loop) || !LoopScript.NowOn, SceneChanged(before, latest)));
            }
            return WorldTriggerResult.Reject(409, "RESULT_UI_NOT_ACTIVE", "No ResultUI or LoopScript active.", before);
        }
    }
}
