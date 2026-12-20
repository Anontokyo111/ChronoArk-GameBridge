"""Deterministic in-process MCP, Runner and shared journal fault injection."""
import os
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch

import bridge_mcp
from bridge_client import GameBridgeClient
from governance import GovernanceGate, ResultClassification, classify_command_result
from bridge_control.requests import PendingUnknownCommand
from tools.resolve_unknown import resolve_unknown
from test_draw_lifecycle import _response, _live_purchase, _payload
from draw_results import PURCHASE, SELECT, draw_fields, payload_binding
from test_playagent_runner import action, world


class Reliability(unittest.TestCase):
    def setUp(self):
        root = tempfile.TemporaryDirectory()
        self.addCleanup(root.cleanup)
        self.enterContext(patch.dict(os.environ, LOCALAPPDATA=root.name))
        self.client = GameBridgeClient("http://127.0.0.1:39001")
        self.g = self.client.governance
        self.health = dict(ok=True, humanControl=False, sessionId="s2-test", protocolVersion=1,
                           schemaVersion=1, inBattle=False, activeSaveSlot="Save3")
        self.client._request_json = Mock(side_effect=lambda *a: (200, dict(self.health)))
        self.world = dict(sessionId="s2-test", sequence=1, stateHash="H", sceneMode="overworld",
                          stageKey="Stage_Crimson", activeSaveSlot=dict(index=2, slotName="Save3"),
                          availableWorldActions=[dict(commandType="camp_open", enabled=True, payload={})])
        self.client.world_snapshot = Mock(side_effect=lambda: dict(self.world))
        self.enterContext(patch("bridge_client.transport.grant_for", return_value=None))
        self.enterContext(patch("bridge_client.http.client.HTTPConnection"))
        self.write = self.enterContext(patch("bridge_client.transport.write_action"))
        self.read = self.enterContext(patch("bridge_client.transport.read_action", side_effect=self.reply))
        self.change = {}
        self.server()

    def server(self, slot="Save3", interrupted=None):
        tools = {}
        with patch.object(bridge_mcp, "GameBridgeClient", return_value=self.client), patch.object(
                bridge_mcp, "MCPServer") as server:
            server.return_value.tool.return_value = lambda fn: tools.setdefault(fn.__name__, fn)
            bridge_mcp.create_server(39001, slot, interrupted=interrupted)
        self.tools = tools

    def reply(self, conn):
        lease = self.g.active_command
        self.world.update(self.change)
        return 200, dict(commandId=lease.command_id, commandType="camp_open", ok=True,
                         status="SUCCEEDED", requestFingerprint=lease.request_fingerprint)

    def observe(self):
        return self.tools["bridge_observe"]("s2-test", "world").structured_content

    def batch(self):
        obs = self.observe()
        return self.tools["bridge_act_batch"]("s2-test", obs["revision"], "step", "steps",
            steps=[dict(command_type="camp_open", match={})]*2).structured_content

    def test_stage(self):
        self.change = dict(stageKey="Stage_Crimson_2")
        data = self.batch()
        self.assertEqual(data["stoppedReason"], "SCENE_CHANGED")
        self.assertEqual(data["nextObservation"]["view"]["world"]["stageKey"], "Stage_Crimson_2")
        self.write.assert_called_once()

    def test_batch_stops_before_reused_battle_entities_in_next_wave(self):
        self.health["inBattle"] = True
        self.world.update(sceneMode="battle", inBattle=True)
        targeted = dict(valid=True, supported=True, feasible=True, requiresTarget=True,
                        targetMode="single_char", validTargetIds=["enemy_1"])
        item = dict(itemIndex=0, instanceId=1, itemSource="inventory")
        actions = dict(ready=True, cards=[dict(targeted, cardInstanceId=i) for i in (1, 2)],
                       fixedAbilities=[dict(targeted, actorId="ally_1")],
                       battleItems=[dict(item, valid=True, feasible=True, targetMode="none")])
        state = dict(sessionId="s2-test", battleId="same", inBattle=True,
                     battleItems=dict(inventory=[dict(item, identified=True)]),
                     hand=[dict(instanceId=i, masked=False) for i in (1, 2)])
        self.client.decision_snapshot = Mock(return_value=dict(state=state, availableActions=actions))

        def submit(command, *args, command_id, **kwargs):
            state.update(battleWave=2, sequence=2, stateHash="second")
            return 200, dict(commandId=command_id, commandType=command, ok=True, status="SUCCEEDED")

        for command, match in (
                ("play_card", dict(cardInstanceId=1, targetActorId="enemy_1")),
                ("use_fixed_ability", dict(actorId="ally_1", targetActorId="enemy_1")),
                ("use_battle_item", item)):
            with self.subTest(command=command):
                state.update(battleWave=1, sequence=1, stateHash="first")
                self.client.submit_action = Mock(side_effect=submit)
                obs = self.tools["bridge_observe"]("s2-test", "battle").structured_content
                result = self.tools["bridge_act_batch"]("s2-test", obs["revision"], command, "steps", steps=[
                    dict(command_type="play_card", match=dict(cardInstanceId=2, targetActorId="enemy_1")),
                    dict(command_type=command, match=match),
                ]).structured_content
                self.assertEqual((result["completedSteps"], result["stoppedReason"]), (1, "SCENE_CHANGED"))
                self.assertEqual(result["nextObservation"]["view"]["battle"]["battleWave"], 2)
                self.assertIn(command, result["nextObservation"]["view"]["actions"]["enabled"])
                self.client.submit_action.assert_called_once()

    def test_exchange_then_target_only_play_rejected_before_first_write(self):
        self.health["inBattle"] = True
        self.world.update(sceneMode="battle", inBattle=True)
        self.client.decision_snapshot = Mock(return_value=dict(
            state=dict(sessionId="s2-test", battleId="b", inBattle=True, sequence=1, stateHash="h"),
            availableActions=dict(ready=True, swaps=[dict(cardInstanceId=6, enabled=True)])))
        obs = self.tools["bridge_observe"]("s2-test", "battle").structured_content
        self.assertEqual(obs["choices"][0]["commandType"], "exchange_card")
        steps = [dict(command_type="exchange_card", match=dict(cardInstanceId=6)),
                 dict(command_type="play_card", match=dict(targetActorId="enemy_1"))]
        with self.assertRaisesRegex(bridge_mcp.ToolError, "strict selectors"):
            self.tools["bridge_act_batch"]("s2-test", obs["revision"], "swap", "steps", steps=steps)
        self.write.assert_not_called()

    def test_dialogue_stage_from_native_run_meta(self):
        self.world.pop("stageKey")
        self.world.update(sceneMode="dialogue", runMeta=dict(stageKey="A"), dialogue=dict(isChoice=False),
                          availableWorldActions=[dict(commandType="dialogue_advance", enabled=True, payload={})])

        def advance(conn):
            lease = self.g.active_command
            self.world.update(sequence=2, stateHash="after", runMeta=dict(stageKey="B"))
            return 200, dict(commandId=lease.command_id, commandType="dialogue_advance",
                             requestFingerprint=lease.request_fingerprint, status="SUCCEEDED", ok=True,
                             executionStage="COMPLETED", errorCode=None, worldSnapshot=self.world,
                             verification=dict(accepted=True, executed=True, effectObserved=True,
                                evidenceType="DIALOGUE_PROGRESSED", lifecyclePhase="DIALOGUE_ADVANCED",
                                beforeSequence=1, beforeStateHash="H", afterSequence=2, afterStateHash="after"))

        self.read.side_effect = advance
        data = self.tools["bridge_act_batch"]("s2-test", self.observe()["revision"], "line",
                                              "dialogue_advance", max_steps=3).structured_content
        self.assertEqual((data["completedSteps"], data["stoppedReason"]), (1, "SCENE_CHANGED"))
        self.write.assert_called_once()

    def test_battle_projection_keeps_native_stage_only(self):
        from agent_observation import observation_scope
        raw = dict(self.world, runMeta=dict(stageKey="first", gold=42))
        view = dict(kind="battle", viewVersion=1, receipt=dict(sessionId="s", expectedBattleId="b"),
                    world=bridge_mcp._battle_world(raw))
        self.assertEqual(view["world"]["runMeta"], dict(stageKey="first"))
        raw["runMeta"]["stageKey"] = "second"
        self.assertNotEqual(observation_scope(view),
                            observation_scope(dict(view, world=bridge_mcp._battle_world(raw))))

    def test_cancel_under_send_lock_releases_reservation(self):
        observed = []

        def cancelled():
            if self.g.journal and self.g.journal.pending():
                observed.append(self.g._lock._is_owned())
                return True
            return False

        self.server(interrupted=cancelled)
        data = self.batch()
        self.assertEqual(observed, [True])
        self.assertEqual(data["stoppedReason"], "CANCELLED_BEFORE_SEND")
        receipt, = data["receipts"]
        self.assertEqual(receipt["httpStatus"], 403)
        result = receipt["result"]
        self.assertEqual((result["status"], result["executionStage"], result["errorCode"]),
                         ("REJECTED", "NOT_STARTED", "CANCELLED_BEFORE_SEND"))
        self.assertIs(result["retryable"], False)
        self.assertIs(result["ok"], False)
        self.assertFalse(self.g.journal.pending())
        self.assertIsNone(self.g.active_command)
        self.assertEqual(self.g.state.value, "AUTONOMOUS")
        self.write.assert_not_called()
        self.read.assert_not_called()

    def test_cancel_before_setup_never_connects(self):
        self.server(interrupted=lambda: True)
        with patch("bridge_client.http.client.HTTPConnection") as connect:
            data = self.batch()
        self.assertEqual(data["stoppedReason"], "CANCELLED_BEFORE_SEND")
        self.assertFalse(self.g.journal.used("step-1"))
        connect.assert_not_called()
        self.write.assert_not_called()

    def test_cancel_during_write_preserves_success(self):
        self.server(interrupted=lambda: self.write.called)
        data = self.batch()
        self.assertEqual((data["completedSteps"], data["stoppedReason"]), (1, "HUMAN_CONTROL"))
        self.assertEqual(data["receipts"][0]["result"]["status"], "SUCCEEDED")
        self.assertFalse(self.g.journal.pending())
        self.write.assert_called_once()

    def test_cancel_during_write_preserves_unknown(self):
        self.server(interrupted=lambda: self.write.called)
        self.read.side_effect = lambda conn: (504, dict(self.reply(conn)[1], ok=False,
            status="OUTCOME_UNKNOWN", errorCode="ACTION_EVIDENCE_UNVERIFIED"))
        data = self.batch()
        self.assertEqual((data["stoppedReason"], data["offendingCommandId"]), ("OUTCOME_UNKNOWN", "step-1"))
        self.assertEqual(data["receipts"][0]["result"]["errorCode"], "ACTION_EVIDENCE_UNVERIFIED")
        self.assertIn("step-1", self.g.journal.pending())
        self.write.assert_called_once()

    def test_other_writer_wins_after_evaluation(self):
        def reserve_peer():
            peer = GovernanceGate()
            self.bind(peer)
            self.assertTrue(peer.journal.reserve(PendingUnknownCommand(
                "peer", None, 7, "OUTCOME_UNKNOWN", "camp_open", request_fingerprint="f"*64)))

        self.client._before_send_hook = reserve_peer
        data = self.tools["bridge_act_batch"]("s2-test", self.observe()["revision"], "own", "steps",
            steps=[dict(command_type="camp_open", match={})]).structured_content
        receipt, = data["receipts"]
        self.assertEqual(receipt["httpStatus"], 403)
        self.assertEqual((receipt["result"]["commandId"], receipt["result"]["executionStage"]),
                         ("own-1", "NOT_STARTED"))
        for blocked in (data, self.batch()):
            self.assertEqual(blocked["stoppedReason"], "RECONCILIATION_REQUIRED")
            self.assertEqual(blocked["offendingCommandId"], "peer")
            self.assertEqual(blocked["feedback"]["commandId"], "peer")
        self.assertFalse(self.g.journal.used("own-1"))
        self.assertIsNone(self.g.active_command)
        self.write.assert_not_called()

    def test_human_control_matches_original_fingerprint_and_history(self):
        history = dict(status="REJECTED", ok=False, executionStage="NOT_STARTED", errorCode="HUMAN_CONTROL")

        def reject(conn):
            lease = self.g.active_command
            history.update(commandId=lease.command_id, commandType=lease.action_type,
                           requestFingerprint=lease.request_fingerprint)
            return 409, dict(history)

        self.read.side_effect = reject
        self.assertEqual(self.batch()["stoppedReason"], "HUMAN_CONTROL")
        self.health["humanControl"] = True
        lookup = self.tools["bridge_result"]
        for change in ({}, dict(commandType="other"), dict(sessionId="other"), dict(errorCode="NOT_READY"),
                       dict(requestFingerprint=None), dict(requestFingerprint="0"*64), dict(ok=True)):
            self.client.get_result = Mock(return_value=(200, dict(history, **change)))
            self.assertIs(lookup("s2-test", "step-1")["verifiedNotStarted"], not change)
        self.write.assert_called_once()

    def test_echoing_an_unbound_human_rejection_is_not_proof(self):
        forged = dict(status="REJECTED", ok=False, executionStage="NOT_STARTED", errorCode="HUMAN_CONTROL",
                      commandId="step-1", commandType="camp_open", requestFingerprint="0"*64)
        self.read.side_effect = lambda conn: (409, forged)
        self.client.get_result = Mock(return_value=(200, forged))
        self.assertEqual(self.batch()["stoppedReason"], "OUTCOME_UNKNOWN")
        self.assertFalse(self.tools["bridge_result"]("s2-test", "step-1").get("verifiedNotStarted"))
        self.write.assert_called_once()

    def phoenix(self, *, lost=False):
        self.bind(self.g)
        receipt = dict(commandId="refusal", commandType="play_card", status="FAILED", ok=False,
                       errorCode="PHOENIX_DONT_ACT", executionStage="COMPLETED",
                       retryable=False, retryRequiresNewCommandId=False,
                       verification=dict(evidenceType="PHOENIX_DONT_ACT", accepted=True, executed=True,
                           effectObserved=False, beforeSequence=1, afterSequence=2,
                           beforeStateHash="H", afterStateHash="after"),
                       snapshot=dict(state=dict(sessionId="s2-test", battleId="b", inBattle=True,
                                                sequence=2, stateHash="after")))

        def reply(conn):
            receipt["requestFingerprint"] = self.g.active_command.request_fingerprint
            if lost:
                return 504, dict(receipt, status="OUTCOME_UNKNOWN", errorCode="TRANSPORT_OUTCOME_UNKNOWN",
                                 verification=None)
            return 409, dict(receipt)

        self.read.side_effect = reply
        self.client.submit_action("play_card", "b", 1, "H", command_id="refusal", expected_session_id="s2-test")
        self.client.get_result = Mock(return_value=(200, receipt))
        self.client.decision_snapshot_checked = Mock(return_value=(200, receipt["snapshot"]))
        return receipt

    def test_phoenix_shared_stop_and_operator_resolution(self):
        receipt = self.phoenix()
        record = self.g.journal.pending()["refusal"]
        self.assertEqual(record.reason, "FAILED:PHOENIX_DONT_ACT")
        self.assertEqual(record.request_fingerprint, receipt["requestFingerprint"])
        self.assertEqual(self.g.state.value, "SAFE_STOP")
        self.assertFalse(self.g.clear_safe_stop("reobserved_after_stale_state", "b:2:after"))
        subprocess.run([sys.executable, "-B", "-c",
            "from governance import GovernanceGate; g=GovernanceGate(); g.bind_journal('s2-test','Save3'); "
            "assert g.state.value=='SAFE_STOP' and not g.evaluate_action('camp_open').allowed; "
            "g.bind_journal('s2-test','Save2'); assert g.state.value=='AUTONOMOUS'; "
            "g.bind_journal('other','Save3'); assert g.state.value=='AUTONOMOUS'"], check=True)
        self.assertEqual(self.tools["bridge_health"]()["feedback"]["commandId"], "refusal")
        self.assertEqual(self.batch()["feedback"]["kind"], "phoenix")
        self.assertFalse(self.client.reconcile_pending("refusal")[0])
        check = self.tools["bridge_reconcile"]("s2-test", "refusal")
        self.assertEqual((check["cleared"], check["status"]), (False, "HUMAN_CONFIRMATION_REQUIRED"))
        self.assertEqual(self.g.journal.pending()["refusal"], record)
        self.health.update(writeSlot="Save3", grantId="grant", actionInFlight=False, inBattle=True, humanControl=True)
        self.client.decision_snapshot = Mock(return_value=receipt["snapshot"])
        args = self.client, "s2-test", "Save3", "refusal", "HUMAN_ACCEPTED_CURRENT_STATE"
        for changes in (dict(requestFingerprint="foreign"), dict(commandType="use_fixed_ability"),
                        dict(verification=None), dict(status="OUTCOME_UNKNOWN"), dict(errorCode="OTHER")):
            self.client.get_result.return_value = 200, dict(receipt, **changes)
            with self.assertRaises(ValueError):
                resolve_unknown(*args)
            self.assertTrue(self.g.journal.pending())
        self.client.get_result.return_value = 200, receipt
        resolution = resolve_unknown(*args)
        self.assertEqual(resolution["requestFingerprint"], record.request_fingerprint)
        self.assertEqual(resolution["observedStateHash"], "after")
        self.assertEqual(self.tools["bridge_health"]()["governanceState"], "AUTONOMOUS")
        self.assertEqual(self.tools["bridge_reconcile"]("s2-test", "refusal")["status"], "HUMAN_RESOLVED")
        self.assertTrue(self.g.journal.used("refusal"))
        self.write.assert_called_once()

    def test_phoenix_discovered_in_history_never_reopens_writes(self):
        self.phoenix(lost=True)
        self.assertEqual(self.g.state.value, "RECONCILIATION_REQUIRED")
        reply = self.tools["bridge_reconcile"]("s2-test", "refusal")
        self.assertFalse(reply["cleared"])
        self.assertEqual(reply["governanceState"], "SAFE_STOP")
        other = GovernanceGate()
        self.bind(other)
        self.assertEqual(other.last_stop_reason, "FAILED:PHOENIX_DONT_ACT")
        self.assertFalse(other.evaluate_action("camp_open").allowed)
        self.write.assert_called_once()

    def test_map_and_slot(self):
        from agent_observation import observation_scope
        from bridge_client import compact_decision_view
        original = dict(self.world, overworld=dict(stageKey="A", mapId=1))
        scope = observation_scope(compact_decision_view(original))
        for change in (dict(overworld=dict(stageKey="B", mapId=1)),
                       dict(overworld=dict(stageKey="A", mapId=2)),
                       dict(activeSaveSlot=dict(index=1, slotName="Save2"))):
            self.assertNotEqual(scope, observation_scope(compact_decision_view(dict(original, **change))))
        self.assertEqual(scope, observation_scope(compact_decision_view(dict(original, sequence=5))))

    def test_identity(self):
        good = dict(commandId="a", commandType="camp_open", ok=True, status="SUCCEEDED", requestFingerprint="fp")
        for delta, http in [({}, 500), (dict(ok=False), 200), (dict(ok=1), 200),
                            (dict(commandType="store_close"), 200), (dict(requestFingerprint="x"), 200), ({}, 200)]:
            with self.subTest(delta=delta, http=http):
                result = classify_command_result(dict(good, **delta), "a", http,
                    expected_command_type="camp_open", expected_fingerprint="fp")
                self.assertEqual(result.kind, ResultClassification.UNKNOWN if delta or http != 200
                                 else ResultClassification.TERMINAL_OK)

    def test_unjournaled_fingerprint(self):
        lease = self.g.evaluate_action("camp_open", command_id="a", expected_sequence=1,
            expected_state_hash="H", acquire_lease=True)
        result = dict(commandId="a", commandType="camp_open", requestFingerprint="wrong",
                      ok=True, status="SUCCEEDED")
        _, receipt = self.g.complete_command("a", "camp_open", None, 200, result, lease.lease_token)
        self.assertEqual(receipt["status"], "OUTCOME_UNKNOWN")

    def test_wrong_type_locks(self):
        self.read.side_effect = lambda conn: (200, dict(self.reply(conn)[1], commandType="store_close"))
        data = self.batch()
        self.assertEqual(data["stoppedReason"], "OUTCOME_UNKNOWN")
        self.assertIn("step-1", self.g.journal.pending())
        self.write.assert_called_once()

    def test_runner(self):
        import test_playagent_recovery as fixtures
        h = dict(ok=True, requiresPlayerGrant=True, sessionId="session", grantId="A", writeSlot="Save3",
                 humanControl=False, activeSaveSlot="Save3")
        for change in (dict(humanControl=True), dict(grantId=None), {}):
            with self.subTest(change=change):
                case = fixtures.RecoveryTests()
                self.addCleanup(case.doCleanups)
                policy = Mock(return_value=dict(command_type="camp_open", payload={}))
                case.play([world(1, "camp", actions=[action("camp_open")])], policy, 1, health=[dict(h, **change)])
                if change:
                    policy.assert_not_called()
                else:
                    self.assertEqual(case.calls[0]["expected_grant_id"], "A")
                    self.assertEqual(case.calls[0]["expected_write_slot"], "Save3")

    def test_handback_observes_again(self):
        import test_playagent_recovery as fixtures
        case = fixtures.RecoveryTests()
        self.addCleanup(case.doCleanups)
        policy = Mock(return_value=dict(command_type="camp_open", payload={}))
        h = dict(ok=True, requiresPlayerGrant=True, sessionId="session", grantId="old", writeSlot="Save3")
        case.play([world(i, "camp", actions=[action("camp_open")]) for i in (1, 2)], policy, 2,
                  health=[dict(h, humanControl=True), dict(h, grantId="new", humanControl=False)])
        policy.assert_called_once()
        self.assertEqual(len(case.calls), 1)
        self.assertEqual(case.calls[0]["expected_sequence"], 2)
        self.assertEqual(case.calls[0]["expected_grant_id"], "new")

    def bind(self, gate, session="s2-test"):
        gate.bind_journal(session, "Save3")

    def test_draw_restart(self):
        self.bind(self.g)
        self.assertTrue(self.g.adopt_draw_purchase(_response(), "buy", dict(_live_purchase(), activeSaveSlot=self.world["activeSaveSlot"])))
        g = GovernanceGate()
        self.bind(g)
        self.assertEqual(g.evaluate_action("camp_open").error_code, "DRAW_PENDING")
        self.assertTrue(g.evaluate_action(SELECT, _payload(_response(False))).allowed)

    def reserve(self, response):
        command, cid = response["commandType"], response["commandId"]
        payload = {} if command == PURCHASE else _payload(response)
        decision = self.g.evaluate_action(command, payload, command_id=cid, acquire_lease=True,
            expected_sequence=10 if command == PURCHASE else 12, expected_state_hash="H",
            expected_session_id="s2-test")
        self.assertTrue(decision.allowed, decision)
        token = decision.lease_token
        binding = payload_binding(command, payload)
        self.assertTrue(self.g.reserve_action(("s2-test", "Save3"), cid, token, binding))
        response["requestFingerprint"] = self.g.active_command.request_fingerprint
        return token, binding

    def test_selection_history(self):
        self.bind(self.g)
        buy, done = _response(), _response(False)
        token, _ = self.reserve(buy)
        live = dict(_live_purchase(), activeSaveSlot=self.world["activeSaveSlot"])
        buy.update(worldSnapshot=live)
        buy["verification"].update(beforeStateHash="H", afterSequence=11, afterStateHash="real")
        self.assertEqual(self.g.complete_command("buy", PURCHASE, None, 200, buy, token)[0], 200)
        subprocess.run([sys.executable, "-B", "-c",
            "from governance import GovernanceGate; g=GovernanceGate(); g.bind_journal('s2-test','Save3'); "
            "assert g.evaluate_action('camp_open').error_code == 'DRAW_PENDING'"], check=True)
        token, binding = self.reserve(done)
        self.g.mark_transport_unknown("select", None, "timeout", token, binding)
        closed = dict(self.world, sequence=13, stateHash="done", writeProtection=dict(drawWriteBlocked=False))
        done.update(worldSnapshot=closed)
        done["verification"].update(beforeStateHash="H", afterSequence=13, afterStateHash="done")
        new = GameBridgeClient(self.client.base_url)
        self.bind(new.governance)
        new.world_snapshot_checked = Mock(return_value=(200, closed))
        history = {"select": done, "buy": buy}
        new.get_result = Mock(side_effect=lambda cid: (200, history[cid]))
        history["buy"] = dict(buy, requestFingerprint="0"*64)
        self.assertFalse(new.reconcile_world_pending("select")[0])
        self.assertIn("select", self.g.journal.pending())
        history["buy"] = buy
        self.assertTrue(new.reconcile_world_pending("select")[0])
        self.bind(self.g)
        self.assertTrue(self.g.evaluate_action("camp_open").allowed)

    def test_mcp_recover_purchase(self):
        live = dict(_live_purchase(), activeSaveSlot=self.world["activeSaveSlot"])
        self.client.get_result = Mock(return_value=(200, _response()))
        self.client.world_snapshot_checked = Mock(return_value=(200, live))
        recover = self.tools["bridge_reconcile"]
        with self.assertRaises(bridge_mcp.ToolError):
            recover("s2-test", "wrong")
        self.assertEqual(recover("s2-test", "buy")["status"], "DRAW_SELECTION_PENDING")
        self.g.observe_draw_world(dict(self.world, sequence=15, writeProtection=dict(drawWriteBlocked=False)))
        self.assertTrue(self.g.evaluate_action("camp_open").allowed)

    def test_partial_resolution(self):
        self.bind(self.g)
        partial = _response()
        token, _ = self.reserve(partial)
        draw_fields(partial).update(after=dict(soulstones=3, purchaseCount=0, lucySkills=["base"]),
            stage="PARTIAL", verificationStatus="PARTIAL", observedEffect="NONFINAL_NATIVE_DELTA",
            reason="PURCHASE_DELTA_NOT_EXACT")
        partial["verification"].update(lifecyclePhase="PARTIAL", effectObserved=False)
        partial.update(ok=False, status="OUTCOME_UNKNOWN", errorCode="DRAW_PARTIAL",
                       executionStage="SIDE_EFFECT_POSSIBLE")
        self.g.complete_command("buy", PURCHASE, None, 500, partial, token)
        self.assertEqual(self.g.last_stop_reason, "DRAW_PARTIAL")
        self.bind(self.g)
        self.g.journal.record_human_resolution(self.g.get_pending_unknown("buy"), "HUMAN_ACCEPTED_CURRENT_STATE", "H")
        self.bind(self.g)
        self.assertFalse(self.g.evaluate_action("camp_open").allowed)
        self.g.observe_draw_world(dict(self.world, sequence=14, writeProtection=dict(drawWriteBlocked=False)))
        self.assertTrue(self.g.evaluate_action("camp_open").allowed)

    def test_grant_rotation(self):
        grant = dict(sessionId="s2-test", grantId="new", writeSlot="Save3")
        with patch("bridge_client.transport.grant_for", return_value=grant), patch(
                "bridge_client.transport.verify_connection", return_value=grant):
            for key, slot in (("old", "Save3"), ("new", "Save2")):
                code, result = self.client.submit_world_action("camp_open", expected_grant_id=key,
                    expected_write_slot=slot, expected_session_id="s2-test")
                self.assertEqual((code, result["errorCode"]), (403, "PLAYER_GRANT_REQUIRED"))
        self.write.assert_not_called()

    def test_scope(self):
        self.bind(self.g)
        self.g.adopt_draw_purchase(_response(), "buy", dict(_live_purchase(), activeSaveSlot=self.world["activeSaveSlot"]))
        self.g._safe_stop_reason = "manual"
        self.bind(self.g, "next")
        self.assertTrue(self.g.evaluate_action("camp_open").allowed)
        self.bind(self.g)
        self.assertEqual(self.g.last_stop_reason, "manual")

    def test_finish(self):
        with patch("governance.ActionJournal.finish", side_effect=RuntimeError("disk")):
            data = self.batch()
        self.assertEqual(data["receipts"][0]["result"]["status"], "SUCCEEDED")
        self.assertEqual(data["receipts"][0]["governanceState"], "RECONCILIATION_REQUIRED")
        self.assertIn("step-1", self.g.journal.pending())
        self.write.assert_called_once()

    def test_finish_lost_race(self):
        seen = []
        self.client._after_complete_before_finally_hook = lambda: seen.append(
            (self.g.state.value, self.g.active_command))
        with patch("governance.ActionJournal.finish", return_value=False):
            data = self.batch()
        self.assertEqual(seen, [("RECONCILIATION_REQUIRED", None)])
        self.assertEqual(data["receipts"][0]["result"]["commandId"], "step-1")
        self.write.assert_called_once()

    def test_projection(self):
        self.change = dict(availableWorldActions=[None])
        data = self.batch()
        self.assertEqual(len(data["receipts"]), 1)
        self.assertEqual(data["stoppedReason"], "OBSERVATION_UNAVAILABLE")

    def test_stale(self):
        self.bind(self.g)
        self.g._safe_stop_reason = "REJECTED:STALE_STATE"
        self.assertEqual(self.batch()["completedSteps"], 2)

    def test_single_stale_and_hard_stop(self):
        self.bind(self.g)
        self.g._safe_stop_reason = "REJECTED:STALE_MODAL_STATE"
        result = self.tools["bridge_act"]("s2-test", self.observe()["revision"], "single",
                                          "camp_open", {}).structured_content
        self.assertTrue(result["result"]["ok"])
        self.g._safe_stop_reason = "manual"
        self.assertEqual(self.batch()["stoppedReason"], "SAFE_STOP")
        self.write.assert_called_once()

    def test_choices(self):
        self.read.side_effect = lambda conn: (200, dict(self.reply(conn)[1], ok=False, status="OUTCOME_UNKNOWN"))
        self.batch()
        obs = self.observe()
        data = self.tools["bridge_choices"]("s2-test", obs["revision"], "camp_open")
        self.assertEqual(data["payloads"], [])
        self.assertEqual(data["governanceState"], "RECONCILIATION_REQUIRED")

    def test_slot(self):
        self.world["inventory"] = [dict(index=1, identified=True, description="visible")]
        rev = self.observe()["revision"]
        inspect = self.tools["bridge_inspect"]
        inspect("s2-test", rev, "inventory", slot_index=1)
        self.health["activeSaveSlot"] = "Save2"
        with self.assertRaises(bridge_mcp.ToolError):
            inspect("s2-test", rev, "inventory", slot_index=1)

    def test_readonly(self):
        self.health.update(requiresPlayerGrant=True, writeSlot="Save3")
        with patch.object(self.g, "bind_journal", side_effect=PermissionError):
            with self.assertRaises(bridge_mcp.ToolError):
                self.tools["bridge_health"]()
            self.server(None)
            self.assertTrue(self.tools["bridge_health"]()["journalUnavailable"])
            self.assertTrue(self.observe()["journalUnavailable"])
            self.assertEqual(self.client.submit_world_action("camp_open")[1]["errorCode"], "READ_ONLY")
            self.write.assert_not_called()
