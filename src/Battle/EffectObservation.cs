using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    internal sealed partial class CommandExecutor
    {
        // This is only a shape check on the native resolver's return value. The
        // observer also requires the exact list to reach the bound skill effect.
        internal static bool IsResolvedSingleTarget(BattleSystem battle, string type, BattleChar selected,
            List<BattleChar> targets)
        {
            if (ReferenceEquals(battle, null) || ReferenceEquals(selected, null) ||
                !ReferenceEquals(selected.BattleInfo, battle) || targets == null || targets.Count != 1 ||
                ReferenceEquals(targets[0], null) || !ReferenceEquals(targets[0].BattleInfo, battle)) return false;
            if (type == GDEItemKeys.s_targettype_random_enemy)
                return selected is BattleEnemy && targets[0] is BattleEnemy;
            // In particular, enemy_PlusRandom must always retain its primary target.
            if (!ReferenceEquals(selected, targets[0])) return false;
            if (type == GDEItemKeys.s_targettype_enemy) return selected is BattleEnemy;
            if (type == GDEItemKeys.s_targettype_ally || type == GDEItemKeys.s_targettype_otherally ||
                type == GDEItemKeys.s_targettype_deathally) return selected is BattleAlly;
            return type == GDEItemKeys.s_targettype_all_onetarget;
        }

        internal static bool HasNewCardCast(CastingSkill[] prior, System.Collections.Generic.List<CastingSkill> casts,
            Skill skill, BattleChar target, Skill handTarget = null)
        {
            return !ReferenceEquals(skill, null) && !ReferenceEquals(skill.Master, null) && prior != null && casts != null && casts.Exists(c => c != null &&
                ReferenceEquals(c.skill, skill) && ReferenceEquals(c.Usestate, skill.Master) &&
                ReferenceEquals(c.Target, target) && ReferenceEquals(c.SkillTarget, handTarget) && !Array.Exists(prior, old => ReferenceEquals(old, c)));
        }

        internal static bool IsEndTurnWaitingForChoice(DecisionSnapshotDto before, DecisionSnapshotDto after,
            bool endTurnStarted = false)
        {
            if (before == null || before.modalSelection != null || !HasActionableBattleModal(after))
                return false;
            GameStateSnapshot origin = before.state;
            GameStateSnapshot latest = after.state;
            return origin != null && latest != null && origin.inBattle && latest.inBattle &&
                !origin.battleEnded && !latest.battleEnded && !string.IsNullOrEmpty(origin.battleId) &&
                origin.battleId == latest.battleId && !string.IsNullOrEmpty(origin.sessionId) &&
                origin.sessionId == latest.sessionId && latest.sequence > origin.sequence &&
                origin.phase != null && latest.phase != null && !origin.phase.nowEndedTurn &&
                (latest.turn > origin.turn || latest.turn == origin.turn && (latest.phase.nowEndedTurn || endTurnStarted)) &&
                latest.phase.actionWindow == false;
        }

        private static bool HasActionableBattleModal(DecisionSnapshotDto snapshot)
        {
            if (snapshot == null || !BattleActionGate.IsBattleModalReason(snapshot.actionReadiness))
                return false;
            ModalSelectionDto modal = snapshot.modalSelection;
            return modal != null && !string.IsNullOrEmpty(modal.modalType) &&
                !string.IsNullOrEmpty(modal.modalSessionId) && modal.modalRevision > 0 &&
                modal.optionsComplete && modal.unreadableOptionCount == 0 && modal.options != null &&
                modal.options.Count >= modal.rawOptionCount &&
                (modal.canCancel || modal.options.Exists(o => o != null && o.interactable && !string.IsNullOrEmpty(o.optionId)));
        }

        /// <summary>
        /// F-003 & A2-01: Strict direct-evidence verification for play_card and end_turn.
        /// Missing observation data (e.g. after.hand == null), inactive/switched battle snapshots,
        /// or unrelated stateHash drift are classified as Indeterminate (leading to OUTCOME_UNKNOWN), NEVER SUCCEEDED.
        /// </summary>
        internal static bool ShowsVictoryTransition(GameStateSnapshot before, GameStateSnapshot after)
        {
            return before != null && after != null && before.inBattle && !before.battleEnded &&
                after.inBattle && !after.battleEnded && !string.IsNullOrEmpty(before.battleId) &&
                string.Equals(after.battleId, before.battleId, StringComparison.Ordinal) &&
                string.Equals(after.sessionId, before.sessionId, StringComparison.Ordinal) &&
                after.sequence > before.sequence && after.phase != null &&
                (after.phase.battleFinishing || after.phase.delayWait == true) &&
                before.enemies != null && before.enemies.Exists(actor => actor != null && !actor.dead) &&
                after.enemies != null && after.enemies.TrueForAll(actor => actor != null && actor.dead);
        }

        internal static bool AwaitAzarFinalAttack(GameStateSnapshot before, GameStateSnapshot after,
            BattleTerminalSettlement.ScriptedBattleProgress progress)
        {
            return progress != null && progress.AzarFinalAttack && progress.ActionWitness == "BOUND_SKILL_USED" &&
                BattleTerminalSettlement.SameEncounterLater(before, after) &&
                before.victoryQueue == EndgameTrueEndingActions.AzarQueue && before.inBattle && !before.battleEnded &&
                after.inBattle && !after.battleEnded && after.phase != null && after.phase.delayWait == true &&
                after.phase.actionWindow == false;
        }

        // A single hit may trigger several body breaks. A closed window with
        // damage and queued effects warrants extra time, never a success receipt.
        internal static bool AwaitProgramMasterDamageQueue(GameStateSnapshot before, DecisionSnapshotDto sample)
        {
            var after = sample != null ? sample.state : null;
            var gate = sample != null ? sample.actionReadiness : null;
            return BattleTerminalSettlement.SameEncounterLater(before, after) &&
                before.victoryQueue == EndgameTrueEndingActions.MasterQueue &&
                before.inBattle && !before.battleEnded && after.inBattle && !after.battleEnded &&
                gate != null && !gate.ready && !gate.paused && !gate.blockingUiOpen && gate.pendingDelayCount > 0 &&
                sample.modalSelection == null && after.phase != null &&
                after.phase.delayWait == true && after.phase.actionWindow == false &&
                before.enemies != null && after.enemies != null &&
                after.enemies.Exists(e => e != null && !e.dead && e.hp > 1 && !string.IsNullOrEmpty(e.id) &&
                    before.enemies.Exists(b => b != null && b.id == e.id && !b.dead && b.hp > e.hp));
        }

        internal static bool ShowsProgramMasterVictoryTransition(GameStateSnapshot before, GameStateSnapshot after)
        {
            if (!EndgameTrueEndingActions.IsProgramMasterQueue(before.victoryQueue) ||
                !BattleTerminalSettlement.SameEncounterLater(before, after)) return false;
            if (after.battleEnded || ShowsVictoryTransition(before, after)) return true;
            // The first Program Master can remain at 1 HP during a delayed scripted sequence.
            return after.inBattle && after.phase != null && after.phase.delayWait == true &&
                after.phase.actionWindow == false && after.enemies != null && before.enemies != null &&
                after.enemies.Exists(enemy => enemy != null && enemy.hp == 1 && !enemy.dead &&
                    before.enemies.Exists(prior => prior != null && prior.id == enemy.id && prior.hp > 1));
        }

        internal static bool CanReportPlayWithClosedWindow(GameStateSnapshot before, DecisionSnapshotDto snapshot)
        {
            if (snapshot == null) return false;
            var after = snapshot.state;
            var r = snapshot.actionReadiness;
            return BattleTerminalSettlement.SameEncounterLater(before, after) &&
                before.turn.HasValue && before.turn == after.turn && after.inBattle && !after.battleEnded &&
                !BattleTerminalSettlement.UsesScriptedVictory(before.victoryQueue) && !after.battleWave.HasValue &&
                after.enemies != null && after.enemies.Exists(a => a != null && !a.dead && a.hp > 0) &&
                after.phase != null && after.phase.actionWindow == false && after.phase.delayWait == false &&
                !after.phase.battleFinishing && !after.phase.hasSelectedSkill && !after.phase.nowEndedTurn &&
                !after.phase.targetSelecting && !after.phase.cantTurnEnd && snapshot.modalSelection == null &&
                r != null && r.inBattle && !r.battleEnded && !r.ready && r.reason == "ACTION_WINDOW_CLOSED" && r.actionWindow == false &&
                r.delayWait == false && r.pendingDelayCount == 0 && !r.targetSelecting && !r.paused &&
                !r.blockingUiOpen && r.modalState == "CLOSED" && !r.selectSkillModalOpen &&
                r.stableMs >= PlayCardPostStableMs && r.stableFrames >= PlayCardPostStableFrames;
        }

        internal static EffectObservation CheckEffectObserved(
            bool isPlayCard,
            CommandRequest request,
            GameStateSnapshot before,
            GameStateSnapshot after, bool boundPlay = false)
        {
            if (before == null || after == null)
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "SNAPSHOT_MISSING",
                    ErrorCode = "EFFECT_INDETERMINATE"
                };
            }

            // A2-01: Never treat an inactive/ended/switched battle snapshot as direct card-removal or turn evidence.
            if (!string.IsNullOrEmpty(after.battleId)
                && !string.Equals(before.battleId, after.battleId, StringComparison.Ordinal))
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "BATTLE_SWITCHED_DURING_SETTLE",
                    ErrorCode = "BATTLE_SWITCHED_DURING_SETTLE",
                    Summary = "battle_switched before=" + before.battleId + " after=" + after.battleId
                };
            }

            if (!after.inBattle || after.battleEnded)
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "BATTLE_ENDED_BEFORE_CONFIRMATION",
                    ErrorCode = "BATTLE_ENDED_BEFORE_CONFIRMATION",
                    Summary = "battle_ended_without_confirmation status=" + after.status
                };
            }

            if (!isPlayCard)
            {
                if (!before.turn.HasValue || !after.turn.HasValue)
                {
                    return new EffectObservation
                    {
                        Kind = EffectObservationKind.Indeterminate,
                        IndeterminateReason = "TURN_DATA_MISSING",
                        ErrorCode = "EFFECT_INDETERMINATE"
                    };
                }
                if (after.turn.Value > before.turn.Value)
                {
                    return new EffectObservation
                    {
                        Kind = EffectObservationKind.Confirmed,
                        EvidenceType = "TURN_ADVANCED",
                        Summary = "turn=" + before.turn.Value + "->" + after.turn.Value
                    };
                }
                return new EffectObservation { Kind = EffectObservationKind.NotObserved };
            }

            int cardId = request != null && request.payload != null && request.payload.cardInstanceId.HasValue
                ? request.payload.cardInstanceId.Value
                : -1;

            if (after.hand == null)
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "AFTER_HAND_NULL",
                    ErrorCode = "EFFECT_INDETERMINATE"
                };
            }

            bool cardStillInHand = false;
            for (int i = 0; i < after.hand.Count; i++)
            {
                if (after.hand[i] != null && after.hand[i].instanceId == cardId)
                {
                    cardStillInHand = true;
                    break;
                }
            }

            int beforeAp = before.mana != null ? before.mana.current : -1;
            int afterAp = after.mana != null ? after.mana.current : -1;
            int beforeHand = before.hand != null ? before.hand.Count : -1;
            int afterHand = after.hand.Count;
            string summary = "cardRemoved=" + (!cardStillInHand)
                + " ap=" + beforeAp + "->" + afterAp
                + " hand=" + beforeHand + "->" + afterHand;

            if (!cardStillInHand && (!boundPlay || !BattleTerminalSettlement.SameEncounterLater(before, after) ||
                cardId <= 0 || after.hand.Exists(c => c == null || c.instanceId <= 0) ||
                before.hand == null || !before.hand.Exists(c => c != null && c.instanceId == cardId)))
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, Summary = summary,
                    ErrorCode = "EFFECT_INDETERMINATE", IndeterminateReason = "PLAY_CARD_EXECUTION_UNVERIFIED" };

            if (!cardStillInHand)
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Confirmed,
                    EvidenceType = "PLAY_CARD_REMOVED",
                    Summary = summary
                };
            }

            // Card is STILL in hand. An unrelated hash change must NOT be treated as SUCCEEDED.
            bool hashChanged = !string.Equals(before.stateHash, after.stateHash, StringComparison.Ordinal);
            if (hashChanged)
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Indeterminate,
                    Summary = summary,
                    IndeterminateReason = "CARD_STILL_IN_HAND_BUT_STATE_CHANGED",
                    ErrorCode = "EFFECT_INDETERMINATE"
                };
            }

            return new EffectObservation
            {
                Kind = EffectObservationKind.NotObserved,
                Summary = summary
            };
        }

        /// <summary>
        /// P1-02: Strict wait_turn verification.
        /// Requires direct evidence of waitCount decrease or turnUseWaitNum increase;
        /// missing turnActions or unrelated stateHash drift is Indeterminate (NEVER Confirmed, NEVER -1 sentinel).
        /// </summary>
        internal static EffectObservation CheckWaitTurnObserved(
            GameStateSnapshot before,
            GameStateSnapshot after)
        {
            if (before == null || after == null)
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "SNAPSHOT_MISSING", ErrorCode = "EFFECT_INDETERMINATE" };
            }
            if (!string.IsNullOrEmpty(after.battleId)
                && !string.Equals(before.battleId, after.battleId, StringComparison.Ordinal))
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "BATTLE_SWITCHED_DURING_SETTLE", ErrorCode = "BATTLE_SWITCHED_DURING_SETTLE" };
            }
            if (!after.inBattle || after.battleEnded)
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "BATTLE_ENDED_BEFORE_CONFIRMATION", ErrorCode = "BATTLE_ENDED_BEFORE_CONFIRMATION" };
            }
            // Both counters belong to a single turn. A replayed frame or the next
            // turn's reset cannot confirm this command.
            if (!BattleTerminalSettlement.SameEncounterLater(before, after) ||
                !before.inBattle || before.battleEnded || !before.turn.HasValue || before.turn != after.turn)
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "WAIT_TURN_BINDING_CHANGED", ErrorCode = "EFFECT_INDETERMINATE" };
            }
            if (before.turnActions == null || after.turnActions == null)
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "WAIT_COUNTER_MISSING", ErrorCode = "EFFECT_INDETERMINATE" };
            }

            int beforeWait = before.turnActions.waitCount;
            int afterWait = after.turnActions.waitCount;
            int beforeUsed = before.turnActions.turnUseWaitNum;
            int afterUsed = after.turnActions.turnUseWaitNum;

            bool paid = beforeWait <= 0 && afterWait == beforeWait && afterUsed == beforeUsed + 1 &&
                before.mana != null && after.mana != null && before.mana.current >= 1 &&
                after.mana.current == before.mana.current - 1;
            if (paid || beforeWait > 0 && (afterWait < beforeWait || afterUsed > beforeUsed))
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Confirmed,
                    EvidenceType = "WAIT_TURN_USED",
                    Summary = "wait=" + beforeWait + "->" + afterWait + " used=" + beforeUsed + "->" + afterUsed
                        + (paid ? " AP=" + before.mana.current + "->" + after.mana.current : "")
                };
            }

            bool hashChanged = !string.Equals(before.stateHash, after.stateHash, StringComparison.Ordinal);
            if (hashChanged)
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "WAIT_COUNTER_UNCHANGED_BUT_STATE_CHANGED",
                    ErrorCode = "EFFECT_INDETERMINATE",
                    Summary = "wait=" + beforeWait + "->" + afterWait
                };
            }

            return new EffectObservation { Kind = EffectObservationKind.NotObserved, Summary = "wait=" + beforeWait + "->" + afterWait };
        }

        /// <summary>
        /// P1-02: Strict use_fixed_ability verification.
        /// A fixed skill may disable every ally's button. Only the bound skill witness or
        /// an actor-specific change on the requested ability can confirm the action.
        /// </summary>
        internal static EffectObservation CheckFixedAbilityObserved(
            CommandRequest request,
            GameStateSnapshot before,
            GameStateSnapshot after,
            bool boundSkillUsed = false)
        {
            if (before == null || after == null)
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "SNAPSHOT_MISSING", ErrorCode = "EFFECT_INDETERMINATE" };
            }
            if (!string.IsNullOrEmpty(after.battleId)
                && !string.Equals(before.battleId, after.battleId, StringComparison.Ordinal))
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "BATTLE_SWITCHED_DURING_SETTLE", ErrorCode = "BATTLE_SWITCHED_DURING_SETTLE" };
            }
            if (!after.inBattle || after.battleEnded)
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "BATTLE_ENDED_BEFORE_CONFIRMATION", ErrorCode = "BATTLE_ENDED_BEFORE_CONFIRMATION" };
            }

            if (!BattleTerminalSettlement.SameEncounterLater(before, after) || !before.inBattle || before.battleEnded ||
                request == null || request.commandType != "use_fixed_ability" ||
                (!string.IsNullOrEmpty(request.expectedBattleId) && request.expectedBattleId != before.battleId))
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "FIXED_ABILITY_BINDING_CHANGED", ErrorCode = "EFFECT_INDETERMINATE" };
            string actorId = request.payload != null ? request.payload.actorId : null;
            ActorDto bActor = FindActor(before.allies, actorId);
            if (bActor == null || bActor.fixedAbility == null ||
                (string.IsNullOrEmpty(bActor.fixedAbility.skillKey) && string.IsNullOrEmpty(bActor.fixedAbility.name)))
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "FIXED_ABILITY_DATA_MISSING", ErrorCode = "EFFECT_INDETERMINATE" };

            // The lease matched the command and native skill before execution. Its button may
            // disappear or be rebound while the effect is resolving.
            if (boundSkillUsed)
                return new EffectObservation { Kind = EffectObservationKind.Confirmed,
                    EvidenceType = "FIXED_ABILITY_USED", Summary = "fixedAbility=" + actorId + " nativeWitness=BOUND_SKILL_USED" };

            ActorDto aActor = FindActor(after.allies, actorId);
            if (aActor == null || aActor.fixedAbility == null)
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "FIXED_ABILITY_DATA_MISSING",
                    ErrorCode = "EFFECT_INDETERMINATE"
                };
            }

            bool usedChanged = !bActor.fixedAbility.usedThisTurn && aActor.fixedAbility.usedThisTurn;
            bool cdChanged = aActor.fixedAbility.cooldown > bActor.fixedAbility.cooldown;
            // The native button can regenerate its per-instance key after use.
            bool sameAbility = before.turn.HasValue && before.turn == after.turn &&
                !string.IsNullOrEmpty(bActor.fixedAbility.name) && bActor.fixedAbility.name == aActor.fixedAbility.name;
            if (sameAbility && (usedChanged || cdChanged))
            {
                int bAp = before.mana != null ? before.mana.current : -1;
                int aAp = after.mana != null ? after.mana.current : -1;
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Confirmed,
                    EvidenceType = "FIXED_ABILITY_USED",
                    Summary = "fixedAbility=" + actorId + " ap=" + bAp + "->" + aAp
                        + " used=" + usedChanged + " cd=" + bActor.fixedAbility.cooldown + "->" + aActor.fixedAbility.cooldown
                };
            }

            bool hashChanged = !string.Equals(before.stateHash, after.stateHash, StringComparison.Ordinal);
            if (hashChanged)
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "FIXED_ABILITY_STATE_UNCHANGED_BUT_STATE_CHANGED",
                    ErrorCode = "EFFECT_INDETERMINATE",
                    Summary = "fixedAbility=" + actorId + " unchanged"
                };
            }

            return new EffectObservation { Kind = EffectObservationKind.NotObserved, Summary = "fixedAbility=" + actorId + " unchanged" };
        }

        internal static TriggerOutcome ValidateExchangeCardRequest(CommandPayload payload, DecisionSnapshotDto before)
        {
            if (before.state.turnActions == null || before.state.turnActions.discardCount <= 0)
                return TriggerOutcome.Reject(409, "EXCHANGE_COUNT_EXHAUSTED",
                    "No card exchanges remaining this turn (discardCount <= 0).", false, before);
            if (payload == null || !payload.cardInstanceId.HasValue)
                return TriggerOutcome.Reject(400, "MISSING_CARD_INSTANCE_ID",
                    "payload.cardInstanceId is required for exchange_card.", false, before);

            HandSwapCandidateDto swap = before.state.FindSwapCandidate(payload.cardInstanceId.Value);
            if (swap == null)
                return TriggerOutcome.Reject(409, "CARD_NOT_IN_HAND",
                    "Target cardInstanceId is not in current hand.", false, before);
            if (!swap.enabled)
                return TriggerOutcome.Reject(409, swap.blockedReason ?? "CARD_CANNOT_BE_EXCHANGED",
                    "Selected card cannot be exchanged right now.", false, before);
            return null;
        }

        private static bool IsNewExchangeModal(ModalSelectionDto before, ModalSelectionDto after, bool boundWindow)
        {
            return boundWindow && after != null && after.modalType == "SelectSkillList" &&
                !string.IsNullOrEmpty(after.modalSessionId) &&
                before == null;
        }

        // Keep native references on the main thread, scoped to one trigger. Public hand IDs
        // may change in either direction when masking changes, including on the target.
        private readonly ConditionalWeakTable<TriggerOutcome, Func<ExchangeChange>> exchangeHands =
            new ConditionalWeakTable<TriggerOutcome, Func<ExchangeChange>>();

        internal struct ExchangeChange
        {
            internal bool removed, replacement;
        }

        internal void BindExchangeHand(TriggerOutcome trigger, BattleSystem battle, Skill target)
        {
            var team = battle.AllyTeam;
            var generation = registry.Generation;
            var prior = new HashSet<Skill>(team.Skills, BattleEntityRegistry.ReferenceEqualityComparer<Skill>.Instance);
            exchangeHands.Add(trigger, () => ReferenceEquals(battle, BattleSystem.instance) &&
                generation == registry.Generation && ReferenceEquals(team, battle.AllyTeam)
                ? ReadExchangeHand(prior, target, team.Skills) : default(ExchangeChange));
        }

        private static ExchangeChange ReadExchangeHand(HashSet<Skill> prior, Skill target, List<Skill> current)
        {
            if (current == null || target == null || !prior.Contains(target)) return default(ExchangeChange);
            bool replacement = false;
            foreach (var skill in current)
            {
                if (skill == null || ReferenceEquals(skill, target)) return default(ExchangeChange);
                if (!prior.Contains(skill)) replacement = true;
            }
            return new ExchangeChange { removed = true, replacement = replacement };
        }

        internal static EffectObservation CheckExchangeCardObserved(
            CommandRequest request,
            GameStateSnapshot before,
            GameStateSnapshot after,
            ExchangeChange change,
            bool cantDrawWitnessed = false,
            bool oracleModalWitnessed = false, bool requireReplacement = false)
        {
            if (before == null || after == null || before.hand == null || after.hand == null ||
                before.turnActions == null || after.turnActions == null)
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "SNAPSHOT_MISSING", ErrorCode = "EFFECT_INDETERMINATE" };
            }
            int cardId = request != null && request.payload != null ? request.payload.cardInstanceId.GetValueOrDefault() : 0;
            if (!before.inBattle || before.battleEnded || !after.inBattle || after.battleEnded ||
                !BattleTerminalSettlement.SameEncounterLater(before, after) || before.turn != after.turn ||
                cardId <= 0 || !before.hand.Exists(card => card != null && card.instanceId == cardId))
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "EXCHANGE_BASELINE_MISMATCH", ErrorCode = "EFFECT_INDETERMINATE" };
            }

            int beforeDisc = before.turnActions.discardCount;
            int afterDisc = after.turnActions.discardCount;
            HandSwapCandidateDto swap = before.FindSwapCandidate(cardId);
            bool skipsReplacement = swap != null && swap.skipsReplacement;
            bool? publicDiscardOnly = swap != null ? swap.discardOnly : null;
            bool drawVerified = change.replacement || oracleModalWitnessed ||
                !requireReplacement && (skipsReplacement || cantDrawWitnessed);
            if (change.removed && beforeDisc > 0 && afterDisc == beforeDisc - 1 && drawVerified)
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Confirmed,
                    EvidenceType = oracleModalWitnessed ? "EXCHANGE_CARD_ORACLE_CHOICE" : "EXCHANGE_CARD_VERIFIED",
                    Summary = "exchange cardId=" + cardId + " discard=" + beforeDisc + "->" + afterDisc +
                        (publicDiscardOnly.HasValue ? " discardOnly=" + publicDiscardOnly.Value : "") +
                        " replacementObserved=" + change.replacement
                };
            }
            if (change.removed || beforeDisc != afterDisc || !string.Equals(before.stateHash, after.stateHash, StringComparison.Ordinal))
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "EXCHANGE_STATE_DRIFT", ErrorCode = "EFFECT_INDETERMINATE" };
            }
            return new EffectObservation { Kind = EffectObservationKind.NotObserved, Summary = "exchange unchanged" };
        }
    }
}
