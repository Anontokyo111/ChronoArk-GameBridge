using System;
using System.Collections.Concurrent;
using System.Threading;

namespace ChronoArkGameBridge
{
    internal enum EffectObservationKind
    {
        NotObserved = 0,
        Confirmed = 1,
        Indeterminate = 2
    }

    internal sealed class EffectObservation
    {
        internal EffectObservationKind Kind;
        internal string Summary;
        internal string IndeterminateReason;
        internal string ErrorCode;
        internal string EvidenceType;
    }

    /// <summary>
    /// Immutable point-in-time diagnostic snapshot of an in-flight command (A2-05).
    /// Published and read via a single volatile reference so Stage, BeforeSnapshot,
    /// and LastObservedSequence are always mutually consistent without locking the main thread.
    /// </summary>
    internal sealed class ExecutionDiagnosticSnapshot
    {
        internal readonly string Stage;
        internal readonly DecisionSnapshotDto BeforeSnapshot;
        internal readonly long? LastObservedSequence;

        internal ExecutionDiagnosticSnapshot(string stage, DecisionSnapshotDto beforeSnapshot, long? lastObservedSequence)
        {
            Stage = stage;
            BeforeSnapshot = beforeSnapshot;
            LastObservedSequence = lastObservedSequence;
        }
    }

    /// <summary>
    /// Coordinates single-lease mutually exclusive command validation, native execution on the
    /// Unity main thread, post-action settle verification, and OUTCOME_UNKNOWN recovery.
    /// </summary>
    internal sealed partial class CommandExecutor
    {
        private const int DefaultPlayCardTimeoutMs = 8000;
        // Removing the first card can queue several timed bomb effects before the hand stabilizes.
        private const int DefaultExchangeCardTimeoutMs = 15000;
        private const int PlayCardVictorySettleGraceMs = 4000;
        private const int ProgramMasterSettleGraceMs = 12000;
        private const int DefaultEndTurnTimeoutMs = 15000;
        private const int MinTimeoutMs = 100;
        private const int MaxTimeoutMs = 30000;
        private const int DefaultMainThreadCallTimeoutMs = 4000;
        private const int DefaultSettlePollIntervalMs = 60;

        // Action-type-specific stability windows (configurable instead of a single hardcoded constant).
        private const int PlayCardPreStableMs = 100;
        private const int PlayCardPreStableFrames = 2;
        private const int PlayCardPostStableMs = 180;
        private const int PlayCardPostStableFrames = 3;

        private const int EndTurnPreStableMs = 100;
        private const int EndTurnPreStableFrames = 2;
        private const int EndTurnPostStableMs = 300;
        private const int EndTurnPostStableFrames = 4;

        private const long UnixEpochTicks = 621355968000000000L;

        private readonly MainThreadDispatcher dispatcher;
        private readonly BattleEntityRegistry registry;
        private readonly BattleActionGate actionGate;
        private readonly ActionEnumerator enumerator;
        private readonly CommandHistoryStore history;
        private readonly Func<int, int, DecisionSnapshotDto> captureDecisionSnapshotOnMainThread;
        private readonly Action<string> log;
        private readonly BridgeEventLog eventLog;
        private readonly WorldActionExecutor worldExecutor;

        // Optional test seam to inject deterministic trigger behavior without Unity runtime.
        private readonly Func<CommandRequest, bool, int, int, ExecutionTracker, TriggerOutcome> triggerOverride;
        private readonly Func<CommandRequest, GameStateSnapshot, DecisionSnapshotDto,
            BattleTerminalSettlement.ScriptedBattleProgress> readScriptedProgress;
        private readonly int mainThreadCallTimeoutMs;
        private readonly int settlePollIntervalMs;

        // A2-03: Emergency fallback map & degradation latch if primary in-memory history store fails completely.
        private readonly ConcurrentDictionary<string, CommandResultDto> emergencyHistory =
            new ConcurrentDictionary<string, CommandResultDto>(StringComparer.Ordinal);
        private int historyDegraded;

        private int actionInFlight;
        private volatile string activeCommandId;

