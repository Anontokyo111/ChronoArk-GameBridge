using System;
using System.Collections.Generic;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldStateReader
    {
        internal static void PublishMasterScene(WorldSnapshotDto snap, EndgameTrueEndingActions.MasterScene kind,
            string key, int instanceId, bool walkReady)
        {
            snap.endgameInputInstance = instanceId;
            if (kind != EndgameTrueEndingActions.MasterScene.Walkable)
            {
                snap.sceneMode = kind == EndgameTrueEndingActions.MasterScene.Cutscene ? "master_cutscene" : "field_loading";
                snap.decisionReadiness = "TRANSITIONING";
                return;
            }
            snap.sceneMode = "overworld";
            snap.overworld = new OverworldMapDto { stageKey = key, mapReady = walkReady };
        }

        internal enum ArkFieldSceneKind
        {
            NotArkOther,
            ArkReady,
            OverworldStage,
            FieldLoading
        }

        internal sealed class ArkFieldSceneInput
        {
            internal bool inBattle;
            internal bool hasBlockingOverlay;
            internal EndgameTrueEndingActions.MasterScene masterScene;
            internal bool atDeparturePortal;
            internal bool hasArkCode;
            internal bool hasStageSystem;
            internal bool hasStageMap;
            internal string stageKey;
            internal bool gameStarted;
            internal bool fieldSystemAvailable;
            internal string unitySceneName;
        }

        /// <summary>
        /// Single source of truth shared by WorldStateReader (sceneMode + availableWorldActions)
        /// and WorldActionExecutor (ark_start_run pre-invocation gate + loading vs Stage1_1 settle).
        /// LIVE-VERIFIED FIELD SCENE FACTS (Case 1 on Save3 + StageSystem.Awake IL):
        /// 1. Both Ark hub (e2e_complete_run.jsonl step 11 / step 16) and Overworld stages run inside Unity scene "Field".
        /// 2. StageSystem.Awake() sets StageSystem.instance as a permanent scene singleton on "Field" even while in Ark
        ///    (with Map == null and StageData == null / stageKey == "").
        /// Therefore:
        /// - hasStageSystem && hasStageMap -> OverworldStage (active stage, NEVER Ark)
        /// - !string.IsNullOrEmpty(stageKey) (with !hasStageMap) -> FieldLoading (mid-stage load, NEVER Ark)
        /// - hasArkCode -> ArkReady (even when hasStageSystem == true && hasStageMap == false && unitySceneName == "Field"!)
        /// - gameStarted -> ArkReady (post-SkinSkillSelectWindow Ark state without active Map / stageKey)
        /// - hasStageSystem || fieldSystemAvailable || unitySceneName == "Field" -> FieldLoading (initial Field load)
        /// </summary>
        internal static ArkFieldSceneKind ClassifyArkOrFieldScene(ArkFieldSceneInput input)
        {
            if (input == null || input.inBattle || input.hasBlockingOverlay)
            {
                return ArkFieldSceneKind.NotArkOther;
            }
            if (input.masterScene == EndgameTrueEndingActions.MasterScene.Walkable)
                return ArkFieldSceneKind.OverworldStage;
            if (input.masterScene != EndgameTrueEndingActions.MasterScene.Other)
                return ArkFieldSceneKind.FieldLoading;
            if (input.hasStageSystem && input.hasStageMap)
            {
                return ArkFieldSceneKind.OverworldStage;
            }
            if (!string.IsNullOrEmpty(input.stageKey))
            {
                return ArkFieldSceneKind.FieldLoading;
            }
            if (input.hasArkCode)
            {
                return ArkFieldSceneKind.ArkReady;
            }
            if (input.gameStarted)
            {
                return ArkFieldSceneKind.ArkReady;
            }
            if (input.hasStageSystem || input.fieldSystemAvailable
                || string.Equals(input.unitySceneName, "Field", StringComparison.OrdinalIgnoreCase))
            {
                return ArkFieldSceneKind.FieldLoading;
            }
            return ArkFieldSceneKind.NotArkOther;
        }

        internal static bool DoesReaderPublishArkStartRun(ArkFieldSceneInput input, out string sceneMode)
        {
            ArkFieldSceneKind kind = ClassifyArkOrFieldScene(input);
            if (kind == ArkFieldSceneKind.ArkReady)
            {
                sceneMode = "ark";
                return input.atDeparturePortal;
            }
            if (kind == ArkFieldSceneKind.OverworldStage)
            {
                sceneMode = "overworld";
                return false;
            }
            if (kind == ArkFieldSceneKind.FieldLoading)
            {
                sceneMode = "field_loading";
                return false;
            }
            sceneMode = (input != null && input.inBattle) ? "battle" : "unknown";
            return false;
        }

        internal static ArkFieldSceneInput CaptureArkFieldSceneInput(
            bool inBattle,
            bool hasBlockingOverlay,
            ArkCode arkCode,
            string unitySceneName)
        {
            StageSystem st = StageSystem.instance;
            string stageKey = (st != null && st.StageData != null) ? st.StageData.Key : null;
            var field = FieldSystem.instance;
            var run = PlayData.TSavedata;
            return new ArkFieldSceneInput
            {
                inBattle = inBattle,
                hasBlockingOverlay = hasBlockingOverlay,
                masterScene = EndgameTrueEndingActions.ReadMasterScene(field != null ? field.NowMap : null,
                    run != null ? run.NowStageMapKey : null),
                atDeparturePortal = arkCode != null && AtDeparturePortal(ReadArk(arkCode, false)),
                hasArkCode = arkCode != null,
                hasStageSystem = st != null,
                hasStageMap = st != null && st.Map != null,
                stageKey = stageKey,
                gameStarted = PlayData.TSavedata != null && PlayData.TSavedata.GameStarted,
                fieldSystemAvailable = FieldSystem.instance != null,
                unitySceneName = unitySceneName
            };
        }

        internal static bool HasBlockingOverlayExcludingArkStartUis(bool inBattle, ArkCode arkCode)
        {
            if (FindActiveDialogue() != null) return true;
            if (FindActive<ResultUI>() != null || FindActiveLoopResult() != null) return true;
            if (!inBattle && FindActiveSelectSkillList() != null) return true;
            if (FindActive<SelectItemUI>() != null) return true;
            if (FindActive<UI_Enforce>() != null) return true;
            UI current = UIManager.NowActiveUI;
            if (current != null && !current.Destoryed && EventOutcomeWindowMode(current.GetType()) != null) return true;
            if (FindActive<CharSelect_CampUI>() != null) return true;
            if (FindActive<CampAnvilEvent>() != null) return true;
            if (FindActive<UI_BloodyMistUp>() != null || FindActive<UI_BloodyMistUpComplete>() != null) return true;
            if (FindActive<FieldEventSelect>() != null) return true;
            if (FindActive<RandomEventUI>() != null) return true;
            if (FindActive<SelectButtons>() != null) return true;
            if (FindActive<BuyWindow>() != null || FindActive<StoreUIMain>() != null) return true;
            if (FindActive<RewardInven>() != null) return true;
            if (FindActive<PassiveUnlock>() != null || FindActive<UI_EnforceComplete>() != null
                || FindActive<UI_Camp>() != null) return true;
            if (FindActive<CharStatV4>() != null) return true;
            CampUI campUi = FindActive<CampUI>();
            if (campUi != null && IsCampUiVisible(campUi)) return true;
            if (FindActive<SkinSkillSelectWindow>() != null) return true;
            if (FindActive<SaveLoadUI>() != null) return true;
            if (FindActive<KeepPlayingUI>() != null) return true;
            if (FindActive<MainSceneScript>() != null) return true;
            if (BattleSystem.instance != null && BattleSystem.instance.gameObject.activeInHierarchy && BattleSystem.instance.BattleEndBool) return true;
            if (arkCode == null && ResolveActivePopupRoot() != null) return true;
            return false;
        }
    }
}
