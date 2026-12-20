using System;
using System.Diagnostics;
using System.Threading;

namespace ChronoArkGameBridge
{
    internal sealed partial class CommandExecutor
    {
        // Implemented only by the offline DTO fixtures. The packaged bridge has no ID-based fallback.
        partial void ReadSimulatedExchange(CommandRequest request, GameStateSnapshot before,
            DecisionSnapshotDto snapshot, ref ExchangeChange change);

        // Native defeat can commit before the Battle scene unloads. Only this
        // command's receipt may override the still-active poll or an outside poll.
        private static DecisionSnapshotDto TerminalExitReceipt(DecisionSnapshotDto poll, bool fieldVictory)
        {
            var receipt = poll.Clone();
            var state = receipt.state;
            state.battleEnded = true;
            if (fieldVictory)
            {
                state.stageBossVictorySurface = "field";
                if (receipt.actionReadiness != null) receipt.actionReadiness.battleEnded = true;
            }
            else
            {
                if (state.inBattle) state.status = "ended";
                state.inBattle = false;
                if (state.phase != null) state.phase.actionWindow = false;
                if (state.turnActions != null) state.turnActions.canEndTurn = state.turnActions.canWait = false;
                state.swapCandidates = null;
                receipt.modalSelection = null;
                const string reason = "BATTLE_ENDED";
                receipt.actionReadiness = new ActionReadinessDto { battleEnded = true, actionWindow = false, reason = reason };
                receipt.availableActions = new AvailableActionsDto
                {
                    battleId = state.battleId, sequence = state.sequence, readinessReason = reason,
                    endTurnBlockedReason = reason, waitBlockedReason = reason
                };
            }
            state.stateHash = GameStateReader.ComputeStateHash(state);
            if (receipt.availableActions != null) receipt.availableActions.stateHash = state.stateHash;
            return receipt;
        }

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
            EffectObservation cachedConfirmation = null;
            long confirmedSequence = 0;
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
                ExchangeChange exchangeChange = new ExchangeChange();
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
                            if (isExchangeCard)
                            {
                                Func<ExchangeChange> hand;
                                if (exchangeHands.TryGetValue(trigger, out hand))
                                    exchangeChange = hand();
                                else
                                    ReadSimulatedExchange(request, trigger.beforeSnapshot.state, snapshot, ref exchangeChange);
                            }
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
                // A cached witness belongs to its encounter and cannot prove an earlier frame.
                bool validConfirmationFrame = BattleTerminalSettlement.SameEncounterLater(beforeState, afterState)
                    && (cachedConfirmation == null || afterState.sequence >= confirmedSequence);
                EffectObservation confirmedInSameBattle = validConfirmationFrame ? cachedConfirmation : null;

