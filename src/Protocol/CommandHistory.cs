using System;
using System.Threading;

namespace ChronoArkGameBridge
{
    internal sealed partial class CommandExecutor
    {
        private HistoryLookupStatus LookupHistory(
            string commandId,
            out CommandResultDto existing,
            out Exception readError)
        {
            existing = null;
            readError = null;
            if (string.IsNullOrEmpty(commandId)) return HistoryLookupStatus.NotFound;

            // D-04: Check emergencyHistory first because it is only populated when primary history
            // terminal finalization failed completely (and primary may still hold stale VALIDATING).
            CommandResultDto emergency;
            if (emergencyHistory.TryGetValue(commandId, out emergency) && emergency != null)
            {
                try
                {
                    existing = emergency.Clone();
                    return HistoryLookupStatus.Found;
                }
                catch (Exception ex)
                {
                    readError = ex;
                    SafeLog("查询应急历史记录失败 commandId=" + commandId + " " + ex.Message);
                    return HistoryLookupStatus.ReadFault;
                }
            }

            try
            {
                HistoryLookupStatus status = history.TryGetDetailed(commandId, out existing, out readError);
                if (status == HistoryLookupStatus.ReadFault)
                {
                    SafeLog("查询内存历史记录克隆失败，故障关闭 commandId=" + commandId + " " + (readError != null ? readError.Message : "unknown"));
                }
                return status;
            }
            catch (Exception ex)
            {
                readError = ex;
                SafeLog("查询内存历史记录异常，故障关闭 commandId=" + commandId + " " + ex.Message);
                return HistoryLookupStatus.ReadFault;
            }
        }

        /// <summary>
        /// D-04: Unified read endpoint for GET /result/{commandId} covering primary history,
        /// session-wide evicted IDs (410), read faults (500), and emergencyHistory fallback.
        /// </summary>
        internal bool TryGetCommandResult(
            string commandId,
            out CommandResultDto result,
            out int httpStatusCode,
            out ErrorResponseDto errorResponse)
        {
            result = null;
            errorResponse = null;

            Exception readError;
            HistoryLookupStatus status = LookupHistory(commandId, out result, out readError);
            if (status == HistoryLookupStatus.Found && result != null)
            {
                httpStatusCode = 200;
                return true;
            }
            if (status == HistoryLookupStatus.Evicted)
            {
                httpStatusCode = 410;
                errorResponse = new ErrorResponseDto
                {
                    errorCode = "COMMAND_RESULT_EVICTED",
                    message = "commandId=" + commandId + " was processed earlier in this session and its full snapshot was evicted; it cannot be replayed.",
                    retryable = false
                };
                return false;
            }
            if (status == HistoryLookupStatus.ReadFault)
            {
                httpStatusCode = 500;
                errorResponse = new ErrorResponseDto
                {
                    errorCode = "HISTORY_READ_FAILED",
                    message = "Failed to read recorded commandId=" + commandId + ": " + (readError != null ? readError.Message : "unknown"),
                    retryable = false
                };
                return false;
            }

            httpStatusCode = 404;
            errorResponse = new ErrorResponseDto
            {
                errorCode = "COMMAND_NOT_FOUND",
                message = "No recorded command found for commandId=" + commandId,
                retryable = false
            };
            return false;
        }