        internal CommandExecutor(
            MainThreadDispatcher dispatcher,
            BattleEntityRegistry registry,
            BattleActionGate actionGate,
            ActionEnumerator enumerator,
            CommandHistoryStore history,
            Func<int, int, DecisionSnapshotDto> captureDecisionSnapshotOnMainThread,
            Action<string> log,
            BridgeEventLog eventLog = null,
            WorldActionExecutor worldExecutor = null)
            : this(dispatcher, registry, actionGate, enumerator, history, captureDecisionSnapshotOnMainThread, log,
                   null, DefaultMainThreadCallTimeoutMs, DefaultSettlePollIntervalMs, eventLog, worldExecutor)
        {
        }

        internal CommandExecutor(
            MainThreadDispatcher dispatcher,
            BattleEntityRegistry registry,
            BattleActionGate actionGate,
            ActionEnumerator enumerator,
            CommandHistoryStore history,
            Func<int, int, DecisionSnapshotDto> captureDecisionSnapshotOnMainThread,
            Action<string> log,
            Func<CommandRequest, bool, int, int, ExecutionTracker, TriggerOutcome> triggerOverride,
            int mainThreadCallTimeoutMs,
            int settlePollIntervalMs,
            BridgeEventLog eventLog = null,
            WorldActionExecutor worldExecutor = null,
            Func<CommandRequest, GameStateSnapshot, DecisionSnapshotDto,
                BattleTerminalSettlement.ScriptedBattleProgress> scriptedProgressOverride = null)
        {
            this.dispatcher = dispatcher;
            this.registry = registry;
            this.actionGate = actionGate;
            this.enumerator = enumerator;
            this.history = history;
            this.captureDecisionSnapshotOnMainThread = captureDecisionSnapshotOnMainThread;
            this.log = log ?? (_ => { });
            this.eventLog = eventLog;
            this.worldExecutor = worldExecutor;
            this.triggerOverride = triggerOverride;
            readScriptedProgress = scriptedProgressOverride ?? BattleTerminalSettlement.ReadScriptedProgress;
            this.mainThreadCallTimeoutMs = mainThreadCallTimeoutMs > 0 ? mainThreadCallTimeoutMs : DefaultMainThreadCallTimeoutMs;
            this.settlePollIntervalMs = settlePollIntervalMs > 0 ? settlePollIntervalMs : DefaultSettlePollIntervalMs;
        }

        internal bool IsActionInFlight { get { return Volatile.Read(ref actionInFlight) == 1; } }
        internal Func<bool> HumanControlRequested;
        internal bool HumanControl
        {
            get
            {
                var check = HumanControlRequested;
                if (check == null) return false;
                try { return check(); }
                catch (Exception) { return true; }
            }
        }
        internal string ActiveCommandId { get { return activeCommandId; } }
        internal bool IsHistoryDegraded { get { return Volatile.Read(ref historyDegraded) == 1; } }
        internal WorldWriteProtectionDto GetWorldWriteProtection()
        {
            return worldExecutor != null ? worldExecutor.GetWriteProtectionState() : null;
        }

        private void ReleaseLease()
        {
            BattleTerminalSettlement.Cancel();
            activeCommandId = null;
            Volatile.Write(ref actionInFlight, 0);
        }

        private void SafeLog(string message)
        {
            try
            {
                log(message);
            }
            catch (Exception)
            {
                // A2-03: Logging callback faults must never disrupt command execution or error handling.
            }
        }

        private static bool IsSideEffectStage(string stage)
        {
            return stage == ExecutionStage.SideEffectPossible
                || stage == ExecutionStage.Triggered
                || stage == ExecutionStage.Settling;
        }

