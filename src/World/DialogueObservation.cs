using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        internal static List<ChoiceButton> ReadActiveDialogueChoiceButtons(DialogueUI ui)
        {
            var result = new List<ChoiceButton>();
            if (ui == null || ui.ChoiceLIst == null) return result;
            try
            {
                ChoiceButton[] btns = ui.ChoiceLIst.GetComponentsInChildren<ChoiceButton>(false);
                if (btns != null)
                {
                    for (int i = 0; i < btns.Length; i++)
                    {
                        if (btns[i] != null && btns[i].gameObject.activeInHierarchy)
                        {
                            result.Add(btns[i]);
                        }
                    }
                }
            }
            catch (Exception) { }
            return result;
        }

        internal static bool IsDialogueChoiceInteractable(ChoiceButton btn)
        {
            return btn != null && btn.gameObject.activeInHierarchy && btn.option != null && !btn.EndFlag;
        }

        internal static string ReadDialogueChoiceLabel(ChoiceButton btn, int index)
        {
            if (btn != null && btn.text != null && !string.IsNullOrEmpty(btn.text.text))
            {
                return Clean(btn.text.text);
            }
            if (btn != null)
            {
                TMP_Text tmp = btn.GetComponentInChildren<TMP_Text>(false);
                if (tmp != null && !string.IsNullOrEmpty(tmp.text)) return Clean(tmp.text);
            }
            return "Choice " + index;
        }

        // Bind the reason to this exact sample without retaining a UI handle or
        // publishing MaxText (which includes text the player hasn't seen yet).
        private static readonly ConditionalWeakTable<DialogueStateDto, string> dialogueAdvanceReasons =
            new ConditionalWeakTable<DialogueStateDto, string>();

        // NextClick(false) clears the skip toggle even when it ignores the click.
        // Only the FastText branch depends on NoSkip and the unfinished line.
        internal static bool CanAdvanceDialogue(bool keyDelay, bool nowPrinting, bool noSkip, string maxText,
            out string blockedReason)
        {
            blockedReason = keyDelay ? "DIALOGUE_KEY_DELAY" :
                nowPrinting && (noSkip || string.IsNullOrEmpty(maxText) ||
                    maxText.IndexOf("[end]", StringComparison.CurrentCulture) >= 0) ? "DIALOGUE_NOT_SKIPPABLE" : null;
            return blockedReason == null;
        }

        internal static void BindDialogueAdvance(DialogueStateDto dto, DialogueUI ui)
        {
            string reason;
            bool enabled = CanAdvanceDialogue(ui.KeyDelayB, dto.nowPrinting, ui.NoSkip, ui.MaxText, out reason);
            dialogueAdvanceReasons.Add(dto, enabled ? string.Empty : reason);
        }

        private DialogueStateDto ReadDialogue(DialogueUI ui)
        {
            if (!ReferenceEquals(previousDialogueUi, ui) || !ReferenceEquals(previousConversation, ui._currentDialogue) ||
                !string.Equals(previousDialogueLine, ui.MaxText, StringComparison.Ordinal))
            {
                previousDialogueUi = ui;
                previousConversation = ui._currentDialogue;
                previousDialogueLine = ui.MaxText;
                dialogueLineRevision++;
            }
            var dto = new DialogueStateDto
            {
                speaker = ui.Name != null ? Clean(ui.Name.text) : null,
                text = ui.MainText != null ? Clean(ui.MainText.text) : null,
                nowPrinting = ui.NowPrinting,
                canSkip = CanEnableDialogueSkip(ui),
                skipActive = ui.SkipButtonToggle,
                lineRevision = dialogueLineRevision,
                isChoice = ui.UseChoice || (ui.ChoiceObject != null && ui.ChoiceObject.activeInHierarchy)
            };
            if (!dto.isChoice) BindDialogueAdvance(dto, ui);
            try
            {
                if (dto.isChoice)
                {
                    List<ChoiceButton> choiceBtns = ReadActiveDialogueChoiceButtons(ui);
                    for (int i = 0; i < choiceBtns.Count; i++)
                    {
                        ChoiceButton cb = choiceBtns[i];
                        dto.choices.Add(new DialogueChoiceDto
                        {
                            index = i,
                            text = ReadDialogueChoiceLabel(cb, i),
                            interactable = IsDialogueChoiceInteractable(cb)
                        });
                    }
                    dto.choicesUnreadable = (dto.choices.Count == 0);
                }
            }
            catch (Exception)
            {
                if (dto.isChoice && dto.choices.Count == 0)
                {
                    dto.choicesUnreadable = true;
                }
            }
            return dto;
        }

        internal static bool CanEnableDialogueSkip(DialogueUI ui)
        {
            return ui != null && !ui.NoSkip && (ui.FastButtonUI == null || ui.FastButtonUI.activeInHierarchy);
        }

        private static RunResultDto ReadRunResult(ResultUI resultUi, LoopScript loopUi)
        {
            var dto = new RunResultDto { canContinue = true };
            if (resultUi != null)
            {
                string etype = resultUi.Etype.ToString();
                var ending = EndgameSanctuaryActions.ReadResult(resultUi, EndgameTrueEndingActions.VisibleUi);
                if ((resultUi.Etype == EEndingType.Normal || resultUi.Etype == EEndingType.TrueEnd) && ending == null)
                {
                    dto.canContinue = false;
                    return dto;
                }
                dto.endingType = etype;
                bool isVictory = ending != null || etype.IndexOf("Ending", StringComparison.OrdinalIgnoreCase) >= 0
                    || etype.IndexOf("Clear", StringComparison.OrdinalIgnoreCase) >= 0
                    || (PlayData.TSavedata != null && PlayData.TSavedata.GameClear);
                dto.outcome = isVictory ? "victory" : "game_over";
                dto.stageText = resultUi.StageText != null ? Clean(resultUi.StageText.text) : null;
                dto.deadCountText = resultUi.DeadCountText != null ? Clean(resultUi.DeadCountText.text) : null;
                dto.goldText = resultUi.GoldText != null ? Clean(resultUi.GoldText.text) : null;
                dto.playTimeText = resultUi.PlayTimeText != null ? Clean(resultUi.PlayTimeText.text) : null;
            }
            else if (loopUi != null)
            {
                bool isVictory = loopUi.FirstEnding || loopUi.LastBossClear || loopUi.ClearTemp;
                dto.outcome = isVictory ? "victory" : "game_over";
                dto.message = loopUi.GameoverMainText != null ? Clean(loopUi.GameoverMainText.text) : null;
                if (string.IsNullOrEmpty(dto.message) && loopUi.GameoverMessage != null)
                {
                    dto.message = Clean(loopUi.GameoverMessage.text);
                }
            }
            return dto;
        }

        // ==================== Available World Actions Enumerators ====================

        internal static void PopulateDialogueActions(WorldSnapshotDto snap)
        {
            if (snap.dialogue == null) return;
            if (snap.dialogue.isChoice)
            {
                if (snap.dialogue.choices != null && snap.dialogue.choices.Count > 0)
                {
                    for (int i = 0; i < snap.dialogue.choices.Count; i++)
                    {
                        var c = snap.dialogue.choices[i];
                        snap.availableWorldActions.Add(MakeAction(
                            "dialogue_choose",
                            c.text,
                            "Choose dialogue option",
                            new Dictionary<string, object> { { "optionIndex", c.index } },
                            c.interactable,
                            c.interactable ? null : "CHOICE_DISABLED"));
                    }
                }
                else
                {
                    // Decision-legibility honesty: the game signals a player choice, but no ChoiceButton
                    // could be enumerated yet. Never publish dialogue_advance or dialogue_skip as a blind fallback.
                    snap.dialogue.choicesUnreadable = true;
                    snap.decisionReadiness = "UNREADABLE_DECISION";
                    snap.unreadableDecisionReason = "DIALOGUE_CHOICE_UNREADABLE";
                }
                return;
            }

            string reason;
            if (!dialogueAdvanceReasons.TryGetValue(snap.dialogue, out reason)) reason = "DIALOGUE_NOT_ACTIVE";
            bool enabled = reason == string.Empty;
            snap.availableWorldActions.Add(MakeAction("dialogue_advance", "Next", "Advance dialogue text",
                null, enabled, enabled ? null : reason));
            if (snap.dialogue.skipActive)
                snap.availableWorldActions.Add(MakeAction("dialogue_stop_skip", "Stop Skipping", "Turn off dialogue fast-forward"));
            else if (snap.dialogue.canSkip)
                snap.availableWorldActions.Add(MakeAction("dialogue_skip", "Skip Dialogue", "Turn on dialogue fast-forward"));
        }

        private static void PopulateRunResultActions(WorldSnapshotDto snap)
        {
            if (snap.runResult != null && snap.runResult.canContinue)
                snap.availableWorldActions.Add(MakeAction("result_continue", "Continue", "Acknowledge run result and return"));
        }
    }
}
