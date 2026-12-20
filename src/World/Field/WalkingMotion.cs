using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        private static bool IsBattleScene(string sceneMode)
        {
            return sceneMode == "battle" || sceneMode == "battle_ending";
        }

        private static bool IsPlayerMovementLocked(PlayerController pc, PlayerStop mapStop = null)
        {
            // The full map hides the field player and its own PlayerStop disables the controller.
            if (pc == null || PlayerControlLocked(pc.isActiveAndEnabled, mapStop != null)) return true;
            try
            {
                if (PlayerStop.AllPlayerStops != null)
                {
                    for (int i = 0; i < PlayerStop.AllPlayerStops.Count; i++)
                    {
                        PlayerStop ps = PlayerStop.AllPlayerStops[i];
                        if (ps != null && ps != mapStop && ps.enabled && ps.gameObject.activeInHierarchy)
                        {
                            return true;
                        }
                    }
                }
            }
            catch (Exception) { }
            return false;
        }

        internal static bool PlayerControlLocked(bool controllerActive, bool hasActiveMapStop)
        {
            return !controllerActive && !hasActiveMapStop;
        }


        private static string DescribeMovementLock(PlayerController pc)
        {
            if (pc == null) return "PlayerController=null";
            if (!pc.enabled) return "PlayerController.disabled";
            try
            {
                if (PlayerStop.AllPlayerStops != null)
                {
                    for (int i = 0; i < PlayerStop.AllPlayerStops.Count; i++)
                    {
                        PlayerStop ps = PlayerStop.AllPlayerStops[i];
                        if (ps != null && ps.enabled && ps.gameObject.activeInHierarchy)
                        {
                            return "PlayerStop:" + ps.gameObject.name;
                        }
                    }
                }
            }
            catch (Exception) { }
            return "unknown";
        }

        private static bool IsOverworldInterrupted(FieldSystem fs, bool allowForegroundDialogue = false,
            RewardInven arrivalReward = null)
        {
            if (fs == null || fs.Player == null) return true;
            if (fs.BattleStartFlag) return true;
            if (BattleSystem.instance != null && BattleSystem.instance.gameObject.activeInHierarchy && !BattleSystem.instance.BattleEndBool) return true;
            if (!allowForegroundDialogue && UIManager.inst != null && UIManager.inst.TextDialogue != null && UIManager.inst.TextDialogue.IsUseing) return true;
            // One fresh search per check. FixedUpdate can run several times in the
            // same rendered frame, with different trigger/UI state each time.
            try
            {
                foreach (var ui in UnityEngine.Object.FindObjectsOfType<UI>())
                {
                    if (ui == null || ui.Destoryed || !ui.gameObject.activeInHierarchy) continue;
                    if (arrivalReward != null && ReferenceEquals(ui, arrivalReward)) continue;
                    if (StopsFieldWalk(ui) || (ui is CampUI && WorldStateReader.IsCampUiVisible((CampUI)ui)))
                        return true;
                }
            }
            catch (Exception) { return true; }
            return false;
        }

        internal static bool StopsFieldWalk(UI ui)
        {
            return ui is UseNecklaceUI || ui is RandomEventUI || ui is FieldEventSelect ||
                ui is RewardInven || ui is StoreUIMain || ui is SelectSkillList ||
                ui is SelectItemUI || ui is SelectButtons;
        }


        private static float GetWalkForce(PlayerController pc)
        {
            try
            {
                int sp = pc.Speed;
                if (sp > 0) return Math.Max(22f, sp * 2.1f);
            }
            catch (Exception) { }
            return 32f;
        }

        private static void ApplyWalkingMotion(PlayerController pc, Vector2 unitDir, float moveForce)
        {
            pc.DonUpdate = true;
            pc.MouseMove = false;
            pc.Movevec = unitDir * moveForce;
            if (Mathf.Abs(unitDir.x) > 0.05f)
            {
                pc.Right = unitDir.x > 0f;
            }
            if (pc.Spinedata != null && pc.Spinedata.AnimationName != "walking")
            {
                pc.Spinedata.loop = true;
                pc.Spinedata.AnimationName = "walking";
            }
        }

        internal static void ReleaseWalkingInput(PlayerController pc, bool preserveSelection)
        {
            pc.Movevec = Vector2.zero;
            pc.MouseMove = false;
            pc.DonUpdate = false;
            // Stop clears ObjectSelected. At an automatic entrance, Update must consume it.
            if (!preserveSelection) pc.Stop();
        }

        private static void StopWalkingMotion(PlayerController pc, bool preserveSelection = false)
        {
            if (pc == null) return;
            try
            {
                try
                {
                    if (pc.rigiedbody != null) pc.rigiedbody.velocity = Vector2.zero;
                }
                finally { ReleaseWalkingInput(pc, preserveSelection); }
            }
            catch (Exception) { }
        }

        internal static Vector2 GetTileCenterWorldPos(StageSystem stage, MapTile tile, Vector2 fallback)
        {
            if (tile == null) return fallback;
            try
            {
                if (tile.MyTiles != null && tile.MyTiles.Count > 0)
                {
                    int mid = tile.MyTiles.Count / 2;
                    if (tile.MyTiles[mid] != null && tile.MyTiles[mid].TileObject != null)
                    {
                        Vector3 p = tile.MyTiles[mid].TileObject.transform.position;
                        return new Vector2(p.x, p.y);
                    }
                }
                if (stage != null && stage.Map_Iso != null)
                {
                    MapTile_Iso iso = stage.Map_Iso.HexPosToIso(tile.Pos);
                    if (iso != null && iso.TileObject != null)
                    {
                        Vector3 p = iso.TileObject.transform.position;
                        return new Vector2(p.x, p.y);
                    }
                }
                if (tile.TileObject != null)
                {
                    Vector3 p = tile.TileObject.transform.position;
                    return new Vector2(p.x, p.y);
                }
            }
            catch (Exception) { }
            return fallback;
        }

        /// <summary>
        /// Exact Chrono Ark native EventObject interaction priority (matching PlayerController.Update):
        /// 1. MonsterGuardEvent.Activate()
        /// 2. UnlockEvent.Unlock()
        /// 3. EventObject.EventTrigger()
        /// </summary>
        private static string TriggerEventObjectNative(EventObject ev, ItemEventReceiptProbe probe = null)
        {
            if (ev == null) return "null";
            if (ev.Monster && ev.MonsterEvent != null)
            {
                if (probe != null) probe.ActivateGuard(ev.MonsterEvent);
                else ev.MonsterEvent.Activate();
                return "MonsterGuardEvent.Activate";
            }
            if (ev.Lock && ev.unlockEvent != null)
            {
                ev.unlockEvent.Unlock();
                return "UnlockEvent.Unlock";
            }
            ev.EventTrigger();
            return "EventObject.EventTrigger";
        }

        internal static void BindWalkStop(LocomotionJob job, FieldSystem field, Coroutine walk)
        {
            job.StopFrameWalk = () =>
            {
                job.CancelRequested = true;
                try
                {
                    if (field != null && walk != null) field.StopCoroutine(walk);
                }
                finally { job.ReleaseMotion(); }
            };
        }

        internal sealed class LocomotionJob
        {
            internal readonly ManualResetEvent DoneEvent = new ManualResetEvent(false);
            internal readonly int MaxWaitMs;
            internal readonly bool AllowRequestedWalkBudget;
            // StartCoroutine can run before the route returns a trigger. Copy the
            // creation scope once. Never read another command's authority on resume.
            [ThreadStatic] internal static Func<string> StartPermission;
            private Func<string> permission = StartPermission;
            private volatile bool cancelled;
            private bool stopping;
            internal string Interruption { get; private set; }
            internal bool WriteStarted { get; private set; }
            private Action releaseMotion;

            internal void BindPermission(Func<string> check)
            {
                if (permission == null) permission = check;
            }

            // Only the owner thread reads this at coroutine checkpoints (including
            // directional movement and tile entry). Other threads may request a stop.
            internal bool CancelRequested
            {
                get
                {
                    if (!Completed && !cancelled && permission != null)
                    {
                        try { Interruption = permission(); }
                        catch (Exception) { Interruption = "PLAYER_GRANT_REQUIRED"; }
                        if (Interruption != null) cancelled = true;
                    }
                    return cancelled;
                }
                set { if (value) cancelled = true; }
            }

            // A door or tile callback can be the first write without ever taking
            // movement input. Only a permitted movement write owns its cleanup.
            internal bool TryBeginWrite(Action releaseInput = null)
            {
                if (Completed || CancelRequested) return false;
                WriteStarted = true;
                if (releaseInput != null) releaseMotion = releaseInput;
                return true;
            }

            internal void ReleaseMotion()
            {
                // StopCoroutine can run the iterator's finally before BindWalkStop's.
                var release = releaseMotion;
                releaseMotion = null;
                if (release != null) release();
            }

            internal void StopIfDenied()
            {
                if (Completed || stopping || !CancelRequested || Interruption == null) return;
                stopping = true;
                try { if (StopFrameWalk != null) StopFrameWalk(); }
                catch (Exception) { WriteStarted = true; }
                finally
                {
                    stopping = false;
                    // Some Unity versions do not dispose a stopped iterator.
                    Complete(false, false, null);
                }
            }
            internal volatile bool DeadlineReached;
            internal bool Completed;
            internal bool StoppedOnDisable;
            internal Action OnCompleted;
            internal Action StopFrameWalk;
            internal Func<bool> IsWalkTransitionPending;
            internal Func<object> ReadStoppedGrid;
            internal bool Succeeded;
            internal bool ImmediateConfirm;
            internal int HttpStatusCode = 200;
            internal string ErrorCode;
            internal string Detail;
            internal string PathStopReason;
            internal float PathDistance;
            internal Vector2? PathStoppedAt;
            internal bool MasterTriggerReached { get; private set; }

            internal bool ObserveMasterContact(object startMap, object currentMap, bool overlapped)
            {
                MasterTriggerReached = startMap != null && ReferenceEquals(startMap, currentMap) && overlapped;
                return MasterTriggerReached;
            }
            internal bool BossEntranceEntered;
            internal bool BossEntranceReached;
            internal bool BossBattleStarted;
            internal bool CampFacilityApproach;
            internal EventObject ExpectedEvent;
            internal EventObject TriggeredEvent;
            internal ArkPassage Passage;
            // Movement writes are separate from dispatch. A destroyed Unity target
            // must still count as invoked after the source room has closed.
            internal bool PassageNotInvoked
            {
                get { return Passage != ArkPassage.None && ReferenceEquals(TriggeredEvent, null); }
            }
            internal ItemEventReceiptProbe ItemEventProbe;
            internal Collider2D BoundInteractionPoint;
            internal Func<bool> AtBoundInteraction;
            internal Func<EventObject, bool> InteractBoundTarget;

            internal LocomotionJob(int maxWaitMs, bool allowRequestedWalkBudget = false)
            {
                MaxWaitMs = maxWaitMs;
                AllowRequestedWalkBudget = allowRequestedWalkBudget;
            }

            internal Func<bool> ReadRedWildernessTouched;
            internal bool RedWildernessTouched;

            internal bool ObserveRedWildernessTouch()
            {
                RedWildernessTouched = RedWildernessTouched ||
                    (ReadRedWildernessTouched != null && ReadRedWildernessTouched());
                return RedWildernessTouched;
            }

            internal void Complete(bool succeeded, bool immediateConfirm, string detail, string errorCode = null, int httpStatusCode = 200)
            {
                if (Completed || StoppedOnDisable || stopping) return;
                if (Interruption != null)
                {
                    PathStopReason = Interruption;
                    WriteStarted |= PathDistance > 0 || BossBattleStarted || TriggeredEvent != null || RedWildernessTouched;
                    Finish(false, false, "Movement interrupted by " + Interruption +
                        (WriteStarted ? " after possible native effects. Reconcile before acting." : " before native movement."),
                        Interruption, WriteStarted ? 504 : Interruption == "HUMAN_CONTROL" ? 409 : 403);
                    return;
                }
                Finish(ObserveRedWildernessTouch() || succeeded, immediateConfirm, detail, errorCode, httpStatusCode);
            }

            internal void StopLegacyWalk()
            {
                if (Completed || StoppedOnDisable) return;
                StoppedOnDisable = true;
                CancelRequested = true;
                try
                {
                    if (StopFrameWalk != null) StopFrameWalk();
                }
                finally
                {
                    // StopCoroutine may dispose the iterator or leave its finally block unrun.
                    Finish(false, false, "The plugin was disabled during movement.", "OUTCOME_UNKNOWN", 504);
                }
            }

            private void Finish(bool succeeded, bool immediateConfirm, string detail, string errorCode, int httpStatusCode)
            {
                Succeeded = succeeded;
                ImmediateConfirm = immediateConfirm;
                Detail = detail;
                ErrorCode = errorCode;
                HttpStatusCode = httpStatusCode;
                Completed = true;
                var completed = OnCompleted;
                OnCompleted = null;
                if (completed != null) completed();
                DoneEvent.Set();
            }
        }
    }
}