        internal CommandResultDto Execute(CommandRequest request, CancellationToken shutdownToken, out int httpStatusCode)
        {
            long receivedAt = UtcNowMs();

            if (request == null)
            {
                httpStatusCode = 400;
                return BuildErrorResult(null, null, CommandStatus.Rejected, "INVALID_REQUEST",
                    "Request body is empty or invalid.", false, false, receivedAt, ExecutionStage.NotStarted, null, null, null);
            }

            if (request.protocolVersion != BridgeProtocol.ProtocolVersion)
            {
                httpStatusCode = 400;
                return BuildErrorResult(request.commandId, request.commandType, CommandStatus.Rejected,
                    "UNSUPPORTED_PROTOCOL_VERSION",
                    "Expected protocolVersion=" + BridgeProtocol.ProtocolVersion + ".", false, false, receivedAt,
                    ExecutionStage.NotStarted, null, null, null);
            }

            if (string.IsNullOrEmpty(request.commandId))
            {
                httpStatusCode = 400;
                return BuildErrorResult(null, request.commandType, CommandStatus.Rejected, "MISSING_COMMAND_ID",
                    "commandId is required for idempotency.", false, false, receivedAt, ExecutionStage.NotStarted, null, null, null);
            }

            if (string.IsNullOrEmpty(request.commandType))
            {
                httpStatusCode = 400;
                return BuildErrorResult(request.commandId, null, CommandStatus.Rejected, "MISSING_COMMAND_TYPE",
                    "commandType is required.", false, false, receivedAt, ExecutionStage.NotStarted, null, null, null);
            }

            // Idempotency check BEFORE acquiring execution lease (handles Found, Evicted, and ReadFault fail-closed).
            CommandResultDto existingResponse;
            if (TryHandleExistingIdempotency(request, receivedAt, out existingResponse, out httpStatusCode))
            {
                return existingResponse;
            }

            // A2-03: Never execute new commands if in-memory idempotency protection is degraded.
            if (Volatile.Read(ref historyDegraded) == 1)
            {
                httpStatusCode = 503;
                return BuildErrorResult(request.commandId, request.commandType, CommandStatus.Rejected,
                    "HISTORY_STORE_DEGRADED",
                    "In-memory idempotency store is degraded; refusing new commands to prevent duplicate execution.",
                    false, false, receivedAt, ExecutionStage.NotStarted, null, null, null);
            }

            // Single-lease non-blocking mutex.
            if (Interlocked.CompareExchange(ref actionInFlight, 1, 0) != 0)
            {
                httpStatusCode = 409;
                return BuildErrorResult(request.commandId, request.commandType, CommandStatus.Rejected,
                    "ACTION_IN_FLIGHT",
                    "Another command (" + (activeCommandId ?? "unknown") + ") is currently executing.",
                    true, false, receivedAt, ExecutionStage.NotStarted, null, null, null);
            }

            activeCommandId = request.commandId;
            bool leaseTransferredToMainThread = false;
            var worldRelease = WorldActionExecutor.IsWorldCommand(request.commandType)
                ? new WorldLeaseRelease(ReleaseLease) : null;
            try
            {
                return ExecuteUnderLease(request, receivedAt, shutdownToken, worldRelease, out httpStatusCode, out leaseTransferredToMainThread);
            }
            finally
            {
                if (!leaseTransferredToMainThread)
                {
                    ReleaseLease();
                }
                else if (worldRelease != null)
                {
                    worldRelease.ReceiptStored();
                }
            }
        }

