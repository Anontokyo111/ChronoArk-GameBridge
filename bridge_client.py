"""Chrono Ark GameBridge HTTP 双向命令客户端（仅依赖 Python 标准库）。

严格原则：
- 写操作（POST /action）永不自动重试。
- 遇到网络超时或断连时，返回 OUTCOME_UNKNOWN 并附带只读对账结果（先查 /result/{commandId}，再读 /decision-snapshot）。
- 当服务端返回 retryable=True 且 retryRequiresNewCommandId=True（如 MAIN_THREAD_NOT_STARTED_TIMEOUT 或瞬态未就绪拒绝）时，
  旧 commandId 已绑定终态历史记录；如需由上层主动重试，必须先刷新 /decision-snapshot 并使用新的 commandId。
"""

import argparse
import copy
from contextlib import closing, nullcontext
from collections import OrderedDict
import http.client
import json
import re
import sqlite3
import sys
import time
from threading import Lock
import urllib.parse
import uuid
from typing import Any, Callable, Dict, Optional, Tuple

from bridge_control import transport
from bridge_control.results import requires_outside_snapshot, is_later_outside_snapshot
from draw_results import draw_purchase_is_current, payload_binding
from agent_observation import ObservationCache, observation_scope
from agent_view import compact_view
from governance import (
    ApprovalBrief,
    BATTLE_ACTION_TYPES,
    CancelledBeforeSend,
    CommandOutcomeEvidence,
    GovernanceGate,
    ReconciliationReport,
    ResultClassification,
    classify_command_result,
    classify_recorded_command_result,
    make_state_version,
)


PROTOCOL_VERSION = 1
DEFAULT_BASE_URL = "http://127.0.0.1:18765"


def compact_decision_view(raw: Dict[str, Any]) -> Dict[str, Any]:
    """Project policy input while preserving diagnostic fields on the raw snapshot."""
    overworld = raw.get("overworld") if isinstance(raw, dict) else None
    if isinstance(overworld, dict) and ("gates" in overworld or "failedGates" in overworld):
        raw = dict(raw, overworld={
            name: value for name, value in overworld.items() if name not in ("gates", "failedGates")
        })
    return compact_view(raw)


def _command_http_timeout_s(command_type: str, timeout_ms: Optional[int]) -> float:
    # WorldActionExecutor can run a 15 s walk or queue budget plus 15 s of settlement.
    # This also covers legacy world dispatch/walk paths, and applies to new world commands.
    server_ms = 30_000
    if command_type in BATTLE_ACTION_TYPES:
        if timeout_ms is not None:
            settle_ms = max(100, min(30_000, timeout_ms))
        else:
            # Azar's final play can consume the 30 s cap. Program Master
            # may add 12 s to a witnessed turn, fixed ability or item use.
            settle_ms = {"play_card": 30_000, "end_turn": 27_000, "use_fixed_ability": 20_000,
                         "use_battle_item": 20_000, "exchange_card": 15_000}.get(command_type, 8_000)
        # The trigger dispatch and the final sample can each take 4 s. The
        # last poll may also sleep just before the settlement deadline.
        server_ms = settle_ms + 8_000 + 100
    return server_ms / 1000.0 + 5.0


