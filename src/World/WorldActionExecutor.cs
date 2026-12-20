using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using UnityEngine;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Executes all non-combat / meta-flow world commands on the Unity main thread,
    /// with pre-execution validation, native Chrono Ark UI/world invocation, and post-action settle verification.
    /// Invoked from CommandExecutor so all commands share unified idempotency, semantic fingerprinting,
    /// and single-flight lease protection.
    /// </summary>
    internal sealed partial class WorldActionExecutor
    {
        private const int DefaultWorldTimeoutMs = 4000;
        private const int StartupTimeoutMs = 8000;
        private const int SceneLoadTimeoutMs = 15000;
        private const int WalkStopStabilityMs = 250;
        private const int WorldSettlePollMs = 80;
        private const int WorldSettleMaxWaitMs = 1500;
        private const int WorldSettleDispatchTimeoutMs = 1500;
        private const int WorldSettleFinalPollWindowMs = 40;
        private const long UnixEpochTicks = 621355968000000000L;

        private static readonly Direction[] AllDirections = new[]
        {
            Direction.North,
            Direction.NorthEast,
            Direction.East,
            Direction.SouthEast,
            Direction.South,
            Direction.SouthWest,
            Direction.West,
            Direction.NorthWest
        };

        private readonly MainThreadDispatcher dispatcher;
        private readonly Func<WorldSnapshotDto> captureWorldOnMainThread;
        private readonly Action<string> log;
        private readonly INativeLevelUpPrimitives levelUpPrimitives;
        private readonly INativeEquipPrimitives equipPrimitives;
        private readonly INativeStorePrimitives storePrimitives;
        private readonly INativeRoutePrimitives routePrimitives;
        private readonly INativePartyMpPrimitives partyMpPrimitives;
        private readonly int settlePollMs;
        private readonly int settleMaxWaitMs;
        private readonly WorldFrameSettlementEngine<FrameResult> frameSettlement;
        private readonly Func<long> frameClock;
        private readonly Func<CommandRequest, WorldSnapshotDto, WorldTriggerResult> frameTrigger;

        // Server-side transactional/lifecycle state (accessed on Unity main thread).
        private PendingUpgradeState pendingUpgrade;
        private string equipReconciliationReason;
        private EquipTransactionSnapshot blockedEquipBaseline;
        private CompensatedEquipWatch compensatedEquipWatch;

        internal WorldActionExecutor(
            MainThreadDispatcher dispatcher,
            Func<WorldSnapshotDto> captureWorldOnMainThread,
            Action<string> log,
            INativeLevelUpPrimitives levelUpPrimitives = null,
            INativeEquipPrimitives equipPrimitives = null,
            int settlePollMs = WorldSettlePollMs,
            int settleMaxWaitMs = WorldSettleMaxWaitMs,
            INativeStorePrimitives storePrimitives = null,
            INativeRoutePrimitives routePrimitives = null,
            INativePartyMpPrimitives partyMpPrimitives = null,
            INativeDrawPrimitives drawPrimitives = null,
            DrawJournal drawJournal = null,
            Func<long> frameClock = null,
            Func<CommandRequest, WorldSnapshotDto, WorldTriggerResult> frameTrigger = null)
        {
            this.dispatcher = dispatcher;
            this.frameClock = frameClock;
            this.frameTrigger = frameTrigger ?? ValidateAndTriggerOnMainThread;
            if (frameClock != null) frameSettlement = new WorldFrameSettlementEngine<FrameResult>(frameClock);
            this.captureWorldOnMainThread = captureWorldOnMainThread;
            this.log = log ?? (_ => { });
            this.levelUpPrimitives = levelUpPrimitives ?? UnityNativeLevelUpPrimitives.Instance;
            this.equipPrimitives = equipPrimitives ?? UnityNativeEquipPrimitives.Instance;
            this.storePrimitives = storePrimitives ?? UnityNativeStorePrimitives.Instance;
            this.routePrimitives = routePrimitives ?? UnityNativeRoutePrimitives.Instance;
            this.partyMpPrimitives = partyMpPrimitives ?? new UnityNativePartyMpPrimitives();
            this.drawPrimitives = drawPrimitives;
            this.drawJournal = drawJournal;
            drawWriteBlocked = drawRecoveryRequired = drawJournal != null && drawJournal.recoveryRequired;
            this.settlePollMs = settlePollMs > 0 ? settlePollMs : WorldSettlePollMs;
            this.settleMaxWaitMs = settleMaxWaitMs > 0 ? settleMaxWaitMs : WorldSettleMaxWaitMs;
        }

        internal bool IsEquipReconciliationRequired { get { return !string.IsNullOrEmpty(equipReconciliationReason); } }
        internal string EquipReconciliationReason { get { return equipReconciliationReason; } }
        internal string PendingUpgradePhase { get { return pendingUpgrade != null ? pendingUpgrade.phase : null; } }
        internal int PendingUpgradeCompletedChoices { get { return pendingUpgrade != null ? pendingUpgrade.completedSkillSelections : 0; } }
        internal int PendingUpgradeExpectedChoices { get { return pendingUpgrade != null ? pendingUpgrade.expectedSkillSelections : 0; } }

        internal WorldWriteProtectionDto GetWriteProtectionState()
        {
            // Snapshot and health readers only copy the equip latch. Equip execution
            // and explicit reconciliation own drift detection (native stat reads can mutate HP).
            return new WorldWriteProtectionDto
            {
                equipWriteBlocked = !string.IsNullOrEmpty(equipReconciliationReason),
                equipReconciliationReason = equipReconciliationReason,
                upgradeWriteBlocked = pendingUpgrade != null,
                upgradePendingPhase = pendingUpgrade != null ? pendingUpgrade.phase : null,
                upgradeOriginCommandId = pendingUpgrade != null ? pendingUpgrade.originCommandId : null,
                upgradeCharIndex = pendingUpgrade != null ? (int?)pendingUpgrade.charIndex : null,
                drawWriteBlocked = drawWriteBlocked,
                drawRecoveryRequired = drawRecoveryRequired,
                draw = DescribePendingDraw()
            };
        }

        // Owned by the main thread after the frame engine hands off an Ark walk.
        private LocomotionJob legacyFrameWalk;

        internal bool HasQueuedFrameSettlement
        {
            get { return frameSettlement != null && frameSettlement.HasQueuedWork; }
        }

        internal void StepFrameSettlement(int frame)
        {
            if (frameSettlement != null) frameSettlement.Step(frame);
        }

        internal void StopFrameSettlement()
        {
            if (frameSettlement != null) frameSettlement.Stop();
            if (legacyFrameWalk != null) legacyFrameWalk.StopLegacyWalk();
        }

        internal void ResumeFrameSettlement()
        {
            if (frameSettlement != null) frameSettlement.Resume();
        }

        internal CommandResultDto Execute(
            CommandRequest request,
            long receivedAt,
            CancellationToken shutdownToken,
            Action onLateCompletion,
            out int httpStatusCode,
            out bool leaseTransferredToMainThread)
        {
            leaseTransferredToMainThread = false;
            WorldRoute route = FindRoute(request.commandType);
            bool waitsForLoad = route != null && route.WaitForLoad;
            bool dialogueAdvance = request.commandType == "dialogue_advance";
            int timeoutMs = WorldTimeout(request.timeoutMs, route != null ? route.DefaultTimeoutMs : DefaultWorldTimeoutMs);
            var startupTimer = Stopwatch.StartNew();

            WorldTriggerResult trig;
            if (frameSettlement == null && route != null && route.Frames == FrameMode.Required)
            {
                httpStatusCode = 503;
                return BuildWorldResult(request, CommandStatus.Failed, false, "FRAME_SETTLEMENT_UNAVAILABLE",
                    "World frame settlement is unavailable.", ExecutionStage.NotStarted, receivedAt, null, null, null);
            }
            if (frameSettlement != null && UsesFrameSettlement(request.commandType))
            {
                FrameResult framed = AwaitFrameSettlement(request, receivedAt, timeoutMs, shutdownToken);
                if (framed.LegacyTrigger == null)
                {
                    httpStatusCode = framed.HttpStatus;
                    return framed.Receipt;
                }
                trig = framed.LegacyTrigger;
            }
            else
            {
                DispatchOutcome<WorldTriggerResult> dispatch = dispatcher.InvokeCancellable(
                    () => ValidateAndTriggerOnMainThread(request),
                    timeoutMs,
                    shutdownToken,
                    onLateCompletion: onLateCompletion);

                if (dispatch.Kind == DispatchResultKind.ShuttingDown)
                {
                    httpStatusCode = 503;
                    return BuildWorldResult(request, CommandStatus.Failed, false, "SHUTTING_DOWN",
                        "GameBridge is shutting down.", ExecutionStage.NotStarted, receivedAt, null, null, null);
                }
                if (dispatch.Kind == DispatchResultKind.CancelledBeforeStart)
                {
                    httpStatusCode = 504;
                    var r = BuildWorldResult(request, CommandStatus.Failed, false, "MAIN_THREAD_NOT_STARTED_TIMEOUT",
                        "Timed out waiting for Unity main thread before world command started.", ExecutionStage.NotStarted, receivedAt, null, null, null);
                    r.retryable = true;
                    r.retryRequiresNewCommandId = true;
                    return r;
                }
                if (dispatch.Kind == DispatchResultKind.TimedOutWhileRunning)
                {
                    leaseTransferredToMainThread = true;
                    httpStatusCode = 504;
                    return BuildWorldResult(request, CommandStatus.OutcomeUnknown, false, "OUTCOME_UNKNOWN",
                        "Timed out while world command was executing on main thread.", ExecutionStage.SideEffectPossible, receivedAt, null, null, null);
                }
                if (dispatch.Kind == DispatchResultKind.Faulted)
                {
                    httpStatusCode = 500;
                    Exception ex = dispatch.Exception;
                    var r = BuildWorldResult(request, CommandStatus.OutcomeUnknown, false, "WORLD_ACTION_EXCEPTION",
                        "World command threw exception: " + (ex != null ? ex.GetType().Name : "unknown"),
                        ExecutionStage.SideEffectPossible, receivedAt, null, null, null);
                    if (ex != null)
                    {
                        r.errorType = ex.GetType().FullName;
                        r.errorMessage = "Native action failed. Reconcile the outcome before deciding.";
                    }
                    return r;
                }

                trig = dispatch.Value;
            }

            if (trig != null && trig.outcomeUnknown)
            {
                httpStatusCode = trig.httpStatusCode > 0 ? trig.httpStatusCode : 500;
                WorldSnapshotDto latestUnknown = trig.beforeSnapshot;
                try
                {
                    WorldSnapshotDto fresh = dispatcher.Invoke(captureWorldOnMainThread, 1500, shutdownToken);
                    if (fresh != null) latestUnknown = fresh;
                }
                catch (Exception) { }
                return BuildWorldResult(
                    request,
                    CommandStatus.OutcomeUnknown,
                    false,
                    trig.errorCode ?? "OUTCOME_UNKNOWN",
                    trig.message ?? "World command outcome could not be confirmed after possible side effect.",
                    ExecutionStage.SideEffectPossible,
                    receivedAt,
                    latestUnknown,
                    trig.verificationOverride,
                    trig.detail);
            }
            if (trig != null && trig.failedCleanly)
            {
                httpStatusCode = trig.httpStatusCode > 0 ? trig.httpStatusCode : 500;
                WorldSnapshotDto latestFailed = trig.beforeSnapshot;
                try
                {
                    WorldSnapshotDto fresh = dispatcher.Invoke(captureWorldOnMainThread, 1500, shutdownToken);
                    if (fresh != null) latestFailed = fresh;
                }
                catch (Exception) { }
                return BuildWorldResult(
                    request,
                    CommandStatus.Failed,
                    false,
                    trig.errorCode ?? "WORLD_ACTION_FAILED",
                    trig.message ?? "World command failed and was cleanly compensated.",
                    ExecutionStage.Completed,
                    receivedAt,
                    latestFailed,
                    trig.verificationOverride,
                    trig.detail);
            }
            if (trig == null || !trig.triggered)
            {
                httpStatusCode = trig != null ? trig.httpStatusCode : 409;
                return BuildWorldResult(
                    request,
                    CommandStatus.Rejected,
                    false,
                    trig != null ? trig.errorCode : "WORLD_ACTION_REJECTED",
                    trig != null ? trig.message : "World command rejected.",
                    ExecutionStage.Validating,
                    receivedAt,
                    trig != null ? trig.beforeSnapshot : null,
                    trig != null ? trig.verificationOverride : null,
                    null);
            }

            // If this world command launched an asynchronous physics-driven locomotion coroutine,
            // wait cleanly for the walk coroutine to finish while holding the single-flight lease.
            if (trig.locomotionJob != null)
            {
                LocomotionJob job = trig.locomotionJob;
                var walkSw = Stopwatch.StartNew();
                int walkLimitMs = Math.Max(timeoutMs, job.MaxWaitMs);
                while (!job.DoneEvent.WaitOne(50))
                {
                    if (shutdownToken.IsCancellationRequested)
                    {
                        job.CancelRequested = true;
                        break;
                    }
                    if (walkSw.ElapsedMilliseconds >= walkLimitMs)
                    {
                        job.DeadlineReached = true;
                        job.CancelRequested = true;
                        job.DoneEvent.WaitOne(250);
                        break;
                    }
                }
                if (!job.DoneEvent.WaitOne(0))
                {
                    leaseTransferredToMainThread = true;
                    ThreadPool.RegisterWaitForSingleObject(job.DoneEvent,
                        (_, timedOut) => { if (onLateCompletion != null) onLateCompletion(); },
                        null, Timeout.Infinite, true);
                    httpStatusCode = 504;
                    return BuildWorldResult(request, CommandStatus.OutcomeUnknown, false, "OUTCOME_UNKNOWN",
                        "Movement did not stop within the cancellation window.", ExecutionStage.SideEffectPossible,
                        receivedAt, trig.beforeSnapshot, null, null);
                }
                if (job.StoppedOnDisable)
                {
                    httpStatusCode = job.HttpStatusCode;
                    return BuildWorldResult(request, CommandStatus.OutcomeUnknown, false, job.ErrorCode,
                        job.Detail, ExecutionStage.SideEffectPossible, receivedAt, trig.beforeSnapshot, null, null);
                }
                if (!string.IsNullOrEmpty(job.Detail))
                {
                    trig.detail = job.Detail;
                }
                if (!job.Succeeded)
                {
                    WorldSnapshotDto fresh = null;
                    try { fresh = dispatcher.Invoke(captureWorldOnMainThread, 1500, shutdownToken); }
                    catch (Exception) { }
                    var failure = BuildLocomotionFailure(request, receivedAt, trig.beforeSnapshot, fresh, job);
                    httpStatusCode = failure.HttpStatus;
                    return failure.Receipt;
                }
                if (job.ImmediateConfirm)
                {
                    trig.actionEvidenceVerified = true;
                    trig.verificationOverride = new CommandVerificationDto
                    {
                        accepted = true,
                        executed = true,
                        effectObserved = true,
                        evidenceType = "LOCOMOTION_MOVED",
                        lifecyclePhase = "LOCOMOTION_COMPLETED"
                    };
                }
            }

            if (trig.settleThroughRequestTimeout)
            {
                waitsForLoad = true;
                if (!request.timeoutMs.HasValue) timeoutMs = SceneLoadTimeoutMs;
            }

            // Unified world-action completion contract:
            // A world command may ONLY conclude as SUCCEEDED / Completed when action-specific
            // postcondition evidence is explicitly verified (via customSettleEvaluator or Verified()).
            // Generic stateHash deltas or returning from a native call NEVER suffice on their own.
            WorldSnapshotDto before = trig.beforeSnapshot;
            WorldSnapshotDto latest = before;
            var sw = Stopwatch.StartNew();
            int settleLimit = waitsForLoad || dialogueAdvance
                ? Math.Max(0, timeoutMs - (int)startupTimer.ElapsedMilliseconds)
                : Math.Min(settleMaxWaitMs, timeoutMs);

            if (trig.customSettleEvaluator != null)
            {
                CustomSettleDecision finalDecision = null;
                int finalPollWindow = Math.Min(WorldSettleFinalPollWindowMs, settleLimit / 2);
                int remaining;
                while ((remaining = settleLimit - (int)sw.ElapsedMilliseconds) > 0
                    && !shutdownToken.IsCancellationRequested)
                {
                    // Give the evaluator a final pass within the same budget to report action-specific
                    // timeout evidence. Leave a dispatch window when sleeping between polls.
                    bool finalPoll = remaining <= finalPollWindow + settlePollMs;
                    var poll = dispatcher.InvokeCancellable(() =>
                    {
                        WorldSnapshotDto snap = captureWorldOnMainThread != null ? captureWorldOnMainThread() : null;
                        return Tuple.Create(snap, trig.customSettleEvaluator(snap, finalPoll));
                    }, Math.Min(WorldSettleDispatchTimeoutMs, remaining), shutdownToken, onLateCompletion,
                        completionTimeoutMs: waitsForLoad ? remaining : 0);

                    if (poll.Kind == DispatchResultKind.Completed)
                    {
                        if (poll.Value.Item1 != null) latest = poll.Value.Item1;
                        if (poll.Value.Item2 != null && poll.Value.Item2.done)
                        {
                            finalDecision = poll.Value.Item2;
                            break;
                        }
                        if (finalPoll) break;
                    }
                    else if (poll.Kind != DispatchResultKind.CancelledBeforeStart)
                    {
                        leaseTransferredToMainThread = poll.Kind == DispatchResultKind.TimedOutWhileRunning;
                        finalDecision = CustomSettleDecision.Unknown(
                            500,
                            "SETTLE_POLL_EXCEPTION",
                            "Exception during async lifecycle settle poll: "
                                + (poll.Exception != null ? poll.Exception.Message : poll.Kind.ToString()),
                            trig.verificationOverride != null ? trig.verificationOverride.lifecyclePhase : null);
                        break;
                    }

                    remaining = settleLimit - (int)sw.ElapsedMilliseconds;
                    int delay = Math.Min(settlePollMs, remaining - finalPollWindow);
                    if (delay > 0) shutdownToken.WaitHandle.WaitOne(delay);
                }

                if (finalDecision == null)
                {
                    finalDecision = CustomSettleDecision.Unknown(504, "OUTCOME_UNKNOWN", "Async settle timed out without decision.", null);
                }

                if (trig.unreadableDecision != null && !finalDecision.ok &&
                    (finalDecision.errorCode == "SETTLE_POLL_EXCEPTION" || finalDecision.errorCode == "OUTCOME_UNKNOWN"))
                    finalDecision = trig.unreadableDecision;

                if (finalDecision.ok && finalDecision.drawEvidence != null)
                {
                    try
                    {
                        var released = dispatcher.Invoke(captureWorldOnMainThread, 1500, shutdownToken);
                        if (released != null) latest = released;
                    }
                    catch (Exception) { }
                }

                return BuildCustomWorldResult(request, receivedAt, trig, latest, finalDecision, out httpStatusCode);
            }

            if (HasVerifiedActionEvidence(request.commandType, trig))
            {
                try { latest = dispatcher.Invoke(captureWorldOnMainThread, 1500, shutdownToken) ?? before; }
                catch (Exception) { }
                httpStatusCode = 200;
                return BuildVerifiedWorldResult(request, receivedAt, trig, latest);
            }

            // Default fail-closed path: no action-specific postcondition evidence was provided.
            // Collect a fresh snapshot for diagnostics only; NEVER promote a generic stateHash delta
            // or silent native return into 200 SUCCEEDED / Completed.
            bool genericHashOrModeChanged = false;
            while (sw.ElapsedMilliseconds < settleLimit && !shutdownToken.IsCancellationRequested)
            {
                Thread.Sleep(settlePollMs);
                try
                {
                    WorldSnapshotDto after = dispatcher.Invoke(captureWorldOnMainThread, 1500, shutdownToken);
                    if (after != null)
                    {
                        latest = after;
                        genericHashOrModeChanged = before == null
                            || !string.Equals(before.sceneMode, after.sceneMode, StringComparison.Ordinal)
                            || !string.Equals(before.stateHash, after.stateHash, StringComparison.Ordinal);
                        if (genericHashOrModeChanged)
                        {
                            break;
                        }
                    }
                }
                catch (Exception)
                {
                    break;
                }
            }

            string diff = (before != null ? before.sceneMode : "null") + "->" + (latest != null ? latest.sceneMode : "null");
            if (!string.IsNullOrEmpty(trig.detail))
            {
                diff = diff + " (" + trig.detail + ")";
            }
            diff = diff + " [genericHashDelta=" + (genericHashOrModeChanged ? "true" : "false") + "]";

            CommandVerificationDto verif = trig.verificationOverride != null ? trig.verificationOverride.Clone() : new CommandVerificationDto();
            verif.accepted = true;
            verif.executed = true;
            verif.effectObserved = false;
            verif.evidenceType = "NONE_UNVERIFIED";
            verif.lifecyclePhase = "ACTION_EVIDENCE_UNVERIFIED";
            verif.beforeStateHash = before != null ? before.stateHash : null;
            verif.afterStateHash = latest != null ? latest.stateHash : null;
            verif.beforeSequence = before != null ? before.sequence : 0;
            verif.afterSequence = latest != null ? latest.sequence : 0;
            verif.diffSummary = diff;

            httpStatusCode = 500;
            return BuildWorldResult(
                request,
                CommandStatus.OutcomeUnknown,
                false,
                "ACTION_EVIDENCE_UNVERIFIED",
                "World command '" + request.commandType + "' invoked native call, but lacks action-specific outcome verification; refusing to report SUCCEEDED / Completed.",
                ExecutionStage.SideEffectPossible,
                receivedAt,
                latest,
                verif,
                diff);
        }
    }
}
