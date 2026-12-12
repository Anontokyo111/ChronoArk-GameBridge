using System;
using System.Diagnostics;
using System.Threading;

namespace ChronoArkGameBridge
{
    internal sealed partial class CommandExecutor
    {
        private CommandResultDto SettleBattleCommand(CommandRequest request, BattleCommand command,
            TriggerOutcome trigger, ExecutionTracker tracker, long receivedAt, int timeoutMs,
            CancellationToken shutdownToken, out int httpStatusCode)
        {
            bool isPlayCard = command == BattleCommand.PlayCard;
            bool isEndTurn = command == BattleCommand.EndTurn;
            bool isSelectModal = command == BattleCommand.SelectModal;
            bool isWaitTurn = command == BattleCommand.WaitTurn;
            bool isFixedAbility = command == BattleCommand.FixedAbility;
            bool isExchangeCard = command == BattleCommand.ExchangeCard;
            bool isBattleItem = command == BattleCommand.BattleItem;
            int postStableMs = isEndTurn ? EndTurnPostStableMs : PlayCardPostStableMs;
            int postStableFrames = isEndTurn ? EndTurnPostStableFrames : PlayCardPostStableFrames;

            // Native trigger succeeded; transition to EXECUTING / SETTLING using a fresh DTO (F-005).
            tracker.SetStage(ExecutionStage.Settling);
            Exception execStoreEx;
            if (!TryStoreNonTerminalState(request, CommandStatus.Executing, ExecutionStage.Settling, receivedAt, out execStoreEx))
            {
                SafeLog("更新执行中历史状态失败 commandId=" + request.commandId + " " + (execStoreEx != null ? execStoreEx.Message : "unknown"));
            }

            var sw = Stopwatch.StartNew();
            DecisionSnapshotDto latestSnapshot = trigger.beforeSnapshot;
            long? lastObservedSeq = latestSnapshot != null && latestSnapshot.state != null
                ? (long?)latestSnapshot.state.sequence
                : null;
            tracker.UpdateSequence(lastObservedSeq);

            bool settled = false;
            bool modalAwaitingChoice = false;
            bool shutdownCancelled = false;
            string modalType = null;
            BattleTerminalDto defeat = null;
            EffectObservation confirmedInSameBattle = null;
            EffectObservation finalObservation = new EffectObservation { Kind = EffectObservationKind.NotObserved };
            Exception settleException = null;
            bool awaitingPlayCardVictory = false;
            bool programMasterGraceUsed = false;
            bool committedWhileClosed = false;

            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (shutdownToken.IsCancellationRequested || !dispatcher.IsAccepting)
                {
                    shutdownCancelled = true;
                    break;
                }

                Thread.Sleep(settlePollIntervalMs);

                if (shutdownToken.IsCancellationRequested || !dispatcher.IsAccepting)
                {
                    shutdownCancelled = true;
                    break;
                }

                committedWhileClosed = false;
                DecisionSnapshotDto polled;
                bool selectedWindowClosed = false;
                bool exchangeCantDraw = false;
                bool exchangeOracleWindow = false;
                bool exchangeCrimsonWindow = false;
                BattleTerminalSettlement.ScriptedBattleProgress scriptedProgress = null;
                try
                {
                    polled = dispatcher.Invoke(
                        () =>
                        {
                            var snapshot = captureDecisionSnapshotOnMainThread(postStableMs, postStableFrames);
                            scriptedProgress = readScriptedProgress(request, trigger.beforeSnapshot.state, snapshot);
                            selectedWindowClosed = trigger.selectedWindowClosed != null && trigger.selectedWindowClosed();
                            exchangeCantDraw = trigger.readExchangeCantDraw != null && trigger.readExchangeCantDraw();
                            exchangeOracleWindow = trigger.readExchangeOracleWindow != null && trigger.readExchangeOracleWindow();
                            exchangeCrimsonWindow = trigger.readExchangeCrimsonWindow != null && trigger.readExchangeCrimsonWindow();
                            return snapshot;
                        },
                        mainThreadCallTimeoutMs,
                        shutdownToken);
                }
                catch (OperationCanceledException ex)
                {
                    // A2-07: Explicitly classify shutdown/cancellation instead of SETTLE_TIMEOUT or POLL_EXCEPTION.
                    shutdownCancelled = true;
                    settleException = ex;
                    SafeLog("结算阶段因关停取消 commandId=" + request.commandId + " lastSeq=" + lastObservedSeq);
                    break;
                }
                catch (Exception ex)
                {
                    if (shutdownToken.IsCancellationRequested || !dispatcher.IsAccepting)
                    {
                        shutdownCancelled = true;
                        settleException = ex;
                        SafeLog("结算阶段因关停中断 commandId=" + request.commandId + " lastSeq=" + lastObservedSeq);
                        break;
                    }
                    // F-006: Preserve diagnostic exception details instead of swallowing silently.
                    settleException = ex;
                    SafeLog("结算阶段轮询异常 commandId=" + request.commandId + " lastSeq=" + lastObservedSeq + " " + ex);
                    break;
                }

                if (polled == null || polled.state == null) continue;
                latestSnapshot = polled;
                lastObservedSeq = polled.state.sequence;
                tracker.UpdateSequence(lastObservedSeq);

                GameStateSnapshot beforeState = trigger.beforeSnapshot.state;
                GameStateSnapshot afterState = latestSnapshot.state;

                bool battleIdChanged = !string.IsNullOrEmpty(afterState.battleId)
                    && !string.Equals(afterState.battleId, beforeState.battleId, StringComparison.Ordinal);
                bool battleEndedOrExited = !afterState.inBattle || afterState.battleEnded;
                bool sameActiveBattle = !battleEndedOrExited
                    && string.Equals(afterState.battleId, beforeState.battleId, StringComparison.Ordinal)
                    && string.Equals(afterState.sessionId, beforeState.sessionId, StringComparison.Ordinal);
                bool newPlayModal = isPlayCard && sameActiveBattle && afterState.sequence > beforeState.sequence &&
                    trigger.beforeSnapshot.modalSelection == null && HasActionableBattleModal(latestSnapshot) &&
                    !latestSnapshot.actionReadiness.ready;
                bool boundPlay = isPlayCard && scriptedProgress != null &&
                    scriptedProgress.ActionWitness == "BOUND_SKILL_USED";

                if (!battleIdChanged && scriptedProgress != null && scriptedProgress.Scene != null &&
                    !(newPlayModal && boundPlay))
                {
                    var scene = scriptedProgress.Scene;
                    string priorWitness = confirmedInSameBattle != null ? confirmedInSameBattle.EvidenceType : null;
                    if (EndgameTrueEndingActions.IsProgramMasterQueue(beforeState.victoryQueue)) priorWitness = null;
                    string witness = scriptedProgress.ActionWitness ?? priorWitness;
                    // Hand removal can come from another effect while the boss phase is changing.
                    if (isPlayCard)
                    {
                        const string boundSkill = "BOUND_SKILL_USED";
                        witness = scriptedProgress.ActionWitness == boundSkill || priorWitness == boundSkill
                            ? boundSkill : null;
                    }
                    settled = witness != null;
                    modalType = scene.modalType;
                    modalAwaitingChoice = settled && modalType != null;
                    finalObservation = new EffectObservation
                    {
                        Kind = settled ? EffectObservationKind.Confirmed : EffectObservationKind.Indeterminate,
                        EvidenceType = scene.evidenceType,
                        Summary = settled ? scene.message + " actionWitness=" + witness : scene.message,
                        ErrorCode = settled ? null : "SCRIPTED_BATTLE_ACTION_UNVERIFIED",
                        IndeterminateReason = settled ? null : "SCRIPTED_BATTLE_ACTION_UNVERIFIED"
                    };
                    break;
                }

                // A2-01: Battle switch is NEVER sufficient evidence of command success.
                if (battleIdChanged)
                {
                    settled = false;
                    finalObservation = new EffectObservation
                    {
                        Kind = EffectObservationKind.Indeterminate,
                        ErrorCode = "BATTLE_SWITCHED_DURING_SETTLE",
                        IndeterminateReason = "BATTLE_SWITCHED_DURING_SETTLE",
                        Summary = "battle_switched before=" + beforeState.battleId + " after=" + afterState.battleId
                    };
                    break;
                }

                // The scripted duel can leave the boss at 1 HP throughout most
                // of its animation. Extend the observation budget only. The
                // handoff still needs the same native witness and ready surface.
                if (!request.timeoutMs.HasValue && timeoutMs < MaxTimeoutMs &&
                    AwaitAzarFinalAttack(beforeState, afterState, scriptedProgress))
                    timeoutMs = MaxTimeoutMs;

                if (!request.timeoutMs.HasValue && !programMasterGraceUsed &&
                    (confirmedInSameBattle != null || scriptedProgress != null && scriptedProgress.ActionWitness != null) &&
                    (ShowsProgramMasterVictoryTransition(beforeState, afterState) ||
                        (isPlayCard || isFixedAbility) && AwaitProgramMasterDamageQueue(beforeState, latestSnapshot)))
                {
                    programMasterGraceUsed = true;
                    timeoutMs += ProgramMasterSettleGraceMs;
                }

                // Wave two reuses the encounter ID, but its actors and cards are a new battle.
                if (BattleTerminalSettlement.IsFirstWaveProgress(beforeState, afterState))
                {
                    string witness = confirmedInSameBattle != null ? confirmedInSameBattle.EvidenceType :
                        BattleTerminalSettlement.FirstWaveActionWitness(request, beforeState);
                    if ((afterState.battleWave == 2 || afterState.waveRewardReady == true) && witness != null)
                    {
                        settled = true;
                        finalObservation = new EffectObservation
                        {
                            Kind = EffectObservationKind.Confirmed,
                            EvidenceType = confirmedInSameBattle != null ? witness : "FIRST_WAVE_ACTION_OBSERVED",
                            Summary = witness + (afterState.battleWave == 2
                                ? " second_wave_started" : " first_wave_reward_ready")
                        };
                        break;
                    }
                    finalObservation = new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                        ErrorCode = "BATTLE_ENDED_BEFORE_CONFIRMATION", IndeterminateReason = "BATTLE_ENDED_BEFORE_CONFIRMATION",
                        Summary = "first_wave_ended_without_bound_action_confirmation" };
                    if (afterState.battleWave == 2 || afterState.waveRewardReady == true) break;
                    continue;
                }

