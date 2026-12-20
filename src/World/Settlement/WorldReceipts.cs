using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        private static bool HasVerifiedActionEvidence(string command, WorldTriggerResult trigger)
        {
            var evidence = trigger.verificationOverride;
            return trigger.actionEvidenceVerified && evidence != null && WorldEvidencePolicy.Accepts(
                command, evidence.effectObserved, evidence.evidenceType, evidence.lifecyclePhase);
        }

        private static CommandResultDto BuildVerifiedWorldResult(CommandRequest request, long receivedAt,
            WorldTriggerResult trig, WorldSnapshotDto latest)
        {
            WorldSnapshotDto before = trig.beforeSnapshot;
            string verifiedDiff = (before != null ? before.sceneMode : "null") + "->" + (latest != null ? latest.sceneMode : "null");
            if (!string.IsNullOrEmpty(trig.detail))
            {
                verifiedDiff = verifiedDiff + " (" + trig.detail + ")";
            }
            CommandVerificationDto verifiedVerif = trig.verificationOverride.Clone();
            verifiedVerif.accepted = true;
            verifiedVerif.executed = true;
            verifiedVerif.effectObserved = true;
            verifiedVerif.beforeStateHash = before != null ? before.stateHash : null;
            verifiedVerif.afterStateHash = latest != null ? latest.stateHash : null;
            verifiedVerif.beforeSequence = before != null ? before.sequence : 0;
            verifiedVerif.afterSequence = latest != null ? latest.sequence : 0;
            verifiedVerif.diffSummary = verifiedDiff;

            return BuildWorldResult(
                request,
                verifiedVerif.draw != null && verifiedVerif.draw.stage == "SELECTION_PENDING"
                    ? CommandStatus.SucceededAwaitingModalChoice : CommandStatus.Succeeded,
                true,
                null,
                (verifiedVerif.draw != null ? "World command verified (" : "World command succeeded (") + verifiedVerif.evidenceType + "): " + verifiedDiff,
                ExecutionStage.Completed,
                receivedAt,
                latest,
                verifiedVerif,
                verifiedDiff);
        }

        private static CommandResultDto BuildCustomWorldResult(CommandRequest request, long receivedAt,
            WorldTriggerResult trig, WorldSnapshotDto latest, CustomSettleDecision finalDecision, out int httpStatusCode)
        {
            WorldSnapshotDto before = trig.beforeSnapshot;
            // Enforce the contract defensively: custom evaluators cannot claim ok without explicit evidence.
            if (finalDecision.ok && !WorldEvidencePolicy.Accepts(request.commandType,
                finalDecision.effectObserved, finalDecision.evidenceType, finalDecision.lifecyclePhase))
            {
                finalDecision = CustomSettleDecision.Unknown(
                    500,
                    "ACTION_EVIDENCE_UNVERIFIED",
                    "Custom settlement lacks valid action-specific evidence or lifecycle phase.",
                    "ACTION_EVIDENCE_UNVERIFIED",
                    finalDecision.detail);
            }

            string customDiff = (before != null ? before.sceneMode : "null") + "->" + (latest != null ? latest.sceneMode : "null");
            string detailText = !string.IsNullOrEmpty(finalDecision.detail) ? finalDecision.detail : trig.detail;
            if (!string.IsNullOrEmpty(detailText))
            {
                customDiff = customDiff + " (" + detailText + ")";
            }

            CommandVerificationDto customVerif = trig.verificationOverride != null ? trig.verificationOverride.Clone() : new CommandVerificationDto();
            customVerif.accepted = true;
            customVerif.executed = true;
            customVerif.effectObserved = finalDecision.effectObserved;
            customVerif.evidenceType = !string.IsNullOrEmpty(finalDecision.evidenceType)
                ? finalDecision.evidenceType
                : (finalDecision.ok ? "CUSTOM_VERIFIED" : "NONE_UNVERIFIED");
            customVerif.beforeStateHash = before != null ? before.stateHash : null;
            customVerif.afterStateHash = latest != null ? latest.stateHash : null;
            customVerif.beforeSequence = before != null ? before.sequence : 0;
            customVerif.afterSequence = latest != null ? latest.sequence : 0;
            customVerif.diffSummary = customDiff;
            customVerif.giftClaim = finalDecision.giftClaim;
            customVerif.handoff = finalDecision.handoff;
            if (finalDecision.openQuestions != null) customVerif.openQuestions = new List<string>(finalDecision.openQuestions);
            if (finalDecision.drawEvidence != null) customVerif.draw = finalDecision.drawEvidence.Clone();
            if (!string.IsNullOrEmpty(finalDecision.riskTier)) customVerif.riskTier = finalDecision.riskTier;
            if (finalDecision.provenFacts != null && finalDecision.provenFacts.Count > 0)
                customVerif.provenFacts = new List<string>(finalDecision.provenFacts);
            if (!string.IsNullOrEmpty(finalDecision.retryPolicy)) customVerif.retryPolicy = finalDecision.retryPolicy;
            if (!string.IsNullOrEmpty(finalDecision.lifecyclePhase))
            {
                customVerif.lifecyclePhase = finalDecision.lifecyclePhase;
            }

            httpStatusCode = finalDecision.httpStatusCode;
            CommandResultDto customResult = BuildWorldResult(
                request,
                finalDecision.status,
                finalDecision.ok,
                finalDecision.errorCode,
                finalDecision.message ?? customDiff,
                finalDecision.status == CommandStatus.OutcomeUnknown ? ExecutionStage.SideEffectPossible : ExecutionStage.Completed,
                receivedAt,
                latest,
                customVerif,
                customDiff);
            customResult.modalType = finalDecision.modalType;
            return customResult;
        }

        /// <summary>
        /// Unified lightweight transition verifier (generalizing VerifyStartup) so reversible UI / navigation
        /// actions and direct UI choices get honest, factored-receipt verification without bespoke INative* bloat.
        /// </summary>
        internal static WorldTriggerResult VerifyTransition(
            WorldSnapshotDto before,
            string detail,
            string evidence,
            string timeoutErrorCode,
            string riskTier,
            string timeoutRetryPolicy,
            Func<WorldSnapshotDto, bool> complete,
            List<string> provenFacts = null,
            List<string> timeoutOpenQuestions = null,
            List<string> invokedFactsOnTimeout = null)
        {
            return WorldTriggerResult.PendingEvaluation(before, detail, (latest, timedOut) =>
            {
                if (latest != null && WorldStateReader.IsValidStateHash(latest.stateHash) && complete(latest))
                {
                    var okDec = CustomSettleDecision.Succeeded(CommandStatus.Succeeded, evidence,
                        "Verified " + detail + " -> " + latest.sceneMode + ".", detail, null, evidence);
                    okDec.riskTier = riskTier;
                    okDec.provenFacts = provenFacts != null ? new List<string>(provenFacts) : new List<string> { evidence };
                    okDec.retryPolicy = riskTier == "IRREVERSIBLE"
                        ? "DO_NOT_RETRY_SAME_INTENT" : timeoutRetryPolicy;
                    return okDec;
                }
                if (timedOut)
                {
                    var unkDec = CustomSettleDecision.Unknown(500, timeoutErrorCode,
                        "Could not verify " + detail + " after the native call.", timeoutErrorCode, detail);
                    unkDec.riskTier = riskTier;
                    if (invokedFactsOnTimeout != null && invokedFactsOnTimeout.Count > 0)
                        unkDec.provenFacts = new List<string>(invokedFactsOnTimeout);
                    unkDec.openQuestions = timeoutOpenQuestions != null
                        ? new List<string>(timeoutOpenQuestions)
                        : new List<string> { "expected_transition_not_observed:" + evidence };
                    unkDec.retryPolicy = timeoutRetryPolicy;
                    return unkDec;
                }
                return CustomSettleDecision.Continue();
            });
        }

        // ==================== Helpers ====================

        private static CommandResultDto BuildWorldResult(
            CommandRequest request,
            string status,
            bool ok,
            string errorCode,
            string message,
            string stage,
            long receivedAt,
            WorldSnapshotDto worldSnap,
            CommandVerificationDto verification,
            string detail)
        {
            // Direct and frame validation can both observe a takeover after capturing
            // the world. Only a rejection before the first write proves non-execution.
            if (status == CommandStatus.Rejected && stage == ExecutionStage.Validating && errorCode == "HUMAN_CONTROL")
            {
                stage = ExecutionStage.NotStarted;
                worldSnap = null;
                verification = null;
            }
            return new CommandResultDto
            {
                protocolVersion = BridgeProtocol.ProtocolVersion,
                commandId = request.commandId,
                commandType = request.commandType,
                requestFingerprint = BridgeProtocol.ComputeRequestFingerprint(request),
                status = status,
                ok = ok,
                errorCode = errorCode,
                executionStage = stage,
                lastObservedSequence = worldSnap != null ? (long?)worldSnap.sequence : null,
                message = message,
                retryable = false,
                retryRequiresNewCommandId = false,
                receivedAt = receivedAt,
                completedAt = (DateTime.UtcNow.Ticks - UnixEpochTicks) / 10000L,
                verification = verification,
                worldSnapshot = worldSnap
            };
        }

        internal sealed class CustomSettleDecision
        {
            internal bool done;
            internal bool ok;
            internal int httpStatusCode;
            internal string status;
            internal string errorCode;
            internal string message;
            internal string detail;
            internal string modalType;
            internal string lifecyclePhase;
            internal string evidenceType;
            internal bool effectObserved;
            internal string riskTier;
            internal List<string> provenFacts;
            internal List<string> openQuestions;
            internal string retryPolicy;
            internal GiftClaimDto giftClaim;
            internal WorldHandoffDto handoff;
            internal DrawEvidenceDto drawEvidence;

            internal static CustomSettleDecision Continue()
            {
                return new CustomSettleDecision { done = false };
            }

            internal static CustomSettleDecision Succeeded(
                string commandStatus,
                string lifecyclePhase,
                string message,
                string detail,
                string modalType = null,
                string evidenceType = null)
            {
                return new CustomSettleDecision
                {
                    done = true,
                    ok = true,
                    httpStatusCode = 200,
                    status = commandStatus,
                    lifecyclePhase = lifecyclePhase,
                    evidenceType = evidenceType,
                    message = message,
                    detail = detail,
                    modalType = modalType,
                    effectObserved = true
                };
            }

            internal static CustomSettleDecision Unknown(
                int httpCode,
                string errorCode,
                string message,
                string lifecyclePhase,
                string detail = null)
            {
                return new CustomSettleDecision
                {
                    done = true,
                    ok = false,
                    httpStatusCode = httpCode,
                    status = CommandStatus.OutcomeUnknown,
                    errorCode = errorCode,
                    message = message,
                    detail = detail,
                    lifecyclePhase = lifecyclePhase,
                    evidenceType = "NONE_UNVERIFIED",
                    effectObserved = false
                };
            }
        }

        internal sealed class WorldTriggerResult
        {
            internal bool triggered;
            internal bool outcomeUnknown;
            internal bool failedCleanly;
            internal bool actionEvidenceVerified;
            internal int httpStatusCode;
            internal string errorCode;
            internal string message;
            internal string detail;
            internal WorldSnapshotDto beforeSnapshot;
            internal CommandVerificationDto verificationOverride;
            internal LocomotionJob locomotionJob;
            internal bool settleThroughRequestTimeout;
            internal bool endgameTransition;
            internal CustomSettleDecision unreadableDecision;
            internal Func<object> frameSignal;
            internal Action frameCleanup;
            internal bool legacySettlement;

            internal WorldTriggerResult SettleOnLegacyPath()
            {
                legacySettlement = true;
                return this;
            }
            internal Func<WorldSnapshotDto, bool, CustomSettleDecision> customSettleEvaluator;

            /// <summary>
            /// Legacy/unverified trigger: native call ran without action-specific outcome verification.
            /// The common completion contract refuses to promote this to 200 SUCCEEDED / Completed
            /// (even if immediateConfirm was passed historically or stateHash changed).
            /// </summary>
            internal static WorldTriggerResult Ok(WorldSnapshotDto before, string detail, bool immediateConfirm = false)
            {
                return new WorldTriggerResult
                {
                    triggered = true,
                    actionEvidenceVerified = false,
                    httpStatusCode = 200,
                    detail = detail,
                    beforeSnapshot = before
                };
            }

            internal static WorldTriggerResult Verified(WorldSnapshotDto before, string detail, CommandVerificationDto verification)
            {
                return new WorldTriggerResult
                {
                    triggered = true,
                    actionEvidenceVerified = true,
                    httpStatusCode = 200,
                    detail = detail,
                    beforeSnapshot = before,
                    verificationOverride = verification
                };
            }

            internal static WorldTriggerResult PendingEvaluation(
                WorldSnapshotDto before,
                string detail,
                Func<WorldSnapshotDto, bool, CustomSettleDecision> evaluator,
                CommandVerificationDto initialVerification = null)
            {
                return new WorldTriggerResult
                {
                    triggered = true,
                    actionEvidenceVerified = false,
                    httpStatusCode = 200,
                    detail = detail,
                    beforeSnapshot = before,
                    verificationOverride = initialVerification,
                    customSettleEvaluator = evaluator
                };
            }

            internal static WorldTriggerResult WithLocomotion(WorldSnapshotDto before, LocomotionJob job)
            {
                return new WorldTriggerResult
                {
                    triggered = true,
                    actionEvidenceVerified = false,
                    httpStatusCode = 200,
                    beforeSnapshot = before,
                    locomotionJob = job
                };
            }

            internal static WorldTriggerResult Reject(int code, string errorCode, string message, WorldSnapshotDto before, CommandVerificationDto verification = null)
            {
                return new WorldTriggerResult
                {
                    triggered = false,
                    httpStatusCode = code,
                    errorCode = errorCode,
                    message = message,
                    beforeSnapshot = before,
                    verificationOverride = verification
                };
            }

            internal static WorldTriggerResult FailClean(int code, string errorCode, string message, WorldSnapshotDto before, CommandVerificationDto verification = null)
            {
                return new WorldTriggerResult
                {
                    triggered = false,
                    failedCleanly = true,
                    httpStatusCode = code,
                    errorCode = errorCode,
                    message = message,
                    beforeSnapshot = before,
                    verificationOverride = verification
                };
            }

            internal static WorldTriggerResult OutcomeUnknown(int code, string errorCode, string message, WorldSnapshotDto before, CommandVerificationDto verification = null)
            {
                return new WorldTriggerResult
                {
                    triggered = false,
                    outcomeUnknown = true,
                    httpStatusCode = code,
                    errorCode = errorCode,
                    message = message,
                    beforeSnapshot = before,
                    verificationOverride = verification
                };
            }
        }
    }
}