        private CommandResultDto ExecuteUnderLease(
            CommandRequest request,
            long receivedAt,
            CancellationToken shutdownToken,
            WorldLeaseRelease worldRelease,
            out int httpStatusCode,
            out bool leaseTransferredToMainThread)
        {
            leaseTransferredToMainThread = false;
            var tracker = new ExecutionTracker();

            try
            {
                // Double-check idempotency inside the lease.
                CommandResultDto existingResponse;
                if (TryHandleExistingIdempotency(request, receivedAt, out existingResponse, out httpStatusCode))
                {
                    return existingResponse;
                }

                if (Volatile.Read(ref historyDegraded) == 1)
                {
                    httpStatusCode = 503;
                    return BuildErrorResult(request.commandId, request.commandType, CommandStatus.Rejected,
                        "HISTORY_STORE_DEGRADED",
                        "In-memory idempotency store is degraded; refusing new commands to prevent duplicate execution.",
                        false, false, receivedAt, ExecutionStage.NotStarted, null, null, null);
                }

                if (worldExecutor != null && worldExecutor.IsDrawWriteBlocked
                    && !WorldActionExecutor.IsWorldCommand(request.commandType))
                {
                    httpStatusCode = 409;
                    return BuildErrorResult(request.commandId, request.commandType, CommandStatus.Rejected,
                        "DRAW_WRITE_BLOCKED", "A Draw operation blocks unrelated writes.", false, false,
                        receivedAt, ExecutionStage.NotStarted, null, null, null);
                }

                tracker.SetStage(ExecutionStage.Validating);

                // A2-03: Mandatory pre-execution in-memory idempotency registration.
                // If registration fails, NEVER invoke native game operations.
                Exception regEx;
                if (!TryStoreNonTerminalState(request, CommandStatus.Validating, ExecutionStage.Validating, receivedAt, out regEx))
                {
                    httpStatusCode = 500;
                    SafeLog("执行前幂等登记失败，已中止原生执行 commandId=" + request.commandId + " " + (regEx != null ? regEx.Message : "unknown"));
                    return FinalizeAndStore(BuildErrorResult(
                        request.commandId,
                        request.commandType,
                        CommandStatus.Failed,
                        "HISTORY_REGISTRATION_FAILED",
                        "Failed to register command in idempotency store before execution; native action was NOT invoked.",
                        false,
                        false,
                        receivedAt,
                        ExecutionStage.Validating,
                        regEx,
                        null,
                        null));
                }

                // Keep the rejection in history so a replay cannot execute after handback.
                if (HumanControl)
                {
                    httpStatusCode = 409;
                    return FinalizeAndStore(BuildErrorResult(request.commandId, request.commandType, CommandStatus.Rejected,
                        "HUMAN_CONTROL", "Player has control. Observe only. Discard this intent.",
                        false, false, receivedAt, ExecutionStage.NotStarted, null, null, null));
                }

                // Non-combat / meta-flow world commands routed through WorldActionExecutor under the same lease & idempotency store.
                if (WorldActionExecutor.IsWorldCommand(request.commandType))
                {
                    if (worldExecutor == null)
                    {
                        httpStatusCode = 400;
                        return FinalizeAndStore(BuildErrorResult(request.commandId, request.commandType,
                            CommandStatus.Rejected, "UNSUPPORTED_COMMAND_TYPE",
                            "WorldActionExecutor is not enabled in this runtime.",
                            false, false, receivedAt, ExecutionStage.Validating, null, null, null));
                    }
                    CommandResultDto worldRes = worldExecutor.Execute(
                        request,
                        receivedAt,
                        shutdownToken,
                        worldRelease.NativeStopped,
                        out httpStatusCode,
                        out leaseTransferredToMainThread);
                    return FinalizeAndStore(worldRes);
                }

                return ExecuteBattleCommand(request, receivedAt, shutdownToken, tracker,
                    out httpStatusCode, ref leaseTransferredToMainThread);
            }
            catch (Exception ex)
            {
                // F-004 & A2-03 & A2-05: Guarantee NO command ever remains stuck in VALIDATING or EXECUTING
                // even if logging or history operations throw.
                ExecutionDiagnosticSnapshot diag = tracker.CaptureDiagnostics();
                bool sideEffectPossible = IsSideEffectStage(diag.Stage);

                string terminalStatus = sideEffectPossible ? CommandStatus.OutcomeUnknown : CommandStatus.Failed;
                string errCode = sideEffectPossible ? "UNEXPECTED_POST_TRIGGER_EXCEPTION" : "UNEXPECTED_PRE_TRIGGER_EXCEPTION";
                httpStatusCode = sideEffectPossible ? 504 : 500;
                SafeLog("命令执行兜底异常 commandId=" + request.commandId + " stage=" + diag.Stage + " " + ex);

                return FinalizeAndStore(BuildErrorResult(
                    request.commandId,
                    request.commandType,
                    terminalStatus,
                    errCode,
                    "Unexpected exception during command lifecycle: " + ex.GetType().Name + ": " + ex.Message,
                    false,
                    false,
                    receivedAt,
                    diag.Stage,
                    ex,
                    diag.LastObservedSequence,
                    diag.BeforeSnapshot));
            }
        }

