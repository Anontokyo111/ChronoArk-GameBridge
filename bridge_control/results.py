"""Validate command responses and the stronger receipts retrieved from history."""

from typing import Any, Dict, Optional, Tuple

from draw_results import (
    PURCHASE as DRAW_PURCHASE, SELECT as DRAW_SELECT, draw_fields, draw_purchase_is_current,
    learning_window_closed, verified_stage,
)
from .outcomes import (
    ClassifiedResult, KNOWN_TERMINAL_OK_STATUSES, KNOWN_TERMINAL_REJECT_STATUSES,
    PHOENIX_STOP, ResultClassification, SAFE_STOP_ERROR_CODES, STAT_UPGRADE_TYPES, UNKNOWN_OUTCOME_ERROR_CODES,
)
from .reconciliation import _party_mp_outcome
from .requests import PendingUnknownCommand
from .settlement import (
    _ENDGAME_WORLD_EVIDENCE, _FIELD_VICTORIES, _HANDOFF_COMMANDS, _SCRIPTED_EXITS,
    _cached_exit_witness, _receipt_window, _settled_victory, _settlement_result, _settlement_window,
    _valid_button_transition, _valid_receipt_entries,
)


def _draw_result(response, command_id, expected_type, binding, purchase_id, http_status, fingerprint, session):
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
    world = response.get("worldSnapshot")
    if (matches_action and matches_purchase and phase is not None
            and (fingerprint is None or response.get("requestFingerprint") == fingerprint)
            and (session is None or fields["sessionId"] == session)
            and (world is None or isinstance(world, dict) and fields["sessionId"] == world.get("sessionId"))):
        verified_effect = response["verification"].get("effectObserved")
        if (phase == "PARTIAL" and status == "OUTCOME_UNKNOWN" and code == "DRAW_PARTIAL"
                and response.get("ok") is False and verified_effect is False):
            return ClassifiedResult(ResultClassification.SAFE_STOP, code, code, command_id)
        if (response.get("ok") is True and "errorCode" in response and code is None
                and verified_effect is True and http_status in (None, 200)
                and response.get("executionStage") == "COMPLETED"):
            if (phase == "SELECTION_PENDING" and status == "SUCCEEDED_AWAITING_MODAL_CHOICE"
                    and (world is None or draw_purchase_is_current(response, world))):
                return ClassifiedResult(ResultClassification.DRAW_SELECTION_PENDING, phase, None, command_id)
            if (phase == "COMPLETED" and status == "SUCCEEDED"
                    and _receipt_window(response, response["verification"], False, fields["sessionId"])
                    and learning_window_closed(fields, world)):
                return ClassifiedResult(ResultClassification.TERMINAL_OK, phase, None, command_id)
    if matches_action and status == "OUTCOME_UNKNOWN" and code not in (None, "DRAW_PARTIAL"):
        return ClassifiedResult(ResultClassification.UNKNOWN, code, code, command_id)
    return ClassifiedResult(
        ResultClassification.UNKNOWN, "DRAW_EVIDENCE_INVALID", "DRAW_EVIDENCE_INVALID", command_id, 502,
        "Draw receipt did not prove an outcome for this request and stage.",
    )


