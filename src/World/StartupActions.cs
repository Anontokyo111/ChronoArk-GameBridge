using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        // ==================== Title / Save / Ark / Mode / PreRun ====================

        private WorldTriggerResult ExecTitleOpenSaves(WorldSnapshotDto before)
        {
            MainSceneScript title = WorldStateReader.FindActive<MainSceneScript>();
            if (!WorldStateReader.TitleReady(before) || !WorldStateReader.TitleCameraReady(title))
            {
                return WorldTriggerResult.Reject(409, "TITLE_NOT_ACTIVE", "The unobstructed title screen is required.", before);
            }
            title.OpenSaveLoadUI();
            return VerifyStartup(before, "MainSceneScript.OpenSaveLoadUI", "TITLE_SAVE_SELECT_OPENED", latest =>
            {
                SaveLoadUI panel = WorldStateReader.FindActive<SaveLoadUI>();
                return latest.sceneMode == "save_select" && latest.saveSelect != null
                    && panel != null && ReferenceEquals(panel.Main, title);
            });
        }

        private WorldTriggerResult ExecIntroContinue(WorldSnapshotDto before)
        {
            AnyKey prompt = before.sceneMode == "intro" ? WorldStateReader.ReadIntroContinue(before.unitySceneName) : null;
            if (prompt == null)
                return WorldTriggerResult.Reject(409, "INTRO_PROMPT_UNAVAILABLE", "The intro's continue prompt is not active.", before);
            if (!prompt.Ani.GetBool("FirstEnd"))
            {
                // This is the first press branch of AnyKey.Update. The animator controls the next phase.
                prompt.Ani.SetBool("FirstEnd", true);
                prompt.enabled = false;
                return VerifyTransition(before, "AnyKey first press", "INTRO_ANIMATION_ADVANCED", "INTRO_CONTINUE_UNVERIFIED",
                    "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest =>
                        latest.sceneMode == "title" || (prompt != null && prompt.Ani != null && prompt.Ani.GetBool("FirstEnd")));
            }
            prompt.End();
            var result = VerifyTransition(before, "AnyKey.End", "INTRO_TITLE_READY", "INTRO_CONTINUE_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE", WorldStateReader.TitleReady);
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private WorldTriggerResult ExecTitleStartGame(WorldSnapshotDto before)
        {
            MainSceneScript title = WorldStateReader.FindActive<MainSceneScript>();
            if (!WorldStateReader.TitleReady(before) || !WorldStateReader.TitleCameraReady(title))
            {
                return WorldTriggerResult.Reject(409, "TITLE_NOT_ACTIVE", "The unobstructed title screen is required.", before);
            }
            SaveManager manager = SaveManager.savemanager;
            NewSaveData save = manager != null ? manager._NowData : null;
            if (save == null || save.storydata == null)
            {
                return WorldTriggerResult.Reject(409, "TITLE_SAVE_UNAVAILABLE", "The title screen has no readable active save.", before);
            }
            bool directLoad = save.storydata.MainStoryProgress == 2;
            bool opensContinue = !directLoad && title.IsKeepPlaying;
            title.GameStart();
            return VerifyStartup(before, "MainSceneScript.GameStart",
                directLoad ? "TITLE_LOADING_STARTED" : opensContinue ? "TITLE_CONTINUE_OPENED" : "TITLE_SAVE_SELECT_OPENED",
                latest =>
                {
                    if (!ReferenceEquals(SaveManager.savemanager, manager) || !ReferenceEquals(manager._NowData, save)) return false;
                    if (directLoad)
                        return latest.unitySceneName == "Load" || ExpeditionFieldReady(latest);
                    if (opensContinue)
                    {
                        KeepPlayingUI panel = WorldStateReader.FindActive<KeepPlayingUI>();
                        return latest.sceneMode == "keep_playing" && WorldStateReader.ResumePanelReady(latest.keepPlaying)
                            && panel != null && ReferenceEquals(panel.Main, title);
                    }
                    SaveLoadUI slots = WorldStateReader.FindActive<SaveLoadUI>();
                    return latest.sceneMode == "save_select" && latest.saveSelect != null
                        && slots != null && ReferenceEquals(slots.Main, title);
                });
        }

        private WorldTriggerResult ExecKeepPlaying(WorldSnapshotDto before, bool cont)
        {
            KeepPlayingUI ui = WorldStateReader.FindActive<KeepPlayingUI>();
            if (ui == null || ui.Main == null || before.sceneMode != "keep_playing" || before.keepPlaying == null)
                return WorldTriggerResult.Reject(409, "KEEP_PLAYING_NOT_ACTIVE", "KeepPlayingUI is not active.", before);
            MainSceneScript title = ui.Main;
            KeepPlaying_DeleteData confirmation = WorldStateReader.FindActive<KeepPlaying_DeleteData>();
            if (confirmation != null && (cont || !ReferenceEquals(confirmation.Main, ui)))
                return WorldTriggerResult.Reject(409, "RESUME_CONFIRMATION_ACTIVE", "A confirmation owns the continue panel.", before);
            if (cont)
            {
                SaveManager manager = SaveManager.savemanager;
                NewSaveData save = manager != null ? manager._NowData : null;
                TempSaveData resume = manager != null ? manager.TempSave : null;
                if (!WorldStateReader.ResumePanelReady(before.keepPlaying) || save == null || resume == null)
                {
                    return WorldTriggerResult.Reject(409, "RESUME_SAVE_UNAVAILABLE", "The open continue panel has no readable saved expedition.", before);
                }
                string expectedStage = resume.NowStageMapKey;
                ui.StartGame();
                var result = VerifyTempSaveResume(before, expectedStage, () =>
                    !WindowActive(ui) && ReferenceEquals(SaveManager.savemanager, manager) && ReferenceEquals(manager._NowData, save)
                    && ReferenceEquals(PlayData.TSavedata, resume),
                    () => EndgameTrueEndingActions.ActivePostMasterStory(resume));
                var refresh = AwaitPartyRefresh(resume, expectedStage);
                if (refresh != null && expectedStage != EndgameTrueEndingActions.AfterMasterKey)
                {
                    // Let the native HUD advance without constructing a full world on each loading frame.
                    result.frameSignal = () => refresh.Ready() ? new object() : null;
                }
                return result;
            }
            // Update maps the physical Escape key to Escape(). ESC() opens the delete prompt.
            ui.Escape();
            return VerifyTransition(before, "KeepPlayingUI.Escape", "KEEP_PLAYING_CLOSED", "KEEP_PLAYING_CLOSE_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest => !WindowActive(ui) && WorldStateReader.TitleReady(latest)
                    && ReferenceEquals(WorldStateReader.FindActive<MainSceneScript>(), title)
                    && WorldStateReader.FindActive<KeepPlaying_DeleteData>() == null);
        }

        private WorldTriggerResult ExecUiClickButton(WorldSnapshotDto before, CommandPayload p)
        {
            if (!p.optionIndex.HasValue) return WorldTriggerResult.Reject(400, "MISSING_OPTION_INDEX", "payload.optionIndex is required.", before);
            UI popup = WorldStateReader.ResolveActivePopupRoot();
            if (popup == null || !WorldStateReader.IsPopupSnapshot(before, popup.GetType().Name) ||
                before.eventOutcomeWindowInstanceId.HasValue && before.eventOutcomeWindowInstanceId != popup.GetInstanceID())
            {
                return WorldTriggerResult.Reject(409, "POPUP_UI_NOT_ACTIVE", "No active popup UI root found for ui_click_button.", before);
            }
            List<Button> active = WorldStateReader.FindInteractableButtonsUnder(popup.gameObject);
            int index = p.optionIndex.Value;
            if (!WorldStateReader.IsPopupButtonPublished(before, index) || index >= active.Count)
            {
                return WorldTriggerResult.Reject(400, "INVALID_OPTION_INDEX", "Fallback UI button index out of range.", before);
            }
            Button target = active[index];
            string detail = "ui_click=" + target.gameObject.name;
            UI foreground = ActiveForeground();
            target.onClick.Invoke();
            return VerifyTransition(before, detail, "POPUP_BUTTON_TRANSITION", "UI_CLICK_UNVERIFIED",
                "UNKNOWN", "DO_NOT_RETRY_SAME_INTENT", latest =>
                    ButtonWindowChanged(!WindowActive(popup) || popup.Destoryed, SceneChanged(before, latest),
                        foreground, ActiveForeground())
                    || (WorldStateReader.IsPopupSnapshot(latest, popup.GetType().Name)
                        && ReferenceEquals(WorldStateReader.ResolveActivePopupRoot(), popup)
                        && latest.fallbackButtons != null && before.fallbackButtons != null
                        && !latest.fallbackButtons.Select(b => b.text).SequenceEqual(before.fallbackButtons.Select(b => b.text))));
        }

        private WorldTriggerResult ExecSaveSlotSelect(WorldSnapshotDto before, CommandPayload p)
        {
            SaveLoadUI ui = WorldStateReader.FindActive<SaveLoadUI>();
            if (ui == null || before.sceneMode != "save_select")
                return WorldTriggerResult.Reject(409, "SAVE_UI_NOT_ACTIVE", "SaveLoadUI is not the active screen.", before);
            if (!p.slotIndex.HasValue) return WorldTriggerResult.Reject(400, "MISSING_SLOT_INDEX", "payload.slotIndex is required.", before);

            SaveSlot[] slots = ui.SlotAlign != null
                ? ui.SlotAlign.GetComponentsInChildren<SaveSlot>(false)
                : UnityEngine.Object.FindObjectsOfType<SaveSlot>();
            SaveSlot target = null;
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] != null && slots[i].Index == p.slotIndex.Value)
                {
                    target = slots[i];
                    break;
                }
            }
            if (target == null) return WorldTriggerResult.Reject(400, "INVALID_SLOT_INDEX", "Save slot not found: " + p.slotIndex.Value, before);
            if (target.isError) return WorldTriggerResult.Reject(409, "SAVE_SLOT_ERROR", "Target save slot is marked error.", before);

            SaveManager manager = SaveManager.savemanager;
            if (manager == null || string.IsNullOrEmpty(target.SlotName) || ui.Main == null)
                return WorldTriggerResult.Reject(409, "SAVE_MANAGER_UNAVAILABLE", "Cannot verify the source save or target slot.", before);

            NewSaveData oldSave = manager._NowData;
            TempSaveData oldTemporary = manager.TempSave;
            int slotIndex = target.Index;
            string slotName = target.SlotName;
            ui.SlotLoadWindowOn(target);
            ui.ApplySlotLoad();
            NewSaveData loaded = manager._NowData;
            bool selectedInNativeCall = loaded != null && !ReferenceEquals(loaded, oldSave)
                && manager.TempSave != null && !ReferenceEquals(manager.TempSave, oldTemporary)
                && ActiveSlotMatches(manager, slotName, slotIndex);
            return VerifyStartup(before, "SaveLoadUI.ApplySlotLoad slot=" + slotName, "SAVE_SLOT_LOADED", latest =>
                selectedInNativeCall && !WindowActive(ui)
                && ReferenceEquals(SaveManager.savemanager, manager) && ReferenceEquals(manager._NowData, loaded)
                && ActiveSlotMatches(manager, slotName, slotIndex) && ExpeditionFieldReady(latest));
        }

        private static bool ActiveSlotMatches(SaveManager manager, string slotName, int slotIndex)
        {
            return manager._NowSaveSlot != null && manager._NowSaveSlot.SaveSlotNum == slotIndex
                && string.Equals(System.IO.Path.GetFileNameWithoutExtension(manager.GetDataPath_Steam_XML()),
                    slotName, StringComparison.Ordinal);
        }

        private static WorldTriggerResult VerifyResultContinue(WorldSnapshotDto before, string detail,
            Func<WorldSnapshotDto, bool> complete)
        {
            var result = VerifyTransition(before, detail, "RESULT_CONTINUED", "RESULT_CONTINUE_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", complete);
            result.settleThroughRequestTimeout = true;
            return result;
        }

        internal static bool ResultContinueObserved(bool sourceClosed, bool sceneChanged)
        {
            return sourceClosed || sceneChanged;
        }

        private static bool SceneChanged(WorldSnapshotDto before, WorldSnapshotDto latest)
        {
            return !string.IsNullOrEmpty(latest.unitySceneName) && latest.unitySceneName != before.unitySceneName;
        }

        private static UI ActiveForeground()
        {
            UI foreground = UIManager.NowActiveUI;
            return WindowActive(foreground) && !foreground.Destoryed ? foreground : null;
        }

        internal static bool ButtonWindowChanged(bool sourceClosed, bool sceneChanged, object previousForeground,
            object currentForeground)
        {
            return sourceClosed || sceneChanged ||
                (currentForeground != null && !ReferenceEquals(previousForeground, currentForeground));
        }

        private static bool WindowActive(Component ui)
        {
            return ui != null && ui.gameObject.activeInHierarchy;
        }

        internal static bool ExpeditionFieldReady(WorldSnapshotDto latest)
        {
            return latest != null && latest.unitySceneName == "Field"
                && ((latest.sceneMode == "ark" && latest.ark != null)
                    || (latest.sceneMode == "overworld" && latest.overworld != null
                        && latest.overworld.playerX.HasValue && latest.overworld.playerY.HasValue));
        }

        internal static bool ResumedExpeditionReady(WorldSnapshotDto latest, string expectedStage)
        {
            if (latest == null || latest.unitySceneName != "Field" || latest.sceneMode != "overworld" ||
                latest.decisionReadiness != "READY" || latest.overworld == null || !latest.overworld.mapReady)
                return false;

            var map = latest.overworld;
            if (expectedStage == EndgameTrueEndingActions.UnknownSpaceKey || EndgameTrueEndingActions.ProgramMasterField(expectedStage))
                return map.stageKey == expectedStage && map.fieldMapInstance != 0 &&
                    map.worldX.HasValue && map.worldY.HasValue;

            bool settled;
            return !string.IsNullOrEmpty(expectedStage) && map.stageKey == expectedStage &&
                ExpeditionFieldReady(latest) && map.gates != null &&
                map.gates.TryGetValue("camera_settled", out settled) && settled;
        }

        internal static WorldTriggerResult VerifyTempSaveResume(WorldSnapshotDto before, string expectedStage,
            Func<bool> sameSave, Func<bool> postMasterStory = null)
        {
            var result = VerifyStartup(before, "KeepPlayingUI.StartGame", "TEMP_SAVE_RESUMED", latest =>
                latest.sessionId == before.sessionId && latest.sequence > before.sequence &&
                (expectedStage == EndgameTrueEndingActions.AfterMasterKey
                    ? latest.unitySceneName == "Field" && latest.sceneMode == "dialogue" &&
                        latest.decisionReadiness == "READY" && latest.dialogue != null &&
                        !latest.dialogue.isChoice && !string.IsNullOrWhiteSpace(latest.dialogue.text) &&
                        postMasterStory != null && postMasterStory()
                    : ResumedExpeditionReady(latest, expectedStage)) && sameSave());
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private static WorldTriggerResult VerifyStartup(
            WorldSnapshotDto before, string detail, string evidence, Func<WorldSnapshotDto, bool> complete)
        {
            return VerifyTransition(before, detail, evidence, "STARTUP_TRANSITION_UNVERIFIED",
                "IRREVERSIBLE", "REOBSERVE_AND_DECIDE", complete);
        }
    }
}
