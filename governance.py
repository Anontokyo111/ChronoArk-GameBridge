"""Task 006-HF4 Command Lifecycle & Safety Invariants (GovernanceGate).

Simplified single-source-of-truth control plane enforcing 5 core invariants:
- I-01 (Unknown outcomes never forgotten): pending_unknown_commands tracks actual submitted
  (command_id, expected_battle_id, epoch) until verified reconciliation completes.
- I-02 (Protection states constrain transmission): single-writer active_command lease +
  pre-transmit re-check ensures no unstarted command can transmit once protected, and no
  second command C can enter while A is timing out or reconciling.
- I-03 (Unknown is never safe): enforced in C# BattleActionGate + fail-closed response checks.
- I-04 (Results bound to actual command): complete_command() validates dict/commandId/status
  types BEFORE returning anything to callers; mismatched or malformed responses never return ok.
- I-05 (Evidence over caller conclusions): strict exact-type checks with zero bool() coercion.

State is a pure derived property (impossible to desync):
  1. outstanding reservations          -> SAFE_STOP for a verified Phoenix refusal, otherwise RECONCILIATION_REQUIRED
  2. _safe_stop_reason non-None         -> SAFE_STOP
  3. pending_approval_id non-None       -> AWAITING_APPROVAL
  4. otherwise                          -> AUTONOMOUS
"""

import copy
import json
from dataclasses import replace
import threading
import time
from typing import Any, Callable, Dict, Optional, Set, Tuple
from draw_results import PURCHASE as DRAW_PURCHASE, SELECT as DRAW_SELECT
from draw_results import draw_fields, draw_purchase_is_current, payload_binding
from draw_results import selection_matches_purchase, verified_stage

# Preserve the established import surface for clients and offline receipt readers.
from bridge_control.requests import (
    normalize_payload_hash, make_state_version, _world_version_sequence, AuthorizedRequest,
    build_authorized_request, PendingUnknownCommand, InFlightCommand,
)
from bridge_control.outcomes import (
    KNOWN_TERMINAL_OK_STATUSES, KNOWN_TERMINAL_REJECT_STATUSES, UNKNOWN_OUTCOME_ERROR_CODES,
    SAFE_STOP_ERROR_CODES, ResultClassification, ClassifiedResult, STAT_UPGRADE_TYPES, PHOENIX_STOP,
)
from bridge_control.settlement import (
    _SETTLEMENT_PHASES, _DEFEAT_WITNESSES, _HANDOFF_COMMANDS, _KING_UNLOCK_PENDING,
    _SCRIPTED_VICTORY_EVIDENCE, _ENDGAME_WORLD_EVIDENCE, _SHARED_ENDGAME_WORLD_EVIDENCE,
    _ENDGAME_WORLD_CONTRACTS, _ENDGAME_WORLD_KINDS, _TRAVEL_EVIDENCE, _TRAVEL_INTERACTIONS,
    _WORLD_ACTION_SETTLEMENT_EVIDENCE, _STAGE_ROUTE_PHASES, _REWARD_PARTIAL_INVENTORY_FULL,
    _DIRECT_SETTLEMENT_EVIDENCE, _TURN_MODAL_EVIDENCE, _settlement_fingerprint,
    _settlement_window, _ready_battle_modal_receipt, _endgame_world_surface,
    _settlement_result, _valid_receipt_entries,
)
from bridge_control.results import (
    _draw_result, classify_command_result, classify_recorded_command_result,
    _factored_verification, is_later_outside_defeat_snapshot,
)
from bridge_control.reconciliation import (
    ALLOWED_RECONCILIATION_SOURCES, ALLOWED_DETERMINED_OUTCOMES, _party_mp_outcome,
    CommandOutcomeEvidence, ReconciliationReport,
)
from bridge_control.policy import (
    GovernanceState, EquipWriteCapabilityStatus, ActionRiskTier, GovernanceStateError,
    AUTO_ACTION_TYPES, CONFIRM_ACTION_TYPES, BATTLE_ACTION_TYPES, APPROVAL_BOUND_FIELDS,
    ApprovalBrief, ApprovalRecord, GateDecision,
)
from bridge_control.approvals import ApprovalWorkflow
from bridge_control.recovery import RecoveryWorkflow
from bridge_control.journal import ActionJournal


class CancelledBeforeSend(Exception):
    """Cancellation observed under the send lock, before the first action byte."""


