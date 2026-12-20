using System;
using System.Collections.Generic;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        // A single main-thread sample. Never retain window references in the snapshot or
        // re-query the foreground while deciding which surface owns this observation.
        private struct WorldWindows
        {
            private bool inBattle;
            private DialogueUI dialogueUi;
            private ResultUI resultUi;
            private UseNecklaceUI necklaceUi;
            private EndgameSanctuaryActions.EndingSurface credits;
            private LoopScript loopUi;
            private SelectSkillList selectSkillUi;
            private SelectItemUI selectItemUi;
            private GiftItemWindow giftUi;
            private UI_Identify identifyUi;
            private UI eventOutcomeWindow;
            private string eventOutcomeMode;
            private CharSelect_CampUI campRecruitUi;
            private CampAnvilEvent campAnvilEv;
            private UI_BloodyMistUp mistUp;
            private UI_BloodyMistUpComplete mistComplete;
            private FieldEventSelect fieldEventSelectUi;
            private RandomEventUI randomEventUi;
            private SelectButtons selectButtonsUi;
            private BuyWindow buyWindowUi;
            private StoreUIMain storeUi;
            private RewardInven rewardUi;
            private UI popup;
            private CharStatV4 charStatUi;
            private CampUI campUi;
            private SkinSkillSelectWindow skinSkillUi;
            private CharSelectMainUIV2 charSelectUi;
            private UI_ModeSelect modeSelectUi;
            private SaveLoadUI saveLoadUi;
            private KeepPlayingUI keepPlayingUi;
            private MainSceneScript titleUi;
            private ArkCode arkCode;

            internal void Read(WorldStateReader reader, WorldSnapshotDto snap)
            {
                inBattle = BattleSystem.instance != null
                    && BattleSystem.instance.gameObject.activeInHierarchy
                    && !BattleSystem.instance.BattleEndBool;

                dialogueUi = FindActiveDialogue();
                if (dialogueUi == null)
                {
                    reader.previousDialogueUi = null;
                    reader.previousConversation = null;
                    reader.previousDialogueLine = null;
                }
                resultUi = FindActive<ResultUI>();
                necklaceUi = FindActive<UseNecklaceUI>();
                credits = EndgameSanctuaryActions.ReadCredits();
                loopUi = FindActiveLoopResult();
                selectSkillUi = !inBattle ? FindActiveSelectSkillList() : null;
                if (!ReferenceEquals(reader.previousSelectSkillUi, selectSkillUi))
                {
                    reader.ModalRegistry.Reset();
                    reader.previousSelectSkillUi = selectSkillUi;
                }
                selectItemUi = FindActive<SelectItemUI>();
                giftUi = FindActive<GiftItemWindow>();
                identifyUi = !inBattle ? FindActive<UI_Identify>() : null;
                eventOutcomeWindow = UIManager.NowActiveUI;
                eventOutcomeMode = eventOutcomeWindow != null && !eventOutcomeWindow.Destoryed
                    ? EventOutcomeWindowMode(eventOutcomeWindow.GetType()) : null;
                campRecruitUi = FindActive<CharSelect_CampUI>();
                campAnvilEv = FindActive<CampAnvilEvent>();
                mistUp = FindActive<UI_BloodyMistUp>();
                mistComplete = FindActive<UI_BloodyMistUpComplete>();
                fieldEventSelectUi = FindActive<FieldEventSelect>();
                randomEventUi = FindActive<RandomEventUI>();
                selectButtonsUi = FindActive<SelectButtons>();
                buyWindowUi = ForegroundWindow<BuyWindow>(eventOutcomeWindow);
                storeUi = ForegroundWindow<StoreUIMain>(eventOutcomeWindow);
                rewardUi = FindActive<RewardInven>();
                popup = ResolveActivePopupRoot();
                charStatUi = ForegroundWindow<CharStatV4>(eventOutcomeWindow) ?? FindActive<CharStatV4>();
                if (!ReferenceEquals(reader.observedCharStat, charStatUi))
                {
                    reader.observedCharStat = charStatUi;
                    if (charStatUi != null) reader.charStatGeneration++;
                }
                snap.charStatGeneration = reader.charStatGeneration;
                campUi = FindActive<CampUI>();
                skinSkillUi = FindActive<SkinSkillSelectWindow>();
                charSelectUi = FindActive<CharSelectMainUIV2>();
                modeSelectUi = FindActive<UI_ModeSelect>();
                saveLoadUi = FindActive<SaveLoadUI>();
                keepPlayingUi = FindActive<KeepPlayingUI>();
                titleUi = FindActive<MainSceneScript>();
                arkCode = FindActive<ArkCode>();
            }

            internal void Publish(WorldStateReader reader, WorldSnapshotDto snap)
            {
                // Only the highest-priority matching surface may publish controls.
                if (TryPublishPriorityWindow(snap, reader)) return;
                if (TryPublishChoice(snap, reader)) return;
                if (TryPublishFieldWindow(snap)) return;
                if (TryPublishStartup(snap)) return;
                PublishFieldOrTransition(snap);
            }

            private bool TryPublishPriorityWindow(WorldSnapshotDto snap, WorldStateReader reader)
            {
                bool giftContends = GiftContends(giftUi);
                if (BattleUnlockOwnsInput(inBattle, popup, giftContends))
                {
                    PublishBattleUnlock(snap, popup.GetInstanceID());
                }
                else if (giftContends)
                    GiftItemActions.Publish(snap, giftUi);
                else if (dialogueUi != null)
                {
                    snap.sceneMode = "dialogue";
                    snap.dialogue = reader.ReadDialogue(dialogueUi);
                    if (snap.dialogue.isChoice && EndgameTrueEndingActions.HasEndingOwner(dialogueUi))
                    {
                        if (dialogueUi.NowPrinting || !dialogueUi.ChoiceStart)
                        {
                            snap.dialogue.choices.Clear();
                            snap.dialogue.choicesUnreadable = true;
                            snap.decisionReadiness = "TRANSITIONING";
                            return true;
                        }
                        var choices = EndgameTrueEndingActions.ReadEndingChoices(dialogueUi);
                        PublishEndingChoice(snap, choices);
                        if (choices != null) snap.endingChoiceInstances = choices.NativeInstances();
                    }
                    else PopulateDialogueActions(snap);
                }
                else if (resultUi != null || loopUi != null && credits == null)
                {
                    snap.sceneMode = "run_result";
                    snap.runResult = ReadRunResult(resultUi, loopUi);
                    if (!snap.runResult.canContinue) snap.decisionReadiness = "TRANSITIONING";
                    PopulateRunResultActions(snap);
                }
                else if (credits != null)
                {
                    snap.sceneMode = "ending_credits";
                    snap.decisionReadiness = "TRANSITIONING";
                    snap.endingCredits = new EndingCreditsDto { endingType = credits.CreditsFor.Value.ToString() };
                }
                else if (necklaceUi != null && EndgameTrueEndingActions.VisibleUi(necklaceUi))
                    PublishNecklaceWindow(snap, necklaceUi);
                else if (inBattle && !BattleTerminalSettlement.ScriptedRewardVisible(BattleSystem.instance, rewardUi))
                {
                    snap.sceneMode = "battle";
                }
                else return false;
                return true;
            }

            private bool TryPublishChoice(WorldSnapshotDto snap, WorldStateReader reader)
            {
                if (mistUp != null || mistComplete != null)
                {
                    CampActions.PublishBloodyMist(snap, mistUp, mistComplete);
                }
                else if (eventOutcomeMode != null && (eventOutcomeMode != "enforce" ||
                    selectSkillUi == null && selectItemUi == null && identifyUi == null))
                {
                    bool visible = eventOutcomeWindow is UnlockWindow
                        ? ReferenceEquals(popup, eventOutcomeWindow) : IsVisibleEventOutcomeWindow(eventOutcomeWindow);
                    if (visible && eventOutcomeWindow is UI_Enforce)
                    {
                        snap.enforce = CampEnforceActions.Read((UI_Enforce)eventOutcomeWindow);
                        PopulateEnforceActions(snap, eventOutcomeWindow.DisableBack);
                    }
                    else if (visible && (eventOutcomeWindow is UI_EnforceComplete || eventOutcomeWindow is UnlockWindow))
                    {
                        var confirmation = eventOutcomeWindow as UI_EnforceComplete;
                        if (confirmation != null) snap.enforceResult = CampEnforceActions.ReadResult(confirmation);
                        PopulatePopupActions(snap, eventOutcomeWindow);
                    }
                    PublishEventOutcomeWindow(snap, eventOutcomeWindow.GetType(), eventOutcomeWindow.GetInstanceID(), visible);
                }
                else if (popup is PassiveUnlock)
                {
                    PopulatePassiveUnlock(snap, (PassiveUnlock)popup);
                }
                else if (selectSkillUi != null)
                {
                    snap.sceneMode = "select_skill";
                    snap.selectSkill = ReadOutOfBattleSelectSkill(selectSkillUi, reader.ModalRegistry);
                    PopulateSelectSkillActions(snap);
                }
                else if (selectItemUi != null)
                {
                    snap.sceneMode = "select_item";
                    snap.selectItem = ReadSelectItem(selectItemUi);
                    if (WorldActionExecutor.IsForegroundItemSelector(selectItemUi)) PopulateSelectItemActions(snap);
                }
                else if (identifyUi != null)
                {
                    ItemIdentificationActions.Publish(snap, identifyUi);
                }
                else return false;
                return true;
            }

            private bool TryPublishFieldWindow(WorldSnapshotDto snap)
            {
                if (campRecruitUi != null)
                {
                    snap.sceneMode = "camp_recruit";
                    snap.campRecruit = CampActions.ReadRecruit(campRecruitUi);
                    CampActions.PublishRecruitActions(snap);
                }
                else if (campAnvilEv != null && rewardUi == null)
                {
                    snap.sceneMode = "camp_anvil";
                    snap.campAnvil = ReadCampAnvil(campAnvilEv, snap.inventory);
                    PopulateCampAnvilActions(snap);
                }
                else if (fieldEventSelectUi != null)
                {
                    snap.sceneMode = "field_event_select";
                    snap.fieldEventSelect = ReadFieldEventSelect(fieldEventSelectUi);
                    PopulateFieldEventSelectActions(snap);
                }
                // An event that opened the shop can also remain alive beneath the sheet.
                else if (randomEventUi != null && !(charStatUi != null && ReferenceEquals(charStatUi, eventOutcomeWindow)) &&
                    !EventCoveredByResult(randomEventUi, rewardUi, buyWindowUi, storeUi))
                {
                    snap.sceneMode = "event";
                    snap.activeEvent = ReadRandomEvent(randomEventUi);
                    PopulateEventActions(snap);
                    if (!snap.activeEvent.selectingPartyTarget) FieldItemEventActions.Publish(snap, randomEventUi);
                }
                else if (selectButtonsUi != null)
                {
                    snap.sceneMode = "select_buttons";
                    snap.selectButtons = ReadSelectButtons(selectButtonsUi);
                    PopulateSelectButtonsActions(snap);
                }
                else if (buyWindowUi != null || storeUi != null)
                {
                    snap.sceneMode = "store";
                    List<ItemBase> shelf;
                    snap.storeDetail = ReadStore(buyWindowUi, snap.economy != null ? snap.economy.gold : 0, out shelf);
                    if (snap.storeDetail != null && snap.storeDetail.items != null && snap.storeDetail.items.Count > 0)
                    {
                        snap.activeStore = snap.storeDetail.items;
                    }
                    PopulateStoreActions(snap, buyWindowUi, shelf);
                }
                else if (rewardUi != null)
                {
                    snap.sceneMode = "reward";
                    // Bind every close decision to its owner, including identical successor rewards.
                    snap.endgameInputInstance = rewardUi.GetInstanceID();
                    snap.rewardDetail = ReadRewardDetail(rewardUi);
                    snap.rewardDetail.inventoryUsedSlots = snap.inventoryUsedSlots;
                    snap.rewardDetail.inventoryMaxSlots = snap.inventoryMaxSlots;
                    snap.rewardDetail.inventoryFreeSlots = snap.inventoryFreeSlots;
                    snap.activeReward = snap.rewardDetail != null ? snap.rewardDetail.items : new List<WorldItemDto>();
                    // Program Master sets BattleEndBool before opening RewardInven.
                    // Verify the original reward owner even after battle input ends.
                    if (CreditOnly(snap.rewardDetail) &&
                        BattleTerminalSettlement.ScriptedRewardVisible(BattleSystem.instance, rewardUi))
                    {
                        snap.endgameInputInstance = rewardUi.GetInstanceID();
                        PublishCreditConfirmation(snap, CreditConfirmReady(rewardUi));
                    }
                    else if (snap.rewardDetail.cancelConfirmOpen)
                        PublishRewardCancel(snap, RewardCancelButton(rewardUi, false) != null,
                            RewardCancelButton(rewardUi, true) != null);
                    else PopulateRewardActions(snap, PartySlots(), rewardUi.MyInven != null ? rewardUi.MyInven.InventoryItems : null);
                }
                else if (popup is ArkPartsUI)
                {
                    snap.activeUiType = typeof(ArkPartsUI).Name;
                    RelicActions.Publish(snap, (ArkPartsUI)popup);
                }
                else if (popup is UI_Camp)
                {
                    PopulatePopupActions(snap, popup);
                }
                else if (charStatUi != null)
                {
                    snap.sceneMode = "char_stat";
                    snap.charStat = ReadCharStat(charStatUi);
                    PopulateCharStatActions(snap, charStatUi);
                    PublishPanelEquipmentActions(snap);
                }
                else if (campUi != null && IsCampUiVisible(campUi))
                {
                    snap.sceneMode = "camp";
                    snap.camp = CampActions.ReadFacilities(campUi);
                    CampActions.PublishFacilities(snap);
                    PublishPanelEquipmentActions(snap);
                }
                else return false;
                return true;
            }

            private bool TryPublishStartup(WorldSnapshotDto snap)
            {
                if (skinSkillUi != null)
                {
                    snap.sceneMode = "skin_skill_select";
                    snap.starterSkills = ReadStarterSkills(skinSkillUi);
                    for (int i = 0; i < snap.starterSkills.options.Count; i++)
                    {
                        var option = snap.starterSkills.options[i];
                        if (!option.selected)
                            snap.availableWorldActions.Add(MakeAction("skin_skill_select", "Select " + option.name,
                                "Select this starter skill for Lucy", new Dictionary<string, object> { { "optionIndex", i } }));
                    }
                    bool canConfirm = CanConfirmStarterSkill(skinSkillUi, snap.starterSkills);
                    snap.availableWorldActions.Add(MakeAction("skin_skill_confirm", "Confirm Starting Skills",
                        "Confirm Lucy's selected starting skill and finish preparing the expedition",
                        null, canConfirm, canConfirm ? null : "STARTER_SKILL_NOT_SELECTED"));
                    if (!skinSkillUi.DisableBack)
                        snap.availableWorldActions.Add(MakeAction("world_cancel_ui", "Cancel", "Close SkinSkillSelectWindow"));
                }
                else if (charSelectUi != null)
                {
                    snap.sceneMode = "pre_run_char_select";
                    snap.preRun = ReadPreRun(charSelectUi);
                    PopulatePreRunActions(snap);
                }
                else if (modeSelectUi != null)
                {
                    snap.sceneMode = "mode_select";
                    snap.modeSelect = new ModeSelectDto { modes = new List<string> { "normal", "hope" } };
                    PopulateModeSelectActions(snap);
                }
                else if (popup is HopeModeUI)
                {
                    PopulatePopupActions(snap, popup);
                }
                else if (saveLoadUi != null)
                {
                    snap.sceneMode = "save_select";
                    snap.saveSelect = ReadSaveSelect(saveLoadUi);
                    PopulateSaveSelectActions(snap);
                }
                else if (keepPlayingUi != null)
                {
                    snap.sceneMode = "keep_playing";
                    snap.keepPlaying = new KeepPlayingDto
                    {
                        deleteConfirmationOpen = FindActive<KeepPlaying_DeleteData>() != null,
                        stageText = keepPlayingUi.StageText != null ? Clean(keepPlayingUi.StageText.text) : null,
                        goldText = keepPlayingUi.GoldText != null ? Clean(keepPlayingUi.GoldText.text) : null,
                        timeText = keepPlayingUi.TimeText != null ? Clean(keepPlayingUi.TimeText.text) : null,
                        challengeText = keepPlayingUi.ChallengeText != null ? Clean(keepPlayingUi.ChallengeText.text) : null
                    };
                    PopulateResumeActions(snap);
                }
                else if (snap.unitySceneName == "IntroScene")
                {
                    AnyKey prompt = ReadIntroContinue(snap.unitySceneName);
                    if (prompt != null)
                    {
                        bool readyForTitle = prompt.Ani.GetBool("FirstEnd");
                        snap.sceneMode = "intro";
                        snap.availableWorldActions.Add(MakeAction("intro_continue",
                            readyForTitle ? "Continue to Title" : "Advance Intro",
                            "Acknowledge the game's press-any-key input"));
                    }
                }
                else if (titleUi != null)
                {
                    snap.sceneMode = "title";
                    snap.title = ReadTitle(titleUi);
                    PopulateTitleActions(snap, TitleCameraReady(titleUi));
                }
                else return false;
                return true;
            }

            private void PublishFieldOrTransition(WorldSnapshotDto snap)
            {
                if (BattleSystem.instance != null && BattleSystem.instance.gameObject.activeInHierarchy && BattleSystem.instance.BattleEndBool)
                {
                    // Battle just ended; waiting for RewardInven / ResultUI / Field transition.
                    snap.sceneMode = "battle_ending";
                }
                else if (arkCode == null && popup != null)
                {
                    PopulatePopupActions(snap, popup);
                }
                else
                {
                    ArkFieldSceneInput arkFieldInput = CaptureArkFieldSceneInput(false, false, arkCode, snap.unitySceneName);
                    ArkFieldSceneKind arkFieldKind = ClassifyArkOrFieldScene(arkFieldInput);
                    var field = FieldSystem.instance;
                    var fieldMap = field != null ? field.NowMap : null;
                    string stageKey = snap.runMeta.stageKey;
                    var masterScene = arkFieldInput.masterScene;
                    if (masterScene != EndgameTrueEndingActions.MasterScene.Other)
                    {
                        PublishMasterScene(snap, masterScene, stageKey, fieldMap != null ? fieldMap.GetInstanceID() : 0,
                            masterScene == EndgameTrueEndingActions.MasterScene.Walkable && WorldActionExecutor.CanPublishFieldDirectionalWalk());
                        if (snap.overworld != null)
                        {
                            ReadFieldPosition(snap.overworld, field);
                            PopulateOverworldActions(snap, ReadOverworldReadiness(snap.overworld), true);
                            var trigger = EndgameTrueEndingActions.MasterTrigger(fieldMap, stageKey);
                            if (trigger != null && field.Player != null)
                                PublishMasterApproach(snap, field.Player.transform.position, trigger.bounds.ClosestPoint(field.Player.transform.position));
                        }
                    }
                    else if (arkFieldKind == ArkFieldSceneKind.OverworldStage)
                    {
                        snap.sceneMode = "overworld";
                        snap.overworld = ReadOverworld(StageSystem.instance);
                        snap.overworld.interactionPrompt = ReadFieldInteractionPrompt(FieldSystem.instance);
                        PopulateOverworldActions(snap, ReadOverworldReadiness(snap.overworld));
                    }
                    else if (arkFieldKind == ArkFieldSceneKind.ArkReady)
                    {
                        snap.sceneMode = "ark";
                        snap.ark = ReadArk(arkCode);
                        snap.ark.canStartRun = AtDeparturePortal(snap.ark) && !WorldActionExecutor.ArkPartyPrepared(snap);
                        snap.fieldObjects = ReadFieldObjects(arkCode);
                        PopulateArkActions(snap, arkCode);
                    }
                    else if (arkFieldKind == ArkFieldSceneKind.FieldLoading)
                    {
                        // Field scene or StageSystem is still initializing (ArkCode / StageMap loading or fading in).
                        // Do NOT expose raw HUD buttons (like NextStageBtn/ReturnArkButton) during transition!
                        snap.sceneMode = "field_loading";
                    }
                }
            }

            internal void AttachFieldContext(WorldSnapshotDto snap)
            {
                // Still attach overworld map context on non-battle overlays when StageSystem is active
                // (e.g., reward / camp / event / char_stat on top of a stage).
                if (!inBattle && snap.overworld == null && StageSystem.instance != null && StageSystem.instance.isActiveAndEnabled && StageSystem.instance.Map != null)
                {
                    snap.overworld = ReadOverworld(StageSystem.instance);
                    ReadOverworldReadiness(snap.overworld);
                }
                if (snap.overworld != null && FieldSystem.instance != null && FieldSystem.instance.NowMap != null)
                    snap.overworld.fieldMapInstance = FieldSystem.instance.NowMap.GetInstanceID();
                if (!inBattle && snap.sceneMode == "reward" && snap.overworld != null &&
                    snap.overworld.stageKey == "Stage2_2" && rewardUi != null && rewardUi.isActiveAndEnabled &&
                    (popup == null || ReferenceEquals(popup, rewardUi)))
                    snap.overworld.arrivalFocusBound = WorldActionExecutor.NativeArrivalFocus(rewardUi, null, rewardUi);
                if (!inBattle && (snap.sceneMode == "modal_popup" || snap.sceneMode == "dialogue"))
                {
                    var field = FieldSystem.instance;
                    if (snap.overworld == null && field != null && snap.runMeta != null &&
                        snap.runMeta.stageKey == EndgameTrueEndingActions.UnknownSpaceKey &&
                        EndgameTrueEndingActions.ReadMasterScene(field.NowMap, snap.runMeta.stageKey) == EndgameTrueEndingActions.MasterScene.Walkable)
                    {
                        snap.overworld = new OverworldMapDto { stageKey = snap.runMeta.stageKey, nativeArrivalMap = true };
                        ReadFieldPosition(snap.overworld, field);
                        snap.overworld.movementLocked = !ReadOverworldReadiness(snap.overworld).Gates["no_movement_lock"];
                    }
                    if (snap.overworld != null)
                        snap.overworld.arrivalFocusBound = WorldActionExecutor.NativeArrivalFocus(popup,
                            snap.sceneMode == "dialogue" ? dialogueUi : null);
                }
                if (buyWindowUi != null && snap.sceneMode == "store" && snap.storeDetail != null)
                {
                    var field = FieldSystem.instance;
                    var map = field != null ? field.NowMap : null;
                    var location = EndgameTrueEndingActions.ReadUnknownSpaceLocation(map, snap.runMeta.stageKey);
                    if (EndgameTrueEndingActions.IsBoundUnknownSpaceShop(location, buyWindowUi, EndgameTrueEndingActions.VisibleUi))
                        snap.storeDetail.isSpecialShop = true;
                }
            }
        }
    }
}
