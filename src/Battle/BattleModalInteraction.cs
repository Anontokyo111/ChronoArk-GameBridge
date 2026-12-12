using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using TMPro;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal static class BattleModalInteraction
    {
        private const BindingFlags NativeFields = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo TutorialPage = typeof(TutorialObject).GetField("SetNum", NativeFields);
        private static readonly FieldInfo TutorialSetting = typeof(TutorialObject).GetField("Setting", NativeFields);
        private static readonly FieldInfo DialogueOptions = typeof(DialogueUI).GetField("_currentNodeOptions", NativeFields);

        internal static MonoBehaviour Find()
        {
            var items = UIManager.NowActiveUI as SelectItemUI;
            if (WorldActionExecutor.IsForegroundItemSelector(items)) return items;
            var tutorial = UIManager.NowActiveUI as TutorialObject;
            if (BlocksBattle(tutorial)) return tutorial;
            foreach (var candidate in UnityEngine.Object.FindObjectsOfType<TutorialObject>())
                if (BlocksBattle(candidate)) return candidate;

            var dialogue = WorldStateReader.FindActiveDialogue();
            return dialogue != null && dialogue.IsUseing && dialogue.isActiveAndEnabled ? dialogue : null;
        }

        private static bool BlocksBattle(TutorialObject tutorial)
        {
            return tutorial != null && tutorial.isActiveAndEnabled && !tutorial.Destoryed &&
                (tutorial.CompareTag("Tutorial") || tutorial.BlockRay != null && tutorial.BlockRay.activeInHierarchy);
        }

        internal static ModalSelectionDto Read(MonoBehaviour window, BattleEntityRegistry registry,
            string selectedOptionId, out Action activate)
        {
            activate = null;
            if (window == null) return null;
            var modal = new ModalSelectionDto { modalType = window.GetType().Name, options = new List<ModalOptionDto>() };
            var dialogue = window as DialogueUI;
            var items = window as SelectItemUI;
            if (items != null)
            {
                foreach (var button in CampAnvilActions.ResultButtons(items))
                {
                    if (!ReferenceEquals(button.Main, items) || !EndgameTrueEndingActions.VisibleUi(button)) continue;
                    var item = CampAnvilActions.ResultItem(button);
                    if (item == null) { modal.unreadableOptionCount++; continue; }
                    int index = modal.options.Count;
                    var visible = WorldStateReader.ReadItem(item, "select_item", index, PlayData.TSavedata);
                    string id = "item_" + button.GetInstanceID() + "_" + registry.GetOrAssignItemId(item);
                    bool enabled = true;
                    foreach (var group in button.GetComponentsInParent<CanvasGroup>())
                    {
                        if (!group.isActiveAndEnabled) continue;
                        if (!group.interactable || !group.blocksRaycasts) enabled = false;
                        if (group.ignoreParentGroups) break;
                    }
                    AddOption(modal, id, visible.name, enabled, button.OnPointerClick, selectedOptionId, ref activate);
                    modal.options[index].key = visible.key;
                    bool? temporary = visible.identified && item.IsBattleTempItem ? (bool?)true : null;
                    modal.options[index].battleOnly = temporary;
                    modal.options[index].description = GameStateReader.BattleItemText(visible.description, temporary);
                }
            }
            else if (dialogue != null)
            {
                modal.prompt = WorldStateReader.Clean(dialogue.MainText != null ? dialogue.MainText.text : dialogue.SaveText);
                if (dialogue.TextStart && !dialogue.NowPrinting && !dialogue.KeyDelayB)
                {
                    if (dialogue.UseChoice)
                    {
                        if (dialogue.ChoiceStart)
                        {
                            foreach (var button in WorldStateReader.ReadActiveDialogueChoiceButtons(dialogue))
                                AddOption(modal, "dialogue_choice_" + button.GetInstanceID(),
                                    WorldStateReader.ReadDialogueChoiceLabel(button, modal.options.Count),
                                    WorldStateReader.IsDialogueChoiceInteractable(button), button.CallOption,
                                    selectedOptionId, ref activate);
                        }
                    }
                    else
                    {
                        var nodeOptions = DialogueOptions != null ? DialogueOptions.GetValue(dialogue) : null;
                        if (nodeOptions != null)
                            AddOption(modal, "dialogue_next_" + RuntimeHelpers.GetHashCode(nodeOptions),
                                "继续", true, () => dialogue.NextClick(false), selectedOptionId, ref activate);
                    }
                }
            }
            else
            {
                var tutorial = (TutorialObject)window;
                var text = tutorial.GetComponentInChildren<TextMeshProUGUI>();
                modal.prompt = text != null ? WorldStateReader.Clean(text.text) : null;
                var setting = TutorialSetting != null ? TutorialSetting.GetValue(tutorial) as Tutorial : null;
                if (setting != null && setting.Contents != null && TutorialPage != null &&
                    tutorial.ButtonObject != null && tutorial.ButtonObject.activeInHierarchy &&
                    EndgameTrueEndingActions.VisibleUi(text))
                {
                    int page = (int)TutorialPage.GetValue(tutorial);
                    if (page > 0 && page <= setting.Contents.Count)
                        AddOption(modal, "tutorial_next_" + page, "继续", true, tutorial.Out,
                            selectedOptionId, ref activate);
                }
            }

            var fingerprint = new StringBuilder(modal.modalType);
            foreach (var option in modal.options)
            {
                fingerprint.Append('|').Append(option.optionId).Append(':').Append(option.interactable);
                if (option.battleOnly == true) fingerprint.Append(":battle_only");
            }
            registry.SyncModalSession(fingerprint.ToString(), out modal.modalSessionId, out modal.modalRevision, window);
            modal.rawOptionCount = modal.options.Count + modal.unreadableOptionCount;
            modal.optionsComplete = modal.rawOptionCount > 0 && modal.unreadableOptionCount == 0;
            return modal;
        }

        private static void AddOption(ModalSelectionDto modal, string id, string label, bool enabled,
            Action click, string selectedOptionId, ref Action activate)
        {
            modal.options.Add(new ModalOptionDto
            {
                optionId = id, optionIndex = modal.options.Count, name = label, interactable = enabled
            });
            if (enabled && id == selectedOptionId) activate = click;
        }
    }
}
