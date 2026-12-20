using System;
using System.Threading;

namespace ChronoArkGameBridge
{
    internal sealed partial class CommandExecutor
    {
        private enum BattleCommand
        {
            Unsupported,
            PlayCard,
            EndTurn,
            SelectModal,
            WaitTurn,
            FixedAbility,
            ExchangeCard,
            BattleItem,
        }

        private static BattleCommand ParseBattleCommand(string command)
        {
            switch (command)
            {
                case "play_card": return BattleCommand.PlayCard;
                case "end_turn": return BattleCommand.EndTurn;
                case "select_modal_skill": return BattleCommand.SelectModal;
                case "wait_turn": return BattleCommand.WaitTurn;
                case "use_fixed_ability": return BattleCommand.FixedAbility;
                case "exchange_card": return BattleCommand.ExchangeCard;
                case "use_battle_item": return BattleCommand.BattleItem;
                default: return BattleCommand.Unsupported;
            }
        }

        // Runs entirely inside the dispatched callback. Never defer cancellation to the
        // waiting thread, which may already have timed out or be observing another battle.
        internal TriggerOutcome RunTargetSelection(CommandLease lease, DecisionSnapshotDto before,
            BattleSystem battle, Skill skill, ItemBase item, Action select, Func<bool> revalidate,
            Action confirm, Action cancel = null, Func<BattleActWindow, bool> readWindow = null)
        {
            var window = battle.ActWindow;
            int turn = battle.TurnNum;
            var caster = item == null ? skill.Master : battle.DummyChar;
            if (battle.TargetSelecting || battle.UseingItem != null || !ReferenceEquals(BattleSystem.instance, battle))
                return TriggerOutcome.Unknown(504, "OUTCOME_UNKNOWN", "Selection context changed before targeting.", before);

            // Both SkillTargetAdd overloads close ActWindow before UseSkill / CastEnqueue.
            // TargetSelecting and SelectedSkill alone can survive a fault after that commit.
            Func<bool> pending = () => ReferenceEquals(BattleSystem.instance, battle) && battle != null &&
                battle.TurnNum == turn && battle.TargetSelecting && ReferenceEquals(battle.SelectedSkill, skill) &&
                ReferenceEquals(battle.UseingItem, item) && caster != null && ReferenceEquals(battle.ActionAlly, caster) &&
                ReferenceEquals(battle.ActWindow, window) && window != null &&
                !battle.BattleEndBool && !battle.EnemyCheck && !window.TurnEndFlag &&
                (readWindow == null ? window.On : readWindow(window));

            bool confirmed = false;
            try
            {
                select();
                if (!pending())
                    return TriggerOutcome.Unknown(504, item == null ? "TARGET_SELECT_DID_NOT_START" : "ITEM_TARGET_SELECT_DID_NOT_START",
                        "The expected native target selection did not open.", before);
                if (revalidate != null && !revalidate())
                    return TriggerOutcome.Unknown(504, "TARGET_INVALID_AFTER_SELECT",
                        "Target became invalid during selection. Reconcile via /decision-snapshot.", before);
                if (lease.WriteDenial() != null || !pending())
                    return TriggerOutcome.Unknown(504, "OUTCOME_UNKNOWN", "Control or selection changed before confirmation.", before);
                confirm();
                if (battle.TargetSelecting && ReferenceEquals(battle.SelectedSkill, skill))
                    return TriggerOutcome.Unknown(504, item == null ? "TARGET_CLICK_REJECTED" : "ITEM_TARGET_CLICK_REJECTED",
                        "Target click did not consume the selection. Reconcile via /decision-snapshot.", before);
                confirmed = true;
                return null;
            }
            finally
            {
                // Best effort only. Preserve the original exception for the dispatcher's
                // non-retryable OUTCOME_UNKNOWN even if a cancellation extension also fails.
                if (!confirmed)
                {
                    try
                    {
                        if (lease.WriteDenial() == null && pending())
                        {
                            if (cancel == null) battle.TargetSelectCancel();
                            else cancel();
                        }
                    }
                    catch (Exception ex) { SafeLog("Target selection cleanup failed: " + ex.Message); }
                }
            }
        }

