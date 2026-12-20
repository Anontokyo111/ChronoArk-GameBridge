using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        internal static DialogueUI FindActiveDialogue()
        {
            try
            {
                if (UIManager.inst != null && UIManager.inst.TextDialogue != null && UIManager.inst.TextDialogue.IsUseing)
                {
                    return UIManager.inst.TextDialogue;
                }
                DialogueUI d = FindActive<DialogueUI>();
                return (d != null && d.IsUseing) ? d : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static LoopScript FindActiveLoopResult()
        {
            try
            {
                if (!LoopScript.NowOn) return null;
                return FindActive<LoopScript>();
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static SelectSkillList FindActiveSelectSkillList()
        {
            try
            {
                var foreground = UIManager.NowActiveUI as SelectSkillList;
                if (foreground != null && !foreground.Destoryed && !foreground.Hide && foreground.isActiveAndEnabled)
                    return foreground;

                SelectSkillList[] all = UnityEngine.Object.FindObjectsOfType<SelectSkillList>();
                if (all != null)
                {
                    for (int i = 0; i < all.Length; i++)
                    {
                        if (all[i] != null && !all[i].Destoryed && !all[i].Hide && all[i].gameObject.activeInHierarchy)
                        {
                            return all[i];
                        }
                    }
                }
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static bool PopupGraphicVisible(bool active, bool canvasActive, bool culled, float alpha)
        {
            return active && canvasActive && !culled && alpha > 0.01f;
        }

        private static bool PopupGraphicVisible(Graphic graphic)
        {
            if (graphic == null) return false;
            var renderer = graphic.canvasRenderer;
            return PopupGraphicVisible(EndgameTrueEndingActions.VisibleUi(graphic),
                graphic.canvas != null && graphic.canvas.isActiveAndEnabled, renderer.cull,
                graphic.color.a * renderer.GetAlpha() * renderer.GetInheritedAlpha());
        }

        internal static string OptionLabel(string text, int index)
        {
            return string.IsNullOrWhiteSpace(text) ? "Option " + (index + 1) : text;
        }

        internal static List<Skill> ReadWorldSkillOptions(SelectSkillList selector)
        {
            if (selector == null || selector.Align == null) return null;
            // Native Click clears the static ButtonList after its delegates return. A delegate can
            // open a second SelectSkillList synchronously, so use its own card rows in sibling order.
            var align = selector.Align.transform;
            var skills = new List<Skill>(align.childCount);
            for (int i = 0; i < align.childCount; i++)
            {
                var row = align.GetChild(i).GetComponent<SkillButtonMain>();
                if (row == null) continue;
                var button = row.SkillbuttonBig;
                // Preserve the sibling slot without exposing hidden skills or shifting later indices.
                if (!EndgameTrueEndingActions.VisibleUi(row) || !EndgameTrueEndingActions.VisibleUi(button) ||
                    !PopupGraphicVisible(button.Name) || string.IsNullOrWhiteSpace(Clean(button.Name.text)))
                {
                    skills.Add(null);
                    continue;
                }
                var skill = button.Myskill;
                skills.Add(skill != null && ReferenceEquals(skill.MyButton, button) ? skill : null);
            }
            return skills;
        }

        internal static T FindActive<T>() where T : MonoBehaviour
        {
            try
            {
                T[] all = UnityEngine.Object.FindObjectsOfType<T>();
                if (all == null) return null;
                for (int i = 0; i < all.Length; i++)
                {
                    T obj = all[i];
                    if (obj == null || !obj.gameObject.activeInHierarchy) continue;
                    UI asUi = obj as UI;
                    if (asUi != null && asUi.Destoryed) continue;
                    return obj;
                }
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static UnlockWindow ForegroundUnlock()
        {
            var unlock = UIManager.NowActiveUI as UnlockWindow;
            return unlock != null && IsVisibleEventOutcomeWindow(unlock) ? unlock : null;
        }

        internal static bool GiftContends(GiftItemWindow gift)
        {
            return gift != null && GiftItemActions.OwnsOrContendsForInput(gift);
        }

        internal static bool BattleUnlockOwnsInput(bool inBattle, UI verifiedPopup, bool giftContends)
        {
            return inBattle && verifiedPopup is UnlockWindow && !giftContends;
        }

        internal static UI ResolveActivePopupRoot()
        {
            UI current = UIManager.NowActiveUI;
            if (current == null || current.Destoryed || !current.gameObject.activeInHierarchy || current is CampUI)
            {
                current = null;
            }
            if (current is UnlockWindow) return ForegroundUnlock();
            if (current is UI_EnforceComplete)
                return IsVisibleEventOutcomeWindow(current) ? current : null;
            return SelectPopupRoot(
                (UI)(current as PassiveUnlock ?? FindActive<PassiveUnlock>()),
                current as UI_Camp ?? FindActive<UI_Camp>(),
                current as HopeModeUI ?? FindActive<HopeModeUI>(),
                current);
        }

        internal static T SelectPopupRoot<T>(T passiveUnlock, T campItem, T hopeMode, T current)
            where T : class
        {
            return passiveUnlock ?? campItem ?? hopeMode ?? current;
        }

        internal static string EventOutcomeWindowMode(Type type)
        {
            if (type == typeof(UI_Enforce)) return "enforce";
            if (type == typeof(UI_EnforceComplete)) return "enforce_complete";
            if (type == typeof(UnlockWindow)) return "modal_popup";
            if (type == typeof(UI_TrialofWisdom) || type == typeof(UI_MiniGame_Roulette)) return "event_minigame";
            return null;
        }

        internal static bool IsVisibleEventOutcomeWindow(UI ui)
        {
            if (ui == null || ui.Destoryed || !EndgameTrueEndingActions.VisibleUi(ui)) return false;
            foreach (var graphic in ui.GetComponentsInChildren<Graphic>(false))
            {
                if (graphic.canvas != null && graphic.canvas.isActiveAndEnabled &&
                    EndgameTrueEndingActions.VisibleUi(graphic)) return true;
            }
            return false;
        }

        internal static HashSet<int> ReadActiveEventOutcomeWindowIds(bool includeInactive = false)
        {
            // An event can cover an older window. Uncovering it does not prove a new opening.
            var ids = new HashSet<int>();
            var windows = includeInactive
                ? Resources.FindObjectsOfTypeAll<UI>()
                : UnityEngine.Object.FindObjectsOfType<UI>();
            foreach (var ui in windows)
            {
                if (ui == null || ui.Destoryed || EventOutcomeWindowMode(ui.GetType()) == null) continue;
                if (includeInactive && (!ui.gameObject.scene.IsValid() || !ui.gameObject.scene.isLoaded)) continue;
                ids.Add(ui.GetInstanceID());
            }
            return ids;
        }

        internal static void PublishBattleUnlock(WorldSnapshotDto snap, int instanceId)
        {
            PublishEventOutcomeWindow(snap, typeof(UnlockWindow), instanceId, true);
            snap.availableWorldActions.Add(MakeAction("world_cancel_ui", "Confirm Unlock", "Acknowledge the foreground unlock window"));
        }

        internal static void PublishEventOutcomeWindow(WorldSnapshotDto snap, Type type, int instanceId, bool visible)
        {
            snap.sceneMode = EventOutcomeWindowMode(type);
            if (!visible)
            {
                snap.decisionReadiness = "TRANSITIONING";
                return;
            }
            snap.activeUiType = type.Name;
            snap.eventOutcomeWindowInstanceId = instanceId;
            if (snap.sceneMode == "event_minigame")
            {
                snap.decisionReadiness = "UNREADABLE_DECISION";
                snap.unreadableDecisionReason = "EVENT_MINIGAME_ACTIONS_UNAVAILABLE";
            }
        }

        private static string ReadPassiveUnlockText(TMP_Text label)
        {
            return label != null && label.isActiveAndEnabled ? Clean(label.text) : null;
        }

        private static void PopulatePassiveUnlock(WorldSnapshotDto snap, PassiveUnlock popup)
        {
            PublishPassiveUnlock(snap, popup.GetInstanceID(), new PassiveUnlockDto
            {
                characterText = ReadPassiveUnlockText(popup.CharacterName),
                passiveName = ReadPassiveUnlockText(popup.PassiveName),
                description = ReadPassiveUnlockText(popup.Desc)
            });
        }

        internal static void PublishPassiveUnlock(WorldSnapshotDto snap, int instanceId, PassiveUnlockDto visible)
        {
            snap.sceneMode = "modal_popup";
            snap.activeUiType = typeof(PassiveUnlock).Name;
            snap.passiveUnlock = visible;
            snap.passiveUnlockInstanceId = instanceId;
            snap.availableWorldActions.Add(MakeAction("world_cancel_ui", "Confirm Passive Unlock",
                "Acknowledge the unlocked passive and return to the previous screen"));
        }

        private static void PopulatePopupActions(WorldSnapshotDto snap, UI popup)
        {
            snap.sceneMode = popup is HopeModeUI ? "hope_mode" : "modal_popup";
            snap.activeUiType = popup.GetType().Name;
            snap.eventOutcomeWindowInstanceId = popup.GetInstanceID();
            if (popup is UI_Midas) MidasScrollActions.Publish(snap, (UI_Midas)popup);
            if (popup is UI_Camp) CampItemActions.Publish(snap, (UI_Camp)popup);
            snap.fallbackButtons = ReadButtonDtos(FindInteractableButtonsUnder(popup.gameObject));
            foreach (SelectButtonOptionDto button in snap.fallbackButtons)
            {
                snap.availableWorldActions.Add(MakeAction(
                    "ui_click_button", button.text, "Click button inside " + snap.activeUiType,
                    new Dictionary<string, object> { { "optionIndex", button.index } }));
            }
            if (popup is UI_Camp || ReferenceEquals(popup, UIManager.NowActiveUI))
                PublishPopupCancel(snap, popup.GetType(), popup.DisableBack);
        }

        internal static void PublishPopupCancel(WorldSnapshotDto snap, Type type, bool disableBack)
        {
            // These confirmations have their own instance-bound native handlers.
            if (disableBack && type != typeof(UnlockWindow) && type != typeof(UI_EnforceComplete)) return;
            snap.availableWorldActions.Add(MakeAction("world_cancel_ui", "Dismiss Popup", "Dismiss " + snap.activeUiType));
        }

        internal static bool IsPopupSnapshot(WorldSnapshotDto snapshot, string popupType)
        {
            return snapshot != null && !string.IsNullOrEmpty(popupType)
                && (snapshot.sceneMode == "modal_popup" || snapshot.sceneMode == "hope_mode" ||
                    snapshot.sceneMode == "enforce_complete" && popupType == typeof(UI_EnforceComplete).Name)
                && string.Equals(snapshot.activeUiType, popupType, StringComparison.Ordinal);
        }

        internal static bool IsPopupButtonPublished(WorldSnapshotDto snapshot, int index)
        {
            return snapshot.fallbackButtons != null && index >= 0 && index < snapshot.fallbackButtons.Count
                && snapshot.fallbackButtons[index].index == index && snapshot.fallbackButtons[index].interactable;
        }

        internal static List<Button> FindInteractableButtonsUnder(GameObject root)
        {
            var result = new List<Button>();
            if (root == null) return result;
            try
            {
                Button[] btns = root.GetComponentsInChildren<Button>(false);
                if (btns == null) return result;
                for (int i = 0; i < btns.Length; i++)
                {
                    Button b = btns[i];
                    if (!EndgameTrueEndingActions.VisibleUi(b) || !b.IsInteractable()) continue;
                    foreach (var graphic in b.GetComponentsInChildren<Graphic>(false))
                    {
                        if (!PopupGraphicVisible(graphic)) continue;
                        result.Add(b);
                        break;
                    }
                }
            }
            catch (Exception) { }
            return result;
        }

        private static List<SelectButtonOptionDto> ReadButtonDtos(IList<Button> btns)
        {
            var list = new List<SelectButtonOptionDto>();
            if (btns == null) return list;
            for (int i = 0; i < btns.Count; i++)
            {
                Button b = btns[i];
                string label = null;
                try
                {
                    foreach (var graphic in b.GetComponentsInChildren<Graphic>(false))
                    {
                        if (!PopupGraphicVisible(graphic)) continue;
                        label = Clean(ReadRenderedText(graphic));
                        if (!string.IsNullOrWhiteSpace(label)) break;
                    }
                }
                catch (Exception) { }
                list.Add(new SelectButtonOptionDto
                {
                    index = i,
                    text = OptionLabel(label, i),
                    interactable = true
                });
            }
            return list;
        }

        internal static bool IsCampUiVisible(CampUI ui)
        {
            if (ui == null || !ui.gameObject.activeInHierarchy) return false;
            try
            {
                CanvasGroup cg = ui.GetComponent<CanvasGroup>();
                if (cg != null && (!cg.interactable || cg.alpha < 0.1f)) return false;
            }
            catch (Exception) { }
            return ui.IsOpen
                || (ui.Campview != null && ui.Campview.activeInHierarchy)
                || (ui.Button_End != null && ui.Button_End.activeInHierarchy)
                || (ui.Button_UseCampItem != null && ui.Button_UseCampItem.activeInHierarchy);
        }
    }
}
