import copy
from typing import Any, Dict, Optional
import uuid
from bridge_control.requests import AuthorizedRequest, build_authorized_request
from bridge_control.policy import (
    ActionRiskTier, GovernanceStateError, ApprovalBrief, ApprovalRecord, GateDecision,
)


class ApprovalWorkflow:
    """Operations on the owning GovernanceGate. Use its single lock and state."""

    def _invalidate_pending_approval(self) -> None:
        aid = self.pending_approval_id
        if aid:
            rec = self._approvals.get(aid)
            if rec is not None and not rec.used and rec.decision in ("PENDING", "APPROVED"):
                rec.decision = "CANCELLED"
        self.pending_approval_id = None
        self.pending_brief = None

    def get_approval(self, approval_id: str) -> Optional[ApprovalRecord]:
        with self._lock:
            return self._approvals.get(approval_id)

    # ==================== Approval Workflow ====================

    def request_approval(
        self,
        action_type: str,
        payload: Optional[Dict[str, Any]] = None,
        observed_state_version: Optional[str] = None,
        brief: Optional[ApprovalBrief] = None,
        ttl_s: Optional[float] = None,
        expected_battle_id: Optional[str] = None,
        expected_sequence: Optional[int] = None,
        expected_state_hash: Optional[str] = None,
        command_id: Optional[str] = None,
        timeout_ms: Optional[int] = None,
    ) -> ApprovalRecord:
        with self._lock:
            if self._is_protected():
                raise GovernanceStateError(
                    f"Cannot request approval while gate is in protected state {self.state.value}: {self.last_stop_reason}"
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
                    raise ValueError(
                        f"observed_state_version '{observed_state_version}' conflicts with request state '{auth_req.derived_state_version}'"
                    )
            eff_sv = auth_req.derived_state_version if has_explicit_req_state else (observed_state_version or "")

            t = self._now()
            eff_ttl = self.default_approval_ttl_s if ttl_s is None else float(ttl_s)
            aid = f"apr-{uuid.uuid4().hex[:12]}"
            record = ApprovalRecord(
                approval_id=aid,
                action_type=auth_req.action_type,
                command_id=auth_req.command_id,
                timeout_ms=auth_req.timeout_ms,
                expected_battle_id=auth_req.expected_battle_id,
                expected_sequence=auth_req.expected_sequence,
                expected_state_hash=auth_req.expected_state_hash,
                bound_payload=copy.deepcopy(auth_req.payload),
                normalized_payload_hash=auth_req.normalized_payload_hash,
                normalized_request_hash=auth_req.normalized_request_hash,
                observed_state_version=eff_sv,
                created_at=t,
                expires_at=t + eff_ttl,
                used=False,
                decision="PENDING",
                brief=brief,
            )
            self._approvals[aid] = record
            self.pending_approval_id = aid
            self.pending_brief = brief
            return record

    def approve(self, approval_id: str) -> ApprovalRecord:
        with self._lock:
            if self._is_protected():
                raise GovernanceStateError(
                    f"Cannot approve '{approval_id}' while gate is in protected state {self.state.value}: {self.last_stop_reason}"
                )
            t = self._now()
            record = self._approvals.get(approval_id)
            if record is None:
                raise KeyError(f"Unknown approval_id: {approval_id}")
            if record.used or record.decision == "CONSUMED":
                raise ValueError(f"Approval already consumed: {approval_id}")
            if record.decision in ("CANCELLED", "REJECTED"):
                raise ValueError(f"Approval already {record.decision}: {approval_id}")
            if t > record.expires_at:
                record.decision = "EXPIRED"
                raise ValueError(f"Approval expired: {approval_id}")
            record.decision = "APPROVED"
            return record

    def approve_pending_approval(self) -> ApprovalRecord:
        with self._lock:
            if self._is_protected():
                raise GovernanceStateError(
                    f"Cannot approve pending approval while gate is in protected state {self.state.value}: {self.last_stop_reason}"
                )
            if not self.pending_approval_id:
                raise ValueError("No pending approval to approve.")
            return self.approve(self.pending_approval_id)

    def cancel_pending_approval(self, reason: str = "CANCELLED") -> Optional[ApprovalRecord]:
        with self._lock:
            if self._is_protected():
                raise GovernanceStateError(
                    f"Cannot cancel approval while gate is in protected state {self.state.value}: {self.last_stop_reason}"
                )
            aid = self.pending_approval_id
            record = self._approvals.get(aid) if aid else None
            if record is not None and not record.used:
                record.decision = "REJECTED" if reason == "REJECTED" else "CANCELLED"
            self.pending_approval_id = None
            self.pending_brief = None
            return record

    def _validate_and_consume_approval(
        self,
        approval_id: str,
        auth_req: AuthorizedRequest,
        effective_state_version: str,
        now: float,
    ) -> GateDecision:
        record = self._approvals.get(approval_id)
        if record is None:
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, f"Approval '{approval_id}' does not exist.", "APPROVAL_NOT_FOUND", approval_id=self.pending_approval_id)
        if record.used or record.decision == "CONSUMED":
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, f"Approval '{approval_id}' already consumed.", "APPROVAL_ALREADY_USED", approval_id=self.pending_approval_id)
        if now > record.expires_at or record.decision == "EXPIRED":
            record.decision = "EXPIRED"
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, f"Approval '{approval_id}' expired.", "APPROVAL_EXPIRED", approval_id=self.pending_approval_id)
        if record.decision != "APPROVED":
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, f"Approval '{approval_id}' not approved.", "APPROVAL_NOT_APPROVED", approval_id=self.pending_approval_id)
        if self.pending_approval_id is not None and record.approval_id != self.pending_approval_id:
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, f"Approval '{approval_id}' is not active.", "APPROVAL_NOT_ACTIVE", approval_id=self.pending_approval_id)

        if record.action_type != auth_req.action_type:
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, "Action mismatch.", "APPROVAL_ACTION_MISMATCH", approval_id=self.pending_approval_id)
        if record.command_id != auth_req.command_id:
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, "commandId mismatch.", "APPROVAL_COMMAND_ID_MISMATCH", approval_id=self.pending_approval_id)
        if record.timeout_ms != auth_req.timeout_ms:
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, "timeoutMs mismatch.", "APPROVAL_TIMEOUT_MISMATCH", approval_id=self.pending_approval_id)
        if record.expected_battle_id != auth_req.expected_battle_id:
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, "battleId mismatch.", "APPROVAL_BATTLE_MISMATCH", approval_id=self.pending_approval_id)
        if record.expected_sequence != auth_req.expected_sequence:
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, "sequence mismatch.", "APPROVAL_SEQUENCE_MISMATCH", approval_id=self.pending_approval_id)
        if record.expected_state_hash != auth_req.expected_state_hash:
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, "stateHash mismatch.", "APPROVAL_STATE_HASH_MISMATCH", approval_id=self.pending_approval_id)
        if record.bound_payload != auth_req.payload or record.normalized_payload_hash != auth_req.normalized_payload_hash:
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, "Payload mismatch.", "APPROVAL_PAYLOAD_MISMATCH", approval_id=self.pending_approval_id)
        if record.observed_state_version != effective_state_version:
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, "State version mismatch.", "APPROVAL_STATE_MISMATCH", approval_id=self.pending_approval_id)
        if record.normalized_request_hash != auth_req.normalized_request_hash:
            return GateDecision(False, self.state, ActionRiskTier.CONFIRM, "Canonical request hash mismatch.", "APPROVAL_REQUEST_MISMATCH", approval_id=self.pending_approval_id)

        record.used = True
        record.decision = "CONSUMED"
        self.pending_approval_id = None
        self.pending_brief = None
        return GateDecision(
            allowed=True,
            state=self.state,
            risk_tier=ActionRiskTier.CONFIRM,
            reason=f"Approved transaction '{approval_id}' verified and consumed.",
            approval_id=approval_id,
        )