class GameBridgeClient:
    def __init__(
        self,
        base_url: str = DEFAULT_BASE_URL,
        read_timeout_s: float = 5.0,
        governance_gate: Optional[GovernanceGate] = None,
    ) -> None:
        self.base_url = transport.loopback_url(base_url.rstrip("/")) or base_url.rstrip("/")
        self.play_slot = None
        self.read_only = False
        self._requires_grant = False
        self.read_timeout_s = read_timeout_s
        self._observation_cache = ObservationCache()
        self._snapshot_sessions = OrderedDict()
        self._snapshot_sessions_lock = Lock()
        self.governance: GovernanceGate = governance_gate if governance_gate is not None else GovernanceGate()
        # Optional deterministic test hooks (None in production):
        # - _before_send_hook: between evaluate_action() and transmit_if_permitted().
        # - _before_complete_hook: after HTTP response read and before complete_command().
        # - _after_complete_before_finally_hook: after complete_command() returns and before outer finally release.
        self._before_send_hook: Optional[Callable[[], None]] = None
        self._before_complete_hook: Optional[Callable[[], None]] = None
        self._after_complete_before_finally_hook: Optional[Callable[[], None]] = None

    def _request_json(
        self,
        method: str,
        path: str,
        body: Optional[Dict[str, Any]] = None,
        timeout_s: Optional[float] = None,
        raw_body_bytes: Optional[bytes] = None,
    ) -> Tuple[int, Dict[str, Any]]:
        return transport.request_json(
            self.base_url, self.read_timeout_s, method, path, body, timeout_s, raw_body_bytes,
        )

    def health(self) -> Dict[str, Any]:
        status, data = self._request_json("GET", "/health")
        return self._observe_health(status, data)

    def _observe_health(self, status, data):
        if status == 200 and isinstance(data, dict) and data.get("ok") is True and transport.loopback_url(self.base_url):
            self._requires_grant = data.get("requiresPlayerGrant") is True
            session = data.get("sessionId")
            slot = data.get("writeSlot") if self._requires_grant else self.play_slot
            if (isinstance(session, str) and session and isinstance(slot, str)
                    and re.fullmatch("Save[1-9][0-9]*", slot)):
                try:
                    self.governance.bind_journal(session, slot)
                except (OSError, RuntimeError, ValueError, sqlite3.Error):
                    if not self.read_only:
                        raise
                    data = dict(data, journalUnavailable=True)
        if isinstance(data, dict) and type(data.get("equipWriteBlocked")) is bool:
            self.governance.observe_server_write_protection(data)
        return data

    def inspect_tooltip(self, **target: Any) -> Tuple[int, Dict[str, Any]]:
        """读取快照目标的提示，保留服务端的来源和可用正文。"""
        query = urllib.parse.urlencode({key: value for key, value in target.items() if value is not None})
        return self._request_json("POST", "/inspect-tooltip?" + query)

    def decision_snapshot_checked(self) -> Tuple[int, Dict[str, Any]]:
        """FIX-01: Read /decision-snapshot returning (http_status, body) without discarding status."""
        code, data = self._request_json("GET", "/decision-snapshot")
        if code == 200 and isinstance(data, dict):
            self._remember_snapshot(data.get("state"), battle=True)
        return code, data

    def decision_snapshot(self) -> Dict[str, Any]:
        code, data = self.decision_snapshot_checked()
        if code != 200 or not isinstance(data, dict) or not isinstance(data.get("state"), dict):
            raise RuntimeError(f"decision_snapshot failed: http={code}")
        return data

    def available_actions(self) -> Dict[str, Any]:
        code, data = self._request_json("GET", "/actions/available")
        if code != 200 or not isinstance(data, dict):
            raise RuntimeError(f"available_actions failed: http={code}")
        return data

    def world_snapshot_checked(self) -> Tuple[int, Dict[str, Any]]:
        """Read /world-snapshot returning (http_status, body) and syncing server writeProtection."""
        code, data = self._request_json("GET", "/world-snapshot")
        if code == 200:
            self._remember_snapshot(data, battle=False)
        if code == 200 and isinstance(data, dict) and isinstance(data.get("writeProtection"), dict):
            self.governance.observe_server_write_protection(data["writeProtection"])
            if not self.read_only:
                self.governance.observe_draw_world(data)
        return code, data

    def _remember_snapshot(self, state, *, battle):
        if not isinstance(state, dict):
            return
        session, sequence, state_hash = (state.get(k) for k in ("sessionId", "sequence", "stateHash"))
        bid = state.get("battleId") if battle else None
        if (not isinstance(session, str) or not session or type(sequence) is not int
                or not isinstance(state_hash, str) or (battle and not isinstance(bid, str))):
            return
        key = (bid, sequence, state_hash)
        with self._snapshot_sessions_lock:
            self._snapshot_sessions[key] = session
            self._snapshot_sessions.move_to_end(key)
            if len(self._snapshot_sessions) > 32:
                self._snapshot_sessions.popitem(last=False)

    def world_snapshot(self) -> Dict[str, Any]:
        code, data = self.world_snapshot_checked()
        if code != 200 or not isinstance(data, dict):
            raise RuntimeError(f"world_snapshot failed: http={code}")
        return data

    def events(self, since_event_id: int = 0, since_sequence: int = 0) -> Dict[str, Any]:
        qs = urllib.parse.urlencode({"sinceEventId": since_event_id, "sinceSequence": since_sequence})
        _, data = self._request_json("GET", f"/events?{qs}")
        return data

    def agent_observation(self, scene: str, since: Optional[str] = None) -> Dict[str, Any]:
        """Read a fresh snapshot. Pass a retained revision to request changed sections."""
        if scene == "world":
            raw = self.world_snapshot()
        elif scene == "battle":
            raw = self.decision_snapshot()
        else:
            raise ValueError("scene must be world or battle")
        view = compact_decision_view(raw)
        return self._observation_cache.observe(view, observation_scope(view), since)

    def get_result(self, command_id: str) -> Tuple[int, Dict[str, Any]]:
        quoted = urllib.parse.quote(command_id, safe="")
        return self._request_json("GET", f"/result/{quoted}")

    def wait_until_actionable(self, timeout_s: float = 15.0, poll_s: float = 0.25) -> Dict[str, Any]:
        deadline = time.monotonic() + timeout_s
        last_snap: Dict[str, Any] = {}
        while True:
            last_snap = self.decision_snapshot()
            readiness = last_snap.get("actionReadiness") or {}
            state = last_snap.get("state") or {}
            modal = last_snap.get("modalSelection") or {}
            if (
                readiness.get("ready")
                or (modal.get("optionsComplete") is True and (
                    modal.get("canCancel") is True or any(
                        option.get("interactable") is True for option in modal.get("options") or []
                        if isinstance(option, dict)
                    )
                ))
                or not state.get("inBattle")
                or state.get("battleEnded")
            ):
                return last_snap
            if time.monotonic() >= deadline:
                return last_snap
            time.sleep(max(0.05, poll_s))

    def submit_action(
        self,
        command_type: str,
        expected_battle_id: Optional[str],
        expected_sequence: Optional[int],
        expected_state_hash: Optional[str],
        payload: Optional[Dict[str, Any]] = None,
        command_id: Optional[str] = None,
        timeout_ms: Optional[int] = None,
        http_timeout_s: Optional[float] = None,
        approval_id: Optional[str] = None,
        approval_brief: Optional[ApprovalBrief] = None,
        observed_state_version: Optional[str] = None,
        expected_session_id: Optional[str] = None,
        expected_grant_id: Optional[str] = None,
        expected_resolution_epoch: Optional[int] = None,
        step_context: Optional[dict] = None,
        expected_write_slot: Optional[str] = None,
        interrupted: Optional[Callable[[], bool]] = None,
    ) -> Tuple[int, Dict[str, Any]]:
        cid = command_id or f"cmd-{int(time.time() * 1000)}-{uuid.uuid4().hex[:8]}"
        # Single Authorization Object: construct and freeze the exact final HTTP request FIRST,
        # binding commandType, commandId, timeoutMs, expectedBattleId, expectedSequence,
        # expectedStateHash, and payload, then send the identical pre-serialized bytes.
        frozen_payload = copy.deepcopy(payload) if payload is not None else {}
        req_body: Dict[str, Any] = {
            "protocolVersion": PROTOCOL_VERSION,
            "commandId": cid,
            "commandType": command_type,
            "expectedBattleId": expected_battle_id,
            "expectedSequence": expected_sequence,
            "expectedStateHash": expected_state_hash,
            "createdAt": int(time.time() * 1000),
            "payload": frozen_payload,
        }
        if timeout_ms is not None:
            req_body["timeoutMs"] = timeout_ms
        req_bytes = json.dumps(req_body, ensure_ascii=False).encode("utf-8")
        if (expected_session_id is None and type(expected_sequence) is int and isinstance(expected_state_hash, str)
                and (expected_battle_id is None or isinstance(expected_battle_id, str))):
            with self._snapshot_sessions_lock:
                expected_session_id = self._snapshot_sessions.get((expected_battle_id, expected_sequence, expected_state_hash))

        if self.read_only:
            return self._rejected_before_send(cid, command_type, "READ_ONLY")
        if interrupted is not None and interrupted():
            return self._rejected_before_send(cid, command_type, "CANCELLED_BEFORE_SEND")
        grant = transport.grant_for(self.base_url)
        host, port, req_path = transport.action_address(self.base_url)
        connection = http.client.HTTPConnection(host, port, timeout=self.read_timeout_s) if grant else None
        with closing(connection) if connection else nullcontext():
            if grant or self._requires_grant or expected_grant_id is not None or expected_write_slot is not None:
                health = None
                if connection:
                    try:
                        connection.connect()
                        health = transport.verify_connection(connection, grant)
                    except (OSError, http.client.HTTPException, ValueError):
                        return self._not_sent(cid, command_type)
                if health and health.get("humanControl", False) is not False:
                    return self._rejected_before_send(cid, command_type, "HUMAN_CONTROL")
                if (not health or self.play_slot and self.play_slot != grant["writeSlot"]
                        or expected_write_slot is not None and (health.get("writeSlot") != expected_write_slot
                            or health.get("activeSaveSlot", expected_write_slot) != expected_write_slot)
                        or expected_grant_id is not None and health.get("grantId") != expected_grant_id
                        or expected_session_id is not None and expected_session_id != grant["sessionId"]):
                    return self._rejected_before_send(cid, command_type, "PLAYER_GRANT_REQUIRED")
                self._observe_health(200, health)
                expected_session_id = grant["sessionId"]
            return self._submit_prepared(req_body, req_bytes, expected_session_id, observed_state_version,
                                         approval_id, approval_brief, http_timeout_s, grant, connection, req_path,
                                         expected_resolution_epoch, step_context, interrupted)

    @staticmethod
    def _rejected_before_send(cid, command_type, code):
        return 403, dict(commandId=cid, commandType=command_type, ok=False, status="REJECTED",
                         executionStage="NOT_STARTED", errorCode=code, retryable=False,
                         retryRequiresNewCommandId=False)

    @staticmethod
    def _not_sent(cid, command_type):
        return 503, {"commandId": cid, "commandType": command_type, "ok": False, "status": "REJECTED",
                     "executionStage": "NOT_STARTED", "errorCode": "TRANSPORT_NOT_SENT", "retryable": False}

    def _submit_prepared(self, req_body, req_bytes, expected_session_id, observed_state_version,
                         approval_id, approval_brief, http_timeout_s, grant, connection, req_path,
                         expected_resolution_epoch, step_context, interrupted):
        cid, command_type = req_body["commandId"], req_body["commandType"]
        timeout_ms = req_body.get("timeoutMs")
        expected_battle_id = req_body["expectedBattleId"]
        draw_binding = payload_binding(command_type, req_body["payload"])
        journal = self.governance.journal
        scope = journal.scope if journal else None
        if grant:
            scope = (grant["sessionId"], grant["writeSlot"])
        if scope and expected_session_id != scope[0]:
            return self._rejected_before_send(cid, command_type, "SESSION_MISMATCH")

        # Unified programmatic governance gate + single-writer active_command lease BEFORE HTTP write.
        decision = self.governance.evaluate_action(
            action_type=req_body["commandType"],
            payload=req_body["payload"],
            expected_battle_id=req_body["expectedBattleId"],
            expected_sequence=req_body["expectedSequence"],
            expected_state_hash=req_body["expectedStateHash"],
            command_id=req_body["commandId"],
            timeout_ms=req_body.get("timeoutMs"),
            observed_state_version=observed_state_version,
            approval_id=approval_id,
            brief=approval_brief,
            acquire_lease=True,
            expected_session_id=expected_session_id,
        )
        if not decision.allowed:
            return 403, {
                "protocolVersion": PROTOCOL_VERSION,
                "commandId": cid,
                "commandType": command_type,
                "status": "REJECTED",
                "executionStage": "NOT_STARTED",
                "ok": False,
                "errorCode": decision.error_code or "GOVERNANCE_BLOCKED",
                "governanceState": decision.state.value,
                "approvalId": decision.approval_id,
                "message": decision.reason,
                "retryable": False,
                "retryRequiresNewCommandId": False,
            }
        lease_token = decision.lease_token

        try:
            eff_http_timeout = _command_http_timeout_s(command_type, timeout_ms)
            if http_timeout_s is not None:
                eff_http_timeout = (http_timeout_s if command_type in BATTLE_ACTION_TYPES
                                    else max(eff_http_timeout, http_timeout_s))

            # Hold the lease through permit, transmission and classification.
            conn = connection
            # Deterministic concurrency test seam (None in production).
            if self._before_send_hook is not None:
                self._before_send_hook()

            write_started = False
            try:
                if conn is None:
                    host, port, req_path = transport.action_address(self.base_url)
                    conn = http.client.HTTPConnection(host, port, timeout=eff_http_timeout)
                    conn.connect()
                else:
                    conn.sock.settimeout(eff_http_timeout)

                # Health and TCP setup cannot dispatch a command. Commit the
                # reservation only now, before any action bytes can be written.
                if not self.governance.reserve_action(scope, cid, lease_token, draw_binding, expected_resolution_epoch, step_context):
                    code = ("RECONCILIATION_REQUIRED" if self.governance.pending_unknown_command_ids
                            else "COMMAND_ID_ALREADY_USED")
                    return self._rejected_before_send(cid, command_type, code)

                def _write_request_bytes() -> None:
                    nonlocal write_started
                    write_started = True
                    transport.write_action(conn, req_path, req_bytes, grant)

                try:
                    permitted = self.governance.transmit_if_permitted(
                        cid, _write_request_bytes, lease_token=lease_token, interrupted=interrupted)
                except CancelledBeforeSend:
                    if write_started:
                        raise
                    if journal:
                        journal.finish(cid)
                    return self._rejected_before_send(cid, command_type, "CANCELLED_BEFORE_SEND")
                if not permitted:
                    if journal:
                        journal.finish(cid)
                    return 403, {
                        "protocolVersion": PROTOCOL_VERSION,
                        "commandId": cid,
                        "commandType": command_type,
                        "status": "REJECTED",
                        "ok": False,
                        "errorCode": "SEND_PERMIT_REVOKED",
                        "executionStage": "NOT_STARTED",
                        "governanceState": self.governance.state.value,
                        "message": "Send eligibility revoked because governance entered a protected state before transmission.",
                        "retryable": False,
                        "retryRequiresNewCommandId": False,
                    }

                http_code, resp_body = transport.read_action(conn)
            except Exception as exc:
                if not write_started:
                    if isinstance(exc, (OSError, http.client.HTTPException)):
                        return self._not_sent(cid, command_type)
                    raise
                # HF5-01: Catch ALL exceptions including http.client.IncompleteRead / BadStatusLine /
                # RemoteDisconnected / socket.timeout / OSError / ValueError.
                # Lock RECONCILIATION_REQUIRED FIRST before read-only reconciliation queries.
                self.governance.mark_transport_unknown(
                    cid, expected_battle_id, f"TRANSPORT_OUTCOME_UNKNOWN:{type(exc).__name__}:{exc}",
                    lease_token=lease_token,
                    draw_binding=draw_binding,
                )
                reconciled = self._reconcile_after_transport_failure(cid, command_type, f"{type(exc).__name__}: {exc}")
                return 504, reconciled
            finally:
                if conn is not None and connection is None:
                    try:
                        conn.close()
                    except Exception:
                        pass

            # HTTP listener rejected the credential before parsing or dispatching a command.
            if (http_code == 403 and isinstance(resp_body, dict) and "commandId" not in resp_body
                    and resp_body.get("errorCode") == "PLAYER_GRANT_REQUIRED"):
                if journal:
                    self.governance.finish_after_send(cid, lease_token, draw_binding)
                return http_code, resp_body

            # Deterministic post-response / pre-classification test seam (lease MUST still be held!).
            if self._before_complete_hook is not None:
                self._before_complete_hook()

            # I-04 & HF5-04: Validate response identity & types via unified classifier AND release lease atomically.
            completed = self.governance.complete_command(
                command_id=cid,
                command_type=command_type,
                expected_battle_id=expected_battle_id,
                http_status=http_code,
                response_body=resp_body,
                lease_token=lease_token,
                draw_binding=draw_binding,
            )
            if self._after_complete_before_finally_hook is not None:
                self._after_complete_before_finally_hook()
            return completed
        finally:
            self.governance.release_lease_if_held(cid, lease_token=lease_token)

    def submit_world_action(
        self,
        command_type: str,
        payload: Optional[Dict[str, Any]] = None,
        expected_sequence: Optional[int] = None,
        expected_state_hash: Optional[str] = None,
        command_id: Optional[str] = None,
        timeout_ms: Optional[int] = None,
        http_timeout_s: Optional[float] = None,
        expected_session_id: Optional[str] = None,
        expected_grant_id: Optional[str] = None,
        expected_write_slot: Optional[str] = None,
    ) -> Tuple[int, Dict[str, Any]]:
        """Submit a non-combat world/UI command through the unified POST /action endpoint."""
        return self.submit_action(
            command_type=command_type,
            expected_battle_id=None,
            expected_session_id=expected_session_id,
            expected_grant_id=expected_grant_id, expected_write_slot=expected_write_slot,
            expected_sequence=expected_sequence,
            expected_state_hash=expected_state_hash,
            payload=payload,
            command_id=command_id,
            timeout_ms=timeout_ms,
            http_timeout_s=http_timeout_s,
        )

    def _reconcile_after_transport_failure(
        self, command_id: str, command_type: str, error_detail: str
    ) -> Dict[str, Any]:
        reconciliation: Dict[str, Any] = {
            "required": True,
            "transportError": error_detail,
            "recordedResultFound": False,
            "latestSnapshotRead": False,
        }

        try:
            code, rec = self.get_result(command_id)
            if code == 200 and isinstance(rec, dict) and rec.get("commandId") == command_id:
                reconciliation["recordedResultFound"] = True
                reconciliation["recordedResult"] = rec
            else:
                reconciliation["resultQueryError"] = f"HTTP_{code}"
        except Exception as rec_exc:
            reconciliation["resultQueryError"] = str(rec_exc)

        try:
            snap_code, snap = self.decision_snapshot_checked()
            if (
                snap_code == 200
                and isinstance(snap, dict)
                and isinstance(snap.get("state"), dict)
                and snap["state"].get("battleId") is not None
            ):
                reconciliation["latestSnapshotRead"] = True
                reconciliation["latestSnapshot"] = snap
            else:
                reconciliation["snapshotQueryError"] = f"HTTP_{snap_code}"
        except Exception as snap_exc:
            reconciliation["snapshotQueryError"] = str(snap_exc)

        return {
            "protocolVersion": PROTOCOL_VERSION,
            "commandId": command_id,
            "commandType": command_type,
            "status": "OUTCOME_UNKNOWN",
            "ok": False,
            "errorCode": "TRANSPORT_OUTCOME_UNKNOWN",
            "message": "Transport interrupted after POST /action; do NOT blind-retry. Inspect reconciliation.",
            "retryable": False,
            "retryRequiresNewCommandId": False,
            "reconciliation": reconciliation,
        }

    def _pending_for_recovery(self, command_id):
        if transport.grant_for(self.base_url) or self._requires_grant:
            health = self.health()
            journal = self.governance.journal
            if (not journal or journal.scope != (health.get("sessionId"), health.get("writeSlot"))
                    or self.play_slot and self.play_slot != health.get("writeSlot")):
                return None
        return self.governance.get_pending_unknown(command_id)

    def _matches_scope(self, pending, snapshot):
        journal = self.governance.journal
        if not journal:
            return pending.grant_slot is None
        if journal.scope != (pending.session_id, pending.grant_slot):
            return False
        slot = snapshot.get("activeSaveSlot")
        return (snapshot.get("sessionId") == pending.session_id == journal.scope[0]
                and (slot is None or isinstance(slot, dict) and slot.get("slotName") == journal.scope[1]
                     and slot.get("index") == int(journal.scope[1][4:]) - 1))

    def reconcile_pending(
        self,
        command_id: str,
        prior_effect_determined: Optional[bool] = None,
        summary: str = "",
    ) -> Tuple[bool, Optional[ReconciliationReport]]:
        """I-05: Evidence-first read-only reconciliation collector (ZERO bool() coercion).

        Only clears RECONCILIATION_REQUIRED when Bridge /result/{commandId} returns HTTP 200
        with a verified known terminal status matching command_id AND /decision-snapshot returns
        HTTP 200 with a matching battleId or a verified exit and a later outside frame.
        """
        # Reject non-bool caller flags immediately (never coerce 'false' -> True).
        if prior_effect_determined is not None and type(prior_effect_determined) is not bool:
            return False, None

        pending = self._pending_for_recovery(command_id)
        if pending is None:
            return False, None

        try:
            res_code, rec = self.get_result(command_id)
        except Exception:
            return False, None
        # HF5-04: Use unified single classifier for recorded result.
        classified = classify_recorded_command_result(rec, res_code, pending)
        if res_code != 200 or classified.kind == ResultClassification.UNKNOWN:
            return False, None

        try:
            snap_code, snap = self.decision_snapshot_checked()
        except Exception:
            return False, None
        if snap_code != 200 or not isinstance(snap, dict):
            return False, None
        st = snap.get("state")
        if not isinstance(st, dict) or not self._matches_scope(pending, st):
            return False, None
        bid = st.get("battleId")
        seq = st.get("sequence")
        sh = st.get("stateHash")
        outside = is_later_outside_snapshot(rec, classified, st)
        if outside:
            bid = None
        elif (requires_outside_snapshot(rec) or type(bid) is not str or not bid.strip() or type(seq) is not int
              or type(sh) is not str or not sh.strip()
              or pending.expected_battle_id and bid != pending.expected_battle_id):
            return False, None

        # If caller explicitly passed False, respect caller's unresolved assessment.
        if prior_effect_determined is False:
            return False, None

        report = ReconciliationReport(
            reconciliation_epoch=pending.reconciliation_epoch,
            command_id=command_id,
            evidence_source="bridge_readonly_reconcile",
            snapshot_read=True,
            observed_state_version=make_state_version(bid, seq, sh),
            recorded_result_checked=True,
            prior_effect_determined=True,
            unresolved_uncertainty=False,
            read_error=None,
            summary=summary or f"Verified recorded result status={rec.get('status')} errorCode={rec.get('errorCode')}",
            battle_id=bid,
            recorded_result=rec,
            recorded_http_status=res_code,
            observed_snapshot=st if outside else None,
        )
        ok = self.governance._reconcile_from_history(report)
        return ok, report

    def reconcile_world_pending(
        self,
        command_id: str,
        summary: str = "",
        evidence_source: str = "bridge_readonly_reconcile",
        outcome_evidence: Optional[CommandOutcomeEvidence] = None,
    ) -> Tuple[bool, Optional[ReconciliationReport], Dict[str, Any]]:
        """P0-2 Evidence-first world reconciliation (ZERO fabricated determination).

        1) Queries GET /result/{commandId} AND GET /world-snapshot (rejecting invalid/hash_err).
        2) Syncs server writeProtection so equipWriteBlocked is always observed honestly.
        3) Clears client pending_unknown_commands ONLY IF:
           - /result/{commandId} returns HTTP 200 with a verified non-UNKNOWN terminal status, OR
           - caller explicitly supplies a valid action-specific CommandOutcomeEvidence proving the
             concrete outcome of this exact command (never cleared by an unrelated valid snapshot
             or a generic/default summary!).
        """
        pending = self._pending_for_recovery(command_id)
        if pending is None:
            return False, None, self.governance.get_equip_recovery_summary()

        try:
            snap_code, snap = self.world_snapshot_checked()
        except Exception:
            return False, None, self.governance.get_equip_recovery_summary()
        if snap_code != 200 or not isinstance(snap, dict) or not self._matches_scope(pending, snap):
            return False, None, self.governance.get_equip_recovery_summary()

        seq = snap.get("sequence")
        sh = snap.get("stateHash")
        if type(seq) is not int or type(sh) is not str or not sh.strip() or sh.strip().lower() == "hash_err":
            return False, None, self.governance.get_equip_recovery_summary()

        # Always inspect /result/{commandId} first instead of assuming recorded_result_checked=True.
        res_code: Optional[int] = None
        rec: Any = None
        classified = None
        try:
            res_code, rec = self.get_result(command_id)
            classified = classify_recorded_command_result(rec, res_code, pending)
        except Exception:
            res_code = None
            rec = None
            classified = None

        has_known_recorded_result = (
            res_code == 200
            and classified is not None
            and classified.kind != ResultClassification.UNKNOWN
            and (classified.kind != ResultClassification.DRAW_SELECTION_PENDING
                 or draw_purchase_is_current(rec, snap))
        )

        if (has_known_recorded_result and pending.grant_slot and pending.draw_binding
                and classified.kind == ResultClassification.TERMINAL_OK):
            try:
                code, purchase = self.get_result(pending.draw_purchase_id)
                has_known_recorded_result = code == 200 and self.governance.recover_selection_binding(
                    pending, purchase, rec, snap)
            except (OSError, RuntimeError, ValueError, http.client.HTTPException):
                has_known_recorded_result = False

        if has_known_recorded_result:
            report = ReconciliationReport(
                reconciliation_epoch=pending.reconciliation_epoch,
                command_id=command_id,
                evidence_source="bridge_readonly_reconcile",
                snapshot_read=True,
                observed_state_version=make_state_version("world", seq, sh),
                recorded_result_checked=True,
                prior_effect_determined=True,
                unresolved_uncertainty=False,
                read_error=None,
                summary=summary or f"Verified recorded world result status={rec.get('status')} errorCode={rec.get('errorCode')}",
                battle_id=None,
                recorded_result=rec,
                recorded_http_status=res_code,
                outcome_evidence=outcome_evidence,
                draw_world=snap if classified.kind == ResultClassification.DRAW_SELECTION_PENDING else None,
                observed_snapshot=snap,
            )
        else:
            # /result/{commandId} is STILL UNKNOWN, 404, or unavailable:
            # NEVER clear pending using only a valid /world-snapshot or default summary!
            if (
                not isinstance(outcome_evidence, CommandOutcomeEvidence)
                or not outcome_evidence.is_valid(
                    expected_command_id=command_id,
                    expected_command_type=pending.command_type,
                )
            ):
                return False, None, self.governance.get_equip_recovery_summary()

            report = ReconciliationReport(
                reconciliation_epoch=pending.reconciliation_epoch,
                command_id=command_id,
                evidence_source="operator_verified_snapshot"
                if evidence_source not in ("operator_verified_snapshot", "bridge_readonly_reconcile")
                else "operator_verified_snapshot",
                snapshot_read=True,
                observed_state_version=make_state_version("world", seq, sh),
                recorded_result_checked=True,
                prior_effect_determined=True,
                unresolved_uncertainty=False,
                read_error=None,
                summary=summary or outcome_evidence.verifier_note,
                battle_id=None,
                recorded_result=None,
                recorded_http_status=None,
                outcome_evidence=outcome_evidence,
            )

        ok = (self.governance._reconcile_from_history(report) if has_known_recorded_result
              else self.governance.reconcile(report))
        # Re-observe server writeProtection AFTER client reconcile so status accurately reflects
        # EVIDENCE_RECORDED_SERVER_STILL_BLOCKED vs VERIFIED_RESTORED!
        if isinstance(snap.get("writeProtection"), dict):
            self.governance.observe_server_write_protection(snap["writeProtection"])
        return ok, report, self.governance.get_equip_recovery_summary()

    def archive_world_pending(
        self, command_id: str, reason: str, retry_policy: str = "DO_NOT_RETRY_SAME_INTENT"
    ) -> bool:
        """Re-observe the world before archiving an unresolved command."""
        try:
            code, snapshot = self.world_snapshot_checked()
        except Exception:
            return False
        if code != 200 or not isinstance(snapshot, dict):
            return False
        pending = self._pending_for_recovery(command_id)
        if not pending or not self._matches_scope(pending, snapshot):
            return False
        version = make_state_version("world", snapshot.get("sequence"), snapshot.get("stateHash"))
        return self.governance.archive_history_unknown_and_resume(
            command_id, version, snapshot, reason, retry_policy,
        )

    def recover_draw_pending(self, purchase_command_id: str) -> bool:
        """Read-only recovery of a verified purchase after restarting the Python client."""
        try:
            code, receipt = self.get_result(purchase_command_id)
            world_code, world = self.world_snapshot_checked()
        except Exception:
            return False
        return (code == 200 and world_code == 200
                and self.governance.adopt_draw_purchase(receipt, purchase_command_id, world))

    def query_server_equip_write_protection(self) -> Dict[str, Any]:
        """Query server /world-snapshot and return the 3-state equip recovery summary."""
        self.world_snapshot()
        return self.governance.get_equip_recovery_summary()

    def verify_and_restore_equip_writes(
        self,
        operator_reason: str,
        expected_state_hash: Optional[str] = None,
        command_id: Optional[str] = None,
    ) -> Tuple[int, Dict[str, Any], Dict[str, Any]]:
        """Invoke server-side equip_reconcile_verify (verify_and_clear) and re-query /world-snapshot."""
        eff_hash = expected_state_hash
        if eff_hash is None:
            snap = self.world_snapshot()
            eff_hash = snap.get("stateHash")
        code, body = self.submit_world_action(
            command_type="equip_reconcile_verify",
            payload={"mode": "verify_and_clear", "operatorReason": operator_reason},
            expected_state_hash=eff_hash,
            command_id=command_id,
        )
        # Independently re-query server snapshot to confirm whether equipWriteBlocked actually cleared.
        try:
            self.world_snapshot_checked()
        except Exception:
            pass
        return code, body, self.governance.get_equip_recovery_summary()

    @staticmethod
    def retry_guidance(result: Dict[str, Any]) -> str:
        """Return explicit retry semantics for callers inspecting a CommandResultDto."""
        if not isinstance(result, dict):
            return "DO_NOT_RETRY"
        if result.get("ok"):
            return "ALREADY_SUCCEEDED"
        if not result.get("retryable"):
            return "DO_NOT_RETRY_RECONCILE_FIRST"
        if result.get("retryRequiresNewCommandId"):
            return "RETRY_WITH_NEW_COMMAND_ID_AFTER_REFRESH"
        return "RETRY_ALLOWED_AFTER_REFRESH"

    def select_modal_skill(
        self,
        expected_battle_id: Optional[str],
        expected_sequence: Optional[int],
        expected_state_hash: Optional[str],
        modal_session_id: Optional[str] = None,
        modal_revision: Optional[int] = None,
        modal_option_id: Optional[str] = None,
        option_index: Optional[int] = None,
        cancel: bool = False,
        command_id: Optional[str] = None,
        timeout_ms: Optional[int] = None,
    ) -> Tuple[int, Dict[str, Any]]:
        payload: Dict[str, Any] = {}
        if modal_session_id is not None:
            payload["modalSessionId"] = modal_session_id
        if modal_revision is not None:
            payload["modalRevision"] = modal_revision
        if cancel:
            payload["modalCancel"] = True
        else:
            if modal_option_id is not None:
                payload["modalOptionId"] = modal_option_id
            if option_index is not None:
                payload["modalOptionIndex"] = option_index
        return self.submit_action(
            command_type="select_modal_skill",
            expected_battle_id=expected_battle_id,
            expected_sequence=expected_sequence,
            expected_state_hash=expected_state_hash,
            payload=payload,
            command_id=command_id,
            timeout_ms=timeout_ms,
        )

    def wait_turn(
        self,
        expected_battle_id: Optional[str],
        expected_sequence: Optional[int],
        expected_state_hash: Optional[str],
        command_id: Optional[str] = None,
        timeout_ms: Optional[int] = None,
    ) -> Tuple[int, Dict[str, Any]]:
        return self.submit_action(
            command_type="wait_turn",
            expected_battle_id=expected_battle_id,
            expected_sequence=expected_sequence,
            expected_state_hash=expected_state_hash,
            payload={},
            command_id=command_id,
            timeout_ms=timeout_ms,
        )

    def use_fixed_ability(
        self,
        expected_battle_id: Optional[str],
        expected_sequence: Optional[int],
        expected_state_hash: Optional[str],
        actor_id: str,
        target_actor_id: Optional[str] = None,
        command_id: Optional[str] = None,
        timeout_ms: Optional[int] = None,
    ) -> Tuple[int, Dict[str, Any]]:
        payload: Dict[str, Any] = {"actorId": actor_id}
        if target_actor_id is not None:
            payload["targetActorId"] = target_actor_id
        return self.submit_action(
            command_type="use_fixed_ability",
            expected_battle_id=expected_battle_id,
            expected_sequence=expected_sequence,
            expected_state_hash=expected_state_hash,
            payload=payload,
            command_id=command_id,
            timeout_ms=timeout_ms,
        )


