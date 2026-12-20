using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        private WorldTriggerResult ExecInteractTile(WorldSnapshotDto before, CommandPayload p)
        {
            var visible = before.overworld != null
                ? before.overworld.visibleTiles.Find(t => t.x == p.x && t.y == p.y) : null;
            if (visible != null && WorldStateReader.IsWalkOnlyTile(visible.tileType))
                return WorldTriggerResult.Reject(409, visible.tileType == "TeleportTile"
                    ? "TELEPORT_TILE_REQUIRES_WALK" : "TILE_REQUIRES_WALK",
                    "Walk onto this tile using overworld_move_tile.", before);
            return ExecOverworldMoveOrInteract(before, p, interact: true);
        }

        private WorldTriggerResult ExecOverworldMoveOrInteract(WorldSnapshotDto before, CommandPayload p, bool interact,
            string moveCommand = "overworld_move_tile")
        {
            if (before == null || before.sceneMode != "overworld" || before.overworld == null)
            {
                return WorldTriggerResult.Reject(409, "NOT_IN_OVERWORLD", "Not currently in overworld sceneMode (current=" + (before != null ? before.sceneMode : "null") + ").", before);
            }
            if (!p.x.HasValue || !p.y.HasValue)
            {
                return WorldTriggerResult.Reject(400, "MISSING_COORDINATES", "payload.x and payload.y are required.", before);
            }

            StageSystem stage = StageSystem.instance;
            FieldSystem fs = FieldSystem.instance;
            PlayerController pc = fs != null ? fs.Playercontrol : null;
            if (stage == null || stage.Map == null || stage.Map.MapObject == null)
            {
                return WorldTriggerResult.Reject(409, "STAGE_NOT_READY", "StageSystem map is unavailable.", before);
            }

            var rejection = CheckFieldTransition(before);
            if (rejection != null) return rejection;

            int tx = p.x.Value;
            int ty = p.y.Value;
            Collider2D facility = null;
            if (!interact && (p.optionLabel != null || moveCommand == EndgameTrueEndingActions.PortalEnter))
            {
                var approach = before.availableWorldActions.Find(action => action.enabled &&
                    action.commandType == moveCommand && action.campApproach != null &&
                    Equals(action.payload["optionLabel"], p.optionLabel) &&
                    Equals(action.payload["x"], tx) && Equals(action.payload["y"], ty));
                if (approach == null || !approach.campApproach.isActiveAndEnabled)
                    return WorldTriggerResult.Reject(409, "CAMP_FACILITY_UNAVAILABLE",
                        "The requested camp approach is not available from the current field.", before);
                facility = approach.campApproach;
            }
            HexMap hex = stage.Map;
            int w = hex.MapObject.GetLength(0);
            int h = hex.MapObject.GetLength(1);
            if (tx < 0 || tx >= w || ty < 0 || ty >= h)
            {
                return WorldTriggerResult.Reject(400, "OUT_OF_BOUNDS", "Target coordinates out of map bounds.", before);
            }

            // Strictly verify target tile is in player-visible reachable set (no fog teleporting!).
            VisibleTileDto targetVisible = null;
            var revealedSet = new HashSet<long>();
            var walkableSet = new HashSet<long>();
            for (int i = 0; i < before.overworld.visibleTiles.Count; i++)
            {
                VisibleTileDto vt = before.overworld.visibleTiles[i];
                long k = WorldStateReader.PackCoord(vt.x, vt.y);
                revealedSet.Add(k);
                if (vt.walkable) walkableSet.Add(k);
                if (vt.x == tx && vt.y == ty) targetVisible = vt;
            }
            if (targetVisible == null || !targetVisible.reachable)
            {
                return WorldTriggerResult.Reject(409, "TILE_NOT_REACHABLE", "Tile (" + tx + "," + ty + ") is not revealed or not reachable along revealed walkable tiles.", before);
            }
            if (!interact && !targetVisible.walkable)
            {
                return WorldTriggerResult.Reject(409, "TILE_NOT_WALKABLE", "Tile (" + tx + "," + ty + ") is not walkable; use overworld_interact_tile instead.", before);
            }

            MapTile targetTile = hex.MapObject[tx, ty];
            bool isBossTile = (stage.BossTile != null && ReferenceEquals(stage.BossTile, targetTile))
                || (targetTile != null && targetTile.Info != null && targetTile.Info.Type is TileTypes.Boss);
            TempSaveData run = PlayData.TSavedata;
            bool clearedBossTile = isBossTile && run != null && run.BossClear;
            if (interact && clearedBossTile)
            {
                return WorldTriggerResult.Reject(409, "CLEARED_BOSS_TILE_REQUIRES_WALK",
                    "Walk into the defeated boss tile using overworld_move_tile.", before);
            }
            EventObject eventSource = !interact ? null : isBossTile
                ? targetTile.TileEventObject : WorldStateReader.ReadTileEvent(targetTile);
            bool sanctuary = before.overworld.stageKey == EndgameSanctuaryActions.StageKey;
            var sanctuaryFrame = interact && sanctuary ? EndgameAfter(before, true) : null;
            bool kingEntrance = interact && EndgameSanctuaryActions.IsKingEntranceTile(
                before.overworld.stageKey, isBossTile, targetVisible.tileType);
            StageMapChange kingRoom = null;
            Collider2D kingTrigger = kingEntrance ? EndgameSanctuaryActions.ReadKingEntrance(sanctuaryFrame,
                targetTile, fs.NowMap, run == null || run.BossClear, out kingRoom) : null;
            if (kingEntrance && (!targetVisible.endgameInteractable || kingTrigger == null))
                return EndgameUnavailable(before);
            bool sanctuaryChest = sanctuaryFrame != null &&
                (targetVisible.sanctuaryChest != null || EndgameSanctuaryActions.ChestComponent(eventSource) != null);

            if (interact)
            {
                if (!isBossTile && (!WorldStateReader.IsTileEventVisible(eventSource) ||
                    eventSource.BUseless || !targetVisible.hasInteractable || targetVisible.interactableUsed))
                {
                    return WorldTriggerResult.Reject(409, "NO_ACTIVE_INTERACTABLE", "Tile (" + tx + "," + ty + ") has no active interactable.", before);
                }
            }

            if (interact && !isBossTile && targetVisible.requiresKey && !targetVisible.guardedByMonster &&
                !FieldItemEventActions.HasBackpackItem(GDEItemKeys.Item_Misc_Item_Key, 1))
                return WorldTriggerResult.Reject(409, "TILE_KEY_REQUIRED", "This tile requires a key.", before);

            Collider2D interactionPoint = null;
            if (sanctuaryChest)
            {
                if (!targetVisible.endgameInteractable) return EndgameUnavailable(before);
                interactionPoint = EndgameSanctuaryActions.ChestWalkTarget(sanctuaryFrame, targetTile,
                    EndgameSanctuaryActions.KeyCount());
            }
            if (kingEntrance) interactionPoint = kingTrigger;
            if ((sanctuaryChest || kingEntrance) && (interactionPoint == null || !interactionPoint.isActiveAndEnabled))
                return EndgameUnavailable(before);

            int sx = before.overworld.playerX.HasValue ? before.overworld.playerX.Value : Mathf.RoundToInt(stage.PlayerPos.x);
            int sy = before.overworld.playerY.HasValue ? before.overworld.playerY.Value : Mathf.RoundToInt(stage.PlayerPos.y);
            if (!interact && !clearedBossTile && facility == null && sx == tx && sy == ty)
            {
                return WorldTriggerResult.Reject(409, "TARGET_IS_CURRENT_TILE", "The player is already on the requested tile.", before);
            }

            List<MapTile> path = FindPath(hex, sx, sy, tx, ty, revealedSet, walkableSet);
            if (path == null || path.Count == 0)
            {
                return WorldTriggerResult.Reject(409, "NO_PATH", "No valid revealed path from (" + sx + "," + sy + ") to (" + tx + "," + ty + ").", before);
            }

            // Build walkable waypoint list (if interacting with a non-walkable tile, stop at the adjacent walkable tile).
            var waypoints = new List<MapTile>();
            for (int i = 0; i < path.Count; i++)
            {
                MapTile step = path[i];
                bool isLast = (i == path.Count - 1);
                bool stepWalkable = step.Info != null && WorldStateReader.IsWalkableTile(step.Info.Type);
                if (isLast && interact && !stepWalkable && interactionPoint == null)
                {
                    break;
                }
                waypoints.Add(step);
            }

            Collider2D bossEntrance = clearedBossTile && targetTile != null && targetTile.HexTileComponent != null
                ? targetTile.HexTileComponent.PosEnter : null;
            if (clearedBossTile && (bossEntrance == null || !bossEntrance.enabled || !bossEntrance.gameObject.activeInHierarchy))
            {
                return WorldTriggerResult.Reject(409, "BOSS_TILE_ENTRANCE_UNAVAILABLE",
                    "The native entrance collider for the defeated boss tile is unavailable.", before);
            }

            int maxWalkMs = Math.Max(3000, Math.Min(14000, (waypoints.Count + (facility != null ? 2 : 1)) * 1400));
            var job = new LocomotionJob(maxWalkMs, allowRequestedWalkBudget: !clearedBossTile && facility == null);
            job.CampFacilityApproach = facility != null;
            var player = fs.Player;
            Func<bool> sameFieldBinding = () => stage != null && fs != null && player != null &&
                ReferenceEquals(StageSystem.instance, stage) && ReferenceEquals(FieldSystem.instance, fs) &&
                ReferenceEquals(stage.Map, hex) && ReferenceEquals(fs.Player, player) &&
                ReferenceEquals(PlayData.TSavedata, run);
            job.ExpectedEvent = eventSource;
            job.BoundInteractionPoint = interactionPoint;
            if (sanctuaryChest || kingEntrance)
            {
                job.AtBoundInteraction = () =>
                {
                    if (!sameFieldBinding() || !ReferenceEquals(fs.Playercontrol, pc) ||
                        interactionPoint == null || !interactionPoint.isActiveAndEnabled ||
                        hex.MapObject == null || tx >= hex.MapObject.GetLength(0) || ty >= hex.MapObject.GetLength(1))
                        return false;
                    bool reached = kingEntrance ? EndgameSanctuaryActions.AtKingEvent(pc, kingTrigger) :
                        targetTile.HexTileComponent != null && EndgameSanctuaryActions.AtBoundContact(
                            interactionPoint, targetTile.HexTileComponent.PosEnter,
                            interactionPoint.OverlapPoint(player.transform.position));
                    if (!EndgameSanctuaryActions.AtBoundContact(targetTile, hex.MapObject[tx, ty], reached)) return false;
                    if (!kingEntrance) return true;
                    StageMapChange destination;
                    return EndgameSanctuaryActions.ReadKingEntrance(sanctuaryFrame, targetTile, fs.NowMap,
                            run.BossClear, out destination) == kingTrigger && destination == kingRoom;
                };
            }
            EndgameSanctuaryActions.ChestProbe chestProbe = null;
            if (sanctuaryChest)
            {
                job.InteractBoundTarget = source =>
                {
                    chestProbe = OpenSanctuaryChest(sanctuaryFrame, source, job.AtBoundInteraction);
                    return chestProbe != null;
                };
            }
            var miniBoss = isBossTile && eventSource != null ? eventSource.MainBaseEventObject as MiniBossObject : null;
            bool expectsInquisitorIntro = interact && isBossTile && run != null && run.TheInquisition &&
                SaveManager.NowData != null && !SaveManager.NowData.storydata.JohanQuestClear;
            bool miniBossWasBound = HasMiniBossAfterHandler(fs, miniBoss);
            if (!sanctuaryChest && !isBossTile && eventSource != null &&
                (!(eventSource.MainBaseEventObject is FieldStore) || eventSource.Monster || eventSource.Lock))
            {
                EventObject source = eventSource;
                job.ItemEventProbe = new ItemEventReceiptProbe(before, source, () =>
                    stage != null && fs != null && player != null && run != null &&
                    ReferenceEquals(StageSystem.instance, stage) && ReferenceEquals(FieldSystem.instance, fs) &&
                    ReferenceEquals(PlayData.TSavedata, run) && ReferenceEquals(fs.Player, player) &&
                    ReferenceEquals(stage.Map, hex) && hex.MapObject != null &&
                    tx < hex.MapObject.GetLength(0) && ty < hex.MapObject.GetLength(1) &&
                    ReferenceEquals(hex.MapObject[tx, ty], targetTile) &&
                    ReferenceEquals(WorldStateReader.ReadTileEvent(targetTile), source));
            }
            var redTouch = !interact ? CampActions.ReadRedWildernessTouch(before) : null;
            if (redTouch != null) job.ReadRedWildernessTouched = () => redTouch != null && !redTouch.enabled;
            // Older bridge builds skipped Stage1Events.Boss and its battle-after callback.
            if (clearedBossTile && ReferenceEquals(stage.BossTile, targetTile))
            {
                var source = targetTile.TileEventObject;
                var boss = ReadTimeShadeBoss(source);
                if (boss != null && boss.Save != null && !boss.BossClear && job.TryBeginWrite())
                    boss.BossAfter();
                var campBoss = source != null ? source.MainBaseEventObject as MiniBossObject : null;
                if (campBoss != null && campBoss.Save != null && !campBoss.BossClear &&
                    IsCampBossStage(before.overworld.stageKey) && job.TryBeginWrite())
                    campBoss.BossAfter();
            }
            if (job.CancelRequested)
            {
                job.Complete(false, false, null);
                return WorldTriggerResult.WithLocomotion(before, job);
            }
            var previousBattle = BattleSystem.instance;
            var walk = fs.StartCoroutine(WalkPathCoroutine(
                stage,
                fs,
                pc,
                sx,
                sy,
                tx,
                ty,
                waypoints,
                interact ? targetTile : null,
                interact && isBossTile && !kingEntrance,
                targetVisible.interactableName ?? targetVisible.tileType,
                bossEntrance,
                facility,
                job,
                sameFieldBinding));
            BindWalkStop(job, fs, walk);
            job.ReadStoppedGrid = () =>
            {
                if (!sameFieldBinding() || !job.PathStoppedAt.HasValue) return null;
                int x = Mathf.RoundToInt(stage.PlayerPos.x), y = Mathf.RoundToInt(stage.PlayerPos.y);
                bool boundExit = clearedBossTile && job.Succeeded && !job.DeadlineReached &&
                    ReferenceEquals(stage.BossTile, targetTile) && ReferenceEquals(fs.Playercontrol, pc) &&
                    run.BossClear && x == tx && y == ty && ReadClearedBossDoor(before) != null;
                return ObserveStoppedGrid(ref job.PathStoppedAt, player.transform.position, x, y, boundExit);
            };
            var result = WorldTriggerResult.WithLocomotion(before, job);
            result.frameSignal = () => ReadPathFrameSignal(fs, job);
            if (facility != null)
                result.frameSignal = () => Tuple.Create(ReadPathFrameSignal(fs, job), CampActions.IsAtFacility(pc, facility));
            if (sanctuaryChest)
            {
                result.frameSignal = () => new object();
                result.customSettleEvaluator = (latest, deadline) => chestProbe != null
                    ? EvaluateSanctuaryChest(chestProbe, eventSource, latest, deadline)
                    : EndgameFrameBinding.Pending(deadline, "SANCTUARY_CHEST_UNVERIFIED",
                        "The walk did not invoke the bound chest.");
            }
            else if (kingEntrance)
            {
                var binding = new EndgameFrameBinding(sanctuaryFrame);
                result.settleThroughRequestTimeout = true;
                result.frameSignal = () => new object();
                result.customSettleEvaluator = (latest, deadline) =>
                    EndgameSanctuaryActions.EvaluateKingOpening(binding, EndgameAfter(latest, FieldReady(latest)),
                        kingRoom, sameFieldBinding() ? fs.NowMap : null, latest != null ? latest.sceneMode : null, null, deadline);
            }
            else if (job.ItemEventProbe != null)
            {
                ItemEventReceiptProbe probe = job.ItemEventProbe;
                result.frameCleanup = probe.Detach;
                result.frameSignal = () => WithForeground(probe.Signal(job.TriggeredEvent));
                // Native event entrances can fade out before dispatching their callback.
                result.settleThroughRequestTimeout = true;
                result.customSettleEvaluator = (latest, timedOut) =>
                    probe.Evaluate(job.TriggeredEvent, latest, timedOut, job.Detail, tileInteraction: true);
            }
            else if (!isBossTile && eventSource != null && eventSource.MainBaseEventObject is FieldStore &&
                !eventSource.Monster && !eventSource.Lock)
            {
                EventObject source = eventSource;
                FieldStore store = (FieldStore)source.MainBaseEventObject;
                BuyWindow previousWindow = WorldStateReader.FindActive<BuyWindow>();
                BindStoreOpening(result, () => ReadBoundBuyWindow(store, previousWindow,
                    sameFieldBinding() && ReferenceEquals(job.TriggeredEvent, source) &&
                    ReferenceEquals(targetTile.TileEventObject, source) && ReferenceEquals(source.MainBaseEventObject, store)),
                    () => job.Detail);
            }
            else if (interact && isBossTile)
            {
                result.settleThroughRequestTimeout = true;
                result.customSettleEvaluator = (latest, timedOut) =>
                {
                    if (expectsInquisitorIntro && latest != null && latest.sceneMode == "dialogue")
                    {
                        bool sameField = ReferenceEquals(PlayData.TSavedata, run) &&
                            ReferenceEquals(FieldSystem.instance, fs) && ReferenceEquals(StageSystem.instance, stage) &&
                            ReferenceEquals(stage.Map, hex);
                        bool invokedBoss = job.PathStopReason == "BOSS_ENTER" ||
                            (job.PathStopReason == "MODAL_OPENED" && !miniBossWasBound &&
                                eventSource != null && ReferenceEquals(targetTile.TileEventObject, eventSource) &&
                                HasMiniBossAfterHandler(fs, miniBoss));
                        var opening = EvaluateBossOpeningDialogue(before, latest,
                            sameField && invokedBoss && IsJohanQuestDialogue("JohanStory_2"),
                            ObservedPathDetail(latest, tx, ty, job.Detail));
                        if (opening != null) return opening;
                    }
                    if (job.ImmediateConfirm)
                        return EvaluatePathMove(latest, timedOut, IsBattleScene(latest != null ? latest.sceneMode : null)
                            ? ReferenceEquals(PlayData.TSavedata, run) : sameFieldBinding(),
                            tx, ty, job.PathStopReason, job.PathDistance, job.Detail);
                    bool started = job.PathStopReason == "BOSS_ENTER" && job.BossBattleStarted &&
                        ReferenceEquals(PlayData.TSavedata, run) && latest != null &&
                        latest.sessionId == before.sessionId && latest.runMeta != null && before.runMeta != null &&
                        latest.runMeta.stageKey == before.runMeta.stageKey;
                    if (started && latest.sceneMode == "battle" && WorldStateReader.IsValidStateHash(latest.stateHash))
                        return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "BOSS_BATTLE_ENTERED",
                            "Entered the battle from the requested boss tile.", job.Detail, null, "LOCOMOTION_BOSS_BATTLE_ENTERED");
                    return timedOut
                        ? CustomSettleDecision.Unknown(500, "BOSS_ENTRY_UNVERIFIED", "Could not verify the boss battle from the requested tile.",
                            "BOSS_ENTRY_UNVERIFIED", job.Detail)
                        : CustomSettleDecision.Continue();
                };
            }
            else if (!interact)
            {
                result.customSettleEvaluator = (latest, timedOut) =>
                {
                    if (facility != null)
                        return EvaluateCampApproach(latest, timedOut, sameFieldBinding(),
                            job.PathStopReason == "CAMP_FACILITY_REACHED" && CampActions.IsAtFacility(pc, facility),
                            job.PathDistance, job.Detail);
                    return EvaluatePathMove(latest, timedOut, sameFieldBinding(), tx, ty, job.PathStopReason,
                        job.PathDistance, job.Detail, !clearedBossTile || job.BossEntranceReached);
                };
                BindWalkTransition(result, job, run, sameFieldBinding, clearedBossTile,
                    moveCommand == EndgameTrueEndingActions.PortalEnter);
            }
            if (redTouch != null) BindRedWildernessWalk(result, job);
            BindPathInterruption(result, job, interact, tx, ty, sameFieldBinding,
                () => run != null && ReferenceEquals(PlayData.TSavedata, run), previousBattle,
                () =>
                {
                    var battle = BattleSystem.instance;
                    return battle != null && battle.isActiveAndEnabled && !battle.BattleEndBool ? battle : null;
                }, expectsInquisitorIntro);
            return result;
        }
    }
}
