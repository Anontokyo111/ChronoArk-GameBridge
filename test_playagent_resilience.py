"""Offline PlayAgent queue, journal and scorecard regressions."""
from dataclasses import asdict, replace
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

from bridge_client import GameBridgeClient
from playagent_eval import PlayAgentSession, summarize_episode
from playagent_telemetry import DecisionStepRecord, EpisodeConfig, Termination, read_episode, wire
from test_playagent_recovery import OK, batch, frame, use


CONFIG = EpisodeConfig("resilience", "delta", "cold_start_blind", "mock", "offline", "fixture")


class OfflineTest(unittest.TestCase):
    def setUp(self):
        folder = TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)


class QueueTests(OfflineTest):
    def play(self, tail, *, limit=4, health=None, replies=None, **options):
        path = self.root / f"{len(list(self.root.iterdir()))}.jsonl"
        client = self.client = Mock(spec=GameBridgeClient)
        client.health.side_effect = health or (lambda: {"inBattle": False})
        client.world_snapshot.side_effect = [frame(1, count=4), frame(2, count=4), *tail]
        client.submit_world_action.side_effect = replies or [OK] * limit
        self.policy = Mock(side_effect=[batch(2, 1, 1), {"stop": "COMPLETED"}])
        session = PlayAgentSession(CONFIG, path, client, **options)
        self.report = session.run(self.policy, max_steps=limit, history_limit=0)
        self.calls = [call.kwargs for call in client.submit_world_action.call_args_list]
        self.session = session
        config, steps = read_episode(path)
        self.assertEqual(self.report, summarize_episode(config, steps))
        return steps

    def test_mid_queue_interruption_replans_from_new_frame(self):
        for change in ("under", "over", "hp_down", "hp_same", "prior_down", "next_down",
                       "missing_target", "zero_hp", "scene", "session", "grant"):
            with self.subTest(change=change):
                now = frame(3, (30, 14, 27), 3)
                health = [{"grantId": "A"} for _ in range(4)]
                if change in ("under", "over"):
                    now["inventory"][0]["stackCount"] = 4 if change == "under" else 2
                elif change in ("hp_down", "hp_same"):
                    now["party"][2]["hp"] = 23 if change == "hp_down" else 24
                elif change in ("prior_down", "next_down"):
                    now["party"][2 if change == "prior_down" else 1]["incapacitated"] = True
                elif change == "missing_target":
                    del now["party"][1]
                elif change == "zero_hp":
                    now["party"][1]["hp"] = 0
                elif change == "scene":
                    now["sceneMode"] = "camp"
                elif change == "session":
                    now["sessionId"] = "other"
                else:
                    health[2]["grantId"] = "B"
                steps = self.play([now, frame(4, (30, 14, 27), 3)], health=health)
                self.assertEqual([call["payload"] for call in self.calls], [use(2)])
                self.assertIsNone(self.session.recovery)
                self.assertEqual(steps[1].outcome_status, "BLOCKED")
                self.assertEqual(steps[2].stall_category, "COMPLETED")
                self.assertFalse(steps[2].is_delta)
                self.assertTrue(self.policy.call_args.args[1][-1]["remainingCancelled"])
                self.assertEqual(self.report["blocked_steps"], 1)
                self.assertEqual(self.report["recovery_steps"], 1)
                self.assertEqual(self.report["action_counts"], dict(success=1, rejected=0, unknown=0))

    @patch("playagent_eval.sleep")
    def test_loading_cannot_bridge_two_overworld_frames(self, pause):
        loading = dict(frame(3), sceneMode="loading", decisionReadiness="TRANSITIONING")
        steps = self.play([loading, frame(4, (30, 14, 27), 3)], settle_timeout_sec=10)
        self.assertEqual(len(self.calls), 1)
        self.assertIsNone(self.session.recovery)
        pause.assert_not_called()
        self.assertEqual(steps[1].outcome_status, "BLOCKED")
        self.assertEqual(steps[-1].stall_category, "COMPLETED")

    def test_budget_ends_on_verified_write(self):
        for limit in (1, 2, 3):
            with self.subTest(limit=limit):
                self.play([frame(3, (30, 14, 27), 3), frame(4, (30, 17, 27), 2)], limit=limit)
                self.assertEqual(len(self.calls), limit)
                self.assertIsNone(self.session.recovery)
                self.assertEqual(self.client.world_snapshot.call_count, limit + 1)
                self.assertEqual(self.report["termination"], "BUDGET_OR_STEP_LIMIT")
                self.assertEqual(self.report["recovery_steps"], limit)

    def test_early_stop_or_snapshot_error_clears_queue(self):
        for result, stop in ((RuntimeError(), "INFRA_ERROR"),
                             (dict(frame(3), nonCombatActionsSupported=False), "BRIDGE_UNSUPPORTED_UI"),
                             (dict(frame(3), decisionReadiness="UNREADABLE_DECISION"), "BRIDGE_MISSING_INFO")):
            with self.subTest(stop=stop):
                self.play([result])
                self.assertIsNone(self.session.recovery)
                self.assertEqual(len(self.calls), 1)
                self.assertEqual(self.report["termination"], stop)

    def test_unknown_second_write_wins_even_on_last_budget_step(self):
        for limit in (2, 4):
            with self.subTest(limit=limit):
                unknown = (504, dict(status="OUTCOME_UNKNOWN", errorCode="SETTLE_TIMEOUT"))
                steps = self.play([frame(3, (30, 14, 27), 3)], replies=[OK, unknown], limit=limit)
                self.assertEqual(len(self.calls), 2)
                self.assertIsNone(self.session.recovery)
                self.assertEqual(steps[-1].command_id, self.calls[1]["command_id"])
                self.policy.assert_called_once()
                self.assertEqual(self.report["termination"], "BRIDGE_OUTCOME_UNKNOWN")
                self.assertEqual(self.report["termination_code"], "SETTLE_TIMEOUT")
                self.assertEqual(self.report["action_counts"], dict(success=1, rejected=0, unknown=1))
                self.assertEqual(self.report["recovery_steps"], 2)

    def test_journal_write_error_does_not_leave_armed_queue(self):
        client = Mock(spec=GameBridgeClient)
        client.world_snapshot.side_effect = [frame(1), frame(2)]
        client.submit_world_action.return_value = OK
        session = PlayAgentSession(CONFIG, self.root / "log", client)
        with patch.object(session.recorder, "_publish", side_effect=OSError), self.assertRaises(OSError):
            session.run(lambda *_: batch(2, 1))
        client.submit_world_action.assert_called_once()
        self.assertIsNone(session.recovery)


