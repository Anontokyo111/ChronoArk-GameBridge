using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        private static ActiveEventDto ReadRandomEvent(RandomEventUI ui)
        {
            var dto = new ActiveEventDto
            {
                title = ui.Name != null ? Clean(ui.Name.text) : "RandomEvent",
                helpText = ui.HelpObj != null && ui.HelpObj.activeInHierarchy && ui.MainEventData != null ? Clean(ui.MainEventData.Desc) : null,
                canLeave = ui.BackButton != null && ui.BackButton.activeInHierarchy
            };
            try
            {
                if (ui.Desc != null && ui.Desc.gameObject.activeInHierarchy && !string.IsNullOrEmpty(ui.Desc.text))
                {
                    dto.description = Clean(ui.Desc.text);
                }
                else if (ui.Desc_Inven != null && ui.Desc_Inven.gameObject.activeInHierarchy && !string.IsNullOrEmpty(ui.Desc_Inven.text))
                {
                    dto.description = Clean(ui.Desc_Inven.text);
                }
                else
                {
                    TMP_Text[] texts = ui.GetComponentsInChildren<TMP_Text>(false);
                    if (texts != null && texts.Length > 0)
                    {
                        dto.description = Clean(texts[0].text);
                    }
                }
            }
            catch (Exception) { }

            var targetCallback = FieldItemEventActions.TargetCallback(ui);
            if (targetCallback != null)
            {
                dto.selectingPartyTarget = true;
                var field = FieldSystem.instance;
                var run = PlayData.TSavedata;
                if (run != null && run.Party != null)
                {
                    for (int index = 0; index < run.Party.Count; index++)
                    {
                        var member = run.Party[index];
                        if (!FieldItemEventActions.CanTarget(targetCallback, member) ||
                            WorldActionExecutor.FindMapItemTarget(field, member) == null) continue;
                        string label = "Choose " + Clean(member.Name);
                        dto.options.Add(label);
                        dto.optionDetails.Add(MakeEventOption(index, label, "Choose the event's party target", true, null, null));
                    }
                }
                return dto;
            }

            try
            {
                if (ui.ButtonList != null)
                {
                    int idx = 0;
                    for (int i = 0; i < ui.ButtonList.Count; i++)
                    {
                        Button btn = ui.ButtonList[i];
                        if (btn == null || !btn.gameObject.activeInHierarchy) continue;

                        TMP_Text txt = btn.GetComponentInChildren<TMP_Text>(false);
                        string label = txt != null ? Clean(txt.text) : ("Option " + idx);
                        string tooltip = null;
                        if (ui.ButtonTooltips != null && i < ui.ButtonTooltips.Count && ui.ButtonTooltips[i] != null && ui.ButtonTooltips[i].isActiveAndEnabled)
                        {
                            try
                            {
                                SimpleTooltip hint = ui.ButtonTooltips[i];
                                string localized = hint.ToolTipString_l2;
                                tooltip = Clean(string.IsNullOrEmpty(localized) ? hint.TooltipString : localized);
                                if (string.IsNullOrEmpty(tooltip)) tooltip = null;
                            }
                            catch (Exception) { }
                        }
                        int? goldCost = ReadEventOptionGoldCost(ui, btn);
                        string blocked = goldCost.HasValue && PlayData.Gold < goldCost.Value
                            ? "INSUFFICIENT_GOLD" : FieldItemEventActions.BlockedReason(ui, btn);
                        dto.options.Add(label);
                        dto.optionDetails.Add(MakeEventOption(idx, label, tooltip,
                            btn.isActiveAndEnabled && btn.IsInteractable(), goldCost, blocked));
                        idx++;
                    }
                }
            }
            catch (Exception) { }

            try
            {
                if (ui.MainInven != null && ui.MainInven.InventoryItems != null &&
                    ui.Content_Inventory != null && ui.Content_Inventory.activeInHierarchy)
                {
                    ReadItemList(ui.MainInven.InventoryItems, dto.eventInventory, "event_item");
                    if (dto.eventInventory.Count > 0)
                    {
                        var item = FieldItemEventActions.TakeableItem(ui);
                        dto.canTakeItem = item != null && HasSingleBoundEventItem(dto, item.itemkey);
                    }
                }
            }
            catch (Exception) { }

            return dto;
        }

        private static void PopulateFieldEventSelectActions(WorldSnapshotDto snap)
        {
            if (snap.fieldEventSelect == null) return;
            for (int i = 0; i < snap.fieldEventSelect.options.Count; i++)
            {
                var opt = snap.fieldEventSelect.options[i];
                snap.availableWorldActions.Add(MakeAction(
                    "field_event_choose",
                    opt.name ?? opt.eventKey,
                    opt.description ?? "Choose field event",
                    new Dictionary<string, object> { { "optionIndex", opt.index } }));
            }
            if (snap.fieldEventSelect.canReroll)
            {
                snap.availableWorldActions.Add(MakeAction("field_event_reroll", "Reroll", "Reroll field event choices"));
            }
        }

        internal static int? ReadEventOptionGoldCost(RandomEventUI ui, Button button)
        {
            if (ui.ButtonList == null) return null;
            int index = ui.ButtonList.IndexOf(button);
            var script = ui.MainScript;
            var pillar = script as RE_StarPillar;
            if (index == 1 && pillar != null && pillar.Num >= 0 && pillar.Num <= 2) return 250 + 100 * pillar.Num;
            var fountain = script as RE_FountainOblivion;
            if (fountain != null &&
                (index == 0 && fountain.Button1 == 10 || index == 1 && fountain.Button2 == 10 ||
                 index == 2 && fountain.Button3 == 10)) return 300;
            if (index != 0) return null;
            if (script is RE_KeyVending) return CampActions.KeyVendingPrice;
            if (script is RE_Casinoroulette) return 300;
            if (script is RE_GachaShop || script is RE_TwoSkillBook) return 400;
            if (script is RE_TrialofStrength) return 500;
            if (script is RE_Souvenirshop) return 600;
            if (script is RE_ArtifactVendor) return 800;
            return null;
        }

        internal static EventOptionDto MakeEventOption(int index, string label, string tooltip,
            bool interactable, int? goldCost, string blockedReason)
        {
            return new EventOptionDto
            {
                index = index,
                text = label,
                tooltip = tooltip,
                enabled = interactable && blockedReason == null,
                goldCost = goldCost,
                blockedReason = blockedReason
            };
        }

        internal static bool HasSingleBoundEventItem(ActiveEventDto ev, string key)
        {
            return ev != null && ev.eventInventory.Count == 1 && ev.eventInventory[0].index == 0 &&
                !string.IsNullOrEmpty(key) && ev.eventInventory[0].key == key;
        }

        internal static void PopulateEventActions(WorldSnapshotDto snap)
        {
            if (snap.activeEvent == null) return;
            for (int i = 0; i < snap.activeEvent.optionDetails.Count; i++)
            {
                var opt = snap.activeEvent.optionDetails[i];
                snap.availableWorldActions.Add(MakeAction(
                    "event_choose",
                    opt.text,
                    opt.tooltip ?? "Choose event option",
                    new Dictionary<string, object> { { "optionIndex", opt.index } },
                    opt.enabled, opt.blockedReason));
            }
            if (snap.activeEvent.canTakeItem == true && snap.activeEvent.eventInventory.Count == 1 &&
                snap.activeEvent.eventInventory[0].index == 0)
            {
                var item = snap.activeEvent.eventInventory[0];
                snap.availableWorldActions.Add(MakeAction(
                    "event_take_item",
                    "Take " + (item.name ?? ("Item " + item.index)),
                    "Take item from event inventory",
                    new Dictionary<string, object> { { "itemIndex", item.index } }));
            }
            if (snap.activeEvent.canLeave || snap.activeEvent.optionDetails.Count == 0)
            {
                snap.availableWorldActions.Add(MakeAction("event_close", "Leave Event", "Close event dialog"));
            }
        }

        private static bool EventCoveredByResult(RandomEventUI eventUi, RewardInven reward, BuyWindow buy, StoreUIMain store)
        {
            var foreground = UIManager.NowActiveUI;
            if (buy != null && foreground == buy || store != null && ReferenceEquals(foreground, store)) return true;
            return reward != null && (ReferenceEquals(foreground, reward) || FieldItemEventActions.UsesInputSlot(eventUi) ||
                EventOwnsReward(eventUi.MainScript, reward.MyInven != null ? reward.MyInven.InventoryItems : null));
        }

        // These events remain alive under InventoryManager.Reward. NowActiveUI
        // can still point at the event even when its options have disappeared.
        internal static bool EventOwnsReward(RandomEventBaseScript script, List<ItemBase> items)
        {
            return script is RE_KeyVending || ((script is RE_FountainOblivion || script is RE_GoldenOven) &&
                items != null && items.Exists(item => item != null));
        }
    }
}
