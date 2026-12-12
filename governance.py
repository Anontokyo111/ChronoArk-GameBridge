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
  1. pending_unknown_commands non-empty -> RECONCILIATION_REQUIRED
  2. _safe_stop_reason non-None         -> SAFE_STOP
  3. pending_approval_id non-None       -> AWAITING_APPROVAL
  4. otherwise                          -> AUTONOMOUS
"""

import copy
from dataclasses import dataclass, replace
from enum import Enum
import threading
import time
from typing import Any, Callable, Dict, Optional, Set, Tuple
import uuid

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
    SAFE_STOP_ERROR_CODES, ResultClassification, ClassifiedResult, STAT_UPGRADE_TYPES,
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


class GovernanceState(str, Enum):
    AUTONOMOUS = "AUTONOMOUS"
    AWAITING_APPROVAL = "AWAITING_APPROVAL"
    SAFE_STOP = "SAFE_STOP"
    RECONCILIATION_REQUIRED = "RECONCILIATION_REQUIRED"


class EquipWriteCapabilityStatus(str, Enum):
    """Explicit client-server separation for equipment write recovery after compensation failures."""

    AVAILABLE = "AVAILABLE"
    SERVER_WRITE_BLOCKED = "SERVER_WRITE_BLOCKED"
    EVIDENCE_RECORDED_SERVER_UNVERIFIED = "EVIDENCE_RECORDED_SERVER_UNVERIFIED"
    EVIDENCE_RECORDED_SERVER_STILL_BLOCKED = "EVIDENCE_RECORDED_SERVER_STILL_BLOCKED"
    VERIFIED_RESTORED = "VERIFIED_RESTORED"


class ActionRiskTier(str, Enum):
    AUTO = "AUTO"
    CONFIRM = "CONFIRM"


class GovernanceStateError(RuntimeError):
    """Raised when an approval workflow operation is attempted in a locked protection state."""


AUTO_ACTION_TYPES: Set[str] = {
    "play_card",
    "end_turn",
    "select_modal_skill",
    "wait_turn",
    "use_fixed_ability",
    "exchange_card",
    "use_battle_item",
    "close_char_stat",
    "overworld_move",
    "overworld_move_direction",
    "overworld_move_tile",
    "overworld_teleport_tile",
    "overworld_open_map",
    "overworld_close_map",
    "overworld_map_fast_travel",
    "overworld_interact_nearby",
    "overworld_interact_tile",
    "overworld_next_stage",
    "overworld_open_boss_door",
    "use_inventory_item",
    "identify_item_select",
    "midas_scroll_select",
    "equip_inventory_item",
    "equip_reconcile_verify",
    "discard_inventory_item",
    "open_char_stat",
    "char_stat_select_char",
    "char_stat_set_fixed_skill",
    "char_stat_forget_skill",
    "char_stat_level_up",
    "char_stat_upgrade_mp",
    "char_stat_upgrade_draw",
    "char_stat_close",
    "gift_item_confirm",
    "reward_claim_all",
    "reward_claim_item",
    "reward_close",
    "store_open_buy",
    "store_show_identify",
    "store_show_shelf",
    "store_buy_item",
    "store_close",
    "relic_display_open",
    "relic_install",
    "relic_remove",
    "relic_display_close",
    "bloody_mist_continue",
    "camp_vending_open",
    "endgame_necklace_open",
    "camp_open",
    "camp_next_stage",
    "camp_use_item",
    "camp_item_select",
    "camp_heal",
    "camp_recruit",
    "camp_recruit_select",
    "camp_enforce",
    "camp_anvil",
    "camp_anvil_stage",
    "camp_anvil_combine",
    "camp_leave",
    "field_event_choose",
    "field_event_reroll",
    "event_choose",
    "event_take_item",
    "event_stage_item",
    "event_close",
    "select_button_click",
    "world_select_skill",
    "world_select_item",
    "world_select_enforce",
    "world_cancel_ui",
    "dialogue_advance",
    "dialogue_skip",
    "dialogue_stop_skip",
    "dialogue_choose",
    "intro_continue",
    "title_open_saves",
    "title_start_game",
    "keep_playing_continue",
    "keep_playing_cancel",
    "save_slot_select",
    "ui_click_button",
    "ark_start_run",
    "field_interact_object",
    "mode_select",
    "pre_run_toggle_char",
    "pre_run_random_select",
    "pre_run_toggle_difficulty",
    "pre_run_toggle_mode",
    "pre_run_start",
    "skin_skill_confirm",
    "skin_skill_select",
    "result_continue",
}

CONFIRM_ACTION_TYPES: Set[str] = {
    "blood_mist_upgrade",
    "camp_blood_mist",
    "bloody_mist_apply",
    "camp_red_wilderness_open",
    "special_boss_challenge",
    "crimson_wilderness_commit",
    "white_graveyard_special",
    "true_ending_choice",
    "endgame_necklace_submit",
    "endgame_master_portal_enter",
    "endgame_ending_choose",
    "irreversible_high_risk",
}

BATTLE_ACTION_TYPES: Set[str] = {
    "play_card",
    "end_turn",
    "select_modal_skill",
    "wait_turn",
    "use_fixed_ability",
    "exchange_card",
    "use_battle_item",
}

APPROVAL_BOUND_FIELDS = (
    "commandType",
    "commandId",
    "timeoutMs",
    "expectedBattleId",
    "expectedSequence",
    "expectedStateHash",
    "payload",
)


@dataclass
class ApprovalBrief:
    action_type: str
    party_summary: str
    resources_summary: str
    route_summary: str
    prerequisites: str
    expected_reward: str
    expected_cost: str
    failure_risk: str
    knowledge_confidence: str
    recommendation: str


@dataclass
class ApprovalRecord:
    approval_id: str
    action_type: str
    command_id: Optional[str]
    timeout_ms: Optional[int]
    expected_battle_id: Optional[str]
    expected_sequence: Optional[int]
    expected_state_hash: Optional[str]
    bound_payload: Dict[str, Any]
    normalized_payload_hash: str
    normalized_request_hash: str
    observed_state_version: str
    created_at: float
    expires_at: float
    used: bool = False
    decision: str = "PENDING"
    brief: Optional[ApprovalBrief] = None


@dataclass
class GateDecision:
    allowed: bool
    state: GovernanceState
    risk_tier: ActionRiskTier
    reason: str
    error_code: Optional[str] = None
    approval_brief: Optional[ApprovalBrief] = None
    approval_id: Optional[str] = None
    lease_token: Optional[int] = None


class GovernanceGate:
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
        self.pending_unknown_commands: Dict[str, PendingUnknownCommand] = {}
        self._partial_gift_modals = set()
        self.archived_history_unknown: Dict[str, Dict[str, Any]] = {}
        self._safe_stop_reason: Optional[str] = None
        self.active_command: Optional[InFlightCommand] = None
        self._lease_seq: int = 0
        self._draw_pending: Optional[Dict[str, Any]] = None
        self._draw_completed: Set[str] = set()

        # Client-server equip write-protection recovery tracking.
        self._equip_recovery_required: bool = False
        self.server_equip_write_blocked: Optional[bool] = None
        self.server_equip_reconciliation_reason: Optional[str] = None
        self.equip_capability_status: EquipWriteCapabilityStatus = EquipWriteCapabilityStatus.AVAILABLE

    @property
    def state(self) -> GovernanceState:
        """Pure derived state: impossible to desync across protection and approval transitions."""
        with self._lock:
            if self.pending_unknown_commands:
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

    def get_pending_unknown(self, command_id: str) -> Optional[PendingUnknownCommand]:
        with self._lock:
            return self.pending_unknown_commands.get(command_id)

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

    # ==================== Reconciliation & Safe-Stop Recovery ====================

    def reconcile(self, report: Optional[ReconciliationReport]) -> bool:
        """I-01 & I-05: Clear a specific pending unknown command only with valid, scoped evidence."""
        return self._reconcile(report, from_history=False)

    def _reconcile_from_history(self, report: ReconciliationReport) -> bool:
        """Bridge client entry point after a successful GET of command history."""
        return self._reconcile(report, from_history=True)

    def _reconcile(self, report: Optional[ReconciliationReport], *, from_history: bool) -> bool:
        with self._lock:
            if not self.pending_unknown_commands:
                return False
            try:
                if not isinstance(report, ReconciliationReport) or not report.is_valid():
                    return False
                pending = self.pending_unknown_commands.get(report.command_id)
                if pending is None:
                    return False
                if report.reconciliation_epoch != pending.reconciliation_epoch:
                    return False
                sv_battle_id = report.observed_state_version.split(":", 1)[0]
                if pending.expected_battle_id:
                    if report.observed_snapshot is not None:
                        snap = report.observed_snapshot
                        classified = classify_recorded_command_result(report.recorded_result, report.recorded_http_status, pending)
                        if (not from_history or report.battle_id is not None
                                or not is_later_outside_defeat_snapshot(report.recorded_result, classified, snap)
                                or report.observed_state_version != make_state_version(None, snap["sequence"], snap["stateHash"])):
                            return False
                    elif sv_battle_id != pending.expected_battle_id or report.battle_id not in (None, pending.expected_battle_id):
                        return False
                elif report.battle_id is not None and report.battle_id != sv_battle_id:
                    return False
            except Exception:
                return False

            # HF5-04 + P0-2: Require concrete outcome proof before clearing pending unknown commands.
            # 1) If recorded_result evidence is attached, classify it with the single unified classifier.
            #    UNKNOWN cannot clear reconciliation; SAFE_STOP atomically enters SAFE_STOP.
            is_draw = pending.command_type == DRAW_PURCHASE or pending.draw_binding is not None
            if is_draw and (not isinstance(report.recorded_result, dict) or report.outcome_evidence is not None):
                return False
            if not is_draw and pending.command_type in STAT_UPGRADE_TYPES:
                # A later snapshot alone cannot bind native AP/skill deltas to the original dispatch.
                if not isinstance(report.recorded_result, dict):
                    return False
                if report.outcome_evidence is not None:
                    ver = report.recorded_result.get("verification")
                    fields = ver.get("partyMp") if isinstance(ver, dict) else None
                    if not (
                        report.outcome_evidence.is_valid(pending.command_id, pending.command_type)
                        and report.outcome_evidence.evidence_fields == fields
                    ):
                        return False
            if report.recorded_result is not None:
                if not from_history and _factored_verification(report.recorded_result) is not None:
                    return False
                classified = classify_recorded_command_result(
                    report.recorded_result, report.recorded_http_status, pending,
                )
                if classified.kind == ResultClassification.UNKNOWN:
                    return False
                v = _factored_verification(report.recorded_result)
                if v is not None and v.get("evidenceType") == "WORLD_SETTLED_HANDOFF":
                    snap = report.observed_snapshot
                    if (not isinstance(snap, dict) or snap.get("sessionId") != pending.session_id
                            or type(snap.get("sequence")) is not int or snap["sequence"] <= v["afterSequence"]
                            or not isinstance(snap.get("stateHash"), str)
                            or report.observed_state_version != make_state_version("world", snap["sequence"], snap["stateHash"])):
                        return False
                if classified.kind == ResultClassification.DRAW_SELECTION_PENDING and (
                    not isinstance(report.draw_world, dict)
                    or not draw_purchase_is_current(report.recorded_result, report.draw_world)
                ):
                    return False
                if not self._draw_continuation_matches(classified, report.recorded_result, pending.draw_binding):
                    return False
                if classified.kind == ResultClassification.SAFE_STOP:
                    if classified.error_code == "GIFT_CLAIM_UNVERIFIED" and pending.modal_session_id:
                        self._partial_gift_modals.add(pending.modal_session_id)
                    del self.pending_unknown_commands[report.command_id]
                    self._invalidate_pending_approval()
                    self._safe_stop_reason = classified.reason
                    self.last_reconciliation = report
                    return True
            else:
                # 2) Without a known terminal recorded_result from /result/{commandId}, an unrelated
                #    valid world snapshot or generic summary MUST NOT clear a world command or
                #    operator_verified_snapshot report! Explicit CommandOutcomeEvidence is mandatory.
                is_world_pending = (sv_battle_id == "world") or (
                    pending.command_type is not None and pending.command_type not in BATTLE_ACTION_TYPES
                )
                if is_world_pending or report.evidence_source == "operator_verified_snapshot":
                    if (
                        not isinstance(report.outcome_evidence, CommandOutcomeEvidence)
                        or not report.outcome_evidence.is_valid(
                            expected_command_id=pending.command_id,
                            expected_command_type=pending.command_type,
                        )
                    ):
                        return False

            if is_draw and report.recorded_result is not None:
                self._record_draw_stage(classified, report.recorded_result, from_history=True)
            del self.pending_unknown_commands[report.command_id]
            self.last_reconciliation = report

            # E004-HF2 P0-1: A confirmed partial effect (e.g. gold deducted without item delivery)
            # resolves the "unknown" status by recording the verified loss, while ATOMICALLY entering
            # SAFE_STOP to keep blocking automatic retries/writes until explicit operator disposition!
            if (
                report.outcome_evidence is not None
                and report.outcome_evidence.determined_outcome == "CONFIRMED_PARTIAL_EFFECT"
            ):
                self._invalidate_pending_approval()
                self._safe_stop_reason = (
                    f"PARTIAL_EFFECT_CONFIRMED:{report.command_id}:{report.outcome_evidence.command_type}"
                )

            if self._equip_recovery_required:
                # Client evidence recorded does NOT automatically prove server equip writes are restored!
                if self.server_equip_write_blocked is True:
                    self.equip_capability_status = EquipWriteCapabilityStatus.EVIDENCE_RECORDED_SERVER_STILL_BLOCKED
                else:
                    self.equip_capability_status = EquipWriteCapabilityStatus.EVIDENCE_RECORDED_SERVER_UNVERIFIED
            return True

    def observe_server_write_protection(self, write_protection: Any) -> EquipWriteCapabilityStatus:
        """Update client view of server-side equip write protection from /world-snapshot or /health.

        Clearly distinguishes:
        - client evidence recorded (reconcile() cleared pending_unknown_commands)
        - server equip writes still blocked (equipWriteBlocked == True)
        - server equip writes verified restored (equipWriteBlocked == False after recovery)
        """
        with self._lock:
            if not isinstance(write_protection, dict):
                return self.equip_capability_status
            blocked = write_protection.get("equipWriteBlocked")
            if type(blocked) is not bool:
                return self.equip_capability_status
            reason = write_protection.get("equipReconciliationReason")
            reason_str = reason if (type(reason) is str and reason.strip()) else None

            self.server_equip_write_blocked = blocked
            self.server_equip_reconciliation_reason = reason_str if blocked else None
            if blocked:
                self._equip_recovery_required = True
                if self.last_reconciliation is not None and not self.pending_unknown_commands:
                    self.equip_capability_status = EquipWriteCapabilityStatus.EVIDENCE_RECORDED_SERVER_STILL_BLOCKED
                else:
                    self.equip_capability_status = EquipWriteCapabilityStatus.SERVER_WRITE_BLOCKED
            else:
                if self._equip_recovery_required:
                    if not self.pending_unknown_commands:
                        self._equip_recovery_required = False
                        self.equip_capability_status = EquipWriteCapabilityStatus.VERIFIED_RESTORED
                elif self.equip_capability_status != EquipWriteCapabilityStatus.VERIFIED_RESTORED:
                    self.equip_capability_status = EquipWriteCapabilityStatus.AVAILABLE
            return self.equip_capability_status

    def get_equip_recovery_summary(self) -> Dict[str, Any]:
        """Return explicit 3-state recovery summary separating client evidence from server write readiness."""
        with self._lock:
            client_evidence_recorded = (self.last_reconciliation is not None) and (not self.pending_unknown_commands)
            restored = (
                (not self._equip_recovery_required)
                and (self.server_equip_write_blocked is not True)
                and (not self.pending_unknown_commands)
                and self.equip_capability_status in (
                    EquipWriteCapabilityStatus.AVAILABLE,
                    EquipWriteCapabilityStatus.VERIFIED_RESTORED,
                )
            )
            return {
                "status": self.equip_capability_status.value,
                "clientEvidenceRecorded": client_evidence_recorded,
                "serverEquipWriteBlocked": self.server_equip_write_blocked,
                "serverEquipReconciliationReason": self.server_equip_reconciliation_reason,
                "equipWriteCapabilityRestored": restored,
            }

    def archive_history_unknown_and_resume(
        self,
        command_id: str,
        observed_state_version: str,
        world_snapshot: Dict[str, Any],
        reason: str,
        retry_policy: str = "DO_NOT_RETRY_SAME_INTENT",
    ) -> bool:
        """Separate historical causal reconstruction from forward actionability.

        Preserves the historical command honestly as HISTORY_UNKNOWN in archived_history_unknown
        (never fabricating CONFIRMED_APPLIED / CONFIRMED_NOT_APPLIED), while allowing PlayAgent
        to resume making the next decision ONLY when the current world snapshot is legible,
        valid, unlocked, and has no unresolved decision blind spot or Draw write lock.
        """
        with self._lock:
            pending = self.pending_unknown_commands.get(command_id)
            if (pending is None or pending.expected_battle_id or not pending.command_type
                    or pending.command_type in BATTLE_ACTION_TYPES or pending.payload_hash is None):
                return False
            if type(reason) is not str or not reason.strip():
                return False
            if retry_policy not in ("DO_NOT_RETRY_SAME_INTENT", "REOBSERVE_AND_DECIDE"):
                return False
            if not isinstance(world_snapshot, dict):
                return False
            submitted_sequence = _world_version_sequence(pending.submitted_state_version)
            observed_sequence = _world_version_sequence(observed_state_version)
            sequence = world_snapshot.get("sequence")
            sh = world_snapshot.get("stateHash")
            if (submitted_sequence is None or observed_sequence is None
                    or type(sequence) is not int or sequence != observed_sequence
                    or sequence <= submitted_sequence or type(sh) is not str
                    or observed_state_version != make_state_version("world", sequence, sh)):
                return False
            if world_snapshot.get("decisionReadiness") != "READY":
                return False
            scene_mode = world_snapshot.get("sceneMode")
            if type(scene_mode) is not str or not scene_mode.strip() or scene_mode == "unknown":
                return False
            diag = world_snapshot.get("dialogue")
            if isinstance(diag, dict) and diag.get("isChoice") is True and not diag.get("choices"):
                return False
            wp = world_snapshot.get("writeProtection")
            if not isinstance(wp, dict) or any(
                wp.get(flag, False) is not False
                for flag in ("equipWriteBlocked", "upgradeWriteBlocked", "drawWriteBlocked", "drawRecoveryRequired")
            ):
                return False
            if (self.server_equip_write_blocked or self._draw_pending is not None
                    or pending.command_type == DRAW_PURCHASE or pending.draw_binding is not None):
                return False

            del self.pending_unknown_commands[command_id]
            self.archived_history_unknown[command_id] = {
                "commandId": command_id,
                "commandType": pending.command_type,
                "payloadHash": pending.payload_hash,
                "historicalStatus": "HISTORY_UNKNOWN",
                "retryPolicy": retry_policy,
                "submittedStateVersion": pending.submitted_state_version,
                "observedStateVersion": observed_state_version,
                "reason": reason.strip(),
                "archivedAt": self._now(),
            }
            return True

    def clear_archived_intent_block(self, command_id: str, operator_reason: str) -> bool:
        """Release this archive's retry block while preserving its historical disposition."""
        with self._lock:
            entry = self.archived_history_unknown.get(command_id)
            if (entry is None or entry.get("retryPolicy") != "DO_NOT_RETRY_SAME_INTENT"
                    or "retryClearedReason" in entry
                    or type(operator_reason) is not str or not operator_reason.strip()):
                return False
            entry["retryClearedReason"] = operator_reason.strip()
            return True

    def clear_safe_stop(self, operator_reason: str, observed_state_version: str) -> bool:
        with self._lock:
            if self.pending_unknown_commands:
                return False
            if self._safe_stop_reason is None:
                return False
            if type(operator_reason) is not str or not operator_reason.strip():
                return False
            if type(observed_state_version) is not str or not observed_state_version.strip():
                return False
            sv_parts = observed_state_version.split(":")
            if len(sv_parts) >= 3 and sv_parts[-1].strip().lower() == "hash_err":
                return False
            self._invalidate_pending_approval()
            self._safe_stop_reason = None
            return True

    def mark_reconciled(self, report: Optional[ReconciliationReport] = None) -> bool:
        return self.reconcile(report)

    # ==================== Single-Writer Command Lifecycle ====================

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

            if self.pending_unknown_commands:
                return GateDecision(
                    allowed=False,
                    state=GovernanceState.RECONCILIATION_REQUIRED,
                    risk_tier=ActionRiskTier.CONFIRM,
                    reason=f"Blocked while gate is in RECONCILIATION_REQUIRED: {self.last_stop_reason}",
                    error_code="GOVERNANCE_RECONCILIATION_REQUIRED",
                )

            if self._safe_stop_reason is not None:
                return GateDecision(
                    allowed=False,
                    state=GovernanceState.SAFE_STOP,
                    risk_tier=ActionRiskTier.CONFIRM,
                    reason=f"Blocked while gate is in SAFE_STOP: {self._safe_stop_reason}",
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
        self.active_command = InFlightCommand(
            command_id=request.command_id,
            expected_battle_id=request.expected_battle_id,
            action_type=request.action_type,
            issued_epoch=self.reconciliation_epoch,
            lease_token=tok,
            submitted_state_version=state_version,
            request_fingerprint=_settlement_fingerprint(request),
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
                self._draw_pending = copy.deepcopy(fields)
        elif classified.kind == ResultClassification.TERMINAL_OK and classified.reason == "COMPLETED":
            self._draw_completed.add(fields["operationId"])
            if self._draw_pending is not None and self._draw_pending["operationId"] == fields["operationId"]:
                self._draw_pending = None

    def adopt_draw_purchase(self, purchase: Dict[str, Any], command_id: str, world: Dict[str, Any]) -> bool:
        """Rebind after a client restart only with both a valid history receipt and a currently owned window."""
        with self._lock:
            if self.active_command is not None or self.pending_unknown_commands or self._safe_stop_reason is not None or not isinstance(world, dict):
                return False
            classified = classify_command_result(purchase, command_id, 200, expected_command_type=DRAW_PURCHASE)
            if (classified.kind != ResultClassification.DRAW_SELECTION_PENDING
                    or not draw_purchase_is_current(purchase, world)
                    or draw_fields(purchase)["operationId"] in self._draw_completed):
                return False
            self._record_draw_stage(classified, purchase, from_history=True)
            return True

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
                classified = classify_command_result(
                    response_body,
                    expected_command_id=command_id,
                    http_status=http_status,
                    require_command_id=True,
                    expected_command_type=command_type,
                    expected_fingerprint=lease.request_fingerprint if lease else None,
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

                if classified.kind == ResultClassification.SAFE_STOP:
                    if classified.error_code == "GIFT_CLAIM_UNVERIFIED" and self.active_command:
                        self._partial_gift_modals.add(self.active_command.modal_session_id)
                    self._invalidate_pending_approval()
                    self._safe_stop_reason = classified.reason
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
            if not isinstance(result, dict) or len(result) == 0:
                if submitted_command_id:
                    self._register_unknown_outcome(submitted_command_id, submitted_battle_id, None, "MALFORMED_OR_EMPTY_COMMAND_RESULT")
                else:
                    self._invalidate_pending_approval()
                    self._safe_stop_reason = "MALFORMED_OR_EMPTY_COMMAND_RESULT"
                return self.state

            lease = self.active_command if self._matches_active_lease(submitted_command_id, None) else None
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
                )
                return self.state
            if classified.kind == ResultClassification.SAFE_STOP:
                if classified.error_code == "GIFT_CLAIM_UNVERIFIED" and lease:
                    self._partial_gift_modals.add(lease.modal_session_id)
                self._invalidate_pending_approval()
                self._safe_stop_reason = classified.reason
                return self.state
            return self.state
