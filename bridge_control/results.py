"""Validate command responses and the stronger receipts retrieved from history."""

from typing import Any, Dict, Optional, Tuple

from draw_results import PURCHASE as DRAW_PURCHASE, SELECT as DRAW_SELECT, draw_fields, verified_stage
from .outcomes import (
    ClassifiedResult, KNOWN_TERMINAL_OK_STATUSES, KNOWN_TERMINAL_REJECT_STATUSES,
    ResultClassification, SAFE_STOP_ERROR_CODES, STAT_UPGRADE_TYPES, UNKNOWN_OUTCOME_ERROR_CODES,
)
from .reconciliation import _party_mp_outcome
from .requests import PendingUnknownCommand
from .settlement import (
    _ENDGAME_WORLD_EVIDENCE, _HANDOFF_COMMANDS, _settlement_result, _valid_receipt_entries,
)


def _draw_result(response, command_id, expected_type, binding, purchase_id, http_status):
    action = response.get("commandType")
    status = response.get("status")
    code = response.get("errorCode")
    pre_reject = (
        status in KNOWN_TERMINAL_REJECT_STATUSES and response.get("ok") is False
        and response.get("executionStage") in ("VALIDATING", "NOT_STARTED")
        and draw_fields(response) is None
    )
    phase = verified_stage(response, binding)
    fields = draw_fields(response)
    matches_action = action in (DRAW_PURCHASE, DRAW_SELECT) and (expected_type is None or action == expected_type)
    matches_purchase = purchase_id is None or (isinstance(fields, dict) and fields.get("purchaseCommandId") == purchase_id)
    if matches_action and pre_reject:
        return ClassifiedResult(ResultClassification.TERMINAL_REJECT_CLEAN, status, code, command_id)
    if matches_action and matches_purchase and phase is not None:
        verified_effect = response["verification"].get("effectObserved")
        if (phase == "PARTIAL" and status == "OUTCOME_UNKNOWN" and code == "DRAW_PARTIAL"
                and response.get("ok") is False and verified_effect is False):
            return ClassifiedResult(ResultClassification.SAFE_STOP, code, code, command_id)
        if (response.get("ok") is True and code is None and verified_effect is True and http_status in (None, 200)
                and response.get("executionStage") == "COMPLETED"):
            if phase == "SELECTION_PENDING" and status == "SUCCEEDED_AWAITING_MODAL_CHOICE":
                return ClassifiedResult(ResultClassification.DRAW_SELECTION_PENDING, phase, None, command_id)
            if phase == "COMPLETED" and status == "SUCCEEDED":
                return ClassifiedResult(ResultClassification.TERMINAL_OK, phase, None, command_id)
    if matches_action and status == "OUTCOME_UNKNOWN" and code not in (None, "DRAW_PARTIAL"):
        return ClassifiedResult(ResultClassification.UNKNOWN, code, code, command_id)
    return ClassifiedResult(
        ResultClassification.UNKNOWN, "DRAW_EVIDENCE_INVALID", "DRAW_EVIDENCE_INVALID", command_id, 502,
        "Draw receipt did not prove an outcome for this request and stage.",
    )


