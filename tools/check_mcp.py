"""Optional end-to-end SDK check using an ephemeral loopback Bridge fixture."""
import asyncio
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
from pathlib import Path
import sys
import tempfile
from threading import Thread
import unittest
from unittest.mock import Mock

from mcp import ClientSession
from mcp.client.stdio import StdioServerParameters, stdio_client


sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from bridge_mcp import inspect_target


class TooltipTest(unittest.TestCase):
    def setUp(self):
        self.view = {"kind": "battle", "receipt": {"sessionId": "S", "expectedStateHash": "H",
                     "expectedBattleId": "B"}, "battle": {"hand": {"columns": ["instanceId", "masked"],
                     "rows": [[4, False], [5, True]]}}}
        self.client = Mock()

    def test_native_fallback_preserves_scope_and_partial_flag(self):
        self.client.inspect_tooltip.side_effect = [
            (409, {"errorCode": "TOOLTIP_UNAVAILABLE", "message": "Omit view=native for passive inspection."}),
            (200, {"partial": True, "lines": ["a", "b"]})]
        result = inspect_target(self.client, self.view, "hand", True, instance_id=4)
        self.assertEqual(result["nativeAttempt"]["httpStatus"], 409)
        self.assertTrue(result["tooltip"]["partial"])
        native, passive = self.client.inspect_tooltip.call_args_list
        self.assertEqual(native.kwargs["view"], "native")
        self.assertEqual(passive.kwargs, dict(native.kwargs, view=None))

    def test_mod_templates_do_not_cross_cards_or_trigger_implicit_rendering(self):
        self.client.inspect_tooltip.side_effect = [
            (200, {"source": "base_description", "text": "额外恢复 &a", "lines": ["&a", "&heal_2", "A &amp; B"]}),
            (200, {"source": "native_skill_tooltip", "text": "额外恢复 6", "lines": ["恢复量 13"]}),
            (409, {"errorCode": "TOOLTIP_UNAVAILABLE", "message": "Omit view=native for passive inspection."}),
            (200, {"source": "base_effects", "lines": ["优先攻击&target。"], "nativeViewHint": "TRY"})]
        self.view["battle"]["hand"]["rows"].append([6, False])
        base = inspect_target(self.client, self.view, "hand", False, instance_id=4)
        self.client.inspect_tooltip.assert_called_once()
        self.assertEqual(base["tooltip"]["unresolvedTokens"], ["&a", "&heal_2"])
        self.assertTrue(base["tooltip"]["partial"])
        native = inspect_target(self.client, self.view, "hand", True, instance_id=4)
        self.assertNotIn("unresolvedTokens", native["tooltip"])
        other = inspect_target(self.client, self.view, "hand", True, instance_id=6)
        self.assertEqual(other["tooltip"]["unresolvedTokens"], ["&target"])
        self.assertIsNone(other["tooltip"]["nativeViewHint"])
        self.assertIn("Do not retry", other["nextStep"])
        self.assertEqual(self.client.inspect_tooltip.call_count, 4)

    def test_hidden_target_and_human_control_do_not_retry(self):
        with self.assertRaises(ValueError):
            inspect_target(self.client, self.view, "hand", True, instance_id=5)
        self.client.inspect_tooltip.assert_not_called()
        self.client.inspect_tooltip.return_value = (409, {"errorCode": "HUMAN_CONTROL"})
        self.assertEqual(inspect_target(self.client, self.view, "hand", True, instance_id=4)["httpStatus"], 409)
        self.client.inspect_tooltip.assert_called_once()

    def test_covered_hand_directs_to_active_choice(self):
        self.view["modal"] = {"modalType": "SelectSkillList"}
        self.client.inspect_tooltip.return_value = (409, {"errorCode": "TOOLTIP_UNAVAILABLE"})
        result = inspect_target(self.client, self.view, "hand", True, instance_id=4)
        self.assertIn("options", result["nextStep"])
        self.client.inspect_tooltip.assert_called_once()