        private bool TryHandleExistingIdempotency(
            CommandRequest request,
            long receivedAt,
            out CommandResultDto response,
            out int httpStatusCode)
        {
            response = null;
            httpStatusCode = 200;

            CommandResultDto existing;
            Exception readError;
            HistoryLookupStatus lookup = LookupHistory(request.commandId, out existing, out readError);

            if (lookup == HistoryLookupStatus.NotFound)
            {
                return false;
            }

            if (lookup == HistoryLookupStatus.Found && existing != null)
            {
                // HF5-03: Semantic idempotency binding — same commandId with different commandType/payload/guards
                // MUST reject with 409 IDEMPOTENCY_KEY_CONFLICT instead of returning the prior command's result.
                string incomingFp = BridgeProtocol.ComputeRequestFingerprint(request);
                if (!string.IsNullOrEmpty(existing.requestFingerprint)
                    && !string.Equals(existing.requestFingerprint, incomingFp, StringComparison.Ordinal))
                {
                    httpStatusCode = 409;
                    response = BuildErrorResult(
                        request.commandId,
                        request.commandType,
                        CommandStatus.Rejected,
                        "IDEMPOTENCY_KEY_CONFLICT",
                        "commandId was already used for a semantically different command (original commandType="
                            + (existing.commandType ?? "unknown") + "); refusing reuse. Use a fresh commandId.",
                        false,
                        true,
                        receivedAt,
                        ExecutionStage.NotStarted,
                        null,
                        null,
                        null);
                    response.duplicate = false;
                    return true;
                }

                try
                {
                    CommandResultDto copy = existing.Clone(overrideDuplicate: true);
                    httpStatusCode = copy.ok ? 200 : (CommandStatus.IsTerminal(copy.status) ? 200 : 202);
                    response = copy;
                    return true;
                }
                catch (Exception ex)
                {
                    readError = ex;
                    lookup = HistoryLookupStatus.ReadFault;
                }
            }

            if (lookup == HistoryLookupStatus.Evicted)
            {
                // D-01: Evicted ID was already processed in this session; refuse replay.
                httpStatusCode = 409;
                CommandResultDto evicted = BuildErrorResult(
                    request.commandId,
                    request.commandType,
                    CommandStatus.Rejected,
                    "COMMAND_ID_EVICTED",
                    "commandId was already processed earlier in this session and its full result was evicted; refusing replay. Refresh snapshot and use a new commandId.",
                    false,
                    false,
                    receivedAt,
                    ExecutionStage.NotStarted,
                    null,
                    null,
                    null);
                evicted.duplicate = true;
                response = evicted;
                return true;
            }

            // D-02: Fail closed on any history read/clone fault — NEVER treat as NotFound, NEVER overwrite or re-execute.
            httpStatusCode = 500;
            response = BuildErrorResult(
                request.commandId,
                request.commandType,
                CommandStatus.OutcomeUnknown,
                "HISTORY_READ_FAILED",
                "Failed to read existing idempotency record for commandId; refusing execution to prevent duplicate replay.",
                false,
                false,
                receivedAt,
                ExecutionStage.NotStarted,
                readError,
                null,
                null);
            return true;
        }

        private volatile string currentRequestFingerprint;

        private bool TryStoreNonTerminalState(
            CommandRequest request,
            string status,
            string stage,
            long receivedAt,
            out Exception error)
        {
            error = null;
            try
            {
                string fp = BridgeProtocol.ComputeRequestFingerprint(request);
                currentRequestFingerprint = fp;
                history.Upsert(new CommandResultDto
                {
                    commandId = request.commandId,
                    commandType = request.commandType,
                    requestFingerprint = fp,
                    status = status,
                    ok = false,
                    executionStage = stage,
                    receivedAt = receivedAt
                }, persistToDisk: false);
                return true;
            }
            catch (Exception ex)
            {
                error = ex;
                return false;
            }
        }