def classify_command_result(
    response_body: Any,
    expected_command_id: Optional[str] = None,
    http_status: Optional[int] = None,
    require_command_id: bool = True,
    expected_command_type: Optional[str] = None,
    expected_draw_binding: Optional[Tuple[str, ...]] = None,
    expected_draw_purchase_id: Optional[str] = None,
    expected_fingerprint: Optional[str] = None,
    expected_battle_id: Optional[str] = None,
    expected_modal: Optional[str] = None,
    expected_session_id: Optional[str] = None,
    submitted_state_version: Optional[str] = None,
    expected_payload_hash: Optional[str] = None,
) -> ClassifiedResult:
    """HF5-04: Pure, single-source-of-truth result classifier shared by complete_command,
    observe_command_result, and reconcile paths so normal and post-hoc outcomes never diverge."""
    if not isinstance(response_body, dict) or len(response_body) == 0:
        return ClassifiedResult(
            kind=ResultClassification.UNKNOWN,
            reason="MALFORMED_OR_EMPTY_RESPONSE",
            error_code="MALFORMED_OR_EMPTY_RESPONSE",
            http_status_override=502,
            sanitize_message="Response body was empty or not a JSON object.",
        )

    resp_cid = response_body.get("commandId")
    valid_resp_cid = resp_cid.strip() if (type(resp_cid) is str and resp_cid.strip()) else None

    if require_command_id and valid_resp_cid is None:
        return ClassifiedResult(
            kind=ResultClassification.UNKNOWN,
            reason="RESPONSE_MISSING_COMMAND_ID",
            error_code="RESPONSE_MISSING_COMMAND_ID",
            http_status_override=502,
            sanitize_message="Response omitted commandId; outcome unknown.",
        )

    if (
        isinstance(expected_command_id, str)
        and expected_command_id.strip()
        and valid_resp_cid is not None
        and valid_resp_cid != expected_command_id.strip()
    ):
        return ClassifiedResult(
            kind=ResultClassification.UNKNOWN,
            reason=f"RESPONSE_COMMAND_ID_MISMATCH:{expected_command_id}!={resp_cid}",
            error_code="RESPONSE_COMMAND_ID_MISMATCH",
            response_command_id=valid_resp_cid,
            http_status_override=502,
            sanitize_message=f"Response commandId '{resp_cid}' did not match submitted '{expected_command_id}'; outcome unknown.",
        )

    status = response_body.get("status")
    if type(status) is not str:
        return ClassifiedResult(
            kind=ResultClassification.UNKNOWN,
            reason="RESPONSE_INVALID_STATUS_TYPE",
            error_code="RESPONSE_INVALID_STATUS_TYPE",
            response_command_id=valid_resp_cid,
            http_status_override=502,
            sanitize_message="Response status was not a string; outcome unknown.",
        )

    error_code = response_body.get("errorCode")
    if error_code is not None and type(error_code) is not str:
        return ClassifiedResult(
            kind=ResultClassification.UNKNOWN,
            reason="RESPONSE_INVALID_ERROR_CODE_TYPE",
            error_code="RESPONSE_INVALID_ERROR_CODE_TYPE",
            response_command_id=valid_resp_cid,
            http_status_override=502,
            sanitize_message="Response errorCode was not a string; outcome unknown.",
        )

    response_type = response_body.get("commandType")
    if error_code == "STALE_STATE":
        # A history lookup returns HTTP 200 for the same authoritative rejection.
        world = response_body.get("worldSnapshot")
        battle = response_body.get("snapshot")
        state = battle.get("state") if isinstance(battle, dict) else None
        snapshots = [snap for snap in (world, state) if snap is not None]
        ver = response_body.get("verification")
        stage = response_body.get("executionStage")
        flags_clear = isinstance(ver, dict) and all(
            ver.get(k) is False for k in ("accepted", "executed", "effectObserved"))
        pre_execution = (flags_clear and stage in (None, "NOT_STARTED", "VALIDATING")
                         or ver is None and stage == "VALIDATING")
        if (status == "REJECTED" and response_body.get("ok") is False and http_status in (409, 200)
                and expected_command_id and valid_resp_cid == expected_command_id
                and expected_command_type and response_type == expected_command_type
                and expected_session_id and snapshots and all(isinstance(snap, dict)
                    and snap.get("sessionId") == expected_session_id for snap in snapshots)
                and (expected_fingerprint is None or response_body.get("requestFingerprint") == expected_fingerprint)
                and (expected_battle_id is None or isinstance(state, dict) and state.get("battleId") == expected_battle_id)
                and pre_execution and (not ver or not ver.get("provenFacts") and not ver.get("openQuestions")
                    and not ver.get("compensationAttempted") and not ver.get("compensationVerified")
                    and all(ver.get(k) is None for k in
                    ("evidenceType", "lifecyclePhase", "draw", "partyMp", "giftClaim", "battleTerminal", "handoff")))):
            return ClassifiedResult(ResultClassification.TERMINAL_REJECT_CLEAN, status, error_code, valid_resp_cid)
        possibly_executed = (status != "REJECTED" or stage not in (None, "VALIDATING", "NOT_STARTED")
                             or isinstance(ver, dict) and any(ver.get(k) is True for k in
                                 ("accepted", "executed", "effectObserved")))
        classification = ResultClassification.UNKNOWN if possibly_executed else ResultClassification.SAFE_STOP
        return ClassifiedResult(classification, f"{status}:{error_code}", error_code, valid_resp_cid)
    settlement = _settlement_result(response_body, expected_command_type, expected_fingerprint,
                                    expected_battle_id, expected_modal, http_status,
                                    expected_session_id, submitted_state_version, expected_payload_hash)
    if settlement is not None:
        return settlement
    if (expected_command_type == DRAW_PURCHASE or response_type == DRAW_PURCHASE
            or expected_draw_binding is not None or draw_fields(response_body) is not None):
        return _draw_result(response_body, valid_resp_cid, expected_command_type, expected_draw_binding,
                            expected_draw_purchase_id, http_status)
    if expected_command_type in STAT_UPGRADE_TYPES or (
        isinstance(response_type, str) and response_type in STAT_UPGRADE_TYPES
    ):
        if expected_command_type is not None and response_type != expected_command_type:
            return ClassifiedResult(
                ResultClassification.UNKNOWN, "STAT_UPGRADE_COMMAND_TYPE_MISMATCH",
                "STAT_UPGRADE_COMMAND_TYPE_MISMATCH", valid_resp_cid, 502,
                "Stat upgrade receipt did not identify the submitted action type.",
            )
        ver = response_body.get("verification")
        fields = ver.get("partyMp") if isinstance(ver, dict) else None
        outcome = _party_mp_outcome(fields)
        mp = (
            response_type == "char_stat_upgrade_mp"
            and isinstance(ver, dict) and ver.get("evidenceType") == "PARTY_MP_NATIVE_STATE"
            and ver.get("lifecyclePhase") == "PARTY_MP_CHECKED"
            and ver.get("accepted") is True and ver.get("executed") is True
        )
        if (
            mp and status == "OUTCOME_UNKNOWN" and error_code == "PARTY_MP_PARTIAL_EFFECT"
            and response_body.get("ok") is False and outcome == "CONFIRMED_PARTIAL_EFFECT"
            and ver.get("effectObserved") is False
        ):
            return ClassifiedResult(ResultClassification.SAFE_STOP, error_code, error_code, valid_resp_cid)
        # Terminal success and any post-invocation clean failure require native evidence.
        needs_evidence = status in KNOWN_TERMINAL_OK_STATUSES or (
            status in KNOWN_TERMINAL_REJECT_STATUSES
            and (response_body.get("executionStage") not in ("VALIDATING", "NOT_STARTED")
                 or error_code == "PARTY_MP_NOT_APPLIED")
        )
        if needs_evidence and not (
            mp and (
                (status == "SUCCEEDED" and response_body.get("ok") is True
                 and error_code is None and outcome == "CONFIRMED_APPLIED"
                 and ver.get("effectObserved") is True)
                or (status == "FAILED" and response_body.get("ok") is False
                    and error_code == "PARTY_MP_NOT_APPLIED" and outcome == "CONFIRMED_NOT_APPLIED"
                    and ver.get("effectObserved") is False)
            )
        ):
            return ClassifiedResult(
                ResultClassification.UNKNOWN, "STAT_UPGRADE_EVIDENCE_INVALID",
                "STAT_UPGRADE_EVIDENCE_INVALID", valid_resp_cid, 502,
                "Stat upgrade receipt lacked matching native outcome evidence.",
            )

    if status in ("OUTCOME_UNKNOWN", "PARTIAL") or (error_code in UNKNOWN_OUTCOME_ERROR_CODES):
        return ClassifiedResult(
            kind=ResultClassification.UNKNOWN,
            reason=f"{status}:{error_code}",
            error_code=error_code or "OUTCOME_UNKNOWN",
            response_command_id=valid_resp_cid,
        )

    if http_status is not None and http_status >= 500 and status not in KNOWN_TERMINAL_REJECT_STATUSES:
        return ClassifiedResult(
            kind=ResultClassification.UNKNOWN,
            reason=f"HTTP_{http_status}:{status}:{error_code}",
            error_code=f"HTTP_{http_status}",
            response_command_id=valid_resp_cid,
            http_status_override=http_status,
            sanitize_message=f"Server returned HTTP {http_status}; outcome unknown.",
        )

    if error_code in SAFE_STOP_ERROR_CODES:
        return ClassifiedResult(
            kind=ResultClassification.SAFE_STOP,
            reason=f"{status}:{error_code}",
            error_code=error_code,
            response_command_id=valid_resp_cid,
        )

    if status in KNOWN_TERMINAL_OK_STATUSES:
        return ClassifiedResult(
            kind=ResultClassification.TERMINAL_OK,
            reason=status,
            error_code=error_code,
            response_command_id=valid_resp_cid,
        )

    if status in KNOWN_TERMINAL_REJECT_STATUSES:
        return ClassifiedResult(
            kind=ResultClassification.TERMINAL_REJECT_CLEAN,
            reason=f"{status}:{error_code}",
            error_code=error_code,
            response_command_id=valid_resp_cid,
        )

    return ClassifiedResult(
        kind=ResultClassification.UNKNOWN,
        reason=f"UNRECOGNIZED_STATUS:{status}",
        error_code="UNRECOGNIZED_STATUS",
        response_command_id=valid_resp_cid,
        http_status_override=502,
        sanitize_message=f"Unrecognized terminal status '{status}'; outcome unknown.",
    )


