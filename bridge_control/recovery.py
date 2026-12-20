from typing import Any, Dict, Optional
from draw_results import PURCHASE as DRAW_PURCHASE
from draw_results import draw_fields, draw_purchase_is_current, learning_window_closed
from bridge_control.requests import make_state_version, _world_version_sequence
from bridge_control.outcomes import PHOENIX_STOP, ResultClassification, STAT_UPGRADE_TYPES
from bridge_control.results import (
    classify_recorded_command_result, _factored_verification, requires_outside_snapshot, is_later_outside_snapshot,
)
from bridge_control.reconciliation import CommandOutcomeEvidence, ReconciliationReport
from bridge_control.policy import EquipWriteCapabilityStatus, BATTLE_ACTION_TYPES


class RecoveryWorkflow:
    """Operations on the owning GovernanceGate. Use its single lock and state."""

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
                if pending is None or pending.reason == PHOENIX_STOP:
                    return False
                if self.journal:
                    # Local reports cannot attest a shared outcome. Operator disposition
                    # has its own journal transaction, separate from server history.
                    result = report.recorded_result
                    if (not from_history or report.recorded_http_status != 200 or not isinstance(result, dict)
                            or not pending.request_fingerprint
                            or result.get("sessionId", pending.session_id) != pending.session_id
                            or result.get("writeSlot", pending.grant_slot) != pending.grant_slot
                            or self.journal.ambiguous(report.command_id)):
                        return False
                if report.reconciliation_epoch != pending.reconciliation_epoch:
                    return False
                sv_battle_id = report.observed_state_version.split(":", 1)[0]
                if pending.expected_battle_id:
                    if report.observed_snapshot is not None:
                        snap = report.observed_snapshot
                        classified = classify_recorded_command_result(report.recorded_result, report.recorded_http_status, pending)
                        if (not from_history or report.battle_id is not None
                                or not is_later_outside_snapshot(report.recorded_result, classified, snap)
                                or report.observed_state_version != make_state_version(None, snap["sequence"], snap["stateHash"])):
                            return False
                    elif (requires_outside_snapshot(report.recorded_result) or sv_battle_id != pending.expected_battle_id
                          or report.battle_id not in (None, pending.expected_battle_id)):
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
                if self.journal and classified.reason == PHOENIX_STOP:
                    self._hold_phoenix(report.command_id, report.recorded_result)
                    return False
                # A local SAFE_STOP cannot protect another adapter. Preserve the
                # shared reservation until the operator resolves an unknown receipt.
                if self.journal and report.recorded_result.get("status") == "OUTCOME_UNKNOWN":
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
                if self.journal and pending.draw_binding and classified.kind == ResultClassification.TERMINAL_OK:
                    snap = report.observed_snapshot
                    fields = draw_fields(report.recorded_result)
                    if (not isinstance(snap, dict) or not self._world_in_scope(snap)
                            or not learning_window_closed(fields, snap)
                            or type(snap.get("sequence")) is not int
                            or snap["sequence"] <= fields["evidenceSequence"]):
                        return False
                if not self._draw_continuation_matches(classified, report.recorded_result, pending.draw_binding):
                    return False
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

            if self.journal and not self._finish_receipt(report.command_id, classified, report.recorded_result):
                return False
            del self.pending_unknown_commands[report.command_id]
            self.last_reconciliation = report
            if report.recorded_result is not None:
                if classified.kind == ResultClassification.SAFE_STOP:
                    if classified.error_code == "GIFT_CLAIM_UNVERIFIED" and pending.modal_session_id:
                        self._partial_gift_modals.add(pending.modal_session_id)
                    self._invalidate_pending_approval()
                    self._safe_stop_reason = classified.reason
                    return True
                if is_draw:
                    self._record_draw_stage(classified, report.recorded_result, from_history=True)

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
            # A fresh observation cannot release another adapter's write interlock.
            if self.journal is not None:
                return False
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

            self._clear_pending(command_id)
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