def _print_json(data: Any) -> None:
    print(json.dumps(data, ensure_ascii=False, indent=2))


_TOOLTIP_TOKEN = re.compile(r"(?<![A-Za-z0-9_])(?:&[A-Za-z][A-Za-z0-9_]*|[ab]&)(?![A-Za-z0-9_;=])")


def inspect_visible(client, view, command, *, native=False, **target):
    return inspect_bound_tooltip(client, bind_visible_tooltip(view, command, native=native, **target))


def inspect_bound_tooltip(client, target):
    """Annotate unresolved templates even on older servers. Never render implicitly."""
    status, body = client.inspect_tooltip(**target)
    if status == 200:
        parts = [body.get("text"), *(body.get("lines") or [])]
        tokens = list(dict.fromkeys(token for part in parts if isinstance(part, str)
                                    for token in _TOOLTIP_TOKEN.findall(part)))
        if tokens:
            body = dict(body, partial=True, unresolvedTokens=tokens)
    return status, body


def bind_visible_tooltip(view, command, *, native=False, actor_id=None, slot_index=None,
                         instance_id=None, option_id=None, buff_index=None):
    """Bind a CLI, Runner or MCP tooltip query to the exact visible candidate."""
    receipt = view.get("receipt") or {}
    if not receipt.get("sessionId") or not receipt.get("expectedStateHash"):
        raise ValueError("Missing observation identity")
    if command == "inspect-fixed":
        table = (view.get("battle") or {}).get("allies") or {}
        actors = (dict(zip(table.get("columns") or [], row)) for row in table.get("rows") or [])
        matches = [a.get("fixedAbility") or {} for a in actors if a.get("id") == actor_id]
        if (not isinstance(actor_id, str) or not actor_id.strip()
                or view.get("kind") != "battle" or not receipt.get("expectedBattleId") or len(matches) != 1
                or not matches[0].get("skillKey") or not matches[0].get("name")):
            raise ValueError("需要包含该队员当前固定能力的完整战斗观察")
        return dict(
            scope="fixed", sessionId=receipt.get("sessionId"), stateHash=receipt.get("expectedStateHash"),
            battleId=receipt["expectedBattleId"], actorId=actor_id, skillKey=matches[0]["skillKey"],
            name=matches[0]["name"], view="native" if native else None,
        )
    if command == "inspect-hand":
        table = (view.get("battle") or {}).get("hand") or {}
        cards = (dict(zip(table.get("columns") or [], row)) for row in table.get("rows") or [])
        matches = [row for row in cards if type(row.get("instanceId")) is int and row["instanceId"] == instance_id]
        if (type(instance_id) is not int or instance_id <= 0 or view.get("kind") != "battle"
                or not receipt.get("expectedBattleId") or len(matches) != 1 or matches[0].get("masked") is not False):
            raise ValueError("需要包含该可见手牌实例的完整战斗观察")
        return dict(
            scope="hand", sessionId=receipt.get("sessionId"), stateHash=receipt.get("expectedStateHash"),
            battleId=receipt["expectedBattleId"], cardInstanceId=instance_id,
            view="native" if native else None,
        )
    if command == "inspect-buff":
        battle = view.get("battle") or {}
        tables = (battle.get(team) or {} for team in ("allies", "enemies"))
        actors = (
            dict(zip(table.get("columns") or [], row))
            for table in tables
            for row in table.get("rows") or []
        )
        actor = next((row for row in actors if row.get("id") == actor_id), {})
        buffs = actor.get("buffs") or []
        if view.get("kind") != "battle" or type(buff_index) is not int or not 0 <= buff_index < len(buffs):
            raise ValueError("需要包含该角色和状态位置的完整战斗观察")
        return dict(
            scope="buff", sessionId=receipt.get("sessionId"), stateHash=receipt.get("expectedStateHash"),
            battleId=receipt.get("expectedBattleId"), actorId=actor_id, buffIndex=buff_index,
            name=buffs[buff_index]["name"], view="native" if native else None,
        )
    if command == "inspect-character-skill":
        sheet = (view.get("modal") or {}).get("charStat") or {}
        cards = list(sheet.get("skillCards") or []) + [sheet.get("fixedAbilityCard") or {}]
        if view.get("kind") != "world" or not any(card.get("slotIndex") == slot_index for card in cards):
            raise ValueError("需要包含该技能位置的完整角色页观察")
        target = {
            "scope": "character_skill",
            "sessionId": receipt.get("sessionId"),
            "stateHash": receipt.get("expectedStateHash"),
            "charIndex": sheet["selectedCharIndex"],
            "slotIndex": slot_index,
        }
        if native:
            target["view"] = "native"
        return target
    if command == "inspect-option":
        battle_choice = view.get("kind") == "battle"
        modal = view.get("modal") or {}
        if battle_choice:
            if modal.get("modalType") != "SelectSkillList" or not receipt.get("expectedBattleId"):
                raise ValueError("需要当前战斗的选技弹窗")
        elif view.get("kind") == "world":
            modal = modal.get("selectSkill") or {}
        else:
            raise ValueError("需要完整的世界或战斗观察")
        if not modal.get("optionsComplete") or not any(
            option.get("optionId") == option_id for option in modal.get("options", [])
        ):
            raise ValueError("需要包含该候选的完整选技观察")
        target = {
            "scope": "option",
            "sessionId": receipt.get("sessionId"),
            "stateHash": receipt.get("expectedStateHash"),
            "modalSessionId": modal.get("modalSessionId"),
            "modalRevision": modal.get("modalRevision"),
            "optionId": option_id,
        }
        if battle_choice:
            target["battleId"] = receipt["expectedBattleId"]
        if native:
            target["view"] = "native"
        return target
    raise ValueError("Unknown inspection scope")


