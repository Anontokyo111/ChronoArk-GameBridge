"""Offline tests through the same PlayAgent entry point as the CLI."""
from copy import deepcopy
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

from bridge_client import GameBridgeClient
from playagent_policy import DecisionPolicy, parse_decision
from playagent_runner import run_episode
from playagent_telemetry import EpisodeConfig, read_episode
from test_playagent_runner import action, world


def use(target):
    return {"itemIndex": 1, "charIndex": target}


def batch(*targets):
    return {"recoveryBatch": [use(i) for i in targets]}


def frame(i, hp=(30, 14, 24), count=2, key="Bread"):
    return world(i, "overworld", "Stage1_2",
                 actions=[action("use_inventory_item", use(n)) for n in range(3)] if count else [],
                 inventory=[dict(index=1, key=key, stackCount=count, identified=True, usable=True)] if count else [],
                 party=[dict(index=n, key=name, hp=hp[n], maxHp=cap, incapacitated=False)
                        for n, (name, cap) in enumerate(zip(("Hein", "Joey", "Narhan"), (30, 21, 27)))])


OK = (200, dict(ok=True, status="SUCCEEDED", verification=dict(evidenceType="INVENTORY_TARGETED_ITEM_APPLIED")))
AFTER = frame(3, (30, 14, 27), 1)


