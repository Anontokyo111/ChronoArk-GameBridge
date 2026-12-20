import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch

from agent_observation import ObservationCache
from bridge_client import GameBridgeClient
from governance import SAFE_STOP_ERROR_CODES, ResultClassification, classify_command_result
from playagent_eval import PlayAgentSession, replay_benchmark, summarize_episode
from playagent_policy import parse_decision
from playagent_telemetry import (
    DecisionStepRecord, EpisodeConfig, EpisodeRecorder, audit_boundary, read_episode, wire,
)


def battle(i):
    return {"sessionId": "s", "state": {"battleId": "b", "sequence": i, "stateHash": str(i),
                                        "enemies": [{"name": "犹大"}]}}


def world(scene="field"):
    return {"sessionId": "s", "sequence": 1, "stateHash": "w", "sceneMode": scene,
            "overworld": {"stageKey": "Stage2_2", "mapReady": True}}


def config(mode="delta"):
    return EpisodeConfig("run", mode, "guided_drill", "mock", "153bfd9", "synthetic")


class HarnessTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.log = self.root / "episode.jsonl"
        self.client = Mock(spec=GameBridgeClient)

    def cli(self, cmd, source):
        subprocess.run([sys.executable, "-B", str(Path(__file__).with_name("playagent_eval.py")), cmd,
                        str(source), "--output-dir", str(self.root)], check=True)
        self.assertIn("| 指标 |", (self.root / (cmd + ".md")).read_text(encoding="utf-8"))
        return json.loads((self.root / (cmd + ".json")).read_bytes())

    def test_schema(self):
        for mode, knowledge in [("other", "guided_drill"), ("raw", "other")]:
            with self.assertRaises(ValueError):
                EpisodeConfig("run", mode, knowledge, "mock", "v", "s")

    def test_round_trip_and_scorecard(self):
        rec = EpisodeRecorder(self.log, config())
        steps = []
        for i, (status, inp, cached) in enumerate([
                ("SUCCEEDED", 80, 40), ("REJECTED", 20, 20), ("OUTCOME_UNKNOWN", None, None)], 1):
            step = DecisionStepRecord(i, "now", "battle", "battle", "delta", is_delta=i > 1, obs_bytes=i * 20,
                                      queries_before_action=i, command_type="test", outcome_status=status,
                                      provider_input_tokens=inp, provider_cached_tokens=cached)
            steps.append(step)
            rec.record(step)
        self.assertEqual(read_episode(self.log), (config(), steps))
        report = self.cli("scorecard", self.log)
        self.assertEqual(report, summarize_episode(config(), steps))
        self.assertEqual(report["cache_hit_ratio"], .6)
        self.assertEqual(report["action_rates"], dict.fromkeys(("unknown", "success", "rejected"), 1/3))
        self.assertEqual(report["avg_queries_per_committed_action"], 2)
        self.assertEqual((report["total_obs_bytes"], report["avg_obs_bytes"]), (120, 40))
        self.assertEqual(report["delta_hit_rate"], 2/3)
        self.assertIsNone(summarize_episode(config(), steps[-1:])["cache_hit_ratio"])

    def test_atomic_write_failure(self):
        rec = EpisodeRecorder(self.log, config())
        before = self.log.read_bytes()
        with patch("playagent_telemetry.os.replace", side_effect=OSError), self.assertRaises(OSError):
            rec.record(DecisionStepRecord(1, "now", "world", "field", "delta"))
        self.assertEqual(self.log.read_bytes(), before)
        with self.assertRaises(FileExistsError):
            EpisodeRecorder(self.log, config())

    def test_auditor(self):
        self.assertCountEqual(audit_boundary("/debug/state", {"items": [{"internalKey": 1}]}),
                              ["internal_field:internalKey", "non_public_endpoint"])
        self.assertEqual(audit_boundary("/world-snapshot", {"identified": False, "key": "x"}),
                         ["unidentified_item_key"])
        self.assertFalse(audit_boundary("/action", {"internalKey": None}))

    def test_session_modes(self):
        for mode in ("raw", "compact", "delta"):
            with self.subTest(mode=mode):
                self.client.decision_snapshot.side_effect = [battle(1), battle(2)]
                self.client.inspect_tooltip.return_value = 200, {"text": "原生提示"}
                self.client.submit_action.return_value = 200, {"status": "SUCCEEDED"}
                seen = []
                def policy(obs, history):
                    seen.append(obs)
                    if len(seen) == 1:
                        return {"inspect": {"scope": "buff", "battleId": "stale", "stateHash": "stale",
                                            "sessionId": "stale"}, "usage": {"provider_input_tokens": 100,
                                                                        "provider_cached_tokens": 10}}
                    if len(seen) == 2:
                        self.assertEqual(history[-1]["tooltip"]["text"], "原生提示")
                        return {"command_type": "end_turn", "usage": {"provider_input_tokens": 20,
                                                                      "provider_cached_tokens": 20}}
                    return {"stop": "COMPLETED"}
                path = self.root / mode
                report = PlayAgentSession(config(mode), path, self.client).run(policy, kind="battle")
                self.assertEqual(report["termination"], "COMPLETED")
                self.assertEqual(report["cache_hit_ratio"], .25)
                steps = read_episode(path)[1]
                self.assertEqual(steps[0].calls, ["/decision-snapshot", "/inspect-tooltip", "/action"])
                self.assertEqual(steps[0].queries_before_action, 2)
                self.assertEqual(steps[0].obs_bytes, len(wire(seen[0]).encode()))
                self.assertIn({"raw": "state", "compact": "receipt", "delta": "view"}[mode], seen[0])
                if mode == "delta":
                    self.assertEqual(seen[-1]["base"], seen[0]["revision"])
                self.assertEqual(self.client.submit_action.call_args.kwargs["expected_battle_id"], "b")
                self.client.inspect_tooltip.assert_called_with(scope="buff", battleId="b", stateHash="1", sessionId="s")

    def test_passive_unlock_is_supported_by_policy_and_governance(self):
        raw = world("modal_popup")
        raw.update(activeUiType="PassiveUnlock", nonCombatActionsSupported=True,
                   passiveUnlock={"passiveName": "Visible passive"},
                   availableWorldActions=[{"commandType": "world_cancel_ui", "enabled": True, "payload": {}}])
        self.client.world_snapshot.return_value = raw
        self.client.submit_world_action.return_value = 200, {"ok": True, "status": "SUCCEEDED"}
        policy = Mock(return_value={"command_type": "world_cancel_ui", "payload": {}})
        session = PlayAgentSession(config(), self.log, self.client)
        report = session.run(policy, max_steps=1)
        self.assertEqual(report["committed_actions"], 1)
        policy.assert_called_once()
        self.assertEqual(self.client.submit_world_action.call_args.kwargs["expected_state_hash"], "w")

    def test_gift_window_with_enabled_confirmation_reaches_policy(self):
        payload = {"modalSessionId": "gift"}
        self.client.world_snapshot.return_value = dict(
            world("gift_item"), activeUiType="GiftItemWindow", nonCombatActionsSupported=False,
            giftItemWindow=dict(canConfirm=True, **payload),
            availableWorldActions=[dict(commandType="gift_item_confirm", enabled=True, payload=payload)],
        )
        self.client.submit_world_action.return_value = 200, {
            "status": "SUCCEEDED", "verification": {"evidenceType": "GIFT_ITEMS_CLAIMED"},
        }
        policy = Mock(return_value=dict(command_type="gift_item_confirm", payload=payload))
        report = PlayAgentSession(config(), self.log, self.client).run(policy, max_steps=1)
        policy.assert_called_once()
        self.client.submit_world_action.assert_called_once()
        self.assertEqual(self.client.submit_world_action.call_args.kwargs["payload"], payload)
        self.assertEqual(report["action_rates"]["success"], 1)

    def test_verified_defeat_terminates_or_switches_scene(self):
        for outcome, termination in (("DEFEAT_GAME_OVER", "GAME_DEFEAT"),
                                     ("DEFEAT_NO_GAME_OVER", "COMPLETED"),
                                     ("INVALID", "BRIDGE_OUTCOME_UNKNOWN")):
            with self.subTest(outcome=outcome):
                self.client.reset_mock()
                self.client.decision_snapshot.return_value = battle(1)
                self.client.world_snapshot.return_value = world()
                self.client.submit_action.return_value = 200, dict(status="SUCCEEDED", ok=True, verification=dict(
                    evidenceType="BATTLE_DEFEAT_SETTLED", battleTerminal={"outcome": outcome}))
                policy = Mock(side_effect=[{"command_type": "end_turn", "next_kind": "battle"}, {"stop": "COMPLETED"}])
                report = PlayAgentSession(config(), self.root / outcome, self.client).run(policy, kind="battle", max_steps=2)
                self.assertEqual(report["termination"], termination)
                self.assertEqual(report["battle_outcomes"], [outcome] if outcome != "INVALID" else [])
                self.assertEqual(self.client.world_snapshot.call_count, int(outcome == "DEFEAT_NO_GAME_OVER"))
                self.client.decision_snapshot.assert_called_once()

    def test_stage_boss_handoff_switches_to_world(self):
        self.client.decision_snapshot.return_value = battle(1)
        self.client.world_snapshot.return_value = world()
        self.client.submit_action.return_value = 200, dict(
            status="SUCCEEDED", ok=True, verification=dict(evidenceType="STAGE_BOSS_VICTORY_HANDOFF"))
        policy = Mock(side_effect=[{"command_type": "end_turn", "next_kind": "battle"}, {"stop": "COMPLETED"}])
        report = PlayAgentSession(config(), self.log, self.client).run(policy, kind="battle", max_steps=2)
        self.assertEqual(report["termination"], "COMPLETED")
        self.client.decision_snapshot.assert_called_once()
        self.client.world_snapshot.assert_called_once()

    def test_unknown_stops_before_second_command(self):
        self.client.world_snapshot.return_value = world("overworld")
        self.client.submit_world_action.return_value = 504, {"status": "OUTCOME_UNKNOWN", "errorCode": "SETTLE_TIMEOUT"}
        report = PlayAgentSession(config(), self.log, self.client).run(lambda *_: {"command_type": "walk"})
        self.client.submit_world_action.assert_called_once()
        self.assertEqual(report["termination"], "BRIDGE_OUTCOME_UNKNOWN")
        self.assertEqual(report["milestones"], ["Stage2_2"])
        self.assertEqual(report["action_rates"]["unknown"], 1)
        self.assertIsNone(report["cache_hit_ratio"])

    def test_leak_not_delivered_or_logged(self):
        self.client.world_snapshot.return_value = dict(world(), internalState="secret value")
        policy = Mock()
        report = PlayAgentSession(config("raw"), self.log, self.client).run(policy)
        policy.assert_not_called()
        self.assertEqual(report["fair_play_violations"], ["internal_field:internalState"])
        self.assertNotIn(b"secret value", self.log.read_bytes())

    def test_inspect_limit(self):
        self.client.world_snapshot.return_value = world()
        report = PlayAgentSession(config(), self.log, self.client).run(lambda *_: {"inspect": {"scope": "option"}},
                                                                      max_queries=1)
        self.assertEqual(report["termination"], "BUDGET_OR_STEP_LIMIT")
        self.client.inspect_tooltip.assert_not_called()

    def test_hand_and_fixed_inspect_bind_visible_frame_and_mark_suffix_tokens(self):
        snap = battle(3)
        snap["state"].update(hand=[dict(instanceId=7, masked=False)],
                             allies=[dict(id="a", fixedAbility=dict(skillKey="key", name="固定技能"))])
        self.client.decision_snapshot.return_value = snap
        self.client.inspect_tooltip.side_effect = [
            (200, dict(text="伤害a&，恢复b&。", lines=["&heal_2 a&", "A &amp; B data& b&x a&= c&"])),
            (200, dict(text="已解析")),
        ]
        policy = Mock(side_effect=[
            parse_decision(wire(dict(tooltip=dict(scope="hand", cardInstanceId=7, stateHash="old")))),
            parse_decision(wire(dict(tooltip=dict(scope="fixed", actorId="a", view="native")))),
            dict(stop="COMPLETED"),
        ])
        report = PlayAgentSession(config(), self.log, self.client).run(policy, kind="battle")
        self.assertEqual(report["termination"], "COMPLETED")
        hand, fixed = self.client.inspect_tooltip.call_args_list
        binding = dict(sessionId="s", battleId="b", stateHash="3")
        self.assertEqual(hand.kwargs, dict(binding, scope="hand", cardInstanceId=7, view=None))
        self.assertEqual(fixed.kwargs, dict(binding, scope="fixed", actorId="a", skillKey="key",
                                            name="固定技能", view="native"))
        first, second = policy.call_args.args[1]
        self.assertEqual((first["inspect"], second["inspect"]), (hand.kwargs, fixed.kwargs))
        self.assertTrue(first["tooltip"]["partial"])
        self.assertEqual(first["tooltip"]["unresolvedTokens"], ["a&", "b&", "&heal_2"])
        self.assertNotIn("partial", second["tooltip"])
        self.client.submit_action.assert_not_called()

    def test_hidden_or_unbound_battle_tooltip_never_sent(self):
        snap = battle(3)
        snap["state"].update(hand=[dict(instanceId=1, masked=False), dict(instanceId=2, masked=True)],
                             allies=[dict(id="a", fixedAbility=dict(name="缺少绑定"))])
        self.client.decision_snapshot.return_value = snap
        targets = (dict(scope="hand", cardInstanceId=True), dict(scope="hand", cardInstanceId=2),
                   dict(scope="fixed", actorId="a"), dict(scope="fixed", actorId="unknown"))
        for i, target in enumerate(targets):
            with self.subTest(target=target):
                policy = Mock(return_value=dict(inspect=target))
                session = PlayAgentSession(config(), self.root / f"tooltip-{i}.jsonl", self.client)
                report = session.run(policy, kind="battle")
                self.assertEqual(report["termination"], "AGENT_POLICY_MISTAKE")
                self.client.inspect_tooltip.assert_not_called()

    def test_world_to_battle_refresh_and_partial_usage(self):
        self.client.world_snapshot.return_value = world()
        self.client.decision_snapshot.return_value = battle(1)
        self.client.inspect_tooltip.return_value = 200, {"text": "tooltip"}
        self.client.submit_action.return_value = 409, {"status": "REJECTED", "errorCode": "STALE_STATE"}
        policy = Mock(side_effect=[
            {"observe": True, "next_kind": "battle"},
            {"inspect": {"scope": "buff"}, "usage": {"provider_input_tokens": 50, "provider_cached_tokens": 0}},
            {"command_type": "end_turn"},
        ])
        report = PlayAgentSession(config(), self.log, self.client).run(policy, max_steps=2)
        self.assertEqual(report["avg_queries_per_committed_action"], 3)
        self.assertEqual(report["cache_hit_ratio"], 0)
        self.assertEqual(report["termination"], "BUDGET_OR_STEP_LIMIT")
        self.assertIn("view", policy.call_args.args[0])
        self.assertIsNone(read_episode(self.log)[1][-1].provider_input_tokens)

    @patch("playagent_eval.sleep")
    def test_battle_animation_settles_before_policy(self, pause):
        self.client.health.return_value = {"inBattle": True}
        self.client.decision_snapshot.side_effect = [
            dict(battle(1), actionReadiness={"ready": False, "reason": "DELAY_WAIT_ACTIVE"}),
            dict(battle(2), actionReadiness={"ready": True}),
        ]
        policy = Mock(return_value={"stop": "COMPLETED"})
        report = PlayAgentSession(config(), self.log, self.client, settle_timeout_sec=10).run(policy)
        self.assertEqual(report["termination"], "COMPLETED")
        self.assertEqual(report["fair_play_violations"], [])
        policy.assert_called_once()
        self.assertEqual(policy.call_args.args[0]["view"]["receipt"]["expectedSequence"], 2)
        self.client.world_snapshot.assert_not_called()
        pause.assert_called_once_with(0.4)

    @patch("playagent_eval.sleep")
    def test_battle_skill_modal_remains_actionable_during_not_ready(self, pause):
        self.client.health.return_value = {"inBattle": True}
        modal = {"modalSessionId": "modal", "modalRevision": 1, "optionsComplete": True, "canCancel": True}
        self.client.decision_snapshot.return_value = dict(
            battle(1), actionReadiness={"ready": False, "modalState": "OPEN"},
            modalSelection=modal, availableActions={},
        )
        policy = Mock(return_value={"stop": "COMPLETED"})
        report = PlayAgentSession(config(), self.log, self.client, settle_timeout_sec=10).run(policy)
        self.assertEqual(report["termination"], "COMPLETED")
        policy.assert_called_once()
        pause.assert_not_called()

    @patch("playagent_eval.sleep")
    def test_turn_modal_receipts_continue_through_native_choice(self, pause):
        self.client.health.return_value = {"inBattle": True}
        option = {"optionId": "dialogue_next_123", "optionIndex": 0, "interactable": True}
        modal = {"modalType": "DialogueUI", "modalSessionId": "modal_1", "modalRevision": 2,
                 "optionsComplete": True, "options": [option]}
        readiness = {"ready": False, "modalState": "OPEN", "reason": "BATTLE_DIALOGUE_OPEN"}
        open_frame = dict(battle(3), actionReadiness=readiness, modalSelection=modal,
                          availableActions={"modalActions": [option]})
        open_frame["state"].update(sessionId="s", inBattle=True, battleEnded=False)
        self.client.decision_snapshot.side_effect = [
            battle(1),
            dict(battle(2), actionReadiness=readiness,
                 modalSelection=dict(modal, optionsComplete=False, options=[])),
            open_frame,
            battle(4),
        ]
        self.client.world_snapshot.side_effect = [
            world("battle"),
            dict(world("dialogue"), decisionReadiness="UNREADABLE_DECISION"),
            world("dialogue"),
            world("battle"),
        ]

        def submit(**command):
            is_turn = command["command_type"] == "end_turn"
            result = {
                "commandId": command["command_id"], "commandType": command["command_type"], "ok": True,
                "errorCode": None, "requestFingerprint": "bound",
                "status": "SUCCEEDED_AWAITING_MODAL_CHOICE" if is_turn else "SUCCEEDED",
                "modalType": "DialogueUI" if is_turn else None,
                "verification": {"accepted": True, "executed": True, "effectObserved": True,
                                 "evidenceType": "END_TURN_MODAL_CHOICE_READY" if is_turn else "MODAL_CHOICE_VERIFIED",
                                 "beforeSequence": 1, "afterSequence": 3, "beforeStateHash": "1", "afterStateHash": "3"},
                "snapshot": open_frame,
            }
            classified = classify_command_result(result, command["command_id"], 200,
                                                 expected_command_type=command["command_type"],
                                                 expected_fingerprint="bound", expected_battle_id="b",
                                                 expected_session_id="s", submitted_state_version="b:1:1")
            self.assertEqual(classified.kind, ResultClassification.TERMINAL_OK)
            return 200, result

        self.client.submit_action.side_effect = submit

        def policy(obs, history):
            if not history:
                return {"command_type": "end_turn"}
            if len(history) == 1:
                self.assertEqual(history[-1]["status"], "SUCCEEDED_AWAITING_MODAL_CHOICE")
                row = obs["actions"]["modalActions"][0]
                self.assertEqual(row["commandType"], "select_modal_skill")
                return {"command_type": row["commandType"], "payload": row["payload"]}
            return {"stop": "COMPLETED"}

        session = PlayAgentSession(config("compact"), self.log, self.client, settle_timeout_sec=10,
                                   world_context_in_battle=True)
        report = session.run(policy, kind="battle")
        self.assertEqual(report["termination"], "COMPLETED")
        self.assertEqual(report["committed_actions"], 2)
        self.assertEqual(self.client.submit_action.call_args.kwargs["payload"], {
            "modalSessionId": "modal_1", "modalRevision": 2, "modalOptionId": option["optionId"], "modalOptionIndex": 0,
        })
        pause.assert_called_once()

    @patch("bridge_client.time.sleep")
    def test_client_waits_for_battle_interaction_to_be_enabled(self, pause):
        readiness = {"ready": False, "reason": "BATTLE_TUTORIAL_OPEN"}
        pending = dict(state={"inBattle": True}, actionReadiness=readiness,
                       modalSelection={"optionsComplete": False})
        open_frame = dict(pending, modalSelection={
            "optionsComplete": True, "options": [{"interactable": True}],
        })
        self.client.decision_snapshot.side_effect = [pending, open_frame]
        self.assertIs(GameBridgeClient.wait_until_actionable(self.client), open_frame)
        pause.assert_called_once()

    @patch("playagent_eval.sleep")
    def test_unreadable_battle_modal_stops_without_polling(self, pause):
        self.client.health.return_value = {"inBattle": True, "actionInFlight": True}
        self.client.decision_snapshot.return_value = dict(
            battle(1), actionReadiness={"ready": False, "reason": "MODAL_SKILL_SELECT_OPEN"},
            modalSelection={"optionsComplete": False, "canCancel": False},
        )
        policy = Mock()
        report = PlayAgentSession(config(), self.log, self.client, settle_timeout_sec=10).run(policy)
        self.assertEqual(report["termination"], "BRIDGE_MISSING_INFO")
        policy.assert_not_called()
        pause.assert_not_called()

    @patch("playagent_eval.sleep")
    @patch("playagent_eval.monotonic", side_effect=[0, 0.7, 1.0])
    def test_transition_timeout_keeps_locked_frame_from_policy(self, _, pause):
        self.client.health.return_value = {"inBattle": False, "actionInFlight": True}
        self.client.world_snapshot.return_value = dict(world("loading"), decisionReadiness="TRANSITIONING")
        policy = Mock()
        report = PlayAgentSession(config(), self.log, self.client, settle_timeout_sec=1).run(policy)
        self.assertEqual(report["termination"], "BUDGET_OR_STEP_LIMIT")
        self.assertEqual(report["termination_code"], "TRANSITION_SETTLE_TIMEOUT")
        self.assertEqual(self.client.world_snapshot.call_count, 2)
        self.assertAlmostEqual(pause.call_args.args[0], 0.3)
        pause.assert_called_once()
        policy.assert_not_called()

    def test_transient_stale_reobserves_but_fatal_safe_stop_codes_stop(self):
        del self.client.health
        for code in sorted(SAFE_STOP_ERROR_CODES):
            with self.subTest(code=code):
                self.client.reset_mock()
                self.client.world_snapshot.side_effect = [
                    world("overworld"), dict(world("overworld"), sequence=2, stateHash="fresh"),
                ]
                self.client.submit_world_action.side_effect = [
                    (409, {"status": "REJECTED", "errorCode": code}), (200, {"status": "SUCCEEDED"}),
                ]
                policy = Mock(return_value={"command_type": "walk"})
                path = self.root / code
                report = PlayAgentSession(config(), path, self.client).run(policy, max_steps=2, rejection_limit=2)
                if code in {"STALE_STATE", "STALE_MODAL_STATE"}:
                    self.assertEqual(report["termination"], "BUDGET_OR_STEP_LIMIT")
                    self.assertEqual(self.client.world_snapshot.call_count, 2)
                    self.assertEqual(self.client.submit_world_action.call_count, 2)
                    self.assertEqual(self.client.submit_world_action.call_args.kwargs["expected_sequence"], 2)
                    self.assertEqual(self.client.submit_world_action.call_args.kwargs["expected_state_hash"], "fresh")
                else:
                    self.assertEqual(report["stop_reason"], "BRIDGE_SAFE_STOP")
                    self.assertEqual(report["termination_code"], code)
                    self.client.world_snapshot.assert_called_once()
                    self.client.submit_world_action.assert_called_once()

    @patch("playagent_eval.sleep")
    def test_readiness_stalls(self, pause):
        self.client.health.return_value = {"inBattle": False, "actionInFlight": True}
        for flag, expected in [({"decisionReadiness": "UNREADABLE_DECISION"}, "BRIDGE_MISSING_INFO"),
                               ({"activeUiType": "GiftItemWindow"}, "BRIDGE_UNSUPPORTED_UI")]:
            self.client.world_snapshot.return_value = dict(world(), **flag)
            policy = Mock()
            report = PlayAgentSession(config(), self.root / expected, self.client,
                                      settle_timeout_sec=10).run(policy)
            policy.assert_not_called()
            self.assertEqual(report["termination"], expected)
        pause.assert_not_called()

    def test_unknown_transport_does_not_retry(self):
        self.client.world_snapshot.return_value = world()
        self.client.submit_world_action.side_effect = TimeoutError
        report = PlayAgentSession(config(), self.log, self.client).run(lambda *_: {"command_type": "walk"})
        self.client.submit_world_action.assert_called_once()
        self.assertEqual(report["action_rates"]["unknown"], 1)
        step = read_episode(self.log)[1][0]
        self.assertEqual(step.command_id, self.client.submit_world_action.call_args.kwargs["command_id"])

    def test_replay_cli_both_formats(self):
        data = [battle(1), battle(2), world(), world(), world("camp")]
        folder = self.root / "frames"
        folder.mkdir()
        for i, frame in enumerate(data):
            (folder / f"{i}.json").write_bytes(wire(frame).encode())
        report = self.cli("replay-benchmark", folder)
        self.log.write_bytes("\n".join(map(wire, data)).encode())
        self.assertEqual(self.cli("replay-benchmark", self.log), report)
        self.assertEqual(report["frames_verified"], 5)
        self.assertEqual(report["scope_resets"], 2)
        self.assertEqual(report["full_frame_fallbacks"], 3)
        raw = report["modes"]["raw"]
        self.assertEqual(raw["bytes"], sum(len(wire(f).encode()) for f in data))
        self.assertGreater(raw["bytes"], raw["chars"])
        self.assertIsNone(raw["tokens"])
        self.assertIsNone(report["provider_cached_tokens"])

    def test_replay_rejects_corrupt_delta(self):
        self.log.write_bytes("\n".join(map(wire, [battle(1), battle(2)])).encode())
        observe = ObservationCache.observe
        def corrupt(*args):
            result = observe(*args)
            if "changed" in result:
                result["changed"].clear()
            return result
        with patch.object(ObservationCache, "observe", corrupt), self.assertRaisesRegex(ValueError, "frame 2"):
            replay_benchmark(self.log)


if __name__ == "__main__":
    unittest.main()

