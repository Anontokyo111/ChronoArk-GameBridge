using System;
using System.Threading;

namespace ChronoArkGameBridge
{
    internal sealed partial class CommandExecutor
    {
        private static TriggerOutcome CheckBattleWrite(CommandLease lease, DecisionSnapshotDto before)
        {
            string denial = lease.WriteDenial();
            if (denial == null) return null;
            return denial == "HUMAN_CONTROL"
                ? TriggerOutcome.Reject(409, denial, "Player took control. Discard this intent.", false, before)
                : TriggerOutcome.Reject(403, denial, "Player permission changed.", false, before);
        }

        // cardInstanceId identifies the source of a play/swap, but the target of an item.
        // Only a play can use targetCardInstanceId. Item confirmation anchors are internal.
        private static TriggerOutcome ValidateTargetFields(BattleCommand command, CommandPayload payload,
            string mode, DecisionSnapshotDto before)
        {
            if (payload == null) return null;
            bool play = command == BattleCommand.PlayCard;
            bool fixedAbility = command == BattleCommand.FixedAbility;
            bool item = command == BattleCommand.BattleItem;
            bool actorTarget = mode == ActionEnumerator.TargetModeSingleChar ||
                ((play || fixedAbility) && mode == ActionEnumerator.TargetModeNoTargetConfirm);
            bool handTarget = mode == ActionEnumerator.TargetModeSingleHandCard;
            if (payload.targetCardInstanceId.HasValue && !(play && handTarget))
                return TriggerOutcome.Reject(400, item ? "UNEXPECTED_BATTLE_ITEM_TARGET" : "UNEXPECTED_TARGET_CARD",
                    "This action does not accept targetCardInstanceId.", false, before);
            if ((payload.targetActorId != null && !actorTarget) ||
                (payload.actorId != null && !fixedAbility) ||
                (payload.cardInstanceId.HasValue && !play && command != BattleCommand.ExchangeCard && !(item && handTarget)))
                return TriggerOutcome.Reject(400, item ? "UNEXPECTED_BATTLE_ITEM_TARGET" : "UNEXPECTED_TARGET",
                    "Actor or card fields do not match this command and targeting mode.", false, before);
            return null;
        }

        // Keep the Unity Behaviour internal call out of the CLR's compilation of
        // unrelated command preflight paths in the offline dispatcher.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool CanCancelBattleModal(SelectSkillList window)
        {
            return window != null && !window.Hide && !window.DisableBack && window.BackUI != null &&
                window.BackUI.isActiveAndEnabled && window.BackUI.IsInteractable();
        }