class ReplayTests(OfflineTest):
    def setUp(self):
        super().setUp()
        self.path = self.root / "episode.jsonl"
        self.header = wire({"config": asdict(CONFIG)}).encode() + b"\n"
        self.step = DecisionStepRecord(1, "now", "world", "overworld", "delta")

    def invalid(self, data, line):
        self.path.write_bytes(data)
        with self.assertRaisesRegex(ValueError, rf"line {line}\b"):
            read_episode(self.path)
        self.assertEqual(self.path.read_bytes(), data)

    def test_empty_bad_header_and_truncated_or_corrupt_tail(self):
        for data in (b"", b"\xff", b"{}", b'{"config":', self.header.replace(b'"mock"', b'NaN')):
            with self.subTest(data=data):
                self.invalid(data, 1)
        prefix = self.header + wire(asdict(self.step)).encode() + b"\n"
        for tail in (b'{"step_index":2', b'\xff\xfe', b'{bad}', b'null', b'\n', b'{}'):
            with self.subTest(tail=tail):
                self.invalid(prefix + tail, 3)
        self.path.write_bytes(prefix.rstrip())
        self.assertEqual(read_episode(self.path), (CONFIG, [self.step]))

    def test_missing_fields_and_corrupt_metrics(self):
        row = asdict(self.step)
        for name in ("step_index", "timestamp", "kind", "scene_mode", "observation_mode",
                     "command_type", "outcome_status", "outcome_code", "stall_category"):
            with self.subTest(missing=name):
                self.invalid(self.header + wire({k: v for k, v in row.items() if k != name}).encode(), 2)
        for key, value in (("step_index", True), ("step_index", 1.0), ("step_index", 2),
                           ("observation_mode", "raw"), ("stall_category", "MYSTERY"),
                           ("obs_bytes", -1), ("queries_before_action", True), ("is_delta", 1),
                           ("command_type", []), ("outcome_status", "SUCCEEDED"),
                           ("policy_usage", [None]), ("policy_usage", [{"provider_input_tokens": -2}]),
                           ("calls", [{}]), ("violations", None)):
            with self.subTest(key=key, value=value):
                self.invalid(self.header + wire(dict(row, **{key: value})).encode(), 2)

    def test_nonfinite_values_and_duplicate_keys_cannot_rewrite_evidence(self):
        row = wire(asdict(self.step)).encode()
        for bad in (row.replace(b'"obs_bytes":0', b'"obs_bytes":NaN'),
                    row.replace(b'"latency_ms":null', b'"latency_ms":1e999'),
                    row.replace(b'"step_index":1', b'"step_index":9,"step_index":1')):
            with self.subTest(bad=bad):
                self.invalid(self.header + bad, 2)

    def test_duplicate_gap_and_post_terminal_steps_do_not_replace_first_failure(self):
        for stop, index in ((None, 1), (None, 3), ("GAME_DEFEAT", 2), ("BRIDGE_OUTCOME_UNKNOWN", 2)):
            with self.subTest(stop=stop, index=index):
                first = replace(self.step, stall_category=stop)
                last = replace(self.step, step_index=index, stall_category="COMPLETED")
                self.invalid(self.header + wire(asdict(first)).encode() + b"\n" + wire(asdict(last)).encode(), 3)
                with self.assertRaises(ValueError):
                    summarize_episode(CONFIG, [first, last])

    def test_unknown_receipt_without_stop_cannot_be_followed_by_success(self):
        first = replace(self.step, command_type="walk", outcome_status="OUTCOME_UNKNOWN")
        last = replace(self.step, step_index=2, stall_category="COMPLETED")
        self.invalid(self.header + wire(asdict(first)).encode() + b"\n" + wire(asdict(last)).encode(), 3)
        with self.assertRaises(ValueError):
            summarize_episode(CONFIG, [first, last])

    def test_config_only_and_no_submissions(self):
        self.path.write_bytes(self.header)
        for steps in (read_episode(self.path)[1], [replace(self.step, outcome_status="BLOCKED")]):
            with self.subTest(size=len(steps)):
                report = summarize_episode(CONFIG, steps)
                self.assertEqual(report["total_steps"], len(steps))
                self.assertEqual(report["committed_actions"], 0)
                self.assertEqual(report["blocked_steps"], len(steps))
                self.assertEqual(report["recovery_steps"], 0)
                self.assertEqual(report["action_rates"], dict.fromkeys(("success", "unknown", "rejected")))
                self.assertIsNone(report["avg_queries_per_committed_action"])
                self.assertIsNone(report["provider_input_tokens"])

    def test_legacy_item_without_recovery_marker_is_unmeasured(self):
        row = asdict(replace(self.step, command_type="use_inventory_item", outcome_status="SUCCEEDED"))
        row.pop("is_recovery", None)
        self.path.write_bytes(self.header + wire(row).encode())
        report = summarize_episode(*read_episode(self.path))
        self.assertIsNone(report["recovery_steps"])
        self.assertEqual(report["committed_actions"], 1)

    def test_counts_and_denominators_for_every_termination(self):
        for stop in Termination:
            with self.subTest(stop=stop):
                steps = [self.step,
                         replace(self.step, step_index=2, command_type="walk", outcome_status="FAILED"),
                         replace(self.step, step_index=3, outcome_status="BLOCKED", outcome_code="RECOVERY_TARGET_FULL"),
                         replace(self.step, step_index=4, command_type="use_inventory_item",
                                 outcome_status="SUCCEEDED", is_recovery=True),
                         replace(self.step, step_index=5, command_type="use_inventory_item", is_recovery=False,
                                 outcome_status="SUCCEEDED", stall_category=stop)]
                self.path.write_bytes(self.header + b"\n".join(wire(asdict(s)).encode() for s in steps))
                report = summarize_episode(*read_episode(self.path))
                unknown = int(stop == Termination.BRIDGE_OUTCOME_UNKNOWN)
                self.assertEqual(report["termination"], stop)
                self.assertEqual(report["total_steps"], 5)
                self.assertEqual(report["blocked_steps"], 1)
                self.assertEqual(report["recovery_steps"], 1)
                self.assertEqual(report["committed_actions"], 3)
                counts = dict(success=2 - unknown, rejected=1, unknown=unknown)
                self.assertEqual(report["action_counts"], counts)
                self.assertEqual(report["action_rates"], {k: v / 3 for k, v in counts.items()})
