using System;

namespace ChronoArkGameBridge
{
    internal sealed partial class CommandExecutor
    {
        /// <summary>
        /// P1-01: Validates modalSessionId, modalRevision, and stable modalOptionId against live modal snapshot.
        /// Rejects with 409 STALE_MODAL_STATE if modal closed, replaced, reordered, or optionId disappeared.
        /// </summary>
        internal static bool ValidateModalSelectionRequest(
            CommandRequest request,
            DecisionSnapshotDto before,
            out ModalOptionDto matchedOption,
            out int httpCode,
            out string errorCode,
            out string errorMsg)
        {
            matchedOption = null;
            httpCode = 200;
            errorCode = null;
            errorMsg = null;

            if (before == null || !BattleActionGate.IsBattleModalReason(before.actionReadiness)
                || before.modalSelection == null)
            {
                httpCode = 409;
                errorCode = "STALE_MODAL_STATE";
                errorMsg = "The battle modal is no longer open or ready for selection.";
                return false;
            }

            if (request == null || request.payload == null)
            {
                httpCode = 400;
                errorCode = "MISSING_MODAL_PAYLOAD";
                errorMsg = "payload with modalSessionId, modalRevision, and modalOptionId (or modalCancel=true) is required.";
                return false;
            }

            if (!before.modalSelection.optionsComplete || before.modalSelection.unreadableOptionCount != 0)
            {
                httpCode = 409;
                errorCode = "STALE_MODAL_STATE";
                errorMsg = "The current battle modal options are incomplete.";
                return false;
            }

            if (string.IsNullOrEmpty(request.payload.modalSessionId))
            {
                httpCode = 400;
                errorCode = "MISSING_MODAL_SESSION_ID";
                errorMsg = "payload.modalSessionId is required for select_modal_skill.";
                return false;
            }

            if (!request.payload.modalRevision.HasValue)
            {
                httpCode = 400;
                errorCode = "MISSING_MODAL_REVISION";
                errorMsg = "payload.modalRevision is required for select_modal_skill.";
                return false;
            }

            if (!string.Equals(request.payload.modalSessionId, before.modalSelection.modalSessionId, StringComparison.Ordinal)
                || request.payload.modalRevision.Value != before.modalSelection.modalRevision)
            {
                httpCode = 409;
                errorCode = "STALE_MODAL_STATE";
                errorMsg = "Modal session/revision mismatch: expected " + request.payload.modalSessionId
                    + "@" + request.payload.modalRevision.Value + ", live is "
                    + before.modalSelection.modalSessionId + "@" + before.modalSelection.modalRevision + ".";
                return false;
            }

            if (request.payload.modalCancel == true)
            {
                if (!before.modalSelection.canCancel)
                {
                    httpCode = 409;
                    errorCode = "MODAL_CANCEL_NOT_AVAILABLE";
                    errorMsg = "Current modal does not allow cancellation.";
                    return false;
                }
                return true;
            }

            if (string.IsNullOrEmpty(request.payload.modalOptionId))
            {
                httpCode = 400;
                errorCode = "MISSING_MODAL_OPTION_ID";
                errorMsg = "payload.modalOptionId is required for select_modal_skill (raw index alone is disallowed).";
                return false;
            }

            if (before.modalSelection.options != null)
            {
                for (int i = 0; i < before.modalSelection.options.Count; i++)
                {
                    ModalOptionDto opt = before.modalSelection.options[i];
                    if (opt != null && string.Equals(opt.optionId, request.payload.modalOptionId, StringComparison.Ordinal))
                    {
                        if (request.payload.modalOptionIndex.HasValue && request.payload.modalOptionIndex.Value != opt.optionIndex)
                        {
                            httpCode = 409;
                            errorCode = "STALE_MODAL_STATE";
                            errorMsg = "Modal option " + opt.optionId + " moved from index "
                                + request.payload.modalOptionIndex.Value + " to " + opt.optionIndex + ".";
                            return false;
                        }
                        if (!opt.interactable)
                        {
                            httpCode = 409;
                            errorCode = "MODAL_OPTION_NOT_INTERACTABLE";
                            errorMsg = "Modal optionId=" + opt.optionId + " is not interactable.";
                            return false;
                        }
                        matchedOption = opt;
                        return true;
                    }
                }
            }

            httpCode = 409;
            errorCode = "STALE_MODAL_STATE";
            errorMsg = "Modal optionId=" + request.payload.modalOptionId + " not found in current modal options.";
            return false;
        }