                // Wait for native victory rewards on end_turn when the original battle is still present.
                // A different battle, a generic reward panel, or an empty terminal frame proves nothing.
                defeat = BattleTerminalSettlement.Consume(request, beforeState, afterState);
                if (defeat != null)
                {
                    settled = true;
                    finalObservation = new EffectObservation { Kind = EffectObservationKind.Confirmed,
                        EvidenceType = "BATTLE_DEFEAT_SETTLED", Summary = defeat.outcome };
                    break;
                }
                if (BattleTerminalSettlement.Pending(request.commandId, battleEndedOrExited))
                {
                    finalObservation = new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                        ErrorCode = "BATTLE_ENDED_BEFORE_CONFIRMATION", IndeterminateReason = "BATTLE_ENDED_BEFORE_CONFIRMATION" };
                    continue;
                }
                if (battleEndedOrExited)
                {
                    if (BattleTerminalSettlement.TracksScriptedHandoff(beforeState.victoryQueue))
                    {
                        finalObservation = new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                            ErrorCode = "SCRIPTED_BATTLE_HANDOFF_UNVERIFIED",
                            IndeterminateReason = "SCRIPTED_BATTLE_HANDOFF_UNVERIFIED" };
                        continue;
                    }
                    bool sameEndedBattle = afterState.battleEnded &&
                        !string.IsNullOrEmpty(beforeState.battleId) &&
                        string.Equals(afterState.battleId, beforeState.battleId, StringComparison.Ordinal) &&
                        string.Equals(afterState.sessionId, beforeState.sessionId, StringComparison.Ordinal) &&
                        afterState.sequence > beforeState.sequence;
                    if (isEndTurn && sameEndedBattle && beforeState.inBattle && !beforeState.battleEnded &&
                        BattleTerminalSettlement.CanSettleGenericVictory(beforeState, afterState))
                    {
                        settled = true;
                        finalObservation = new EffectObservation
                        {
                            Kind = EffectObservationKind.Confirmed,
                            EvidenceType = "END_TURN_VICTORY_REWARD_READY",
                            Summary = "victory_reward_ready battle=" + afterState.battleId
                        };
                        break;
                    }
                    if (confirmedInSameBattle == null && isBattleItem && sameEndedBattle)
                    {
                        EffectObservation terminalItem = CheckBattleItemObserved(request.payload, beforeState, afterState);
                        if (terminalItem.Kind == EffectObservationKind.Confirmed) confirmedInSameBattle = terminalItem;
                    }
                    if ((afterState.stageBossVictorySurface != null || afterState.stageBossVictoryPending) &&
                        !sameEndedBattle)
                    {
                        finalObservation = new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                            ErrorCode = "BATTLE_ENDED_BEFORE_CONFIRMATION",
                            IndeterminateReason = "BATTLE_ENDED_BEFORE_CONFIRMATION" };
                        break;
                    }
                    if (sameEndedBattle && beforeState.inBattle && !beforeState.battleEnded &&
                        !BattleTerminalSettlement.UsesScriptedVictory(beforeState.victoryQueue) &&
                        afterState.victoryRewardReady != true && afterState.stageBossVictorySurface != null &&
                        (isEndTurn || ((isPlayCard || isFixedAbility || isBattleItem) && confirmedInSameBattle != null)))
                    {
                        settled = true;
                        finalObservation = new EffectObservation
                        {
                            Kind = EffectObservationKind.Confirmed,
                            EvidenceType = "STAGE_BOSS_VICTORY_HANDOFF",
                            Summary = (isEndTurn ? "end_turn" : confirmedInSameBattle.Summary) +
                                " stage_boss_victory surface=" + afterState.stageBossVictorySurface
                        };
                        break;
                    }
                    if (isPlayCard && sameEndedBattle && confirmedInSameBattle != null)
                    {
                        if (BattleTerminalSettlement.CanSettleGenericVictory(beforeState, afterState))
                        {
                            settled = true;
                            finalObservation = new EffectObservation
                            {
                                Kind = EffectObservationKind.Confirmed,
                                EvidenceType = "PLAY_CARD_VICTORY_REWARD_READY",
                                Summary = confirmedInSameBattle.Summary + " victory_reward_ready battle=" + afterState.battleId
                            };
                            break;
                        }
                        if (awaitingPlayCardVictory) continue;
                    }
                    if (sameEndedBattle && afterState.stageBossVictoryPending &&
                        (isPlayCard || isFixedAbility || isBattleItem) && confirmedInSameBattle != null)
                        continue;
                    if (confirmedInSameBattle != null)
                    {
                        settled = true;
                        finalObservation = new EffectObservation
                        {
                            Kind = EffectObservationKind.Confirmed,
                            EvidenceType = confirmedInSameBattle.EvidenceType,
                            Summary = confirmedInSameBattle.Summary + " battle_ended_or_exited status=" + afterState.status
                        };
                    }
                    else
                    {
                        settled = false;
                        finalObservation = new EffectObservation
                        {
                            Kind = EffectObservationKind.Indeterminate,
                            ErrorCode = "BATTLE_ENDED_BEFORE_CONFIRMATION",
                            IndeterminateReason = "BATTLE_ENDED_BEFORE_CONFIRMATION",
                            Summary = "battle_ended_without_confirmation status=" + afterState.status
                        };
                        if (isEndTurn && sameEndedBattle) continue;
                    }
                    break;
                }

                if (isEndTurn && IsEndTurnWaitingForChoice(trigger.beforeSnapshot, latestSnapshot, trigger.endTurnStarted))
                {
                    settled = true;
                    modalAwaitingChoice = true;
                    modalType = latestSnapshot.modalSelection.modalType;
                    finalObservation = new EffectObservation
                    {
                        Kind = EffectObservationKind.Confirmed,
                        EvidenceType = "END_TURN_MODAL_CHOICE_READY",
                        Summary = "end_turn_paused_for:" + latestSnapshot.modalSelection.modalSessionId
                    };
                    break;
                }

                ActionReadinessDto readiness = latestSnapshot.actionReadiness;
                bool readyNow = readiness != null && readiness.ready;

                bool exchangeModalAwaitingChoice = isExchangeCard && sameActiveBattle &&
                    IsNewExchangeModal(trigger.beforeSnapshot.modalSelection, latestSnapshot.modalSelection,
                        exchangeOracleWindow || (exchangeCrimsonWindow && HasActionableBattleModal(latestSnapshot)));
                bool exchangeChoice = isExchangeCard && trigger.beforeSnapshot.modalSelection == null &&
                    BattleTerminalSettlement.SameEncounterLater(beforeState, afterState) && HasActionableBattleModal(latestSnapshot);
                EffectObservation obs;
                if (isSelectModal)
                {
                    obs = CheckModalSelectionObserved(request, trigger.beforeSnapshot, latestSnapshot, selectedWindowClosed);
                    if (obs.Kind == EffectObservationKind.Confirmed && obs.EvidenceType == null)
                        obs.EvidenceType = "MODAL_CHOICE_VERIFIED";
                }
                else if (isWaitTurn)
                {
                    obs = CheckWaitTurnObserved(beforeState, afterState);
                }
                else if (isFixedAbility)
                {
                    obs = CheckFixedAbilityObserved(request, beforeState, afterState,
                        scriptedProgress != null && scriptedProgress.ActionWitness == "BOUND_SKILL_USED");
                }
                else if (isExchangeCard)
                {
                    obs = CheckExchangeCardObserved(request, beforeState, afterState,
                        sameActiveBattle && exchangeCantDraw, exchangeModalAwaitingChoice, exchangeChoice);
                    if (exchangeCrimsonWindow && exchangeModalAwaitingChoice && obs.Kind == EffectObservationKind.Confirmed)
                        obs.EvidenceType = "EXCHANGE_CARD_CRIMSON_CHOICE";
                }
                else if (isBattleItem)
                {
                    obs = confirmedInSameBattle ?? CheckBattleItemObserved(request.payload, beforeState, afterState);
                }
                else if (isPlayCard && BattleTerminalSettlement.UsesScriptedVictory(beforeState.victoryQueue))
                {
                    if (!sameActiveBattle || !boundPlay)
                    {
                        // A ready frame can precede a scripted dialogue. Keep sampling for bound evidence.
                        finalObservation = new EffectObservation
                        {
                            Kind = EffectObservationKind.Indeterminate,
                            ErrorCode = "SCRIPTED_BATTLE_ACTION_UNVERIFIED",
                            IndeterminateReason = "SCRIPTED_BATTLE_ACTION_UNVERIFIED"
                        };
                        continue;
                    }
                    obs = new EffectObservation
                    {
                        Kind = EffectObservationKind.Confirmed,
                        EvidenceType = scriptedProgress.ActionWitness,
                        Summary = "Bound card skill executed."
                    };
                }
                else
                {
                    obs = CheckEffectObserved(isPlayCard, request, beforeState, afterState,
                        trigger.cardCastQueued || (scriptedProgress != null && scriptedProgress.ActionWitness == "BOUND_SKILL_USED"));
                    if (isPlayCard && obs.Kind == EffectObservationKind.Confirmed)
                        obs.Summary += trigger.cardCastQueued ? " nativeWitness=CAST_ENQUEUED" : " nativeWitness=BOUND_SKILL_USED";
                    committedWhileClosed = isPlayCard && obs.Kind == EffectObservationKind.Confirmed &&
                        CanReportPlayWithClosedWindow(beforeState, latestSnapshot);
                }
                finalObservation = obs;
                if (sameActiveBattle && obs.Kind == EffectObservationKind.Confirmed)
                {
                    confirmedInSameBattle = obs;
                }
                if (isPlayCard && !request.timeoutMs.HasValue && !awaitingPlayCardVictory &&
                    confirmedInSameBattle != null && !BattleTerminalSettlement.UsesScriptedVictory(beforeState.victoryQueue) &&
                    ShowsVictoryTransition(beforeState, afterState))
                {
                    awaitingPlayCardVictory = true;
                    timeoutMs += PlayCardVictorySettleGraceMs;
                }

                // Native actions can yield a new player decision while their effect queue drains.
                if (obs.Kind == EffectObservationKind.Confirmed
                    && sameActiveBattle
                    && (newPlayModal || ((isFixedAbility || isBattleItem || isWaitTurn || exchangeChoice)
                        && (!isWaitTurn || trigger.beforeSnapshot.modalSelection == null)
                        && HasActionableBattleModal(latestSnapshot))))
                {
                    settled = true;
                    modalAwaitingChoice = true;
                    modalType = latestSnapshot.modalSelection.modalType;
                    if (isWaitTurn) obs.EvidenceType = "WAIT_TURN_MODAL_CHOICE_READY";
                    break;
                }

                if (isSelectModal)
                {
                    bool stillOpen = readiness != null && (readiness.modalState == "OPEN" ||
                        readiness.selectSkillModalOpen || latestSnapshot.modalSelection != null);
                    if (obs.Kind == EffectObservationKind.Confirmed && !stillOpen && (readyNow ||
                        selectedWindowClosed && BattleTerminalSettlement.SameEncounterLater(beforeState, afterState)))
                    {
                        // A chained chooser can spend one frame with neither page
                        // attached. Preserve proven closure at the deadline, but let
                        // queued effects publish a successor before returning.
                        if (AwaitSkillChoiceHandoff(trigger.beforeSnapshot.modalSelection, readiness))
                        {
                            committedWhileClosed = true;
                            continue;
                        }
                        settled = true;
                        break;
                    }
                    if (obs.Kind == EffectObservationKind.Confirmed && stillOpen && HasActionableBattleModal(latestSnapshot))
                    {
                        // Independent evidence of option consumption or chained new modal session
                        // (NEVER triggered by same-session modalRevision reorder alone).
                        settled = true;
                        modalAwaitingChoice = true;
                        modalType = latestSnapshot.modalSelection.modalType;
                        break;
                    }
                    if (obs.Kind == EffectObservationKind.Indeterminate && readyNow)
                    {
                        settled = false;
                        break;
                    }
                }
                else if (isEndTurn)
                {
                    if (trigger.endTurnStarted && sameActiveBattle && !readyNow && readiness != null &&
                        readiness.modalState == "CLOSED" && !readiness.blockingUiOpen && !readiness.paused &&
                        latestSnapshot.modalSelection == null && BattleTerminalSettlement.SameEncounterLater(beforeState, afterState))
                    {
                        if (obs.Kind == EffectObservationKind.Confirmed)
                            committedWhileClosed = true;
                        else if (afterState.phase != null && afterState.phase.actionWindow == false &&
                            scriptedProgress != null && scriptedProgress.ActionWitness == "TURN_END_ENTERED_ENEMY_TURN")
                        {
                            committedWhileClosed = true;
                            finalObservation = new EffectObservation { Kind = EffectObservationKind.Confirmed,
                                EvidenceType = scriptedProgress.ActionWitness, Summary = "Bound end_turn entered enemy turn." };
                        }
                    }
                    if (obs.Kind == EffectObservationKind.Confirmed && readyNow)
                    {
                        settled = true;
                        break;
                    }
                }
                else
                {
                    if (obs.Kind == EffectObservationKind.Confirmed && readyNow)
                    {
                        settled = true;
                        break;
                    }
                    if (obs.Kind == EffectObservationKind.Indeterminate && readyNow)
                    {
                        // Indeterminate observation (e.g. hand == null or unrelated hash change): never report SUCCEEDED.
                        settled = false;
                        break;
                    }
                    if (readyNow && sw.ElapsedMilliseconds >= 600 && readiness.stableMs >= 400)
                    {
                        settled = true;
                        break;
                    }
                }
            }

            // Prefer the next decision surface. At the deadline the completed action and the
            // right to submit another command are independent; preserve the closed readiness DTO.
            if (committedWhileClosed && sw.ElapsedMilliseconds >= timeoutMs && !shutdownCancelled &&
                settleException == null && !shutdownToken.IsCancellationRequested && dispatcher.IsAccepting)
            {
                settled = true;
                finalObservation.Summary += " inputWindow=closed";
            }

            var verification = new CommandVerificationDto
            {
                accepted = true,
                executed = true,
                effectObserved = settled && finalObservation.Kind == EffectObservationKind.Confirmed,
                evidenceType = finalObservation.EvidenceType,
                battleTerminal = defeat,
                lifecyclePhase = defeat != null ? "BATTLE_TERMINAL" : null,
                beforeStateHash = trigger.beforeSnapshot.state.stateHash,
                afterStateHash = latestSnapshot != null && latestSnapshot.state != null ? latestSnapshot.state.stateHash : null,
                beforeSequence = trigger.beforeSnapshot.state.sequence,
                afterSequence = latestSnapshot != null && latestSnapshot.state != null ? latestSnapshot.state.sequence : 0,
                diffSummary = finalObservation.Summary
            };

            if (settled && modalAwaitingChoice)
            {
                tracker.SetStage(ExecutionStage.Completed);
                httpStatusCode = 200;
                SafeLog("命令出牌成功并进入模态选择 commandId=" + request.commandId + " modalType=" + modalType + " " + finalObservation.Summary);
                return FinalizeAndStore(new CommandResultDto
                {
                    commandId = request.commandId,
                    commandType = request.commandType,
                    status = CommandStatus.SucceededAwaitingModalChoice,
                    ok = true,
                    executionStage = ExecutionStage.Completed,
                    lastObservedSequence = lastObservedSeq,
                    modalType = modalType,
                    message = modalType == "reward" ? finalObservation.Summary :
                        "The battle action reached a pending interaction (" + modalType + ").",
                    retryable = false,
                    retryRequiresNewCommandId = false,
                    receivedAt = receivedAt,
                    completedAt = UtcNowMs(),
                    verification = verification,
                    snapshot = latestSnapshot
                });
            }

            if (settled && finalObservation.Kind == EffectObservationKind.Confirmed)
            {
                tracker.SetStage(ExecutionStage.Completed);
                httpStatusCode = 200;
                SafeLog("命令执行成功 commandId=" + request.commandId + " type=" + request.commandType + " " + finalObservation.Summary);
                return FinalizeAndStore(new CommandResultDto
                {
                    commandId = request.commandId,
                    commandType = request.commandType,
                    status = CommandStatus.Succeeded,
                    ok = true,
                    executionStage = ExecutionStage.Completed,
                    lastObservedSequence = lastObservedSeq,
                    message = "Command executed and verified.",
                    retryable = false,
                    retryRequiresNewCommandId = false,
                    receivedAt = receivedAt,
                    completedAt = UtcNowMs(),
                    verification = verification,
                    snapshot = latestSnapshot
                });
            }

            if (settled && finalObservation.Kind == EffectObservationKind.NotObserved)
            {
                tracker.SetStage(ExecutionStage.Completed);
                httpStatusCode = 409;
                SafeLog("命令已触发但未观测到直接效果 commandId=" + request.commandId + " type=" + request.commandType);
                return FinalizeAndStore(new CommandResultDto
                {
                    commandId = request.commandId,
                    commandType = request.commandType,
                    status = CommandStatus.Failed,
                    ok = false,
                    errorCode = "ACTION_NO_EFFECT",
                    executionStage = ExecutionStage.Completed,
                    lastObservedSequence = lastObservedSeq,
                    message = "Native action was triggered and game settled, but no direct action effect was observed.",
                    retryable = false,
                    retryRequiresNewCommandId = false,
                    receivedAt = receivedAt,
                    completedAt = UtcNowMs(),
                    verification = verification,
                    snapshot = latestSnapshot
                });
            }

            // OUTCOME_UNKNOWN: strictly classify SHUTDOWN_CANCELLED vs SETTLE_POLL_EXCEPTION vs
            // Indeterminate (including battle end/switch without confirmation) vs genuine SETTLE_TIMEOUT (A2-01, A2-07).
            ExecutionDiagnosticSnapshot unknownDiag = tracker.CaptureDiagnostics();
            string unknownCode;
            string unknownMessage;
            if (shutdownCancelled || shutdownToken.IsCancellationRequested)
            {
                httpStatusCode = 503;
                unknownCode = "SHUTDOWN_CANCELLED";
                unknownMessage = "GameBridge shutdown or cancellation interrupted settle verification after native trigger. Outcome is unknown; reconcile on next session.";
            }
            else if (settleException != null)
            {
                httpStatusCode = 504;
                unknownCode = "SETTLE_POLL_EXCEPTION";
                unknownMessage = "Exception occurred while polling settle state after native trigger: " + settleException.GetType().Name + ": " + settleException.Message;
            }
            else if (finalObservation.Kind == EffectObservationKind.Indeterminate)
            {
                httpStatusCode = 504;
                unknownCode = !string.IsNullOrEmpty(finalObservation.ErrorCode)
                    ? finalObservation.ErrorCode
                    : "EFFECT_INDETERMINATE";
                unknownMessage = "Post-action observation was indeterminate (" + finalObservation.IndeterminateReason + "). Reconcile using latest state.";
            }
            else
            {
                httpStatusCode = 504;
                unknownCode = "SETTLE_TIMEOUT";
                unknownMessage = "Native action was triggered but did not settle within timeoutMs. Reconcile using snapshot before acting.";
            }

            SafeLog("命令结果未知 commandId=" + request.commandId + " code=" + unknownCode + " lastSeq=" + lastObservedSeq);
            return FinalizeAndStore(new CommandResultDto
            {
                commandId = request.commandId,
                commandType = request.commandType,
                status = CommandStatus.OutcomeUnknown,
                ok = false,
                errorCode = unknownCode,
                errorType = settleException != null ? settleException.GetType().FullName : null,
                errorMessage = settleException != null ? settleException.Message : finalObservation.IndeterminateReason,
                executionStage = unknownDiag.Stage,
                lastObservedSequence = lastObservedSeq,
                message = unknownMessage,
                retryable = false,
                retryRequiresNewCommandId = false,
                receivedAt = receivedAt,
                completedAt = UtcNowMs(),
                verification = verification,
                snapshot = latestSnapshot
            });
        }
    }
}
