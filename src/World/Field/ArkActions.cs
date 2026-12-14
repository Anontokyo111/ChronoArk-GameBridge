using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        private WorldTriggerResult ExecArkStartRun(WorldSnapshotDto before)
        {
            if (ArkPartyPrepared(before))
                return WorldTriggerResult.Reject(409, "ARK_PARTY_ALREADY_PREPARED",
                    "Use the Ark doors and departure portal with the prepared party.", before);
            ArkStartSnapshot beforeArk = routePrimitives.ReadArkStartState();
            if (beforeArk == null)
            {
                return WorldTriggerResult.Reject(409, "ARK_START_UNAVAILABLE", "Cannot read Ark state to start expedition.", before);
            }

            // E005-HF / E005-HF2 (P0-1): Strict pre-invocation source-scene gate!
            // MUST confirm we are actually in Ark (via shared WorldStateReader.ClassifyArkOrFieldScene,
            // which allows unitySceneName == "Field" with ArkCode/GameStarted and rejects FieldLoading & stages)
            // BEFORE invoking any native transition!
            if (beforeArk.inBattle)
            {
                return WorldTriggerResult.Reject(409, "CANNOT_START_RUN_IN_BATTLE",
                    "Cannot start expedition from Ark while in battle.", before);
            }
            if (beforeArk.charSelectOpen || beforeArk.modeSelectOpen || beforeArk.hopeModeOpen)
            {
                return WorldTriggerResult.Reject(409, "ARK_UI_ALREADY_OPEN",
                    "An expedition start/selection UI is already open.", before);
            }
            if (!beforeArk.isInArk)
            {
                return WorldTriggerResult.Reject(409, "NOT_IN_ARK",
                    "ark_start_run requires being in Ark (sceneKind=" + beforeArk.sceneKind
                    + ", stageKey='" + (beforeArk.stageKey ?? "none")
                    + "', inStageOrLoading=" + beforeArk.inStageOrLoading + "); refusing before native call.", before);
            }

            if (!beforeArk.atDeparturePortal)
                return WorldTriggerResult.Reject(409, "ARK_DEPARTURE_HALL_REQUIRED",
                    "Leave Lucy's bedroom and enter the departure hall before selecting a party.", before);

            ArkStartRoute route;
            string routeLabel;
            if (beforeArk.partyCount >= 2 && beforeArk.fieldSystemAvailable)
            {
                route = ArkStartRoute.StageStart_1_1;
                routeLabel = "FieldSystem.StageStart(Stage1_1)";
            }
            else if (beforeArk.hasArkCode)
            {
                route = ArkStartRoute.ArkCode_GoArk;
                routeLabel = "ArkCode.GoArk";
            }
            else if (beforeArk.hasCharSelectPrefab)
            {
                route = ArkStartRoute.CharSelect_Init2;
                routeLabel = "CharSelectMainUIV2.Init(2)";
            }
            else if (beforeArk.fieldSystemAvailable)
            {
                route = ArkStartRoute.RogurLikeGameStart;
                routeLabel = "FieldSystem.RogurLikeGameStart";
            }
            else
            {
                return WorldTriggerResult.Reject(409, "ARK_START_UNAVAILABLE", "Cannot start expedition from current state.", before);
            }

            try
            {
                routePrimitives.InvokeArkStartRaw(route, beforeArk);
            }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, "ARK_START_EXCEPTION",
                    routeLabel + " threw: " + ex.GetType().Name + ": " + ex.Message, before,
                    new CommandVerificationDto
                    {
                        accepted = true,
                        executed = true,
                        effectObserved = false,
                        evidenceType = "NONE_UNVERIFIED",
                        lifecyclePhase = "ARK_START_UNVERIFIED"
                    });
            }

            var initVerif = new CommandVerificationDto
            {
                accepted = true,
                executed = true,
                effectObserved = false,
                evidenceType = "NONE_UNVERIFIED",
                lifecyclePhase = "ARK_START_TRIGGERED"
            };
            var pending = WorldTriggerResult.PendingEvaluation(before, routeLabel, (snap, isTimeout) =>
            {
                ArkStartSnapshot afterArk = routePrimitives.ReadArkStartState();
                bool observedLoadingOnly = false;
                if (afterArk != null)
                {
                    bool enteredStage11 = string.Equals(afterArk.stageKey, "Stage1_1", StringComparison.Ordinal)
                        && afterArk.hasStageMap && !afterArk.inBattle && beforeArk.runIdentity != null
                        && ReferenceEquals(beforeArk.runIdentity, afterArk.runIdentity) && StageArrived(before, snap, "Stage1_1", 0)
                        && !string.Equals(beforeArk.stageKey, "Stage1_1", StringComparison.Ordinal);
                    bool enteredFieldLoading = (afterArk.sceneKind == WorldStateReader.ArkFieldSceneKind.FieldLoading)
                        || (afterArk.inStageOrLoading && !beforeArk.inStageOrLoading && !enteredStage11);
                    bool openedCharSelect = afterArk.charSelectOpen && !beforeArk.charSelectOpen;
                    bool openedModeSelect = afterArk.modeSelectOpen && !beforeArk.modeSelectOpen;
                    bool openedHopeMode = afterArk.hopeModeOpen && !beforeArk.hopeModeOpen;

                    if (route == ArkStartRoute.StageStart_1_1)
                    {
                        if (enteredStage11)
                        {
                            return CustomSettleDecision.Succeeded(
                                CommandStatus.Succeeded,
                                "ARK_START_STAGE1_1_ENTERED",
                                "Ark expedition start verified via " + routeLabel + " -> stage=Stage1_1.",
                                routeLabel + "->stage=Stage1_1",
                                null,
                                "ARK_STAGE_1_1_CONFIRMED");
                        }
                        if (enteredFieldLoading)
                        {
                            observedLoadingOnly = true;
                        }
                    }
                    else
                    {
                        // E005-HF2: Align strictly with Python reconciliation schema — non-direct Ark routes
                        // accept ONLY Ark start UIs (CharSelect/ModeSelect/HopeMode) or confirmed Stage1_1 entry,
                        // NEVER an arbitrary non-Stage1_1 stageKey!
                        string targetKind = null;
                        if (openedCharSelect) targetKind = "CharSelectMainUIV2";
                        else if (openedModeSelect) targetKind = "UI_ModeSelect";
                        else if (openedHopeMode) targetKind = "HopeModeUI";
                        else if (enteredStage11) targetKind = "stage=Stage1_1";

                        if (targetKind != null)
                        {
                            return CustomSettleDecision.Succeeded(
                                CommandStatus.Succeeded,
                                "ARK_START_CONFIRMED",
                                "Ark expedition start verified via " + routeLabel + " -> " + targetKind + ".",
                                routeLabel + "->" + targetKind,
                                null,
                                "ARK_RUN_TRANSITIONED");
                        }
                        if (enteredFieldLoading)
                        {
                            observedLoadingOnly = true;
                        }
                    }
                }

                if (isTimeout)
                {
                    if (observedLoadingOnly)
                    {
                        // Clearly separate "transition/loading started" from "entered Stage1_1"!
                        return CustomSettleDecision.Unknown(
                            504,
                            "ARK_START_LOADING_PENDING",
                            routeLabel + " initiated field loading (ARK_TRANSITION_STARTED), but target Stage1_1 has not finished loading yet.",
                            "ARK_TRANSITION_STARTED",
                            routeLabel + "->loading_only");
                    }
                    return CustomSettleDecision.Unknown(
                        500,
                        "ARK_START_UNVERIFIED",
                        routeLabel + " returned without entering expected downstream expedition UI or Stage1_1.",
                        "ARK_START_UNVERIFIED",
                        routeLabel);
                }
                return CustomSettleDecision.Continue();
            }, initVerif);
            pending.settleThroughRequestTimeout = frameSettlement != null;
            return pending;
        }

        private WorldTriggerResult ExecFieldInteractObject(WorldSnapshotDto before, CommandPayload p)
        {
            if (StageSystem.instance != null && StageSystem.instance.Map != null)
            {
                return WorldTriggerResult.Reject(
                    409,
                    "USE_OVERWORLD_INTERACT",
                    "field_interact_object is only valid in non-HexMap hubs (e.g. Ark). In overworld stages, use overworld_move_direction + overworld_interact_nearby or overworld_interact_tile.",
                    before);
            }
            if (!p.optionIndex.HasValue) return WorldTriggerResult.Reject(400, "MISSING_OPTION_INDEX", "payload.optionIndex is required.", before);
            if (before.sceneMode == "ark")
            {
                var bound = before.fieldObjects == null ? null : before.fieldObjects.Find(o => o.index == p.optionIndex.Value);
                if (bound == null || bound.nativeTarget == null)
                    return WorldTriggerResult.Reject(409, "INVALID_OPTION_INDEX", "The field object is not in the current Ark observation.", before);
                return InteractHubObject(before, bound.nativeTarget);
            }
            EventObject[] objs = UnityEngine.Object.FindObjectsOfType<EventObject>();
            var active = new List<EventObject>();
            if (objs != null)
            {
                for (int i = 0; i < objs.Length; i++)
                {
                    if (objs[i] != null && objs[i].gameObject.activeInHierarchy && !objs[i].BUseless)
                    {
                        active.Add(objs[i]);
                    }
                }
            }
            if (p.optionIndex.Value < 0 || p.optionIndex.Value >= active.Count)
            {
                return WorldTriggerResult.Reject(400, "INVALID_OPTION_INDEX", "Field EventObject index out of range.", before);
            }
            return InteractHubObject(before, active[p.optionIndex.Value]);
        }

        private WorldTriggerResult InteractHubObject(WorldSnapshotDto before, EventObject target)
        {
            var ark = WorldStateReader.FindActive<ArkCode>();
            var passage = IdentifyArkPassage(ark, target);
            if (passage != ArkPassage.None) return ExecArkPassage(before, ark, target, passage);
            string detail = "Interact with hub object " + target.gameObject.name;
            FieldSystem fs = FieldSystem.instance;
            PlayerController pc = fs != null ? fs.Playercontrol : null;
            Vector2? interactionPosition = before.fieldPosition;
            bool invoked = false;
            var facts = new List<string> { "HUB_OBJECT_INTERACTED", "target:" + target.gameObject.name };
            var result = VerifyTransition(before, detail, "HUB_OBJECT_INTERACTED", "HUB_INTERACTION_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (!invoked || !HubInteractionObserved(before, latest, interactionPosition)) return false;
                    facts.Add("destination:" + latest.sceneMode);
                    if (latest.ark != null && latest.ark.area != null) facts.Add("ark_area:" + latest.ark.area);
                    return true;
                }, facts);
            if (fs != null && fs.Player != null && pc != null && pc.rigiedbody != null)
            {
                var job = new LocomotionJob(4000);
                var walk = fs.StartCoroutine(WalkToPointAndInteractCoroutine(fs, pc, target, job,
                    beforeInteraction: () =>
                    {
                        interactionPosition = fs.Player != null ? (Vector2?)fs.Player.transform.position : null;
                        invoked = true;
                    }));
                BindWalkStop(job, fs, pc, walk);
                result.locomotionJob = job;
            }
            else
            {
                invoked = true;
                TriggerEventObjectNative(target);
            }
            return result;
        }

        internal static bool HubInteractionObserved(WorldSnapshotDto before, WorldSnapshotDto latest, Vector2? interactionPosition)
        {
            if (latest.sessionId != before.sessionId) return false;
            if (latest.sceneMode != before.sceneMode)
            {
                switch (latest.sceneMode)
                {
                    case "dialogue": return latest.dialogue != null;
                    case "pre_run_char_select": return latest.preRun != null;
                    case "store": return latest.storeDetail != null;
                    case "camp": return latest.camp != null;
                    case "event": return latest.activeEvent != null;
                    case "modal_popup": return latest.passiveUnlock != null || latest.fallbackButtons != null && latest.fallbackButtons.Count > 0;
                    case "overworld": return latest.overworld != null && latest.overworld.mapReady;
                }
            }
            return latest.sceneMode == "ark" && latest.ark != null && before.ark != null &&
                (latest.ark.area != null && latest.ark.area != before.ark.area ||
                 interactionPosition.HasValue && latest.fieldPosition.HasValue &&
                 (latest.fieldPosition.Value - interactionPosition.Value).sqrMagnitude > 0.25f);
        }
    }
}