        private static Skill ResolveModalSkillByOptionId(
            BattleEntityRegistry registry,
            System.Collections.Generic.List<Skill> modalList,
            ModalOptionDto matchedOption)
        {
            if (registry == null || modalList == null || matchedOption == null || string.IsNullOrEmpty(matchedOption.optionId))
            {
                return null;
            }
            for (int i = 0; i < modalList.Count; i++)
            {
                Skill sk = modalList[i];
                if (sk == null) continue;
                string optId = "opt_" + registry.GetOrAssignSkillId(sk);
                if (string.Equals(optId, matchedOption.optionId, StringComparison.Ordinal))
                {
                    return sk;
                }
            }
            return null;
        }

        // The gate reports a closed action window before it reports queued work.
        // A ready gate or an idle, readable delay flag ends the gap normally.
        internal static bool AwaitSkillChoiceHandoff(ModalSelectionDto previous, ActionReadinessDto current)
        {
            return previous != null && previous.modalType == "SelectSkillList" && current != null &&
                current.modalState == "CLOSED" && !current.selectSkillModalOpen && !current.ready &&
                !current.paused && !current.blockingUiOpen && !current.battleEnded &&
                (current.delayWait == true || current.pendingDelayCount > 0 ||
                    !current.delayWait.HasValue && (current.actionWindow == false || current.reason == "DELAY_WAIT_ACTIVE"));
        }

