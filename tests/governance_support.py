from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from copy import deepcopy
import json
import threading
import unittest
from typing import Any, Dict, List, Optional
import bridge_client
import governance



_ENDGAME_ACTIONS = (
    ("endgame_necklace_submit", {"itemIndex": 3, "itemKey": "LucysNecklace4"}, "NECKLACE_PORTAL_ACTIVATED"),
    ("endgame_master_portal_enter", {}, "UNKNOWN_SPACE_ENTERED"),
    ("endgame_ending_choose", {"optionIndex": 0, "optionLabel": "Continue"}, "ENDING_CHOICE_ADVANCED"),
)
_CAMP_FIELD = {"sceneMode": "overworld", "overworld": {"stageKey": "Stage3_Camp", "mapReady": True}}
_UNKNOWN_SPACE = {"sceneMode": "overworld", "overworld": {"stageKey": "MasterMap", "mapReady": True}}
_ADVANCED_DIALOGUE = {"sceneMode": "dialogue", "dialogue": {"isChoice": False, "lineRevision": 5}}
_ENDGAME_DESTINATIONS = (_CAMP_FIELD, _UNKNOWN_SPACE, _ADVANCED_DIALOGUE)


def _endgame_world_receipt(command, payload, evidence, destination, *, modal=None, status=None,
                           command_id="endgame", sequence=9, before_hash="h9"):
    request = governance.build_authorized_request(
        command, expected_sequence=sequence, expected_state_hash=before_hash, payload=payload,
    )
    return dict(
        protocolVersion=1, commandId=command_id, commandType=command, executionStage="COMPLETED",
        requestFingerprint=governance._settlement_fingerprint(request),
        status=status or ("SUCCEEDED_AWAITING_MODAL_CHOICE" if modal else "SUCCEEDED"),
        ok=True, errorCode=None, modalType=modal,
        worldSnapshot=dict(sessionId="run", sequence=sequence + 3, stateHash="next", **deepcopy(destination)),
        verification=dict(accepted=True, executed=True, effectObserved=True, evidenceType=evidence,
                          lifecyclePhase=evidence, beforeSequence=sequence + 1, beforeStateHash=before_hash,
                          afterSequence=sequence + 3, afterStateHash="next"),
    )


class _FakeClock:
    def __init__(self, initial: float = 1000.0) -> None:
        self.t = float(initial)

    def __call__(self) -> float:
        return self.t

    def advance(self, delta: float) -> None:
        self.t += float(delta)


def _sample_brief(action_type: str = "blood_mist_upgrade") -> governance.ApprovalBrief:
    return governance.ApprovalBrief(
        action_type=action_type,
        party_summary="Azar + Pressel Lv1",
        resources_summary="Gold 0, Soul 0",
        route_summary="Misty Garden 1 -> Camp 1",
        prerequisites="Camp 1 reached",
        expected_reward="Relic slot +1, Boss Relic Pouch",
        expected_cost="Enemy HP +25%, Shop +25%",
        failure_risk="Low-Moderate",
        knowledge_confidence="REPORTED",
        recommendation="Approve Blood Mist 1",
    )


def _valid_reconcile_report(
    epoch: int,
    command_id: str,
    state_ver: str = "b1:10:h10",
    source: str = "bridge_readonly_reconcile",
) -> governance.ReconciliationReport:
    return governance.ReconciliationReport(
        reconciliation_epoch=epoch,
        command_id=command_id,
        evidence_source=source,
        snapshot_read=True,
        observed_state_version=state_ver,
        recorded_result_checked=True,
        prior_effect_determined=True,
        unresolved_uncertainty=False,
        read_error=None,
        summary="Verified current snapshot and recorded command result.",
    )


def _event_window_receipt(scene, window):
    return {
        "protocolVersion": 1,
        "commandId": "event-option",
        "commandType": "event_choose",
        "status": "SUCCEEDED",
        "ok": True,
        "errorCode": None,
        "executionStage": "COMPLETED",
        "verification": {
            "evidenceType": "EVENT_OPTION_APPLIED",
            "accepted": True,
            "executed": True,
            "effectObserved": True,
            "beforeSequence": 10,
            "afterSequence": 11,
            "riskTier": "IRREVERSIBLE",
            "retryPolicy": "DO_NOT_RETRY_SAME_INTENT",
            "provenFacts": ["event_option_clicked:2", f"event_window_opened:{window}"],
        },
        "worldSnapshot": {
            "sessionId": "run",
            "sequence": 11,
            "stateHash": "next",
            "sceneMode": scene,
            "activeUiType": window,
        },
    }