def main() -> int:
    parser = argparse.ArgumentParser(description="Chrono Ark GameBridge HTTP 双向命令客户端")
    parser.add_argument("--url", default=DEFAULT_BASE_URL, help=f"GameBridge HTTP 地址（默认 {DEFAULT_BASE_URL}）")
    sub = parser.add_subparsers(dest="cmd", required=True)

    sub.add_parser("health", help="查询服务健康状态")
    sub.add_parser("snapshot", help="获取单帧联合决策快照 (/decision-snapshot)")
    p_observe = sub.add_parser("observe", help="读取供玩家决策使用的精简视图")
    p_observe.add_argument("scene", choices=("world", "battle"))
    p_observe.add_argument("--base-file", help="可选，调用方已保存的完整 observe JSON，匹配时仅返回变化分区")
    p_inspect = sub.add_parser("inspect-option", help="读取世界或战斗选技候选的提示")
    p_inspect.add_argument("option_id")
    p_inspect.add_argument("--observation", required=True, help="包含该候选的完整 observe world 或 battle JSON")
    p_inspect.add_argument("--native", action="store_true", help="主动预览技能书或战斗选技候选的原生提示")
    p_inspect_skill = sub.add_parser("inspect-character-skill", help="读取当前角色页技能的提示")
    p_inspect_skill.add_argument("slot_index", type=int, help="角色页技能位置，固定能力为 -1")
    p_inspect_skill.add_argument("--observation", required=True, help="包含该技能的完整 observe world JSON")
    p_inspect_skill.add_argument("--native", action="store_true", help="主动预览原生提示")
    p_hand = sub.add_parser("inspect-hand", help="读取战斗中指定手牌实例的提示")
    p_hand.add_argument("instance_id", type=int, help="当前手牌的 instanceId")
    p_hand.add_argument("--observation", required=True, help="完整 observe battle JSON")
    p_hand.add_argument("--native", action="store_true", help="主动预览可安全渲染的可见手牌")
    p_fixed = sub.add_parser("inspect-fixed", help="查看战斗中指定队员当前的固定能力")
    p_fixed.add_argument("actor_id")
    p_fixed.add_argument("--observation", required=True, help="包含该队员的完整 observe battle JSON")
    p_fixed.add_argument("--native", action="store_true", help="主动查看原生提示和关键词")
    p_inspect_buff = sub.add_parser("inspect-buff", help="读取战斗中指定状态图标的提示")
    p_inspect_buff.add_argument("actor_id")
    p_inspect_buff.add_argument("buff_index", type=int, help="该角色状态列表中的位置，从 0 开始")
    p_inspect_buff.add_argument("--observation", required=True, help="包含该状态的完整 observe battle JSON")
    p_inspect_buff.add_argument("--native", action="store_true", help="主动预览原生提示")
    sub.add_parser("actions", help="获取当前可执行动作 (/actions/available)")

    p_wait = sub.add_parser("wait", help="等待战斗进入可操作稳态")
    p_wait.add_argument("--timeout", type=float, default=15.0)

    p_play = sub.add_parser("play-card", help="按稳定 cardInstanceId 打出一张手牌")
    p_play.add_argument("--card-id", type=int, required=True)
    p_play.add_argument("--target-id", default=None)
    p_play.add_argument("--command-id", default=None)
    p_play.add_argument("--timeout-ms", type=int, default=8000)

    p_end = sub.add_parser("end-turn", help="结束当前回合")
    p_end.add_argument("--command-id", default=None)
    p_end.add_argument("--timeout-ms", type=int, default=15000)

    p_res = sub.add_parser("result", help="按 commandId 查询历史命令结果")
    p_res.add_argument("command_id")

    args = parser.parse_args()
    client = GameBridgeClient(base_url=args.url)

    if args.cmd == "health":
        _print_json(client.health())
        return 0
    if args.cmd == "observe":
        since = None
        if args.base_file:
            with open(args.base_file, encoding="utf-8-sig") as baseline:
                since = client._observation_cache.load_baseline(json.load(baseline))
        print(json.dumps(client.agent_observation(args.scene, since), ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.cmd in ("inspect-option", "inspect-character-skill", "inspect-buff", "inspect-hand", "inspect-fixed"):
        with open(args.observation, encoding="utf-8-sig") as observation:
            view = json.load(observation).get("view", {})
        try:
            code, data = inspect_visible(client, view, args.cmd, native=args.native,
                                         **{k: v for k, v in vars(args).items()
                                            if k in ("slot_index", "instance_id", "actor_id", "option_id", "buff_index")})
        except ValueError as exc:
            parser.error(str(exc))
        _print_json(data)
        return 0 if code == 200 else 1
    if args.cmd == "snapshot":
        _print_json(client.decision_snapshot())
        return 0
    if args.cmd == "actions":
        _print_json(client.available_actions())
        return 0
    if args.cmd == "wait":
        _print_json(client.wait_until_actionable(timeout_s=args.timeout))
        return 0
    if args.cmd == "result":
        code, data = client.get_result(args.command_id)
        _print_json({"httpStatus": code, "body": data})
        return 0 if code == 200 else 1

    snap = client.decision_snapshot()
    state = snap.get("state") or {}
    if args.cmd == "play-card":
        payload: Dict[str, Any] = {"cardInstanceId": args.card_id}
        if args.target_id is not None:
            payload["targetActorId"] = args.target_id
        code, data = client.submit_action(
            command_type="play_card",
            expected_battle_id=state.get("battleId"),
            expected_sequence=state.get("sequence"),
            expected_state_hash=state.get("stateHash"),
            payload=payload,
            command_id=args.command_id,
            timeout_ms=args.timeout_ms,
        )
        _print_json({"httpStatus": code, "body": data})
        return 0 if data.get("ok") else 1

    if args.cmd == "end-turn":
        code, data = client.submit_action(
            command_type="end_turn",
            expected_battle_id=state.get("battleId"),
            expected_sequence=state.get("sequence"),
            expected_state_hash=state.get("stateHash"),
            command_id=args.command_id,
            timeout_ms=args.timeout_ms,
        )
        _print_json({"httpStatus": code, "body": data})
        return 0 if data.get("ok") else 1

    return 1


if __name__ == "__main__":
    sys.exit(main())