class Fixture(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        self.server.calls.append(self.path)
        if self.path == "/world-snapshot" and getattr(self.server, "unavailable", False):
            self.send_response(503)
            self.end_headers()
            self.wfile.write(b'{}')
            return
        state = dict(sessionId=self.server.session, sequence=1, stateHash="H")
        responses = {
            "/health": dict(state, ok=True, schemaVersion=1, protocolVersion=1, humanControl=self.server.human),
            "/world-snapshot": dict(state, sceneMode="camp", sessionId=self.server.snapshot,
                                    activeSaveSlot={"index": self.server.slot, "slotName": "Save3"},
                                    availableWorldActions=[dict(enabled=True, commandType="camp_open", payload={})]),
            "/decision-snapshot": dict(state=dict(state, battleId="B", inBattle=True)),
            "/result/known": dict(commandId="known", status="OUTCOME_UNKNOWN"),
            "/result/bad": dict(commandId="other"),
        }
        if self.path == "/result/cmd-1" and getattr(self.server, "settled", False):
            responses[self.path] = dict(commandId="cmd-1", commandType="camp_open",
                                       status="SUCCEEDED", ok=True, protocolVersion=1)
        if self.path == "/result/stale" and hasattr(self.server, "rejection"):
            responses[self.path] = self.server.rejection
        self.send_response(200 if self.path in responses else 404)
        self.end_headers()
        self.wfile.write(json.dumps(responses.get(self.path, {"errorCode": "NOT_FOUND"})).encode())

    def do_POST(self):
        self.server.calls.append("POST")
        if self.path != "/action":
            return self.send_error(405)
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        self.server.sent.append(body)
        if body["commandId"] == "stale":
            self.server.rejection = dict(commandId="stale", commandType=body["commandType"],
                status="REJECTED", errorCode="STALE_STATE", ok=False, protocolVersion=1,
                requestFingerprint="original", executionStage="VALIDATING", worldSnapshot={"sessionId":"A"})
            self.send_response(409)
            self.end_headers()
            self.wfile.write(json.dumps(self.server.rejection).encode())
            return
        self.send_response(200)
        self.end_headers()
        known = body["commandId"] == "after-restart"
        self.wfile.write(json.dumps(dict(commandId=body["commandId"], commandType=body["commandType"],
                                         ok=known, status="SUCCEEDED" if known else "OUTCOME_UNKNOWN",
                                         protocolVersion=1)).encode())


class StdioTest(unittest.TestCase):
    def test_read_only(self):
        self.run_adapter(False)

    def test_slot_scoped_play(self):
        self.run_adapter(True)

    def run_adapter(self, play):
        with tempfile.TemporaryDirectory() as root, HTTPServer(("127.0.0.1", 0), Fixture) as http:
            self.state_root = root
            http.calls, http.sent = [], []
            http.human = True
            http.slot = 2
            http.session = http.snapshot = "A"
            Thread(target=http.serve_forever, daemon=True).start()
            try:
                asyncio.run(asyncio.wait_for(self.exercise(http, play), timeout=30))
            finally:
                http.shutdown()
            self.assertEqual([item["commandId"] for item in http.sent],
                             ["stale", "cmd-1", "after-restart"] if play else [])
            self.assertEqual(http.calls.count("POST"), 3 * int(play))

    async def exercise(self, http, play):
        script = Path(__file__).resolve().parents[1] / "bridge_mcp.py"
        config = StdioServerParameters(command=sys.executable, env={"LOCALAPPDATA": self.state_root},
                                       args=["-X", "utf8", str(script), "--port", str(http.server_port)])
        if play:
            config.args.extend(["--play-slot", "Save3"])
        async with stdio_client(config) as streams, ClientSession(*streams) as client:
            await client.initialize()
            tools = (await client.list_tools()).tools
            expected = {"bridge_health", "bridge_observe", "bridge_result", "bridge_inspect"}
            if play:
                expected.update({"bridge_act", "bridge_reconcile", "bridge_choices"})
            self.assertEqual({t.name for t in tools}, expected)

            async def call(name, error=False, **args):
                result = await client.call_tool("bridge_" + name, args)
                self.assertEqual(bool(result.is_error), error, result.content)
                if error:
                    self.assertNotIn("UnexpectedToolError", result.content[0].text)
                    return result.content[0].text
                return json.loads(result.content[0].text)

            self.assertTrue((await call("health"))["humanControl"])
            world = dict(session_id="A", scene="world")
            http.unavailable = True
            self.assertIn("GB_HELP[connection]", await call("observe", error=True, **world))
            http.unavailable = False
            self.assertEqual((await call("health"))["sessionId"], "A")
            initial = await call("observe", **world)
            rev = initial["revision"]
            if play:
                action = dict(session_id="A", revision=rev, command_id="cmd-1", command_type="camp_open", payload={})
                self.assertIn("HUMAN_CONTROL", await call("act", error=True, **action))
                http.human = False
                await call("act", error=True, **action)
                action["revision"] = (await call("observe", **world))["revision"]
                catalog = await call("choices", session_id="A", revision=action["revision"], command_type="camp_open")
                self.assertEqual(catalog["payloads"], [{}])
                await call("act", error=True, **dict(action, payload={"x": 3}))
                error = await call("act", error=True, **dict(action, revision="older"))
                self.assertIn("GB_HELP[refresh]", error)
                self.assertIn("画面变了", error)
                http.slot = 0
                self.assertIn("SAVE_SLOT", await call("act", error=True, **action))
                http.slot = 2
                rejected = await call("act", **dict(action, command_id="stale"))
                self.assertEqual(rejected["feedback"]["kind"], "refresh")
                original = dict(session_id="A", command_id="stale")
                self.assertTrue((await call("result", **original))["verifiedNotStarted"])
                http.rejection["requestFingerprint"] = "different"
                self.assertFalse((await call("result", **original))["verifiedNotStarted"])
                action["revision"] = (await call("observe", **world))["revision"]
                reply = await call("act", **action)
                self.assertEqual(reply["governanceState"], "RECONCILIATION_REQUIRED")
                self.assertEqual(reply["feedback"]["kind"], "unknown")
                self.assertFalse(reply["feedback"]["autoRetry"])
                self.assertEqual((await call("health"))["feedback"]["commandId"], "cmd-1")
                self.assertEqual(http.sent[0]["expectedStateHash"], "H")
                self.assertFalse((await call("reconcile", session_id="A", command_id="cmd-1"))["cleared"])
                await call("observe", **world)
                await call("act", error=True, **action)
                blocked = await call("act", **dict(action, command_id="cmd-2"))
                self.assertEqual(blocked["httpStatus"], 403)
                self.assertEqual(blocked["feedback"]["commandId"], "cmd-1")
                # A separate interpreter must see the lock even while A is alive.
                async with stdio_client(config) as other, ClientSession(*other) as restarted:
                    await restarted.initialize()
                    client = restarted
                    self.assertEqual((await call("health"))["feedback"]["commandId"], "cmd-1")
                    action["revision"] = (await call("observe", **world))["revision"]
                    self.assertEqual((await call("act", **dict(action, command_id="blocked")))["httpStatus"], 403)
                    original = dict(session_id="A", command_id="cmd-1")
                    self.assertEqual((await call("result", **original))["httpStatus"], 404)
                    self.assertFalse((await call("reconcile", **original))["cleared"])
                    http.settled = True
                    self.assertTrue((await call("reconcile", **original))["cleared"])
                    action["revision"] = (await call("observe", **world))["revision"]
                    await call("act", error=True, **action)
                    reply = await call("act", **dict(action, command_id="after-restart"))
                    self.assertTrue(reply["result"]["ok"])
                return
            self.assertEqual(initial["view"]["world"]["sceneMode"], "camp")
            self.assertEqual((await call("observe", since=rev, **world))["changed"], {})
            http.snapshot = "B"
            self.assertIn("another session", await call("observe", error=True, since=rev, **world))
            http.snapshot = "A"
            battle = await call("observe", session_id="A", scene="battle", since=rev)
            self.assertEqual(battle["view"]["kind"], "battle")
            receipt = await call("result", session_id="A", command_id="known")
            self.assertEqual(receipt["result"]["status"], "OUTCOME_UNKNOWN")
            missing = await call("result", session_id="A", command_id="missing")
            self.assertEqual(missing["httpStatus"], 404)
            self.assertIn("identity mismatch", await call("result", error=True, session_id="A", command_id="bad"))
            http.session = http.snapshot = "B"
            await call("observe", error=True, **world)
            fresh = await call("observe", session_id="B", scene="world", since=rev)
            self.assertEqual(fresh["view"]["receipt"]["sessionId"], "B")


if __name__ == "__main__":
    unittest.main()