def classify_recorded_command_result(
    result: Any, http_status: Optional[int], pending: PendingUnknownCommand
) -> ClassifiedResult:
    """Interpret factored verification only on a result fetched from command history."""
    if pending.grant_slot:
        if (not isinstance(result, dict) or result.get("commandType") != pending.command_type
                or result.get("commandId") != pending.command_id
                or pending.request_fingerprint and result.get("requestFingerprint") != pending.request_fingerprint):
            return ClassifiedResult(ResultClassification.UNKNOWN, "HISTORY_IDENTITY_MISMATCH")
        battle = result.get("snapshot")
        for state in (result.get("worldSnapshot"), battle.get("state") if isinstance(battle, dict) else None):
            if not isinstance(state, dict):
                continue
            slot = state.get("activeSaveSlot")
            if (state.get("sessionId") != pending.session_id
                    or slot is not None and (not isinstance(slot, dict) or slot.get("slotName") != pending.grant_slot
                                             or slot.get("index") != int(pending.grant_slot[4:]) - 1)):
                return ClassifiedResult(ResultClassification.UNKNOWN, "HISTORY_SCOPE_MISMATCH")
    classified = classify_command_result(
        result,
        expected_command_id=pending.command_id,
        http_status=200 if http_status is None else http_status,
        expected_command_type=pending.command_type,
        expected_draw_binding=pending.draw_binding,
        expected_draw_purchase_id=pending.draw_purchase_id,
        expected_fingerprint=pending.request_fingerprint, expected_modal=pending.modal_session_id,
        expected_battle_id=pending.expected_battle_id,
        expected_session_id=pending.session_id, submitted_state_version=pending.submitted_state_version,
        expected_payload_hash=pending.payload_hash,
    )
    if isinstance(result, dict) and result.get("errorCode") == "STALE_STATE":
        return classified
    if pending.command_type in _ENDGAME_WORLD_EVIDENCE:
        # Native endgame deadlines carry retryPolicy without a factored partial-effect receipt.
        return classified
    raw_verification = result.get("verification") if isinstance(result, dict) else None
    if (pending.command_type in _HANDOFF_COMMANDS and isinstance(raw_verification, dict)
            and raw_verification.get("evidenceType") == "FACTORED_PARTIAL_EFFECT"
            and (not pending.request_fingerprint or result.get("requestFingerprint") != pending.request_fingerprint)):
        return ClassifiedResult(ResultClassification.UNKNOWN, "INVALID_SETTLEMENT_RECEIPT")
    if classified.reason == "INVALID_SETTLEMENT_RECEIPT":
        return classified
    if isinstance(raw_verification, dict) and (raw_verification.get("evidenceType") in
            ("WORLD_SETTLED_HANDOFF", "BATTLE_DEFEAT_SETTLED", "GIFT_ITEMS_CLAIMED") or
            pending.command_type == "gift_item_confirm" and raw_verification.get("evidenceType") == "FACTORED_PARTIAL_EFFECT"):
        if http_status != 200 or result.get("commandType") != pending.command_type:
            return ClassifiedResult(ResultClassification.UNKNOWN, "INVALID_SETTLEMENT_RECEIPT")
        return classified
    verification = _factored_verification(result)
    if verification is None:
        return classified
    partial = verification.get("evidenceType") == "FACTORED_PARTIAL_EFFECT"
    invalid = ClassifiedResult(ResultClassification.UNKNOWN, "INVALID_FACTORED_RECEIPT")
    if (http_status != 200 or not pending.command_type
            or result.get("commandId") != pending.command_id
            or result.get("commandType") != pending.command_type):
        return invalid
    risk = verification.get("riskTier")
    retry = verification.get("retryPolicy")
    facts = verification.get("provenFacts")
    questions = verification.get("openQuestions")
    if (risk not in ("REVERSIBLE", "IRREVERSIBLE")
            or retry not in ("SAFE_TO_RETRY", "DO_NOT_RETRY_SAME_INTENT", "REOBSERVE_AND_DECIDE")
            or (risk == "IRREVERSIBLE" and retry == "SAFE_TO_RETRY")
            or (facts is not None and not _valid_receipt_entries(facts))
            or (questions is not None and not _valid_receipt_entries(questions))):
        return invalid
    executed = verification.get("accepted") is True and verification.get("executed") is True
    if partial:
        error_code = result.get("errorCode")
        if (executed and result.get("status") == "OUTCOME_UNKNOWN" and result.get("ok") is False
                and type(error_code) is str and error_code.strip()
                and verification.get("effectObserved") is False and facts and questions
                and retry == "DO_NOT_RETRY_SAME_INTENT"):
            reason = f"PARTIAL_EFFECT_CONFIRMED:{pending.command_id}:{pending.command_type}"
            return ClassifiedResult(ResultClassification.SAFE_STOP, reason, error_code, pending.command_id)
        return invalid
    if result.get("status") == "SUCCEEDED" and not (
        result.get("ok") is True and result.get("errorCode") is None
        and executed and verification.get("effectObserved") is True and facts and not questions
    ):
        return invalid
    return classified


