using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        private static ModalSelectionDto ReadOutOfBattleSelectSkill(SelectSkillList ui, BattleEntityRegistry registry)
        {
            var dto = new ModalSelectionDto
            {
                modalType = "SelectSkillList",
                canCancel = !ui.DisableBack && ui.BackUI != null && ui.BackUI.isActiveAndEnabled && ui.BackUI.IsInteractable()
            };
            List<Skill> list = ReadWorldSkillOptions(ui);
            if (list == null || list.Count == 0)
            {
                dto.optionsComplete = false;
                dto.rawOptionCount = 0;
                dto.unreadableOptionCount = 1;
                return dto;
            }

            dto.enforcement = CampEnforceActions.ReadTarget(ui, list);
            var fp = new StringBuilder(128);
            dto.rawOptionCount = list.Count;
            for (int i = 0; i < list.Count; i++)
            {
                try
                {
                    Skill sk = list[i];
                    if (sk == null || sk.MySkill == null)
                    {
                        dto.unreadableOptionCount++;
                        continue;
                    }
                    int instId = registry != null ? registry.GetOrAssignSkillId(sk) : (i + 1);
                    string optId = "opt_" + instId;
                    fp.Append(i).Append(':').Append(optId).Append(':').Append(sk.MySkill.Key ?? string.Empty).Append('|');
                    bool isEnforceTarget = CampEnforceActions.TargetEffect(sk) != null;
                    var enforcementTarget = isEnforceTarget ? CampEnforceActions.DescribeTarget(sk) : null;
                    dto.options.Add(new ModalOptionDto
                    {
                        optionId = optId,
                        optionIndex = i,
                        key = sk.MySkill.Key,
                        name = Clean(sk.MySkill.Name),
                        owner = (sk.Master != null && sk.Master.Info != null) ? Clean(sk.Master.Info.Name) : null,
                        bookLearnerKey = WorldBookLearning.Recipient(sk),
                        worldSkillDefinitionKey = sk.MySkill.KeyID,
                        enforcementTarget = enforcementTarget,
                        worldSkill = sk,
                        worldLearner = sk.Master != null ? sk.Master.Info : null,
                        cost = sk._AP,
                        interactable = (!isEnforceTarget || enforcementTarget != null) &&
                            ActionEnumerator.IsLiveModalSkillOptionSelectable(sk, ui)
                    });
                }
                catch (Exception)
                {
                    dto.unreadableOptionCount++;
                }
            }

            dto.optionsComplete = dto.unreadableOptionCount == 0 && dto.options.Count == dto.rawOptionCount;
            if (registry != null)
            {
                string sid;
                int rev;
                registry.SyncModalSession(fp.ToString(), out sid, out rev);
                dto.modalSessionId = sid;
                dto.modalRevision = rev;
            }
            else
            {
                dto.modalSessionId = "world_modal";
                dto.modalRevision = 1;
            }
            return dto;
        }

        private static SelectItemStateDto ReadSelectItem(SelectItemUI ui)
        {
            var dto = new SelectItemStateDto
            {
                canCancel = WorldActionExecutor.CanCancelItemSelector(ui)
            };
            try
            {
                List<RandomItemBtn> buttons = CampAnvilActions.ResultButtons(ui);
                for (int index = 0; index < buttons.Count; index++)
                {
                    RandomItemBtn btn = buttons[index];
                    ItemBase item = CampAnvilActions.ResultItem(btn);
                    if (item != null)
                    {
                        WorldItemDto w = ReadItem(item, "select_item", index, PlayData.TSavedata);
                        if (w != null)
                        {
                            dto.items.Add(w);
                            dto.itemInstances.Add(index, CampAnvilActions.Identity(item));
                            continue;
                        }
                    }
                    dto.items.Add(new WorldItemDto
                    {
                        index = index,
                        name = btn.Name != null ? Clean(btn.Name.text) : ("Item " + index),
                        itemType = "select_item",
                        stackCount = 1,
                        identified = true,
                        identificationStatus = "IDENTIFIED"
                    });
                }
            }
            catch (Exception) { }
            return dto;
        }

        private static CampAnvilDto ReadCampAnvil(CampAnvilEvent ev, List<WorldItemDto> inventory)
        {
            var dto = new CampAnvilDto
            {
                combineInfo = ev.CombineInfoText != null ? Clean(ev.CombineInfoText.text) : null,
                combinePercent = ev.CombinePerText != null ? Clean(ev.CombinePerText.text) : null,
                combineCount = ev.CombineCountText != null ? Clean(ev.CombineCountText.text) : null
            };
            var slots = ev.InventoryItems;
            if (slots != null)
                ReadItemList(slots, dto.materials, "anvil_material");
            CampAnvilActions.Describe(ev, inventory, dto);
            return dto;
        }

        private static FieldEventSelectDto ReadFieldEventSelect(FieldEventSelect ui)
        {
            var dto = new FieldEventSelectDto
            {
                canReroll = ui.RerollBtn != null && ui.RerollBtn.activeInHierarchy,
                remainText = ui.RemainText != null ? Clean(ui.RemainText.text) : null
            };
            try
            {
                FieldEventSelectButton[] btns = ui.Align != null
                    ? ui.Align.GetComponentsInChildren<FieldEventSelectButton>(false)
                    : ui.GetComponentsInChildren<FieldEventSelectButton>(false);
                for (int i = 0; i < btns.Length; i++)
                {
                    if (btns[i] == null || !btns[i].gameObject.activeInHierarchy) continue;
                    dto.options.Add(new FieldEventOptionDto
                    {
                        index = dto.options.Count,
                        eventKey = btns[i].EventKey,
                        name = btns[i].Name != null ? Clean(btns[i].Name.text) : btns[i].EventKey,
                        description = btns[i].Desc != null ? Clean(btns[i].Desc.text) : null
                    });
                }
            }
            catch (Exception) { }
            return dto;
        }

        private static SelectButtonsStateDto ReadSelectButtons(SelectButtons ui)
        {
            var dto = new SelectButtonsStateDto
            {
                clickNoCancel = ui.ClickNoCancel
            };
            try
            {
                SelectButton_Btn[] btns = ui.GetComponentsInChildren<SelectButton_Btn>(false);
                for (int i = 0; i < btns.Length; i++)
                {
                    if (btns[i] == null || !btns[i].gameObject.activeInHierarchy) continue;
                    dto.options.Add(new SelectButtonOptionDto
                    {
                        index = dto.options.Count,
                        text = btns[i].Text != null ? Clean(btns[i].Text.text) : ("Button " + dto.options.Count),
                        interactable = btns[i].mybtn == null || btns[i].mybtn.interactable
                    });
                }
            }
            catch (Exception) { }
            return dto;
        }

        private static void PopulateSelectSkillActions(WorldSnapshotDto snap)
        {
            if (snap.selectSkill == null) return;
            if (!snap.selectSkill.optionsComplete || snap.selectSkill.options.Count == 0)
            {
                snap.decisionReadiness = "UNREADABLE_DECISION";
                snap.unreadableDecisionReason = "SELECT_SKILL_OPTIONS_INCOMPLETE";
            }
            for (int i = 0; i < snap.selectSkill.options.Count; i++)
            {
                var opt = snap.selectSkill.options[i];
                if (CampEnforceActions.TargetEffect(opt.worldSkill) != null && snap.selectSkill.enforcement == null)
                {
                    snap.decisionReadiness = "UNREADABLE_DECISION";
                    snap.unreadableDecisionReason = "ENFORCEMENT_EFFECT_UNREADABLE";
                    continue;
                }
                snap.availableWorldActions.Add(MakeAction(
                    "world_select_skill",
                    opt.name ?? opt.key ?? ("Skill " + opt.optionIndex),
                    "Select skill option",
                    new Dictionary<string, object>
                    {
                        { "modalSessionId", snap.selectSkill.modalSessionId },
                        { "modalRevision", snap.selectSkill.modalRevision },
                        { "modalOptionId", opt.optionId },
                        { "optionIndex", opt.optionIndex }
                    },
                    opt.interactable));
            }
            if (snap.selectSkill.canCancel)
            {
                snap.availableWorldActions.Add(MakeAction("world_cancel_ui", "Cancel", "Cancel skill selection"));
            }
        }

        private static void PopulateSelectItemActions(WorldSnapshotDto snap)
        {
            if (snap.selectItem == null) return;
            for (int i = 0; i < snap.selectItem.items.Count; i++)
            {
                var item = snap.selectItem.items[i];
                if (!snap.selectItem.itemInstances.ContainsKey(item.index)) continue;
                snap.availableWorldActions.Add(MakeAction(
                    "world_select_item",
                    item.name ?? ("Item " + item.index),
                    "Select item option",
                    new Dictionary<string, object> { { "optionIndex", item.index } }));
            }
            if (snap.selectItem.canCancel)
            {
                snap.availableWorldActions.Add(MakeAction("world_cancel_ui", "Cancel", "Cancel item selection"));
            }
        }

        private static void PopulateEnforceActions(WorldSnapshotDto snap)
        {
            if (snap.enforce == null) return;
            for (int i = 0; i < snap.enforce.options.Count; i++)
            {
                var opt = snap.enforce.options[i];
                snap.availableWorldActions.Add(MakeAction(
                    "world_select_enforce",
                    opt.description ?? opt.title ?? ("Enforce " + opt.index),
                    opt.conditional ?? "Apply skill enhancement",
                    new Dictionary<string, object> { { "optionIndex", opt.index } },
                    !string.IsNullOrEmpty(opt.effectKey) && !string.IsNullOrEmpty(opt.description)));
            }
            snap.availableWorldActions.Add(MakeAction("world_cancel_ui", "Cancel", "Close enforce UI"));
        }

        private static void PopulateCampAnvilActions(WorldSnapshotDto snap)
        {
            snap.availableWorldActions.Add(MakeAction("world_cancel_ui", "Close Anvil", "Exit camp anvil UI"));
            foreach (WorldItemDto item in snap.inventory)
            {
                if (snap.campAnvil.eligibleInventoryInstances.ContainsKey(item.index))
                    snap.availableWorldActions.Add(MakeAction("camp_anvil_stage", "Place " + item.name,
                        "Move this item from the inventory to an empty anvil slot",
                        new Dictionary<string, object> { { "itemIndex", item.index } }));
            }
            if (snap.campAnvil.canCombine)
                snap.availableWorldActions.Add(MakeAction("camp_anvil_combine", "Combine materials",
                    "Consume both staged materials and one anvil use"));
        }

        private static void PopulateSelectButtonsActions(WorldSnapshotDto snap)
        {
            if (snap.selectButtons == null) return;
            for (int i = 0; i < snap.selectButtons.options.Count; i++)
            {
                var opt = snap.selectButtons.options[i];
                snap.availableWorldActions.Add(MakeAction(
                    "select_button_click",
                    opt.text,
                    "Click selection menu button",
                    new Dictionary<string, object> { { "optionIndex", opt.index } },
                    opt.interactable));
            }
            if (!snap.selectButtons.clickNoCancel)
            {
                snap.availableWorldActions.Add(MakeAction("world_cancel_ui", "Cancel", "Close selection menu"));
            }
        }
    }
}
