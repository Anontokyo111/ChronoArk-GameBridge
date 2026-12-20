using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using GameDataEditor;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        private static TitleStateDto ReadTitle(MainSceneScript ui)
        {
            return new TitleStateDto
            {
                version = ui.Version != null ? Clean(ui.Version.text) : null,
                startText = ui.StartGameText != null ? Clean(ui.StartGameText.text) : null,
                saveLoadOpen = FindActive<SaveLoadUI>() != null
            };
        }

        internal static ActiveSaveSlotDto ReadActiveSaveSlot()
        {
            try
            {
                SaveManager manager = SaveManager.savemanager;
                if (manager == null || manager._NowSaveSlot == null || manager._NowData == null) return null;
                int index = manager._NowSaveSlot.SaveSlotNum;
                string name = System.IO.Path.GetFileNameWithoutExtension(manager.GetDataPath_Steam_XML());
                return index >= 0 && !string.IsNullOrEmpty(name)
                    ? new ActiveSaveSlotDto { index = index, slotName = name } : null;
            }
            catch (Exception) { return null; }
        }

        internal static NewSaveData CurrentSaveData()
        {
            var manager = SaveManager.savemanager;
            return manager == null ? null : manager._NowData;
        }

        internal static int ObservedDifficulty(NewSaveData save)
        {
            return save == null ? -1 : save.GameOptions.Difficulty;
        }

        internal static T[] OrderedSlots<T>(T[] slots, Predicate<T> present, Func<T, int> index)
        {
            var valid = Array.FindAll(slots, present);
            Array.Sort(valid, (a, b) => index(a).CompareTo(index(b)));
            return valid;
        }

        private static SaveSelectDto ReadSaveSelect(SaveLoadUI ui)
        {
            var dto = new SaveSelectDto
            {
                loadConfirmOpen = ui.SlotLoadObj != null && ui.SlotLoadObj.activeInHierarchy
            };
            try
            {
                SaveSlot[] slots = ui.SlotAlign != null
                    ? ui.SlotAlign.GetComponentsInChildren<SaveSlot>(false)
                    : UnityEngine.Object.FindObjectsOfType<SaveSlot>();
                if (slots != null)
                {
                    slots = OrderedSlots(slots, slot => slot != null, slot => slot.Index);
                    for (int i = 0; i < slots.Length; i++)
                    {
                        SaveSlot s = slots[i];
                        if (s == null) continue;
                        dto.slots.Add(new SaveSlotDto
                        {
                            index = s.Index,
                            slotName = s.SlotName,
                            hasData = s.On != null && s.On.activeInHierarchy,
                            dateText = s.DateText != null ? Clean(s.DateText.text) : null,
                            loopText = s.LoopText != null ? Clean(s.LoopText.text) : null,
                            isError = s.isError,
                            isActiveSlot = s.NowData != null && s.NowData.activeInHierarchy
                        });
                    }
                }
            }
            catch (Exception) { }
            return dto;
        }

        internal static bool AtDeparturePortal(ArkStateDto ark)
        {
            return ark != null && ark.area == "departure_hall" && !ark.inLucyRoom && ark.hasGameStartDoor;
        }

        private static ArkStateDto ReadArk(ArkCode ark, bool includeApproach = true)
        {
            var map = FieldSystem.instance != null ? FieldSystem.instance.NowMap : null;
            var hall = ark != null ? WorldActionExecutor.ArkMapDestination(ark.StageStartMap) : null;
            bool bedroom = ark != null && ark.LucyRoom != null && ark.LucyRoom.activeInHierarchy;
            var dto = new ArkStateDto
            {
                area = bedroom ? "bedroom" : map == null || ark == null ? null :
                    map.gameObject == ark.MainArk ? "exterior" : map == hall ? "departure_hall" : null,
                inLucyRoom = bedroom,
                hasGameStartDoor = ark != null && ((ark.GameStartDoor != null && ark.GameStartDoor.activeInHierarchy)
                    || (ark.GameStartDoor_Start != null && ark.GameStartDoor_Start.activeInHierarchy))
            };
            if (includeApproach) WorldActionExecutor.ReadHopeDoorApproach(dto, ark, FieldSystem.instance);
            return dto;
        }

        /// <summary>
        /// Single-source pure read of active ChoiceButton components under DialogueUI.ChoiceLIst.
        /// Deliberately avoids calling DialogueUI.OptionButtons getter because its native IL mutates MyNum.
        /// </summary>
        private static PreRunSelectDto ReadPreRun(CharSelectMainUIV2 ui)
        {
            int filledSlots = 0;
            if (ui.Selected != null)
            {
                for (int i = 0; i < ui.Selected.Count; i++)
                {
                    if (ui.Selected[i] != null && ui.Selected[i].data != null)
                    {
                        filledSlots++;
                    }
                }
            }

            var dto = new PreRunSelectDto
            {
                totalCharacters = ui.CharButtons != null ? ui.CharButtons.Count : 0,
                selectedCount = filledSlots,
                requiredCount = 2,
                difficulty = ReadDifficulty(ui),
                difficultyText = ui.DifficultyDesc != null ? Clean(ui.DifficultyDesc.text) : null,
                canStart = ui.ApplyOn || filledSlots >= 2
            };

            if (ui.CharButtons != null)
            {
                for (int i = 0; i < ui.CharButtons.Count; i++)
                {
                    CharSelectButtonV2 btn = ui.CharButtons[i];
                    if (btn == null) continue;
                    bool masked = btn.AzarGlitch != null && btn.IsGlich;
                    if (!masked && btn.data == null) continue;
                    dto.characters.Add(ReadPreRunCharacter(btn.Index, btn.data, btn.Lock, btn.Selected, masked));
                }
            }
            return dto;
        }

        internal static PreRunCharacterDto ReadPreRunCharacter(int index, GDECharacterData data, bool locked, bool selected,
            bool masked = false)
        {
            if (masked) return new PreRunCharacterDto { index = index, locked = true };
            var dto = new PreRunCharacterDto
            {
                index = index, key = data.Key, name = Clean(data.name), locked = locked, selected = selected
            };
            if (locked) return dto;
            // ShowInfo displays these values when the player inspects an unlocked portrait.
            var role = data.Role;
            dto.role = PreRunRole(role == null ? null : role.Key);
            dto.passiveName = Clean(data.PassiveName);
            dto.summary = Clean(data.SelectInfo);
            return dto;
        }

        private static string PreRunRole(string role)
        {
            if (role == GDEItemKeys.CharRole_Role_DPS) return "Attack";
            if (role == GDEItemKeys.CharRole_Role_Support) return "Support";
            if (role == GDEItemKeys.CharRole_Role_Tank) return "Defense";
            return null;
        }

        internal static bool CanConfirmStarterSkill(SkinSkillSelectWindow ui, StarterSkillSelectDto dto)
        {
            return ui != null && dto != null && dto.options.Exists(option => option.selected)
                && ui.Btn_Apply != null && ui.Btn_Apply.isActiveAndEnabled && ui.Btn_Apply.IsInteractable();
        }

        internal static bool IsStarterSkillCard(SkinSkillSelectWindow ui, SkinSkillElement row)
        {
            return ui != null && ui.isActiveAndEnabled && ui._allSkills != null && row != null
                && row.isActiveAndEnabled && row.Main == ui && row._data != null
                && row.transform.IsChildOf(ui.transform) && ui._allSkills.Contains(row)
                && !string.IsNullOrWhiteSpace(ReadRenderedText(row.TMP_SkillName));
        }

        private static StarterSkillSelectDto ReadStarterSkills(SkinSkillSelectWindow ui)
        {
            // The native window creates only Lucy's available skill cards. Inspect the live rows,
            // and read an open tooltip only if it belongs to that row.
            var dto = new StarterSkillSelectDto { characterName = "Lucy" };
            if (ui._allSkills == null) return dto;
            int difficulty = ObservedDifficulty(CurrentSaveData());
            foreach (var row in ui._allSkills)
            {
                if (!IsStarterSkillCard(ui, row)) continue;
                var panel = ToolTipWindow.ToolTip;
                var tip = panel != null && row._tooltipTr != null && ToolTipWindow.TooltipParant == row._tooltipTr.gameObject
                    ? panel.GetComponent<SkillToolTip>() : null;
                bool boundTip = tip != null && tip.isActiveAndEnabled && tip.Values.SkillData != null &&
                    tip.Values.SkillData.MySkill != null && row._data != null && tip.Values.SkillData.MySkill.Key == row._data.Key;
                // The native hover also uses this localized description from the displayed card.
                // Read it directly when the player has no tooltip open.
                string description = boundTip ? ReadRenderedText(tip.Desc) : null;
                if (string.IsNullOrWhiteSpace(description) && (difficulty == 0 || difficulty == 2))
                    description = ReadStarterSkillDescription(row._data.Description, difficulty == 2);
                var option = ReadStarterSkillOption(ReadRenderedText(row.TMP_SkillName), row == ui._nowSelectSkill,
                    description,
                    boundTip ? ReadRenderedText(tip.MP) ?? ReadRenderedText(tip.MP2) : null);
                if (option == null) continue;
                option.nativeRow = row;
                dto.options.Add(option);
            }
            return dto;
        }

        private static string ReadRenderedText(UnityEngine.UI.Graphic graphic)
        {
            if (graphic == null || !graphic.isActiveAndEnabled || graphic.color.a <= 0f ||
                graphic.canvasRenderer.cull || graphic.canvasRenderer.GetInheritedAlpha() <= 0f) return null;
            var tmp = graphic as TMPro.TMP_Text;
            var legacy = graphic as UnityEngine.UI.Text;
            return tmp != null ? tmp.text : legacy != null ? legacy.text : null;
        }

        internal static string ReadStarterSkillDescription(string description, bool hardDifficulty)
        {
            if (description == null || hardDifficulty) return Clean(description);
            // The native tooltip omits hard-only text, including an unclosed trailing section.
            return Clean(System.Text.RegularExpressions.Regex.Replace(description, "<Hard>.*?(</Hard>|\\z)", "",
                System.Text.RegularExpressions.RegexOptions.Singleline));
        }

        internal static StarterSkillOptionDto ReadStarterSkillOption(string renderedName, bool selected, string description, string costText)
        {
            string name = Clean(renderedName);
            return string.IsNullOrWhiteSpace(name) ? null : new StarterSkillOptionDto
            {
                name = name, selected = selected, description = Clean(description), costText = Clean(costText)
            };
        }

        internal static PreRunDifficultyDto DescribeDifficulty(int value, int selectNum, bool enabled)
        {
            string current = value == 0 ? "normal" : value == 2 ? "expert" : null;
            return new PreRunDifficultyDto {
                current = current, label = value == 0 ? "Normal" : value == 2 ? "Expert" : null,
                available = current == null ? new string[0] : new[] { "normal", "expert" },
                canChange = current != null && selectNum != 4 && enabled
            };
        }

        private static readonly System.Reflection.FieldInfo SelectCount =
            typeof(CharSelectMainUIV2).GetField("SelectNum", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);

        internal static PreRunDifficultyDto ReadDifficulty(CharSelectMainUIV2 ui)
        {
            var save = CurrentSaveData();
            var obj = ui.DifficultyObj;
            var button = obj != null ? obj.GetComponentInParent<Button>() : null;
            return DescribeDifficulty(ObservedDifficulty(save),
                SelectCount == null ? 4 : (int)SelectCount.GetValue(ui),
                ui.isActiveAndEnabled && !ui.Destoryed && obj != null && obj.activeInHierarchy &&
                ui.DifficultyIcon != null && ui.DifficultyDesc != null && obj.GetComponent<SimpleTooltip>() != null &&
                (button == null || button.isActiveAndEnabled && button.IsInteractable()));
        }

        internal static void PopulatePreRunActions(WorldSnapshotDto snap)
        {
            if (snap.preRun == null) return;
            var difficulty = snap.preRun.difficulty;
            if (difficulty != null && difficulty.canChange)
                foreach (string target in difficulty.available)
                    if (target != difficulty.current)
                        snap.availableWorldActions.Add(MakeAction("pre_run_set_difficulty",
                            target == "normal" ? "Normal" : "Expert", "Set expedition difficulty",
                            new Dictionary<string, object> { { "difficulty", target } }));
            for (int i = 0; i < snap.preRun.characters.Count; i++)
            {
                var ch = snap.preRun.characters[i];
                if (ch.locked) continue;
                snap.availableWorldActions.Add(MakeAction(
                    "pre_run_toggle_char",
                    (ch.selected ? "Deselect " : "Select ") + (ch.name ?? ch.key),
                    "Toggle starting investigator",
                    new Dictionary<string, object> { { "charIndex", ch.index }, { "characterKey", ch.key } }));
            }
            snap.availableWorldActions.Add(MakeAction("pre_run_random_select", "Random Select", "Randomly pick starting investigators"));
            snap.availableWorldActions.Add(MakeAction("pre_run_start", "Start Expedition", "Confirm party and begin run", null, snap.preRun.canStart, snap.preRun.canStart ? null : "SELECT_REQUIRED_PARTY"));
        }

        private static void PopulateModeSelectActions(WorldSnapshotDto snap)
        {
            snap.availableWorldActions.Add(MakeAction("mode_select", "Normal Mode", "Select Normal mode", new Dictionary<string, object> { { "mode", "normal" } }));
            snap.availableWorldActions.Add(MakeAction("mode_select", "Hope Mode", "Select Hope mode", new Dictionary<string, object> { { "mode", "hope" } }));
        }

        private static void PopulateSaveSelectActions(WorldSnapshotDto snap)
        {
            if (snap.saveSelect == null) return;
            for (int i = 0; i < snap.saveSelect.slots.Count; i++)
            {
                var slot = snap.saveSelect.slots[i];
                snap.availableWorldActions.Add(MakeAction(
                    "save_slot_select",
                    "Load Slot " + slot.index + " (" + (slot.slotName ?? "slot") + ")",
                    (slot.hasData ? ("Existing save " + (slot.loopText ?? "")) : "Empty save slot")
                        + ". Load manually before granting control. Direct tests only.",
                    new Dictionary<string, object> { { "slotIndex", slot.index } },
                    !slot.isError));
            }
        }

        private static readonly System.Reflection.FieldInfo IntroTransitionStarted =
            typeof(AnyKey).GetField("flag2", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        internal static AnyKey ReadIntroContinue(string sceneName)
        {
            if (sceneName != "IntroScene") return null;
            var save = CurrentSaveData();
            if (save == null || LoadManager.Ins == null ||
                LoadManager.Ins.ScreenFade == null || IntroTransitionStarted == null) return null;
            AnyKey prompt = FindActive<AnyKey>();
            if (prompt == null || !prompt.isActiveAndEnabled || prompt.Ani == null ||
                (bool)IntroTransitionStarted.GetValue(prompt)) return null;
            if (!prompt.Ani.GetBool("FirstEnd")) return prompt;
            var story = save.storydata;
            return prompt.es != null && story != null && story.MainStoryProgress != 2 ? prompt : null;
        }

        // MainSceneScript.Start sets the button text before StartDelay activates a camera.
        // KeepPlayingUI.Init immediately dereferences Camera.main in its one-shot Start.
        internal static bool TitleCameraReady(MainSceneScript ui)
        {
            if (ui == null || ui.MainCanvas == null || !ui.MainCanvas.isActiveAndEnabled) return false;
            Camera camera = ui.MainCanvas.worldCamera;
            return camera != null && camera.isActiveAndEnabled && Camera.main != null;
        }

        internal static bool TitleReady(WorldSnapshotDto snap)
        {
            return snap != null && snap.sceneMode == "title" && snap.unitySceneName == "Main"
                && snap.title != null && snap.decisionReadiness == "READY";
        }

        internal static void PopulateTitleActions(WorldSnapshotDto snap, bool cameraReady)
        {
            if (!cameraReady)
            {
                snap.decisionReadiness = "TRANSITIONING";
                return;
            }
            snap.availableWorldActions.Add(MakeAction("title_open_saves", "Open Save Slots", "Open save slot selection UI"));
            snap.availableWorldActions.Add(MakeAction("title_start_game", "Start / Continue Game", "Start or continue current save slot"));
        }

        internal static bool ResumePanelReady(KeepPlayingDto panel)
        {
            return panel != null && !panel.deleteConfirmationOpen &&
                !string.IsNullOrWhiteSpace(panel.goldText) && panel.goldText != "New Text" &&
                !string.IsNullOrWhiteSpace(panel.timeText) && panel.timeText != "New Text";
        }

        internal static void PopulateResumeActions(WorldSnapshotDto snap)
        {
            if (ResumePanelReady(snap.keepPlaying))
                snap.availableWorldActions.Add(MakeAction("keep_playing_continue", "Continue Run", "Resume the in-progress expedition"));
            else if (!snap.keepPlaying.deleteConfirmationOpen)
                snap.decisionReadiness = "TRANSITIONING";
            snap.availableWorldActions.Add(MakeAction("keep_playing_cancel", "Back to Title", "Return to the title without deleting the expedition"));
        }

        private static void PopulateArkActions(WorldSnapshotDto snap, ArkCode ark)
        {
            bool prepared = WorldActionExecutor.ArkPartyPrepared(snap);
            if (!prepared && snap.ark.canStartRun)
                snap.availableWorldActions.Add(MakeAction("ark_start_run", "Start New Run", "Open starting-party selection"));
            PopulateFieldObjectActions(snap, prepared, ark);
            if (WorldActionExecutor.CanPublishFieldDirectionalWalk())
            {
                foreach (string direction in new[] { "W", "A", "S", "D" })
                    snap.availableWorldActions.Add(MakeAction("overworld_move_direction", "Walk " + direction,
                        snap.ark.inLucyRoom ? "Find the visible bedroom exit and use Exit Lucy's Bedroom"
                            : direction == snap.ark.eastDoorDirection
                            ? "Follow this direction to approach the Ark East Door"
                            : direction == "D" && snap.ark.area == "exterior" && snap.ark.eastDoorDirection == null
                            ? "Walk right through the outdoor Ark toward the departure hall"
                            : direction == "D" && snap.ark.area == "departure_hall"
                                ? "Walk right in the departure hall toward the expedition portal"
                                : "Walk through the current Ark area",
                        new Dictionary<string, object>
                        { { "direction", direction }, { "durationMs", 1800 } }));
            }
        }
    }
}