class GovernanceGate(ApprovalWorkflow, RecoveryWorkflow):
    """Simplified single-source-of-truth safety & permission state machine."""

    def __init__(
        self,
        default_approval_ttl_s: float = 120.0,
        clock: Optional[Callable[[], float]] = None,
    ) -> None:
        self._lock = threading.RLock()
        self._clock: Callable[[], float] = clock if clock is not None else time.time
        self.default_approval_ttl_s: float = default_approval_ttl_s
        self.last_reconciliation: Optional[ReconciliationReport] = None
        self.pending_brief: Optional[ApprovalBrief] = None
        self.pending_approval_id: Optional[str] = None
        self._approvals: Dict[str, ApprovalRecord] = {}

        # Three orthogonal state facts + single-writer active_command lease.
        self.reconciliation_epoch: int = 0
        self.journal = None
        self.human_resolution = None
        self.pending_unknown_commands: Dict[str, PendingUnknownCommand] = {}
        self._partial_gift_modals = set()
        self.archived_history_unknown: Dict[str, Dict[str, Any]] = {}
        self._safe_stop_reason: Optional[str] = None
        self.active_command: Optional[InFlightCommand] = None
        self._lease_seq: int = 0
        self._optional_fingerprint = None
        self._draw_pending: Optional[Dict[str, Any]] = None
        self._scope_facts = {}
        self._partial_command = None
        self._draw_completed: Set[str] = set()

        # Client-server equip write-protection recovery tracking.
        self._equip_recovery_required: bool = False
        self.server_equip_write_blocked: Optional[bool] = None
        self.server_equip_reconciliation_reason: Optional[str] = None
        self.equip_capability_status: EquipWriteCapabilityStatus = EquipWriteCapabilityStatus.AVAILABLE

    _LOCAL_FACTS = ("_safe_stop_reason", "_partial_command", "_partial_gift_modals",
                    "_draw_completed", "archived_history_unknown", "_equip_recovery_required",
                    "server_equip_write_blocked", "server_equip_reconciliation_reason",
                    "equip_capability_status", "last_reconciliation")

    def _switch_scope(self, journal):
        if self.journal:
            self._scope_facts[self.journal.scope] = {k: getattr(self, k) for k in self._LOCAL_FACTS}
            defaults = GovernanceGate()
            facts = self._scope_facts.pop(journal.scope, {})
            for key in self._LOCAL_FACTS:
                setattr(self, key, facts.get(key, getattr(defaults, key)))
        self._invalidate_pending_approval()
        self._approvals.clear()
        self.human_resolution = None
        self.journal = journal
        self.reconciliation_epoch += 1

    @staticmethod
    def _draw_evidence(receipt):
        return dict(draw_fields(receipt), requestFingerprint=receipt["requestFingerprint"])

    def _load_draw(self):
        with self.journal.connection() as db:
            row = db.execute("SELECT evidence FROM draw_pending WHERE session=? AND slot=?",
                             self.journal.scope).fetchone()
        return json.loads(row[0]) if row else None

    def _finish_receipt(self, cid, classified, response):
        # The transition between the dispatch lock and Draw ownership is atomic.
        purchase = classified.kind == ResultClassification.DRAW_SELECTION_PENDING
        completed = classified.kind == ResultClassification.TERMINAL_OK and classified.reason == "COMPLETED"
        if not (purchase or completed):
            return self.journal.finish(cid)
        scope = self.journal.scope
        fields = draw_fields(response)
        with self.journal.connection() as db:
            if not db.execute("""UPDATE actions SET pending=NULL WHERE session=? AND slot=?
                                 AND id=? AND pending IS NOT NULL""", (*scope, cid)).rowcount:
                return False
            if purchase:
                db.execute("INSERT INTO draw_pending VALUES (?,?,?,?)",
                           (*scope, cid, json.dumps(self._draw_evidence(response))))
            else:
                db.execute("DELETE FROM draw_pending WHERE session=? AND slot=? AND purchase=?",
                           (*scope, fields["purchaseCommandId"]))
            db.execute("DELETE FROM action_steps WHERE session=? AND slot=? AND id=?", (*scope, cid))
        return True

    def _hold_phoenix(self, cid, response):
        # Keep the unique writer reservation continuously, including across a
        # crash. Only record_human_resolution may consume this pending row.
        journal = self.journal
        with journal.connection() as db:
            db.execute("BEGIN IMMEDIATE")
            row = db.execute("SELECT pending FROM actions WHERE session=? AND slot=? AND id=?",
                             (*journal.scope, cid)).fetchone()
            if not row or not row[0]:
                return False
            fields = json.loads(row[0])
            if ((fields["session_id"], fields["grant_slot"]) != journal.scope
                    or fields["command_id"] != cid or fields["command_type"] != response["commandType"]
                    or fields["request_fingerprint"] != response["requestFingerprint"]):
                return False
            fields["reason"] = PHOENIX_STOP
            record = PendingUnknownCommand(**fields)
            db.execute("UPDATE actions SET pending=? WHERE session=? AND slot=? AND id=?",
                       (json.dumps(fields), *journal.scope, cid))
        self._invalidate_pending_approval()
        self.pending_unknown_commands[cid] = record
        self.reconciliation_epoch = max(self.reconciliation_epoch, record.reconciliation_epoch)
        return True

    def bind_journal(self, session, slot):
        with self._lock:
            if self.active_command is not None:
                return
            if not self.journal or self.journal.scope != (session, slot):
                if not self.journal and self.pending_unknown_commands:
                    raise RuntimeError("Unscoped pending command")
                journal = ActionJournal(session, slot)
                with journal.connection() as db:
                    db.execute("""CREATE TABLE IF NOT EXISTS draw_pending (
                        session TEXT, slot TEXT, purchase TEXT, evidence TEXT,
                        PRIMARY KEY(session,slot))""")
                self._switch_scope(journal)
            self._draw_pending = self._load_draw()
            if (self._partial_command and self._safe_stop_reason == "DRAW_PARTIAL"
                    and self.journal.resolution(self._partial_command)):
                self._partial_command = None
                self._safe_stop_reason = "DRAW_SERVER_BLOCKED"
            latest = self.journal.resolution()
            if latest != self.human_resolution:
                self._invalidate_pending_approval()
                self.human_resolution = latest
                self.reconciliation_epoch += 1
            self.pending_unknown_commands = self.journal.pending()
            for record in self.pending_unknown_commands.values():
                self.reconciliation_epoch = max(self.reconciliation_epoch, record.reconciliation_epoch)
                self._invalidate_pending_approval()

    def reserve_action(self, scope, command_id, lease_token, draw_binding, expected_epoch=None, step_context=None):
        with self._lock:
            if not self.journal:
                return scope is None
            if self.journal.scope != scope or not self._matches_active_lease(command_id, lease_token):
                return False
            lease = self.active_command
            record = PendingUnknownCommand(
                command_id=command_id, expected_battle_id=lease.expected_battle_id,
                reconciliation_epoch=self.reconciliation_epoch + 1, reason="OUTCOME_UNKNOWN",
                command_type=lease.action_type, draw_binding=draw_binding,
                draw_purchase_id=self._draw_purchase_for(draw_binding),
                submitted_state_version=lease.submitted_state_version, payload_hash=lease.payload_hash,
                request_fingerprint=lease.request_fingerprint, modal_session_id=lease.modal_session_id,
                session_id=lease.session_id, grant_slot=scope[1])
            if self.journal.reserve(record, expected_epoch, step_context):
                # Another adapter may have completed a Draw between evaluation and reserve.
                if self._load_draw() == self._draw_pending:
                    return True
                self.journal.finish(command_id)
                return False
            self.pending_unknown_commands = self.journal.pending()
            return False

    def _clear_pending(self, command_id):
        if self.journal:
            self.journal.finish(command_id)
        del self.pending_unknown_commands[command_id]

    @property
    def state(self) -> GovernanceState:
        """Pure derived state: impossible to desync across protection and approval transitions."""
        with self._lock:
            if self.pending_unknown_commands:
                if all(p.reason == PHOENIX_STOP for p in self.pending_unknown_commands.values()):
                    return GovernanceState.SAFE_STOP
                return GovernanceState.RECONCILIATION_REQUIRED
            if self._safe_stop_reason is not None:
                return GovernanceState.SAFE_STOP
            if self.pending_approval_id is not None:
                return GovernanceState.AWAITING_APPROVAL
            return GovernanceState.AUTONOMOUS

    @property
    def last_stop_reason(self) -> Optional[str]:
        with self._lock:
            if self.pending_unknown_commands:
                latest = max(self.pending_unknown_commands.values(), key=lambda p: p.reconciliation_epoch)
                return latest.reason
            return self._safe_stop_reason

    @property
    def pending_unknown_command_ids(self) -> Set[str]:
        with self._lock:
            return set(self.pending_unknown_commands.keys())

    def _now(self) -> float:
        return float(self._clock())

    def _is_protected(self) -> bool:
        return bool(self.pending_unknown_commands) or (self._safe_stop_reason is not None)

    def get_pending_unknown(self, command_id: str) -> Optional[PendingUnknownCommand]:
        with self._lock:
            return self.pending_unknown_commands.get(command_id)

    # ==================== Single-Writer Command Lifecycle ====================

    def evaluate_action(
        self,
        action_type: str,
        payload: Optional[Dict[str, Any]] = None,
        observed_state_version: Optional[str] = None,
        approval_id: Optional[str] = None,
        brief: Optional[ApprovalBrief] = None,
        expected_battle_id: Optional[str] = None,
        expected_sequence: Optional[int] = None,
        expected_state_hash: Optional[str] = None,
        command_id: Optional[str] = None,
        timeout_ms: Optional[int] = None,
        acquire_lease: bool = False,
        expected_session_id: Optional[str] = None,
    ) -> GateDecision:
        with self._lock:
            t = self._now()

            if self.state == GovernanceState.RECONCILIATION_REQUIRED:
                return GateDecision(
                    allowed=False,
                    state=GovernanceState.RECONCILIATION_REQUIRED,
                    risk_tier=ActionRiskTier.CONFIRM,
                    reason=f"Blocked while gate is in RECONCILIATION_REQUIRED: {self.last_stop_reason}",
                    error_code="GOVERNANCE_RECONCILIATION_REQUIRED",
                )

            if self.state == GovernanceState.SAFE_STOP:
                return GateDecision(
                    allowed=False,
                    state=GovernanceState.SAFE_STOP,
                    risk_tier=ActionRiskTier.CONFIRM,
                    reason=f"Blocked while gate is in SAFE_STOP: {self.last_stop_reason}",
                    error_code="GOVERNANCE_SAFE_STOP",
                )

            binding = payload_binding(action_type, payload)
            pending_draw = self._draw_pending
            if pending_draw is not None:
                allowed_draw_choice = (
                    binding is not None and binding[0] == pending_draw["operationId"]
                    and binding[1] == pending_draw["candidateSetId"] and binding[3] == pending_draw["drawVersion"]
                    and any(c["candidateId"] == binding[2] for c in pending_draw["candidates"])
                )
                duplicate_purchase = action_type == DRAW_PURCHASE and command_id == pending_draw["purchaseCommandId"]
                if not allowed_draw_choice and not duplicate_purchase:
                    return GateDecision(False, self.state, ActionRiskTier.CONFIRM,
                                        "A Draw purchase is awaiting its bound candidate.", "DRAW_PENDING")
            elif binding is not None:
                return GateDecision(False, self.state, ActionRiskTier.CONFIRM,
                                    "Read and verify the Draw purchase before choosing.", "DRAW_PURCHASE_NOT_VERIFIED")

            # I-02: Single-writer lease prevents overlapping outbound commands.
            if acquire_lease and self.active_command is not None:
                return GateDecision(
                    allowed=False,
                    state=self.state,
                    risk_tier=ActionRiskTier.CONFIRM,
                    reason=f"Another command '{self.active_command.command_id}' is already in flight.",
                    error_code="COMMAND_IN_FLIGHT",
                )

            auth_req = build_authorized_request(
                action_type=action_type,
                expected_battle_id=expected_battle_id,
                expected_sequence=expected_sequence,
                expected_state_hash=expected_state_hash,
                payload=payload,
                command_id=command_id,
                timeout_ms=timeout_ms,
            )
            has_explicit_req_state = (
                expected_battle_id is not None
                or expected_sequence is not None
                or expected_state_hash is not None
            )
            if observed_state_version is not None and has_explicit_req_state:
                if observed_state_version != auth_req.derived_state_version:
                    return GateDecision(
                        allowed=False,
                        state=self.state,
                        risk_tier=ActionRiskTier.CONFIRM,
                        reason=f"Caller observed_state_version '{observed_state_version}' conflicts with final request state '{auth_req.derived_state_version}'.",
                        error_code="APPROVAL_STATE_OVERRIDE_REJECTED",
                        approval_id=self.pending_approval_id,
                    )
            eff_sv = auth_req.derived_state_version if has_explicit_req_state else (observed_state_version or "")

            if action_type == 'gift_item_confirm' and str(auth_req.payload.get('modalSessionId')) in self._partial_gift_modals:
                return GateDecision(False, self.state, ActionRiskTier.CONFIRM, 'Gift already partially credited.', 'DO_NOT_RETRY_SAME_INTENT')

            for entry in self.archived_history_unknown.values():
                if (entry.get("retryPolicy") == "DO_NOT_RETRY_SAME_INTENT"
                        and entry.get("commandType") == action_type
                        and entry.get("payloadHash") == auth_req.normalized_payload_hash
                        and "retryClearedReason" not in entry):
                    return GateDecision(False, self.state, ActionRiskTier.CONFIRM,
                                        f"Intent blocked by archived command '{entry['commandId']}'.",
                                        "GOVERNANCE_ARCHIVED_INTENT_BLOCKED")

            if self.pending_approval_id is not None:
                if approval_id:
                    dec = self._validate_and_consume_approval(approval_id, auth_req, eff_sv, t)
                    if dec.allowed and acquire_lease and command_id:
                        dec.lease_token = self._acquire_lease(auth_req, eff_sv, expected_session_id)
                    return dec
                return GateDecision(
                    allowed=False,
                    state=GovernanceState.AWAITING_APPROVAL,
                    risk_tier=ActionRiskTier.CONFIRM,
                    reason=f"Gate is AWAITING_APPROVAL for '{self.pending_approval_id}'; action '{action_type}' is blocked.",
                    error_code="GOVERNANCE_AWAITING_APPROVAL",
                    approval_brief=self.pending_brief,
                    approval_id=self.pending_approval_id,
                )

            if action_type in AUTO_ACTION_TYPES:
                tok = self._acquire_lease(auth_req, eff_sv, expected_session_id) if (acquire_lease and command_id) else None
                return GateDecision(
                    allowed=True,
                    state=GovernanceState.AUTONOMOUS,
                    risk_tier=ActionRiskTier.AUTO,
                    reason="Authorized AUTO action.",
                    lease_token=tok,
                )

            if action_type in CONFIRM_ACTION_TYPES:
                if approval_id:
                    dec = self._validate_and_consume_approval(approval_id, auth_req, eff_sv, t)
                    if dec.allowed and acquire_lease and command_id:
                        dec.lease_token = self._acquire_lease(auth_req, eff_sv, expected_session_id)
                    return dec

                rec = self.request_approval(
                    action_type=action_type,
                    payload=auth_req.payload,
                    observed_state_version=eff_sv,
                    brief=brief,
                    expected_battle_id=expected_battle_id,
                    expected_sequence=expected_sequence,
                    expected_state_hash=expected_state_hash,
                    command_id=command_id,
                    timeout_ms=timeout_ms,
                )
                return GateDecision(
                    allowed=False,
                    state=GovernanceState.AWAITING_APPROVAL,
                    risk_tier=ActionRiskTier.CONFIRM,
                    reason=f"High-risk action '{action_type}' requires explicit user confirmation.",
                    error_code="APPROVAL_REQUIRED",
                    approval_brief=brief,
                    approval_id=rec.approval_id,
                )

            self._invalidate_pending_approval()
            self._safe_stop_reason = f"UNCLASSIFIED_ACTION:{action_type}"
            return GateDecision(
                allowed=False,
                state=self.state,
                risk_tier=ActionRiskTier.CONFIRM,
                reason=f"Unknown action '{action_type}' triggered SAFE_STOP.",
                error_code="UNCLASSIFIED_ACTION",
            )

    def _acquire_lease(self, request: AuthorizedRequest, state_version: str, session_id: Optional[str] = None) -> int:
        assert request.command_id is not None
        self._lease_seq += 1
        tok = self._lease_seq
        fingerprint = _settlement_fingerprint(request, journal=self.journal is not None)
        # Old, unjournaled routes do not require a fingerprint in history. Still
        # compare one when returned with the live response to a bound request.
        self._optional_fingerprint = (_settlement_fingerprint(request, journal=True)
                                      if fingerprint is None and request.expected_sequence is not None else None)
        self.active_command = InFlightCommand(
            command_id=request.command_id,
            expected_battle_id=request.expected_battle_id,
            action_type=request.action_type,
            issued_epoch=self.reconciliation_epoch,
            lease_token=tok,
            submitted_state_version=state_version,
            request_fingerprint=fingerprint,
            modal_session_id=request.payload.get("modalSessionId"),
            session_id=session_id,
            payload_hash=request.normalized_payload_hash,
        )
        return tok

    def _matches_active_lease(self, command_id: str, lease_token: Optional[int]) -> bool:
        cmd = self.active_command
        if cmd is None or cmd.command_id != command_id:
            return False
        if lease_token is not None and cmd.lease_token != lease_token:
            return False
        return True

    def can_transmit(self, command_id: str, lease_token: Optional[int] = None) -> bool:
        """I-02: Re-verify send eligibility immediately before wire write.

        If a protection state activated before transmission started, revoke lease and return False.
        """
        with self._lock:
            if not self._matches_active_lease(command_id, lease_token):
                return False
            cmd = self.active_command
            assert cmd is not None
            if self._is_protected() or cmd.issued_epoch != self.reconciliation_epoch:
                self.active_command = None
                return False
            return True

    def transmit_if_permitted(
        self,
        command_id: str,
        send_fn: Callable[[], None],
        lease_token: Optional[int] = None,
        interrupted: Optional[Callable[[], bool]] = None,
    ) -> bool:
        """HF5-02: Linearize send-eligibility check and wire write under a single lock section.

        No concurrent thread can enter a protected state between permission check and request write.
        If send_fn raises, the exception propagates with the caller responsible for marking unknown.
        """
        with self._lock:
            if not self._matches_active_lease(command_id, lease_token):
                return False
            cmd = self.active_command
            assert cmd is not None
            if self._is_protected() or cmd.issued_epoch != self.reconciliation_epoch:
                self.active_command = None
                return False
            if interrupted is not None:
                try:
                    cancelled = interrupted()
                except Exception as exc:
                    self.active_command = None
                    raise CancelledBeforeSend from exc
                if cancelled:
                    self.active_command = None
                    raise CancelledBeforeSend
            send_fn()
            return True

    def release_lease_if_held(self, command_id: str, lease_token: Optional[int] = None) -> None:
        """HF5-01 & E004-HF3: Release ONLY the exact lease instance owned by this caller (by lease_token)."""
        with self._lock:
            if self._matches_active_lease(command_id, lease_token):
                self.active_command = None

    def _register_unknown_outcome(
        self,
        submitted_command_id: Optional[str],
        submitted_battle_id: Optional[str],
        response_command_id: Optional[str],
        reason: str,
        command_type: Optional[str] = None,
        draw_binding: Optional[Tuple[str, ...]] = None,
        draw_purchase_id: Optional[str] = None,
        lease: Optional[InFlightCommand] = None,
    ) -> str:
        self._invalidate_pending_approval()
        self.reconciliation_epoch += 1
        if isinstance(submitted_command_id, str) and submitted_command_id.strip():
            cid = submitted_command_id.strip()
        elif isinstance(response_command_id, str) and response_command_id.strip():
            cid = response_command_id.strip()
        else:
            cid = f"unknown_epoch_{self.reconciliation_epoch}"

        existing = self.pending_unknown_commands.get(cid)
        if existing is not None:
            self.pending_unknown_commands[cid] = replace(
                existing, reconciliation_epoch=self.reconciliation_epoch, reason=reason,
            )
            return cid
        self.pending_unknown_commands[cid] = PendingUnknownCommand(
            command_id=cid,
            expected_battle_id=lease.expected_battle_id if lease is not None else submitted_battle_id,
            reconciliation_epoch=self.reconciliation_epoch,
            reason=reason,
            command_type=lease.action_type if lease is not None else command_type,
            draw_binding=draw_binding,
            draw_purchase_id=draw_purchase_id,
            submitted_state_version=lease.submitted_state_version if lease is not None else None,
            request_fingerprint=lease.request_fingerprint if lease else None,
            modal_session_id=lease.modal_session_id if lease else None,
            session_id=lease.session_id if lease else None,
            grant_slot=self.journal.scope[1] if self.journal else None,
            payload_hash=lease.payload_hash if lease is not None else None,
        )
        return cid

    def mark_transport_unknown(
        self,
        command_id: str,
        expected_battle_id: Optional[str],
        reason: str,
        lease_token: Optional[int] = None,
        draw_binding: Optional[Tuple[str, ...]] = None,
    ) -> GovernanceState:
        """I-01 & I-02: Lock RECONCILIATION_REQUIRED FIRST, then release active_command lease.

        Guarantees no concurrent command C can slip in while A's read-only reconciliation runs.
        """
        with self._lock:
            lease = self.active_command if self._matches_active_lease(command_id, lease_token) else None
            self._register_unknown_outcome(
                command_id, expected_battle_id, None, reason,
                draw_binding=draw_binding, draw_purchase_id=self._draw_purchase_for(draw_binding),
                lease=lease,
            )
            if lease is not None:
                self.active_command = None
            return self.state

    def _draw_purchase_for(self, binding: Optional[Tuple[str, ...]]) -> Optional[str]:
        if binding is not None and self._draw_pending is not None:
            return self._draw_pending["purchaseCommandId"]
        return None

    def _draw_continuation_matches(self, classification: ClassifiedResult, response: Any,
                                   binding: Optional[Tuple[str, ...]]) -> bool:
        if binding is None or classification.kind not in (ResultClassification.TERMINAL_OK, ResultClassification.SAFE_STOP):
            return True
        return selection_matches_purchase(response, self._draw_pending)

    def _record_draw_stage(self, classified: ClassifiedResult, response: Dict[str, Any],
                           from_history: bool = False) -> None:
        fields = draw_fields(response)
        if not isinstance(fields, dict):
            return
        if classified.kind == ResultClassification.DRAW_SELECTION_PENDING:
            if (fields["operationId"] not in self._draw_completed
                    and (from_history or response.get("duplicate") is False)):
                self._draw_pending = copy.deepcopy(self._draw_evidence(response))
        elif classified.kind == ResultClassification.TERMINAL_OK and classified.reason == "COMPLETED":
            self._draw_completed.add(fields["operationId"])
            if self._draw_pending is not None and self._draw_pending["operationId"] == fields["operationId"]:
                self._draw_pending = None

    def adopt_draw_purchase(self, purchase: Dict[str, Any], command_id: str, world: Dict[str, Any]) -> bool:
        """Rebind after a client restart only with both a valid history receipt and a currently owned window."""
        with self._lock:
            if (self.active_command is not None or self.pending_unknown_commands
                    or self._safe_stop_reason not in (None, "DRAW_SERVER_BLOCKED")
                    or not isinstance(world, dict)):
                return False
            classified = classify_command_result(purchase, command_id, 200, expected_command_type=DRAW_PURCHASE)
            if (classified.kind != ResultClassification.DRAW_SELECTION_PENDING
                    or not draw_purchase_is_current(purchase, world)
                    or world["writeProtection"].get("drawRecoveryRequired") is True
                    or draw_fields(purchase)["operationId"] in self._draw_completed):
                return False
            fields = self._draw_evidence(purchase)
            if self.journal:
                if (fields["sessionId"] != self.journal.scope[0] or self.journal.ambiguous(command_id)
                        or purchase.get("sessionId", fields["sessionId"]) != fields["sessionId"]
                        or purchase.get("writeSlot", self.journal.scope[1]) != self.journal.scope[1]
                        or not self._world_in_scope(world)):
                    return False
                with self.journal.connection() as db:
                    db.execute("BEGIN IMMEDIATE")
                    if db.execute("SELECT 1 FROM actions WHERE session=? AND slot=? AND pending IS NOT NULL",
                                  self.journal.scope).fetchone():
                        return False
                    db.execute("INSERT OR IGNORE INTO draw_pending VALUES (?,?,?,?)",
                               (*self.journal.scope, command_id, json.dumps(fields)))
                if self._load_draw() != fields:
                    return False
            self._safe_stop_reason = None
            self._record_draw_stage(classified, purchase, from_history=True)
            return True

    def _world_in_scope(self, world):
        session, slot = self.journal.scope
        active = world.get("activeSaveSlot")
        return (world.get("sessionId") == session and isinstance(active, dict)
                and active.get("slotName") == slot and type(active.get("index")) is int
                and active["index"] == int(slot[4:]) - 1)

    def recover_selection_binding(self, pending, purchase, result, world):
        """Reconstruct a lost chooser without pretending the window is still open."""
        with self._lock:
            if (not self.journal or not self._world_in_scope(world)
                    or self.get_pending_unknown(pending.command_id) != pending
                    or not pending.draw_purchase_id or self.journal.ambiguous(pending.draw_purchase_id)
                    or not isinstance(purchase, dict)
                    or purchase.get("writeSlot", pending.grant_slot) != pending.grant_slot):
                return False
            classified = classify_command_result(
                purchase, pending.draw_purchase_id, 200, expected_command_type=DRAW_PURCHASE,
                expected_session_id=pending.session_id)
            if (classified.kind != ResultClassification.DRAW_SELECTION_PENDING
                    or not selection_matches_purchase(result, draw_fields(purchase))):
                return False
            evidence = self._draw_evidence(purchase)
            if self._draw_pending is not None and self._draw_pending != evidence:
                return False
            self._draw_pending = evidence
            return True

    def observe_draw_world(self, world):
        with self._lock:
            if (not self.journal or self.active_command or self.pending_unknown_commands
                    or not self._world_in_scope(world)):
                return
            protection = world.get("writeProtection")
            if not isinstance(protection, dict):
                return
            if protection.get("drawWriteBlocked") is True or protection.get("drawRecoveryRequired") is True:
                if (not self._safe_stop_reason
                        and (not self._draw_pending or protection.get("drawRecoveryRequired") is True)):
                    self._safe_stop_reason = "DRAW_SERVER_BLOCKED"
                return
            if (protection.get("drawWriteBlocked") is not False or protection.get("draw") is not None
                    or world.get("selectSkill") is not None or world.get("sceneMode") not in ("overworld", "char_stat")
                    or type(world.get("sequence")) is not int or not world.get("stateHash")
                    or world["stateHash"] == "hash_err"):
                return
            if self._safe_stop_reason == "DRAW_SERVER_BLOCKED":
                self._safe_stop_reason = None
            fields = self._draw_pending
            if fields and world["sequence"] > fields["evidenceSequence"]:
                with self.journal.connection() as db:
                    db.execute("""DELETE FROM draw_pending WHERE session=? AND slot=? AND purchase=?
                        AND NOT EXISTS (SELECT 1 FROM actions WHERE session=? AND slot=? AND pending IS NOT NULL)""",
                        (*self.journal.scope, fields["purchaseCommandId"], *self.journal.scope))
                self._draw_pending = self._load_draw()

    def finish_after_send(self, cid, token, binding=None, classified=None, response=None):
        with self._lock:
            try:
                if classified and classified.reason == PHOENIX_STOP:
                    finished = self._hold_phoenix(cid, response)
                else:
                    finished = (self._finish_receipt(cid, classified, response) if classified is not None
                                else self.journal.finish(cid))
                if finished:
                    return True
            except Exception:
                # No more database calls here. The committed reservation protects other writers.
                pass
            self.mark_transport_unknown(cid, None, "JOURNAL_FINISH_FAILED", token, binding)
            return False

    def complete_command(
        self,
        command_id: str,
        command_type: str,
        expected_battle_id: Optional[str],
        http_status: int,
        response_body: Any,
        lease_token: Optional[int] = None,
        draw_binding: Optional[Tuple[str, ...]] = None,
    ) -> Tuple[int, Dict[str, Any]]:
        """I-04 & HF5-04: Validate response identity & types via unified classifier BEFORE returning."""
        with self._lock:
            try:
                lease = self.active_command if self._matches_active_lease(command_id, lease_token) else None
                fingerprint = lease.request_fingerprint if lease else None
                if lease and not self.journal and isinstance(response_body, dict):
                    if "requestFingerprint" in response_body:
                        fingerprint = fingerprint or self._optional_fingerprint
                    elif "verification" not in response_body:
                        fingerprint = None  # Legacy bare acknowledgement.
                classified = classify_command_result(
                    response_body,
                    expected_command_id=command_id,
                    http_status=http_status,
                    require_command_id=True,
                    expected_command_type=command_type,
                    expected_fingerprint=fingerprint,
                    expected_modal=lease.modal_session_id if lease else None,
                    expected_battle_id=expected_battle_id,
                    expected_session_id=lease.session_id if lease else None,
                    submitted_state_version=lease.submitted_state_version if lease else None,
                    expected_payload_hash=lease.payload_hash if lease else None,
                    expected_draw_binding=draw_binding,
                    expected_draw_purchase_id=self._draw_purchase_for(draw_binding),
                )
                if not self._draw_continuation_matches(classified, response_body, draw_binding):
                    classified = ClassifiedResult(
                        ResultClassification.UNKNOWN, "DRAW_PURCHASE_EVIDENCE_MISMATCH",
                        "DRAW_PURCHASE_EVIDENCE_MISMATCH", command_id, 502,
                        "Draw selection did not match the verified purchase.",
                    )
                equip_err_codes = {
                    "EQUIP_COMPENSATION_FAILED",
                    "EQUIP_OUTCOME_UNKNOWN",
                    "EQUIP_EFFECT_PENDING",
                    "EQUIP_RECONCILIATION_REQUIRED",
                    "EQUIP_INTEGRITY_NOT_RESTORED",
                }
                if isinstance(response_body, dict):
                    resp_ec = response_body.get("errorCode")
                    if (command_type == "equip_inventory_item" and classified.kind == ResultClassification.UNKNOWN) or (
                        type(resp_ec) is str and resp_ec in equip_err_codes
                    ):
                        self._equip_recovery_required = True
                        if resp_ec in (
                            "EQUIP_COMPENSATION_FAILED",
                            "EQUIP_EFFECT_PENDING",
                            "EQUIP_RECONCILIATION_REQUIRED",
                            "EQUIP_INTEGRITY_NOT_RESTORED",
                        ):
                            self.server_equip_write_blocked = True
                            msg = response_body.get("message")
                            if type(msg) is str and msg.strip():
                                self.server_equip_reconciliation_reason = msg
                            if self.last_reconciliation is not None and not self.pending_unknown_commands:
                                self.equip_capability_status = EquipWriteCapabilityStatus.EVIDENCE_RECORDED_SERVER_STILL_BLOCKED
                            else:
                                self.equip_capability_status = EquipWriteCapabilityStatus.SERVER_WRITE_BLOCKED
                    ws = response_body.get("worldSnapshot")
                    if isinstance(ws, dict) and isinstance(ws.get("writeProtection"), dict):
                        self.observe_server_write_protection(ws.get("writeProtection"))

                if classified.kind == ResultClassification.UNKNOWN:
                    self._register_unknown_outcome(
                        command_id,
                        expected_battle_id,
                        classified.response_command_id,
                        classified.reason,
                        command_type=command_type,
                        draw_binding=draw_binding,
                        draw_purchase_id=self._draw_purchase_for(draw_binding),
                        lease=self.active_command if self._matches_active_lease(command_id, lease_token) else None,
                    )
                    if classified.sanitize_message is not None:
                        out_http = classified.http_status_override if classified.http_status_override is not None else 502
                        return out_http, self._sanitized_unknown(
                            command_id,
                            command_type,
                            classified.error_code or "OUTCOME_UNKNOWN",
                            classified.sanitize_message,
                        )
                    return http_status, response_body

                # A partial effect can stop this gate without resolving the shared unknown.
                if lease and self.journal and response_body.get("status") != "OUTCOME_UNKNOWN":
                    if not self.finish_after_send(command_id, lease_token, draw_binding, classified, response_body):
                        return http_status, response_body
                    if classified.reason == PHOENIX_STOP:
                        return http_status, response_body
                if classified.kind == ResultClassification.SAFE_STOP:
                    if classified.error_code == "GIFT_CLAIM_UNVERIFIED" and self.active_command:
                        self._partial_gift_modals.add(self.active_command.modal_session_id)
                    self._invalidate_pending_approval()
                    self._safe_stop_reason = classified.reason
                    if classified.reason == "DRAW_PARTIAL":
                        self._partial_command = command_id
                    return http_status, response_body

                if isinstance(response_body, dict):
                    self._record_draw_stage(classified, response_body)
                return http_status, response_body
            finally:
                if self._matches_active_lease(command_id, lease_token):
                    self.active_command = None

    @staticmethod
    def _sanitized_unknown(command_id: str, command_type: str, error_code: str, message: str) -> Dict[str, Any]:
        return {
            "protocolVersion": 1,
            "commandId": command_id,
            "commandType": command_type,
            "status": "OUTCOME_UNKNOWN",
            "ok": False,
            "errorCode": error_code,
            "message": message,
            "retryable": False,
            "retryRequiresNewCommandId": False,
        }

    def observe_command_result(
        self,
        result: Any,
        submitted_command_id: Optional[str] = None,
        submitted_battle_id: Optional[str] = None,
        http_status: Optional[int] = None,
    ) -> GovernanceState:
        """Direct result observation helper using unified HF5-04 classifier."""
        with self._lock:
            lease = self.active_command if self._matches_active_lease(submitted_command_id, None) else None
            if not isinstance(result, dict) or len(result) == 0:
                if submitted_command_id:
                    self._register_unknown_outcome(submitted_command_id, submitted_battle_id, None,
                                                   "MALFORMED_OR_EMPTY_COMMAND_RESULT", lease=lease)
                else:
                    self._invalidate_pending_approval()
                    self._safe_stop_reason = "MALFORMED_OR_EMPTY_COMMAND_RESULT"
                return self.state

            classified = classify_command_result(
                result,
                expected_command_id=submitted_command_id,
                http_status=http_status,
                require_command_id=lease is not None,
                expected_command_type=lease.action_type if lease else None,
                expected_fingerprint=lease.request_fingerprint if lease else None,
                expected_modal=lease.modal_session_id if lease else None,
                expected_battle_id=lease.expected_battle_id if lease else submitted_battle_id,
                expected_session_id=lease.session_id if lease else None,
                submitted_state_version=lease.submitted_state_version if lease else None,
                expected_payload_hash=lease.payload_hash if lease else None,
            )
            if classified.kind == ResultClassification.UNKNOWN:
                self._register_unknown_outcome(
                    submitted_command_id,
                    submitted_battle_id,
                    classified.response_command_id,
                    classified.reason,
                    lease=lease,
                )
                return self.state
            if classified.kind == ResultClassification.SAFE_STOP:
                if lease and self.journal and classified.reason == PHOENIX_STOP:
                    self.finish_after_send(lease.command_id, lease.lease_token, classified=classified, response=result)
                    return self.state
                if classified.error_code == "GIFT_CLAIM_UNVERIFIED" and lease:
                    self._partial_gift_modals.add(lease.modal_session_id)
                self._invalidate_pending_approval()
                self._safe_stop_reason = classified.reason
                return self.state
            return self.state