def is_human_control_rejection(body, session, command_id, command_type):
    """CommandExecutor records this particular 409 before producing a snapshot."""
    fingerprint = body.get("requestFingerprint")
    return (isinstance(session, str) and bool(session.strip()) and body.get("sessionId", session) == session
            and bool(command_id) and body.get("commandId") == command_id
            and bool(command_type) and body.get("commandType") == command_type
            and isinstance(fingerprint, str) and bool(fingerprint.strip())
            and body.get("status") == "REJECTED" and body.get("ok") is False
            and body.get("errorCode") == "HUMAN_CONTROL" and body.get("executionStage") == "NOT_STARTED"
            and all(body.get(k) is None for k in ("snapshot", "worldSnapshot", "verification"))
            and body.get("retryable", False) is False and body.get("retryRequiresNewCommandId", False) is False)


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
        and resp_cid != expected_command_id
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
    if http_status is not None and type(http_status) is not int:
        return ClassifiedResult(ResultClassification.UNKNOWN, "INVALID_HTTP_STATUS")
    if expected_command_type is not None and type(expected_command_type) is not str:
        return ClassifiedResult(ResultClassification.UNKNOWN, "INVALID_COMMAND_TYPE")
    if status in KNOWN_TERMINAL_OK_STATUSES:
        ver = response_body.get("verification")
        world = response_body.get("worldSnapshot")
        battle = response_body.get("snapshot")
        state = battle.get("state") if isinstance(battle, dict) else None
        invalid = ClassifiedResult(ResultClassification.UNKNOWN, "INVALID_SETTLEMENT_RECEIPT",
                                   "INVALID_SETTLEMENT_RECEIPT", valid_resp_cid, 502,
                                   "Settlement evidence did not match the request.")
        version = response_body.get("protocolVersion", 1)
        if (type(version) is not int or version != 1
                or response_body.get("ok") is not True or error_code is not None or http_status not in (None, 200)
                or response_body.get("executionStage", "COMPLETED") != "COMPLETED"
                or any(part is not None and not isinstance(part, dict) for part in (ver, world, battle, state))
                or response_type is not None and not isinstance(response_type, str)
                or expected_command_type is not None and response_type != expected_command_type
                or expected_fingerprint is not None and response_body.get("requestFingerprint") != expected_fingerprint
                or expected_battle_id is not None and response_body.get("battleId", expected_battle_id) != expected_battle_id
                or expected_session_id is not None and any(
                    snap is not None and snap.get("sessionId") != expected_session_id for snap in (world, state))
                or expected_session_id is not None and response_body.get("sessionId", expected_session_id) != expected_session_id):
            return invalid
        if isinstance(ver, dict):
            # Compact battle receipts can omit executionStage. Their action
            # witness and settlement window are still checked below.
            if ("protocolVersion" in response_body and expected_session_id is not None
                    and ("errorCode" not in response_body or world is not None and "executionStage" not in response_body)):
                return invalid
            if (expected_draw_binding is not None and ver.get("evidenceType") != "DRAW_NATIVE_STATE"
                    or ver.get("draw") is not None and response_type not in (DRAW_PURCHASE, DRAW_SELECT)
                    or ver.get("partyMp") is not None and response_type != "char_stat_upgrade_mp"):
                return invalid
            # Session-bound Draw selections must not downgrade to the legacy
            # candidate-only verifier when the submitted window is missing.
            if (response_type in (DRAW_PURCHASE, "char_stat_upgrade_mp") or expected_draw_binding is not None):
                if response_type == DRAW_SELECT and expected_session_id is not None and (
                        not submitted_state_version or not expected_fingerprint):
                    return invalid
                if submitted_state_version and not _settlement_window(
                        response_body, ver, False, expected_session_id, submitted_state_version):
                    return invalid
            if (expected_session_id is not None and status == "SUCCEEDED"
                    and response_type not in _ENDGAME_WORLD_EVIDENCE
                    and ver.get("evidenceType") not in ("DRAW_NATIVE_STATE", "WORLD_SETTLED_HANDOFF",
                                                        "BATTLE_DEFEAT_SETTLED", "GIFT_ITEMS_CLAIMED")
                    and _factored_verification(response_body) is not None
                    and (not _valid_factored_metadata(ver, response_type) or not ver.get("provenFacts") or ver.get("openQuestions")
                         or ver.get("evidenceType") == "FACTORED_PARTIAL_EFFECT")):
                return invalid
    if error_code == "HUMAN_CONTROL" and response_body.get("executionStage") == "NOT_STARTED":
        if (http_status in (409, 200) and response_body.get("requestFingerprint") == expected_fingerprint
                and is_human_control_rejection(response_body, expected_session_id, expected_command_id, expected_command_type)):
            return ClassifiedResult(ResultClassification.TERMINAL_REJECT_CLEAN, status, error_code, valid_resp_cid)
        return ClassifiedResult(ResultClassification.UNKNOWN, "UNVERIFIED_HUMAN_CONTROL", error_code, valid_resp_cid)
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
            or expected_draw_binding is not None or expected_draw_purchase_id is not None
            or draw_fields(response_body) is not None
            or isinstance(response_body.get("verification"), dict)
            and response_body["verification"].get("evidenceType") == "DRAW_NATIVE_STATE"):
        return _draw_result(response_body, valid_resp_cid, expected_command_type, expected_draw_binding,
                            expected_draw_purchase_id, http_status, expected_fingerprint, expected_session_id)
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
        world = response_body.get("worldSnapshot")
        if response_type == "char_stat_upgrade_mp" and status in KNOWN_TERMINAL_OK_STATUSES and (
            expected_fingerprint is not None and response_body.get("requestFingerprint") != expected_fingerprint
            or expected_session_id is not None and (
                not isinstance(world, dict) or world.get("sessionId") != expected_session_id)
        ):
            return ClassifiedResult(
                ResultClassification.UNKNOWN, "STAT_UPGRADE_IDENTITY_MISMATCH",
                "STAT_UPGRADE_IDENTITY_MISMATCH", valid_resp_cid, 502,
                "Party MP receipt did not match the submitted request or session.",
            )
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
                                             or type(slot.get("index")) is not int or not 0 <= slot["index"] < 2**31
                                             or pending.grant_slot != f"Save{slot['index'] + 1}")):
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
    if pending.reason == PHOENIX_STOP and classified.reason != PHOENIX_STOP:
        return ClassifiedResult(ResultClassification.UNKNOWN, "PHOENIX_HISTORY_MISMATCH")
    if (pending.command_type == DRAW_PURCHASE or pending.draw_binding is not None
            or isinstance(result, dict) and result.get("errorCode") == "STALE_STATE"):
        # Draw has its own two-stage proof. Native receipts retain the earlier modal
        # question even after the selected skill and chooser closure are verified.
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
    retry = verification.get("retryPolicy")
    facts = verification.get("provenFacts")
    questions = verification.get("openQuestions")
    if not _valid_factored_metadata(verification, pending.command_type if result.get("status") == "SUCCEEDED" else None):
        return invalid
    executed = verification.get("accepted") is True and verification.get("executed") is True
    if partial:
        if pending.session_id is not None and (
                not pending.request_fingerprint or result.get("requestFingerprint") != pending.request_fingerprint
                or not isinstance(result.get("worldSnapshot"), dict)
                or result["worldSnapshot"].get("sessionId") != pending.session_id):
            return invalid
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