def _factored_verification(result: Any) -> Optional[Dict[str, Any]]:
    verification = result.get("verification") if isinstance(result, dict) else None
    if isinstance(verification, dict) and (
        verification.get("evidenceType") in ("FACTORED_PARTIAL_EFFECT", "WORLD_SETTLED_HANDOFF", "GIFT_ITEMS_CLAIMED", "BATTLE_DEFEAT_SETTLED")
        or any(verification.get(k) is not None for k in
               ("riskTier", "retryPolicy", "provenFacts", "openQuestions"))
    ):
        return verification
    return None


def is_later_outside_defeat_snapshot(result, classified, snapshot):
    """Only a validated defeat receipt can authorize reconciliation after battle exit."""
    if classified.kind != ResultClassification.TERMINAL_OK or not isinstance(result, dict) or not isinstance(snapshot, dict):
        return False
    v = result.get("verification")
    return (isinstance(v, dict) and v.get("evidenceType") == "BATTLE_DEFEAT_SETTLED"
            and snapshot.get("sessionId") == v["battleTerminal"]["sessionId"]
            and snapshot.get("status") == "outside" and snapshot.get("inBattle") is False
            and snapshot.get("battleId") in (None, "")
            and type(snapshot.get("sequence")) is int and snapshot["sequence"] > v["afterSequence"]
            and isinstance(snapshot.get("stateHash"), str) and bool(snapshot["stateHash"].strip())
            and snapshot["stateHash"].strip().lower() != "hash_err")
