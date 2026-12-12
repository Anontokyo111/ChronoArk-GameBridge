"""Task 005 离线协议与异常恢复单元测试（使用本地 Mock HTTP Server，不依赖游戏进程）。"""

from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from contextlib import redirect_stdout
import io
import json
from pathlib import Path
import tempfile
import threading
import unittest
from unittest.mock import patch
from urllib.parse import parse_qs, urlsplit
from typing import Any, Dict

import bridge_client
from tests.stalled_post import stalled_response
from governance import _settlement_fingerprint, build_authorized_request


class MockBridgeState:
    def __init__(self) -> None:
        self.lock = threading.Lock()
        self.sequence = 10
        self.state_hash = "hash_v1"
        self.battle_id = "battle_mock_1"
        self.post_count = 0
        self.history: Dict[str, Dict[str, Any]] = {}
        self.force_in_flight = False
        self.post_received = threading.Event()
        self.post_release = threading.Event()
        self.post_release.set()

    def snapshot(self) -> Dict[str, Any]:
        return {
            "schemaVersion": 1,
            "protocolVersion": 1,
            "state": {
                "schemaVersion": 1,
                "sessionId": "test-session",
                "battleId": self.battle_id,
                "sequence": self.sequence,
                "stateHash": self.state_hash,
                "status": "battle",
                "inBattle": True,
                "battleEnded": False,
                "turn": 1,
            },
            "actionReadiness": {"ready": True, "reason": "READY"},
            "availableActions": {
                "battleId": self.battle_id,
                "sequence": self.sequence,
                "stateHash": self.state_hash,
                "ready": True,
                "canEndTurn": True,
                "cards": [
                    {
                        "cardInstanceId": 2,
                        "name": "基础攻击",
                        "valid": True,
                        "feasible": True,
                        "supported": True,
                        "targetMode": "single_char",
                        "requiresTarget": True,
                        "validTargetIds": ["enemy_1"],
                    }
                ],
            },
        }


def make_handler(state: MockBridgeState):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, format: str, *args: Any) -> None:
            return

        def _send_json(self, code: int, obj: Dict[str, Any]) -> None:
            raw = json.dumps(obj, ensure_ascii=False).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(raw)))
            self.end_headers()
            self.wfile.write(raw)

        def do_GET(self) -> None:
            if self.path == "/health":
                self._send_json(200, {"ok": True, "modVersion": "1.1.0", "inBattle": True})
                return
            if self.path == "/decision-snapshot":
                self._send_json(200, state.snapshot())
                return
            if self.path == "/actions/available":
                self._send_json(200, state.snapshot()["availableActions"])
                return
            if self.path.startswith("/result/"):
                cid = self.path[len("/result/"):]
                rec = state.history.get(cid)
                if rec:
                    self._send_json(200, rec)
                else:
                    self._send_json(404, {"ok": False, "errorCode": "COMMAND_NOT_FOUND"})
                return
            self._send_json(404, {"ok": False, "errorCode": "NOT_FOUND"})

        def do_POST(self) -> None:
            url = urlsplit(self.path)
            if url.path == "/inspect-tooltip":
                self._send_json(200, parse_qs(url.query))
                return
            if self.path != "/action":
                self._send_json(404, {"ok": False, "errorCode": "NOT_FOUND"})
                return
            length = int(self.headers.get("Content-Length", "0"))
            raw = self.rfile.read(length).decode("utf-8")
            try:
                req = json.loads(raw)
            except ValueError:
                self._send_json(400, {"ok": False, "errorCode": "INVALID_JSON"})
                return

            with state.lock:
                state.post_count += 1
                cid = req.get("commandId")
                if req.get("protocolVersion") != 1:
                    self._send_json(400, {"ok": False, "status": "REJECTED", "errorCode": "UNSUPPORTED_PROTOCOL_VERSION"})
                    return
                if cid in state.history:
                    dup = dict(state.history[cid])
                    dup["duplicate"] = True
                    self._send_json(200, dup)
                    return
                if state.force_in_flight:
                    self._send_json(409, {"commandId": cid, "ok": False, "status": "REJECTED", "errorCode": "ACTION_IN_FLIGHT", "retryable": True})
                    return
                if req.get("expectedStateHash") != state.state_hash:
                    self._send_json(409, {"commandId": cid, "ok": False, "status": "REJECTED", "errorCode": "STALE_STATE", "snapshot": state.snapshot()})
                    return

            state.post_received.set()
            state.post_release.wait(timeout=5)

            with state.lock:
                before = state.snapshot()["state"]
                state.sequence += 1
                state.state_hash = f"hash_v{state.sequence}"
                authorized = build_authorized_request(req.get("commandType"), req.get("expectedBattleId"),
                                                      req.get("expectedSequence"), req.get("expectedStateHash"),
                                                      req.get("payload"), cid)
                res = {
                    "protocolVersion": 1,
                    "commandId": cid,
                    "commandType": req.get("commandType"),
                    "status": "SUCCEEDED",
                    "ok": True,
                    "errorCode": None,
                    "requestFingerprint": _settlement_fingerprint(authorized),
                    "verification": {
                        "accepted": True, "executed": True, "effectObserved": True,
                        "evidenceType": "PLAY_CARD_REMOVED" if req.get("commandType") == "play_card" else "TURN_ADVANCED",
                        "beforeSequence": before["sequence"], "beforeStateHash": before["stateHash"],
                        "afterSequence": state.sequence, "afterStateHash": state.state_hash,
                    },
                    "duplicate": False,
                    "snapshot": state.snapshot(),
                }
                state.history[cid] = res
            try:
                self._send_json(200, res)
            except OSError:
                pass

    return Handler


