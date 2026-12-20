using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        // Releasing native input can trigger a scene change, encounter or UI before the
        // next frame. A path computed for the old player must never click through it.
        internal static string InteractionStopReason(bool cancelled, bool sameTarget, bool encounter, bool blocked)
        {
            if (cancelled) return "WALK_CANCELLED";
            if (encounter) return "ENCOUNTER_TRIGGERED";
            if (!sameTarget) return "TARGET_CHANGED";
            return blocked ? "MODAL_OPENED" : null;
        }

        private static bool IsPathInterruption(string reason)
        {
            return reason == "ENCOUNTER_TRIGGERED" || reason == "MODAL_OPENED";
        }

        private static Vector2 BlockingNormal(PlayerController player, Vector2 forward)
        {
            if (player.rigiedbody == null) return Vector2.zero;
            var contacts = new ContactPoint2D[16];
            int count = player.rigiedbody.GetContacts(contacts);
            Vector2 normal = Vector2.zero;
            for (int i = 0; i < count; i++)
                if (Vector2.Dot(contacts[i].normal, forward) < Vector2.Dot(normal, forward))
                    normal = contacts[i].normal;
            return normal;
        }

        private static IEnumerator WalkPathCoroutine(
            StageSystem stage,
            FieldSystem fs,
            PlayerController pc,
            int sx,
            int sy,
            int tx,
            int ty,
            List<MapTile> waypoints,
            MapTile interactTile,
            bool isBossTile,
            string interactLabel,
            Collider2D bossEntrance,
            Collider2D facility,
            LocomotionJob job,
            Func<bool> sameFieldBinding)
        {
            var originalMap = stage.Map;
            string modeLabel = interactTile != null ? "walk_and_interact" : "walk_path";
            Vector2 startWorld = fs.Player.transform.position;
            float moveForce = GetWalkForce(pc);
            Action stopMotion = () => StopWalkingMotion(pc);
            string stopReason = "ARRIVED";
            bool stoppedNormally = false;
            int detours = 0, passed = 0, segment = 0;

            try
            {
                bool approachFacility = facility != null;
                bool facilityIsTouch = approachFacility && facility.GetComponent<TouchEvent>() != null;
                int segmentCount = waypoints.Count + (approachFacility ? 1 : 0);
                for (int i = 0; i < segmentCount && !job.CancelRequested; i++)
                {
                    bool facilitySegment = i == waypoints.Count;
                    segment = i + 1;
                    MapTile wp = waypoints[Math.Min(i, waypoints.Count - 1)];
                    if (wp == null) continue;
                    int wx = Mathf.RoundToInt(wp.Pos.x);
                    int wy = Mathf.RoundToInt(wp.Pos.y);
                    bool isFinalWp = (i == segmentCount - 1);

                    // Skip start tile if we're already standing on it and there are more waypoints.
                    if (i == 0 && !isFinalWp && Mathf.RoundToInt(stage.PlayerPos.x) == wx && Mathf.RoundToInt(stage.PlayerPos.y) == wy)
                    {
                        continue;
                    }

                    bool enteringBoss = isFinalWp && bossEntrance != null;
                    bool enteringBoundInteraction = isFinalWp && job.AtBoundInteraction != null;
                    if (enteringBoundInteraction && job.BoundInteractionPoint == null)
                    {
                        stopReason = "TARGET_CHANGED";
                        break;
                    }
                    if (facilitySegment && (facility == null || !facility.isActiveAndEnabled))
                    {
                        stopReason = "TARGET_CHANGED";
                        break;
                    }
                    Vector2 targetWorld = facilitySegment ? CampActions.FacilityWalkPoint(facility, fs.Player.transform.position) : enteringBoss
                        ? (Vector2)bossEntrance.bounds.center
                        : enteringBoundInteraction ? (Vector2)job.BoundInteractionPoint.bounds.center
                            : GetTileCenterWorldPos(stage, wp, fs.Player.transform.position);
                    var steering = new WaypointSteering(forward => BlockingNormal(pc, forward));
                    float wpElapsed = 0f;
                    float arrivalRadius = isFinalWp ? 0.35f : 0.65f;
                    bool reachedWaypoint = false;

                    while (wpElapsed < 2.8f && !job.CancelRequested)
                    {
                        if (!sameFieldBinding() || pc == null || !ReferenceEquals(fs.Playercontrol, pc))
                        {
                            stopReason = "FIELD_CHANGED";
                            break;
                        }
                        if ((approachFacility && (facility == null || !facility.isActiveAndEnabled)) ||
                            (enteringBoss && (bossEntrance == null || !bossEntrance.isActiveAndEnabled)) ||
                            (enteringBoundInteraction && (job.BoundInteractionPoint == null || !job.BoundInteractionPoint.isActiveAndEnabled)))
                        {
                            stopReason = "TARGET_CHANGED";
                            break;
                        }
                        if (enteringBoss && bossEntrance.OverlapPoint(fs.Player.transform.position))
                        {
                            job.BossEntranceEntered = true;
                        }
                        if (IsOverworldInterrupted(fs) || IsPlayerMovementLocked(pc))
                        {
                            stopReason = (fs.BattleStartFlag || (BattleSystem.instance != null && BattleSystem.instance.gameObject.activeInHierarchy && !BattleSystem.instance.BattleEndBool))
                                ? "ENCOUNTER_TRIGGERED"
                                : "MODAL_OPENED";
                            break;
                        }
                        if (approachFacility && !facilityIsTouch && CampActions.IsAtFacility(pc, facility))
                        {
                            stopReason = "CAMP_FACILITY_REACHED";
                            break;
                        }

                        Vector2 curPos = fs.Player.transform.position;
                        Vector2 toTarget = targetWorld - curPos;
                        float dist = toTarget.magnitude;
                        bool onTargetTile = Mathf.RoundToInt(stage.PlayerPos.x) == wx && Mathf.RoundToInt(stage.PlayerPos.y) == wy;
                        bool plainMove = isFinalWp && !facilitySegment && !enteringBoss && interactTile == null;
                        bool arrived = enteringBoundInteraction ? job.AtBoundInteraction() :
                            enteringBoss ? job.BossEntranceEntered && dist <= arrivalRadius :
                            dist <= arrivalRadius || (onTargetTile && (dist <= 0.85f || (plainMove && steering.Attempts > 0)));
                        if (!facilitySegment && arrived)
                        {
                            reachedWaypoint = true;
                            if (enteringBoss) job.BossEntranceReached = true;
                            break;
                        }

                        bool through = !facilitySegment && !isFinalWp;
                        Vector2 direction;
                        int previousAttempts = steering.Attempts;
                        var step = steering.Next(curPos, targetWorld, Time.fixedDeltaTime,
                            onTargetTile && through, out direction);
                        detours += steering.Attempts - previousAttempts;
                        if (step == WaypointSteering.Step.Pass)
                        {
                            passed++;
                            reachedWaypoint = true;
                            break;
                        }
                        if (step == WaypointSteering.Step.Blocked)
                        {
                            stopReason = "BLOCKED_BY_COLLISION";
                            break;
                        }
                        if (!job.TryBeginWrite(stopMotion)) break;
                        ApplyWalkingMotion(pc, direction, moveForce);
                        yield return new WaitForFixedUpdate();
                        wpElapsed += Time.fixedDeltaTime;

                        if (fs == null || fs.Player == null) { stopReason = "PLAYER_DESTROYED"; break; }
                    }

                    if (stopReason == "ARRIVED" && !reachedWaypoint)
                    {
                        stopReason = job.CancelRequested ? "WALK_CANCELLED" : "WALK_SEGMENT_TIMEOUT";
                    }
                    if (stopReason != "ARRIVED") break;
                }

                job.ReleaseMotion();

                if (job.CancelRequested && stopReason == "ARRIVED")
                {
                    stopReason = "WALK_CANCELLED";
                }

                if (stopReason == "ARRIVED" && interactTile != null)
                {
                    // Bound interactions already have a physics witness. Dispatch before native
                    // Update can auto-trigger a collision event after movement releases input.
                    if (job.AtBoundInteraction == null && !IsOverworldInterrupted(fs)) yield return null;
                    bool sameTarget = sameFieldBinding() && pc != null && ReferenceEquals(fs.Playercontrol, pc)
                        && originalMap.MapObject != null && tx >= 0 && ty >= 0
                        && tx < originalMap.MapObject.GetLength(0) && ty < originalMap.MapObject.GetLength(1)
                        && ReferenceEquals(originalMap.MapObject[tx, ty], interactTile);
                    bool encounter = fs != null && fs.BattleStartFlag || BattleSystem.instance != null
                        && BattleSystem.instance.gameObject.activeInHierarchy && !BattleSystem.instance.BattleEndBool;
                    var fullMap = sameTarget && stage.minimap != null ? stage.minimap.TeleportMap : null;
                    bool blocked = sameTarget && (IsOverworldInterrupted(fs) || IsPlayerMovementLocked(pc)
                        || fullMap != null && fullMap.isActiveAndEnabled || WorldStateReader.FindActive<CharStatV4>() != null);
                    string interruption = InteractionStopReason(job.CancelRequested, sameTarget, encounter, blocked);
                    if (interruption != null)
                        stopReason = interruption;
                    else
                    {
                        // CRITICAL: On an uncleared Boss/MiniBoss tile, ALWAYS trigger BossEnterFunc() first!
                        // Never fire the tile's EventObject (NextStage exit portal) before the Stage Boss is defeated.
                        bool bossAlreadyDefeated = isBossTile && PlayData.TSavedata != null && PlayData.TSavedata.BossClear;
                        if (bossAlreadyDefeated)
                        {
                            stopReason = "BOSS_ALREADY_DEFEATED";
                        }
                        else if (isBossTile && !stage.ClearMap)
                        {
                            var source = interactTile.TileEventObject;
                            if (!ReferenceEquals(source, job.ExpectedEvent))
                            {
                                stopReason = "TARGET_CHANGED";
                                stoppedNormally = true;
                                yield break;
                            }
                            var boss = ReadTimeShadeBoss(source);
                            var campBoss = source != null ? source.MainBaseEventObject as MiniBossObject : null;
                            if (!job.TryBeginWrite()) yield break;
                            if (boss != null)
                                boss.Boss();
                            else if (campBoss != null)
                                campBoss.Boss();
                            else
                                stage.BossEnterFunc();
                            job.BossBattleStarted = fs.BattleStartFlag;
                            stopReason = "BOSS_ENTER";
                        }
                        else if (job.ExpectedEvent != null)
                        {
                            EventObject triggeredEvent = WorldStateReader.ReadTileEvent(interactTile);
                            if (!WorldStateReader.IsTileEventVisible(triggeredEvent) || triggeredEvent.BUseless ||
                                !ReferenceEquals(job.ExpectedEvent, triggeredEvent) ||
                                (job.AtBoundInteraction != null && (triggeredEvent.Stop || !job.AtBoundInteraction())) ||
                                (job.ItemEventProbe != null && !job.ItemEventProbe.Arm(triggeredEvent)))
                            {
                                stopReason = "TARGET_CHANGED";
                                stoppedNormally = true;
                                yield break;
                            }
                            if (!job.TryBeginWrite()) yield break;
                            string via;
                            if (job.InteractBoundTarget != null)
                            {
                                if (!job.InteractBoundTarget(triggeredEvent))
                                {
                                    stopReason = "TARGET_CHANGED";
                                    stoppedNormally = true;
                                    yield break;
                                }
                                via = "bound_chest";
                            }
                            else via = TriggerEventObjectNative(triggeredEvent, job.ItemEventProbe);
                            job.TriggeredEvent = triggeredEvent;
                            stopReason = "INTERACTED_" + (interactLabel ?? "Object") + "_via_" + via;
                        }
                        else if (isBossTile)
                        {
                            if (!job.TryBeginWrite()) yield break;
                            stage.BossEnterFunc();
                            job.BossBattleStarted = fs.BattleStartFlag;
                            stopReason = "BOSS_ENTER";
                        }
                    }
                }
                stoppedNormally = true;
            }
            finally
            {
                job.ReleaseMotion();
                if (!stoppedNormally) stopReason = "WALK_INTERRUPTED";
                int ex = stage != null ? Mathf.RoundToInt(stage.PlayerPos.x) : sx;
                int ey = stage != null ? Mathf.RoundToInt(stage.PlayerPos.y) : sy;
                Vector2 endWorld = (fs != null && fs.Player != null) ? (Vector2)fs.Player.transform.position : startWorld;
                float moved = Vector2.Distance(startWorld, endWorld);
                job.PathStopReason = stopReason;
                job.PathDistance = moved;
                if (stage != null && ReferenceEquals(stage.Map, originalMap) && fs != null && fs.Player != null)
                {
                    job.PathStoppedAt = endWorld;
                }
                bool blockedZeroProgress = stopReason == "BLOCKED_BY_COLLISION" && ex == sx && ey == sy && moved < 0.15f;
                string route = " segment=" + segment + " detours=" + detours + " passedOnTile=" + passed;
                if (blockedZeroProgress)
                {
                    job.Complete(
                        succeeded: false,
                        immediateConfirm: false,
                        detail: "movementMode=" + modeLabel + " (" + sx + "," + sy + ")->(" + tx + "," + ty + ") blocked without net progress." + route,
                        errorCode: "PATH_BLOCKED_BY_COLLISION",
                        httpStatusCode: 409);
                }
                else
                {
                    string reportedStop = interactTile == null && stopReason == "ARRIVED" ? "WAYPOINT_REACHED" : stopReason;
                    job.Complete(
                        succeeded: true,
                        immediateConfirm: interactTile != null && IsPathInterruption(stopReason),
                        detail: "movementMode=" + modeLabel + " start=(" + sx + "," + sy + ") stopSample=(" + ex + "," + ey + ") dist=" + moved.ToString("F2") + " stopReason=" + reportedStop + route);
                }
            }
        }

        private static bool AtHubTarget(PlayerController player, EventObject target)
        {
            return PlayerController.ObjectSelected && player.Coll != null && player.Coll.isActiveAndEnabled
                && player.Coll.GetComponent<EventObject>() == target;
        }

        private static bool AtArkPassage(PlayerController player, EventObject target)
        {
            return AtHubTarget(player, target) || NearArkCollisionDoor(target, player.GetComponent<Collider2D>(), Vector2.zero);
        }

        internal static Vector2 BedroomExitMotion(Vector2 playerCenter, Vector2 door)
        {
            // LucyRoom's south wall slopes back under the door. Diagonal input
            // halves Y in PlayerController.FixedUpdate and pushes into that wall.
            // Align the collider with the doorway first, braking near its height.
            float dy = door.y - playerCenter.y;
            if (Math.Abs(dy) > 0.04f) return new Vector2(0f, Mathf.Clamp(dy / 0.4f, -1f, 1f));
            return new Vector2(Math.Sign(door.x - playerCenter.x), 0f);
        }

        private static IEnumerator WalkToPointAndInteractCoroutine(
            FieldSystem fs,
            PlayerController pc,
            EventObject target,
            LocomotionJob job,
            Action invokeBoundPassage = null, Action beforeInteraction = null)
        {
            float moveForce = GetWalkForce(pc);
            Action stopMotion = () => StopWalkingMotion(pc);
            float elapsed = 0f;
            float stallTime = 0f;
            Vector2 lastPos = fs.Player.transform.position;
            string via = "skipped";
            bool bound = invokeBoundPassage != null;
            var body = job.Passage == ArkPassage.BedroomExit ? pc.GetComponent<Collider2D>() : null;
            string stop = "timeout";
            try
            {
                while (elapsed < (bound ? 9f : 3f) && !job.CancelRequested &&
                    target != null && fs != null && fs.Player != null)
                {
                    if (IsPlayerMovementLocked(pc) || IsOverworldInterrupted(fs)) { stop = "interrupted"; break; }
                    if (bound && (!target.isActiveAndEnabled || target.BUseless)) { stop = "target"; break; }
                    if (bound && AtArkPassage(pc, target)) break;
                    Vector2 cur = fs.Player.transform.position;
                    Vector2 dest = target.transform.position;
                    Vector2 diff = dest - cur;
                    if (diff.magnitude <= (bound ? 0.06f : 0.7f)) { stop = "no_contact"; break; }
                    Vector2 motion = body != null ? BedroomExitMotion(body.bounds.center, dest) : diff.normalized;
                    if (!job.TryBeginWrite(stopMotion)) break;
                    ApplyWalkingMotion(pc, motion, moveForce);
                    yield return new WaitForFixedUpdate();
                    elapsed += Time.fixedDeltaTime;
                    Vector2 np = fs.Player.transform.position;
                    if (Vector2.Distance(np, lastPos) >= 0.03f) { lastPos = np; stallTime = 0f; }
                    else { stallTime += Time.fixedDeltaTime; if (stallTime >= 0.45f) { stop = "blocked"; break; } }
                }
                bool reached = bound && pc != null && target != null && AtArkPassage(pc, target);
                job.ReleaseMotion();
                // Collision doors can auto-trigger on Update. Keep the reached check and the
                // bound invocation in this frame before returning control to native input.
                if (!bound) yield return null;
                if (bound)
                {
                    if (job.CancelRequested) stop = job.DeadlineReached ? "timeout" : "cancelled";
                    else if (target == null || !target.isActiveAndEnabled || target.BUseless) stop = "target";
                    else if (IsPlayerMovementLocked(pc) || IsOverworldInterrupted(fs)) stop = "interrupted";
                    else if (reached)
                    {
                        stop = "precheck";
                        invokeBoundPassage();
                    }
                    if (job.PathStopReason == null) job.PathStopReason = stop;
                }
                else if (!job.CancelRequested && target != null && target.isActiveAndEnabled && !target.BUseless &&
                    !IsOverworldInterrupted(fs) && !IsPlayerMovementLocked(pc))
                {
                    if (!job.TryBeginWrite()) yield break;
                    if (beforeInteraction != null) beforeInteraction();
                    via = TriggerEventObjectNative(target);
                }
            }
            finally
            {
                job.ReleaseMotion();
                bool missed = job.PassageNotInvoked;
                job.Complete(
                    succeeded: !missed,
                    immediateConfirm: false,
                    detail: bound ? (missed ? "The Ark passage was not invoked." : "Ark passage") :
                        "movementMode=hub_walk_and_interact target=" + (target != null ? target.gameObject.name : "null") + " via=" + via,
                    errorCode: missed ? "ARK_PASSAGE_NOT_REACHED" : null,
                    httpStatusCode: missed ? 409 : 200);
            }
        }

        private static List<MapTile> FindPath(
            HexMap hex,
            int startX,
            int startY,
            int targetX,
            int targetY,
            HashSet<long> revealedSet,
            HashSet<long> walkableSet)
        {
            int w = hex.MapObject.GetLength(0);
            int h = hex.MapObject.GetLength(1);
            long startKey = WorldStateReader.PackCoord(startX, startY);
            long targetKey = WorldStateReader.PackCoord(targetX, targetY);
            if (startKey == targetKey)
            {
                return new List<MapTile> { hex.MapObject[targetX, targetY] };
            }

            var prev = new Dictionary<long, long>();
            var queue = new Queue<long>();
            prev[startKey] = -1L;
            queue.Enqueue(startKey);

            bool found = false;
            while (queue.Count > 0)
            {
                long cur = queue.Dequeue();
                if (cur == targetKey)
                {
                    found = true;
                    break;
                }
                if (cur != startKey && !walkableSet.Contains(cur)) continue;
                int cx = (int)(cur >> 16);
                int cy = (int)(cur & 0xFFFF);
                MapTile curTile = hex.MapObject[cx, cy];
                if (curTile == null) continue;

                for (int d = 0; d < AllDirections.Length; d++)
                {
                    MapTile nb = null;
                    try { nb = curTile.NeighborTile(AllDirections[d]); } catch (Exception) { }
                    if (nb == null || nb.Info == null) continue;
                    int nx = Mathf.RoundToInt(nb.Pos.x);
                    int ny = Mathf.RoundToInt(nb.Pos.y);
                    if (nx < 0 || nx >= w || ny < 0 || ny >= h) continue;
                    long nKey = WorldStateReader.PackCoord(nx, ny);
                    if (!revealedSet.Contains(nKey) || prev.ContainsKey(nKey)) continue;
                    if (nKey != targetKey && !walkableSet.Contains(nKey)) continue;
                    prev[nKey] = cur;
                    queue.Enqueue(nKey);
                }
            }

            if (!found) return null;

            var path = new List<MapTile>();
            long step = targetKey;
            while (step != -1L && step != startKey)
            {
                int sx = (int)(step >> 16);
                int sy = (int)(step & 0xFFFF);
                path.Add(hex.MapObject[sx, sy]);
                step = prev[step];
            }
            path.Reverse();
            return path;
        }
    }
}