                bool battleIdChanged = !string.IsNullOrEmpty(afterState.battleId)
                    && !string.Equals(afterState.battleId, beforeState.battleId, StringComparison.Ordinal);
                bool battleEndedOrExited = !afterState.inBattle || afterState.battleEnded;
                bool sameActiveBattle = !battleEndedOrExited
                    && string.Equals(afterState.battleId, beforeState.battleId, StringComparison.Ordinal)
                    && string.Equals(afterState.sessionId, beforeState.sessionId, StringComparison.Ordinal);
                bool newPlayModal = isPlayCard && sameActiveBattle && afterState.sequence > beforeState.sequence &&
                    trigger.beforeSnapshot.modalSelection == null && HasActionableBattleModal(latestSnapshot) &&
                    !latestSnapshot.actionReadiness.ready;
                bool boundSkillUsed = scriptedProgress != null && scriptedProgress.ActionWitness == "BOUND_SKILL_USED";
                bool boundPlay = isPlayCard && boundSkillUsed;
                bool boundWait = isWaitTurn && scriptedProgress != null &&
                    scriptedProgress.ActionWitness == "WAIT_TURN_USED";
                if ((isPlayCard || isFixedAbility) && validConfirmationFrame &&
                    scriptedProgress != null && scriptedProgress.PhoenixRefused)
                {
                    settled = true;
                    finalObservation = new EffectObservation { Kind = EffectObservationKind.NotObserved,
                        ErrorCode = "PHOENIX_DONT_ACT", EvidenceType = "PHOENIX_DONT_ACT",
                        Summary = "Phoenix refused the skill after UseSkillAfter. Costs may have been applied." };
                    break;
                }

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
                    if (isWaitTurn)
                    {
                        // Counter drift or a cached normal wait cannot prove a scripted victory.
                        if (!boundWait || afterState.sessionId != beforeState.sessionId ||
                            afterState.sequence <= beforeState.sequence) witness = null;
                        else if (!scriptedProgress.NativeVictory) continue;
                    }
                    settled = witness != null;
                    if (settled && scriptedProgress.ProgramMasterFieldHandoff)
                        latestSnapshot = TerminalExitReceipt(latestSnapshot, fieldVictory: true);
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
                    string witness = isWaitTurn ? BattleTerminalSettlement.FirstWaveActionWitness(request, beforeState) :
                        confirmedInSameBattle != null ? confirmedInSameBattle.EvidenceType :
                        BattleTerminalSettlement.FirstWaveActionWitness(request, beforeState);
                    if ((afterState.battleWave == 2 || afterState.waveRewardReady == true) && witness != null)
                    {
                        settled = true;
                        finalObservation = new EffectObservation
                        {
                            Kind = EffectObservationKind.Confirmed,
                            EvidenceType = isWaitTurn || confirmedInSameBattle != null ? witness : "FIRST_WAVE_ACTION_OBSERVED",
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
                    latestSnapshot = TerminalExitReceipt(latestSnapshot, fieldVictory: false);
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
                if (boundWait && scriptedProgress.NativeVictory && !battleEndedOrExited)
                    continue;
                if (battleEndedOrExited)
                {
                    if (BattleTerminalSettlement.TracksScriptedHandoff(beforeState.victoryQueue))
                    {
                        finalObservation = new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                            ErrorCode = "SCRIPTED_BATTLE_HANDOFF_UNVERIFIED",
                            IndeterminateReason = "SCRIPTED_BATTLE_HANDOFF_UNVERIFIED" };
                        continue;
                    }
                    bool sameEndedBattle = afterState.battleEnded && validConfirmationFrame;
                    // The field coroutine can clear BattleSystem.instance before its final callback.
                    // No live Bound() proof is available in that gap, even on the first poll.
                    if (sameEndedBattle && afterState.stageBossVictoryPending &&
                        (isWaitTurn || isPlayCard || isFixedAbility))
                    {
                        finalObservation = new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                            ErrorCode = "BATTLE_ENDED_BEFORE_CONFIRMATION", IndeterminateReason = "BATTLE_ENDED_BEFORE_CONFIRMATION" };
                        continue;
                    }
                    if (isWaitTurn)
                    {
                        bool victory = sameEndedBattle && !afterState.inBattle && beforeState.inBattle &&
                            !beforeState.battleEnded && boundWait && scriptedProgress.NativeVictory &&
                            !BattleTerminalSettlement.UsesScriptedVictory(beforeState.victoryQueue);
                        if (victory && (afterState.victoryRewardReady == true || afterState.stageBossVictorySurface != null))
                        {
                            settled = true;
                            finalObservation = new EffectObservation { Kind = EffectObservationKind.Confirmed,
                                EvidenceType = afterState.victoryRewardReady == true ? "WAIT_TURN_USED" : "STAGE_BOSS_VICTORY_HANDOFF",
                                Summary = "WAIT_TURN_USED nativeVictory=True surface=" + afterState.stageBossVictorySurface };
                            break;
                        }
                        finalObservation = new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                            ErrorCode = "BATTLE_ENDED_BEFORE_CONFIRMATION", IndeterminateReason = "BATTLE_ENDED_BEFORE_CONFIRMATION" };
                        if (sameEndedBattle) continue;
                        break;
                    }
                    // A lethal skill can reach WinCheck before the first poll. Ended snapshots
                    // omit the hand and fixed buttons. Never cache a win while its own reward
                    // or stage handoff is still absent: a later exit cannot substitute for it.
                    if (confirmedInSameBattle == null && (isPlayCard || isFixedAbility) && sameEndedBattle &&
                        beforeState.inBattle && !beforeState.battleEnded && !afterState.inBattle &&
                        boundSkillUsed && scriptedProgress.NativeVictory &&
                        !BattleTerminalSettlement.UsesScriptedVictory(beforeState.victoryQueue))
                    {
                        if (afterState.victoryRewardReady != true && afterState.stageBossVictorySurface == null)
                        {
                            finalObservation = new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                                ErrorCode = "BATTLE_ENDED_BEFORE_CONFIRMATION",
                                IndeterminateReason = "BATTLE_ENDED_BEFORE_CONFIRMATION" };
                            continue;
                        }
                        confirmedInSameBattle = new EffectObservation { Kind = EffectObservationKind.Confirmed,
                            EvidenceType = isPlayCard ? "BOUND_SKILL_USED" : "FIXED_ABILITY_USED",
                            Summary = request.commandType + " nativeWitness=BOUND_SKILL_USED nativeVictory=True" };
                    }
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
                        if (terminalItem.Kind == EffectObservationKind.Confirmed)
                        {
                            cachedConfirmation = confirmedInSameBattle = terminalItem;
                            confirmedSequence = afterState.sequence;
                        }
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
                    if ((isPlayCard || isFixedAbility) && sameEndedBattle && confirmedInSameBattle != null)
                    {
                        if (BattleTerminalSettlement.CanSettleGenericVictory(beforeState, afterState))
                        {
                            settled = true;
                            finalObservation = new EffectObservation
                            {
                                Kind = EffectObservationKind.Confirmed,
                                EvidenceType = isPlayCard ? "PLAY_CARD_VICTORY_REWARD_READY" : "FIXED_ABILITY_USED",
                                Summary = confirmedInSameBattle.Summary + " victory_reward_ready battle=" + afterState.battleId
                            };
                            break;
                        }
                        if (awaitingPlayCardVictory) continue;
                    }
                    if (sameEndedBattle && afterState.stageBossVictoryPending && isBattleItem && confirmedInSameBattle != null)
                        continue;
                    // Normal exits can clear the battle ID after a witnessed card action.
                    // Ordinary item receipts still require the original ID.
                    if (!isBattleItem && cachedConfirmation != null && string.IsNullOrEmpty(afterState.battleId)
                        && beforeState.sessionId == afterState.sessionId && afterState.sequence >= confirmedSequence)
                        confirmedInSameBattle = cachedConfirmation;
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
                    if (boundWait && validConfirmationFrame && beforeState.turn == afterState.turn)
                        obs = new EffectObservation { Kind = EffectObservationKind.Confirmed,
                            EvidenceType = "WAIT_TURN_USED", Summary = beforeState.turnActions != null &&
                                beforeState.turnActions.waitCount <= 0 ? "WaitAct entered EnemyTurn(false), AP -1" :
                                "WaitAct entered EnemyTurn(false), free wait consumed" };
                }
                else if (isFixedAbility)
                {
                    obs = CheckFixedAbilityObserved(request, beforeState, afterState, boundSkillUsed);
                }
                else if (isExchangeCard)
                {
                    obs = CheckExchangeCardObserved(request, beforeState, afterState, exchangeChange,
                        sameActiveBattle && exchangeCantDraw, exchangeModalAwaitingChoice, exchangeChoice);
                    if (exchangeCrimsonWindow && exchangeModalAwaitingChoice && obs.Kind == EffectObservationKind.Confirmed)
                        obs.EvidenceType = "EXCHANGE_CARD_CRIMSON_CHOICE";
                }
                else if (isBattleItem)
                {
                    obs = !validConfirmationFrame
                        ? new EffectObservation
                        {
                            Kind = EffectObservationKind.Indeterminate,
                            IndeterminateReason = "BATTLE_ITEM_BINDING_CHANGED",
                            ErrorCode = "EFFECT_INDETERMINATE",
                            Summary = "battle_item_binding_mismatch"
                        }
                        : confirmedInSameBattle ?? CheckBattleItemObserved(request.payload, beforeState, afterState);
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
                        trigger.cardCastQueued || boundPlay);
                    if (isPlayCard && obs.Kind == EffectObservationKind.Confirmed)
                        obs.Summary += trigger.cardCastQueued ? " nativeWitness=CAST_ENQUEUED" : " nativeWitness=BOUND_SKILL_USED";
                    committedWhileClosed = isPlayCard && obs.Kind == EffectObservationKind.Confirmed &&
                        CanReportPlayWithClosedWindow(beforeState, latestSnapshot);
                }
                finalObservation = obs;
                // A gap between pages is not a cached confirmation for a later
                // battle exit. Only preserve proven closure at the deadline.
                if (isSelectModal && obs.Kind == EffectObservationKind.Confirmed && latestSnapshot.modalSelection == null &&
                    AwaitSkillChoiceHandoff(trigger.beforeSnapshot.modalSelection, readiness))
                {
                    committedWhileClosed = selectedWindowClosed && validConfirmationFrame;
                    continue;
                }
                if (sameActiveBattle && validConfirmationFrame && obs.Kind == EffectObservationKind.Confirmed)
                {
                    cachedConfirmation = confirmedInSameBattle = obs;
                    confirmedSequence = afterState.sequence;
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
                    if (!validConfirmationFrame) continue;
                    bool stillOpen = readiness != null && (readiness.modalState == "OPEN" ||
                        readiness.selectSkillModalOpen || latestSnapshot.modalSelection != null);
                    if (obs.Kind == EffectObservationKind.Confirmed && !stillOpen && (readyNow || selectedWindowClosed))
                    {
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
                    errorCode = finalObservation.ErrorCode == "PHOENIX_DONT_ACT" ? "PHOENIX_DONT_ACT" : "ACTION_NO_EFFECT",
                    executionStage = ExecutionStage.Completed,
                    lastObservedSequence = lastObservedSeq,
                    message = finalObservation.ErrorCode == "PHOENIX_DONT_ACT" ? finalObservation.Summary :
                        "Native action was triggered and game settled, but no direct action effect was observed.",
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