        private TriggerOutcome ValidateAndTriggerOnMainThread(
            CommandRequest request,
            BattleCommand command,
            int preStableMs,
            int preStableFrames,
            ExecutionTracker tracker, CommandLease lease)
        {
            tracker.SetStage(ExecutionStage.Validating);
            TriggerOutcome denied;
            DecisionSnapshotDto before = captureDecisionSnapshotOnMainThread(preStableMs, preStableFrames);
            tracker.SetBeforeSnapshot(before);

            BattleSystem battle = BattleSystem.instance;

            if (before == null || before.state == null || !before.state.inBattle || before.state.status != "battle")
            {
                return TriggerOutcome.Reject(409, "NOT_IN_BATTLE", "Game is not currently in an active battle.", false, before);
            }

            if (!string.IsNullOrEmpty(request.expectedBattleId)
                && !string.Equals(request.expectedBattleId, before.state.battleId, StringComparison.Ordinal))
            {
                return TriggerOutcome.Reject(409, "STALE_STATE",
                    "expectedBattleId does not match current battleId.", false, before);
            }

            if (before.state.battleWave == 2 && string.IsNullOrEmpty(request.expectedStateHash))
            {
                return TriggerOutcome.Reject(409, "STALE_STATE",
                    "Use expectedStateHash for the current wave of this battle.", false, before);
            }

            if (command == BattleCommand.BattleItem && string.IsNullOrEmpty(request.expectedStateHash))
            {
                return TriggerOutcome.Reject(409, "BATTLE_ITEM_STATE_HASH_REQUIRED",
                    "Use expectedStateHash from the same combat snapshot as the inventory slot.", false, before);
            }

            if (!string.IsNullOrEmpty(request.expectedStateHash))
            {
                if (!WorldStateReader.IsValidStateHash(request.expectedStateHash)
                    || !WorldStateReader.IsValidStateHash(before.state.stateHash))
                {
                    return TriggerOutcome.Reject(409, "STATE_HASH_INVALID",
                        "Current or expected stateHash is invalid ('hash_err' or empty); refusing write.", false, before);
                }
                if (!string.Equals(request.expectedStateHash, before.state.stateHash, StringComparison.Ordinal))
                {
                    return TriggerOutcome.Reject(409, "STALE_STATE",
                        "expectedStateHash does not match current stateHash.", false, before);
                }
            }
            else if (request.expectedSequence.HasValue && request.expectedSequence.Value != before.state.sequence)
            {
                return TriggerOutcome.Reject(409, "STALE_STATE",
                    "expectedSequence does not match current sequence (provide expectedStateHash for heartbeat tolerance).",
                    false, before);
            }

            if (before.state.phase != null && before.state.phase.battleFinishing)
                return TriggerOutcome.Reject(409, BattleActionGate.BattleFinishingReason,
                    "The native battle outcome is already settling.", false, before);

            if (command != BattleCommand.PlayCard && command != BattleCommand.FixedAbility && command != BattleCommand.BattleItem)
            {
                denied = ValidateTargetFields(command, request.payload, null, before);
                if (denied != null) return denied;
            }

            // P1-01: select_modal_skill requires verified modalSessionId + modalRevision + stable modalOptionId.
            if (command == BattleCommand.SelectModal)
            {
                ModalOptionDto matchedOption;
                int modalErrHttp;
                string modalErrCode;
                string modalErrMsg;
                if (!ValidateModalSelectionRequest(request, before, out matchedOption, out modalErrHttp, out modalErrCode, out modalErrMsg))
                {
                    return TriggerOutcome.Reject(modalErrHttp, modalErrCode, modalErrMsg, false, before);
                }

                if (before.actionReadiness.reason != BattleActionGate.SkillModalReason)
                {
                    Action activate;
                    var interaction = BattleModalInteraction.Find();
                    var current = BattleModalInteraction.Read(interaction, registry,
                        request.payload.modalOptionId, out activate);
                    if (current == null || !current.optionsComplete || activate == null || current.modalSessionId != request.payload.modalSessionId ||
                        current.modalRevision != request.payload.modalRevision)
                        return TriggerOutcome.Reject(409, "STALE_MODAL_STATE",
                            "The current battle interaction no longer matches the selected option.", false, before);

                    denied = CheckBattleWrite(lease, before);
                    if (denied != null) return denied;
                    actionGate.ResetStability();
                    tracker.SetStage(ExecutionStage.SideEffectPossible);
                    activate();
                    tracker.SetStage(ExecutionStage.Triggered);
                    var interactionOutcome = TriggerOutcome.Success(before);
                    if (interaction is SelectItemUI)
                        interactionOutcome.selectedWindowClosed = () => interaction == null;
                    return interactionOutcome;
                }

                SelectSkillList selectedWindow = WorldStateReader.FindActiveSelectSkillList();
                if (request.payload != null && request.payload.modalCancel == true)
                {
                    if (!CanCancelBattleModal(selectedWindow))
                    {
                        return TriggerOutcome.Reject(409, "MODAL_CANCEL_NOT_AVAILABLE",
                            "Current SelectSkillList modal cannot be cancelled.", false, before);
                    }
                    denied = CheckBattleWrite(lease, before);
                    if (denied != null) return denied;
                    actionGate.ResetStability();
                    tracker.SetStage(ExecutionStage.SideEffectPossible);
                    selectedWindow.CancelButton();
                    tracker.SetStage(ExecutionStage.Triggered);
                    return TriggerOutcome.Success(before);
                }

                Skill chosen = ResolveModalSkillByOptionId(registry,
                    WorldStateReader.ReadWorldSkillOptions(selectedWindow), matchedOption);
                if (chosen == null)
                {
                    return TriggerOutcome.Reject(409, "STALE_MODAL_STATE",
                        "Target modal optionId=" + matchedOption.optionId + " no longer matches live SelectSkillList.", false, before);
                }
                if (!ActionEnumerator.IsLiveModalSkillOptionSelectable(chosen, selectedWindow))
                {
                    return TriggerOutcome.Reject(409, "MODAL_OPTION_NOT_INTERACTABLE",
                        "Modal optionId=" + matchedOption.optionId + " is not interactable.", false, before);
                }

                denied = CheckBattleWrite(lease, before);
                if (denied != null) return denied;
                actionGate.ResetStability();
                tracker.SetStage(ExecutionStage.SideEffectPossible);
                var selectedButton = chosen.MyButton;
                bool invoked = false;
                SkillButton.SkillClickDel witness = clicked => invoked = ReferenceEquals(clicked, selectedButton);
                selectedButton.ClickDelegate += witness;
                try { selectedButton.Click(); }
                finally { selectedButton.ClickDelegate -= witness; }
                if (!invoked)
                    return TriggerOutcome.Unknown(504, "MODAL_CLICK_UNVERIFIED", "The bound selection callback did not finish.", before);
                tracker.SetStage(ExecutionStage.Triggered);
                var outcome = TriggerOutcome.Success(before);
                outcome.selectedWindowClosed = () => selectedWindow == null || selectedWindow.Destoryed;
                return outcome;
            }

            if (before.actionReadiness == null || !before.actionReadiness.ready)
            {
                string reason = before.actionReadiness != null ? before.actionReadiness.reason : "NOT_READY";
                bool retryable = reason == "STATE_STABILIZING" || reason == "DELAY_WAIT_ACTIVE"
                    || reason == "EFFECT_DELAY_QUEUE_NON_EMPTY" || reason == "ACTION_WINDOW_CLOSED";
                string msg = retryable
                    ? "Battle action gate is not ready: " + reason + ". Safe to retry with a NEW commandId after refreshing snapshot."
                    : "Battle action gate is not ready: " + reason;
                return TriggerOutcome.Reject(409, reason, msg, retryable, before);
            }

            if (command == BattleCommand.EndTurn)
            {
                if (before.availableActions == null || !before.availableActions.canEndTurn)
                {
                    string reason = before.availableActions != null ? before.availableActions.endTurnBlockedReason : "CANT_TURN_END";
                    return TriggerOutcome.Reject(409, reason ?? "CANT_TURN_END",
                        "Cannot end turn right now: " + reason, false, before);
                }

                // F-002: Mark SIDE_EFFECT_POSSIBLE immediately before invoking native TurnEnd().
                BattleTerminalSettlement.Begin(request, before.state, battle, registry);
                denied = CheckBattleWrite(lease, before);
                if (denied != null) return denied;
                actionGate.ResetStability();
                tracker.SetStage(ExecutionStage.SideEffectPossible);
                battle.TurnEnd();
                tracker.SetStage(ExecutionStage.Triggered);
                var outcome = TriggerOutcome.Success(before);
                // TurnEnd closes the action window before starting EnemyTurn. EnemyTurn resets
                // NowEndedTurn before queued IP_TurnEnd effects finish.
                outcome.endTurnStarted = before.state.phase != null && before.state.phase.actionWindow == true &&
                    battle.ActWindow != null && !battle.ActWindow.On;
                return outcome;
            }

            if (command == BattleCommand.WaitTurn)
            {
                if (before.availableActions == null || !before.availableActions.canWait
                    || battle.AllyTeam == null || before.state.turnActions == null
                    || before.state.turnActions.waitCount != battle.AllyTeam.WaitCount
                    || before.state.turnActions.turnUseWaitNum != battle.AllyTeam.TurnUseWaitNum
                    || (battle.AllyTeam.WaitCount <= 0 && (!BattleActionGate.CanPayForWait(battle.AllyTeam)
                        || before.state.mana == null || before.state.mana.current != battle.AllyTeam.AP))
                    || battle.ActWindow == null || battle.ActWindow.Wait == null)
                {
                    string reason = before.availableActions != null ? before.availableActions.waitBlockedReason : "WAIT_NOT_AVAILABLE";
                    return TriggerOutcome.Reject(409, reason ?? "WAIT_NOT_AVAILABLE",
                        "Cannot wait right now: " + reason, false, before);
                }

                BattleTerminalSettlement.Begin(request, before.state, battle, registry);
                denied = CheckBattleWrite(lease, before);
                if (denied != null) return denied;
                actionGate.ResetStability();
                tracker.SetStage(ExecutionStage.SideEffectPossible);
                battle.ActWindow.Wait.WaitAct();
                tracker.SetStage(ExecutionStage.Triggered);
                return TriggerOutcome.Success(before);
            }

            if (command == BattleCommand.ExchangeCard)
            {
                TriggerOutcome rejection = ValidateExchangeCardRequest(request.payload, before);
                if (rejection != null) return rejection;
                Skill exSkill;
                if (!registry.TryResolveSkill(request.payload.cardInstanceId.Value, out exSkill) || battle.AllyTeam == null
                    || battle.AllyTeam.Skills == null || !battle.AllyTeam.Skills.Exists(row => ReferenceEquals(row, exSkill)))
                {
                    return TriggerOutcome.Reject(409, "CARD_NOT_IN_HAND",
                        "Target cardInstanceId is not in current hand.", false, before);
                }
                denied = CheckBattleWrite(lease, before);
                if (denied != null) return denied;
                var outcome = TriggerOutcome.Success(before);
                BindExchangeHand(outcome, battle, exSkill);
                actionGate.ResetStability();
                tracker.SetStage(ExecutionStage.SideEffectPossible);
                var observation = BattleSwapObservation.Click(battle, exSkill.MyButton);
                tracker.SetStage(ExecutionStage.Triggered);
                if (observation != null)
                {
                    outcome.readExchangeCantDraw = () => observation.CantDraw;
                    outcome.readExchangeOracleWindow = () => observation.IsOracleWindowOpen;
                    outcome.readExchangeCrimsonWindow = () => observation.IsCrimsonWindowOpen;
                }
                return outcome;
            }

            if (command == BattleCommand.BattleItem)
            {
                return CheckBattleWrite(lease, before) ?? TriggerBattleItem(request.payload, before, battle, tracker, lease);
            }

            if (command == BattleCommand.FixedAbility)
            {
                if (request.payload == null || string.IsNullOrEmpty(request.payload.actorId))
                {
                    return TriggerOutcome.Reject(400, "MISSING_ACTOR_ID",
                        "payload.actorId is required for use_fixed_ability.", false, before);
                }

                AvailableFixedAbilityDto fixedAction = FindFixedAbilityAction(before.availableActions, request.payload.actorId);
                if (fixedAction == null)
                {
                    return TriggerOutcome.Reject(409, "FIXED_ABILITY_NOT_FOUND",
                        "No fixed ability found for actorId=" + request.payload.actorId, false, before);
                }
                if (!fixedAction.supported)
                {
                    return TriggerOutcome.Reject(409, "UNSUPPORTED_FIXED_ABILITY",
                        "Fixed ability target mode not supported: " + fixedAction.blockedReason, false, before);
                }
                denied = ValidateTargetFields(command, request.payload, fixedAction.targetMode, before);
                if (denied != null) return denied;
                if (!fixedAction.valid || !fixedAction.feasible)
                {
                    return TriggerOutcome.Reject(409, fixedAction.blockedReason ?? "FIXED_ABILITY_NOT_USABLE",
                        "Fixed ability cannot be used: " + fixedAction.blockedReason, false, before);
                }

                BattleChar casterChar;
                if (!registry.TryResolveActor(request.payload.actorId, out casterChar))
                {
                    return TriggerOutcome.Reject(409, "ACTOR_NOT_FOUND", "Could not resolve actorId.", false, before);
                }
                BattleAlly ally = casterChar as BattleAlly;
                if (ally == null || ally.MyBasicSkill == null || !ally.MyBasicSkill.interactable || ally.MyBasicSkill.InActive)
                {
                    return TriggerOutcome.Reject(409, "FIXED_ABILITY_NOT_INTERACTABLE",
                        "Fixed ability button is not interactable.", false, before);
                }

                Skill fixedSkill = ally.MyBasicSkill.buttonData ?? ally.BasicSkill;
                if (fixedSkill == null || fixedSkill.TargetTypeKey != fixedAction.targetTypeKey)
                    return TriggerOutcome.Reject(409, "STALE_STATE", "Fixed ability targeting changed.", false, before);
                BattleChar fixedTarget = null;
                if (fixedAction.targetMode == ActionEnumerator.TargetModeSingleChar)
                {
                    string tid = request.payload.targetActorId;
                    if (string.IsNullOrEmpty(tid))
                    {
                        return TriggerOutcome.Reject(400, "MISSING_TARGET_ACTOR_ID",
                            "payload.targetActorId is required for single-target fixed ability.", false, before);
                    }
                    if (!fixedAction.validTargetIds.Contains(tid))
                    {
                        return TriggerOutcome.Reject(409, "INVALID_TARGET",
                            "targetActorId=" + tid + " is not in validTargetIds.", false, before);
                    }
                    if (!registry.TryResolveActor(tid, out fixedTarget) || !ActionEnumerator.CanSelectTarget(fixedTarget, fixedSkill))
                    {
                        return TriggerOutcome.Reject(409, "TARGET_NOT_SELECTABLE",
                            "targetActorId=" + tid + " is no longer selectable.", false, before);
                    }
                }
                else if (fixedAction.targetMode == ActionEnumerator.TargetModeNoTargetConfirm)
                {
                    string anchorId = ConfirmationAnchor(fixedAction.validTargetIds, request.payload.targetActorId);
                    if (string.IsNullOrEmpty(anchorId)
                        || !registry.TryResolveActor(anchorId, out fixedTarget)
                        || !ActionEnumerator.CanSelectTarget(fixedTarget, fixedSkill))
                    {
                        return TriggerOutcome.Reject(409, "NO_VALID_ANCHOR_TARGET",
                            "Could not resolve anchor target for fixed ability.", false, before);
                    }
                }

                BattleTerminalSettlement.Begin(request, before.state, battle, registry);
                if (!BattleTerminalSettlement.CanObserveRefusal(ally, request))
                    return TriggerOutcome.Reject(409, ActionEnumerator.ObserverDegraded,
                        "Cannot distinguish Phoenix refusal from a fixed ability charge.", false, before);
                denied = CheckBattleWrite(lease, before);
                if (denied != null) return denied;
                actionGate.ResetStability();
                tracker.SetStage(ExecutionStage.SideEffectPossible);
                BattleTerminalSettlement.BindSkill(fixedSkill, fixedTarget, fixedAction.targetTypeKey);
                if (fixedAction.targetMode == ActionEnumerator.TargetModeNoTargetImmediate)
                    ally.MyBasicSkill.Click();
                else
                {
                    var failure = RunTargetSelection(lease, before, battle, fixedSkill, null, ally.MyBasicSkill.Click,
                        () => fixedTarget != null && ActionEnumerator.CanSelectTarget(fixedTarget, fixedSkill),
                        () => fixedTarget.Click());
                    if (failure != null) return failure;
                }

                tracker.SetStage(ExecutionStage.Triggered);
                return TriggerOutcome.Success(before);
            }

            if (request.payload == null || !request.payload.cardInstanceId.HasValue)
            {
                return TriggerOutcome.Reject(400, "MISSING_CARD_INSTANCE_ID",
                    "payload.cardInstanceId is required for play_card.", false, before);
            }

            int cardInstanceId = request.payload.cardInstanceId.Value;
            AvailableCardActionDto cardAction = FindCardAction(before.availableActions, cardInstanceId);
            if (cardAction == null)
            {
                return TriggerOutcome.Reject(409, "CARD_NOT_IN_HAND",
                    "Card instanceId=" + cardInstanceId + " is not in current hand.", false, before);
            }

            if (!cardAction.supported)
            {
                return TriggerOutcome.Reject(409, "UNSUPPORTED_CARD_ACTION",
                    "Card is not supported in v1: " + cardAction.unsupportedReason, false, before);
            }

            denied = ValidateTargetFields(command, request.payload, cardAction.targetMode, before);
            if (denied != null) return denied;
            if (!cardAction.valid || !cardAction.feasible)
            {
                return TriggerOutcome.Reject(409, cardAction.blockedReason ?? "CARD_NOT_PLAYABLE",
                    "Card cannot be played: " + cardAction.blockedReason, false, before);
            }

            Skill skill;
            if (!registry.TryResolveSkill(cardInstanceId, out skill)
                || battle.AllyTeam == null
                || battle.AllyTeam.Skills == null
                || !battle.AllyTeam.Skills.Contains(skill))
            {
                return TriggerOutcome.Reject(409, "CARD_INSTANCE_STALE",
                    "Card instance could not be resolved in AllyTeam.Skills.", false, before);
            }

            if (skill.TargetTypeKey != cardAction.targetTypeKey)
                return TriggerOutcome.Reject(409, "STALE_STATE", "Card targeting changed.", false, before);

            SkillButton button = skill.MyButton;
            if (button == null || !ReferenceEquals(skill, button.Myskill) || !button.interactable)
            {
                return TriggerOutcome.Reject(409, "BUTTON_NOT_INTERACTABLE",
                    "Card SkillButton is null or not interactable.", false, before);
            }

            BattleChar targetChar = null;
            Skill targetCard = null;
            int? targetCardId = request.payload.targetCardInstanceId;
            if (cardAction.targetMode == ActionEnumerator.TargetModeSingleHandCard)
            {
                if (!PublishedHandTarget(cardAction, request.payload, before.state) ||
                    !registry.TryResolveSkill(targetCardId.Value, out targetCard) ||
                    !ActionEnumerator.CanAccelerate(battle, skill, targetCard))
                    return TriggerOutcome.Reject(409, "INVALID_TARGET_CARD", "Choose an eligible visible hand card.", false, before);
            }
            else if (cardAction.targetMode == ActionEnumerator.TargetModeSingleChar)
            {
                string targetId = request.payload.targetActorId;
                if (string.IsNullOrEmpty(targetId))
                {
                    return TriggerOutcome.Reject(400, "MISSING_TARGET_ACTOR_ID",
                        "payload.targetActorId is required for single-target card.", false, before);
                }
                if (!cardAction.validTargetIds.Contains(targetId))
                {
                    return TriggerOutcome.Reject(409, "INVALID_TARGET",
                        "targetActorId=" + targetId + " is not in validTargetIds.", false, before);
                }
                if (!registry.TryResolveActor(targetId, out targetChar) || !ActionEnumerator.CanSelectTarget(targetChar, skill))
                {
                    return TriggerOutcome.Reject(409, "TARGET_NOT_SELECTABLE",
                        "targetActorId=" + targetId + " is no longer selectable.", false, before);
                }
            }
            else if (cardAction.targetMode == ActionEnumerator.TargetModeNoTargetConfirm)
            {
                string anchorId = ConfirmationAnchor(cardAction.validTargetIds, request.payload.targetActorId);
                if (string.IsNullOrEmpty(anchorId)
                    || !registry.TryResolveActor(anchorId, out targetChar)
                    || !ActionEnumerator.CanSelectTarget(targetChar, skill))
                {
                    return TriggerOutcome.Reject(409, "NO_VALID_ANCHOR_TARGET",
                        "Could not resolve a valid anchor target for no-target card.", false, before);
                }
            }

            // Recheck live capability even when the published action was feasible.
            if (!ActionEnumerator.CanObservePlay(battle, before.state, skill, cardAction.targetMode,
                BattleTerminalSettlement.Health().ready))
                return TriggerOutcome.Reject(409, ActionEnumerator.ObserverDegraded,
                    "The native skill observer required to verify this play is unavailable.", false, before);

            // F-002 & A2-02: Mark SIDE_EFFECT_POSSIBLE before native button.Click().
            // Any failure from this point onward MUST report OUTCOME_UNKNOWN, never plain REJECTED.
            BattleTerminalSettlement.Begin(request, before.state, battle, registry);
            if (!BattleTerminalSettlement.CanObserveRefusal(skill.Master, request))
                return TriggerOutcome.Reject(409, ActionEnumerator.ObserverDegraded,
                    "Cannot distinguish Phoenix refusal from a skill charge.", false, before);
            denied = CheckBattleWrite(lease, before);
            if (denied != null) return denied;
            actionGate.ResetStability();
            tracker.SetStage(ExecutionStage.SideEffectPossible);
            BattleTerminalSettlement.BindSkill(skill, targetChar, cardAction.targetTypeKey, targetCard);
            var oldCasts = battle.CastSkills == null ? null : battle.CastSkills.ToArray();
            Func<TriggerOutcome> played = () =>
            {
                var result = TriggerOutcome.Success(before);
                result.cardCastQueued = targetCard == null && HasNewCardCast(oldCasts, battle.CastSkills, skill, targetChar,
                    cardAction.targetMode == ActionEnumerator.TargetModeNoTargetImmediate ? skill : null);
                return result;
            };
            if (cardAction.targetMode == ActionEnumerator.TargetModeNoTargetImmediate)
                button.Click();
            else
            {
                var failure = RunTargetSelection(lease, before, battle, skill, null, button.Click,
                    () => targetCard != null ? ActionEnumerator.CanAccelerate(battle, skill, targetCard)
                        : targetChar != null && ActionEnumerator.CanSelectTarget(targetChar, skill),
                    () => { if (targetCard != null) targetCard.MyButton.Click(); else targetChar.Click(); });
                if (failure != null) return failure;
            }

            tracker.SetStage(ExecutionStage.Triggered);
            return played();
        }