class RecoveryTests(unittest.TestCase):
    def play(self, frames, policy, steps, *, replies=None, mode="compact", health=None, **kwargs):
        folder = TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        client = self.client = Mock(spec=GameBridgeClient)
        client.world_snapshot.side_effect = frames
        client.health.side_effect = health or (lambda: {"inBattle": False})
        client.submit_world_action.side_effect = replies or [OK] * steps
        cfg = EpisodeConfig("test", mode, "cold_start_blind", "mock", "offline", "mock")
        self.report = run_episode(policy, client, cfg, folder.name, max_steps=steps, **kwargs)
        self.calls = [call.kwargs for call in client.submit_world_action.call_args_list]
        return read_episode(Path(folder.name) / "episode.jsonl")[1]

    def test_protocol(self):
        valid = batch(2, 1)
        self.assertEqual(parse_decision(json.dumps(dict(valid, rationale="heal"))), valid)
        for bad in ([], [use(1)] * 5, [use(True)], [use(-1)], [use("1")], [None],
                    [dict(use(1), commandType="overworld_next_stage")], [{"itemIndex": 1}]):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                parse_decision(json.dumps(dict(recoveryBatch=bad, rationale="bad")))
        with self.assertRaises(ValueError):
            parse_decision(json.dumps(dict(valid, commandType="overworld_next_stage", rationale="bad")))

    def test_historical_full_target_drops_tail_and_replans(self):
        decisions = Mock(side_effect=[batch(2, 0, 2), batch(1)])
        steps = self.play([frame(1), frame(2), AFTER, AFTER, frame(5, (30, 14, 27), 1)], decisions, 3)
        self.assertEqual([x["payload"] for x in self.calls], [use(2), use(1)])
        self.assertEqual(steps[1].outcome_code, "RECOVERY_TARGET_FULL")
        self.assertTrue(decisions.call_args.args[1][-1]["remainingCancelled"])
        self.assertEqual(self.calls[1]["expected_state_hash"], "world-5")

    def test_normal_queue_one_policy_call_fresh_receipts_and_new_delta_base(self):
        policy = DecisionPolicy()
        policy.request_decision = Mock(side_effect=[
            (json.dumps(dict(batch(2, 1), rationale="heal")), {}),
            ('{"stop":true,"reason":"finished"}', {})])
        steps = self.play([frame(1), frame(2), AFTER, frame(4, (30, 20, 27), 0)], policy, 3, mode="delta")
        self.assertEqual([x["expected_sequence"] for x in self.calls], [2, 3])
        self.assertEqual([x["payload"] for x in self.calls], [use(2), use(1)])
        self.assertEqual(len({x["command_id"] for x in self.calls}), 2)
        self.assertEqual(len(steps[1].policy_usage), 0)
        self.assertEqual(policy.request_decision.call_count, 2)
        self.assertEqual(steps[2].outcome_code, "POLICY_STOP")
        self.assertFalse(steps[2].is_delta)

    def test_standalone_late_heal_and_missing_hp(self):
        for hp in (21, None, 0, True, -1):
            with self.subTest(hp=hp):
                steps = self.play([frame(1), frame(2, (30, hp, 24))],
                                  lambda *_: dict(command_type="use_inventory_item", payload=use(1)), 1)
                self.assertEqual(steps[0].outcome_status, "BLOCKED")
                self.assertFalse(self.calls)

    def test_no_blind_continuation_on_changed_state(self):
        for change in ("identity", "item", "missing", "ambiguous", "stage", "session", "disabled",
                       "unidentified", "incapacitated", "count", "no_gain", "no_party", "modal"):
            with self.subTest(change=change):
                f = deepcopy(AFTER)
                if change == "identity":
                    f["party"][1]["key"] = "Other"
                elif change == "item":
                    f["inventory"][0]["key"] = "Potion_heal"
                elif change == "missing":
                    f["availableWorldActions"] = []
                elif change == "ambiguous":
                    f["availableWorldActions"].append(f["availableWorldActions"][1])
                elif change == "stage":
                    f["overworld"]["stageKey"] = "Other"
                elif change == "session":
                    f["sessionId"] = "new"
                elif change == "disabled":
                    f["availableWorldActions"][1]["enabled"] = False
                elif change == "unidentified":
                    f["inventory"][0]["identified"] = False
                    del f["inventory"][0]["key"]
                elif change == "incapacitated":
                    f["party"][1]["incapacitated"] = True
                elif change == "count":
                    f["inventory"][0]["stackCount"] = 2
                elif change == "no_gain":
                    f["party"][2]["hp"] = 24
                elif change == "no_party":
                    del f["party"]
                elif change == "modal":
                    f["activeEvent"] = {"title": "test"}
                steps = self.play([frame(1), frame(2), f], lambda *_: batch(2, 1), 2)
                self.assertEqual(len(self.calls), 1)
                self.assertEqual(steps[1].outcome_status, "BLOCKED")

    def test_grant_replaced_after_last_observation_blocks_actual_submission(self):
        original = dict(ok=True, requiresPlayerGrant=True, sessionId="session", grantId="A",
                        writeSlot="Save3", activeSaveSlot="Save3", httpPort=18765)
        replacement = dict(original, grantId="B", token="fixture")
        client = GameBridgeClient()
        frames = [dict(frame(i), activeSaveSlot={"slotName": "Save3", "index": 2}) for i in (1, 2)]
        with patch("bridge_client.transport.grant_for", return_value=replacement), \
                patch("bridge_client.http.client.HTTPConnection") as connection, \
                patch.object(client, "_observe_health"), patch.object(client, "_submit_prepared", return_value=OK) as send:
            response = connection.return_value.getresponse.return_value
            response.status, response.will_close = 200, False
            response.read.return_value = json.dumps(dict(original, grantId="B")).encode()
            steps = self.play(frames, lambda *_: batch(2, 1), 1, health=[original, original],
                              replies=client.submit_world_action)
            send.assert_not_called()
            self.assertEqual(self.calls[0]["expected_grant_id"], "A")
            self.assertEqual(steps[0].outcome_code, "PLAYER_GRANT_REQUIRED")
            # A fresh decision bound to B must still reach the normal send path.
            fresh = dict(original, grantId="B")
            self.play(frames, lambda *_: batch(2), 1, health=[fresh, fresh], replies=client.submit_world_action)
            send.assert_called_once()
            self.assertEqual(self.calls[0]["expected_grant_id"], "B")

    def test_sequence_must_not_regress_after_submission_or_settlement(self):
        for source, observed in ((None, 9), ("afterSequence", 12), ("lastObservedSequence", 12), ("worldSnapshot", 12)):
            with self.subTest(source=source, observed=observed):
                reply = deepcopy(OK)
                if source == "afterSequence":
                    reply[1]["verification"][source] = 14
                elif source:
                    reply[1][source] = {"sequence": 14} if source == "worldSnapshot" else 14
                steps = self.play([frame(10), frame(11), frame(observed, (30, 14, 27), 1)],
                                  lambda *_: batch(2, 1), 2, replies=[reply, OK])
                self.assertEqual([x["expected_sequence"] for x in self.calls], [11])
                self.assertEqual(steps[1].outcome_code, "RECOVERY_SEQUENCE_REGRESSED")

    def test_takeover_and_grant_change(self):
        for health in ({"humanControl": True}, {"grantId": "new"}):
            steps = self.play([frame(1), frame(2), AFTER], lambda *_: batch(2, 1), 2,
                              health=[{"grantId": "a"}, {"grantId": "a"}, health])
            self.assertEqual(steps[-1].outcome_status, "BLOCKED")
            self.assertEqual(len(self.calls), 1)

    def test_unknown_approval_missing_evidence_and_query_budget(self):
        for response, termination in (
                ((504, {"status": "OUTCOME_UNKNOWN"}), "BRIDGE_OUTCOME_UNKNOWN"),
                ((200, {"ok": True, "status": "SUCCEEDED"}), "BRIDGE_OUTCOME_UNKNOWN"),
                ((403, {"status": "REJECTED", "errorCode": "APPROVAL_REQUIRED"}), "APPROVAL_REQUIRED")):
            self.play([frame(1), frame(2)], lambda *_: batch(2, 1), 3, replies=[response])
            self.assertEqual(self.report["termination"], termination)
            self.assertEqual(len(self.calls), 1)
        self.play([frame(1)], lambda *_: batch(2), 2, max_queries=1)
        self.assertFalse(self.calls)
        self.assertEqual(self.report["termination"], "BUDGET_OR_STEP_LIMIT")

    def test_potion_and_other_items(self):
        self.play([frame(1, key="Potion_heal"), frame(2, key="Potion_heal")], lambda *_: batch(1), 1)
        self.assertEqual(len(self.calls), 1)
        self.play([frame(1, key="Other")], lambda *_: batch(1), 1)
        self.assertFalse(self.calls)
        self.play([frame(1, key="Other")], lambda *_: dict(command_type="use_inventory_item", payload=use(0)), 1)
        self.assertEqual(len(self.calls), 1)

    def test_real_camp_field_fixture_and_grant_scope(self):
        path = Path(__file__).parent / "tests/fixtures/camp2_stale_state.json"
        raw = json.loads(path.read_text(encoding="utf-8"))["worldSnapshot"]
        grant = dict(ok=True, requiresPlayerGrant=True, grantId="g", activeSaveSlot="Save3",
                     writeSlot="Save3", sessionId=raw["sessionId"])
        for target, slot, sent in [(0, "Save3", 1), (1, "Save3", 0), (0, "Save2", 0)]:
            with self.subTest(target=target, slot=slot):
                self.play([raw, raw], lambda *_: batch(target), 1, allowed_save_slot="Save3",
                          health=[grant, dict(grant, writeSlot=slot)])
                self.assertEqual(len(self.calls), sent)

    def test_interruption_reaches_stateless_policy_even_without_history(self):
        policy = DecisionPolicy(max_history_turns=0)
        policy.request_decision = Mock(side_effect=[
            (json.dumps(dict(batch(2, 0), rationale="heal")), {}),
            ('{"stop":true,"reason":"reconsidered"}', {})])
        steps = self.play([frame(1), frame(2), AFTER, AFTER], policy, 3, mode="delta")
        self.assertEqual(steps[-1].outcome_code, "POLICY_STOP")
        self.assertEqual(len(self.calls), 1)
        feedback = json.loads(policy.request_decision.call_args.args[0])["history"]
        self.assertEqual(feedback[-1]["code"], "RECOVERY_TARGET_FULL")

    def test_rejected_first_write_and_invalid_first_binding_never_run_tail(self):
        for reply, target in [((409, dict(status="REJECTED", errorCode="STALE_STATE")), 1),
                              (None, 0)]:
            policy = Mock(side_effect=[batch(target, 2), {"observe": True}])
            self.play([frame(1), frame(2), frame(3)], policy, 2, replies=[reply])
            self.assertEqual(len(self.calls), int(reply is not None))
            self.assertEqual(policy.call_count, 2)

    def test_same_target_becomes_full_and_last_effect_is_checked(self):
        for payload, now in [(batch(2, 2), AFTER), (batch(2), frame(3, count=1))]:
            steps = self.play([frame(1), frame(2), now], lambda *_: payload, 2)
            self.assertEqual(len(self.calls), 1)
            self.assertEqual(steps[1].outcome_code, "RECOVERY_TARGET_FULL" if now is AFTER
                             else "RECOVERY_EFFECT_MISMATCH")