        private CommandResultDto FinalizeAndStore(CommandResultDto result)
        {
            if (result == null) return null;
            if (result.ok && CommandStatus.IsTerminal(result.status))
                BattleTerminalSettlement.ClearAfterOtherCommand(result.commandId);
            if (string.IsNullOrEmpty(result.requestFingerprint) && !string.IsNullOrEmpty(currentRequestFingerprint))
            {
                result.requestFingerprint = currentRequestFingerprint;
            }

            if (eventLog != null)
            {
                try
                {
                    long seq = result.lastObservedSequence.HasValue
                        ? result.lastObservedSequence.Value
                        : (result.snapshot != null && result.snapshot.state != null ? result.snapshot.state.sequence : 0);
                    string beforeHash = result.verification != null ? result.verification.beforeStateHash : null;
                    string afterHash = result.verification != null ? result.verification.afterStateHash : null;
                    string evType = result.status == CommandStatus.SucceededAwaitingModalChoice
                        ? "MODAL_OPENED"
                        : (result.status == CommandStatus.OutcomeUnknown ? "COMMAND_OUTCOME_UNKNOWN" : "COMMAND_COMPLETED");
                    eventLog.Record(seq, evType, result.commandId, beforeHash, afterHash, "CommandExecutor",
                        result.ok ? "OK" : (result.errorCode ?? result.status),
                        result.commandType + " -> " + result.status + (result.verification != null && !string.IsNullOrEmpty(result.verification.diffSummary) ? " (" + result.verification.diffSummary + ")" : ""));
                }
                catch (Exception) { }
            }

            try
            {
                history.Upsert(result, persistToDisk: true);
                return result;
            }
            catch (Exception ex)
            {
                SafeLog("写入终态历史失败，启用最小兜底记录 commandId=" + result.commandId + " " + ex.Message);

                bool lostEvidence = RequiresSettlementEvidence(result);
                string safeStatus = !lostEvidence && CommandStatus.IsTerminal(result.status)
                    ? result.status
                    : CommandStatus.OutcomeUnknown;
                // D-03: Preserve ok/status/errorCode consistency between original POST response, duplicate response, and GET /result.
                bool safeOk = result.ok
                    && (safeStatus == CommandStatus.Succeeded || safeStatus == CommandStatus.SucceededAwaitingModalChoice);
                string safeCode = safeOk
                    ? result.errorCode
                    : (lostEvidence ? "SETTLEMENT_HISTORY_UNAVAILABLE" :
                        (!string.IsNullOrEmpty(result.errorCode) ? result.errorCode : "HISTORY_FINALIZE_FALLBACK"));
                string safeStage = lostEvidence ? ExecutionStage.SideEffectPossible : result.executionStage;
                string safeMsg = lostEvidence
                    ? "The action may have completed, but its settlement receipt could not be retained."
                    : !string.IsNullOrEmpty(result.message)
                    ? result.message + " (minimal history fallback: " + ex.GetType().Name + ")"
                    : "Terminal result recorded via minimal fallback after history upsert failure: " + ex.GetType().Name + ": " + ex.Message;

                try
                {
                    history.UpsertMinimalFallback(
                        result.commandId,
                        result.commandType,
                        safeStatus,
                        safeOk,
                        safeCode,
                        safeStage,
                        result.receivedAt,
                        result.completedAt > 0 ? result.completedAt : UtcNowMs(),
                        safeMsg,
                        result.requestFingerprint);
                }
                catch (Exception fallbackEx)
                {
                    // Primary in-memory history store is completely unusable: engage safety latch and emergency map.
                    Volatile.Write(ref historyDegraded, 1);
                    SafeLog("最小兜底历史写入亦失败，已开启 HISTORY_STORE_DEGRADED 保护 commandId=" + result.commandId + " " + fallbackEx.Message);
                    emergencyHistory[result.commandId] = new CommandResultDto
                    {
                        protocolVersion = BridgeProtocol.ProtocolVersion,
                        commandId = result.commandId,
                        commandType = result.commandType,
                        requestFingerprint = result.requestFingerprint,
                        status = safeStatus,
                        ok = safeOk,
                        errorCode = safeCode,
                        executionStage = safeStage,
                        message = safeMsg,
                        retryable = false,
                        retryRequiresNewCommandId = false,
                        receivedAt = result.receivedAt,
                        completedAt = result.completedAt > 0 ? result.completedAt : UtcNowMs()
                    };
                }

                if (!lostEvidence) return result;
                return new CommandResultDto
                {
                    commandId = result.commandId,
                    commandType = result.commandType,
                    requestFingerprint = result.requestFingerprint,
                    status = safeStatus,
                    ok = false,
                    errorCode = safeCode,
                    executionStage = safeStage,
                    message = safeMsg,
                    receivedAt = result.receivedAt,
                    completedAt = result.completedAt > 0 ? result.completedAt : UtcNowMs()
                };
            }
        }

        private static bool RequiresSettlementEvidence(CommandResultDto result)
        {
            if (!result.ok) return false;
            switch (result.commandType)
            {
                case "end_turn":
                case "play_card":
                case "use_fixed_ability":
                case "use_battle_item":
                case "char_stat_close":
                case "close_char_stat":
                case GiftItemActions.Confirm:
                    return true;
            }
            var v = result.verification;
            return v != null && (v.battleTerminal != null || v.handoff != null || v.giftClaim != null ||
                v.evidenceType == "BATTLE_DEFEAT_SETTLED" || v.evidenceType == "WORLD_SETTLED_HANDOFF" ||
                v.evidenceType == "GIFT_ITEMS_CLAIMED");
        }

        private static CommandResultDto BuildErrorResult(
            string commandId,
            string commandType,
            string status,
            string errorCode,
            string message,
            bool retryable,
            bool retryRequiresNewCommandId,
            long receivedAt,
            string stage,
            Exception exception,
            long? lastObservedSequence,
            DecisionSnapshotDto snapshot)
        {
            CommandVerificationDto verification = null;
            if (commandType == "use_battle_item" && errorCode == "INVALID_TARGET_CARD")
            {
                bool started = IsSideEffectStage(stage) || status == CommandStatus.OutcomeUnknown;
                verification = new CommandVerificationDto
                {
                    accepted = started,
                    executed = started,
                    effectObserved = false,
                    evidenceType = "NONE_UNVERIFIED",
                    beforeStateHash = snapshot != null && snapshot.state != null ? snapshot.state.stateHash : null
                };
            }
            return new CommandResultDto
            {
                commandId = commandId,
                commandType = commandType,
                status = status,
                ok = false,
                errorCode = errorCode,
                errorType = exception != null ? exception.GetType().FullName : null,
                errorMessage = exception != null ? exception.Message : null,
                executionStage = stage,
                lastObservedSequence = lastObservedSequence,
                message = message,
                retryable = retryable,
                retryRequiresNewCommandId = retryRequiresNewCommandId,
                receivedAt = receivedAt,
                completedAt = UtcNowMs(),
                verification = verification,
                snapshot = snapshot
            };
        }
    }
}
