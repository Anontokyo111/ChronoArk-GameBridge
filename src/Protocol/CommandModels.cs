using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace ChronoArkGameBridge
{
    internal static class BridgeProtocol
    {
        internal const int SchemaVersion = 1;
        internal const int ProtocolVersion = 1;
        internal const string ModVersion = "1.4.2";
        internal const int DefaultHttpPort = 18765;
        internal const int MaxPortFallbackAttempts = 10;
        internal const int MaxRequestBodyBytes = 16384;
        internal const int MaxCommandIdLength = 256; // UTF-16 code units

        internal static bool IsValidNewCommandId(string commandId)
        {
            if (string.IsNullOrEmpty(commandId) || commandId.Length > MaxCommandIdLength) return false;
            foreach (char c in commandId)
                if (char.IsControl(c)) return false;
            return true;
        }

        /// <summary>
        /// HF5-03: Deterministic semantic request fingerprint binding commandType, state guards,
        /// and full payload semantics so the same commandId can never reuse a different command's result.
        /// </summary>
        internal static string ComputeRequestFingerprint(CommandRequest request)
        {
            if (request == null) return string.Empty;
            var p = request.payload;
            var sb = new StringBuilder(256);
            sb.Append("v1|t=").Append(request.commandType ?? string.Empty);
            sb.Append("|b=").Append(request.expectedBattleId ?? string.Empty);
            sb.Append("|s=").Append(request.expectedSequence.HasValue ? request.expectedSequence.Value.ToString() : string.Empty);
            sb.Append("|h=").Append(request.expectedStateHash ?? string.Empty);
            if (p != null)
            {
                sb.Append("|ci=").Append(p.cardInstanceId.HasValue ? p.cardInstanceId.Value.ToString() : string.Empty);
                if (p.targetCardInstanceId.HasValue) sb.Append("|tc=").Append(p.targetCardInstanceId.Value);
                sb.Append("|ta=").Append(p.targetActorId ?? string.Empty);
                sb.Append("|ms=").Append(p.modalSessionId ?? string.Empty);
                sb.Append("|mr=").Append(p.modalRevision.HasValue ? p.modalRevision.Value.ToString() : string.Empty);
                sb.Append("|mo=").Append(p.modalOptionId ?? string.Empty);
                sb.Append("|mi=").Append(p.modalOptionIndex.HasValue ? p.modalOptionIndex.Value.ToString() : string.Empty);
                sb.Append("|mc=").Append(p.modalCancel.HasValue ? (p.modalCancel.Value ? "1" : "0") : string.Empty);
                sb.Append("|ac=").Append(p.actorId ?? string.Empty);
                sb.Append("|x=").Append(p.x.HasValue ? p.x.Value.ToString() : string.Empty);
                sb.Append("|y=").Append(p.y.HasValue ? p.y.Value.ToString() : string.Empty);
                sb.Append("|oi=").Append(p.optionIndex.HasValue ? p.optionIndex.Value.ToString() : string.Empty);
                if (p.itemSource != null) sb.Append("|is=").Append(p.itemSource.Length).Append(':').Append(p.itemSource);
                sb.Append("|ii=").Append(p.itemIndex.HasValue ? p.itemIndex.Value.ToString() : string.Empty);
                sb.Append("|ch=").Append(p.charIndex.HasValue ? p.charIndex.Value.ToString() : string.Empty);
                sb.Append("|sl=").Append(p.slotIndex.HasValue ? p.slotIndex.Value.ToString() : string.Empty);
                sb.Append("|eq=").Append(p.equipSlot.HasValue ? p.equipSlot.Value.ToString() : string.Empty);
                sb.Append("|ck=").Append(p.characterKey ?? string.Empty);
                sb.Append("|md=").Append(p.mode ?? string.Empty);
                sb.Append("|dir=").Append(p.direction ?? string.Empty);
                sb.Append("|dx=").Append(p.dx.HasValue ? p.dx.Value.ToString("R") : string.Empty);
                sb.Append("|dy=").Append(p.dy.HasValue ? p.dy.Value.ToString("R") : string.Empty);
                sb.Append("|dur=").Append(p.durationMs.HasValue ? p.durationMs.Value.ToString() : string.Empty);
                sb.Append("|stc=").Append(p.stopOnTileChange.HasValue ? (p.stopOnTileChange.Value ? "1" : "0") : string.Empty);
                sb.Append("|or=").Append(p.operatorReason ?? string.Empty);
                if (p.itemKey != null) sb.Append("|ik=").Append(p.itemKey.Length).Append(':').Append(p.itemKey);
                if (p.optionLabel != null) sb.Append("|ol=").Append(p.optionLabel.Length).Append(':').Append(p.optionLabel);
                if (p.difficulty != null) sb.Append("|df=").Append(p.difficulty.Length).Append(':').Append(p.difficulty);
                if (p.drawOperationId != null || p.drawCandidateSetId != null
                    || p.drawCandidateId != null || p.drawVersion != null)
                {
                    foreach (string field in new[] { p.drawOperationId, p.drawCandidateSetId, p.drawCandidateId, p.drawVersion })
                        sb.Append("|draw=").Append(field == null ? "-1:" : field.Length + ":" + field);
                }
            }
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                var hex = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    hex.Append(hash[i].ToString("x2"));
                }
                return hex.ToString();
            }
        }
    }

    internal static class CommandStatus
    {
        internal const string Received = "RECEIVED";
        internal const string Validating = "VALIDATING";
        internal const string Queued = "QUEUED";
        internal const string Executing = "EXECUTING";
        internal const string Succeeded = "SUCCEEDED";
        internal const string SucceededAwaitingModalChoice = "SUCCEEDED_AWAITING_MODAL_CHOICE";
        internal const string Rejected = "REJECTED";
        internal const string Failed = "FAILED";
        internal const string OutcomeUnknown = "OUTCOME_UNKNOWN";

        internal static bool IsTerminal(string status)
        {
            return status == Succeeded
                || status == SucceededAwaitingModalChoice
                || status == Rejected
                || status == Failed
                || status == OutcomeUnknown;
        }
    }

    internal static class ExecutionStage
    {
        internal const string NotStarted = "NOT_STARTED";
        internal const string Validating = "VALIDATING";
        internal const string SideEffectPossible = "SIDE_EFFECT_POSSIBLE";
        internal const string Triggered = "TRIGGERED";
        internal const string Settling = "SETTLING";
        internal const string Completed = "COMPLETED";
    }

    // Server-owned context. Never accept this from JSON or include it in idempotency.
    internal sealed class ControlAdmission
    {
        internal readonly long Generation;
        internal readonly bool Held;

        internal ControlAdmission(long generation, bool held)
        {
            Generation = generation;
            Held = held;
        }
    }

    internal sealed class CommandRequest
    {
        [NonSerialized] internal ControlAdmission Admission;
        [NonSerialized] internal Func<bool> CheckGrant;
        public int? protocolVersion { get; set; }
        // Route unusable IDs through the existing HTTP 400 missing-ID rejection before
        // registration. Never truncate or trim an ID into another command's key.
        private string acceptedCommandId;
        public string commandId
        {
            get { return acceptedCommandId; }
            set { acceptedCommandId = BridgeProtocol.IsValidNewCommandId(value) ? value : null; }
        }
        public string commandType { get; set; }
        public string expectedBattleId { get; set; }
        public long? expectedSequence { get; set; }
        public string expectedStateHash { get; set; }
        public int? timeoutMs { get; set; }
        public long? createdAt { get; set; }
        public CommandPayload payload { get; set; }
    }

    internal sealed class CommandPayload
    {
        public int? cardInstanceId { get; set; }
        public int? targetCardInstanceId { get; set; }
        public string targetActorId { get; set; }
        public string modalSessionId { get; set; }
        public int? modalRevision { get; set; }
        public string modalOptionId { get; set; }
        public int? modalOptionIndex { get; set; }
        public bool? modalCancel { get; set; }
        public string drawOperationId { get; set; }
        public string drawCandidateSetId { get; set; }
        public string drawCandidateId { get; set; }
        public string drawVersion { get; set; }
        public string actorId { get; set; }

        // Non-combat & combat-edge payload fields (v1.3.0-rc1)
        public int? x { get; set; }
        public int? y { get; set; }
        public int? optionIndex { get; set; }
        public int? itemIndex { get; set; }
        public string itemKey { get; set; }
        public string optionLabel { get; set; }
        public string itemSource { get; set; }
        public int? charIndex { get; set; }
        public int? slotIndex { get; set; }
        public int? equipSlot { get; set; }
        public string characterKey { get; set; }
        public string difficulty { get; set; }
        public string mode { get; set; }

        // Directional movement parameters (overworld_move_direction)
        public string direction { get; set; }
        public float? dx { get; set; }
        public float? dy { get; set; }
        public int? durationMs { get; set; }
        public bool? stopOnTileChange { get; set; }
        public string operatorReason { get; set; }
    }

    internal sealed class ActionReadinessDto
    {
        public bool ready;
        public string reason;
        public string modalType;
        public bool inBattle;
        public bool battleEnded;
        public bool? actionWindow;
        public bool? delayWait;
        public bool targetSelecting;
        public bool paused;
        public bool blockingUiOpen;
        public bool selectSkillModalOpen;
        public string modalState = "UNKNOWN"; // FIX-03: OPEN | CLOSED | UNKNOWN
        public int pendingDelayCount;
        public int stableMs;
        public int stableFrames;

        internal ActionReadinessDto Clone()
        {
            return new ActionReadinessDto
            {
                ready = ready,
                reason = reason,
                modalType = modalType,
                inBattle = inBattle,
                battleEnded = battleEnded,
                actionWindow = actionWindow,
                delayWait = delayWait,
                targetSelecting = targetSelecting,
                paused = paused,
                blockingUiOpen = blockingUiOpen,
                selectSkillModalOpen = selectSkillModalOpen,
                modalState = modalState,
                pendingDelayCount = pendingDelayCount,
                stableMs = stableMs,
                stableFrames = stableFrames
            };
        }
    }

    internal sealed class AvailableCardActionDto
    {
        public int cardInstanceId;
        public int handIndex;
        public string key;
        public string name;
        public string owner;
        public int? displayedCost;
        public bool masked;
        public bool valid;
        public bool feasible;
        public string blockedReason;
        public bool supported;
        public string unsupportedReason;
        public string targetTypeKey;
        public string targetMode;
        public bool requiresTarget;
        public List<string> validTargetIds = new List<string>();
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<int> candidateCardInstanceIds;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<string> directDamageImmuneTargetIds;

        internal AvailableCardActionDto Clone()
        {
            return new AvailableCardActionDto
            {
                cardInstanceId = cardInstanceId,
                handIndex = handIndex,
                key = key,
                name = name,
                owner = owner,
                displayedCost = displayedCost,
                masked = masked,
                valid = valid,
                feasible = feasible,
                blockedReason = blockedReason,
                supported = supported,
                unsupportedReason = unsupportedReason,
                targetTypeKey = targetTypeKey,
                targetMode = targetMode,
                requiresTarget = requiresTarget,
                validTargetIds = validTargetIds != null ? new List<string>(validTargetIds) : null,
                candidateCardInstanceIds = candidateCardInstanceIds == null ? null : new List<int>(candidateCardInstanceIds),
                directDamageImmuneTargetIds = directDamageImmuneTargetIds != null ? new List<string>(directDamageImmuneTargetIds) : null
            };
        }
    }

    internal sealed class AvailableFixedAbilityDto
    {
        public string actorId;
        public string actorName;
        public string skillKey;
        public string name;
        public int? cost;
        public int cooldown;
        public bool valid;
        public bool feasible;
        public string blockedReason;
        public bool supported;
        public string targetTypeKey;
        public string targetMode;
        public bool requiresTarget;
        public List<string> validTargetIds = new List<string>();
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<string> directDamageImmuneTargetIds;

        internal AvailableFixedAbilityDto Clone()
        {
            return new AvailableFixedAbilityDto
            {
                actorId = actorId,
                actorName = actorName,
                skillKey = skillKey,
                name = name,
                cost = cost,
                cooldown = cooldown,
                valid = valid,
                feasible = feasible,
                blockedReason = blockedReason,
                supported = supported,
                targetTypeKey = targetTypeKey,
                targetMode = targetMode,
                requiresTarget = requiresTarget,
                validTargetIds = validTargetIds != null ? new List<string>(validTargetIds) : null,
                directDamageImmuneTargetIds = directDamageImmuneTargetIds != null ? new List<string>(directDamageImmuneTargetIds) : null
            };
        }
    }

    internal sealed class EnforceTargetDto
    {
        public string ownerKey;
        public string skillKey;
        public int skillIndex;
    }

    internal sealed class ModalOptionDto
    {
        public string optionId;
        public int optionIndex;
        public string key;
        public string name;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string description;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? battleOnly;
        public string owner;
        public string bookLearnerKey;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public EnforceTargetDto enforcementTarget;
        // Transient bindings for a world selector captured and dispatched on the same Unity thread.
        [Newtonsoft.Json.JsonIgnore] internal string worldSkillDefinitionKey;
        [Newtonsoft.Json.JsonIgnore] internal Skill worldSkill;
        [Newtonsoft.Json.JsonIgnore] internal Character worldLearner;
        public int? cost;
        public bool interactable;

        [Newtonsoft.Json.JsonIgnore]
        internal string WorldSkillDefinitionKey
        {
            get { return string.IsNullOrEmpty(worldSkillDefinitionKey) ? key : worldSkillDefinitionKey; }
        }

        internal ModalOptionDto Clone()
        {
            return new ModalOptionDto
            {
                optionId = optionId,
                optionIndex = optionIndex,
                key = key,
                name = name,
                owner = owner,
                description = description,
                battleOnly = battleOnly,
                bookLearnerKey = bookLearnerKey,
                worldSkillDefinitionKey = worldSkillDefinitionKey,
                enforcementTarget = enforcementTarget != null ? new EnforceTargetDto
                {
                    ownerKey = enforcementTarget.ownerKey,
                    skillKey = enforcementTarget.skillKey,
                    skillIndex = enforcementTarget.skillIndex
                } : null,
                cost = cost,
                interactable = interactable
            };
        }
    }

    internal sealed class ModalSelectionDto
    {
        public string modalSessionId;
        public int modalRevision;
        public string modalType;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string prompt;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public EnforceStateDto enforcement;
        public bool canCancel;
        public bool optionsComplete = true;
        public int rawOptionCount;
        public int unreadableOptionCount;
        public List<ModalOptionDto> options = new List<ModalOptionDto>();

        internal ModalSelectionDto Clone()
        {
            var copy = new ModalSelectionDto
            {
                modalSessionId = modalSessionId,
                modalRevision = modalRevision,
                modalType = modalType,
                prompt = prompt,
                canCancel = canCancel,
                optionsComplete = optionsComplete,
                rawOptionCount = rawOptionCount,
                unreadableOptionCount = unreadableOptionCount,
                options = options != null ? new List<ModalOptionDto>(options.Count) : null
            };
            if (options != null)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    copy.options.Add(options[i] != null ? options[i].Clone() : null);
                }
            }
            return copy;
        }
    }

    internal sealed class AvailableBattleItemDto
    {
        public string itemSource;
        public int itemIndex;
        public int instanceId;
        public string key;
        public string name;
        public string description;
        public bool identified;
        public string kind;
        public string targetMode;
        public List<string> candidateTargetActorIds = new List<string>();
        public List<int> candidateCardInstanceIds = new List<int>();
        public bool valid;
        public bool feasible;
        public string blockedReason;

        internal AvailableBattleItemDto Clone()
        {
            var copy = (AvailableBattleItemDto)MemberwiseClone();
            copy.candidateTargetActorIds = new List<string>(candidateTargetActorIds);
            copy.candidateCardInstanceIds = new List<int>(candidateCardInstanceIds);
            return copy;
        }
    }

    internal sealed class AvailableActionsDto
    {
        public int schemaVersion = BridgeProtocol.SchemaVersion;
        public string battleId;
        public long sequence;
        public string stateHash;
        public bool ready;
        public string readinessReason;
        public bool canEndTurn;
        public string endTurnBlockedReason;
        public bool canWait;
        public string waitBlockedReason;
        public List<AvailableCardActionDto> cards = new List<AvailableCardActionDto>();
        public List<AvailableFixedAbilityDto> fixedAbilities = new List<AvailableFixedAbilityDto>();
        public List<AvailableBattleItemDto> battleItems = new List<AvailableBattleItemDto>();
        public List<HandSwapCandidateDto> swaps = new List<HandSwapCandidateDto>();
        public List<ModalOptionDto> modalActions = new List<ModalOptionDto>();

        internal AvailableActionsDto Clone()
        {
            var copy = new AvailableActionsDto
            {
                schemaVersion = schemaVersion,
                battleId = battleId,
                sequence = sequence,
                stateHash = stateHash,
                ready = ready,
                readinessReason = readinessReason,
                canEndTurn = canEndTurn,
                endTurnBlockedReason = endTurnBlockedReason,
                canWait = canWait,
                waitBlockedReason = waitBlockedReason,
                cards = cards != null ? new List<AvailableCardActionDto>(cards.Count) : null,
                fixedAbilities = fixedAbilities != null ? new List<AvailableFixedAbilityDto>(fixedAbilities.Count) : null,
                battleItems = battleItems != null ? battleItems.ConvertAll(item => item.Clone()) : null,
                swaps = swaps != null ? swaps.ConvertAll(swap => swap.Clone()) : null,
                modalActions = modalActions != null ? new List<ModalOptionDto>(modalActions.Count) : null
            };
            if (cards != null)
            {
                for (int i = 0; i < cards.Count; i++)
                {
                    copy.cards.Add(cards[i] != null ? cards[i].Clone() : null);
                }
            }
            if (fixedAbilities != null)
            {
                for (int i = 0; i < fixedAbilities.Count; i++)
                {
                    copy.fixedAbilities.Add(fixedAbilities[i] != null ? fixedAbilities[i].Clone() : null);
                }
            }
            if (modalActions != null)
            {
                for (int i = 0; i < modalActions.Count; i++)
                {
                    copy.modalActions.Add(modalActions[i] != null ? modalActions[i].Clone() : null);
                }
            }
            return copy;
        }
    }

    internal sealed class DecisionSnapshotDto
    {
        public int schemaVersion = BridgeProtocol.SchemaVersion;
        public int protocolVersion = BridgeProtocol.ProtocolVersion;
        public GameStateSnapshot state;
        public ActionReadinessDto actionReadiness;
        public AvailableActionsDto availableActions;
        public ModalSelectionDto modalSelection;

        internal DecisionSnapshotDto Clone()
        {
            return new DecisionSnapshotDto
            {
                schemaVersion = schemaVersion,
                protocolVersion = protocolVersion,
                state = state != null ? state.Clone() : null,
                actionReadiness = actionReadiness != null ? actionReadiness.Clone() : null,
                availableActions = availableActions != null ? availableActions.Clone() : null,
                modalSelection = modalSelection != null ? modalSelection.Clone() : null
            };
        }
    }

    internal sealed class BattleTerminalObserverHealth
    {
        public bool ready;
        public string mode;
        public string error;
    }

    internal sealed class HealthDto
    {
        internal static string CanonicalSlotName(ActiveSaveSlotDto active)
        {
            return active != null && active.index >= 0 && active.slotName == "Save" + (active.index + 1L)
                ? active.slotName : null;
        }

        public string activeSaveSlot;
        public bool requiresPlayerGrant;
#if DEV_QA_AUTO_GRANT
        public readonly bool devQaBuild = true;
#else
        public readonly bool devQaBuild = false;
#endif
        public string writeSlot;
        public string grantId;
        public bool ok = true;
        public string modVersion = BridgeProtocol.ModVersion;
        public int schemaVersion = BridgeProtocol.SchemaVersion;
        public int protocolVersion = BridgeProtocol.ProtocolVersion;
        public string gameBuild;
        public string sessionId;
        public int httpPort;
        public string status;
        public bool inBattle;
        public string battleId;
        public long sequence;
        public BattleTerminalObserverHealth battleTerminalObserver;
        public string stateHash;
        public bool actionInFlight;
        public bool humanControl;
        public string activeCommandId;
        public bool equipWriteBlocked;
        public string equipReconciliationReason;
        public bool upgradeWriteBlocked;
        public string upgradePendingPhase;
        public bool drawWriteBlocked;
        public bool drawRecoveryRequired;
    }

    internal sealed class PartyMpStateDto
    {
        public int soulstones;
        public int upgradeCount;
        public int effectiveAp;

        internal PartyMpStateDto Clone() { return (PartyMpStateDto)MemberwiseClone(); }
    }

    internal sealed class PartyMpEvidenceDto
    {
        public string targetScope = "current_run_party";
        public string evidenceSource = "same_dispatch_native";
        public int expectedCost;
        public PartyMpStateDto before;
        public PartyMpStateDto after;
        public string outcome;
        public string reason;

        internal PartyMpEvidenceDto Clone()
        {
            var clone = (PartyMpEvidenceDto)MemberwiseClone();
            clone.before = before != null ? before.Clone() : null;
            clone.after = after != null ? after.Clone() : null;
            return clone;
        }
    }

    internal sealed class WorldHandoffDto
    {
        public string sourceToken;
        public string destinationToken;
        public string destinationKind;
        public int stableFrames;
        public bool saveBindingMatched;
        public bool conservationComplete;
        public int unexpectedDeltaCount;
        internal WorldHandoffDto Clone() { return (WorldHandoffDto)MemberwiseClone(); }
    }

    internal sealed class BattleTerminalDto
    {
        public string commandId;
        public string requestFingerprint;
        public string sessionId;
        public string sourceBattleId;
        public int sourceTurn;
        public string actionEvidenceType;
        public int nativeEndType;
        public string outcome;
        public long triggerSeq;
        public long terminalSeq;
        internal BattleTerminalDto Clone() { return (BattleTerminalDto)MemberwiseClone(); }
    }

    internal sealed class GiftClaimDto
    {
        public string modalSessionId;
        public int expectedCount;
        public long creditedCount;
        public bool exactDeltaMatched;
        public bool windowClosed;
        internal GiftClaimDto Clone() { return (GiftClaimDto)MemberwiseClone(); }
    }

    internal sealed class CommandVerificationDto
    {
        public bool accepted;
        public bool executed;
        public bool effectObserved;
        public string evidenceType;
        public string beforeStateHash;
        public string afterStateHash;
        public long beforeSequence;
        public long afterSequence;
        public string diffSummary;
        public string lifecyclePhase;
        public bool compensationAttempted;
        public bool compensationVerified;
        public string compensationError;
        public string riskTier;
        public List<string> provenFacts;
        public List<string> openQuestions;
        public string retryPolicy;
        public WorldHandoffDto handoff;
        public BattleTerminalDto battleTerminal;
        public GiftClaimDto giftClaim;
        public PartyMpEvidenceDto partyMp;
        public DrawEvidenceDto draw;

        internal CommandVerificationDto Clone()
        {
            return new CommandVerificationDto
            {
                accepted = accepted,
                executed = executed,
                effectObserved = effectObserved,
                evidenceType = evidenceType,
                beforeStateHash = beforeStateHash,
                afterStateHash = afterStateHash,
                beforeSequence = beforeSequence,
                afterSequence = afterSequence,
                diffSummary = diffSummary,
                lifecyclePhase = lifecyclePhase,
                compensationAttempted = compensationAttempted,
                compensationVerified = compensationVerified,
                compensationError = compensationError,
                riskTier = riskTier,
                provenFacts = provenFacts != null ? new List<string>(provenFacts) : null,
                openQuestions = openQuestions != null ? new List<string>(openQuestions) : null,
                retryPolicy = retryPolicy,
                handoff = handoff == null ? null : handoff.Clone(),
                battleTerminal = battleTerminal == null ? null : battleTerminal.Clone(),
                giftClaim = giftClaim == null ? null : giftClaim.Clone(),
                partyMp = partyMp != null ? partyMp.Clone() : null,
                draw = draw != null ? draw.Clone() : null
            };
        }
    }

    internal sealed class CommandResultDto
    {
        public int protocolVersion = BridgeProtocol.ProtocolVersion;
        public string commandId;
        public string commandType;
        public string requestFingerprint;
        public string status;
        public bool ok;
        public bool duplicate;
        public string errorCode;
        public string errorType;
        public string errorMessage;
        public string executionStage;
        public long? lastObservedSequence;
        public string modalType;
        public string message;
        public bool retryable;
        public bool retryRequiresNewCommandId;
        public long receivedAt;
        public long completedAt;
        public CommandVerificationDto verification;
        public DecisionSnapshotDto snapshot;
        public WorldSnapshotDto worldSnapshot;

        internal CommandResultDto Clone(bool? overrideDuplicate = null)
        {
            return new CommandResultDto
            {
                protocolVersion = protocolVersion,
                commandId = commandId,
                commandType = commandType,
                requestFingerprint = requestFingerprint,
                status = status,
                ok = ok,
                duplicate = overrideDuplicate.HasValue ? overrideDuplicate.Value : duplicate,
                errorCode = errorCode,
                errorType = errorType,
                errorMessage = errorMessage,
                executionStage = executionStage,
                lastObservedSequence = lastObservedSequence,
                modalType = modalType,
                message = message,
                retryable = retryable,
                retryRequiresNewCommandId = retryRequiresNewCommandId,
                receivedAt = receivedAt,
                completedAt = completedAt,
                verification = verification != null ? verification.Clone() : null,
                snapshot = snapshot != null ? snapshot.Clone() : null,
                worldSnapshot = worldSnapshot != null ? worldSnapshot.CloneForHistory() : null
            };
        }
    }

    internal sealed class ErrorResponseDto
    {
        public bool ok = false;
        public int protocolVersion = BridgeProtocol.ProtocolVersion;
        public string errorCode;
        public string message;
        public bool retryable;
    }
}
