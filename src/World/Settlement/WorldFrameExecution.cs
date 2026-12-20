using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        private sealed class FrameResult
        {
            internal CommandResultDto Receipt;
            internal int HttpStatus;
            internal WorldTriggerResult LegacyTrigger;
        }

        // Independent of the per-frame clock and the caller's cancellation token.
        internal int FrameFaultGraceMs = 4000;
        private LocomotionJob activeFrameWalk;

        internal void CheckWalkPermission()
        {
            var walk = activeFrameWalk ?? legacyFrameWalk;
            if (walk != null) walk.StopIfDenied();
        }

        private static void RetainFrameLease(CommandExecutor.CommandLease lease, Task<FrameResult> completion)
        {
            lease.FrameWaitExpired = true;
            completion.ContinueWith(done =>
            {
                // A trigger blocked at the deadline may hand a live walk to the legacy
                // path after the HTTP owner has already left. Wait for its actual stop.
                var legacy = done.Result.LegacyTrigger;
                var walk = legacy != null ? legacy.locomotionJob : null;
                if (walk != null && !walk.DoneEvent.WaitOne(0))
                    ThreadPool.RegisterWaitForSingleObject(walk.DoneEvent, (_, timedOut) => lease.NativeStopped(),
                        null, Timeout.Infinite, true);
                else lease.NativeStopped();
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        private FrameResult AwaitFrameSettlement(CommandRequest request, long receivedAt, int timeoutMs,
            CancellationToken shutdownToken)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var lease = Volatile.Read(ref boundLease);
            var permission = WorldPermission(request);
            WorldTriggerResult trigger = null;
            WorldSnapshotDto latest = null;
            var work = frameSettlement.Enqueue(timeoutMs, current =>
            {
                Func<WorldSnapshotDto> capture = () =>
                {
                    current.CaptureCount++;
                    WorldSnapshotDto snapshot = captureWorldOnMainThread();
                    if (snapshot != null) latest = snapshot;
                    return snapshot;
                };
                var before = capture();
                if (current.StopRequested) return null;
                if (shutdownToken.IsCancellationRequested || frameClock() >= current.Deadline)
                {
                    current.CompleteInTriggerFrame = true;
                    return _ => current.Abort(shutdownToken.IsCancellationRequested
                        ? WorldFrameSettlementEngine<FrameResult>.Exit.QueueCancelled
                        : WorldFrameSettlementEngine<FrameResult>.Exit.QueueTimeout, null);
                }
                if (current.WaitExpired)
                {
                    current.CompleteInTriggerFrame = true;
                    return _ => current.Abort(WorldFrameSettlementEngine<FrameResult>.Exit.Deadline, null);
                }
                trigger = CheckWorldWrite(permission, before) ?? frameTrigger(request, before);
                if (trigger != null && trigger.locomotionJob != null)
                    trigger.locomotionJob.BindPermission(permission);
                return BeginFrameProbe(request, receivedAt, timeoutMs, current, trigger, capture);
            }, (exit, error) =>
            {
                var walk = trigger != null ? trigger.locomotionJob : null;
                if (walk != null && walk.PassageNotInvoked)
                {
                    walk.CancelRequested = true;
                    return BuildLocomotionFailure(request, receivedAt, trigger.beforeSnapshot, null, walk);
                }
                bool timedOutInQueue = exit == WorldFrameSettlementEngine<FrameResult>.Exit.QueueTimeout;
                bool unexecuted = timedOutInQueue || exit == WorldFrameSettlementEngine<FrameResult>.Exit.QueueCancelled;
                var result = new FrameResult
                {
                    HttpStatus = timedOutInQueue ? 504 : unexecuted ? 503 : error == null ? 504 : 500,
                    Receipt = BuildWorldResult(request, unexecuted ? CommandStatus.Failed : CommandStatus.OutcomeUnknown,
                        false, timedOutInQueue ? "MAIN_THREAD_NOT_STARTED_TIMEOUT" : unexecuted ? "SHUTTING_DOWN" : "OUTCOME_UNKNOWN",
                        timedOutInQueue ? "Timed out before the world command started." :
                        unexecuted ? "GameBridge is shutting down." :
                        error != null ? "Frame settlement failed: " + error.Message :
                        "Frame settlement ended without verifiable action evidence.",
                        unexecuted ? ExecutionStage.NotStarted : ExecutionStage.SideEffectPossible,
                        receivedAt, unexecuted ? null : latest, trigger != null ? trigger.verificationOverride : null, null)
                };
                result.Receipt.retryable = result.Receipt.retryRequiresNewCommandId = timedOutInQueue;
                return result;
            }, shutdownToken);

            // The cancellation token belongs to admission. Once started, the receipt still
            // flows through CommandExecutor.FinalizeAndStore before its finally releases the lease.
            try
            {
                if (!work.Completion.Task.Wait(timeoutMs, shutdownToken))
                    frameSettlement.CancelQueued(work, true);
            }
            catch (OperationCanceledException)
            {
                frameSettlement.CancelQueued(work, false);
            }
            if (!WorldFrameSettlementEngine<FrameResult>.WaitForCompletion(work, elapsed, FrameFaultGraceMs))
            {
                if (lease != null) RetainFrameLease(lease, work.Completion.Task);
                // Do not race Unity-owned snapshots/verification or publish a second receipt.
                return new FrameResult
                {
                    HttpStatus = 504,
                    Receipt = BuildWorldResult(request, CommandStatus.OutcomeUnknown, false, "OUTCOME_UNKNOWN",
                        "Frame settlement stalled. The write lease remains held until the native work stops.",
                        ExecutionStage.SideEffectPossible, receivedAt, null, null, null)
                };
            }
            FrameResult completed = work.Completion.Task.Result;
            string timing = work.TimingSummary();
            try { log("World frame settlement " + request.commandId + " " + request.commandType + " " + timing); }
            catch (Exception) { }
            if (completed.Receipt != null && !(completed.Receipt.errorCode == "HUMAN_CONTROL" &&
                completed.Receipt.executionStage == ExecutionStage.NotStarted))
            {
                var verification = completed.Receipt.verification ?? new CommandVerificationDto();
                // Early rejections and interrupted probes have no custom settlement diff.
                // Only copy the bounded inventory trace, never raw native objects or payloads.
                if (request.commandType == "use_inventory_item" && trigger != null && trigger.detail != null &&
                    trigger.detail.Contains("ITEM_CONTROL_BOUND") && string.IsNullOrEmpty(verification.diffSummary))
                    verification.diffSummary = trigger.detail;
                verification.diffSummary = string.IsNullOrEmpty(verification.diffSummary)
                    ? timing : verification.diffSummary + " | " + timing;
                completed.Receipt.verification = verification;
            }
            return completed;
        }

        private Func<bool, FrameResult> BeginFrameProbe(CommandRequest request, long receivedAt, int timeoutMs,
            WorldFrameSettlementEngine<FrameResult>.Work work, WorldTriggerResult trigger, Func<WorldSnapshotDto> capture)
        {
            if (trigger.legacySettlement)
            {
                var walk = trigger.locomotionJob;
                work.Cleanup = () =>
                {
                    if (work.StopRequested && walk != null) walk.StopLegacyWalk();
                };
                work.CompleteInTriggerFrame = true;
                return _ =>
                {
                    if (walk != null && !walk.Completed)
                    {
                        legacyFrameWalk = walk;
                        walk.OnCompleted = () => legacyFrameWalk = null;
                    }
                    return new FrameResult { LegacyTrigger = trigger };
                };
            }
            if (!trigger.triggered || trigger.failedCleanly || trigger.outcomeUnknown)
            {
                work.CompleteInTriggerFrame = true;
                return _ => new FrameResult
                {
                    HttpStatus = trigger.httpStatusCode,
                    Receipt = BuildWorldResult(request,
                        trigger.outcomeUnknown ? CommandStatus.OutcomeUnknown :
                            trigger.failedCleanly ? CommandStatus.Failed : CommandStatus.Rejected,
                        false, trigger.errorCode, trigger.message,
                        trigger.outcomeUnknown ? ExecutionStage.SideEffectPossible :
                            trigger.failedCleanly ? ExecutionStage.Completed : ExecutionStage.Validating,
                        receivedAt, trigger.beforeSnapshot, trigger.verificationOverride, trigger.detail)
                };
            }

            if (HasVerifiedActionEvidence(request.commandType, trigger))
            {
                return _ =>
                {
                    WorldSnapshotDto latest = trigger.beforeSnapshot;
                    try { latest = capture() ?? latest; }
                    catch (Exception) { }
                    return new FrameResult
                    {
                        HttpStatus = 200,
                        Receipt = BuildVerifiedWorldResult(request, receivedAt, trigger, latest)
                    };
                };
            }

            LocomotionJob job = trigger.locomotionJob;
            activeFrameWalk = job;
            work.Cleanup = () =>
            {
                activeFrameWalk = null;
                try
                {
                    if (job != null && !job.Completed && job.StopFrameWalk != null) job.StopFrameWalk();
                }
                finally
                {
                    if (trigger.frameCleanup != null) trigger.frameCleanup();
                }
            };

            int walkLimit = job == null ? 0 : job.AllowRequestedWalkBudget && request.timeoutMs.HasValue
                ? timeoutMs : Math.Max(timeoutMs, job.MaxWaitMs);
            int settleLimit = request.commandType == "dialogue_advance" ? timeoutMs : trigger.settleThroughRequestTimeout
                ? request.timeoutMs.HasValue ? timeoutMs : SceneLoadTimeoutMs : settleMaxWaitMs;
            if (job != null) work.Deadline = work.EnqueuedAt + walkLimit + settleLimit;
            bool sampleTransition = (job == null || request.commandType == "field_interact_object") &&
                trigger.frameSignal == null && trigger.customSettleEvaluator != null;
            if (sampleTransition && job == null)
            {
                if ((trigger.endgameTransition || trigger.settleThroughRequestTimeout) && !request.timeoutMs.HasValue)
                    work.Deadline = frameClock() + settleLimit;
                else if (!trigger.settleThroughRequestTimeout)
                    work.Deadline = Math.Min(work.Deadline, frameClock() + settleLimit);
            }
            long walkDeadline = work.EnqueuedAt + walkLimit;
            object observed = null;
            bool hasObserved = false;
            object stopSample = null;
            long stopSince = 0;
            return deadline =>
            {
                long now = frameClock();
                if (job != null) job.StopIfDenied();
                if (job != null && !job.Completed && now >= walkDeadline)
                {
                    job.DeadlineReached = true;
                    job.CancelRequested = true;
                }
                // A second read cannot add evidence to a zero-write takeover.
                if (job != null && job.Interruption == "HUMAN_CONTROL" && !job.WriteStarted)
                    return BuildLocomotionFailure(request, receivedAt, trigger.beforeSnapshot, null, job);
                // Ark walks have no overworld grid to prove a short stop. Once
                // cancelled, cleanup stops even a suspended FixedUpdate before release.
                if (job != null && job.PassageNotInvoked && (job.Completed || job.DeadlineReached))
                {
                    WorldSnapshotDto fresh = null;
                    try { fresh = capture(); }
                    catch (Exception) { }
                    return BuildLocomotionFailure(request, receivedAt, trigger.beforeSnapshot, fresh, job);
                }
                if (job != null && job.Interruption != null)
                    return BuildLocomotionFailure(request, receivedAt, trigger.beforeSnapshot, capture(), job);
                if (job != null && !job.Completed) return null;

                bool transitionPending = job != null && job.IsWalkTransitionPending != null && job.IsWalkTransitionPending();
                bool cancelledWalk = job != null && !job.RedWildernessTouched && !transitionPending &&
                    job.DeadlineReached && job.PathStopReason == "WALK_CANCELLED";
                bool shortStop = job != null && !job.RedWildernessTouched && !transitionPending && (job.PathStopReason == "BLOCKED_BY_COLLISION" ||
                    job.PathStopReason == "WALK_SEGMENT_TIMEOUT");
                object signal = trigger.frameSignal != null ? trigger.frameSignal() : null;
                bool stopSettled = false;
                if (cancelledWalk || shortStop)
                {
                    object grid = job.ReadStoppedGrid != null ? job.ReadStoppedGrid() : null;
                    if (grid == null || !Equals(grid, stopSample))
                    {
                        stopSample = grid;
                        stopSince = now;
                    }
                    stopSettled = grid != null && now - stopSince >= WalkStopStabilityMs;
                    if (cancelledWalk && !stopSettled && !deadline) return null;
                    var battle = shortStop ? BattleSystem.instance : null;
                    signal = Tuple.Create(signal, grid, stopSettled, battle != null && !battle.BattleEndBool);
                }
                if (!deadline && !sampleTransition && (signal == null || (hasObserved && Equals(signal, observed))))
                    return null;
                observed = signal;
                hasObserved = true;
                WorldSnapshotDto snapshot = capture();
                if (request.commandType == "overworld_move_direction" && job != null &&
                    !job.RedWildernessTouched && !transitionPending && !job.Succeeded)
                    return BuildLocomotionFailure(request, receivedAt, trigger.beforeSnapshot, snapshot, job);
                bool gridProven = stopSettled && SnapshotMatchesGrid(snapshot, stopSample as Tuple<int, int>);
                bool shortStopBattle = shortStop && snapshot != null && IsBattleScene(snapshot.sceneMode);
                if (job != null && !job.Succeeded && gridProven)
                {
                    return new FrameResult
                    {
                        HttpStatus = job.HttpStatusCode,
                        Receipt = BuildWorldResult(request, CommandStatus.Rejected, false, job.ErrorCode,
                            job.Detail, ExecutionStage.Completed, receivedAt, snapshot, null, job.Detail)
                    };
                }

                CustomSettleDecision decision = null;
                // WalkPath dispatches a tile interaction only on ARRIVED. A collision
                // before dispatch must not wait for a chooser that cannot open.
                bool stoppedBeforeInteraction = shortStop && request.commandType == "overworld_interact_tile" &&
                    job.TriggeredEvent == null && !job.BossBattleStarted && !job.ImmediateConfirm;
                if ((cancelledWalk || stoppedBeforeInteraction) && gridProven && request.payload != null &&
                    request.payload.x.HasValue && request.payload.y.HasValue && !job.CampFacilityApproach)
                    decision = EvaluateDeadlineWalk(trigger.beforeSnapshot, snapshot, deadline, true, true,
                        request.payload.x.Value, request.payload.y.Value, job.PathDistance, job.Detail,
                        request.commandType == "overworld_interact_tile", stoppedBeforeInteraction ? job.PathStopReason : null);
                else if ((!shortStop && !cancelledWalk || gridProven || shortStopBattle) && trigger.customSettleEvaluator != null)
                    decision = trigger.customSettleEvaluator(snapshot != null && WorldStateReader.IsValidStateHash(snapshot.stateHash)
                        ? snapshot : null, deadline || (shortStop && gridProven) || (cancelledWalk && gridProven));

                if (deadline && (decision == null || !decision.done))
                    decision = CustomSettleDecision.Unknown(504, "OUTCOME_UNKNOWN",
                        "Frame settlement ended without verifiable action evidence.", "FRAME_SETTLEMENT_DEADLINE", trigger.detail);
                if (decision == null || !decision.done) return null;
                if (deadline && !sampleTransition && decision.status == CommandStatus.OutcomeUnknown)
                {
                    decision.errorCode = "OUTCOME_UNKNOWN";
                    decision.httpStatusCode = 504;
                }
                var result = new FrameResult();
                result.Receipt = BuildCustomWorldResult(request, receivedAt, trigger, snapshot, decision, out result.HttpStatus);
                return result;
            };
        }

        private FrameResult BuildLocomotionFailure(CommandRequest request, long receivedAt,
            WorldSnapshotDto before, WorldSnapshotDto fresh, LocomotionJob job)
        {
            // A missed passage proves nothing about movement on the approach.
            // On takeover, use the same first-write boundary as every other walk.
            if (job.PassageNotInvoked && job.Interruption != "HUMAN_CONTROL")
            {
                string code = job.Interruption ?? job.ErrorCode ?? "ARK_PASSAGE_NOT_REACHED";
                var verification = new CommandVerificationDto
                {
                    accepted = false, executed = false, effectObserved = false,
                    lifecyclePhase = "ARK_PASSAGE_NOT_INVOKED",
                    beforeStateHash = before.stateHash, beforeSequence = before.sequence,
                    afterStateHash = fresh != null ? fresh.stateHash : null,
                    afterSequence = fresh != null ? fresh.sequence : 0,
                    diffSummary = ArkPassageTrace(job, false, "not_invoked")
                };
                return new FrameResult
                {
                    HttpStatus = job.Interruption != null ? 403 : 409,
                    Receipt = BuildWorldResult(request, CommandStatus.Rejected, false, code,
                        "The Ark passage was not invoked. Reobserve the current position.",
                        ExecutionStage.NotStarted, receivedAt, fresh ?? before, verification, null)
                };
            }
            if (job.Interruption != null)
            {
                bool uncertain = job.WriteStarted;
                return new FrameResult
                {
                    HttpStatus = job.HttpStatusCode,
                    Receipt = BuildWorldResult(request, uncertain ? CommandStatus.OutcomeUnknown : CommandStatus.Rejected,
                        false, uncertain ? "OUTCOME_UNKNOWN" : job.Interruption, job.Detail,
                        uncertain ? ExecutionStage.SideEffectPossible : ExecutionStage.Validating,
                        receivedAt, fresh ?? before, new CommandVerificationDto
                        {
                            accepted = true, executed = uncertain, lifecyclePhase = job.Interruption,
                            evidenceType = "NONE_UNVERIFIED", retryPolicy = "DO_NOT_RETRY_SAME_INTENT"
                        }, job.Detail)
                };
            }
            bool physicalBlock = IsDirectionalPhysicalBlock(job.ErrorCode);
            if ((job.ErrorCode == "NO_MOVEMENT" || physicalBlock) &&
                !(physicalBlock && before != null && before.sceneMode == "overworld"
                    ? SameDirectionalFieldPosition(before, fresh)
                    : DirectionalWalkStateUnchanged(before, fresh)))
            {
                return new FrameResult
                {
                    HttpStatus = 500,
                    Receipt = BuildWorldResult(request, CommandStatus.OutcomeUnknown, false, "ACTION_EVIDENCE_UNVERIFIED",
                        "The player did not visibly move, but an unchanged world could not be verified.",
                        ExecutionStage.SideEffectPossible, receivedAt, fresh ?? before, null, job.Detail)
                };
            }

            return new FrameResult
            {
                HttpStatus = job.HttpStatusCode > 0 ? job.HttpStatusCode : 409,
                Receipt = BuildWorldResult(request, CommandStatus.Rejected, false,
                    job.ErrorCode == "BLOCKED_BY_COLLISION" ? "LOCOMOTION_BLOCKED" : job.ErrorCode ?? "LOCOMOTION_BLOCKED",
                    job.Detail ?? "Locomotion could not complete.",
                    ExecutionStage.Completed, receivedAt, fresh ?? before, null, job.Detail)
            };
        }

        private static bool SnapshotMatchesGrid(WorldSnapshotDto snapshot, Tuple<int, int> grid)
        {
            return grid != null && snapshot != null && WorldStateReader.IsValidStateHash(snapshot.stateHash) &&
                snapshot.sceneMode == "overworld" && snapshot.overworld != null &&
                snapshot.overworld.playerX == grid.Item1 && snapshot.overworld.playerY == grid.Item2 &&
                !snapshot.overworld.movementLocked && !snapshot.overworld.fullMapOpen;
        }
    }
}
