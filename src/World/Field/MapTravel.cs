using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        internal static Map_Teleport GetFullMap(StageSystem stage)
        {
            MiniMap mini = stage != null ? stage.minimap : null;
            Map_Teleport map = mini != null && mini.isActiveAndEnabled ? mini.TeleportMap : null;
            return map != null && map._IsInit && map.MapImages != null ? map : null;
        }

        internal static MapTravelDestinationDto ReadMapTravelDestination(StageSystem stage, int x, int y, out MiniHex marker)
        {
            marker = null;
            Map_Teleport map = GetFullMap(stage);
            MapTile[,] tiles = stage != null && stage.Map != null ? stage.Map.MapObject : null;
            if (map == null || !map.isActiveAndEnabled || tiles == null || x < 0 || y < 0 ||
                x >= map.MapImages.GetLength(0) || y >= map.MapImages.GetLength(1) ||
                x >= tiles.GetLength(0) || y >= tiles.GetLength(1)) return null;
            MiniHex point = map.MapImages[x, y];
            MapTile tile = tiles[x, y];
            if (point == null || !point.isActiveAndEnabled || !point.On || point.FalseView ||
                point.Pos.x != x || point.Pos.y != y || tile == null || !ReferenceEquals(point.MyTile, tile) ||
                point.MyImage == null || !point.MyImage.raycastTarget ||
                point.TeleportImage == null || !point.TeleportImage.activeInHierarchy) return null;
            var collider = point.GetComponent<CircleCollider2D>();
            var type = tile.Info != null ? tile.Info.Type : null;
            if (collider == null || !collider.enabled || type == null ||
                type.SpriteType == TILESPRITE.NULL || type.SpriteType == TILESPRITE.LIGHT) return null;
            if ((type.SpriteType == TILESPRITE.BATTLE || type.SpriteType == TILESPRITE.BOSS) &&
                (SaveManager.NowData == null || !SaveManager.NowData.GameOptions.FastMode)) return null;

            // Match TeleportStone.MoveTeleportPos, including landing beside buildings and bosses.
            int landingX = type is TileTypes.Boss ? x - 2 : x;
            int landingY = type is TileTypes.ItemEvent || type is TileTypes.BlockEvent || type is TileTypes.Store ? y - 1 : y;
            if (landingX < 0 || landingY < 0 || tiles[landingX, landingY] == null ||
                tiles[landingX, landingY].TileObject == null) return null;
            marker = point;
            return new MapTravelDestinationDto { x = landingX, y = landingY };
        }

        private static FieldSystem pendingMapTravelField;
        private static HexMap pendingMapTravelMap;
        private static bool nativeMapTravelActive;

        internal enum OverworldInputMode
        {
            Field,
            FullMap,
            FieldArrival
        }

        internal sealed class OverworldReadiness
        {
            internal readonly Dictionary<string, bool> Gates;
            internal readonly List<string> FailedGates;
            internal bool Ready { get { return FailedGates.Count == 0; } }

            internal OverworldReadiness(OverworldInputMode mode, Dictionary<string, bool> gates)
            {
                Gates = gates;
                FailedGates = gates.Where(gate => !gate.Value && IsRequired(mode, gate.Key))
                    .Select(gate => gate.Key).OrderBy(name => name, StringComparer.Ordinal).ToList();
            }

            private static bool IsRequired(OverworldInputMode mode, string name)
            {
                switch (name)
                {
                    case "player_visible":
                    case "player_rigidbody": case "no_movement_lock": return mode != OverworldInputMode.FullMap;
                    case "camera_settled": return mode == OverworldInputMode.FieldArrival;
                    default: return true;
                }
            }
        }

        // StageSystem.Update looks up this cell before updating the player's
        // tile. StageInit can leave a populated HexMap behind if object creation
        // fails before MiniMap.init has bound the current field.
        private static bool HexPositionReady(StageSystem stage, FieldSystem field, bool fullMapOpen)
        {
            if (fullMapOpen || stage == null || !stage.isActiveAndEnabled || stage.Map == null ||
                field == null || field.MiniMap == null) return true;
            var key = stage.StageData != null ? stage.StageData.Key : null;
            if (CampActions.IsCampStage(key) || (field.NowMap != null &&
                field.NowMap.GetComponent<KingRoomScript>() != null)) return true;
            var mini = field.MiniMap;
            var x = (int)stage.PlayerPos.x;
            var y = (int)stage.PlayerPos.y;
            var cell = GridCell(mini.MapImages, x, y);
            return cell != null && HexPositionBound(stage.Map, mini.NowMap,
                GridCell(stage.Map.MapObject, x, y), cell.MyTile);
        }

        internal static T GridCell<T>(T[,] cells, int x, int y) where T : class
        {
            return cells != null && x >= 0 && y >= 0 && x < cells.GetLength(0) && y < cells.GetLength(1)
                ? cells[x, y] : null;
        }

        internal static bool HexPositionBound(object stageMap, object miniMap, object tile, object miniTile)
        {
            return stageMap != null && tile != null && ReferenceEquals(stageMap, miniMap) && ReferenceEquals(tile, miniTile);
        }

        internal static OverworldReadiness EvaluateOverworldReadiness(OverworldInputMode mode)
        {
            bool fullMapOpen = mode == OverworldInputMode.FullMap;
            var field = FieldSystem.instance;
            var player = field != null ? field.Playercontrol : null;
            var stage = StageSystem.instance; var minimap = stage != null && stage.minimap != null ? stage.minimap : (field != null ? field.MiniMap : null);
            var fullMap = minimap != null ? minimap.TeleportMap : null;
            var camera = field != null ? field.MainCamera : null;
            var ui = UIManager.inst;
            var mapStop = fullMapOpen && minimap != null ? minimap.Stop : null;
            bool mapMatches = OverworldMapMatches(fullMapOpen, fullMap != null && fullMap.isActiveAndEnabled,
                minimap != null && minimap.MapMode, minimap != null && minimap.isActiveAndEnabled &&
                fullMap != null && fullMap._IsInit && fullMap.MapImages != null);
            bool cameraReady = camera != null && camera.isActiveAndEnabled && Camera.main == camera &&
                field.MainCamSmooth != null && field.MainCamSmooth.isActiveAndEnabled;
            bool cameraSettled = cameraReady && FieldCameraSettled(field);
            bool fadeVisible = ui == null || (ui.LoadingObejct != null && ui.LoadingObejct.activeInHierarchy) ||
                ArkFadeVisible(ui.BlackOut) || ArkFadeVisible(ui.FadeSquareAniOb) ||
                ArkFadeVisible(ui.FadeColorAni != null ? ui.FadeColorAni.gameObject : null);
            bool pending = field != null && ReferenceEquals(field, pendingMapTravelField) && StageSystem.instance != null &&
                ReferenceEquals(StageSystem.instance.Map, pendingMapTravelMap);
            if (pending && !nativeMapTravelActive && cameraSettled)
            {
                pendingMapTravelField = null;
                pendingMapTravelMap = null;
                pending = false;
            }
            return new OverworldReadiness(mode, new Dictionary<string, bool>
            {
                { "field_active", field != null && field.isActiveAndEnabled && field.Player != null && player != null },
                { "player_visible", field != null && field.Player != null && field.Player.activeInHierarchy },
                { "player_rigidbody", player != null && player.rigiedbody != null },
                { "no_don_update", player != null && !player.DonUpdate },
                { "no_delay_wait", field != null && !field.DelayWait },
                { "no_cam_stop", field != null && !field.CamStop },
                { "no_interruption", !IsOverworldInterrupted(field) },
                { "no_movement_lock", !IsPlayerMovementLocked(player, mapStop != null && mapStop.isActiveAndEnabled ? mapStop : null) },
                { "map_matches", mapMatches },
                { "hex_position_bound", HexPositionReady(stage, field, fullMapOpen) },
                { "camera_ready", cameraReady },
                { "camera_settled", cameraSettled },
                { "loop_inactive", !LoopScript.NowOn && WorldStateReader.FindActive<LoopMap>() == null },
                { "fade_invisible", !fadeVisible },
                { "no_travel_pending", !pending }
            });
        }

        internal static bool OverworldMapMatches(bool fullMapOpen, bool mapActive, bool mapMode, bool mapInitialized)
        {
            return mapActive == fullMapOpen && mapMode == fullMapOpen && (!fullMapOpen || mapInitialized);
        }

        private static bool FieldCameraSettled(FieldSystem field)
        {
            return field.MainCamera != null && field.MainCamSmooth != null &&
                (field.MainCamera.transform.localPosition - field.MainCamSmooth.SavePos).sqrMagnitude < 0.01f &&
                Quaternion.Angle(field.MainCamera.transform.rotation, field.MainCamSmooth.SaveQuater) < 2f;
        }

        private static IEnumerator ObserveNativeTravel(FieldSystem field, HexMap map, IEnumerator effect, Action onExecuted)
        {
            try
            {
                while (effect.MoveNext())
                {
                    if (onExecuted != null) { onExecuted(); onExecuted = null; }
                    yield return effect.Current;
                }
            }
            finally
            {
                if (ReferenceEquals(pendingMapTravelField, field) && ReferenceEquals(pendingMapTravelMap, map))
                    nativeMapTravelActive = false;
                var disposable = effect as IDisposable;
                if (disposable != null) disposable.Dispose();
            }
        }

        private static void StartNativeTravel(StageSystem stage, Vector2 position, Action onExecuted)
        {
            var field = FieldSystem.instance;
            pendingMapTravelField = field;
            pendingMapTravelMap = stage.Map;
            nativeMapTravelActive = true;
            field.StartCoroutine(ObserveNativeTravel(field, stage.Map, new UseItem.TeleportStone().UseEffect(position), onExecuted));
        }

        internal static bool TravelArrivalObserved(WorldSnapshotDto before, WorldSnapshotDto latest,
            int x, int y, bool sameField, bool fieldReady, bool playerAtLanding)
        {
            return latest != null && latest.sessionId == before.sessionId && latest.sceneMode == "overworld" &&
                latest.overworld != null && latest.overworld.mapReady && !latest.overworld.fullMapOpen &&
                latest.overworld.playerX == x && latest.overworld.playerY == y &&
                sameField && fieldReady && playerAtLanding;
        }

        private static WorldTriggerResult ExecuteTravelWithSettlement(WorldSnapshotDto before, StageSystem stage,
            int x, int y, string detail, string evidence, string error, Vector2 nativePosition)
        {
            var field = FieldSystem.instance;
            var map = stage.Map;
            var tile = map.MapObject[x, y].TileObject;
            var run = PlayData.TSavedata;
            bool executed = false;
            var arrival = VerifyTravelArrival(before, x, y, detail, evidence, error,
                () => executed && run != null && ReferenceEquals(run, PlayData.TSavedata),
                () => stage != null && field != null && ReferenceEquals(stage, StageSystem.instance) &&
                    ReferenceEquals(field, FieldSystem.instance) && ReferenceEquals(stage.Map, map),
                () => EvaluateOverworldReadiness(OverworldInputMode.FieldArrival),
                () => field.Player != null && tile != null
                    ? (float?)((Vector2)field.Player.transform.position - (Vector2)tile.transform.position).sqrMagnitude
                    : null);
            StartNativeTravel(stage, nativePosition, () => executed = true);
            return arrival;
        }

        private static bool TravelInteractionReady(WorldSnapshotDto snap)
        {
            switch (snap.sceneMode)
            {
                case "dialogue": case "field_event_select": case "event": case "select_buttons":
                case "select_item": case "select_skill": case "reward": case "modal_popup":
                case "store": case "event_minigame": case "enforce": case "enforce_complete":
                    return snap.decisionReadiness == "READY" && snap.availableWorldActions != null &&
                        snap.availableWorldActions.Exists(a => a != null && a.enabled && !string.IsNullOrEmpty(a.commandType));
                default: return false;
            }
        }

        internal static WorldTriggerResult VerifyTravelArrival(WorldSnapshotDto before, int x, int y,
            string detail, string evidence, string error, Func<bool> executedInRun, Func<bool> readSameField,
            Func<OverworldReadiness> readReadiness, Func<float?> readLandingDistanceSquared)
        {
            const float landingRadius = 0.5f;
            int settledFrames = 0;
            bool sameField = false;
            OverworldReadiness readiness = null;
            float? distanceSquared = null;
            var result = VerifyTransition(before, detail, evidence, error, "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest =>
            {
                bool landed = distanceSquared.HasValue && distanceSquared.Value <= landingRadius * landingRadius;
                if (!TravelArrivalObserved(before, latest, x, y, sameField, readiness != null && readiness.Ready, landed))
                {
                    settledFrames = 0;
                    return false;
                }
                return ++settledFrames >= 2;
            }, new List<string> { evidence, "landing_tile:" + x + "," + y, "field_camera_ready" });

            var verify = result.customSettleEvaluator;
            result.customSettleEvaluator = (latest, timedOut) =>
            {
                bool executed = executedInRun();
                sameField = executed && readSameField();
                if (sameField && before.sceneMode == "overworld" && before.overworld != null &&
                    latest != null && WorldStateReader.IsValidStateHash(latest.stateHash) &&
                    !string.IsNullOrEmpty(before.sessionId) && latest.sessionId == before.sessionId && latest.sequence > before.sequence &&
                    before.runMeta != null && latest.runMeta != null && !string.IsNullOrEmpty(before.runMeta.stageKey) &&
                    before.runMeta.stageKey == latest.runMeta.stageKey && before.runMeta.stageNum == latest.runMeta.stageNum &&
                    (latest.overworld == null || !latest.overworld.fullMapOpen) &&
                    (latest.sceneMode == "battle" || TravelInteractionReady(latest)))
                {
                    bool battle = latest.sceneMode == "battle";
                    string kind = evidence == "MAP_FAST_TRAVEL_ARRIVED"
                        ? (battle ? "MAP_FAST_TRAVEL_BATTLE_STARTED" : "MAP_FAST_TRAVEL_INTERACTION_OPENED")
                        : (battle ? "TELEPORT_TILE_BATTLE_STARTED" : "TELEPORT_TILE_INTERACTION_OPENED");
                    var handoff = CustomSettleDecision.Succeeded(CommandStatus.Succeeded, kind,
                        detail + " opened " + latest.sceneMode + ".", detail, latest.activeUiType, kind);
                    handoff.riskTier = "REVERSIBLE";
                    handoff.retryPolicy = "REOBSERVE_AND_DECIDE";
                    handoff.provenFacts = new List<string> { kind, "native_travel_executed", "scene:" + latest.sceneMode };
                    return handoff;
                }
                readiness = sameField ? readReadiness() : null;
                distanceSquared = sameField ? readLandingDistanceSquared() : null;
                if (latest == null || !WorldStateReader.IsValidStateHash(latest.stateHash)) settledFrames = 0;

                var decision = verify(latest, timedOut);
                if (timedOut && !decision.ok)
                {
                    var player = latest != null ? latest.overworld : null;
                    decision.openQuestions = new List<string>
                    {
                        "sameField=" + sameField,
                        "sameSession=" + (latest != null && latest.sessionId == before.sessionId),
                        "sceneMode=" + (latest != null ? latest.sceneMode : "unavailable"),
                        "mapReady=" + (player != null && player.mapReady),
                        "fullMapOpen=" + (player != null ? player.fullMapOpen.ToString() : "unavailable"),
                        "failedGates=" + (readiness != null ? "[" + string.Join(",", readiness.FailedGates) + "]" : "unavailable"),
                        "playerPos=" + (player != null && player.playerX.HasValue && player.playerY.HasValue
                            ? "(" + player.playerX.Value + "," + player.playerY.Value + ")" : "unavailable") +
                            " expected=(" + x + "," + y + ")",
                        "landingDistance=" + (distanceSquared.HasValue
                            ? Math.Sqrt(distanceSquared.Value).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                            : "unavailable") + " max=" + landingRadius.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "settledFrames=" + settledFrames + "/2"
                    };
                }
                return decision;
            };
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private static WorldTriggerResult CheckFieldTransition(WorldSnapshotDto before,
            OverworldInputMode mode = OverworldInputMode.Field)
        {
            var readiness = EvaluateOverworldReadiness(mode);
            return readiness.Ready ? null : RejectFieldTransition(before, readiness);
        }

        internal static WorldTriggerResult RejectFieldTransition(WorldSnapshotDto before, OverworldReadiness readiness)
        {
            return WorldTriggerResult.Reject(409, "FIELD_TRANSITION_PENDING",
                "Wait for the map, field camera and native transition to settle. failedGates=[" +
                string.Join(",", readiness.FailedGates) + "]", before);
        }

        private WorldTriggerResult ExecFullMap(WorldSnapshotDto before, bool open)
        {
            StageSystem stage = StageSystem.instance;
            Map_Teleport map = GetFullMap(stage);
            if (before.sceneMode != "overworld" || before.overworld == null || map == null ||
                map.isActiveAndEnabled == open)
                return WorldTriggerResult.Reject(409, "MAP_TOGGLE_UNAVAILABLE", "Full map toggle is unavailable.", before);
            var rejection = CheckFieldTransition(before, open ? OverworldInputMode.Field : OverworldInputMode.FullMap);
            if (rejection != null) return rejection;
            stage.minimap.MapModeChange();
            return VerifyFullMapToggle(before, open,
                () => ReferenceEquals(StageSystem.instance, stage) &&
                    EvaluateOverworldReadiness(open ? OverworldInputMode.FullMap : OverworldInputMode.FieldArrival).Ready);
        }

        internal static WorldTriggerResult VerifyFullMapToggle(WorldSnapshotDto before, bool open,
            Func<bool> sameStageAndInputReady)
        {
            var result = VerifyTransition(before, open ? "Open full map" : "Close full map", "MAP_TOGGLED", "MAP_TOGGLE_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest => latest.sessionId == before.sessionId &&
                    latest.sceneMode == "overworld" && latest.overworld != null &&
                    latest.overworld.fullMapOpen == open && latest.overworld.mapReady &&
                    sameStageAndInputReady());
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private WorldTriggerResult ExecMapFastTravel(WorldSnapshotDto before, CommandPayload p)
        {
            if (before.sceneMode != "overworld" || before.overworld == null || !before.overworld.fullMapOpen ||
                !p.x.HasValue || !p.y.HasValue)
                return WorldTriggerResult.Reject(409, "MAP_TRAVEL_UNAVAILABLE", "Open the full map and choose a published marker.", before);
            var rejection = CheckFieldTransition(before, OverworldInputMode.FullMap);
            if (rejection != null) return rejection;
            var shown = before.overworld.visibleTiles.Find(t => t.x == p.x.Value && t.y == p.y.Value);
            StageSystem stage = StageSystem.instance;
            MiniHex marker;
            var destination = ReadMapTravelDestination(stage, p.x.Value, p.y.Value, out marker);
            if (shown == null || shown.fastTravelDestination == null || destination == null ||
                shown.fastTravelDestination.x != destination.x || shown.fastTravelDestination.y != destination.y ||
                (before.overworld.playerX == destination.x && before.overworld.playerY == destination.y) || !marker.Master.MapMode)
                return WorldTriggerResult.Reject(409, "MAP_MARKER_UNAVAILABLE", "The displayed fast-travel marker is no longer available.", before);
            // MiniHex.OnPointerClick clears the hover state and starts TeleportStone.UseEffect.
            // Observe the same coroutine so the early map close cannot release field input.
            marker.OnPointerExit();
            return ExecuteTravelWithSettlement(before, stage, destination.x, destination.y,
                "Full map fast travel", "MAP_FAST_TRAVEL_ARRIVED", "MAP_FAST_TRAVEL_UNVERIFIED", marker.Pos);
        }

        private WorldTriggerResult ExecOverworldTeleportTile(WorldSnapshotDto before, CommandPayload p)
        {
            if (before == null || before.sceneMode != "overworld" || before.overworld == null)
            {
                return WorldTriggerResult.Reject(409, "NOT_IN_OVERWORLD", "Not currently in overworld sceneMode.", before);
            }
            if (!p.x.HasValue || !p.y.HasValue)
            {
                return WorldTriggerResult.Reject(400, "MISSING_COORDINATES", "payload.x and payload.y are required.", before);
            }
            StageSystem stage = StageSystem.instance;
            if (stage == null || stage.Map == null || stage.Map.MapObject == null)
            {
                return WorldTriggerResult.Reject(409, "STAGE_NOT_READY", "StageSystem map is unavailable.", before);
            }
            int tx = p.x.Value;
            int ty = p.y.Value;
            HexMap hex = stage.Map;
            if (tx < 0 || tx >= hex.MapObject.GetLength(0) || ty < 0 || ty >= hex.MapObject.GetLength(1))
            {
                return WorldTriggerResult.Reject(400, "OUT_OF_BOUNDS", "Target coordinates out of map bounds.", before);
            }

            VisibleTileDto targetVisible = null;
            for (int i = 0; i < before.overworld.visibleTiles.Count; i++)
            {
                VisibleTileDto vt = before.overworld.visibleTiles[i];
                if (vt.x == tx && vt.y == ty) { targetVisible = vt; break; }
            }
            if (targetVisible == null || !targetVisible.isTeleportTile)
            {
                return WorldTriggerResult.Reject(
                    409,
                    "NOT_A_TELEPORT_NODE",
                    "Fast-travel (overworld_teleport_tile) is strictly limited to revealed TeleportTile waypoints. Use overworld_move_tile or overworld_move_direction to walk.",
                    before);
            }

            MapTile tile = hex.MapObject[tx, ty];
            if (tile == null || tile.Info == null || !tile.Info.Open)
            {
                return WorldTriggerResult.Reject(409, "TELEPORT_TILE_NOT_OPEN", "Target TeleportTile is not open.", before);
            }

            var rejection = CheckFieldTransition(before);
            if (rejection != null) return rejection;
            if (before.overworld.playerX == tx && before.overworld.playerY == ty || tile.TileObject == null ||
                !(tile.Info.Type is TileTypes.TeleportTile))
                return WorldTriggerResult.Reject(409, "TELEPORT_DESTINATION_UNAVAILABLE", "Choose a different revealed waypoint.", before);

            return ExecuteTravelWithSettlement(before, stage, tx, ty, "Fast travel to waypoint",
                "TELEPORT_TILE_ARRIVED", "TELEPORT_TILE_UNVERIFIED", tile.Pos);
        }
    }
}