        private CommandResultDto ExecuteBattleCommand(CommandRequest request, long receivedAt,
            CancellationToken shutdownToken, ExecutionTracker tracker, CommandLease lease, out int httpStatusCode,
            ref bool leaseTransferredToMainThread)
        {
            BattleCommand command = ParseBattleCommand(request.commandType);
            if (command == BattleCommand.Unsupported)
            {
                httpStatusCode = 400;
                return lease.Store(BuildErrorResult(request.commandId, request.commandType,
                    CommandStatus.Rejected, "UNSUPPORTED_COMMAND_TYPE",
                    "Supported combat commandType values: play_card, end_turn, select_modal_skill, wait_turn, use_fixed_ability, exchange_card, use_battle_item (plus world commands).",
                    false, false, receivedAt, ExecutionStage.Validating, null, null, null));
            }

            bool isEndTurn = command == BattleCommand.EndTurn;
            int preStableMs = isEndTurn ? EndTurnPreStableMs : PlayCardPreStableMs;
            int preStableFrames = isEndTurn ? EndTurnPreStableFrames : PlayCardPreStableFrames;
            int defaultTimeout = isEndTurn ? DefaultEndTurnTimeoutMs :
                command == BattleCommand.ExchangeCard ? DefaultExchangeCardTimeoutMs : DefaultPlayCardTimeoutMs;
            int timeoutMs = request.timeoutMs.HasValue
                ? Math.Max(MinTimeoutMs, Math.Min(MaxTimeoutMs, request.timeoutMs.Value))
                : defaultTimeout;

            // F-001 & A2-06: Cancellable dispatch with atomic accept+enqueue and QUEUED -> CANCELLED / RUNNING proof.
            DispatchOutcome<TriggerOutcome> dispatch = dispatcher.InvokeCancellable(
                () =>
                {
                    var denied = CheckBattleWrite(lease, null);
                    if (denied != null) return denied;
                    return triggerOverride != null
                        ? triggerOverride(request, command == BattleCommand.PlayCard, preStableMs, preStableFrames, tracker)
                        : BattleTerminalSettlement.Invoke(() => ValidateAndTriggerOnMainThread(
                            request, command, preStableMs, preStableFrames, tracker, lease));
                },
                mainThreadCallTimeoutMs,
                shutdownToken,
                onLateCompletion: lease.NativeStopped);

            if (dispatch.Kind == DispatchResultKind.ShuttingDown)
            {
                httpStatusCode = 503;
                return lease.Store(BuildErrorResult(request.commandId, request.commandType,
                    CommandStatus.Failed, "SHUTTING_DOWN",
                    "GameBridge is shutting down before execution started.",
                    false, false, receivedAt, ExecutionStage.NotStarted, dispatch.Exception, null, null));
            }

            if (dispatch.Kind == DispatchResultKind.CancelledBeforeStart)
            {
                // Atomic proof: native callback was cancelled while still QUEUED and never started.
                if (shutdownToken.IsCancellationRequested || !dispatcher.IsAccepting)
                {
                    httpStatusCode = 503;
                    return lease.Store(BuildErrorResult(request.commandId, request.commandType,
                        CommandStatus.Failed, "SHUTTING_DOWN",
                        "GameBridge is shutting down before execution started.",
                        false, false, receivedAt, ExecutionStage.NotStarted, dispatch.Exception, null, null));
                }

                // A2-06: Explicitly declare that retrying requires a NEW commandId because this commandId is now terminal.
                httpStatusCode = 504;
                return lease.Store(BuildErrorResult(request.commandId, request.commandType,
                    CommandStatus.Failed, "MAIN_THREAD_NOT_STARTED_TIMEOUT",
                    "Timed out waiting for Unity main thread; callback was cancelled before starting. Safe to retry with a NEW commandId after refreshing snapshot.",
                    true, true, receivedAt, ExecutionStage.NotStarted, dispatch.Exception, null, null));
            }

            if (dispatch.Kind == DispatchResultKind.TimedOutWhileRunning)
            {
                // A2-05: Capture single atomic diagnostic snapshot without locking main thread.
                ExecutionDiagnosticSnapshot diag = tracker.CaptureDiagnostics();
                leaseTransferredToMainThread = true;
                httpStatusCode = 504;
                SafeLog("主线程回调执行中超时，保持租约直至回调结束 commandId=" + request.commandId + " stage=" + diag.Stage);
                return lease.Store(BuildErrorResult(request.commandId, request.commandType,
                    CommandStatus.OutcomeUnknown, "OUTCOME_UNKNOWN",
                    "Timed out while main-thread callback was already running. Execution lease remains held until callback exits; reconcile before acting.",
                    false, false, receivedAt, diag.Stage, dispatch.Exception, diag.LastObservedSequence, diag.BeforeSnapshot));
            }

            if (dispatch.Kind == DispatchResultKind.Faulted)
            {
                ExecutionDiagnosticSnapshot diag = tracker.CaptureDiagnostics();
                Exception ex = dispatch.Exception ?? new Exception("Unknown main-thread fault.");
                SafeLog("命令主线程异常 commandId=" + request.commandId + " stage=" + diag.Stage + " " + ex);

                // F-002: Only classify as FAILED if we are strictly before any native side effect.
                if (IsSideEffectStage(diag.Stage))
                {
                    httpStatusCode = 504;
                    return lease.Store(BuildErrorResult(request.commandId, request.commandType,
                        CommandStatus.OutcomeUnknown, "EXECUTION_EXCEPTION_AFTER_START",
                        "Exception occurred after native invocation started; side effects may have occurred. Reconcile using latest state.",
                        false, false, receivedAt, diag.Stage, ex, diag.LastObservedSequence, diag.BeforeSnapshot));
                }

                httpStatusCode = 500;
                return lease.Store(BuildErrorResult(request.commandId, request.commandType,
                    CommandStatus.Failed, "PRE_EXECUTION_EXCEPTION",
                    "Exception occurred during pre-execution validation before any native action started.",
                    false, false, receivedAt, diag.Stage, ex, diag.LastObservedSequence, diag.BeforeSnapshot));
            }

            TriggerOutcome trigger = dispatch.Value;
            if (trigger == null || !trigger.triggered)
            {
                ExecutionDiagnosticSnapshot diag = tracker.CaptureDiagnostics();
                DecisionSnapshotDto snap = trigger != null && trigger.beforeSnapshot != null
                    ? trigger.beforeSnapshot
                    : diag.BeforeSnapshot;

                // A2-02: Once native invocation has entered SIDE_EFFECT_POSSIBLE, never downgrade to plain REJECTED.
                if (IsSideEffectStage(diag.Stage) || (trigger != null && trigger.status == CommandStatus.OutcomeUnknown))
                {
                    httpStatusCode = 504;
                    string errCode = trigger != null && !string.IsNullOrEmpty(trigger.errorCode)
                        ? trigger.errorCode
                        : "PARTIAL_EXECUTION_OUTCOME_UNKNOWN";
                    string errMsg = trigger != null && !string.IsNullOrEmpty(trigger.message)
                        ? trigger.message
                        : "Native invocation did not complete cleanly after SIDE_EFFECT_POSSIBLE; reconcile via /decision-snapshot.";
                    SafeLog("原生点击后进入不确定状态 commandId=" + request.commandId + " stage=" + diag.Stage + " code=" + errCode);
                    return lease.Store(BuildErrorResult(
                        request.commandId,
                        request.commandType,
                        CommandStatus.OutcomeUnknown,
                        errCode,
                        errMsg,
                        false,
                        false,
                        receivedAt,
                        diag.Stage,
                        null,
                        diag.LastObservedSequence,
                        snap));
                }

                // Validation may already have captured a snapshot. Only a pre-write denial
                // can use the same snapshot-free receipt as a takeover at admission.
                if (trigger != null && trigger.status == CommandStatus.Rejected && trigger.errorCode == "HUMAN_CONTROL" &&
                    (diag.Stage == ExecutionStage.NotStarted || diag.Stage == ExecutionStage.Validating))
                {
                    httpStatusCode = 409;
                    return lease.Store(ControlRejection(request, receivedAt));
                }

                httpStatusCode = trigger != null ? trigger.httpStatusCode : 500;
                bool isRetryable = trigger != null && trigger.retryable;
                return lease.Store(BuildErrorResult(
                    request.commandId,
                    request.commandType,
                    trigger != null && trigger.status != null ? trigger.status : CommandStatus.Rejected,
                    trigger != null ? trigger.errorCode : "EMPTY_TRIGGER_OUTCOME",
                    trigger != null ? trigger.message : "Trigger outcome was null.",
                    isRetryable,
                    isRetryable,
                    receivedAt,
                    diag.Stage,
                    null,
                    diag.LastObservedSequence,
                    snap));
            }

            return SettleBattleCommand(request, command, trigger, tracker, receivedAt, timeoutMs,
                shutdownToken, out httpStatusCode);
        }
    }
}