        private sealed class WorldLeaseRelease
        {
            private readonly Action release;
            private readonly object gate = new object();
            private bool nativeStopped;
            private bool receiptStored;

            internal WorldLeaseRelease(Action release) { this.release = release; }

            internal void NativeStopped()
            {
                lock (gate)
                {
                    if (nativeStopped) return;
                    nativeStopped = true;
                    if (!receiptStored) return;
                }
                release();
            }

            internal void ReceiptStored()
            {
                lock (gate)
                {
                    if (receiptStored) return;
                    receiptStored = true;
                    if (!nativeStopped) return;
                }
                release();
            }
        }

        private static long UtcNowMs()
        {
            return (DateTime.UtcNow.Ticks - UnixEpochTicks) / 10000L;
        }

        /// <summary>
        /// A2-05: Lock-free immutable snapshot publication for ExecutionStage, BeforeSnapshot, and LastObservedSequence.
        /// </summary>
        internal sealed class ExecutionTracker
        {
            private volatile ExecutionDiagnosticSnapshot current =
                new ExecutionDiagnosticSnapshot(ExecutionStage.NotStarted, null, null);

            internal string Stage
            {
                get { return current.Stage; }
                set { SetStage(value); }
            }

            internal DecisionSnapshotDto BeforeSnapshot
            {
                get { return current.BeforeSnapshot; }
                set { SetBeforeSnapshot(value); }
            }

            internal long? LastObservedSequence
            {
                get { return current.LastObservedSequence; }
                set { UpdateSequence(value); }
            }

            internal void SetStage(string stage)
            {
                ExecutionDiagnosticSnapshot prev = current;
                current = new ExecutionDiagnosticSnapshot(stage, prev.BeforeSnapshot, prev.LastObservedSequence);
            }

            internal void SetBeforeSnapshot(DecisionSnapshotDto before)
            {
                ExecutionDiagnosticSnapshot prev = current;
                long? seq = before != null && before.state != null
                    ? (long?)before.state.sequence
                    : prev.LastObservedSequence;
                current = new ExecutionDiagnosticSnapshot(prev.Stage, before, seq);
            }

            internal void UpdateSequence(long? sequence)
            {
                ExecutionDiagnosticSnapshot prev = current;
                current = new ExecutionDiagnosticSnapshot(prev.Stage, prev.BeforeSnapshot, sequence);
            }

            internal ExecutionDiagnosticSnapshot CaptureDiagnostics()
            {
                return current;
            }
        }

        internal sealed class TriggerOutcome
        {
            internal bool triggered;
            internal int httpStatusCode;
            internal string status;
            internal string errorCode;
            internal string message;
            internal bool retryable;
            internal DecisionSnapshotDto beforeSnapshot;
            internal bool endTurnStarted;
            internal bool cardCastQueued;
            // Main-thread-only native identity of the window whose button was actually clicked.
            internal Func<bool> selectedWindowClosed;
            internal Func<bool> readExchangeCantDraw;
            internal Func<bool> readExchangeOracleWindow;
            internal Func<bool> readExchangeCrimsonWindow;

            internal static TriggerOutcome Success(DecisionSnapshotDto before)
            {
                return new TriggerOutcome { triggered = true, beforeSnapshot = before };
            }

            internal static TriggerOutcome Reject(int code, string errorCode, string message, bool retryable, DecisionSnapshotDto before)
            {
                return new TriggerOutcome
                {
                    triggered = false,
                    httpStatusCode = code,
                    status = CommandStatus.Rejected,
                    errorCode = errorCode,
                    message = message,
                    retryable = retryable,
                    beforeSnapshot = before
                };
            }

            internal static TriggerOutcome Unknown(int code, string errorCode, string message, DecisionSnapshotDto before)
            {
                return new TriggerOutcome
                {
                    triggered = false,
                    httpStatusCode = code,
                    status = CommandStatus.OutcomeUnknown,
                    errorCode = errorCode,
                    message = message,
                    retryable = false,
                    beforeSnapshot = before
                };
            }
        }
    }
}