class _MockServerState:
    def __init__(self) -> None:
        self.lock = threading.Lock()
        self.post_count = 0
        self.received_bodies: List[Dict[str, Any]] = []
        self.result_ids: List[str] = []
        self.next_code = 200
        self.next_response: Optional[Dict[str, Any]] = None
        self.next_get_snap_code = 200
        self.next_get_snap_body: Optional[Dict[str, Any]] = None
        self.next_get_world_code = 200
        self.next_get_world_body: Optional[Dict[str, Any]] = None
        self.next_get_res_code = 200
        self.next_get_res_body: Optional[Dict[str, Any]] = None
        self.get_res_entered: Optional[threading.Event] = None
        self.get_res_release: Optional[threading.Event] = None
        self.post_received = threading.Event()
        self.disconnect_next = False
        self.post_release: Optional[threading.Event] = None


def _make_mock_handler(state: _MockServerState):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, format: str, *args: Any) -> None:
            return

        def do_GET(self) -> None:
            if self.path.startswith("/result/"):
                if state.get_res_entered is not None:
                    state.get_res_entered.set()
                if state.get_res_release is not None:
                    state.get_res_release.wait(timeout=3.0)
                cid = self.path[len("/result/"):]
                with state.lock:
                    state.result_ids.append(cid)
                code = state.next_get_res_code
                resp = state.next_get_res_body if state.next_get_res_body is not None else {
                    "commandId": cid, "status": "SUCCEEDED", "ok": True
                }
            elif self.path.startswith("/world-snapshot"):
                code = state.next_get_world_code
                resp = state.next_get_world_body if state.next_get_world_body is not None else {
                    "sequence": 10,
                    "stateHash": "world_h10",
                    "sceneMode": "overworld",
                    "writeProtection": {
                        "equipWriteBlocked": False,
                        "equipReconciliationReason": None,
                        "upgradeWriteBlocked": False,
                    },
                }
            else:
                code = state.next_get_snap_code
                resp = state.next_get_snap_body if state.next_get_snap_body is not None else {
                    "state": {"battleId": "battleA", "sequence": 5, "stateHash": "h5"}
                }
            raw = json.dumps(resp).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(raw)))
            self.end_headers()
            self.wfile.write(raw)

        def do_POST(self) -> None:
            length = int(self.headers.get("Content-Length", "0"))
            body = json.loads(self.rfile.read(length).decode("utf-8"))
            with state.lock:
                state.post_count += 1
                state.received_bodies.append(body)
                state.post_received.set()
                resp = state.next_response if state.next_response is not None else {
                    "protocolVersion": 1,
                    "commandId": body.get("commandId"),
                    "commandType": body.get("commandType"),
                    "status": "SUCCEEDED",
                    "ok": True,
                }
                code = state.next_code
                state.next_code = 200
                state.next_response = None
                disconnect = state.disconnect_next
                state.disconnect_next = False
                post_release = state.post_release
            if disconnect:
                return
            if post_release is not None:
                post_release.wait(timeout=2.0)
            raw = json.dumps(resp, ensure_ascii=False).encode("utf-8")
            try:
                self.send_response(code)
                self.send_header("Content-Type", "application/json; charset=utf-8")
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)
            except OSError:
                pass

    return Handler


class GovernanceHttpCase(unittest.TestCase):
    """End-to-end tests proving GameBridgeClient enforces bound fields, zero HTTP on mismatch, and concurrency safety."""

    def setUp(self) -> None:
        self.clock = _FakeClock(2000.0)
        self.gate = governance.GovernanceGate(default_approval_ttl_s=120.0, clock=self.clock)
        self.mock = _MockServerState()
        self.server = ThreadingHTTPServer(("127.0.0.1", 0), _make_mock_handler(self.mock))
        port = self.server.server_address[1]
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.client = bridge_client.GameBridgeClient(
            f"http://127.0.0.1:{port}", read_timeout_s=2.0, governance_gate=self.gate
        )

    def tearDown(self) -> None:
        self.server.shutdown()
        self.server.server_close()
