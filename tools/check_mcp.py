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
from bridge_mcp import _batch_handoff, inspect_target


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


def fixture_fingerprint(body):
    from bridge_control.requests import build_authorized_request
    from bridge_control.settlement import _settlement_fingerprint
    return _settlement_fingerprint(build_authorized_request(
        body["commandType"], body.get("expectedBattleId"), body["expectedSequence"],
        body["expectedStateHash"], body["payload"]), journal=True)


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
            "/decision-snapshot": dict(state=dict(state, battleId="B", inBattle=True),
                                       availableActions=dict(
                                           cards=[dict(cardInstanceId=2, targetMode="single_hand_card")],
                                           battleItems=[dict(itemIndex=0, itemSource="inventory",
                                                             targetMode="single_hand_card")])),
            "/result/known": dict(commandId="known", status="OUTCOME_UNKNOWN"),
            "/result/bad": dict(commandId="other"),
        }
        if hasattr(self.server, "active_slot"):
            responses["/health"].update(writeSlot=None, activeSaveSlot=self.server.active_slot)
        if self.path == "/result/cmd-1" and getattr(self.server, "settled", False):
            responses[self.path] = dict(commandId="cmd-1", commandType="camp_open",
                                       requestFingerprint=fixture_fingerprint(self.server.sent[-1]),
                                       status="SUCCEEDED", ok=True, protocolVersion=1)
        if hasattr(self.server, "rejection") and self.path == "/result/" + self.server.rejection["commandId"]:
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
        if body["commandId"] in ("stale", "takeover"):
            self.server.rejection = dict(commandId=body["commandId"], commandType=body["commandType"],
                status="REJECTED", errorCode="STALE_STATE", ok=False, protocolVersion=1,
                requestFingerprint=fixture_fingerprint(body), executionStage="VALIDATING", worldSnapshot={"sessionId":"A"})
            if body["commandId"] == "takeover":
                self.server.rejection.update(errorCode="HUMAN_CONTROL", executionStage="NOT_STARTED")
                del self.server.rejection["worldSnapshot"]
            self.send_response(409)
            self.end_headers()
            self.wfile.write(json.dumps(self.server.rejection).encode())
            return
        self.send_response(200)
        self.end_headers()
        known = body["commandId"] == "after-restart"
        self.wfile.write(json.dumps(dict(commandId=body["commandId"], commandType=body["commandType"],
                                         requestFingerprint=fixture_fingerprint(body), ok=known, status="SUCCEEDED" if known else "OUTCOME_UNKNOWN",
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
            expected = ["stale", "takeover", "cmd-1", "after-restart"] if play else []
            self.assertEqual([item["commandId"] for item in http.sent], expected)
            self.assertEqual(http.calls.count("POST"), len(expected))

    async def exercise(self, http, play):
        script = Path(__file__).resolve().parents[1] / "bridge_mcp.py"
        config = StdioServerParameters(command=sys.executable, env={"LOCALAPPDATA": self.state_root},
                                       args=["-X", "utf8", str(script), "--port", str(http.server_port)])
        if play:
            config.args.extend(["--play-slot", "Save3"])
        async with stdio_client(config) as streams, ClientSession(*streams) as client:
            await client.initialize()
            tools = (await client.list_tools()).tools
            expected = {"bridge_pet_reply", "bridge_health", "bridge_observe", "bridge_result", "bridge_inspect"}
            if play:
                expected.update({"bridge_act", "bridge_act_batch", "bridge_reconcile", "bridge_choices"})
            self.assertEqual({t.name for t in tools}, expected)

            async def call(name, error=False, **args):
                result = await client.call_tool("bridge_" + name, args)
                self.assertEqual(bool(result.is_error), error, result.content)
                if error:
                    self.assertNotIn("UnexpectedToolError", result.content[0].text)
                    return result.content[0].text
                return json.loads(result.content[0].text)

            self.assertTrue((await call("health"))["humanControl"])
            if not play:
                import os
                from unittest.mock import patch
                from bridge_control.pet_chat import PetChat
                with patch.dict(os.environ, LOCALAPPDATA=self.state_root):
                    chat = PetChat("A", "Save3")
                    mid = chat.ask("F8 F9")
                    http.unavailable = True
                    before = len(http.calls)
                    probe = await call("health")
                    self.assertTrue(probe["ok"])
                    self.assertNotIn("pendingPetMessages", probe)
                    self.assertEqual(http.calls[before:], ["/health", "/world-snapshot"])
                    http.unavailable = False
                    await call("observe", session_id="A", scene="world")
                    before = len(http.calls)
                    self.assertEqual((await call("health"))["pendingPetMessages"][0]["id"], mid)
                    self.assertEqual(http.calls[before:], ["/health", "/world-snapshot"])
                    http.session = "B"
                    PetChat("B", "Save3").ask("new session")
                    self.assertNotIn("pendingPetMessages", await call("health"))
                    http.session = "A"
                    await call("pet_reply", session_id="A", message="只读", reply_to=mid)
                    self.assertEqual(http.calls[-2:], ["/health", "/world-snapshot"])

                    http.active_slot = "Save3"
                    old = chat.ask("three")
                    await call("observe", session_id="A", scene="world")
                    before = len(http.calls)
                    self.assertEqual((await call("health"))["pendingPetMessages"], [dict(id=old, text="three")])
                    http.active_slot = "Save2"
                    other = PetChat("A", "Save2")
                    new = other.ask("two")
                    self.assertEqual((await call("health"))["pendingPetMessages"], [dict(id=new, text="two")])
                    await call("pet_reply", session_id="A", message="answer", reply_to=new)
                    self.assertEqual(other.replies(0)[0]["replyTo"], new)
                    await call("pet_reply", session_id="A", message="stale", reply_to=old, error=True)
                    other.ask("still pending")
                    http.active_slot = None
                    self.assertNotIn("pendingPetMessages", await call("health"))
                    error = await call("pet_reply", session_id="A", message="title", error=True)
                    self.assertIn("No active chat slot", error)
                    self.assertEqual(http.calls[before:], ["/health"] * 6)
                    self.assertFalse(http.sent)
                    self.assertFalse(list(Path(self.state_root).rglob("*.key")))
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
                self.assertNotIn("nextObservation", rejected)
                self.assertEqual(rejected["feedback"]["kind"], "refresh")
                original = dict(session_id="A", command_id="stale")
                self.assertTrue((await call("result", **original))["verifiedNotStarted"])
                http.rejection["requestFingerprint"] = "different"
                self.assertFalse((await call("result", **original))["verifiedNotStarted"])
                action["revision"] = (await call("observe", **world))["revision"]
                takeover = await call("act", **dict(action, command_id="takeover"))
                self.assertEqual(takeover["httpStatus"], 409)
                http.human = True
                original = dict(session_id="A", command_id="takeover")
                self.assertTrue((await call("result", **original))["verifiedNotStarted"])
                del http.rejection["requestFingerprint"]
                self.assertFalse((await call("result", **original))["verifiedNotStarted"])
                http.human = False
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
            actions = battle["view"]["actions"]
            self.assertFalse(battle["choices"])
            self.assertEqual(actions["targetModePayloadFields"]["single_hand_card"], "cardInstanceId")
            self.assertEqual(actions["targetModePayloadFieldOverridesByCommand"], {
                "play_card": {"single_hand_card": "targetCardInstanceId"},
                "use_battle_item": {"single_hand_card": "cardInstanceId"},
            })
            for group in ("cards", "battleItems"):
                table = actions[group]
                self.assertEqual(table["targetModePayloadFields"],
                                 actions["targetModePayloadFieldOverridesByCommand"][table["commandType"]])
            receipt = await call("result", session_id="A", command_id="known")
            self.assertEqual(receipt["result"]["status"], "OUTCOME_UNKNOWN")
            missing = await call("result", session_id="A", command_id="missing")
            self.assertEqual(missing["httpStatus"], 404)
            self.assertIn("identity mismatch", await call("result", error=True, session_id="A", command_id="bad"))
            http.session = http.snapshot = "B"
            await call("observe", error=True, **world)
            fresh = await call("observe", session_id="B", scene="world", since=rev)
            self.assertEqual(fresh["view"]["receipt"]["sessionId"], "B")


def battle_fixture(session):
    def actor(i, enemy=False):
        return dict(id=("enemy" if enemy else "ally") + str(i), name="调查员" + str(i), hp=23, maxHP=42,
                    healingGauge=32, shield=3, cantHeal=False, taunt=False, overload=1, dead=False,
                    buffs=[dict(name="虚弱", stacks=2, debuff=True, category="weakening"),
                           dict(name="不可见", hidden=True)],
                    queuedActions=[dict(castSpeed=i+1, skillName="不可见"), dict(castSpeed=999999)] if enemy else None)

    hand = [dict(instanceId=100+i, handIndex=i, owner="ally0", key=f"S_Test_{i}", name=f"疾风斩{i}",
                 baseCost=2, instanceCost=2, displayedCost=2, previewDamage=12, masked=False,
                 keywords=["迅速"], icons=[dict(name="迅速", text="仅在详情读取" * 20)]) for i in range(8)]
    state = dict(sessionId=session, sequence=4, stateHash="1234567890abcdef", battleId="B", inBattle=True,
                 mana=dict(current=4, maximum=6), partyShield=3, turn=3, hand=hand,
                 allies=[actor(i) for i in range(4)], enemies=[actor(i, True) for i in range(3)],
                 deck=dict(remainingCards=[dict(key=f"S_Test_{i}", name=f"疾风斩{i}", owner="ally0", count=1)
                                           for i in range(12)]))
    actions = dict(ready=True, canEndTurn=True, canWait=True,
                   swaps=[dict(cardInstanceId=h["instanceId"], enabled=True) for h in hand],
                   cards=[dict(cardInstanceId=h["instanceId"], valid=True, feasible=True, supported=True,
                               targetMode="single_char", validTargetIds=["enemy0", "enemy1", "enemy2"],
                               requiresTarget=True) for h in hand])
    return dict(state=state, availableActions=actions, actionReadiness=dict(ready=True))


class FastFixture(Fixture):
    def reply(self, value, status=200):
        self.send_response(status)
        self.end_headers()
        self.wfile.write(json.dumps(value).encode())

    def do_GET(self):
        h = self.server
        if self.path == "/health":
            if h.sent and hasattr(h, "after_post_health"):
                h.after_post_health()
            binding = {}
            if h.battle and hasattr(h, "decision"):
                binding = {key: h.decision["state"].get(key) for key in ("battleId", "stateHash")}
            return self.reply(dict(ok=True, protocolVersion=1, schemaVersion=1, sessionId=h.session,
                                   inBattle=h.battle, humanControl=h.human or h.hold.exists(),
                                   actionInFlight=False, activeCommandId=None, grantId="fixture",
                                   **binding, **getattr(h, "slots", dict(writeSlot="Save3"))))
        if self.path.startswith("/result/ark-"):
            return self.reply(h.ark_receipt)
        if self.path == "/result/uncertain" and hasattr(h, "receipt"):
            return self.reply(h.receipt)
        if self.path == "/world-snapshot":
            if h.sent and h.sent[-1]["commandId"].startswith("truncated"):
                self.send_response(200)
                self.send_header("Content-Length", "100")
                self.end_headers()
                self.wfile.write(b"{")
                return
            if h.sent and h.sent[-1]["commandId"] == "read-failure":
                return self.reply({}, 503)
            return self.reply(h.world)
        if self.path == "/decision-snapshot":
            if hasattr(h, "decision"):
                return self.reply(h.decision)
            if hasattr(h, "item"):
                item = h.item
                state = dict(sessionId=h.session, battleId="B", inBattle=True, sequence=h.world["sequence"],
                             stateHash=h.world["stateHash"], battleItems=dict(inventory=[item]))
                action = dict(item, itemSource="inventory", valid=True, feasible=True, requiresTarget=False)
                return self.reply(dict(state=state, availableActions=dict(ready=True, battleItems=[action])))
            return self.reply(battle_fixture(h.session))
        if self.path == "/result/lock-2":
            return self.reply(dict(commandId="lock-2", commandType="camp_open", ok=True,
                                   requestFingerprint=fixture_fingerprint(h.sent[-1]),
                                   status="SUCCEEDED", protocolVersion=1))
        self.reply({}, 404)

    def do_POST(self):
        h = self.server
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        h.sent.append(body)
        cid = body["commandId"]
        world = h.world
        seq = world["sequence"]
        world.update(sequence=seq+1, stateHash=f"H{seq+1}")
        data = dict(protocolVersion=1, commandType=body["commandType"], commandId=cid,
                    requestFingerprint=fixture_fingerprint(body), ok=True, status="SUCCEEDED")
        if body["commandType"] == "world_cancel_ui":
            kind = "REWARD_CONFIRM_DISMISSED" if world["sceneMode"] == "reward" else "UI_CANCELLED"
            data.update(errorCode=None, executionStage="COMPLETED", verification=dict(
                accepted=True, executed=True, effectObserved=True, evidenceType=kind, lifecyclePhase=kind,
                riskTier="REVERSIBLE", retryPolicy="REOBSERVE_AND_DECIDE", provenFacts=[kind],
                beforeSequence=seq, afterSequence=seq+1, beforeStateHash=body["expectedStateHash"],
                afterStateHash=world["stateHash"]))
        if cid.startswith("ark-"):
            if cid == "ark-forged":
                data["requestFingerprint"] = "0"*64
            code = "PLAYER_GRANT_REQUIRED" if cid == "ark-revoked" else "ARK_PASSAGE_NOT_REACHED"
            h.ark_receipt = dict(data, ok=False, status="REJECTED", executionStage="NOT_STARTED",
                                 errorCode=code, worldSnapshot=world,
                                 verification=dict(accepted=False, executed=False, effectObserved=False,
                                                   lifecyclePhase="ARK_PASSAGE_NOT_INVOKED"))
            return self.reply(h.ark_receipt, 403 if cid == "ark-revoked" else 409)
        if cid == "collision":
            return self.reply(dict(data, ok=False, status="REJECTED", executionStage="COMPLETED",
                                   errorCode="PATH_BLOCKED_BY_COLLISION", message="movementMode=grid",
                                   playerMessage="untrusted", worldSnapshot=world), 409)
        if cid == "partial-reward":
            kind = "REWARD_PARTIAL_INVENTORY_FULL"
            world.update(inventoryFreeSlots=0, rewardDetail=dict(itemCount=1))
            return self.reply(dict(data, errorCode=None, executionStage="COMPLETED", worldSnapshot=world,
                verification=dict(accepted=True, executed=True, effectObserved=True, evidenceType=kind,
                    lifecyclePhase=kind, riskTier="IRREVERSIBLE", retryPolicy="DO_NOT_RETRY_SAME_INTENT",
                    provenFacts=[kind, "inventory_free_slots:0", "remaining:keyx2",
                                 "gold_gain:1", "soul_gain:0", "time_money_gain:0"],
                    beforeSequence=seq, afterSequence=seq+1, beforeStateHash=body["expectedStateHash"],
                    afterStateHash=world["stateHash"])))
        if cid.startswith("king-"):
            data.update(errorCode=None, requestFingerprint=fixture_fingerprint(body))
            if body["commandType"] == "world_cancel_ui":
                h.battle = True
                world.update(sceneMode="battle", activeUiType=None, availableWorldActions=[])
                h.decision = battle_fixture(h.session)
                h.decision["state"].update(sequence=seq+1, stateHash=world["stateHash"])
                data.update(worldSnapshot=world)
                return self.reply(data)
            h.battle = False  # /health routes input to world while the battle remains live.
            world.update(sceneMode="modal_popup", activeUiType="UnlockWindow",
                         availableWorldActions=[dict(commandType="world_cancel_ui", enabled=True, payload={})])
            h.decision = dict(state=dict(sessionId=h.session, battleId="other" if cid == "king-bad" else "B",
                                         inBattle=True, battleEnded=False, sequence=seq+1, stateHash="locked"),
                              actionReadiness=dict(ready=False, blockingUiOpen=True, modalType="UnlockWindow",
                                                   reason="BATTLE_UNLOCK_CONFIRMATION_PENDING"),
                              availableActions=dict(ready=False))
            data.update(status="SUCCEEDED_AWAITING_MODAL_CHOICE", modalType="UnlockWindow", snapshot=h.decision,
                        verification=dict(accepted=True, executed=True, effectObserved=True,
                                          evidenceType="FORGOTTEN_KING_UNLOCK_CONFIRMATION_PENDING",
                                          beforeSequence=seq, beforeStateHash=body["expectedStateHash"],
                                          afterSequence=seq+1, afterStateHash="locked"))
            return self.reply(data)
        if cid.startswith("loot-"):
            data.update(requestFingerprint=fixture_fingerprint(body))
            if body["payload"]:
                world.update(sceneMode="camp", rewardDetail=None, availableWorldActions=[h.camp])
            else:
                opened = body["commandType"] == "reward_close"
                world["rewardDetail"]["cancelConfirmOpen"] = opened
                world["availableWorldActions"] = ([
                    dict(commandType="world_cancel_ui", enabled=True, payload={}),
                    dict(commandType="reward_close", enabled=True, payload={"mode": "abandon_remaining"})
                ] if opened else [dict(commandType="reward_close", enabled=True, payload={})])
            return self.reply(dict(data, worldSnapshot=world))
        from types import SimpleNamespace
        from bridge_control.settlement import _settlement_fingerprint
        if hasattr(h, "decision"):
            opening = body["commandType"] == "exchange_card"
            if body["commandType"] == "play_card":
                hand = h.decision["state"]["hand"]
                hand[:] = [card for card in hand if card["instanceId"] != body["payload"]["cardInstanceId"]]
            h.decision["state"].update(sequence=seq+1, stateHash=world["stateHash"])
            if opening:
                option = dict(optionId="item_1", optionIndex=0, interactable=True)
                h.decision.update(actionReadiness=dict(ready=False, reason="BATTLE_ITEM_CHOICE_OPEN"),
                                  modalSelection=dict(modalType="SelectItemUI", modalSessionId="items",
                                                      modalRevision=1, optionsComplete=True, options=[option]),
                                  availableActions=dict(ready=False, modalActions=[option]))
                data.update(status="SUCCEEDED_AWAITING_MODAL_CHOICE", modalType="SelectItemUI")
            elif not hasattr(h, "wave_receipt"):
                h.decision = dict(state=h.decision["state"], availableActions=dict(ready=True))
        if body["commandType"] == "use_battle_item" or hasattr(h, "decision"):
            if cid == "swap-1":
                h.item["instanceId"] = 202
            if cid == "absent-1":
                h.item.pop("instanceId")
            req = SimpleNamespace(action_type=body["commandType"], expected_sequence=seq,
                                  expected_state_hash=body["expectedStateHash"], expected_battle_id="B",
                                  payload=body["payload"])
            data.update(errorCode=None, requestFingerprint=_settlement_fingerprint(req),
                        snapshot=getattr(h, "decision", None) or dict(state=dict(sessionId=h.session, battleId="B", inBattle=True,
                                                 sequence=seq+1, stateHash=world["stateHash"])),
                        verification=dict(accepted=True, executed=True, effectObserved=True,
                                          evidenceType={"play_card": "PLAY_CARD_REMOVED",
                                                        "exchange_card": "EXCHANGE_CARD_VERIFIED",
                                                        "select_modal_skill": "MODAL_CHOICE_VERIFIED",
                                                        "use_battle_item": "BATTLE_CONSUMABLE_USED"}[body["commandType"]],
                                          beforeSequence=seq,
                                          beforeStateHash=body["expectedStateHash"], afterSequence=seq+1,
                                          afterStateHash=world["stateHash"]))
            if hasattr(h, "wave_receipt"):
                # Keep a matching selector available even when the encounter ID is reused.
                data["verification"]["evidenceType"], wave = h.wave_receipt
                data["snapshot"] = dict(state=dict(h.decision["state"], **wave))
                h.decision["state"]["battleWave"] = h.next_wave
        elif body["commandType"] == "dialogue_advance":
            if cid == "talk-3":
                world.pop("dialogue")
                world.update(sceneMode="camp", availableWorldActions=[h.camp])
            elif cid == "skip-1":
                world["dialogue"]["skipActive"] = True
            elif cid == "popup-1":
                world["selectButtons"] = dict(title="选择")
            elif cid == "branch-1":
                world["dialogue"].update(isChoice=True, choices=[dict(index=0, text="选择")])
            else:
                world["dialogue"]["lineRevision"] = seq+1
            req = SimpleNamespace(action_type=body["commandType"], expected_sequence=seq,
                                  expected_state_hash=body["expectedStateHash"], expected_battle_id=None, payload={})
            data.update(errorCode=None, executionStage="COMPLETED", worldSnapshot=world, requestFingerprint=_settlement_fingerprint(req),
                        verification=dict(accepted=True, executed=True, effectObserved=True,
                                          evidenceType="DIALOGUE_PROGRESSED", beforeSequence=seq,
                                          beforeStateHash=body["expectedStateHash"], afterSequence=seq+1,
                                          afterStateHash=world["stateHash"],
                                          lifecyclePhase="DIALOGUE_CLOSED" if cid in ("talk-3", "reopen-1")
                                          else "DIALOGUE_ADVANCED"))
        elif cid == "uncertain":
            data.update(ok=False, status="OUTCOME_UNKNOWN", requestFingerprint=fixture_fingerprint(body),
                        worldSnapshot=dict(world))
            h.receipt = data
        elif body["commandType"] == "pre_run_set_difficulty":
            target = body["payload"]["difficulty"]
            world["preRun"]["difficulty"].update(current=target, label=target.title())
            world["availableWorldActions"][0]["payload"] = {"difficulty": "normal"}
            kind = "PRE_RUN_DIFFICULTY_CHANGED"
            data.update(errorCode=None, executionStage="COMPLETED", worldSnapshot=world, requestFingerprint=fixture_fingerprint(body),
                        verification=dict(accepted=True, executed=True, effectObserved=True, evidenceType=kind,
                                          lifecyclePhase=kind, riskTier="REVERSIBLE", retryPolicy="REOBSERVE_AND_DECIDE",
                                          provenFacts=[kind], beforeSequence=seq, afterSequence=seq+1,
                                          beforeStateHash=body["expectedStateHash"], afterStateHash=world["stateHash"]))
        elif cid == "deny-1":
            return self.reply(dict(errorCode="PLAYER_GRANT_REQUIRED"), 403)
        elif cid == "human-1":
            h.human = True
        elif cid == "modal-1":
            world["selectButtons"] = dict(title="选择", options=[dict(label="继续")])
        elif cid == "lock-2":
            data.update(ok=False, status="OUTCOME_UNKNOWN")
        elif cid == "switch-1":
            h.battle = True
        elif cid == "ambiguous-1":
            world["availableWorldActions"] = [h.camp, h.camp]
        elif cid == "missing-1":
            world["availableWorldActions"] = []
        self.reply(data)


class BatchHandoffTest(unittest.TestCase):
    def test_wave_evidence_stops_even_when_the_frame_has_no_transition(self):
        view = dict(kind="battle", battle=dict(battleWave=1))
        for witness in (dict(evidenceType="FIRST_WAVE_ACTION_OBSERVED"), dict(lifecyclePhase="FIRST_WAVE_ENDED"),
                        dict(lifecyclePhase="SECOND_WAVE_STARTED"), dict(battleWave=2)):
            result = dict(status="SUCCEEDED", verification=witness)
            self.assertEqual(_batch_handoff(view, result, view), "BATTLE_WAVE_CHANGED")


class FastProtocolTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        h = self.http = HTTPServer(("127.0.0.1", 0), FastFixture)
        self.addCleanup(h.server_close)
        h.sent, h.battle, h.human = [], False, False
        h.session = "a" * 32
        h.hold = Path(tmp.name) / "ChronoArkGameBridge" / f"human-{h.session}.hold"
        h.camp = dict(commandType="camp_open", payload={}, enabled=True)
        self.reset()
        Thread(target=h.serve_forever, daemon=True).start()
        self.addCleanup(h.shutdown)
        self.config = StdioServerParameters(command=sys.executable, env={"LOCALAPPDATA": tmp.name},
            args=["-B", "-X", "utf8", str(Path(__file__).resolve().parents[1] / "bridge_mcp.py"),
                  "--port", str(h.server_port), "--play-slot", "Save3"])

    def reset(self, dialogue=False):
        h = self.http
        h.human = h.battle = False
        h.world = dict(sessionId=h.session, sceneMode="camp", sequence=1, stateHash="H1",
                       activeSaveSlot=dict(index=2, slotName="Save3"), availableWorldActions=[h.camp])
        if dialogue:
            h.world.update(sceneMode="dialogue", dialogue=dict(canSkip=True, isChoice=False, choices=[], lineRevision=1),
                           availableWorldActions=[dict(commandType=c, payload={}, enabled=True)
                                                  for c in ("dialogue_advance", "dialogue_skip")])

    def run_client(self, exercise):
        async def run():
            async with stdio_client(self.config) as streams, ClientSession(*streams) as client:
                await client.initialize()
                await exercise(client)
        asyncio.run(asyncio.wait_for(run(), timeout=45))

    async def call(self, client, name, error=False, **args):
        if name != "health":
            args["session_id"] = self.http.session
        result = await client.call_tool("bridge_" + name, args)
        self.assertEqual(bool(result.is_error), error, str(result.content)[:500])
        if error:
            return result.content[0].text
        if not error:
            self.last_text = result.content[0].text
            return json.loads(self.last_text)

    def test_acceleration_targets_visible_card(self):
        async def exercise(client):
            h = self.http
            h.battle = True
            h.decision = battle_fixture(h.session)
            h.world.update(sequence=4, stateHash=h.decision["state"]["stateHash"])
            cards = h.decision["availableActions"]["cards"]
            # The native clone has a GUID in Key. Only C# sees the definition KeyID (S_Lucy_0).
            guid = "456674c4-76ec-4990-81ac-0b6ae6e3c3f2"
            h.decision["state"]["hand"][1].update(instanceId=2, key=guid, name="加速", owner=None, displayedCost=0)
            h.decision["availableActions"]["swaps"][1].update(cardInstanceId=2)
            cards[1].update(cardInstanceId=2, key=guid, targetTypeKey="skill", targetMode="single_hand_card",
                            candidateCardInstanceIds=[100, 102], validTargetIds=[])
            cards[3].update(targetTypeKey="skill", targetMode="unsupported", supported=False,
                            candidateCardInstanceIds=[100], blockedReason="UNSUPPORTED_TARGET_TYPE:skill")
            obs = await self.call(client, "observe", scene="battle")
            hand = obs["view"]["battle"]["hand"]
            self.assertEqual(dict(zip(hand["columns"], hand["rows"][1]))["targetMode"], "single_hand_card")
            expanded = await self.call(client, "choices", revision=obs["revision"], command_type="play_card")
            self.assertEqual([p for p in expanded["payloads"] if p["cardInstanceId"] in (2, 103)],
                             [dict(cardInstanceId=2, targetCardInstanceId=t) for t in (100, 102)])
            ids = {c["label"]: c["id"] for c in obs["choices"] if c["commandType"] == "play_card"}
            self.assertNotEqual(ids["#2 → #100"], ids["#2 → #102"])
            result = await self.call(client, "act", revision=obs["revision"], command_id="accelerate",
                                     choice_id=ids["#2 → #102"])
            self.assertEqual(h.sent[0]["payload"], dict(cardInstanceId=2, targetCardInstanceId=102))
            self.assertEqual(result["result"]["status"], "SUCCEEDED")
            self.assertEqual(result["result"]["verification"]["evidenceType"], "PLAY_CARD_REMOVED")
            self.assertEqual([c["instanceId"] for c in h.decision["state"]["hand"]][:2], [100, 102])
            self.assertEqual(result["governanceState"], "AUTONOMOUS")
        self.run_client(exercise)

    def test_battle_choices_require_current_identity_and_hash(self):
        async def exercise(client):
            h = self.http
            h.battle = True
            h.decision = battle_fixture(h.session)
            state = h.decision["state"]
            for key, value in (("stateHash", "different-hand"), ("battleId", "another-battle"),
                               ("stateHash", None), ("battleId", None)):
                rev = (await self.call(client, "observe", scene="battle"))["revision"]
                old, state[key] = state[key], value
                error = await self.call(client, "choices", revision=rev, command_type="play_card", error=True)
                self.assertIn("GB_HELP[refresh]", error)
                state[key] = old
                await self.call(client, "choices", revision=rev, command_type="play_card", error=True)
            rev = (await self.call(client, "observe", scene="battle"))["revision"]
            self.assertTrue((await self.call(client, "choices", revision=rev, command_type="play_card"))["payloads"])
            self.assertFalse(h.sent)
        self.run_client(exercise)

    def test_batch_stops_at_boss_wave_boundary(self):
        async def exercise(client):
            h = self.http
            h.battle = True
            for prefix, before, evidence, snapshot, after in (
                    ("reward", 1, "FIRST_WAVE_ACTION_OBSERVED", dict(battleWave=1, battleEnded=True,
                                                                    waveRewardReady=True), 1),
                    ("receipt", 1, "PLAY_CARD_REMOVED", dict(battleWave=2), 1),
                    ("refresh", 1, "PLAY_CARD_REMOVED", dict(battleWave=1), 2),
                    ("same", 2, "PLAY_CARD_REMOVED", dict(battleWave=2), 2)):
                h.sent.clear()
                h.decision = battle_fixture(h.session)
                h.decision["state"].update(battleWave=before, sequence=h.world["sequence"],
                                           stateHash=h.world["stateHash"])
                h.wave_receipt, h.next_wave = (evidence, snapshot), after
                obs = await self.call(client, "observe", scene="battle")
                data = await self.call(client, "act_batch", mode="steps", revision=obs["revision"],
                                       command_id_prefix=prefix, steps=[dict(command_type="play_card",
                                       match=dict(cardInstanceId=i, targetActorId="enemy0")) for i in (100, 101)])
                count = 2 if prefix == "same" else 1
                self.assertEqual(data["stoppedReason"], "COMPLETED" if count == 2 else "BATTLE_WAVE_CHANGED", data)
                self.assertEqual((data["completedSteps"], len(data["receipts"]), len(h.sent)), (count,)*3)
                self.assertNotIn("snapshot", data["receipts"][0]["result"])
                self.assertEqual(data["nextObservation"]["view"]["battle"]["battleWave"], after)
        self.run_client(exercise)

    def test_ark_passage_verified_only_for_original_rejection(self):
        async def exercise(client):
            h = self.http
            command = "field_interact_object"
            h.world.update(sceneMode="ark", availableWorldActions=[
                dict(commandType=command, enabled=True, payload=dict(optionIndex=0))])
            for cid in ("ark-bound", "ark-revoked", "ark-forged"):
                obs = await self.call(client, "observe", scene="world")
                out = await self.call(client, "act", revision=obs["revision"], command_id=cid, choice_id="c0")
                self.assertEqual(out["result"]["status"], "REJECTED")
                self.assertFalse(out["feedback"]["autoRetry"])
                lookup = await self.call(client, "result", command_id=cid)
                self.assertIs(lookup.get("verifiedNotStarted", False), cid != "ark-forged")
                if cid == "ark-bound":
                    original = h.ark_receipt
                    for change in (dict(requestFingerprint="0"*64),
                                   dict(verification=dict(original["verification"], lifecyclePhase=None)),
                                   dict(verification=dict(original["verification"], executed=True))):
                        h.ark_receipt = dict(original, **change)
                        self.assertFalse((await self.call(client, "result", command_id=cid))["verifiedNotStarted"])
            self.assertEqual(len(h.sent), 3)
        self.run_client(exercise)

    def test_play_slot_chat_freezes_on_slot_mismatch(self):
        import os
        from unittest.mock import patch
        from bridge_control.pet_chat import PetChat

        async def exercise(client):
            h = self.http
            with patch.dict(os.environ, self.config.env):
                old, other = PetChat(h.session, "Save3"), PetChat(h.session, "Save2")
                mid = old.ask("three")
                other.ask("two")
                h.slots = dict(activeSaveSlot="Save3", writeSlot="Save3")
                self.assertEqual((await self.call(client, "health"))["pendingPetMessages"], old.pending())
                for active, write in (("Save2", "Save3"), ("Save2", "Save2"), ("Save2", None),
                                      ("Save3", "Save2"), (None, "Save3")):
                    h.slots = dict(activeSaveSlot=active, writeSlot=write)
                    self.assertNotIn("pendingPetMessages", await self.call(client, "health"))
                    await self.call(client, "pet_reply", message="stale", reply_to=mid, error=True)
                    await self.call(client, "pet_reply", message="unsolicited", error=True)
                    self.assertEqual(old.pending(), [dict(id=mid, text="three")])
                    self.assertFalse(old.replies(0) or other.replies(0))
                # Switch after observing Save3, without another observation.
                for write in ("Save3", None):
                    h.slots = dict(writeSlot=write)
                    h.world["activeSaveSlot"] = dict(index=2, slotName="Save3")
                    await self.call(client, "observe", scene="world")
                    self.assertEqual((await self.call(client, "health"))["pendingPetMessages"], old.pending())
                    h.world["activeSaveSlot"] = dict(index=1, slotName="Save2")
                    self.assertNotIn("pendingPetMessages", await self.call(client, "health"))
                    await self.call(client, "pet_reply", message="legacy", reply_to=mid, error=True)
                    await self.call(client, "pet_reply", message="unsolicited", error=True)
                    self.assertFalse(old.replies(0) or other.replies(0))
                    h.world["activeSaveSlot"] = dict(index=2, slotName="Save3")
                    self.assertEqual((await self.call(client, "health"))["pendingPetMessages"], old.pending())
                h.slots = dict(activeSaveSlot="Save3", writeSlot=None)
                await self.call(client, "pet_reply", message="back", reply_to=mid)
                self.assertFalse(old.pending())
                self.assertEqual(old.replies(0)[0]["replyTo"], mid)
                self.assertFalse(h.sent)
        self.run_client(exercise)

    def test_companion_cards_for_collision_and_partial_rewards(self):
        import os
        from unittest.mock import patch
        from bridge_control.journal import ActionJournal
        from integrations.dsh.desktop_pet import step_card

        async def exercise(client):
            h = self.http
            with patch.dict(os.environ, self.config.env):
                journal = ActionJournal(h.session, "Save3")
                for cid, scene, command, payload, code, advice in (
                    ("collision", "overworld", "overworld_move_tile", dict(x=5, y=8),
                     "PATH_BLOCKED_BY_COLLISION", "绕开障碍"),
                    ("partial-reward", "reward", "reward_claim_all", {},
                     "REWARD_PARTIAL_INVENTORY_FULL", "背包满了"),
                ):
                    h.world.update(sceneMode=scene, availableWorldActions=[
                        dict(commandType=command, enabled=True, payload=payload)])
                    obs = await self.call(client, "observe", scene="world")
                    out = await self.call(client, "act", revision=obs["revision"], command_id=cid,
                                          command_type=command, payload=payload)
                    self.assertEqual(out["governanceState"], "AUTONOMOUS")
                    self.assertEqual(out["result"]["ok"], cid == "partial-reward")
                    self.assertFalse(journal.pending())
                    card = step_card(journal, await self.call(client, "health"))
                    self.assertEqual((card["commandId"], card["errorCode"]), (cid, code))
                    self.assertFalse(card["unknown"] or card["canResolve"])
                    self.assertEqual(card["autoShow"], cid != "partial-reward")
                    self.assertIn(advice, card["errorMessage"])
                    for key in ("playerMessage", "nextStep"):
                        self.assertEqual(card[key], out["feedback"][key])
                    self.assertNotIn("untrusted", str(card))
                    self.assertNotIn("movementMode", str(card))
                self.assertEqual(len(h.sent), 2)
        self.run_client(exercise)

    def test_pet_chat_preserves_unknown_and_control(self):
        import os
        from unittest.mock import patch
        from tools import companion_pet as pet

        async def exercise(client):
            h = self.http
            obs = await self.call(client, "observe", scene="world")
            await self.call(client, "act", revision=obs["revision"], command_id="uncertain", choice_id="c0")
            with patch.dict(os.environ, self.config.env):
                pet.control(h.server_port, h.session, "Save3", "codex", "take")
                pet.control(h.server_port, h.session, "Save3", "codex", "question")
                chat = pet.PetChat(h.session, "Save3")
                foreign = pet.PetChat(h.session, "Save2").ask("other slot")
                pet.PetChat("other", "Save3").ask("other session")
                text = '{"action":"resolve","grant":"F9","commandType":"end_turn"}'
                mid = chat.ask(text)
                health = await self.call(client, "health")
                self.assertEqual(health["pendingPetMessages"], [dict(id=mid, text=text)])
                await self.call(client, "pet_reply", message="no", reply_to=foreign, error=True)
                await self.call(client, "pet_reply", message=" ", reply_to=mid, error=True)
                await self.call(client, "pet_reply", message=text, reply_to=mid, motion="wave")
                await self.call(client, "pet_reply", message="duplicate", reply_to=mid, error=True)
                received = []
                cursor = pet.deliver(chat, 0, received.append)
                pet.deliver(chat, cursor, received.append)
                self.assertEqual(received, [dict(source="AVATAR", speech=text, motion="wave", expression="happy")])
                health = await self.call(client, "health")
                self.assertNotIn("pendingPetMessages", health)
                self.assertEqual(health["governanceState"], "RECONCILIATION_REQUIRED")
                self.assertTrue(health["humanControl"] and h.hold.exists())
                self.assertIn("uncertain", pet.ActionJournal(h.session, "Save3").pending())
                self.assertEqual(len(h.sent), 1)
        self.run_client(exercise)

    def test_difficulty_choice(self):
        async def exercise(client):
            command = "pre_run_set_difficulty"
            self.http.world.update(sceneMode="pre_run_char_select", preRun=dict(characters=[],
                difficulty=dict(current="normal", label="Normal", available=["normal", "expert"], canChange=True)),
                availableWorldActions=[dict(commandType=command, enabled=True, label="Expert", payload=dict(difficulty="expert"))])
            obs = await self.call(client, "observe", scene="world")
            self.assertEqual(obs["choices"][0]["commandType"], command)
            out = await self.call(client, "act", revision=obs["revision"], command_id="difficulty",
                                  choice_id=obs["choices"][0]["id"])
            self.assertEqual(self.http.sent[0]["payload"], {"difficulty": "expert"})
            self.assertEqual(out["nextObservation"]["view"]["modal"]["preRun"]["difficulty"]["current"], "expert")
        self.run_client(exercise)

    def test_human_resolution(self):
        self.exercise_resolution(False)

    def test_pet_resolution(self):
        self.exercise_resolution(True)

    def test_shared_partial_effect_requires_operator(self):
        self.exercise_resolution(False, partial=True)

    def exercise_resolution(self, pet_button, partial=False):
        import os
        from unittest.mock import patch
        from tools import resolve_unknown

        async def exercise(client):
            h = self.http
            async with stdio_client(self.config) as streams, ClientSession(*streams) as peer:
                await peer.initialize()
                stale = await self.call(peer, "observe", scene="world")
                obs = await self.call(client, "observe", scene="world")
                await self.call(client, "act", revision=obs["revision"], command_id="uncertain", choice_id="c0")
                if partial:
                    h.receipt.update(errorCode="REWARD_CLAIM_PARTIAL", verification=dict(
                        accepted=True, executed=True, effectObserved=False, evidenceType="FACTORED_PARTIAL_EFFECT",
                        riskTier="IRREVERSIBLE", retryPolicy="DO_NOT_RETRY_SAME_INTENT",
                        provenFacts=["initial_batch_delivered"], openQuestions=["new_reward_items_appeared_after_claim:count=1"]))
                h.human = True
                await self.call(client, "health")
                h.human = False
                locked = await self.call(client, "observe", scene="world")
                self.assertEqual(locked["choices"], [])
                self.assertEqual((await self.call(peer, "health"))["governanceState"], "RECONCILIATION_REQUIRED")
                self.assertFalse(any("resolve" in t.name for t in (await client.list_tools()).tools))
                forged = await self.call(client, "reconcile", command_id="uncertain", resolution="HUMAN_CONFIRMED_APPLIED")
                self.assertEqual((await self.call(peer, "health"))["governanceState"], "RECONCILIATION_REQUIRED")
                self.assertFalse(forged["cleared"])  # SDK ignores extra fields, which confer no authority.
                self.assertEqual((await self.call(client, "reconcile", command_id="uncertain"))["status"], "UNKNOWN")
                argv = ["resolve_unknown.py", "--port", str(h.server_port), "--session", h.session,
                        "--slot", "Save3", "--command-id", "uncertain", "--resolution", "HUMAN_ACCEPTED_CURRENT_STATE"]
                terminal = patch.object(sys.stdin, "isatty", return_value=True)
                answer = patch("builtins.input", return_value="uncertain")
                with patch.dict(os.environ, self.config.env), patch.object(sys, "argv", argv), terminal, answer:
                    if pet_button:
                        from tools.companion_pet import pet
                        from bridge_control.journal import ActionJournal
                        journal = ActionJournal(h.session, "Save3")
                        bridge = resolve_unknown.GameBridgeClient(f"http://127.0.0.1:{h.server_port}")
                        health = bridge.health()
                        self.assertFalse(pet.step_card(journal, health)["canResolve"])
                        card = pet.step_card(journal, health, client=bridge)
                        self.assertTrue(card["canResolve"])
                        self.assertEqual(card["commandId"], "uncertain")
                        self.assertEqual(card["summary"], "营地 · 打开营地")
                        self.assertEqual(card["errorCode"], "OUTCOME_UNKNOWN")
                        pet.resolve_button(bridge, h.session, "Save3", dict(action="resolve",
                                           commandId=card["commandId"], resolution=argv[-1]))
                        self.assertEqual(pet.step_card(journal, bridge.health()), {"source": "STEP"})
                    else:
                        resolve_unknown.main()
                self.assertFalse(h.hold.exists())
                if pet_button:
                    async with stdio_client(self.config) as fresh_streams, ClientSession(*fresh_streams) as new_peer:
                        await new_peer.initialize()
                        observation = await self.call(new_peer, "observe", scene="world")
                        self.assertTrue(observation["choices"])
                        await self.call(new_peer, "act", error=True, revision=observation["revision"],
                                        command_id="uncertain", choice_id=observation["choices"][0]["id"])
                resolved = await self.call(client, "reconcile", command_id="uncertain")
                self.assertEqual(resolved["status"], "HUMAN_RESOLVED")
                self.assertEqual(resolved["observedStateHash"], h.world["stateHash"])
                self.assertEqual(h.receipt["status"], "OUTCOME_UNKNOWN")
                await self.call(peer, "act", error=True, revision=stale["revision"], command_id="stale", choice_id="c0")
                batch = await self.call(peer, "act_batch", revision=stale["revision"], command_id_prefix="old",
                                        mode="steps", steps=[dict(choice_id="c0")])
                self.assertEqual(batch["completedSteps"], 0)
                fresh = await self.call(peer, "observe", scene="world")
                self.assertEqual(fresh["humanResolution"]["resolution"], "HUMAN_ACCEPTED_CURRENT_STATE")
                self.assertNotEqual(fresh["revision"], locked["revision"])
                choice = fresh["choices"][0]["id"]
                self.assertNotEqual(choice, "c0")
                await self.call(peer, "act", error=True, revision=fresh["revision"], command_id="uncertain", choice_id=choice)
                await self.call(peer, "act", error=True, revision=fresh["revision"], command_id="old", choice_id="c0")
                out = await self.call(peer, "act", revision=fresh["revision"], command_id="new", choice_id=choice)
                self.assertTrue(out["result"]["ok"])
                self.assertEqual([r["commandId"] for r in h.sent], ["uncertain", "new"])
        self.run_client(exercise)

    def test_chained_choices(self):
        async def exercise(client):
            obs = await self.call(client, "observe", scene="world")
            rev = obs["revision"]
            await self.call(client, "act", error=True, revision=rev, command_id="bad", choice_id="c99")
            for i in range(2):
                self.assertEqual(obs["choices"][0]["id"], "c0")
                data = await self.call(client, "act", revision=obs["revision"], command_id=f"chain{i}", choice_id="c0")
                obs = data["nextObservation"]
                self.assertEqual(obs["view"]["receipt"]["expectedSequence"], i+2)
            await self.call(client, "act", error=True, revision=rev, command_id="old", choice_id="c0")
            data = await self.call(client, "act", revision=obs["revision"], command_id="last",
                                   choice_id="c0", include_observe=False)
            self.assertNotIn("nextObservation", data)
            self.assertEqual([b["commandId"] for b in self.http.sent], ["chain0", "chain1", "last"])
        self.run_client(exercise)

    def test_batch_preflight_and_failed_refresh(self):
        async def exercise(client):
            obs = await self.call(client, "observe", scene="world")
            args = dict(revision=obs["revision"], command_id_prefix="bounds")
            first = dict(choice_id="c0")
            for steps in ([], [first, first], [dict(command_type="camp_open", match={})]*7,
                          [first, dict(command_type="camp_open", match=dict(itemIndex=0))]):
                await self.call(client, "act_batch", error=True, mode="steps", steps=steps, **args)
            for limit in (0, 21):
                await self.call(client, "act_batch", error=True, mode="dialogue_advance", max_steps=limit, **args)
            self.assertFalse(self.http.sent)
            reply = await self.call(client, "act", revision=obs["revision"], choice_id="c0", command_id="read-failure")
            self.assertEqual(reply["result"]["status"], "SUCCEEDED")
            self.assertEqual(reply["observationError"], "OBSERVATION_UNAVAILABLE")
            self.assertNotIn("nextObservation", reply)
            self.assertEqual(len(self.http.sent), 1)
        self.run_client(exercise)

    def test_king_unlock_input_handoff(self):
        async def exercise(client):
            h = self.http
            h.battle = True
            h.world.update(sceneMode="battle", sequence=4, availableWorldActions=[])
            for command in ("play_card", "end_turn", "bad"):
                obs = await self.call(client, "observe", scene="battle")
                choice = next(c for c in obs["choices"] if c["commandType"] ==
                              ("end_turn" if command == "bad" else command))
                out = await self.call(client, "act", revision=obs["revision"], command_id="king-"+command,
                                      choice_id=choice["id"])
                self.assertEqual(h.sent[-1]["expectedBattleId"], "B")
                if command == "bad":
                    self.assertNotIn("nextObservation", out)
                    self.assertEqual(out["governanceState"], "RECONCILIATION_REQUIRED", out)
                    break
                self.assertEqual(out["result"]["status"], "SUCCEEDED_AWAITING_MODAL_CHOICE")
                self.assertEqual(out["result"]["modalType"], "UnlockWindow")
                fresh = out["nextObservation"]
                self.assertEqual(fresh["view"]["kind"], "world")
                self.assertEqual(fresh["view"]["readiness"]["activeUiType"], "UnlockWindow")
                confirm, = fresh["choices"]
                self.assertEqual(confirm["commandType"], "world_cancel_ui")
                if command == "play_card":
                    sent = len(h.sent)
                    for reason in ("SCENE_CHANGED", "STALE_STATE", "HUMAN_CONTROL"):
                        h.battle = reason == "SCENE_CHANGED"
                        h.human = reason == "HUMAN_CONTROL"
                        if reason == "STALE_STATE":
                            h.world["stateHash"] = "replacement"
                        err = await self.call(client, "act", error=True, revision=fresh["revision"],
                                              command_id="blocked-"+reason, choice_id=confirm["id"])
                        self.assertIn(reason, err)
                        self.assertEqual(len(h.sent), sent)
                        h.battle = h.human = False
                        fresh = await self.call(client, "observe", scene="world")
                        confirm, = fresh["choices"]
                done = await self.call(client, "act", revision=fresh["revision"], command_id="king-ack-"+command,
                                       choice_id=confirm["id"])
                self.assertEqual(h.sent[-1]["commandType"], "world_cancel_ui")
                self.assertEqual(done["nextObservation"]["view"]["kind"], "battle", done)
                self.assertNotEqual(done["nextObservation"]["revision"], fresh["revision"])
        self.run_client(exercise)

    def test_reward_open_return_and_explicit_abandon(self):
        async def exercise(client):
            h = self.http
            h.world.update(sceneMode="reward", rewardDetail=dict(cancelConfirmOpen=False, itemCount=1),
                           availableWorldActions=[dict(commandType="reward_close", enabled=True, payload={})])
            obs = await self.call(client, "observe", scene="world")
            for i, command in enumerate(("reward_close", "world_cancel_ui", "reward_close", "reward_close")):
                if i in (0, 3):
                    err = await self.call(client, "act", error=True, revision=obs["revision"],
                                          command_id="forbid-"+str(i),
                                          command_type="reward_close" if not i else "equip_reconcile_verify",
                                          payload={"mode": "abandon_remaining" if not i else "verify_and_clear"})
                    self.assertIn("OPERATOR_ACTION_FORBIDDEN", err)
                    self.assertEqual(len(h.sent), i)
                choice = next(c for c in obs["choices"] if c["commandType"] == command)
                out = await self.call(client, "act", revision=obs["revision"], command_id="loot-"+str(i),
                                      choice_id=choice["id"])
                self.assertEqual(h.sent[-1]["payload"], {"mode": "abandon_remaining"} if i == 3 else {})
                obs = out["nextObservation"]
            self.assertEqual(obs["view"]["world"]["sceneMode"], "camp")
        self.run_client(exercise)

    def test_modal_handoff_single_and_batch(self):
        async def exercise(client):
            h = self.http
            h.battle = True
            for prefix in ("single", "batch"):
                h.sent.clear()
                h.decision = dict(state=dict(sessionId=h.session, battleId="B", inBattle=True, battleEnded=False,
                                             sequence=h.world["sequence"], stateHash=h.world["stateHash"]),
                                  availableActions=dict(ready=True, swaps=[dict(cardInstanceId=101, enabled=True)]))
                rev = (await self.call(client, "observe", scene="battle"))["revision"]
                if prefix == "single":
                    out = await self.call(client, "act", revision=rev, command_id="single-1", choice_id="c0")
                    receipt = out
                else:
                    out = await self.call(client, "act_batch", revision=rev, mode="steps", command_id_prefix=prefix,
                                          steps=[dict(choice_id="c0"), dict(command_type="select_modal_skill",
                                                                           match=dict(modalOptionId="item_1"))])
                    self.assertEqual(out["completedSteps"], 1, out)
                    self.assertEqual(out["stoppedReason"], "MODAL")
                    receipt, = out["receipts"]
                self.assertEqual(receipt["httpStatus"], 200)
                self.assertEqual(receipt["result"]["status"], "SUCCEEDED_AWAITING_MODAL_CHOICE", receipt)
                self.assertEqual([b["commandId"] for b in h.sent], [prefix+"-1"])
                fresh = out["nextObservation"]
                self.assertEqual(fresh["view"]["modal"]["modalType"], "SelectItemUI")
                choice, = fresh["choices"]
                self.assertEqual(choice["commandType"], "select_modal_skill")
                done = await self.call(client, "act", revision=fresh["revision"], command_id=prefix+"-resolve",
                                       choice_id=choice["id"])
                self.assertEqual(done["result"]["status"], "SUCCEEDED", done)
                self.assertEqual(len(h.sent), 2)
                self.assertEqual(h.sent[-1]["payload"]["modalOptionId"], "item_1")
        self.run_client(exercise)

    def test_item_identity_across_steps(self):
        async def exercise(client):
            h = self.http
            h.battle = True
            for prefix, reason in (("swap", "NO_MATCH"), ("absent", "NO_MATCH"),
                                   ("slot", "MISSING_IDENTITY"), ("same", "COMPLETED")):
                h.sent.clear()
                h.item = dict(itemIndex=0, instanceId=101, identified=True, name="Potion")
                obs = await self.call(client, "observe", scene="battle")
                match = dict(itemSource="inventory", itemIndex=0)
                if prefix != "slot":
                    match["instanceId"] = 101
                data = await self.call(client, "act_batch", mode="steps", revision=obs["revision"],
                                       command_id_prefix=prefix, steps=[dict(choice_id="c0"),
                                       dict(command_type="use_battle_item", match=match)])
                self.assertEqual(data["stoppedReason"], reason, data)
                self.assertEqual(len(h.sent), 2 if prefix == "same" else 1)
                self.assertEqual(data["completedSteps"], len(h.sent))
                self.assertTrue(all(b["payload"] == dict(itemSource="inventory", itemIndex=0) for b in h.sent))
        self.run_client(exercise)

    def test_truncated_refresh_preserves_receipts(self):
        async def exercise(client):
            h = self.http
            for batch in (False, True):
                h.sent.clear()
                rev = (await self.call(client, "observe", scene="world"))["revision"]
                if batch:
                    out = await self.call(client, "act_batch", revision=rev, command_id_prefix="truncated-batch",
                                          mode="steps", steps=[dict(command_type="camp_open", match={})]*2)
                    self.assertEqual(out["completedSteps"], 1)
                    self.assertEqual(out["stoppedReason"], "OBSERVATION_UNAVAILABLE")
                    receipt, = out["receipts"]
                else:
                    out = await self.call(client, "act", revision=rev, command_id="truncated", choice_id="c0")
                    self.assertEqual(out["observationError"], "OBSERVATION_UNAVAILABLE")
                    receipt = out
                self.assertEqual(receipt["result"]["status"], "SUCCEEDED")
                self.assertNotIn("nextObservation", out)
                await self.call(client, "act", error=True, revision=rev, command_id="stale-read", choice_id="c0")
                self.assertEqual(len(h.sent), 1)
        self.run_client(exercise)

    def test_inventory_inspection(self):
        async def exercise(client):
            path = Path(__file__).resolve().parents[1] / "tests/fixtures/camp2_stale_state.json"
            h = self.http
            if path.exists():
                h.world = json.loads(path.read_bytes())["worldSnapshot"]
                h.world["sessionId"] = h.session
                self.assertEqual(sum(i["identified"] for i in h.world["inventory"]), 9)
            else:  # Connect Lite omits recordings.
                h.world["inventory"] = [dict(index=0, identified=True, description="Heal"),
                                        dict(index=1, identified=False)]
            for item in h.world["inventory"]:
                if not item["identified"]:
                    item["description"] = "PRIVATE_EFFECT"
            obs = await self.call(client, "observe", scene="world")
            self.assertNotIn("PRIVATE_EFFECT", self.last_text)
            for item in h.world["inventory"]:
                args = dict(scope="inventory", revision=obs["revision"], slot_index=item["index"])
                tip = (await self.call(client, "inspect", **args))["tooltip"]
                self.assertEqual(tip["text"], item["description"] if item["identified"] else None)
                self.assertNotIn("PRIVATE_EFFECT", self.last_text)
            await self.call(client, "inspect", error=True, **dict(args, revision="old"))
            await self.call(client, "inspect", error=True, **dict(args, instance_id=999))
            self.assertFalse(h.sent)
        self.run_client(exercise)

    def test_compact_budget(self):
        async def exercise(client):
            from mcp.server import MCPServer
            from agent_observation import ObservationCache, observation_scope
            from bridge_client import compact_decision_view
            h = self.http
            path = Path(__file__).resolve().parents[1] / "tests/fixtures/camp2_stale_state.json"
            if path.exists():  # Connect bundles do not ship test recordings.
                h.world = json.loads(path.read_bytes())["worldSnapshot"]
                h.world["sessionId"] = h.session
            for scene, raw in (("world", h.world), ("battle", battle_fixture(h.session))):
                h.battle = scene == "battle"
                baseline = MCPServer("baseline")

                @baseline.tool()
                def original() -> dict:
                    view = compact_decision_view(raw)
                    return ObservationCache().observe(view, observation_scope(view))

                before = (await baseline.call_tool("original", {})).content[0].text
                obs = await self.call(client, "observe", scene=scene)
                size = len(self.last_text.encode())
                print(f"{scene} UTF-8: {len(before.encode())} -> {size}, choices={len(obs['choices'])}")
                self.assertLess(size, 8192)
                self.assertEqual(obs["choices"][0]["id"], "c0")
                self.assertNotIn("不可见", self.last_text)
                self.assertNotIn("999999", self.last_text.split('"view":')[-1])
                self.assertNotIn("仅在详情读取", self.last_text)
                if h.battle:
                    self.assertEqual(len(obs["choices"]), 34)
                    for field in ("healingGauge", "shield", "buffs", "nextCastSpeed", "displayedCost",
                                  "instanceId", "targetMode", "summary", "mana", "maximum"):
                        self.assertIn(field, self.last_text)
        self.run_client(exercise)

    async def batch(self, client, prefix, dialogue=False, count=3):
        self.reset(dialogue)
        obs = await self.call(client, "observe", scene="world")
        opts = dict(mode="dialogue_advance") if dialogue else dict(
            mode="steps", steps=[dict(choice_id="c0")] + [dict(command_type="camp_open", match={})]*(count-1))
        return await self.call(client, "act_batch", command_id_prefix=prefix, revision=obs["revision"], **opts)

    def test_dialogue_and_transition(self):
        async def exercise(client):
            data = await self.batch(client, "talk", True)
            self.assertEqual(data["completedSteps"], 3, data)
            self.assertEqual(data["nextObservation"]["view"]["world"]["sceneMode"], "camp")
            self.assertEqual(data["stoppedReason"], "DIALOGUE_ENDED")
            self.assertEqual([b["commandId"] for b in self.http.sent], ["talk-1", "talk-2", "talk-3"])
            self.assertEqual([b["commandType"] for b in self.http.sent], ["dialogue_advance"]*3)
            self.http.sent.clear()
            data = await self.batch(client, "reopen", True)
            self.assertEqual((data["completedSteps"], data["stoppedReason"]), (1, "DIALOGUE_ENDED"))
            self.assertEqual(data["nextObservation"]["view"]["world"]["sceneMode"], "dialogue")
            self.assertEqual(data["receipts"][0]["result"]["verification"]["lifecyclePhase"], "DIALOGUE_CLOSED")
            self.assertEqual([b["commandId"] for b in self.http.sent], ["reopen-1"])
        self.run_client(exercise)

    def test_interruptions(self):
        async def exercise(client):
            for prefix, reason in (("branch", "CHOICE"), ("popup", "MODAL"), ("skip", "NOT_PURE_DIALOGUE"),
                                   ("human", "HUMAN_CONTROL"), ("modal", "MODAL"),
                                   ("ambiguous", "AMBIGUOUS_MATCH"), ("missing", "NO_MATCH"),
                                   ("switch", "SCENE_CHANGED")):
                self.http.sent.clear()
                data = await self.batch(client, prefix, prefix in ("branch", "skip", "popup"))
                self.assertEqual(data["stoppedReason"], reason, data)
                self.assertEqual(len(self.http.sent), 1)
                self.assertEqual(data["completedSteps"], 1)
                if prefix == "human":
                    self.assertNotIn("nextObservation", data)
                    self.assertNotIn("offendingCommandId", data)
                if prefix == "switch":
                    self.assertEqual(data["nextObservation"]["view"]["kind"], "battle")
            self.http.sent.clear()
            reads = 0

            def take_over():
                nonlocal reads
                reads += 1
                self.http.human = reads == 3  # Next preflight, after both refresh reads.

            self.http.after_post_health = take_over
            data = await self.batch(client, "late-human")
            self.assertEqual((data["completedSteps"], data["stoppedReason"]), (1, "HUMAN_CONTROL"))
            self.assertNotIn("offendingCommandId", data)
            self.assertEqual(len(self.http.sent), 1)
        self.run_client(exercise)

    def test_batch_rejection(self):
        async def exercise(client):
            data = await self.batch(client, "deny")
            self.assertEqual(data["completedSteps"], 0)
            self.assertEqual(data["offendingCommandId"], "deny-1")
            self.assertEqual(data["receipts"][0]["httpStatus"], 403)
            self.assertNotIn("nextObservation", data)
            self.assertEqual(len(self.http.sent), 1)
        self.run_client(exercise)

    def test_batch_refresh_reports_peer_pending_command(self):
        import os
        from unittest.mock import patch
        from bridge_control.journal import ActionJournal
        from bridge_control.outcomes import PHOENIX_STOP
        from bridge_control.requests import PendingUnknownCommand

        async def exercise(client):
            h = self.http
            with patch.dict(os.environ, self.config.env):
                journal = ActionJournal(h.session, "Save3")
            for check, reason, state, kind in ((1, "OUTCOME_UNKNOWN", "RECONCILIATION_REQUIRED", "unknown"),
                                               (2, PHOENIX_STOP, "SAFE_STOP", "phoenix")):
                h.sent.clear()
                peer = PendingUnknownCommand(f"peer-{check}", "B", 1, reason, "play_card")
                reads = 0

                def inject():
                    nonlocal reads
                    reads += 1
                    if reads == check:
                        journal.reserve(peer)

                h.after_post_health = inject
                data = await self.batch(client, f"own{check}")
                self.assertEqual((data["completedSteps"], data["stoppedReason"]), (1, state))
                self.assertEqual(data["receipts"][0]["result"]["status"], "SUCCEEDED")
                self.assertEqual(data["offendingCommandId"], peer.command_id)
                self.assertEqual(data["feedback"]["commandId"], peer.command_id)
                self.assertEqual(data["feedback"]["kind"], kind)
                self.assertNotIn("nextObservation", data)
                self.assertEqual(len(h.sent), 1)
                self.assertTrue(journal.finish(peer.command_id))
        self.run_client(exercise)

    def test_batch_journal(self):
        async def exercise(client):
            data = await self.batch(client, "lock")
            self.assertEqual(data["completedSteps"], 1)
            self.assertEqual(data["offendingCommandId"], "lock-2")
            self.assertNotIn("nextObservation", data)
            async with stdio_client(self.config) as streams, ClientSession(*streams) as other:
                await other.initialize()
                self.assertEqual((await self.call(other, "health"))["feedback"]["commandId"], "lock-2")
                obs = await self.call(other, "observe", scene="world")
                blocked = await self.call(other, "act", revision=obs["revision"], command_id="blocked",
                                          command_type="camp_open", payload={})
                self.assertEqual(blocked["httpStatus"], 403)
                self.assertNotIn("nextObservation", blocked)
                self.assertTrue((await self.call(other, "reconcile", command_id="lock-2"))["cleared"])
                self.assertEqual((await self.call(client, "health"))["governanceState"], "AUTONOMOUS")
            self.assertEqual([b["commandId"] for b in self.http.sent], ["lock-1", "lock-2"])
        self.run_client(exercise)


if __name__ == "__main__":
    unittest.main()
