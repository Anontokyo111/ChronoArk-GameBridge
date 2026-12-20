using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        // ==================== Overworld Movement, Interaction & Next Stage ====================
        // Explicit semantic separation:
        // 1. overworld_move_direction  -> movementMode=directional_walk   (true WASD physics movement via PlayerController.FixedUpdate)
        // 2. overworld_move_tile       -> movementMode=walk_path          (continuous physics walking waypoint-by-waypoint along revealed BFS path)
        // 3. overworld_interact_tile   -> movementMode=walk_and_interact  (continuous physics walk + native MonsterGuard/Unlock/EventTrigger priority)
        // 4. overworld_interact_nearby -> movementMode=interact_nearby    (native Space/F interaction with current PlayerController.Coll)
        // 5. overworld_teleport_tile   -> movementMode=fast_travel_node   (explicit native minimap fast-travel, strictly restricted to revealed TeleportTiles)

        private static bool TryParseDirectionVector(CommandPayload p, out Vector2 unitDir, out string dirLabel)
        {
            unitDir = Vector2.zero;
            dirLabel = null;
            if (!string.IsNullOrEmpty(p.direction))
            {
                string d = p.direction.Trim().ToUpperInvariant();
                switch (d)
                {
                    case "W": case "UP": case "N": case "NORTH": unitDir = Vector2.up; dirLabel = "W"; return true;
                    case "S": case "DOWN": case "SOUTH": unitDir = Vector2.down; dirLabel = "S"; return true;
                    case "A": case "LEFT": case "WEST": unitDir = Vector2.left; dirLabel = "A"; return true;
                    case "D": case "RIGHT": case "E": case "EAST": unitDir = Vector2.right; dirLabel = "D"; return true;
                    case "WA": case "AW": case "NW": case "NORTHWEST": unitDir = new Vector2(-1f, 1f).normalized; dirLabel = "NW"; return true;
                    case "WD": case "DW": case "NE": case "NORTHEAST": unitDir = new Vector2(1f, 1f).normalized; dirLabel = "NE"; return true;
                    case "SA": case "AS": case "SW": case "SOUTHWEST": unitDir = new Vector2(-1f, -1f).normalized; dirLabel = "SW"; return true;
                    case "SD": case "DS": case "SE": case "SOUTHEAST": unitDir = new Vector2(1f, -1f).normalized; dirLabel = "SE"; return true;
                    default: return false;
                }
            }
            if (p.dx.HasValue || p.dy.HasValue)
            {
                Vector2 raw = new Vector2(p.dx.GetValueOrDefault(0f), p.dy.GetValueOrDefault(0f));
                if (raw.sqrMagnitude < 0.0001f) return false;
                unitDir = raw.normalized;
                dirLabel = "(" + unitDir.x.ToString("F2") + "," + unitDir.y.ToString("F2") + ")";
                return true;
            }
            return false;
        }


        internal static bool CanPublishFieldDirectionalWalk()
        {
            FieldSystem field = FieldSystem.instance;
            PlayerController player = field != null ? field.Playercontrol : null;
            return field != null && field.Player != null && player != null && player.rigiedbody != null &&
                !IsPlayerMovementLocked(player) && !IsOverworldInterrupted(field);
        }

        private WorldTriggerResult ExecOverworldMoveDirection(WorldSnapshotDto before, CommandPayload p)
        {
            if (before == null || (before.sceneMode != "overworld" && before.sceneMode != "ark"))
            {
                return WorldTriggerResult.Reject(409, "NOT_IN_WALKABLE_SCENE", "Directional movement requires overworld or ark sceneMode (current=" + (before != null ? before.sceneMode : "null") + ").", before);
            }
            Vector2 unitDir;
            string dirLabel;
            if (!TryParseDirectionVector(p, out unitDir, out dirLabel))
            {
                return WorldTriggerResult.Reject(400, "INVALID_DIRECTION", "Provide payload.direction (W/A/S/D/NW/NE/SW/SE) or non-zero payload.dx/dy.", before);
            }
            FieldSystem fs = FieldSystem.instance;
            PlayerController pc = fs != null ? fs.Playercontrol : null;
            if (before.sceneMode == "overworld")
            {
                var rejection = CheckFieldTransition(before);
                if (rejection != null) return rejection;
            }
            else
            {
                if (fs == null || fs.Player == null || pc == null || pc.rigiedbody == null)
                    return WorldTriggerResult.Reject(409, "PLAYER_CONTROLLER_UNAVAILABLE", "FieldSystem.Playercontrol or Rigidbody2D is unavailable.", before);
                if (IsPlayerMovementLocked(pc))
                    return WorldTriggerResult.Reject(409, "PLAYER_MOVEMENT_LOCKED", "Player movement is currently locked (" + DescribeMovementLock(pc) + ").", before);
            }

            int durationMs = p.durationMs.HasValue ? Math.Max(50, Math.Min(3000, p.durationMs.Value)) : 350;
            bool stopOnTileChange = p.stopOnTileChange.GetValueOrDefault(false);
            var redTouch = CampActions.ReadRedWildernessTouch(before);
            var stage = StageSystem.instance;
            var map = stage != null ? stage.Map : null;
            var run = PlayData.TSavedata;
            var bossEntrance = ReadClearedBossEntrance(stage, before);
            StageMapChange kingRoom = fs.NowMap;
            Dialogue kingIntro = null;
            if (before.overworld != null && before.overworld.stageKey == EndgameSanctuaryActions.StageKey && run != null)
                EndgameSanctuaryActions.ReadKingBattleTarget(kingRoom, run.BossClear, out kingIntro);
            var kingBinding = kingIntro != null ? new EndgameFrameBinding(EndgameAfter(before, true)) : null;
            var masterTrigger = EndgameTrueEndingActions.MasterTrigger(fs.NowMap, before.overworld != null ? before.overworld.stageKey : null);
            var masterBinding = masterTrigger != null ? new EndgameFrameBinding(EndgameAfter(before, true)) : null;
            var masterOwner = masterBinding != null ? EndgameTrueEndingActions.ProgramMasterOwner(fs.NowMap, masterBinding.MapKey) : null;
            var job = new LocomotionJob(durationMs + 2500);
            var ark = before.sceneMode == "ark" ? WorldStateReader.FindActive<ArkCode>() : null;
            var hopeDoor = ark != null ? BindHopeDoorWalk(ark, fs) : null;
            if (redTouch != null) job.ReadRedWildernessTouched = () => redTouch != null && !redTouch.enabled;
            var walk = fs.StartCoroutine(DirectionalWalkCoroutine(stage, fs, pc, unitDir, dirLabel, durationMs, stopOnTileChange,
                job, ark, before, bossEntrance, masterTrigger, hopeDoor));
            BindWalkStop(job, fs, walk);
            if (hopeDoor != null) return SettleHopeDoorWalk(before, job, hopeDoor);
            var result = WorldTriggerResult.WithLocomotion(before, job);
            if (masterBinding != null)
            {
                result.frameSignal = () => Time.frameCount;
                result.settleThroughRequestTimeout = true;
                result.customSettleEvaluator = (latest, deadline) =>
                {
                    var after = EndgameAfter(latest, false);
                    if (!job.MasterTriggerReached)
                    {
                        if (masterBinding.Matches(after, true) && job.ImmediateConfirm && FieldReady(latest))
                            return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_MOVED",
                                "Movement observed on the SD map.", job.Detail, null, "LOCOMOTION_COMPLETED");
                        return EndgameFrameBinding.Pending(deadline, "LOCOMOTION_UNVERIFIED", "SD movement was not verified.");
                    }
                    var scene = latest != null ? latest.sceneMode : null;
                    if (masterBinding.MapKey == EndgameTrueEndingActions.UnknownSpaceKey)
                        return EndgameTrueEndingActions.EvaluateMasterEntrance(masterBinding, after, scene, deadline);
                    return EvaluateProgramMasterWalk(masterBinding, after, scene, fs, masterOwner, deadline);
                };
                return result;
            }
            if (kingBinding != null)
            {
                result.frameSignal = () => new object();
                result.settleThroughRequestTimeout = true;
                result.customSettleEvaluator = (latest, deadline) =>
                {
                    if (job.ImmediateConfirm && latest != null && latest.sessionId == before.sessionId &&
                        fs != null && fs.NowMap == kingRoom && FieldReady(latest))
                        return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_MOVED",
                            "Movement observed inside the King Room.", job.Detail, null, "LOCOMOTION_COMPLETED");
                    return EvaluateKingDialogue(kingBinding, latest, fs, kingRoom, kingIntro, deadline);
                };
                return result;
            }
            if (!CampActions.IsCampField(before) && bossEntrance == null) return result.SettleOnLegacyPath();
            result.frameSignal = () => ReadPathFrameSignal(fs, job);
            result.customSettleEvaluator = (latest, timedOut) =>
                job.ImmediateConfirm && latest != null && latest.sessionId == before.sessionId
                ? CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_MOVED",
                    "Movement observed on the field.", job.Detail, null, "LOCOMOTION_COMPLETED")
                : CustomSettleDecision.Continue();
            BindWalkTransition(result, job, run, () => stage != null && fs != null &&
                ReferenceEquals(StageSystem.instance, stage) && ReferenceEquals(stage.Map, map) &&
                ReferenceEquals(FieldSystem.instance, fs) && ReferenceEquals(fs.Playercontrol, pc),
                bossEntrance != null);
            if (redTouch != null) BindRedWildernessWalk(result, job);
            return result;
        }

        private static CustomSettleDecision EvaluateProgramMasterWalk(EndgameFrameBinding binding, EndgameFrame after,
            string scene, FieldSystem field, Behaviour originalOwner, bool deadline)
        {
            bool story = false;
            string queue = null;
            if (field != null && ReferenceEquals(field, FieldSystem.instance) && field.NowMap != null &&
                binding.Matches(after, false) && ReferenceEquals(field.NowMap, after.Map) && binding.MapKey == after.MapKey)
            {
                var owner = originalOwner;
                if (!ReferenceEquals(binding.Map, after.Map))
                {
                    owner = EndgameTrueEndingActions.ProgramMasterStoryOwner(field.NowMap, after.MapKey, scene == "battle");
                    var ui = scene == "dialogue" ? WorldStateReader.FindActiveDialogue() : null;
                    story = owner != null && (scene == "battle" || owner.isActiveAndEnabled) &&
                        EndgameTrueEndingActions.ProgramMasterStoryBound(after.MapKey, owner, scene,
                            ui != null && ui.isActiveAndEnabled ? ui._currentDialogue : null);
                }
                var battle = BattleSystem.instance;
                if (scene == "battle" && owner != null && battle != null && battle.isActiveAndEnabled &&
                    !battle.BattleEndBool && battle.MainQueueData != null)
                    queue = EndgameTrueEndingActions.BoundProgramMasterQueue(battle.MainQueueData.Key, owner, field.BattleAfterDelegate);
            }
            return EndgameTrueEndingActions.EvaluateProgramMaster(binding, after, scene, queue, story, deadline);
        }

        private IEnumerator DirectionalWalkCoroutine(
            StageSystem stage,
            FieldSystem fs,
            PlayerController pc,
            Vector2 unitDir,
            string dirLabel,
            int durationMs,
            bool stopOnTileChange,
            LocomotionJob job, ArkCode ark, WorldSnapshotDto arkSnapshot, Collider2D bossEntrance, Collider2D masterTrigger,
            HopeDoorWalk hopeDoor)
        {
            Vector2 startWorld = fs.Player.transform.position;
            Vector2 startTile = stage != null ? stage.PlayerPos : Vector2.zero;
            HexMap startMap = stage != null ? stage.Map : null;
            StageMapChange startArea = fs.NowMap;
            GameObject startPlayer = fs.Player;
            Collider2D startTarget = pc.Coll;
            bool sameInteractionTarget = true;
            bool sameGrid = true;
            bool completedNormally = false;
            float maxDisplacement = 0f;
            Vector2 lastProgressPos = startWorld;
            Vector2 lastSampledWorld = startWorld;
            float elapsed = 0f;
            float stallTime = 0f;
            float durationSec = durationMs / 1000f;
            float moveForce = GetWalkForce(pc);
            string stopReason = "DURATION_COMPLETE";

            var collisionDoors = ark != null ? ArkCollisionDoors(ark) : null;
            var playerCollider = ark != null ? pc.GetComponent<Collider2D>() : null;
            var tileEntries = new Collider2D[16];
            var entryFilter = new ContactFilter2D { useTriggers = true };
            Action stopMotion = () => StopWalkingMotion(pc, job.MasterTriggerReached);
            Action<Vector2> enterTile = position =>
            {
                if (!job.TryBeginWrite()) return;
                stage.PlayerPos = position;
                stage.UpdateMove();
            };

            try
            {
                while (elapsed < durationSec && !job.CancelRequested)
                {
                    if (IsOverworldInterrupted(fs) || IsPlayerMovementLocked(pc))
                    {
                        stopReason = (fs.BattleStartFlag || (BattleSystem.instance != null && BattleSystem.instance.gameObject.activeInHierarchy && !BattleSystem.instance.BattleEndBool))
                            ? "ENCOUNTER_TRIGGERED"
                            : "MODAL_OR_LOCK_INTERRUPTED";
                        break;
                    }

                    if (masterTrigger != null && job.ObserveMasterContact(startArea, fs.NowMap,
                        EndgameSanctuaryActions.AtKingEvent(pc, masterTrigger)))
                    {
                        stopReason = "MASTER_TRIGGER_REACHED";
                        break;
                    }
                    var door = collisionDoors != null
                        ? Array.Find(collisionDoors, candidate => NearArkCollisionDoor(candidate, playerCollider, unitDir))
                        : null;
                    if (door != null && hopeDoor != null && door == hopeDoor.target && HopeDoorStillBound(hopeDoor, fs))
                    {
                        if (TryTriggerHopeDoor(job, hopeDoor, pc, playerCollider))
                        {
                            stopReason = "HOPE_PASSAGE_TRIGGERED";
                            break;
                        }
                    }
                    else if (door != null)
                    {
                        var passage = IdentifyArkPassage(ark, door);
                        stopReason = ArkPassageBlockReason(arkSnapshot, ark, door, passage) == null
                            ? "ARK_PASSAGE_NEARBY" : "ARK_PASSAGE_BLOCKED";
                        break;
                    }
                    if (!job.TryBeginWrite(stopMotion)) break;
                    ApplyWalkingMotion(pc, unitDir, moveForce);
                    yield return new WaitForFixedUpdate();
                    elapsed += Time.fixedDeltaTime;

                    if (job.ObserveRedWildernessTouch())
                    {
                        stopReason = "RED_WILDERNESS_TRIGGERED";
                        break;
                    }
                    if (fs == null || fs.Player == null) { stopReason = "PLAYER_DESTROYED"; break; }
                    Vector2 curWorld = fs.Player.transform.position;
                    if (bossEntrance != null && bossEntrance.OverlapPoint(curWorld)) job.BossEntranceEntered = true;
                    if (fs.NowMap != startArea || (stage != null && !ReferenceEquals(stage.Map, startMap)))
                    {
                        stopReason = "FIELD_CHANGED";
                        break;
                    }
                    if (masterTrigger != null && job.ObserveMasterContact(startArea, fs.NowMap,
                        EndgameSanctuaryActions.AtKingEvent(pc, masterTrigger)))
                    {
                        stopReason = "MASTER_TRIGGER_REACHED";
                        break;
                    }
                    if (arkSnapshot.sceneMode == "overworld" && stage != null && startMap != null &&
                        ReferenceEquals(StageSystem.instance, stage) && ReferenceEquals(FieldSystem.instance, fs) &&
                        ReferenceEquals(fs.Player, startPlayer) && !job.CancelRequested &&
                        !IsPlayerMovementLocked(pc) && !IsOverworldInterrupted(fs) &&
                        curWorld != lastSampledWorld)
                    {
                        int count = Physics2D.OverlapPoint(curWorld, entryFilter, tileEntries);
                        while (count == tileEntries.Length)
                        {
                            Array.Resize(ref tileEntries, tileEntries.Length * 2);
                            count = Physics2D.OverlapPoint(curWorld, entryFilter, tileEntries);
                        }
                        SyncDirectionalTile(stage.PlayerPos, ReadNativeTileEntries(startMap.MapObject, tileEntries, count), enterTile);
                    }
                    lastSampledWorld = curWorld;
                    maxDisplacement = Mathf.Max(maxDisplacement, Vector2.Distance(startWorld, curWorld));
                    sameInteractionTarget = sameInteractionTarget && pc != null && ReferenceEquals(pc.Coll, startTarget);
                    sameGrid = sameGrid && (stage == null || stage.PlayerPos == startTile);
                    if (Vector2.Distance(curWorld, lastProgressPos) >= 0.03f)
                    {
                        lastProgressPos = curWorld;
                        stallTime = 0f;
                    }
                    else
                    {
                        stallTime += Time.fixedDeltaTime;
                        if (elapsed >= 0.22f && stallTime >= 0.22f)
                        {
                            stopReason = "BLOCKED_BY_WALL";
                            break;
                        }
                    }

                    if (stopOnTileChange && stage != null)
                    {
                        if (Mathf.RoundToInt(stage.PlayerPos.x) != Mathf.RoundToInt(startTile.x)
                            || Mathf.RoundToInt(stage.PlayerPos.y) != Mathf.RoundToInt(startTile.y))
                        {
                            stopReason = "TILE_CHANGED";
                            break;
                        }
                    }
                }
                completedNormally = !job.CancelRequested;
            }
            finally
            {
                job.ReleaseMotion();
                Vector2 endWorld = (fs != null && fs.Player != null) ? (Vector2)fs.Player.transform.position : startWorld;
                float distMoved = Vector2.Distance(startWorld, endWorld);
                string tileInfo = stage != null
                    ? ("tile=(" + Mathf.RoundToInt(startTile.x) + "," + Mathf.RoundToInt(startTile.y) + ")->(" + Mathf.RoundToInt(stage.PlayerPos.x) + "," + Mathf.RoundToInt(stage.PlayerPos.y) + ")")
                    : "hub";
                bool sameField = fs != null && pc != null && ReferenceEquals(FieldSystem.instance, fs) &&
                    ReferenceEquals(fs.Player, startPlayer) && ReferenceEquals(fs.Playercontrol, pc) &&
                    ReferenceEquals(StageSystem.instance, stage) && fs.NowMap == startArea &&
                    sameGrid && (stage == null || (ReferenceEquals(stage.Map, startMap) && stage.PlayerPos == startTile));
                bool noInterruption = sameField && !IsOverworldInterrupted(fs) && !IsPlayerMovementLocked(pc);
                string noMovement = DirectionalWalkNoMovementReason(stopReason, completedNormally, noInterruption,
                    maxDisplacement, distMoved, sameField && sameInteractionTarget && ReferenceEquals(pc.Coll, startTarget));
                job.Complete(
                    succeeded: noMovement == null,
                    immediateConfirm: distMoved >= 0.02f || stopReason == "ENCOUNTER_TRIGGERED",
                    detail: "movementMode=directional_walk dir=" + dirLabel + " dist=" + distMoved.ToString("F2") + " " + tileInfo + " stopReason=" + stopReason,
                    errorCode: noMovement,
                    httpStatusCode: noMovement != null ? 409 : 200);
            }
        }

        private static IEnumerable<MapTile> ReadNativeTileEntries(MapTile[,] map, Collider2D[] overlaps, int count)
        {
            if (map == null) yield break;
            for (int i = 0; i < count; i++)
            {
                var collider = overlaps[i];
                var entry = collider.GetComponent<PosEnter>();
                var hex = entry != null ? entry.Hex : collider.GetComponentInParent<HexTile>();
                if (hex == null || hex.PosEnter != collider || hex.Tile == null || hex.Tile.Info == null)
                    continue;
                Vector2 position = hex.Tile.Pos;
                int x = (int)position.x;
                int y = (int)position.y;
                if (x >= 0 && x < map.GetLength(0) && y >= 0 && y < map.GetLength(1) &&
                    ReferenceEquals(map[x, y], hex.Tile))
                    yield return hex.Tile;
            }
        }

        internal static void SyncDirectionalTile(Vector2 current, IEnumerable<MapTile> overlaps, Action<Vector2> enterTile)
        {
            // PosEnter and PlayerCollider use these same entrance colliders. The latter only looks
            // around the previous PlayerPos, so it cannot recover once that coordinate falls behind.
            MapTile destination = null;
            foreach (var tile in overlaps)
            {
                if (tile.Info.Type == null || tile.Info.Type.FogWall) continue;
                if (tile.Pos == current || (destination != null && !ReferenceEquals(destination, tile))) return;
                destination = tile;
            }
            // Run the native tile-entry effects only for the unambiguous tile under the player.
            if (destination != null) enterTile(destination.Pos);
        }

        private static bool SameDirectionalFieldPosition(WorldSnapshotDto before, WorldSnapshotDto after)
        {
            var start = before.overworld;
            var end = after != null ? after.overworld : null;
            bool uninterrupted;
            return start != null && end != null && before.sessionId == after.sessionId &&
                after.sceneMode == "overworld" && after.activeUiType == null && start.stageKey == end.stageKey &&
                (end.gates == null || !end.gates.TryGetValue("no_interruption", out uninterrupted) || uninterrupted) &&
                (start.playerX.HasValue && start.playerY.HasValue ||
                    !start.playerX.HasValue && !start.playerY.HasValue &&
                    start.fieldMapInstance != 0 && start.fieldMapInstance == end.fieldMapInstance &&
                    before.unitySceneName == after.unitySceneName && !end.movementLocked &&
                    after.decisionReadiness != "TRANSITIONING") &&
                start.playerX == end.playerX && start.playerY == end.playerY &&
                start.worldX.HasValue && start.worldY.HasValue && end.worldX.HasValue && end.worldY.HasValue &&
                Vector2.Distance(new Vector2(start.worldX.Value, start.worldY.Value),
                    new Vector2(end.worldX.Value, end.worldY.Value)) < 0.02f &&
                !start.fullMapOpen && !end.fullMapOpen;
        }

        private static bool IsDirectionalPhysicalBlock(string reason)
        {
            return reason == "BLOCKED_BY_WALL" || reason == "BLOCKED_BY_COLLISION";
        }

        internal static bool DirectionalWalkStateUnchanged(WorldSnapshotDto before, WorldSnapshotDto after)
        {
            return before != null && after != null && WorldStateReader.IsValidStateHash(before.stateHash) &&
                string.Equals(before.stateHash, after.stateHash, StringComparison.Ordinal);
        }

        internal static string DirectionalWalkNoMovementReason(string stopReason, bool completedNormally,
            bool noInterruption, float maxDisplacement, float endDisplacement = 0f, bool sameInteractionTarget = true)
        {
            if (!completedNormally || !noInterruption || !(endDisplacement < 0.02f)) return null;
            // Coll is only the latest EventObject overlap. Check physical stalls against the
            // existing progress threshold even when the overlap changed during physics sampling.
            if (IsDirectionalPhysicalBlock(stopReason)) return maxDisplacement < 0.03f ? stopReason : null;
            if (!sameInteractionTarget || !(maxDisplacement < 0.02f)) return null;
            if (stopReason == "ARK_PASSAGE_NEARBY" || stopReason == "ARK_PASSAGE_BLOCKED") return stopReason;
            return stopReason == "DURATION_COMPLETE" ? "NO_MOVEMENT" : null;
        }
    }
}
