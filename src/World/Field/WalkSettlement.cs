using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        internal static CustomSettleDecision EvaluateCampApproach(WorldSnapshotDto latest, bool timedOut,
            bool sameField, bool nativeSelection, float distance, string detail)
        {
            if (sameField && latest != null && latest.sceneMode == "overworld" && latest.overworld != null &&
                !latest.overworld.movementLocked && WorldStateReader.IsValidStateHash(latest.stateHash))
            {
                if (nativeSelection)
                    return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "CAMP_FACILITY_REACHED",
                        "The player is in native interaction range.", detail, null, "CAMP_FACILITY_REACHED");
                if (timedOut)
                    return new CustomSettleDecision
                    {
                        done = true, httpStatusCode = 409, status = CommandStatus.Failed,
                        errorCode = "CAMP_FACILITY_NOT_REACHED", effectObserved = distance >= 0.02f,
                        message = "The walk stopped without reaching the facility's native interaction range.",
                        evidenceType = "LOCOMOTION_STOPPED_SHORT", retryPolicy = "REOBSERVE_AND_DECIDE", detail = detail
                    };
            }
            return timedOut ? CustomSettleDecision.Unknown(500, "LOCOMOTION_UNVERIFIED",
                "The field after the facility approach could not be verified.", "LOCOMOTION_UNVERIFIED", detail)
                : CustomSettleDecision.Continue();
        }

        private static Collider2D ReadClearedBossEntrance(StageSystem stage, WorldSnapshotDto before)
        {
            if (stage == null || before.runMeta == null || !before.runMeta.bossClear) return null;
            var tile = stage.BossTile;
            var entrance = tile != null && tile.HexTileComponent != null ? tile.HexTileComponent.PosEnter : null;
            return entrance != null && entrance.enabled && entrance.gameObject.activeInHierarchy ? entrance : null;
        }

        internal static object ObserveStoppedGrid(ref Vector2? anchor, Vector2 position, int x, int y, bool boundExit)
        {
            if (!anchor.HasValue) return null;
            if (Vector2.Distance(position, anchor.Value) <= 0.005f) return Tuple.Create(x, y);
            // Collision resolution may displace the player after the coroutine releases input.
            // Only a bound boss exit can start a new sample. Null resets the entire stability window.
            if (boundExit) anchor = position;
            return null;
        }

        private static void BindWalkTransition(WorldTriggerResult result, LocomotionJob job, TempSaveData run,
            Func<bool> sameField, bool clearedBoss, bool masterPortal = false)
        {
            var before = result.beforeSnapshot;
            bool camp = CampActions.IsCampField(before);
            if (!camp && !clearedBoss) return;
            int storyStage = run != null ? run.StageNum : -1;
            var portalCamp = masterPortal ? EndgameTrueEndingActions.ReadCamp(EndgameAfter(before, true)) : null;
            var fallback = result.customSettleEvaluator;
            job.IsWalkTransitionPending = () =>
            {
                var field = FieldSystem.instance;
                return !sameField() || field == null || IsPlayerMovementLocked(field.Playercontrol);
            };
            result.settleThroughRequestTimeout = true;
            var previousSignal = result.frameSignal;
            result.frameSignal = () =>
            {
                var stage = StageSystem.instance;
                var field = FieldSystem.instance;
                var player = field != null ? field.Playercontrol : null;
                var dialogue = WorldStateReader.FindActiveDialogue();
                bool playerReady = player != null && player.isActiveAndEnabled && field.Player != null && field.Player.activeInHierarchy;
                bool mapReady = stage != null && stage.Map != null && WorldStateReader.IsOverworldMapReady(
                    stage.Map.MapObject, Mathf.RoundToInt(stage.PlayerPos.x), Mathf.RoundToInt(stage.PlayerPos.y), playerReady);
                if (!sameField()) return Time.frameCount; // Poll destination UI even while movement stays locked.
                bool exitReady = clearedBoss && stage != null && (stage.CanNextStage || ReadClearedBossDoor(before) != null);
                return Tuple.Create(previousSignal(), exitReady, stage != null && stage.StageData != null ? stage.StageData.Key : null,
                    playerReady && !IsPlayerMovementLocked(player), mapReady,
                    dialogue != null ? dialogue._currentDialogue : null,
                    UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
            };
            result.customSettleEvaluator = (latest, deadline) =>
            {
                bool sameRun = run != null && ReferenceEquals(PlayData.TSavedata, run);
                bool originalField = sameField();
                bool campDialogue = camp && (masterPortal ? IsPortalMemory(portalCamp) : IsCampExitDialogue(storyStage));
                var transition = EvaluateWalkTransition(before, latest, sameRun, originalField,
                    clearedBoss, campDialogue, deadline, job.Detail, masterPortal);
                if (transition != null) return transition;
                if (clearedBoss && sameRun && originalField)
                {
                    var exit = EvaluateBossExitAvailable(before, latest, ReadClearedBossDoor(latest) != null, job.Detail);
                    if (exit != null) return exit;
                }
                return fallback(latest, deadline);
            };
        }

        internal static CustomSettleDecision EvaluateBossExitAvailable(WorldSnapshotDto before, WorldSnapshotDto latest,
            bool doorAvailable, string detail)
        {
            if (before == null || before.overworld == null) return null;
            if (latest == null || latest.sequence <= before.sequence || latest.sessionId != before.sessionId ||
                !WorldStateReader.IsValidStateHash(latest.stateHash) || latest.sceneMode != "overworld" ||
                latest.overworld == null || latest.overworld.movementLocked || latest.overworld.fullMapOpen ||
                latest.overworld.stageKey != before.overworld.stageKey || !(latest.overworld.canNextStage || doorAvailable))
                return null;
            return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_BOSS_EXIT_AVAILABLE",
                "The native boss exit action is available.", detail, null, "LOCOMOTION_BOSS_EXIT_AVAILABLE");
        }

        private static bool IsCampExitDialogue(int storyStage)
        {
            var dialogue = WorldStateReader.FindActiveDialogue();
            var conversation = dialogue != null ? dialogue._currentDialogue : null;
            string name = "Dialogue_Lucy_MasterMemory_" + (storyStage == 6 ? 5 : storyStage);
            return conversation != null && (conversation.name == name || conversation.name == name + "(Clone)");
        }

        private static bool IsPortalMemory(Camp camp)
        {
            var ui = WorldStateReader.FindActiveDialogue();
            var conversation = ui != null ? ui._currentDialogue : null;
            return conversation != null && ((camp != null && conversation == camp.MemoryDialogue) ||
                conversation.name == "Dialogue_Lucy_MasterMemory_5" ||
                conversation.name == "Dialogue_Lucy_MasterMemory_5(Clone)");
        }

        internal static CustomSettleDecision EvaluateWalkTransition(WorldSnapshotDto before, WorldSnapshotDto latest,
            bool sameRun, bool sameField, bool clearedBossWalk, bool campDialogue, bool deadline, string detail,
            bool masterPortal = false)
        {
            bool camp = CampActions.IsCampField(before);
            bool fresh = sameRun && latest != null && before != null && latest.sequence > before.sequence &&
                latest.sessionId == before.sessionId && WorldStateReader.IsValidStateHash(latest.stateHash);
            if (fresh && clearedBossWalk && !sameField && !masterPortal)
            {
                var boss = EvaluateBossTileAdvance(before, latest, detail);
                if (boss != null) return boss;
            }
            var map = latest != null ? latest.overworld : null;
            if (fresh && camp)
            {
                if (!sameField && (masterPortal ? before.runMeta != null &&
                    StageArrived(before, latest, EndgameTrueEndingActions.UnknownSpaceKey, before.runMeta.stageNum) &&
                    (map.mapReady || StageArrivalModal(latest)) : CampExitFieldReady(before, latest)))
                    return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_CAMP_EXIT_ADVANCED",
                        "Walked out of camp into the destination field.", detail + " stage=" + map.stageKey,
                        null, "LOCOMOTION_CAMP_EXIT_ADVANCED");
                if (sameField && campDialogue && latest.sceneMode == "dialogue" && latest.dialogue != null)
                    return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_CAMP_EXIT_ADVANCED",
                        "Opened the camp exit dialogue.", detail, "DialogueUI", "LOCOMOTION_CAMP_EXIT_ADVANCED");
            }
            bool pendingCampExit = camp && (!sameField || latest == null || latest.sceneMode == "field_loading" ||
                (map != null && (map.stageKey != before.overworld.stageKey ||
                    (latest.sceneMode == "overworld" && map.movementLocked))));
            bool pendingBossExit = clearedBossWalk && (!sameField || latest == null ||
                latest.sceneMode == "field_loading" || (map != null && map.movementLocked));
            if (pendingCampExit || pendingBossExit)
                return deadline ? CustomSettleDecision.Unknown(500, "LOCOMOTION_UNVERIFIED",
                    "The next field or exit dialogue could not be verified.", "LOCOMOTION_UNVERIFIED", detail)
                    : CustomSettleDecision.Continue();
            return null;
        }

        internal static bool CampExitFieldReady(WorldSnapshotDto before, WorldSnapshotDto latest)
        {
            if (before == null || before.runMeta == null || !CampActions.IsCampField(before)) return false;
            int n = before.runMeta.stageNum;
            return before.overworld.stageKey == CampForNumber(n) && StageArrived(before, latest, FieldAfterCamp(n), n) &&
                !latest.overworld.isCamp && (latest.overworld.mapReady || StageArrivalModal(latest));
        }

        private static void BindRedWildernessWalk(WorldTriggerResult result, LocomotionJob job)
        {
            var before = result.beforeSnapshot;
            var run = PlayData.TSavedata;
            int storyStage = run != null ? run.StageNum : -1;
            var originalSignal = result.frameSignal;
            var originalEvaluate = result.customSettleEvaluator;
            result.settleThroughRequestTimeout = true;
            result.frameSignal = () => job.RedWildernessTouched ? (object)Time.frameCount : originalSignal();
            result.customSettleEvaluator = (latest, timedOut) =>
            {
                if (!job.RedWildernessTouched) return originalEvaluate(latest, timedOut);
                var dialogue = WorldStateReader.FindActiveDialogue();
                var conversation = dialogue != null ? dialogue._currentDialogue : null;
                bool memory = conversation != null &&
                    (conversation.name == "Dialogue_Lucy_MasterMemory_" + storyStage ||
                     conversation.name == "Dialogue_Lucy_MasterMemory_" + storyStage + "(Clone)");
                return EvaluateRedWildernessWalk(before, latest, ReferenceEquals(run, PlayData.TSavedata),
                    memory, timedOut, job.Detail);
            };
        }

        internal static CustomSettleDecision EvaluateRedWildernessWalk(WorldSnapshotDto before, WorldSnapshotDto latest,
            bool sameRun, bool boundMemory, bool timedOut, string detail)
        {
            if (CampActions.RedWildernessReady(before, latest, sameRun))
                return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "RED_WILDERNESS_ENTERED",
                    "The native passage led to a ready Red Wilderness field.", detail, null, "RED_WILDERNESS_ENTERED");
            if (sameRun && boundMemory && latest != null && latest.sessionId == before.sessionId &&
                latest.sequence > before.sequence && latest.sceneMode == "dialogue" && latest.dialogue != null)
                return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "RED_WILDERNESS_DIALOGUE_READY",
                    "The native passage led to the camp memory dialogue.", detail, "DialogueUI", "RED_WILDERNESS_DIALOGUE_READY");
            return timedOut ? CustomSettleDecision.Unknown(500, "RED_WILDERNESS_ENTRY_UNVERIFIED",
                "The field or memory dialogue could not be verified.", "RED_WILDERNESS_ENTRY_UNVERIFIED", detail)
                : CustomSettleDecision.Continue();
        }

        private static object ReadBoundBuyWindow(FieldStore store, BuyWindow previousWindow, bool sameTarget)
        {
            var window = UIManager.NowActiveUI as BuyWindow;
            if (!sameTarget || store == null || window == null || !window.isActiveAndEnabled ||
                window.Identify != null && window.Identify.isActiveAndEnabled ||
                WorldStateReader.FindActiveDialogue() != null)
                return null;
            return IsBoundBuyWindow(store, window.MainStore, previousWindow, window,
                WorldStateReader.FindActive<BuyWindow>()) ? (object)window.GetInstanceID() : null;
        }

        internal static bool IsBoundBuyWindow(object expectedStore, object windowStore,
            object previousWindow, object foregroundWindow, object snapshotWindow)
        {
            return expectedStore != null && ReferenceEquals(expectedStore, windowStore) &&
                foregroundWindow != null && !ReferenceEquals(previousWindow, foregroundWindow) &&
                ReferenceEquals(foregroundWindow, snapshotWindow);
        }

        // A target-specific signal (notably a BuyWindow) may never exist if the walk
        // stopped before dispatch. Sample the interruption until its UI is observable.
        internal static void BindPathInterruption(WorldTriggerResult result, LocomotionJob job,
            bool interact, int x, int y, Func<bool> sameField, Func<bool> sameRun,
            object previousBattle, Func<object> activeBattle, bool bossIntro = false)
        {
            var before = result.beforeSnapshot;
            var targetSignal = result.frameSignal;
            var target = result.customSettleEvaluator;
            Func<bool> dispatched = () => !ReferenceEquals(job.TriggeredEvent, null) ||
                job.PathStopReason == "BOSS_ENTER" || job.RedWildernessTouched;
            result.frameSignal = () => !dispatched() && (interact || IsPathInterruption(job.PathStopReason))
                ? new object() : targetSignal();
            result.customSettleEvaluator = (latest, deadline) =>
            {
                if (dispatched()) return target(latest, deadline);
                string reason = job.PathStopReason;
                bool battle = latest != null && IsBattleScene(latest.sceneMode);
                bool menu = latest != null && (latest.sceneMode == "char_stat" ||
                    (latest.sceneMode == "overworld" && latest.overworld != null && latest.overworld.fullMapOpen));
                bool bossDialogue = bossIntro && reason == "MODAL_OPENED" &&
                    latest != null && latest.sceneMode == "dialogue";
                if (bossDialogue || (!interact && !battle && !menu && reason != "ENCOUNTER_TRIGGERED"))
                    return target(latest, deadline);

                bool fresh = latest != null && !string.IsNullOrEmpty(before.sessionId) &&
                    latest.sessionId == before.sessionId && latest.sequence > before.sequence &&
                    WorldStateReader.IsValidStateHash(latest.stateHash) && sameRun();
                if (fresh && battle)
                {
                    var current = activeBattle();
                    if (latest.sceneMode == "battle" && current != null && !ReferenceEquals(previousBattle, current) &&
                        before.runMeta != null && latest.runMeta != null && !string.IsNullOrEmpty(before.runMeta.stageKey) &&
                        latest.runMeta.stageKey == before.runMeta.stageKey && latest.runMeta.stageNum == before.runMeta.stageNum)
                        return EvaluatePathMove(latest, deadline, true, x, y, reason, job.PathDistance, job.Detail);
                }
                else if (fresh && menu && sameField())
                    return EvaluatePathMove(latest, deadline, true, x, y, "MODAL_OPENED", job.PathDistance, job.Detail);
                else if (fresh && reason == "MODAL_OPENED" && latest.sceneMode != "store" && sameField())
                    return EvaluatePathMove(latest, deadline, true, x, y, reason, job.PathDistance, job.Detail);

                return deadline || (interact && !IsPathInterruption(reason) && !battle)
                    ? CustomSettleDecision.Unknown(500, "LOCOMOTION_UNVERIFIED",
                        "Could not verify the interruption before target dispatch.", "LOCOMOTION_UNVERIFIED", job.Detail)
                    : CustomSettleDecision.Continue();
            };
        }

        internal static void BindStoreOpening(WorldTriggerResult result, Func<object> boundBuyWindow, Func<string> detail)
        {
            result.frameSignal = boundBuyWindow;
            result.customSettleEvaluator = (latest, timedOut) =>
            {
                if (boundBuyWindow() != null && latest != null && WorldStateReader.IsValidStateHash(latest.stateHash) &&
                    latest.sceneMode == "store" && latest.storeDetail != null && latest.storeDetail.subMode == "buy")
                    return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "STORE_BUY_OPENED",
                        "Opened the shelf for the requested map store.", detail(), "BuyWindow", "STORE_BUY_OPENED");

                return timedOut
                    ? CustomSettleDecision.Unknown(500, "STORE_OPEN_BUY_UNVERIFIED",
                        "Could not verify the shelf opened for the requested map store.", "STORE_OPEN_BUY_UNVERIFIED", detail())
                    : CustomSettleDecision.Continue();
            };
        }

        private static object WithForeground(object signal)
        {
            if (signal == null) return null;
            var active = UIManager.NowActiveUI;
            var dialogue = UIManager.inst != null ? UIManager.inst.TextDialogue : null;
            return Tuple.Create(signal, active != null ? active.GetInstanceID() : 0, dialogue != null && dialogue.IsUseing);
        }

        private static object ReadPathFrameSignal(FieldSystem field, LocomotionJob job)
        {
            var current = StageSystem.instance;
            var activeUi = UIManager.NowActiveUI;
            var dialogue = UIManager.inst != null ? UIManager.inst.TextDialogue : null;
            var battle = BattleSystem.instance;
            var map = current != null && current.minimap != null ? current.minimap.TeleportMap : null;
            return Tuple.Create(job.PathStopReason, current != null ? current.Map : null,
                current != null ? Tuple.Create(Mathf.RoundToInt(current.PlayerPos.x), Mathf.RoundToInt(current.PlayerPos.y)) : null,
                activeUi != null ? activeUi.GetInstanceID() : 0,
                dialogue != null && dialogue.IsUseing, battle != null && !battle.BattleEndBool,
                Tuple.Create(field != null && ReferenceEquals(FieldSystem.instance, field) && field.BattleStartFlag,
                    field != null && IsPlayerMovementLocked(field.Playercontrol), map != null && map.isActiveAndEnabled));
        }

        private static bool HasMiniBossAfterHandler(FieldSystem field, MiniBossObject boss)
        {
            return field != null && boss != null && field.BattleAfterDelegate != null &&
                Array.Exists(field.BattleAfterDelegate.GetInvocationList(), handler =>
                    ReferenceEquals(handler.Target, boss) && handler.Method.DeclaringType == typeof(MiniBossObject) &&
                    handler.Method.Name == "BossAfter");
        }

        internal static CustomSettleDecision EvaluateBossOpeningDialogue(WorldSnapshotDto before, WorldSnapshotDto latest,
            bool boundToEntrance, string detail)
        {
            if (!boundToEntrance || before == null || latest == null || before.runMeta == null || latest.runMeta == null ||
                !WorldStateReader.IsValidStateHash(latest.stateHash) || latest.sequence <= before.sequence ||
                latest.sessionId != before.sessionId || latest.runMeta.stageKey != before.runMeta.stageKey ||
                latest.sceneMode != "dialogue" || latest.dialogue == null)
                return null;
            return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "BOSS_OPENING_DIALOGUE_READY",
                "Opened the introductory dialogue for the requested boss entrance.", detail,
                "DialogueUI", "LOCOMOTION_BOSS_DIALOGUE_OPENED");
        }

        internal static CustomSettleDecision EvaluateMapEventReward(WorldSnapshotDto latest, bool boundReward, string detail)
        {
            if (!boundReward || latest == null || !WorldStateReader.IsValidStateHash(latest.stateHash) ||
                latest.sceneMode != "reward" || latest.rewardDetail == null || latest.rewardDetail.itemCount <= 0)
                return null;
            return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "MAP_EVENT_REWARD_READY",
                "Opened a reward from the selected map event.", detail, "RewardInven", "MAP_EVENT_REWARD_READY");
        }

        internal static CustomSettleDecision EvaluateItemEventChooser(
            WorldSnapshotDto latest, bool timedOut, bool boundToTriggeredEvent, string detail)
        {
            if (boundToTriggeredEvent && latest != null && WorldStateReader.IsValidStateHash(latest.stateHash) &&
                latest.sceneMode == "select_item" && latest.selectItem != null && latest.selectItem.items.Count > 0 &&
                latest.selectItem.itemInstances.Count == latest.selectItem.items.Count)
            {
                return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "ITEM_EVENT_CHOOSER_OPENED",
                    "Opened the item chooser from the selected map chest.", detail, "SelectItemUI", "LOCOMOTION_ITEM_EVENT_CHOOSER_OPENED");
            }

            return timedOut
                ? CustomSettleDecision.Unknown(500, "ITEM_EVENT_CHOOSER_UNVERIFIED",
                    "Could not verify an item chooser from the selected map chest.", "ITEM_EVENT_CHOOSER_UNVERIFIED", detail)
                : CustomSettleDecision.Continue();
        }

        internal static CustomSettleDecision EvaluateFieldEventChooser(
            WorldSnapshotDto latest, bool timedOut, bool targetChooserOpened, string detail)
        {
            if (targetChooserOpened && latest != null && latest.stateHash != "hash_err"
                && latest.sceneMode == "field_event_select"
                && latest.fieldEventSelect != null && latest.fieldEventSelect.options != null
                && latest.fieldEventSelect.options.Count > 0)
            {
                return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_COMPLETED",
                    "Opened the field event chooser for the requested map tile.",
                    detail, "FieldEventSelect", "LOCOMOTION_FIELD_EVENT_CHOOSER_OPENED");
            }
            return timedOut
                ? CustomSettleDecision.Unknown(500, "ACTION_EVIDENCE_UNVERIFIED",
                    "Could not verify that the requested map tile opened its field event chooser.",
                    "ACTION_EVIDENCE_UNVERIFIED", detail)
                : CustomSettleDecision.Continue();
        }

        internal static CustomSettleDecision EvaluateBossTileAdvance(
            WorldSnapshotDto before, WorldSnapshotDto latest, string detail)
        {
            if (before == null || before.runMeta == null || !before.runMeta.bossClear ||
                !StageArrived(before, latest, CampForNumber(before.runMeta.stageNum + 1), before.runMeta.stageNum + 1))
                return null;

            return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_COMPLETED",
                "Entered the defeated boss tile and advanced to the next stage.",
                detail + " stage=" + before.runMeta.stageNum + "->" + latest.runMeta.stageNum,
                null, "LOCOMOTION_BOSS_EXIT_ADVANCED");
        }

        internal static CustomSettleDecision EvaluateDeadlineWalk(WorldSnapshotDto before, WorldSnapshotDto latest,
            bool timedOut, bool settled, bool sameField, int targetX, int targetY, float distance, string detail,
            bool interactionPending = false, string shortStopReason = null)
        {
            OverworldMapDto start = before == null ? null : before.overworld;
            OverworldMapDto arrived = latest == null ? null : latest.overworld;
            if (!settled || !sameField || start == null || !start.playerX.HasValue || !start.playerY.HasValue ||
                arrived == null || !arrived.playerX.HasValue || !arrived.playerY.HasValue || latest.sceneMode != "overworld" ||
                arrived.fullMapOpen || arrived.movementLocked || !WorldStateReader.IsValidStateHash(latest.stateHash) ||
                latest.sessionId != before.sessionId || latest.sequence <= before.sequence || arrived.stageKey != start.stageKey)
            {
                return timedOut
                    ? CustomSettleDecision.Unknown(500, "LOCOMOTION_UNVERIFIED",
                        "Could not verify the tile after the walk deadline.", "LOCOMOTION_UNVERIFIED", detail)
                    : CustomSettleDecision.Continue();
            }

            int finalX = arrived.playerX.Value;
            int finalY = arrived.playerY.Value;
            string tile = "(" + finalX + "," + finalY + ")";
            string mode = interactionPending ? "walk_and_interact" : "walk_path";
            bool deadline = shortStopReason == null;
            string observed = "movementMode=" + mode + " start=(" + start.playerX.Value + "," + start.playerY.Value + ")" +
                " observedTile=" + tile + " target=(" + targetX + "," + targetY + ") stopReason=" + (shortStopReason ?? "WALK_DEADLINE_REACHED");
            if (!interactionPending && finalX == targetX && finalY == targetY)
                return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_COMPLETED",
                    "Reached the requested map tile " + tile + ".", observed, null, "LOCOMOTION_TILE_REACHED");

            bool changedTile = finalX != start.playerX || finalY != start.playerY;
            var facts = new List<string> { "walk_stop_tile:" + tile, deadline ? "walk_deadline_reached" : shortStopReason };
            if (interactionPending) facts.Add("target_interaction_not_invoked");
            return new CustomSettleDecision
            {
                done = true,
                httpStatusCode = 409,
                status = CommandStatus.Failed,
                errorCode = deadline && changedTile ? "LOCOMOTION_BUDGET_EXHAUSTED" : "LOCOMOTION_TARGET_NOT_REACHED",
                message = (deadline ? "Walk deadline reached." : "Walk stopped short.") + " Verified stop at " + tile + (interactionPending
                    ? " before invoking the requested interaction."
                    : " before reaching the requested tile (" + targetX + "," + targetY + ")."),
                detail = observed,
                lifecyclePhase = "LOCOMOTION_STOPPED_SHORT",
                evidenceType = "LOCOMOTION_STOPPED_SHORT",
                effectObserved = changedTile || distance >= 0.02f,
                retryPolicy = "REOBSERVE_AND_DECIDE",
                provenFacts = facts
            };
        }

        private static string ObservedPathDetail(WorldSnapshotDto latest, int targetX, int targetY, string detail)
        {
            var map = latest != null ? latest.overworld : null;
            if (map != null && map.playerX.HasValue && map.playerY.HasValue)
                detail += " observedTile=(" + map.playerX.Value + "," + map.playerY.Value + ")";
            return detail + " target=(" + targetX + "," + targetY + ")";
        }

        internal static CustomSettleDecision EvaluatePathMove(
            WorldSnapshotDto latest, bool timedOut, bool sameField,
            int targetX, int targetY, string stopReason, float distance, string detail, bool enteredTarget = true)
        {
            if (latest != null && latest.stateHash == "hash_err") latest = null;
            if (!sameField || stopReason == "FIELD_CHANGED" || stopReason == "TARGET_CHANGED"
                || stopReason == "PLAYER_DESTROYED" || stopReason == "WALK_CANCELLED"
                || stopReason == "WALK_INTERRUPTED")
            {
                return CustomSettleDecision.Unknown(500, "LOCOMOTION_UNVERIFIED",
                    "Movement stopped without a verifiable position in the original field.", "LOCOMOTION_UNVERIFIED", detail);
            }

            if ((stopReason == "ENCOUNTER_TRIGGERED" || stopReason == "ARRIVED" || stopReason == "MODAL_OPENED"
                    || stopReason == "BLOCKED_BY_COLLISION" || stopReason == "WALK_SEGMENT_TIMEOUT")
                && latest != null && IsBattleScene(latest.sceneMode))
            {
                return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_INTERRUPTED",
                    "An encounter interrupted the walk to the requested tile.", detail, null, "LOCOMOTION_ENCOUNTER_TRIGGERED");
            }
            // Character and full-map overlays are unrelated to the requested tile.
            // Keep legitimate event, boss-dialogue and battle handoffs distinct.
            if (latest != null && (stopReason == "MODAL_OPENED" || stopReason == "ARRIVED" ||
                stopReason == "BLOCKED_BY_COLLISION" || stopReason == "WALK_SEGMENT_TIMEOUT") &&
                (latest.sceneMode == "char_stat" || (latest.sceneMode == "overworld" &&
                    latest.overworld != null && latest.overworld.fullMapOpen)))
            {
                return new CustomSettleDecision
                {
                    done = true, httpStatusCode = 409, status = CommandStatus.Failed,
                    errorCode = "LOCOMOTION_INTERRUPTED", lifecyclePhase = "LOCOMOTION_INTERRUPTED",
                    evidenceType = "LOCOMOTION_MODAL_OPENED",
                    modalType = latest.activeUiType ?? (latest.sceneMode == "char_stat" ? "CharStatV4" : "Map_Teleport"),
                    message = "A menu interrupted movement. Inspect the current position and menu before deciding what to do next.",
                    detail = ObservedPathDetail(latest, targetX, targetY, detail),
                    effectObserved = distance >= 0.02f, retryPolicy = "REOBSERVE_AND_DECIDE"
                };
            }
            if ((stopReason == "MODAL_OPENED" || stopReason == "ARRIVED")
                && latest != null && !string.IsNullOrEmpty(latest.activeUiType)
                && latest.sceneMode != "overworld" && latest.sceneMode != "field_loading")
            {
                return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_INTERRUPTED",
                    "A game interface interrupted the walk to the requested tile.",
                    ObservedPathDetail(latest, targetX, targetY, detail), latest.activeUiType, "LOCOMOTION_MODAL_OPENED");
            }
            if ((stopReason == "ARRIVED" || stopReason == "BLOCKED_BY_COLLISION" || stopReason == "WALK_SEGMENT_TIMEOUT")
                && latest != null && latest.sceneMode == "overworld" && latest.overworld != null && !latest.overworld.movementLocked
                && latest.overworld.playerX.HasValue && latest.overworld.playerY.HasValue)
            {
                int x = latest.overworld.playerX.Value;
                int y = latest.overworld.playerY.Value;
                string observed = ObservedPathDetail(latest, targetX, targetY, detail);
                if (x == targetX && y == targetY && enteredTarget)
                {
                    return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_COMPLETED",
                        "Reached the requested map tile (" + x + "," + y + ").", observed, null, "LOCOMOTION_TILE_REACHED");
                }
                if (timedOut)
                {
                    return new CustomSettleDecision
                    {
                        done = true,
                        httpStatusCode = 409,
                        status = CommandStatus.Failed,
                        errorCode = "LOCOMOTION_TARGET_NOT_REACHED",
                        message = x == targetX && y == targetY
                            ? "Stopped at the edge of the requested tile (" + x + "," + y + ") without entering its native entrance."
                            : "Stopped at (" + x + "," + y + ") before reaching (" + targetX + "," + targetY + ").",
                        detail = observed,
                        lifecyclePhase = "LOCOMOTION_STOPPED_SHORT",
                        evidenceType = "LOCOMOTION_STOPPED_SHORT",
                        effectObserved = distance >= 0.02f
                    };
                }
            }
            return timedOut
                ? CustomSettleDecision.Unknown(500, "LOCOMOTION_UNVERIFIED",
                    "The final tile or the reported interruption could not be verified.", "LOCOMOTION_UNVERIFIED", detail)
                : CustomSettleDecision.Continue();
        }
    }
}
