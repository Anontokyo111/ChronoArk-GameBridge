using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ChronoArkGameBridge
{
    internal enum ArkPassage { None, BedroomExit, HallEntrance, ExpeditionPortal }

    internal sealed partial class WorldActionExecutor
    {
        private static Harmony hopeContinueObserver;
        private static HopeContinuation hopeContinuation;

        private sealed class HopeContinuation
        {
            internal ArkCode ark;
            internal FieldSystem field;
            internal SaveBinding save;
            internal TempSaveData resume;
        }

        internal static void InstallHopeContinueObserver()
        {
            hopeContinueObserver = new Harmony("LocalResearch.GameBridge.HopeContinue");
            hopeContinueObserver.Patch(typeof(HopeModeUI).GetMethod("KeepPlay"),
                postfix: new HarmonyMethod(typeof(WorldActionExecutor).GetMethod("RecordHopeContinue",
                    BindingFlags.Static | BindingFlags.NonPublic)));
        }

        internal static void UninstallHopeContinueObserver()
        {
            hopeContinuation = null;
            if (hopeContinueObserver != null) hopeContinueObserver.UnpatchAll(hopeContinueObserver.Id);
            hopeContinueObserver = null;
        }

        private static void RecordHopeContinue(HopeModeUI __instance)
        {
            var save = SaveBinding.Capture();
            var field = FieldSystem.instance;
            var ark = __instance.Main;
            var resume = save != null ? save.manager.TempSave : null;
            hopeContinuation = ark != null && field != null && resume != null && resume.HopeMode &&
                resume.Party != null && resume.Party.Count != 0 && save.data.GameOptions.CasualMode
                ? new HopeContinuation { ark = ark, field = field, save = save, resume = resume }
                : null;
        }

        private static HopeContinuation CurrentHopeContinuation(ArkCode ark, FieldSystem field)
        {
            var continuation = hopeContinuation;
            return continuation != null && continuation.ark == ark && continuation.field == field &&
                continuation.save.Matches() && continuation.save.data.GameOptions.CasualMode &&
                ReferenceEquals(continuation.save.manager.TempSave, continuation.resume) &&
                continuation.resume.Party != null && continuation.resume.Party.Count != 0 &&
                !PlayData.GameStarted ? continuation : null;
        }

        private sealed class HopeDoorWalk
        {
            internal HopeContinuation continuation;
            internal EventObject target;
            internal MapChange transport;
            internal StageMapChange source, hall;
            internal bool triggered;
        }

        private static HopeDoorWalk BindHopeDoorWalk(ArkCode ark, FieldSystem field)
        {
            var continuation = CurrentHopeContinuation(ark, field);
            if (continuation == null || field.NowMap == null || !ArkFieldClear(field)) return null;
            var source = field.NowMap;
            var hall = ArkMapDestination(ark.StageStartMap);
            if (hall == null) return null;

            if (source.gameObject == ark.MainArk)
            {
                var move = ark.StageStartMap;
                var target = move.GetComponent<EventObject>();
                return HopeDoorUsable(target) && move.MapPrefab == null && source != hall &&
                    target.TargetEvent.GetPersistentEventCount() == 2 &&
                    ArkCallback(target.TargetEvent, 0, move, "GoMapBlack") &&
                    ArkCallback(target.TargetEvent, 1, ark, "GoArk")
                    ? new HopeDoorWalk { continuation = continuation, target = target, source = source, hall = hall, transport = move }
                    : null;
            }

            if (source != hall) return null;
            foreach (var target in ArkCollisionDoors(ark))
            {
                if (IdentifyArkPassage(ark, target) != ArkPassage.ExpeditionPortal || !HopeDoorUsable(target)) continue;
                var door = target.GetComponent<Door>();
                if (door != null && door.isActiveAndEnabled && target.TargetEvent.GetPersistentEventCount() == 1 &&
                    ArkCallback(target.TargetEvent, 0, door, "Trigger"))
                    return new HopeDoorWalk { continuation = continuation, target = target, source = source, hall = hall };
            }
            return null;
        }

        private static bool HopeDoorUsable(EventObject target)
        {
            return ArkTriggerCollider(target) != null && target.Collision && !target.BUseless && !target.Stop &&
                !target.Lock && !target.Monster && !target.FastModeObject && target.TargetEvent != null;
        }

        private static bool HopeDoorStillBound(HopeDoorWalk walk, FieldSystem field)
        {
            var current = BindHopeDoorWalk(walk.continuation.ark, field);
            return current != null && current.target == walk.target && current.source == walk.source &&
                current.hall == walk.hall && current.transport == walk.transport && current.continuation == walk.continuation;
        }

        private bool TryTriggerHopeDoor(LocomotionJob job, HopeDoorWalk walk, PlayerController player, Collider2D collider)
        {
            var trigger = ArkTriggerCollider(walk.target);
            var contact = collider.Distance(trigger);
            if (!HopeDoorReached(contact.isValid && contact.isOverlapped, player.Coll == trigger, PlayerController.ObjectSelected))
                return false;

            return InvokeHopeDoor(job, () =>
            {
                walk.triggered = true;
                if (walk.transport != null)
                {
                    // GoArk already opened the confirmed HopeModeUI. Its second invocation resets
                    // the run and opens that panel again. Use the bound door's native map callback.
                    walk.transport.GoMapBlack(1f);
                }
                else
                {
                    hopeContinuation = null;
                    walk.target.EventTrigger();
                    AwaitPartyRefresh(walk.continuation.resume, walk.continuation.resume.NowStageMapKey);
                }
            });
        }

        internal static bool InvokeHopeDoor(LocomotionJob job, Action native)
        {
            // Initial overlap can reach the door before the first movement or yield.
            job.ReleaseMotion();
            if (!job.TryBeginWrite()) return false;
            native();
            return true;
        }

        internal static bool HopeDoorReached(bool overlapping, bool boundSelection, bool selected)
        {
            return overlapping && boundSelection && selected;
        }

        internal static string HopeDoorDirection(float playerY, float doorMinY, float doorMaxY)
        {
            return playerY < doorMinY ? "W" : playerY > doorMaxY ? "S" : "D";
        }

        internal static void ReadHopeDoorApproach(ArkStateDto dto, ArkCode ark, FieldSystem field)
        {
            if (dto.area != "exterior" || field == null || field.Player == null) return;
            var player = field.Player.transform.position;
            dto.worldX = (float)Math.Round(player.x, 3);
            dto.worldY = (float)Math.Round(player.y, 3);
            var walk = BindHopeDoorWalk(ark, field);
            if (walk == null || walk.transport == null) return;
            var door = ArkTriggerCollider(walk.target).bounds;
            dto.eastDoorWorldX = (float)Math.Round(walk.target.transform.position.x, 3);
            dto.eastDoorWorldY = (float)Math.Round(walk.target.transform.position.y, 3);
            dto.eastDoorDirection = HopeDoorDirection(player.y, door.min.y, door.max.y);
        }

        private static WorldTriggerResult SettleHopeDoorWalk(WorldSnapshotDto before, LocomotionJob job, HopeDoorWalk walk)
        {
            bool enteringHall = walk.transport != null;
            string expectedStage = walk.continuation.resume.NowStageMapKey;
            string evidence = enteringHall ? "ARK_DEPARTURE_HALL_ENTERED" : "TEMP_SAVE_RESUMED";
            var stability = new HandoffStability(Time.frameCount, before.sequence);
            var result = VerifyTransition(before, "Hope Mode Ark passage", evidence, "ARK_PASSAGE_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (!walk.triggered) return false;
                    var field = FieldSystem.instance;
                    if (field == null || field.Player == null || !walk.continuation.save.StillSelected() ||
                        latest.sessionId != before.sessionId || !ArkFieldClear(field)) return false;
                    bool arrived = enteringHall
                        ? walk.continuation.save.Matches() && field.NowMap == walk.hall &&
                            !walk.source.gameObject.activeInHierarchy && latest.sceneMode == "ark" &&
                            latest.ark != null && latest.ark.area == "departure_hall"
                        : ReferenceEquals(PlayData.TSavedata, walk.continuation.resume) &&
                            ResumedExpeditionReady(latest, expectedStage);
                    return stability.Observe(arrived, field.NowMap, field.Player.transform.position, Time.frameCount, latest.sequence);
                });
            var evaluate = result.customSettleEvaluator;
            result.customSettleEvaluator = (latest, deadline) =>
            {
                if (!walk.triggered && job.ImmediateConfirm && latest != null && latest.sessionId == before.sessionId &&
                    latest.sceneMode == "ark" && latest.ark != null && latest.ark.area == before.ark.area)
                    return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "LOCOMOTION_MOVED",
                        "Movement observed in the Ark.", job.Detail, null, "LOCOMOTION_COMPLETED");
                return evaluate(latest, deadline);
            };
            result.locomotionJob = job;
            result.frameSignal = () => Time.frameCount;
            result.settleThroughRequestTimeout = true;
            return result;
        }

        internal static bool ArkPartyPrepared(WorldSnapshotDto snap)
        {
            return snap != null && snap.sceneMode == "ark" && snap.runMeta != null
                && !snap.runMeta.gameStarted && snap.runMeta.stageNum == 0 && string.IsNullOrEmpty(snap.runMeta.stageKey)
                && snap.party != null && snap.party.Count >= 2 && snap.party.All(p => p != null && !string.IsNullOrEmpty(p.key))
                && snap.lucySkills != null && snap.lucySkills.Exists(k => !string.IsNullOrEmpty(k));
        }

        internal static ArkPassage IdentifyArkPassage(ArkCode ark, EventObject target)
        {
            if (ark == null || target == null) return ArkPassage.None;
            var root = target.gameObject;
            if (root == ark.LucyRoomDoorObj) return ArkPassage.BedroomExit;
            if (ark.StageStartMap != null && root == ark.StageStartMap.gameObject) return ArkPassage.HallEntrance;
            if (root == ark.GameStartDoor || root == ark.GameStartDoor_Start) return ArkPassage.ExpeditionPortal;
            return ArkPassage.None;
        }

        internal static bool ArkPassageVisible(EventObject target)
        {
            var field = FieldSystem.instance;
            if (field == null || field.Playercontrol == null || target == null || !target.isActiveAndEnabled) return false;
            if (AtHubTarget(field.Playercontrol, target) && WorldStateReader.ReadFieldInteractionPrompt(field) != null) return true;
            var camera = field.MainCamera;
            if (ArkRendered(target.MainObject != null ? target.MainObject : target.gameObject, camera)) return true;
            // These prefab-bound collision doors have their doorway art on the surrounding map.
            var collider = ArkTriggerCollider(target);
            return collider != null && camera != null
                && camera.isActiveAndEnabled && camera.targetTexture == null
                && GeometryUtility.TestPlanesAABB(GeometryUtility.CalculateFrustumPlanes(camera), collider.bounds);
        }

        internal static StageMapChange ArkMapDestination(MapChange move)
        {
            // The destination is still inactive before MapChange activates it.
            for (var node = move != null ? move.TargetPos : null; node != null; node = node.parent)
            {
                var map = node.GetComponent<StageMapChange>();
                if (map != null && node.CompareTag("FieldMap")) return map;
            }
            return null;
        }

        private static Collider2D ArkTriggerCollider(EventObject target)
        {
            if (target == null || !target.isActiveAndEnabled || !target.CompareTag("EventObject")) return null;
            return target.GetComponents<Collider2D>().FirstOrDefault(c => c.isActiveAndEnabled && c.isTrigger);
        }

        private static bool NearArkCollisionDoor(EventObject target, Collider2D player, Vector2 direction)
        {
            var trigger = ArkTriggerCollider(target);
            if (trigger == null || player == null || !player.isActiveAndEnabled || !target.Collision || target.BUseless) return false;
            // Stop short of the native auto-trigger so only the bound passage invokes it.
            var gap = player.Distance(trigger);
            return gap.isValid && gap.distance <= 0.65f
                && (gap.isOverlapped || direction == Vector2.zero || Vector2.Dot(gap.pointB - gap.pointA, direction) > 0);
        }

        private static EventObject[] ArkCollisionDoors(ArkCode ark)
        {
            return new[] { ark.LucyRoomDoorObj, ark.StageStartMap != null ? ark.StageStartMap.gameObject : null,
                    ark.GameStartDoor, ark.GameStartDoor_Start }
                .Where(o => o != null && o.activeInHierarchy).Select(o => o.GetComponent<EventObject>()).ToArray();
        }

        internal static string ArkPassageBlockReason(WorldSnapshotDto snap, ArkPassage passage,
            bool fieldReady, bool nativeRouteBound)
        {
            if (snap == null || snap.sceneMode != "ark" || snap.ark == null || !fieldReady)
                return "ARK_PASSAGE_NOT_READY";
            if (passage == ArkPassage.ExpeditionPortal && !ArkPartyPrepared(snap))
                return "ARK_PARTY_NOT_PREPARED";
            if (!nativeRouteBound) return "ARK_PASSAGE_BINDING_UNVERIFIED";
            return null;
        }

        internal static string ArkPassageBlockReason(WorldSnapshotDto snap, ArkCode ark, EventObject target, ArkPassage passage)
        {
            ArkPassageRoute route;
            return BindArkPassage(snap, ark, target, passage, out route);
        }

        private sealed class ArkPassageRoute
        {
            internal StageMapChange source, destination;
            internal MapChange move;
            internal Door door;
            internal SaveBinding save;
        }

        private static string BindArkPassage(WorldSnapshotDto snap, ArkCode ark, EventObject target,
            ArkPassage passage, out ArkPassageRoute route)
        {
            route = null;
            var field = FieldSystem.instance;
            var player = field != null ? field.Playercontrol : null;
            bool fieldReady = field != null && field.NowMap != null && field.Player != null && player != null
                && player.rigiedbody != null && player.GetComponent<Collider2D>() != null && ArkTriggerCollider(target) != null
                && ArkPassageVisible(target) && ArkFieldClear(field);
            const string unbound = "ARK_PASSAGE_BINDING_UNVERIFIED";
            string reason = ArkPassageBlockReason(snap, passage, fieldReady, false);
            if (reason != unbound) return reason;

            var save = SaveBinding.Capture();
            var move = target.GetComponent<MapChange>();
            var destination = ArkMapDestination(move);
            var door = target.GetComponent<Door>();
            bool bound = save != null && CanInvokeArkPassage(ark, target, passage, field.NowMap, destination, move, door, save);
            if (bound) route = new ArkPassageRoute { source = field.NowMap, destination = destination, move = move, door = door, save = save };
            return ArkPassageBlockReason(snap, passage, fieldReady, bound);
        }

        private static bool ArkRendered(GameObject root, Camera camera)
        {
            if (root == null || !root.activeInHierarchy || camera == null || !camera.isActiveAndEnabled ||
                camera.targetTexture != null) return false;
            var planes = GeometryUtility.CalculateFrustumPlanes(camera);
            return root.GetComponentsInChildren<Renderer>().Any(r => r.enabled && r.isVisible &&
                (camera.cullingMask & (1 << r.gameObject.layer)) != 0 && GeometryUtility.TestPlanesAABB(planes, r.bounds));
        }

        private static WorldTriggerResult RejectArkWalk(WorldSnapshotDto before, LocomotionJob job, string code, string reason)
        {
            job.PathStopReason = reason;
            job.Complete(false, false, "The Ark passage could not be bound.", code, 409);
            return WorldTriggerResult.WithLocomotion(before, job);
        }

        internal static void InvokeArkPassage(LocomotionJob job, EventObject target, string blocked, Action native)
        {
            if (blocked != null || !job.TryBeginWrite())
            {
                job.PathStopReason = blocked ?? "cancelled";
                return;
            }
            // EventTrigger queues EventCo. Even a throwing call can already have
            // enqueued it, so mark dispatch immediately before crossing into native code.
            job.TriggeredEvent = target;
            job.PathStopReason = "native_exception";
            try { native(); }
            catch (Exception) { return; }
            job.PathStopReason = "reached";
        }

        private static string ArkPassageTrace(LocomotionJob job, bool candidate, string check)
        {
            string stop = job.Interruption != null ? "permission" : job.DeadlineReached ? "timeout" :
                job.PathStopReason ?? "interrupted";
            return "Ark passage invoked=" + (job.PassageNotInvoked ? "false" : "true") +
                " walkStop=" + stop + " candidate=" + (candidate ? "true" : "false") + " check=" + check;
        }

        internal static WorldTriggerResult PendingArkPassage(WorldSnapshotDto before, LocomotionJob job,
            Func<WorldSnapshotDto, bool, CustomSettleDecision> evaluate)
        {
            bool expedition = job.Passage == ArkPassage.ExpeditionPortal;
            var result = WorldTriggerResult.PendingEvaluation(before, "Ark passage", (after, timeout) =>
            {
                if (job.PathStopReason == "native_exception")
                    return ArkPassageUnknown(expedition, "The native Ark passage call failed.", ArkPassageTrace(job, false, "native"));
                return evaluate(after, timeout);
            });
            result.unreadableDecision = ArkPassageUnknown(expedition, "Settlement observation unavailable.");
            result.locomotionJob = job;
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private WorldTriggerResult ExecArkPassage(WorldSnapshotDto before, ArkCode ark, EventObject target, ArkPassage passage)
        {
            var job = new LocomotionJob(10000) { Passage = passage };
            ArkPassageRoute route;
            string blocked = BindArkPassage(before, ark, target, passage, out route);
            if (blocked != null)
                return RejectArkWalk(before, job, blocked, "binding");

            var field = FieldSystem.instance;
            var player = field.Playercontrol;
            var source = route.source;
            var destination = route.destination;
            var move = route.move;
            var door = route.door;
            var save = route.save;
            bool expedition = passage == ArkPassage.ExpeditionPortal;

            ProtectedLedger ledger = expedition ? null : ProtectedLedger.Capture(save, true);
            if (!expedition && ledger == null)
                return RejectArkWalk(before, job, "ARK_PASSAGE_BINDING_UNVERIFIED", "ledger");
            var party = before.party != null ? before.party.Select(p => p.key).ToList() : new List<string>();
            var skills = before.lucySkills != null ? new List<string>(before.lucySkills) : new List<string>();
            var stability = new HandoffStability(Time.frameCount, before.sequence);
            var result = PendingArkPassage(before, job, (after, timeout) =>
            {
                if (!save.Matches())
                    return ArkPassageUnknown(expedition, "Active save changed during passage.", ArkPassageTrace(job, false, "save"));
                var stage = StageSystem.instance;
                object owner = expedition ? (stage != null ? stage.Map : null) : (object)destination;
                var position = field != null && field.Player != null ? field.Player.transform.position : Vector3.zero;
                bool clear = field != null && FieldSystem.instance == field &&
                    (ArkFieldClear(field) || expedition && StageArrivalModal(after));
                bool rendered = clear && ArkRendered(field.Player, field.MainCamera);
                bool candidate = rendered && (expedition
                    ? stage != null && stage.Map != null && field.FieldAllyAlign != null && field.FieldAllyAlign.activeInHierarchy
                    : destination != null && source != null && field.NowMap == destination &&
                      destination.gameObject.activeInHierarchy && !source.gameObject.activeInHierarchy);
                bool matches = candidate && ArkPassageDestination(passage, before, after, party, skills);
                if (matches && !expedition && !ledger.Same(ProtectedLedger.Capture(save, true)))
                    return ArkPassageUnknown(false, "Protected party or resources changed during Ark navigation.",
                        ArkPassageTrace(job, true, "ledger"));
                var decision = SettleArkPassage(passage, stability, matches, owner, position, Time.frameCount,
                    after != null ? after.sequence : before.sequence, timeout);
                if (decision.done) decision.detail = ArkPassageTrace(job, candidate, !clear ? "field" :
                    !rendered ? "render" : !candidate ? "map" : !matches ? "snapshot" : decision.ok ? "settled" : "stability");
                return decision;
            });
            var walk = field.StartCoroutine(WalkToPointAndInteractCoroutine(field, player, target, job, () =>
            {
                string reason = null;
                if (FieldSystem.instance != field || field.NowMap != source) reason = "source";
                else if (!save.Matches()) reason = "save";
                else if (!ArkFieldClear(field)) reason = "field";
                else if (!CanInvokeArkPassage(ark, target, passage, source, destination, move, door, save)) reason = "binding";
                else if (expedition && !ArkPassagePartyAndSkillsMatch(captureWorldOnMainThread(), party, skills)) reason = "party";
                else if (!expedition && !ledger.Same(ProtectedLedger.Capture(save, true))) reason = "ledger";
                InvokeArkPassage(job, target, reason, () =>
                {
                    // Split the two verified callbacks. Transport first, then publish GoArk
                    // once the hall settles and only for an unprepared party.
                    if (passage == ArkPassage.HallEntrance) move.GoMapBlack(1f);
                    else target.EventTrigger();
                });
            }));
            BindWalkStop(job, field, walk);
            return result;
        }

        internal static CustomSettleDecision SettleArkPassage(ArkPassage passage, HandoffStability stability,
            bool destinationReady, object owner, Vector3 position, int frame, long sequence, bool timeout)
        {
            bool expedition = passage == ArkPassage.ExpeditionPortal;
            if (!stability.Observe(destinationReady, owner, position, frame, sequence))
                return timeout ? ArkPassageUnknown(expedition, "The Ark passage destination did not settle.") : CustomSettleDecision.Continue();

            string evidence = expedition ? "ARK_STAGE_1_1_ENTERED" :
                passage == ArkPassage.BedroomExit ? "ARK_BEDROOM_EXIT_SETTLED" : "ARK_DEPARTURE_HALL_ENTERED";
            var done = CustomSettleDecision.Succeeded(CommandStatus.Succeeded, evidence,
                expedition ? "Stage 1-1 was entered with the confirmed party." : "The destination Ark area is ready.",
                evidence, null, evidence);
            done.riskTier = expedition ? "IRREVERSIBLE" : "REVERSIBLE";
            done.retryPolicy = expedition ? "DO_NOT_RETRY_SAME_INTENT" : "REOBSERVE_AND_DECIDE";
            done.provenFacts = expedition
                ? new List<string> { "stage_1_1_entered", "confirmed_party_and_starter_skill_retained" }
                : new List<string> { "source_area_closed", "destination_area_stable", "protected_ledgers_unchanged" };
            done.openQuestions = new List<string>();
            return done;
        }

        private static bool ArkFieldClear(FieldSystem field)
        {
            var ui = UIManager.inst;
            return field != null && !field.DelayWait && !IsOverworldInterrupted(field) && !IsPlayerMovementLocked(field.Playercontrol)
                && WorldStateReader.ResolveActivePopupRoot() == null
                && ui != null && (ui.LoadingObejct == null || !ui.LoadingObejct.activeInHierarchy)
                && !ArkFadeVisible(ui.BlackOut) && !ArkFadeVisible(ui.FadeSquareAniOb)
                && !ArkFadeVisible(ui.FadeColorAni != null ? ui.FadeColorAni.gameObject : null);
        }

        private static bool ArkFadeVisible(GameObject root)
        {
            return root != null && HasRenderedGraphic(root);
        }

        private static bool CanInvokeArkPassage(ArkCode ark, EventObject target, ArkPassage passage, StageMapChange source,
            StageMapChange destination, MapChange move, Door door, SaveBinding save)
        {
            if (IdentifyArkPassage(ark, target) != passage || !target.isActiveAndEnabled ||
                target.BUseless || target.Stop || target.Monster || target.Lock || target.FastModeObject || target.TargetEvent == null) return false;
            var callbacks = target.TargetEvent;
            if (passage == ArkPassage.ExpeditionPortal)
            {
                return source == ArkMapDestination(ark.StageStartMap) && door != null && door.isActiveAndEnabled
                    && save.run.StageNum == 0 && !save.run.GameStarted
                    && (!save.data.GameOptions.CasualMode || save.manager.TempSave == null ||
                        save.manager.TempSave.Party != null && save.manager.TempSave.Party.Count == 0)
                    && callbacks.GetPersistentEventCount() == 1 && ArkCallback(callbacks, 0, door, "Trigger");
            }
            if (move == null || move.MapPrefab != null || destination == null || destination == source) return false;
            if (passage == ArkPassage.BedroomExit)
            {
                return ark.LucyRoom != null && source.gameObject == ark.LucyRoom && destination.gameObject == ark.MainArk
                    && callbacks.GetPersistentEventCount() == 3 && ArkCallback(callbacks, 0, move, "GoMapWhite")
                    && ArkCallback(callbacks, 1, ark, "ArkBGMPlay") && ArkCallback(callbacks, 2, ark, "DestroyAlarm");
            }
            return source.gameObject == ark.MainArk && callbacks.GetPersistentEventCount() == 2
                && ArkCallback(callbacks, 0, move, "GoMapBlack") && ArkCallback(callbacks, 1, ark, "GoArk");
        }

        private static bool ArkCallback(UnityEvent callbacks, int index, UnityEngine.Object target, string method)
        {
            return callbacks.GetPersistentTarget(index) == target && callbacks.GetPersistentMethodName(index) == method;
        }

        private static bool ArkPassagePartyAndSkillsMatch(WorldSnapshotDto after, List<string> party, List<string> skills)
        {
            return after != null && PartyMatches(after.party, party) && after.lucySkills != null
                && skills.SequenceEqual(after.lucySkills);
        }

        internal static bool ArkPassageDestination(ArkPassage passage, WorldSnapshotDto before, WorldSnapshotDto after,
            List<string> party, List<string> skills)
        {
            if (after == null || before == null || string.IsNullOrEmpty(before.sessionId) || after.sessionId != before.sessionId ||
                after.sequence <= before.sequence || !WorldStateReader.IsValidStateHash(after.stateHash) ||
                after.decisionReadiness != "READY" || after.unitySceneName != "Field") return false;
            if (passage != ArkPassage.ExpeditionPortal)
            {
                string area = passage == ArkPassage.BedroomExit ? "exterior" : "departure_hall";
                return after.activeUiType == null && after.sceneMode == "ark" && after.ark != null && !after.ark.inLucyRoom && after.ark.area == area;
            }
            return ArkPartyPrepared(before) && StageArrived(before, after, "Stage1_1", 0)
                && ArkPassagePartyAndSkillsMatch(after, party, skills);
        }

        private static CustomSettleDecision ArkPassageUnknown(bool expedition, string message, string detail = null)
        {
            var d = CustomSettleDecision.Unknown(409, "ACTION_EVIDENCE_UNVERIFIED", message, "ARK_PASSAGE_UNVERIFIED", detail);
            d.riskTier = expedition ? "IRREVERSIBLE" : "REVERSIBLE";
            d.retryPolicy = "DO_NOT_RETRY_SAME_INTENT";
            return d;
        }
    }
}