        internal static bool PublishedHandTarget(AvailableCardActionDto action, CommandPayload payload, GameStateSnapshot state)
        {
            int? id = payload.targetCardInstanceId;
            return id.HasValue && id.Value > 0 && id != action.cardInstanceId && payload.targetActorId == null &&
                action.candidateCardInstanceIds != null && action.candidateCardInstanceIds.Contains(id.Value) &&
                IsVisibleBattleItemCardTarget(state, id.Value);
        }

        internal static string ConfirmationAnchor(System.Collections.Generic.IList<string> selectable, string requested)
        {
            if (selectable == null || selectable.Count == 0) return null;
            if (requested == null) return selectable[0];
            return selectable.Contains(requested) ? requested : null;
        }

        private static ActorDto FindActor(System.Collections.Generic.List<ActorDto> actors, string actorId)
        {
            if (actors == null || string.IsNullOrEmpty(actorId)) return null;
            for (int i = 0; i < actors.Count; i++)
            {
                if (actors[i] != null && string.Equals(actors[i].id, actorId, StringComparison.Ordinal)) return actors[i];
            }
            return null;
        }

        private static AvailableFixedAbilityDto FindFixedAbilityAction(AvailableActionsDto actions, string actorId)
        {
            if (actions == null || actions.fixedAbilities == null || string.IsNullOrEmpty(actorId)) return null;
            for (int i = 0; i < actions.fixedAbilities.Count; i++)
            {
                if (actions.fixedAbilities[i] != null && string.Equals(actions.fixedAbilities[i].actorId, actorId, StringComparison.Ordinal))
                {
                    return actions.fixedAbilities[i];
                }
            }
            return null;
        }

        private static AvailableCardActionDto FindCardAction(AvailableActionsDto actions, int cardInstanceId)
        {
            if (actions == null || actions.cards == null) return null;
            for (int i = 0; i < actions.cards.Count; i++)
            {
                if (actions.cards[i].cardInstanceId == cardInstanceId)
                {
                    return actions.cards[i];
                }
            }
            return null;
        }
    }
}