        /// <summary>
        /// TASK 006-HF2 P1-03: Strict modal selection outcome verification.
        /// modalRevision is version metadata ONLY — never proof of selection success.
        /// Same-session option reorder (selectedOptionId still present) MUST return Indeterminate
        /// (OUTCOME_UNKNOWN), never Confirmed / SUCCEEDED_AWAITING_MODAL_CHOICE.
        /// </summary>
        internal static EffectObservation CheckModalSelectionObserved(
            CommandRequest request,
            DecisionSnapshotDto before,
            DecisionSnapshotDto after,
            bool selectedWindowClosed = false)
        {
            if (before == null || before.state == null || before.modalSelection == null
                || after == null || after.state == null || after.actionReadiness == null)
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "MODAL_VERIFICATION_DATA_MISSING", ErrorCode = "EFFECT_INDETERMINATE" };
            }
            if (!string.IsNullOrEmpty(after.state.battleId)
                && !string.Equals(before.state.battleId, after.state.battleId, StringComparison.Ordinal))
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "BATTLE_SWITCHED_DURING_SETTLE", ErrorCode = "BATTLE_SWITCHED_DURING_SETTLE" };
            }
            if (!after.state.inBattle || after.state.battleEnded)
            {
                return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "BATTLE_ENDED_BEFORE_CONFIRMATION", ErrorCode = "BATTLE_ENDED_BEFORE_CONFIRMATION" };
            }

            if (after.actionReadiness.reason == "MODAL_SKILL_SELECT_HIDDEN")
                return new EffectObservation { Kind = EffectObservationKind.NotObserved,
                    Summary = "Selection window hidden, awaiting native show or release." };

            if (before.modalSelection.modalType == "SelectItemUI" &&
                (!selectedWindowClosed || !BattleTerminalSettlement.SameEncounterLater(before.state, after.state) ||
                 after.modalSelection != null && after.modalSelection.modalSessionId == before.modalSelection.modalSessionId))
                return new EffectObservation { Kind = EffectObservationKind.NotObserved, Summary = "boundItemClosureUnverified=True" };

            string selectedOptionId = request != null && request.payload != null ? request.payload.modalOptionId : null;
            bool modalCancel = request != null && request.payload != null && request.payload.modalCancel == true;

            ActionReadinessDto ar = after.actionReadiness;
            // FIX-03: Three-valued modal state (OPEN / CLOSED / UNKNOWN).
            // Never treat UNKNOWN or missing modalState as CLOSED!
            if (string.Equals(ar.modalState, "UNKNOWN", StringComparison.Ordinal))
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "MODAL_STATE_UNKNOWN",
                    ErrorCode = "EFFECT_INDETERMINATE",
                    Summary = "modalState=UNKNOWN"
                };
            }

            bool modalOpenNow = string.Equals(ar.modalState, "OPEN", StringComparison.Ordinal)
                || ar.selectSkillModalOpen
                || ar.reason == "MODAL_SKILL_SELECT_OPEN"
                || after.modalSelection != null;

            if (modalOpenNow)
            {
                if (after.modalSelection == null)
                {
                    return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "MODAL_OPEN_WITHOUT_METADATA", ErrorCode = "EFFECT_INDETERMINATE" };
                }
                if (string.IsNullOrEmpty(after.modalSelection.modalSessionId))
                {
                    return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "MODAL_SESSION_ID_MISSING", ErrorCode = "EFFECT_INDETERMINATE" };
                }
                if (after.modalSelection.options == null)
                {
                    return new EffectObservation { Kind = EffectObservationKind.Indeterminate, IndeterminateReason = "MODAL_OPTIONS_MISSING", ErrorCode = "EFFECT_INDETERMINATE" };
                }
                // Item 3: Distinguish complete modal option list vs partial read (e.g. target item temporarily unreadable).
                bool afterPartialRead = !after.modalSelection.optionsComplete
                    || after.modalSelection.unreadableOptionCount > 0
                    || (after.modalSelection.rawOptionCount > 0 && after.modalSelection.options.Count < after.modalSelection.rawOptionCount);
                if (afterPartialRead)
                {
                    return new EffectObservation
                    {
                        Kind = EffectObservationKind.Indeterminate,
                        IndeterminateReason = "MODAL_OPTIONS_PARTIAL_READ",
                        ErrorCode = "EFFECT_INDETERMINATE",
                        Summary = "modalOptionsPartialRead=True unreadable=" + after.modalSelection.unreadableOptionCount
                            + " read=" + after.modalSelection.options.Count + "/" + after.modalSelection.rawOptionCount
                    };
                }
                bool beforePartialRead = !before.modalSelection.optionsComplete
                    || before.modalSelection.unreadableOptionCount > 0
                    || (before.modalSelection.rawOptionCount > 0 && before.modalSelection.options != null && before.modalSelection.options.Count < before.modalSelection.rawOptionCount);
                if (beforePartialRead)
                {
                    return new EffectObservation
                    {
                        Kind = EffectObservationKind.Indeterminate,
                        IndeterminateReason = "MODAL_BEFORE_OPTIONS_PARTIAL_READ",
                        ErrorCode = "EFFECT_INDETERMINATE",
                        Summary = "beforeModalOptionsPartialRead=True"
                    };
                }

                bool sessionChanged = !string.Equals(before.modalSelection.modalSessionId, after.modalSelection.modalSessionId, StringComparison.Ordinal);
                bool revisionChanged = before.modalSelection.modalRevision != after.modalSelection.modalRevision;
                bool hashChanged = !string.Equals(before.state.stateHash, after.state.stateHash, StringComparison.Ordinal);
                bool selectedWasPresent = !modalCancel && !string.IsNullOrEmpty(selectedOptionId)
                    && ContainsModalOptionId(before.modalSelection.options, selectedOptionId);
                bool selectedStillPresent = !modalCancel && !string.IsNullOrEmpty(selectedOptionId)
                    && ContainsModalOptionId(after.modalSelection.options, selectedOptionId);

                if (sessionChanged)
                {
                    if (modalCancel)
                    {
                        return new EffectObservation
                        {
                            Kind = EffectObservationKind.Indeterminate,
                            IndeterminateReason = "MODAL_CANCEL_BUT_NEW_MODAL_OPENED",
                            ErrorCode = "EFFECT_INDETERMINATE",
                            Summary = "modalCancelSawNewSession=" + after.modalSelection.modalSessionId
                        };
                    }
                    if (selectedStillPresent)
                    {
                        if (selectedWindowClosed && selectedWasPresent &&
                            !string.IsNullOrEmpty(before.state.sessionId) && before.state.sessionId == after.state.sessionId &&
                            !string.IsNullOrEmpty(before.state.battleId) && before.state.battleId == after.state.battleId &&
                            after.state.sequence > before.state.sequence &&
                            after.modalSelection.options.Exists(option => option != null && option.interactable))
                        {
                            return new EffectObservation
                            {
                                Kind = EffectObservationKind.Confirmed,
                                EvidenceType = "MODAL_CHOICE_ADVANCED_NATIVE_WINDOW",
                                Summary = "modalChoice=" + selectedOptionId + " closedWindow=" + before.modalSelection.modalSessionId +
                                    " nextWindow=" + after.modalSelection.modalSessionId
                            };
                        }
                        return new EffectObservation
                        {
                            Kind = EffectObservationKind.Indeterminate,
                            IndeterminateReason = "MODAL_NEW_SESSION_BUT_OPTION_STILL_PRESENT",
                            ErrorCode = "EFFECT_INDETERMINATE",
                            Summary = "optionStillPresent=" + selectedOptionId
                        };
                    }
                    return new EffectObservation
                    {
                        Kind = EffectObservationKind.Confirmed,
                        Summary = "modalNewSession=" + before.modalSelection.modalSessionId
                            + "->" + after.modalSelection.modalSessionId + "@" + after.modalSelection.modalRevision
                    };
                }

                // Same modalSessionId: modalRevision change alone NEVER proves selection success!
                if (modalCancel)
                {
                    if (revisionChanged || hashChanged)
                    {
                        return new EffectObservation
                        {
                            Kind = EffectObservationKind.Indeterminate,
                            IndeterminateReason = "MODAL_CANCEL_NOT_OBSERVED_BUT_STATE_CHANGED",
                            ErrorCode = "EFFECT_INDETERMINATE",
                            Summary = "modalStillOpenAfterCancel=True"
                        };
                    }
                    return new EffectObservation { Kind = EffectObservationKind.NotObserved, Summary = "modalStillOpen=True" };
                }

                if (selectedStillPresent)
                {
                    if (revisionChanged)
                    {
                        return new EffectObservation
                        {
                            Kind = EffectObservationKind.Indeterminate,
                            IndeterminateReason = "MODAL_REORDERED_WITHOUT_CONSUMPTION",
                            ErrorCode = "EFFECT_INDETERMINATE",
                            Summary = "modalSameSessionReordered=True optionStillPresent=" + selectedOptionId
                        };
                    }
                    if (hashChanged)
                    {
                        return new EffectObservation
                        {
                            Kind = EffectObservationKind.Indeterminate,
                            IndeterminateReason = "MODAL_UNCHANGED_BUT_STATE_CHANGED",
                            ErrorCode = "EFFECT_INDETERMINATE",
                            Summary = "modalStillOpenSameRevision=True optionStillPresent=" + selectedOptionId
                        };
                    }
                    return new EffectObservation { Kind = EffectObservationKind.NotObserved, Summary = "modalStillOpen=True" };
                }

                if (selectedWasPresent && !selectedStillPresent)
                {
                    return new EffectObservation
                    {
                        Kind = EffectObservationKind.Confirmed,
                        Summary = "modalOptionConsumed=" + selectedOptionId
                            + " session=" + after.modalSelection.modalSessionId + "@" + after.modalSelection.modalRevision
                    };
                }

                return new EffectObservation
                {
                    Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "MODAL_OPTION_CONSUMPTION_UNVERIFIABLE",
                    ErrorCode = "EFFECT_INDETERMINATE",
                    Summary = "modalStillOpen=True"
                };
            }

            // Guard against other blocking UI (GAME_PAUSED / CHAR_STAT_UI_OPEN) masking an unresolved modal.
            if (ar.paused || ar.blockingUiOpen || ar.reason == "GAME_PAUSED" || ar.reason == "CHAR_STAT_UI_OPEN")
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "MODAL_MASKED_BY_OTHER_UI:" + ar.reason,
                    ErrorCode = "EFFECT_INDETERMINATE"
                };
            }

            // FIX-03: Require independent modalState == "CLOSED" evidence before confirming modal closure.
            if (!string.Equals(ar.modalState, "CLOSED", StringComparison.Ordinal))
            {
                return new EffectObservation
                {
                    Kind = EffectObservationKind.Indeterminate,
                    IndeterminateReason = "MODAL_CLOSURE_UNCONFIRMED:" + (ar.modalState ?? "null"),
                    ErrorCode = "EFFECT_INDETERMINATE"
                };
            }

            return new EffectObservation { Kind = EffectObservationKind.Confirmed, Summary = "modalClosed=True" };
        }

        private static bool ContainsModalOptionId(System.Collections.Generic.List<ModalOptionDto> options, string optionId)
        {
            if (options == null || string.IsNullOrEmpty(optionId)) return false;
            for (int i = 0; i < options.Count; i++)
            {
                if (options[i] != null && string.Equals(options[i].optionId, optionId, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