def _valid_factored_metadata(verification, command=None):
    if _valid_button_transition(command, verification):
        return True
    risk = verification.get("riskTier")
    retry = verification.get("retryPolicy")
    return (risk in ("REVERSIBLE", "IRREVERSIBLE")
            and retry in ("SAFE_TO_RETRY", "DO_NOT_RETRY_SAME_INTENT", "REOBSERVE_AND_DECIDE")
            and not (risk == "IRREVERSIBLE" and retry == "SAFE_TO_RETRY")
            and all(verification.get(k) is None or _valid_receipt_entries(verification[k])
                    for k in ("provenFacts", "openQuestions")))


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
    v = result.get("verification") if isinstance(result, dict) else None
    return (isinstance(v, dict) and v.get("evidenceType") == "BATTLE_DEFEAT_SETTLED"
            and is_later_outside_snapshot(result, classified, snapshot))


def is_field_victory(result):
    """Recognize a field exit only after settlement validation."""
    v = result.get("verification") if isinstance(result, dict) else None
    battle = result.get("snapshot") if isinstance(result, dict) else None
    state = battle.get("state") if isinstance(battle, dict) else None
    return (isinstance(v, dict) and isinstance(state, dict)
            and (v.get("evidenceType") in _SCRIPTED_EXITS
                 or v.get("evidenceType") in _FIELD_VICTORIES and state.get("stageBossVictorySurface") == "field")
            and "battleId" in state and state["battleId"] is None)


def requires_outside_snapshot(result):
    """A receipt with a cleared encounter must not reconcile against an older live battle."""
    if is_field_victory(result):
        return True
    battle = result.get("snapshot") if isinstance(result, dict) else None
    state = battle.get("state") if isinstance(battle, dict) else None
    v = result.get("verification") if isinstance(result, dict) else None
    return (isinstance(state, dict) and "battleId" in state and state["battleId"] is None
            and isinstance(v, dict) and (v.get("evidenceType") == "BATTLE_DEFEAT_SETTLED"
                or _cached_exit_witness(result.get("commandType"), v.get("evidenceType"), v.get("diffSummary"))))


def is_later_outside_snapshot(result, classified, snapshot):
    """Require validated terminal or cached exit evidence before crossing the encounter boundary."""
    if classified.kind != ResultClassification.TERMINAL_OK or not isinstance(result, dict) or not isinstance(snapshot, dict):
        return False
    v = result.get("verification")
    battle = result.get("snapshot")
    state = battle.get("state") if isinstance(battle, dict) else None
    terminal = v.get("battleTerminal") if isinstance(v, dict) else None
    if isinstance(terminal, dict) and v.get("evidenceType") == "BATTLE_DEFEAT_SETTLED":
        session = terminal.get("sessionId")
    elif requires_outside_snapshot(result) or _settled_victory(result, v, state):
        session = state.get("sessionId")
    else:
        return False
    return (isinstance(session, str) and bool(session.strip())
            and snapshot.get("sessionId") == session
            and snapshot.get("status") == "outside" and snapshot.get("inBattle") is False
            and snapshot.get("battleId") in (None, "")
            and type(snapshot.get("sequence")) is int and type(v.get("afterSequence")) is int
            and 0 <= v["afterSequence"] < snapshot["sequence"] < 2**63
            and isinstance(snapshot.get("stateHash"), str) and bool(snapshot["stateHash"].strip())
            and snapshot["stateHash"].strip().lower() != "hash_err")