class BridgeClientOfflineTests(unittest.TestCase):
    def setUp(self) -> None:
        self.mock = MockBridgeState()
        self.server = ThreadingHTTPServer(("127.0.0.1", 0), make_handler(self.mock))
        port = self.server.server_address[1]
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.client = bridge_client.GameBridgeClient(f"http://127.0.0.1:{port}", read_timeout_s=2.0)

    def tearDown(self) -> None:
        self.server.shutdown()
        self.server.server_close()

    def test_tooltip_query_preserves_target_values_and_omits_absent_battle(self) -> None:
        code, query = self.client.inspect_tooltip(scope="option", battleId=None, optionId="选项 A+B&2", modalRevision=1)
        self.assertEqual((code, query), (200, {"scope": ["option"], "optionId": ["选项 A+B&2"], "modalRevision": ["1"]}))
        code, query = self.client.inspect_tooltip(scope="buff", battleId="b", buffIndex=0, name="保护 罩")
        self.assertEqual((code, query["buffIndex"], query["name"]), (200, ["0"], ["保护 罩"]))

    def test_inspect_hand_uses_instance_not_index_and_rejects_masked(self) -> None:
        raw = self.mock.snapshot()
        raw["state"].update(sessionId="s", hand=[{"handIndex": 0, "instanceId": 21, "masked": False},
                                                {"handIndex": 1, "instanceId": 22, "masked": True}])
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "battle.json"
            path.write_text(json.dumps({"view": bridge_client.compact_view(raw)}), encoding="utf-8")
            args = ["bridge_client.py", "--url", self.client.base_url, "inspect-hand", "21",
                    "--observation", str(path), "--native"]
            with patch("sys.argv", args), redirect_stdout(io.StringIO()) as out:
                self.assertEqual(bridge_client.main(), 0)
            self.assertEqual(json.loads(out.getvalue()), {
                "scope": ["hand"], "sessionId": ["s"], "stateHash": ["hash_v1"],
                "battleId": ["battle_mock_1"], "cardInstanceId": ["21"], "view": ["native"],
            })
            for invalid in ("0", "22"):
                args[4] = invalid
                with patch("sys.argv", args), patch("sys.stderr", io.StringIO()), self.assertRaises(SystemExit):
                    bridge_client.main()

    def test_inspect_fixed_binds_current_skill_by_actor(self) -> None:
        raw = self.mock.snapshot()
        raw["state"].update(sessionId="test-session", enemies=[], allies=[
            {"id": "ally_1", "fixedAbility": {"name": "技能", "skillKey": "first"}},
            {"id": "ally_2", "fixedAbility": {"name": "技能", "skillKey": "second", "keywords": ["disposable"]}},
        ])
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "battle.json"
            path.write_text(json.dumps({"view": bridge_client.compact_view(raw)}), encoding="utf-8")
            args = ["bridge_client.py", "--url", self.client.base_url, "inspect-fixed", "ally_2",
                    "--observation", str(path), "--native"]
            with patch("sys.argv", args), redirect_stdout(io.StringIO()) as out:
                self.assertEqual(bridge_client.main(), 0)
        self.assertEqual(json.loads(out.getvalue()), {
            "scope": ["fixed"], "sessionId": ["test-session"], "stateHash": ["hash_v1"],
            "battleId": ["battle_mock_1"], "actorId": ["ally_2"], "skillKey": ["second"],
            "name": ["技能"], "view": ["native"],
        })

    def test_inspect_buff_cli_binds_actor_and_status_to_observation(self) -> None:
        raw = self.mock.snapshot()
        raw["state"].update(sessionId="test-session", allies=[],
                            enemies=[{"id": "enemy_1", "buffs": [{"name": "中毒"}, {"name": "虚弱"}]}])
        observation = {"view": bridge_client.compact_view(raw)}
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "battle.json"
            path.write_text(json.dumps(observation), encoding="utf-8")
            args = ["bridge_client.py", "--url", self.client.base_url, "inspect-buff", "enemy_1", "1",
                    "--observation", str(path), "--native"]
            with patch("sys.argv", args), redirect_stdout(io.StringIO()) as out:
                self.assertEqual(bridge_client.main(), 0)
        self.assertEqual(json.loads(out.getvalue()), {
            "scope": ["buff"], "sessionId": ["test-session"], "stateHash": ["hash_v1"],
            "battleId": ["battle_mock_1"], "actorId": ["enemy_1"], "buffIndex": ["1"],
            "name": ["虚弱"], "view": ["native"],
        })

    def test_option_cli_binds_battle_id_only_for_battle_selection(self) -> None:
        modal = {"modalSessionId": "m", "modalRevision": 2, "optionsComplete": True,
                 "modalType": "SelectSkillList", "options": [{"optionId": "opt_9"}]}
        receipt = {"sessionId": "s", "expectedStateHash": "h", "expectedBattleId": "b"}
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "view.json"
            args = ["bridge_client.py", "--url", self.client.base_url, "inspect-option", "opt_9",
                    "--observation", str(path), "--native"]
            for kind in ("world", "battle"):
                page = modal if kind == "battle" else {"selectSkill": modal}
                view = {"kind": kind, "modal": page, "receipt": receipt}
                path.write_text(json.dumps({"view": view}), encoding="utf-8")
                with patch("sys.argv", args), redirect_stdout(io.StringIO()) as out:
                    self.assertEqual(bridge_client.main(), 0)
                target = {"scope": ["option"], "sessionId": ["s"], "stateHash": ["h"],
                          "modalSessionId": ["m"], "modalRevision": ["2"], "optionId": ["opt_9"], "view": ["native"]}
                if kind == "battle":
                    target["battleId"] = ["b"]
                self.assertEqual(json.loads(out.getvalue()), target)

    def test_invalid_action_address_releases_lease_before_any_write(self) -> None:
        valid_url = self.client.base_url
        self.client.base_url = "http://127.0.0.1:bad-port"
        with self.assertRaises(ValueError):
            self.client.submit_action("end_turn", "battle_mock_1", 10, "hash_v1")
        self.assertIsNone(self.client.governance.active_command)
        self.assertEqual(self.mock.post_count, 0)

        self.client.base_url = valid_url
        state = self.client.decision_snapshot()["state"]
        code, reply = self.client.submit_action(
            "end_turn", state["battleId"], state["sequence"], state["stateHash"],
        )
        self.assertEqual(code, 200)
        self.assertTrue(reply["ok"])
        self.assertEqual(self.mock.post_count, 1)

    def test_health_and_snapshot_and_action_and_idempotency(self) -> None:
        self.assertTrue(self.client.health()["ok"])
        snap = self.client.decision_snapshot()
        st = snap["state"]

        code, res1 = self.client.submit_action(
            "play_card", st["battleId"], st["sequence"], st["stateHash"],
            payload={"cardInstanceId": 2, "targetActorId": "enemy_1"},
            command_id="cmd-idem-1",
        )
        self.assertEqual(code, 200)
        self.assertTrue(res1["ok"])
        self.assertFalse(res1["duplicate"])

        # Re-submitting identical commandId returns cached result without re-executing.
        code2, res2 = self.client.submit_action(
            "play_card", st["battleId"], st["sequence"], st["stateHash"],
            payload={"cardInstanceId": 2, "targetActorId": "enemy_1"},
            command_id="cmd-idem-1",
        )
        self.assertEqual(code2, 200)
        self.assertTrue(res2["duplicate"])
        self.assertEqual(self.mock.sequence, 11)

    def test_stale_state_and_in_flight_rejected(self) -> None:
        code, res = self.client.submit_action(
            "end_turn", "battle_mock_1", 1, "outdated_hash", command_id="cmd-stale-1"
        )
        self.assertEqual(code, 409)
        self.assertEqual(res["errorCode"], "STALE_STATE")
        # P1-03 / HF2 P1-01: STALE_STATE must feed back into GovernanceGate -> SAFE_STOP until explicit clear_safe_stop.
        self.assertEqual(self.client.governance.state.value, "SAFE_STOP")
        self.assertTrue(self.client.governance.clear_safe_stop("refreshed snapshot after stale state", "battle_mock_1:10:hash_v1"))

        self.mock.force_in_flight = True
        code2, res2 = self.client.submit_action(
            "end_turn", "battle_mock_1", 10, "hash_v1", command_id="cmd-busy-1"
        )
        self.assertEqual(code2, 409)
        self.assertEqual(res2["errorCode"], "ACTION_IN_FLIGHT")
        self.assertTrue(res2["retryable"])

    def test_transport_timeout_never_retries_and_reconciles(self) -> None:
        self.mock.post_release.clear()
        with stalled_response(self.mock.post_received, self.mock.post_release) as timeout:
            code, res = self.client.submit_action(
                "end_turn", "battle_mock_1", 10, "hash_v1",
                command_id="cmd-timeout-1", http_timeout_s=3,
            )
        self.assertTrue(timeout.is_set(), "Expected a response timeout after delivery")
        self.assertEqual(code, 504)
        self.assertEqual(res["status"], "OUTCOME_UNKNOWN")
        self.assertFalse(res["retryable"])
        self.assertEqual(self.mock.post_count, 1)  # Must NEVER auto-retry POST!
        self.assertTrue(res["reconciliation"]["latestSnapshotRead"])

    def test_retry_guidance_semantics(self) -> None:
        self.assertEqual(
            bridge_client.GameBridgeClient.retry_guidance(
                {"ok": False, "retryable": True, "retryRequiresNewCommandId": True}
            ),
            "RETRY_WITH_NEW_COMMAND_ID_AFTER_REFRESH",
        )
        self.assertEqual(
            bridge_client.GameBridgeClient.retry_guidance(
                {"ok": False, "retryable": True, "retryRequiresNewCommandId": False}
            ),
            "RETRY_ALLOWED_AFTER_REFRESH",
        )
        self.assertEqual(
            bridge_client.GameBridgeClient.retry_guidance(
                {"ok": False, "retryable": False, "status": "OUTCOME_UNKNOWN"}
            ),
            "DO_NOT_RETRY_RECONCILE_FIRST",
        )


if __name__ == "__main__":
    unittest.main()
