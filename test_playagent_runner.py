import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from threading import Thread
import unittest
from unittest.mock import Mock, patch
from uuid import uuid4

from agent_view import compact_view
from bridge_client import GameBridgeClient
from governance import AUTO_ACTION_TYPES, CONFIRM_ACTION_TYPES
from playagent_eval import replay_benchmark, summarize_episode
from playagent_runner import (
    CodexCliPolicy, OpenAIAPIPolicy, RunConditions, main,
    parse_decision, run_episode, slot_index,
)
from playagent_telemetry import EpisodeConfig, Termination, audit_boundary, read_episode, wire


@contextmanager
def mock_http(replies):
    received = []
    replies = iter(replies)

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            self.reply(b"")

        def do_POST(self):
            self.reply(self.rfile.read(int(self.headers["Content-Length"])))

        def reply(self, body):
            received.append((self.path, self.headers, body))
            status, result = next(replies)
            if callable(result):
                result = result(json.loads(body))
            data = wire(result).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def log_message(self, *_):
            pass

    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        worker = Thread(target=server.serve_forever, kwargs={"poll_interval": 0.01})
        worker.start()
        try:
            yield f"http://127.0.0.1:{server.server_port}", received
        finally:
            server.shutdown()
            worker.join()


def command(name, payload=None, **extra):
    return wire(dict(commandType=name, payload=payload or {}, rationale="尝试可见动作", **extra))


def chat(content, input_tokens=35, cached_tokens=12, output_tokens=8):
    return {"choices": [{"message": {"content": content}, "finish_reason": "stop"}],
            "usage": {"prompt_tokens": input_tokens, "completion_tokens": output_tokens,
                      "prompt_tokens_details": {"cached_tokens": cached_tokens}}}


def action(name, payload=None, enabled=True):
    return dict(commandType=name, payload=payload or {}, enabled=enabled)


def world(i, mode, stage=None, *, actions=(), **extra):
    return dict(sessionId="session", sequence=i, stateHash=f"world-{i}", sceneMode=mode,
                availableWorldActions=list(actions), decisionReadiness=extra.pop("decisionReadiness", "READY"),
                overworld=extra.pop("overworld", {"stageKey": stage, "mapReady": True} if stage else None),
                **extra)


SAVE3 = {"slotName": "Save3", "index": 2}


def battle(i):
    return dict(state=dict(sessionId="session", battleId="battle-1", sequence=i, stateHash=f"battle-{i}",
                           hand=[{"instanceId": 7, "name": "治疗技能"}]),
                availableActions={"ready": True, "cards": [
                    {"cardInstanceId": 7, "valid": True, "feasible": True, "supported": True,
                     "targetMode": "single_char", "validTargetIds": ["\u654c\u4eba"]}],
                    "swaps": [{"cardInstanceId": 7, "enabled": True}]})


class OpenAITests(unittest.TestCase):
    def test_chat_utf8_usage_static_prefix_and_bounded_history(self):
        observation = {"save": "中文存档"}
        history = [{"code": "old"}, {"code": "new"}, {"inspect": {"scope": "buff"}, "tooltip": {"text": "提示"}}]
        with mock_http([(200, chat(command("save_slot_select", slotIndex="Save3")))] * 2) as (url, received):
            with patch.dict(os.environ, {"OPENAI_API_KEY": "test-key", "OPENAI_BASE_URL": url + "/v1"}):
                policy = OpenAIAPIPolicy(model="test-model", reasoning_effort="low", max_history_turns=1)
            first = policy(observation, history)
            policy({"save": "另一个存档"}, [])
        self.assertEqual(first["payload"], {"slotIndex": 2})
        measured = first["usage"][0]
        self.assertEqual(tuple(measured[k] for k in ("provider_input_tokens", "provider_cached_tokens",
                                                     "provider_output_tokens")), (35, 12, 8))
        self.assertGreater(measured["latency_ms"], 0)
        path, headers, body = received[0]
        self.assertEqual(path, "/v1/chat/completions")
        self.assertEqual(headers["Authorization"], "Bearer test-key")
        self.assertIn("中文存档".encode("utf-8"), body)
        sent = json.loads(body)
        self.assertEqual(sent["response_format"], {"type": "json_object"})
        self.assertEqual(sent["reasoning_effort"], "low")
        self.assertEqual(sent["messages"][0], json.loads(received[1][2])["messages"][0])
        data = json.loads(sent["messages"][1]["content"])
        self.assertEqual(data["history"], [{"code": "new"}])
        self.assertEqual(data["tooltips"], [history[-1]])

    def test_responses_direct_http_and_zero_cached_tokens(self):
        response = {"status": "completed", "output": [
            {"type": "reasoning"}, {"type": "message", "content": [
                {"type": "output_text", "text": wire({"tooltip": {"scope": "buff", "name": "增益"}})}]}],
            "usage": {"input_tokens": 51, "output_tokens": 9, "input_tokens_details": {"cached_tokens": 0}}}
        with mock_http([(200, response)]) as (url, received):
            policy = OpenAIAPIPolicy(model="model", api_key="key", base_url=url, api_style="responses",
                                     reasoning_effort="medium", max_history_turns=0)
            result = policy({}, [{"code": "old"}, {"inspect": {"scope": "buff"}, "tooltip": {"text": "增益"}}])
        self.assertEqual(result["inspect"], {"scope": "buff", "name": "增益"})
        self.assertEqual(result["usage"][0]["provider_cached_tokens"], 0)
        self.assertEqual(result["usage"][0]["provider_input_tokens"], 51)
        self.assertEqual(result["usage"][0]["provider_output_tokens"], 9)
        self.assertEqual(received[0][0], "/responses")
        sent = json.loads(received[0][2])
        self.assertEqual(sent["reasoning"], {"effort": "medium"})
        self.assertEqual(sent["text"], {"format": {"type": "json_object"}})
        context = json.loads(sent["input"][1]["content"])
        self.assertEqual(context["history"], [])
        self.assertEqual(context["tooltips"][0]["tooltip"]["text"], "增益")

    def test_stateless_delta_policy_preserves_the_observation_base(self):
        first = {"revision": "r1", "view": {"kind": "world", "old": True, "actions": ["move"]}}
        second = {"base": "r1", "revision": "r2", "changed": {"actions": ["claim"]}, "removed": ["old"]}
        with mock_http([(200, chat(command("reward_claim_all")))] * 3) as (url, received):
            policy = OpenAIAPIPolicy(model="m", api_key="key", base_url=url)
            for observation in (first, second, second):
                policy(observation, [])
        observations = [json.loads(json.loads(body)["messages"][1]["content"])["observation"]
                        for _, _, body in received]
        self.assertEqual(observations, [
            {"kind": "world", "old": True, "actions": ["move"]},
            {"kind": "world", "actions": ["claim"]},
            {"kind": "world", "actions": ["claim"]},
        ])

    def test_format_repair_once_and_usage_from_both_requests(self):
        for second in (chat(command("end_turn"), 42, 20, 7), chat("[]", 42, 20, 7)):
            with self.subTest(valid=second["choices"][0]["message"]["content"] != "[]"):
                with mock_http([(200, chat("broken response")), (200, second)]) as (url, received):
                    policy = OpenAIAPIPolicy(model="m", api_key="key", base_url=url)
                    decision = policy({}, [])
                self.assertEqual(len(received), 2)
                initial = json.loads(received[0][2])["messages"]
                retry = json.loads(received[1][2])["messages"]
                self.assertEqual(retry[:-1], initial)
                self.assertNotIn("broken response", str(retry))
                self.assertEqual([sample["provider_input_tokens"] for sample in decision["usage"]], [35, 42])
                if second["choices"][0]["message"]["content"] == "[]":
                    self.assertEqual(decision["code"], "INVALID_POLICY_DECISION")
                else:
                    self.assertEqual(decision["command_type"], "end_turn")

    def test_http_error_stops_without_retry_or_body_exposure(self):
        with mock_http([(429, {"error": {"message": "private provider details"}})]) as (url, received):
            policy = OpenAIAPIPolicy(model="m", api_key="key", base_url=url)
            decision = policy({}, [])
        self.assertEqual(len(received), 1)
        self.assertEqual(decision["stop"], Termination.INFRA_ERROR)
        self.assertEqual(decision["code"], "OPENAI_HTTP_429")
        self.assertGreater(decision["usage"][0]["latency_ms"], 0)
        self.assertNotIn("private provider details", str(decision))


def codex_events(content, thread=None, *extra, usage=(304, 200, 13)):
    return "\n".join(map(wire, [
        {"type": "thread.started", "thread_id": thread or str(uuid4())},
        *extra,
        {"type": "item.completed", "item": {"type": "agent_message", "text": content}},
        {"type": "turn.completed", "usage": dict(zip(("input_tokens", "cached_input_tokens", "output_tokens"), usage))},
    ]))


class CodexTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        path = Path(self.temp.name)
        self.exe = path / "codex.exe"
        self.exe.touch()
        self.home = path / "existing-home"
        self.home.mkdir()
        (self.home / "config.toml").write_text("# unrelated config", encoding="utf-8")
        (self.home / "AGENTS.md").write_text("unrelated instructions", encoding="utf-8")
        env = patch.dict(os.environ, {"CODEX_HOME": str(self.home), "CODEX_PATH": str(self.exe)})
        env.start()
        self.addCleanup(env.stop)

    @patch("playagent_runner.subprocess.run")
    def test_isolated_resume_and_usage(self, run):
        thread_id = str(uuid4())

        def invoke(args, **kwargs):
            self.assertEqual(Path(args[0]), self.exe)
            self.assertEqual(args[args.index("--sandbox") + 1], "read-only")
            self.assertIn("--ignore-user-config", args)
            self.assertIn("shell_tool", args)
            self.assertIn('web_search="disabled"', args)
            self.assertEqual(list(kwargs["cwd"].iterdir()), [])
            self.assertEqual(list(Path(kwargs["env"]["CODEX_HOME"]).iterdir()), [])
            self.assertEqual(kwargs["encoding"], "utf-8")
            self.assertIn("技能提示", kwargs["input"])
            self.assertEqual(args[-1], "-")
            return subprocess.CompletedProcess(args, 0, codex_events(command("exchange_card", cardInstanceId=7),
                                                                    thread_id))

        run.side_effect = invoke
        with CodexCliPolicy(resume=True, model="test-model") as policy:
            first = policy({"name": "技能提示"}, [])
            second = policy({"name": "技能提示"}, [])
            cwd = policy.cwd
        self.assertFalse(cwd.exists())
        self.assertNotIn("resume", run.call_args_list[0].args[0])
        self.assertEqual(run.call_args.args[0][-3:], ["resume", thread_id, "-"])
        for result, counts in ((first, (304, 200, 13)), (second, (0, 0, 0))):
            self.assertEqual(result["payload"], {"cardInstanceId": 7})
            self.assertEqual(tuple(result["usage"][0][key] for key in (
                "provider_input_tokens", "provider_cached_tokens", "provider_output_tokens")), counts)

    def test_cumulative_usage_resets_with_provider_or_fresh_context(self):
        fields = ("provider_input_tokens", "provider_cached_tokens", "provider_output_tokens")
        choice = command("camp_open")
        with CodexCliPolicy(resume=True) as policy:
            thread = str(uuid4())
            policy.parse_events(codex_events(choice, thread, usage=(304, 200, 13)), 0)
            _, reset = policy.parse_events(codex_events(choice, thread, usage=(51, 20, 7)), 0)
            _, resumed = policy.parse_events(codex_events(choice, thread, usage=(75, 36, 10)), 0)
        with policy:
            _, fresh = policy.parse_events(codex_events(choice, usage=(100, 30, 5)), 0)
        self.assertEqual(tuple(reset[key] for key in fields), (None, None, None))
        self.assertEqual(tuple(resumed[key] for key in fields), (24, 16, 3))
        self.assertEqual(tuple(fresh[key] for key in fields), (100, 30, 5))

    def test_cumulative_usage_rejects_inconsistent_tuple_and_resumes_from_new_baseline(self):
        fields = ("provider_input_tokens", "provider_cached_tokens", "provider_output_tokens")
        choice = command("camp_open")
        for discontinuity in ((320, 20, 17), (320, 240, 17)):
            with self.subTest(discontinuity=discontinuity), CodexCliPolicy(resume=True) as policy:
                thread = str(uuid4())
                policy.parse_events(codex_events(choice, thread, usage=(304, 200, 13)), 0)
                _, unknown = policy.parse_events(codex_events(choice, thread, usage=discontinuity), 0)
                totals = tuple(value + increment for value, increment in zip(discontinuity, (24, 16, 3)))
                _, resumed = policy.parse_events(codex_events(choice, thread, usage=totals), 0)
                self.assertEqual(tuple(unknown[key] for key in fields), (None, None, None))
                self.assertEqual(tuple(resumed[key] for key in fields), (24, 16, 3))

    @patch("playagent_runner.subprocess.run")
    def test_cli_default_delta_reaches_resumed_codex_and_replays_cleanly(self, run):
        thread_id = str(uuid4())
        totals = [(304, 200, 13), (455, 320, 22), (657, 420, 34), (900, 620, 51)]
        run.side_effect = [subprocess.CompletedProcess([], 0, codex_events(command("camp_open"), thread_id, usage=usage))
                           for usage in totals]

        def succeeded(body):
            return {"commandId": body["commandId"], "commandType": body["commandType"],
                    "status": "SUCCEEDED", "ok": True}

        health = {"inBattle": False, "internalHealthMetadata": "never recorded"}
        selected = [world(i, "camp", actions=[action("camp_open")]) for i in range(1, 5)]
        replies = [reply for frame in selected for reply in [(200, health), (200, frame), (200, succeeded)]]
        root = Path(self.temp.name) / "delta-cli"
        with mock_http(replies) as (url, received), patch("builtins.print"):
            code = main(["--backend", "codex-cli", "--codex-resume", "--bridge-url", url,
                         "--output-dir", str(root), "--max-steps", "4"])
        self.assertEqual(code, 2)
        self.assertEqual([path for path, _, _ in received], ["/health", "/world-snapshot", "/action"] * 4)
        self.assertEqual(run.call_count, 4)
        first = json.loads(run.call_args_list[0].kwargs["input"].splitlines()[-1])["observation"]
        second = json.loads(run.call_args_list[1].kwargs["input"])["observation"]
        last = json.loads(run.call_args.kwargs["input"])
        self.assertIn("view", first)
        self.assertEqual(second["base"], first["revision"])
        self.assertIn("changed", second)
        self.assertNotIn("view", last["observation"])
        self.assertEqual(len(last["history"]), 2)
        self.assertTrue(all(item["status"] == "SUCCEEDED" and "observation" not in item
                            for item in last["history"]))
        self.assertEqual(run.call_args.args[0][-3:], ["resume", thread_id, "-"])

        cfg, steps = read_episode(root / "episode.jsonl")
        self.assertEqual(cfg.observation_mode, "delta")
        self.assertEqual([step.is_delta for step in steps], [False, True, True, True])
        self.assertTrue(all(step.calls == ["/world-snapshot", "/action"] for step in steps))
        report = json.loads((root / "report.json").read_bytes())
        self.assertEqual(report["delta_hit_rate"], 0.75)
        fields = ("provider_input_tokens", "provider_cached_tokens", "provider_output_tokens")
        self.assertEqual([tuple(getattr(step, key) for key in fields) for step in steps],
                         [(304, 200, 13), (151, 120, 9), (202, 100, 12), (243, 200, 17)])
        self.assertEqual(tuple(report[key] for key in fields), totals[-1])
        self.assertEqual(report, summarize_episode(cfg, steps))
        self.assertAlmostEqual(report["cache_hit_ratio"], 620 / 900)
        self.assertEqual(report["fair_play_violations"], [])
        self.assertEqual(replay_benchmark(root)["delta_hit_rate"], 0.75)
        raw = [json.loads(line) for line in (root / "raw_frames.jsonl").read_bytes().splitlines()]
        self.assertEqual(raw, selected)
        for frame in raw:
            self.assertEqual(audit_boundary("/world-snapshot", frame), [])

    @patch("playagent_runner.subprocess.run")
    def test_subprocess_failure_timeout_and_tool_activity_stop(self, run):
        activity = {"type": "item.started", "item": {"type": "command_execution"}}
        outcomes = [
            (subprocess.CompletedProcess([], 4, ""), "CODEX_EXIT_4"),
            (subprocess.CompletedProcess([], 0, "bad JSONL"), "CODEX_INVALID_JSONL"),
            (subprocess.CompletedProcess([], 0, codex_events(command("wait_turn"), None, activity)),
             "CODEX_BOUNDARY_TOOL_USE"),
            (subprocess.TimeoutExpired("codex", 1), "CODEX_TIMEOUT"),
        ]
        for result, code in outcomes:
            with self.subTest(code=code), CodexCliPolicy(codex_path=self.exe) as policy:
                run.reset_mock(side_effect=True)
                run.side_effect = [result]
                decision = policy({}, [])
                run.assert_called_once()
                self.assertIn("--ephemeral", run.call_args.args[0])
                self.assertEqual(decision["stop"], Termination.INFRA_ERROR)
                self.assertEqual(decision["code"], code)
                self.assertGreater(decision["usage"][0]["latency_ms"], 0)

    @patch("playagent_runner.subprocess.run")
    def test_tool_activity_is_recorded_even_on_nonzero_exit(self, run):
        activity = {"type": "item.started", "item": {"type": "command_execution"}}
        for exit_status, prefix in ((0, ""), (4, ""), (4, "bad JSONL\n")):
            with self.subTest(exit_status=exit_status, prefix=prefix), CodexCliPolicy(codex_path=self.exe) as policy:
                run.return_value = subprocess.CompletedProcess([], exit_status,
                    prefix + codex_events(command("title_open_saves"), None, activity))
                client = Mock(spec=GameBridgeClient)
                client.world_snapshot.return_value = world(1, "title", actions=[action("title_open_saves")])
                root = Path(self.temp.name) / f"{exit_status}-{bool(prefix)}"
                cfg = EpisodeConfig("tool-boundary", "compact", "cold_start_blind", "mock", "r2", "mock")
                report = run_episode(policy, client, cfg, root)
                _, steps = read_episode(root / "episode.jsonl")
                self.assertEqual(steps[0].violations, ["CODEX_BOUNDARY_TOOL_USE"])
                self.assertEqual(report["fair_play_violations"], steps[0].violations)
                self.assertEqual(report["termination_code"], "CODEX_BOUNDARY_TOOL_USE")
                client.submit_world_action.assert_not_called()


class RunnerTests(unittest.TestCase):
    def test_camp_approaches_require_exact_payload_and_confirm_portal(self):
        actions = [
            {"commandType": "overworld_move_tile", "enabled": True,
             "payload": {"x": 3, "y": 4, "optionLabel": "Campfire / Camp Menu"}},
            {"commandType": "endgame_master_portal_enter", "enabled": True,
             "payload": {"x": 5, "y": 4, "optionLabel": "Main Story Portal"}},
        ]
        view = compact_view({"sceneMode": "overworld", "availableWorldActions": actions})
        guard = RunConditions()
        self.assertIn("overworld_move_tile", AUTO_ACTION_TYPES)
        self.assertIn("endgame_master_portal_enter", CONFIRM_ACTION_TYPES)
        self.assertNotIn("endgame_master_portal_enter", AUTO_ACTION_TYPES)
        for action in actions:
            name, payload = action["commandType"], action["payload"]
            decision = parse_decision(command(name, {"x": payload["x"], "y": payload["y"],
                                                      "option_label": payload["optionLabel"]}))
            self.assertEqual(decision["payload"], payload)
            self.assertIsNone(guard.guard(name, decision["payload"], view))
            self.assertEqual(guard.guard(name, {"x": payload["x"], "y": payload["y"]}, view),
                             "ACTION_NOT_ADVERTISED")

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.client = Mock(spec=GameBridgeClient)
        self.config = EpisodeConfig("test-run", "compact", "cold_start_blind", "mock", "72f0eec", "mock")

    def test_endgame_advertised_payloads_round_trip_through_runner(self):
        actions = (
            ("overworld_interact_tile", {"x": 3, "y": 4}),
            ("overworld_interact_nearby", {}),
            ("use_inventory_item", {"itemIndex": 1, "itemKey": "Scroll_Mapping"}),
            ("use_inventory_item", {"itemIndex": 2, "itemKey": "Scroll_Teleport"}),
            ("endgame_necklace_open", {}),
            ("endgame_necklace_submit", {"itemIndex": 3, "itemKey": "LucysNecklace4"}),
            ("endgame_master_portal_enter", {}),
            ("endgame_ending_choose", {"optionIndex": 1, "optionLabel": "Choose this ending"}),
        )
        conditions = RunConditions()
        for index, (name, payload) in enumerate(actions):
            with self.subTest(action=name, payload=payload):
                observed = world(index, "overworld", actions=[action(name, payload)])
                view = compact_view(observed)
                self.assertEqual(audit_boundary("/world-snapshot", observed), [])
                self.assertEqual(audit_boundary("/world-snapshot", view), [])
                parsed = parse_decision(command(name, payload))
                self.assertEqual(parsed, {"command_type": name, "payload": payload})
                self.assertIsNone(conditions.guard(name, payload, view))
                self.assertEqual(conditions.guard(name, dict(payload, optionLabel="stale"), view),
                                 "ACTION_NOT_ADVERTISED")
                self.assertEqual(conditions.guard(name, payload, compact_view(world(index, "overworld"))),
                                 "ACTION_NOT_ADVERTISED")

    def test_multi_step_save_guard_battle_swap_camp_and_replay(self):
        save_panel = {"slots": [{"slotName": "Save1", "index": 0}, dict(SAVE3, loopText="\u4e34\u65f6\u5b58\u6863")]}
        select = action("save_slot_select", {"slotIndex": 2})
        selected = [
            world(1, "title", actions=[action("title_open_saves")]),
            world(2, "save_select", saveSelect=save_panel, actions=[select]),
            world(3, "save_select", saveSelect=save_panel, actions=[select]),
            battle(10), battle(11), world(6, "overworld", "Stage_Camp", activeSaveSlot=SAVE3),
        ]
        self.client.world_snapshot.side_effect = [
            *selected[:3], world(4, "battle", activeSaveSlot=SAVE3),
            world(5, "battle", activeSaveSlot=SAVE3), selected[-1],
        ]
        self.client.health.side_effect = [{"inBattle": value} for value in (False, False, False, True, True, False)]
        self.client.decision_snapshot.side_effect = selected[3:5]
        self.client.submit_world_action.return_value = 200, {"status": "SUCCEEDED", "ok": True}
        self.client.submit_action.return_value = 200, {"status": "SUCCEEDED", "ok": True}
        decisions = [
            command("title_open_saves"), command("save_slot_select", slotIndex=0),
            command("save_slot_select", {"slotIndex": 2}, expectedSequence=99, protocolVersion=99),
            command("play_card", {"target_actor_id": "敌人"}, cardInstanceId=7, expectedBattleId="stale"),
            command("exchange_card", card_instance_id=7),
        ]
        replies = [(200, chat(text)) for text in decisions]
        replies.insert(3, (200, chat("bad JSON")))
        with mock_http(replies) as (url, received):
            policy = OpenAIAPIPolicy(model="m", api_key="key", base_url=url, allowed_save_slot=2)
            report = run_episode(policy, self.client, self.config, self.root, allowed_save_slot=2,
                                 stop_at_stage="Stage_Camp")
        self.assertEqual(len(received), 6)
        self.assertEqual(report["termination"], "COMPLETED")
        self.assertEqual(report["total_steps"], 6)
        self.assertEqual(report["committed_actions"], 4)
        self.assertEqual(report["termination_code"], "STOP_AT_STAGE")
        self.assertEqual(report["fair_play_violations"], [])
        cfg, steps = read_episode(self.root / "episode.jsonl")
        self.assertEqual(cfg, self.config)
        self.assertEqual(steps[1].outcome_code, "SAVE_SLOT_NOT_ALLOWED")
        self.assertIsNone(steps[1].command_id)
        self.assertNotIn("/action", steps[1].calls)
        self.assertEqual(steps[3].provider_input_tokens, 70)
        self.assertEqual(steps[3].provider_cached_tokens, 24)
        self.assertEqual(steps[3].provider_output_tokens, 16)
        self.assertEqual(len(steps[3].policy_usage), 2)
        self.assertGreater(steps[3].latency_ms, 0)
        self.assertIsNone(steps[-1].provider_input_tokens)
        self.assertEqual(self.client.submit_world_action.call_count, 2)
        save = self.client.submit_world_action.call_args.kwargs
        self.assertEqual(save["payload"], {"slotIndex": 2})
        self.assertEqual((save["expected_sequence"], save["expected_state_hash"]), (3, "world-3"))
        attack, swap = [call.kwargs for call in self.client.submit_action.call_args_list]
        self.assertEqual(attack["payload"], {"cardInstanceId": 7, "targetActorId": "敌人"})
        self.assertEqual((attack["expected_battle_id"], attack["expected_sequence"], attack["expected_state_hash"]),
                         ("battle-1", 10, "battle-10"))
        self.assertEqual((swap["command_type"], swap["expected_sequence"]), ("exchange_card", 11))
        raw = self.root / "raw_frames.jsonl"
        self.assertIn("临时存档".encode("utf-8"), raw.read_bytes())
        self.assertEqual([json.loads(line) for line in raw.read_text(encoding="utf-8").splitlines()], selected)
        for frame in selected:
            endpoint = "/decision-snapshot" if "state" in frame else "/world-snapshot"
            self.assertEqual(audit_boundary(endpoint, frame), [])
        replay = replay_benchmark(raw)
        self.assertEqual(replay, replay_benchmark(self.root))
        self.assertEqual(replay["frames_verified"], len(selected))
        self.assertEqual(replay["full_frame_fallbacks"], 4)
        replay_dir = self.root / "replay"
        subprocess.run([sys.executable, "-B", str(Path(__file__).with_name("playagent_eval.py")),
                        "replay-benchmark", str(self.root), "--output-dir", str(replay_dir)], check=True)
        self.assertEqual(json.loads((replay_dir / "replay-benchmark.json").read_bytes()), replay)
        self.assertEqual(json.loads((self.root / "report.json").read_text(encoding="utf-8")), report)
        self.assertIn("STOP_AT_STAGE", (self.root / "report.md").read_text(encoding="utf-8"))

    def test_start_and_continue_require_native_slot_binding(self):
        for scene, name in (("title", "title_start_game"), ("keep_playing", "keep_playing_continue")):
            for slot in (None, {"slotName": "Save1", "index": 0}, {"slotName": "Save1", "index": 2}, SAVE3):
                with self.subTest(scene=scene, slot=slot):
                    active = slot == SAVE3
                    self.client.reset_mock()
                    self.client.world_snapshot.return_value = world(
                        1, scene, actions=[action(name)], activeSaveSlot=slot)
                    self.client.submit_world_action.return_value = 200, {"status": "SUCCEEDED"}
                    with tempfile.TemporaryDirectory(dir=self.root) as root:
                        report = run_episode(lambda *_: {"command_type": name}, self.client, self.config, root,
                                             allowed_save_slot="Save3", max_steps=1)
                    self.assertEqual(report["termination_code"], None if active else "SAVE_SLOT_UNVERIFIED")
                    self.assertEqual(self.client.submit_world_action.call_count, int(active))

    def test_prebinding_navigation_requires_matching_scene_and_advertised_action(self):
        conditions = RunConditions(allowed_save_slot=2)
        for scene, name in (("keep_playing", "keep_playing_cancel"), ("intro", "intro_continue")):
            for observed_scene, actions, expected in (
                    (scene, [action(name)], None),
                    (scene, [], "ACTION_NOT_ADVERTISED"),
                    ("title", [action(name)], "SAVE_SLOT_UNVERIFIED")):
                with self.subTest(command=name, scene=observed_scene, advertised=bool(actions)):
                    view = compact_view(world(1, observed_scene, actions=actions))
                    self.assertEqual(conditions.guard(name, {}, view), expected)

    def test_attached_run_requires_matching_slot_before_actions_or_completion(self):
        for slot in (None, {"slotName": "Save3", "index": 0}, SAVE3):
            with self.subTest(slot=slot), tempfile.TemporaryDirectory(dir=self.root) as root:
                policy = Mock()
                self.client.world_snapshot.return_value = world(1, "overworld", "Stage_Camp", activeSaveSlot=slot)
                report = run_episode(policy, self.client, self.config, root,
                                     allowed_save_slot=2, stop_at_stage="Stage_Camp")
                self.assertEqual(report["termination_code"],
                                 "STOP_AT_STAGE" if slot == SAVE3 else "SAVE_SLOT_UNVERIFIED")
                policy.assert_not_called()
                self.client.submit_world_action.assert_not_called()

    def test_bound_session_rejects_slot_switch_and_battle_session_change(self):
        for second_frame in (world(2, "overworld", activeSaveSlot=None),
                             world(2, "battle", activeSaveSlot=SAVE3)):
            with self.subTest(scene=second_frame["sceneMode"]), tempfile.TemporaryDirectory(dir=self.root) as root:
                self.client.reset_mock()
                self.client.world_snapshot.side_effect = [
                    world(1, "overworld", actions=[action("camp_open")], activeSaveSlot=SAVE3), second_frame]
                replacement = battle(10)
                replacement["state"]["sessionId"] = "replacement-session"
                self.client.decision_snapshot.return_value = replacement
                self.client.submit_world_action.return_value = 200, {"status": "SUCCEEDED"}
                policy = Mock(return_value={"command_type": "camp_open"})
                report = run_episode(policy, self.client, self.config, root, allowed_save_slot=2)
                self.assertEqual(report["termination_code"], "SAVE_SLOT_UNVERIFIED")
                policy.assert_called_once()
                self.client.submit_world_action.assert_called_once()
                self.client.submit_action.assert_not_called()

    def test_temporary_save_stage_never_triggers_a_live_stop(self):
        for scene, flags in (("title", {}), ("keep_playing", {}), ("save_select", {}),
                             ("field_loading", {}), ("overworld", {"unitySceneName": "Load"}),
                             ("overworld", {"decisionReadiness": "UNREADABLE_DECISION"})):
            with self.subTest(scene=scene, flags=flags), tempfile.TemporaryDirectory(dir=self.root) as root:
                self.client.world_snapshot.return_value = world(1, scene, "Stage_Camp", activeSaveSlot=SAVE3,
                                                                runMeta={"stageKey": "Stage_Camp"}, **flags)
                report = run_episode(lambda *_: {"stop": Termination.AGENT_POLICY_MISTAKE},
                                     self.client, self.config, root, allowed_save_slot=2, max_steps=1,
                                     stop_at_stage="Stage_Camp", stop_at_camp_count=1, settle_timeout_sec=0)
                self.assertNotEqual(report["termination_code"], "STOP_AT_STAGE")
                self.assertEqual(report["milestones"], [])
                self.client.submit_world_action.assert_not_called()

    def test_unready_map_neither_stops_at_stage_nor_counts_camp(self):
        for readiness in ({"mapReady": False}, {}, {"mapReady": 1}, {"mapReady": True, "movementLocked": True}):
            for target in ("Stage_Camp", "camp_count=1"):
                with self.subTest(readiness=readiness, target=target):
                    conditions = RunConditions(stage=target, allowed_save_slot=2)
                    frame = world(1, "overworld", activeSaveSlot=SAVE3, overworld={
                        "stageKey": "Stage_Camp", "isCamp": True, "movementLocked": False, **readiness,
                    })
                    self.assertIsNone(conditions.observe(Mock(), frame, frame))
                    self.assertTrue(conditions.slot_verified)
                    self.assertEqual(conditions.camps, 0)
                    self.assertFalse(conditions.in_camp)

    def test_foreground_camp_ui_counts_without_temporary_save_stage(self):
        self.client.world_snapshot.return_value = world(1, "camp", camp={}, activeSaveSlot=SAVE3)
        policy = Mock()
        report = run_episode(policy, self.client, self.config, self.root, allowed_save_slot=2, stop_at_camp_count=1)
        self.assertEqual(report["termination_code"], "STOP_AT_STAGE")
        policy.assert_not_called()

    def test_difficulty_payload_is_command_specific(self):
        command = "pre_run_set_difficulty"
        for value in ("normal", "expert"):
            payload = {"difficulty": value}
            parsed = parse_decision(wire(dict(commandType=command, payload=payload, rationale="choose")))
            self.assertEqual(parsed, {"command_type": command, "payload": payload})
            view = compact_view(world(1, "pre_run_char_select", actions=[action(command, payload)]))
            self.assertIsNone(RunConditions().guard(command, parsed["payload"], view))
        for payload in ({}, *({"difficulty": v} for v in ("hope", "Expert", "", None, True, 1, []))):
            with self.subTest(payload=payload), self.assertRaises(ValueError):
                parse_decision(wire(dict(commandType=command, payload=payload, rationale="invalid")))
        with self.assertRaises(ValueError):
            parse_decision(wire(dict(commandType="mode_select", difficulty="expert", rationale="wrong action")))

    def test_reward_abandon_requires_open_confirmation_and_exact_advertisement(self):
        from bridge_control.mcp_protocol import candidates
        guard = RunConditions()
        abandon = {"mode": "abandon_remaining"}
        close = action("reward_close", abandon)
        back = action("world_cancel_ui")
        detail = dict(itemCount=1, cancelConfirmOpen=True)
        frame = world(2, "reward", actions=[back, close], rewardDetail=detail)
        view = compact_view(frame)
        table, _ = candidates(view, guard)
        self.assertCountEqual([(cmd, p) for cmd, p, _ in table.values()],
                              [("world_cancel_ui", {}), ("reward_close", abandon)])
        self.assertIsNone(guard.guard("reward_close", abandon, view))
        self.assertEqual(guard.guard("reward_close", {}, view), "ACTION_NOT_ADVERTISED")
        for bad in (dict(frame, sceneMode="camp"), dict(frame, rewardDetail=None),
                    dict(frame, rewardDetail=dict(detail, cancelConfirmOpen=False)),
                    dict(frame, rewardDetail=dict(detail, confirmOnly=True)),
                    dict(frame, rewardDetail=dict(detail, itemCount=0)),
                    dict(frame, availableWorldActions=[back]),
                    dict(frame, availableWorldActions=[dict(close, enabled=False)]),
                    dict(frame, availableWorldActions=[dict(close, blockedReason="blocked")])):
            with self.subTest(frame=bad):
                self.assertIsNotNone(guard.guard("reward_close", abandon, compact_view(bad)))
        for cmd, payload in (("equip_reconcile_verify", {"mode": "verify_and_clear"}),
                             ("camp_open", abandon), ("reward_close", dict(abandon, itemIndex=0)),
                             ("reward_close", dict(abandon, operatorReason="x")),
                             ("reward_close", {"mode": "verify_and_clear"})):
            forged = compact_view(dict(frame, availableWorldActions=[action(cmd, payload)]))
            self.assertEqual(guard.guard(cmd, payload, forged), "OPERATOR_ACTION_FORBIDDEN")
            self.assertFalse(candidates(forged, guard)[1])

    def test_blocks_admin_unadvertised_disabled_and_wrong_bindings(self):
        modal = {"modalSessionId": "menu", "modalRevision": 2, "modalOptionId": "choice"}
        frame = world(1, "camp", actions=[
            action("equip_reconcile_verify"), action("camp_open", enabled=False),
            action("camp_heal"), action("world_select_skill", modal),
            action("mode_select", {"mode": "verify_and_clear"}),
        ])
        self.client.world_snapshot.return_value = frame
        cases = [
            ("equip_reconcile_verify", {}, "OPERATOR_ACTION_FORBIDDEN"),
            ("camp_heal", {"operatorReason": "verify"}, "OPERATOR_ACTION_FORBIDDEN"),
            ("mode_select", {"mode": "verify_and_clear"}, "OPERATOR_ACTION_FORBIDDEN"),
            ("admin_action", {}, "ACTION_NOT_ADVERTISED"),
            ("camp_leave", {}, "ACTION_NOT_ADVERTISED"),
            ("camp_open", {}, "ACTION_NOT_ADVERTISED"),
            ("world_select_skill", dict(modal, modalRevision=1), "ACTION_NOT_ADVERTISED"),
            ("world_select_skill", dict(modal, modalRevision=True), "ACTION_NOT_ADVERTISED"),
        ]
        for name, payload, code in cases:
            with self.subTest(command=name, payload=payload), tempfile.TemporaryDirectory(dir=self.root) as root:
                report = run_episode(lambda *_: {"command_type": name, "payload": payload},
                                     self.client, self.config, root, rejection_limit=1)
                _, steps = read_episode(Path(root) / "episode.jsonl")
                self.assertEqual(report["termination_code"], code)
                self.assertEqual(steps[0].outcome_status, "BLOCKED")
                self.assertNotIn("/action", steps[0].calls)
        self.client.submit_world_action.assert_not_called()

    def test_battle_card_target_must_be_advertised_for_that_card(self):
        self.client.world_snapshot.return_value = world(1, "battle")
        self.client.decision_snapshot.return_value = battle(10)
        for payload in ({"cardInstanceId": 7}, {"cardInstanceId": 7, "targetActorId": "wrong"},
                        {"cardInstanceId": 8, "targetActorId": "\u654c\u4eba"}):
            with self.subTest(payload=payload), tempfile.TemporaryDirectory(dir=self.root) as root:
                report = run_episode(lambda *_: {"command_type": "play_card", "payload": payload},
                                     self.client, self.config, root, max_steps=1)
                self.assertEqual(report["termination_code"], "ACTION_NOT_ADVERTISED")
        self.client.submit_action.assert_not_called()

    @patch("playagent_eval.sleep")
    def test_move_into_battle_and_claim_reward_after_victory(self, pause):
        move = action("overworld_move_tile", {"x": 5, "y": 8})
        start = world(1, "overworld", "Stage1_1", actions=[move])
        locked = world(2, "overworld", overworld={"movementLocked": True})
        loading = world(3, "loading", decisionReadiness="LOADING")
        combat = battle(4)
        combat["availableActions"]["canEndTurn"] = True
        ending = dict(battle(5), actionReadiness={"ready": False, "reason": "BATTLE_ENDED"})
        reward = world(6, "reward", activeReward=[], actions=[action("reward_claim_all")],
                       overworld={"movementLocked": True})
        self.client.health.side_effect = [
            {"inBattle": False}, {"inBattle": False}, {"inBattle": False}, {"inBattle": True},
            {"inBattle": True}, {"inBattle": False},
        ]
        self.client.world_snapshot.side_effect = [start, locked, loading, reward]
        self.client.decision_snapshot.side_effect = [combat, ending]
        self.client.submit_world_action.side_effect = [
            (200, {"status": "SUCCEEDED", "verification": {"evidenceType": "LOCOMOTION_TILE_REACHED"}}),
            (200, {"status": "SUCCEEDED"}),
        ]
        self.client.submit_action.return_value = (200, {"status": "SUCCEEDED"})
        policy = Mock(side_effect=[
            {"command_type": move["commandType"], "payload": move["payload"]},
            {"command_type": "end_turn"},
            {"command_type": "reward_claim_all"},
        ])
        report = run_episode(policy, self.client, self.config, self.root, max_steps=3)
        self.assertEqual(report["action_rates"]["success"], 1)
        self.assertEqual(report["fair_play_violations"], [])
        self.assertEqual(pause.call_count, 3)
        self.assertEqual([x.args[0]["kind"] for x in policy.call_args_list], ["world", "battle", "world"])
        self.assertEqual([x.args[0]["receipt"]["expectedSequence"] for x in policy.call_args_list], [1, 4, 6])
        _, steps = read_episode(self.root / "episode.jsonl")
        self.assertEqual([s.calls for s in steps], [
            ["/world-snapshot", "/action"],
            ["/world-snapshot", "/world-snapshot", "/decision-snapshot", "/action"],
            ["/decision-snapshot", "/world-snapshot", "/action"],
        ])
        self.assertEqual(self.client.submit_action.call_args.kwargs["expected_battle_id"], "battle-1")
        self.assertEqual(self.client.submit_world_action.call_args.kwargs["command_type"], "reward_claim_all")
        raw = [json.loads(line) for line in (self.root / "raw_frames.jsonl").read_bytes().splitlines()]
        self.assertEqual(raw, [start, combat, reward])

    def test_r2_actions_through_real_client_and_governance_gate(self):
        def succeeded(body):
            return {"commandId": body["commandId"], "commandType": body["commandType"],
                    "status": "SUCCEEDED", "ok": True}

        cases = (("bloody_mist_apply", "bloody_mist", True),
                 ("bloody_mist_continue", "bloody_mist", False),
                 ("camp_red_wilderness_open", "overworld", True),
                 ("camp_vending_open", "overworld", False),
                 ("camp_blood_mist", "camp", True))
        for name, mode, requires_approval in cases:
            with self.subTest(name=name):
                replies = [(200, {"inBattle": False}), (200, world(1, mode, actions=[action(name)])), (200, succeeded)]
                with mock_http(replies) as (url, received):
                    client = GameBridgeClient(base_url=url)
                    report = run_episode(lambda *_: {"command_type": name}, client, self.config,
                                         self.root / name, max_steps=1)
                    paths = [req[0] for req in received]
                    if requires_approval:
                        self.assertEqual(paths, ["/health", "/world-snapshot"])
                        self.assertEqual(report["termination"], Termination.APPROVAL_REQUIRED)
                        self.assertEqual(report["termination_code"], "APPROVAL_REQUIRED")
                        self.assertTrue(report["approval_id"])
                        self.assertEqual(report["approval_id"], client.governance.pending_approval_id)
                    else:
                        self.assertEqual(paths, ["/health", "/world-snapshot", "/action"])
                        self.assertEqual(json.loads(received[2][2])["commandType"], name)
                        self.assertEqual(report["termination"], Termination.BUDGET_OR_STEP_LIMIT)
                        self.assertEqual(report["action_rates"]["success"], 1)

    def test_camp_count_counts_entries_not_frames_or_loading(self):
        frames = [world(1, "overworld", "Stage_Camp"), world(2, "camp", "Stage_Camp", camp={}),
                  world(3, "field_loading"), world(4, "camp", "Stage_Camp", camp={}),
                  world(5, "overworld", "Stage1_2"), world(6, "overworld", "Stage_Camp")]
        for frame in frames:
            frame["availableWorldActions"] = [action("camp_open")]
        self.client.world_snapshot.side_effect = frames
        self.client.submit_world_action.return_value = 200, {"status": "SUCCEEDED"}
        with patch("playagent_eval.sleep") as pause:
            report = run_episode(lambda *_: {"command_type": "camp_open"}, self.client, self.config,
                                 self.root, stop_at_camp_count=2)
        self.assertEqual(report["total_steps"], 5)
        self.assertEqual(report["committed_actions"], 4)
        self.assertEqual(report["termination"], "COMPLETED")
        pause.assert_called_once_with(0.4)

    def test_defeat_unknown_rejection_and_max_steps(self):
        cases = [
            ("world_defeat", world(0, "run_result", runResult={"outcome": "game_over"}), None, "GAME_DEFEAT", 0),
            ("unknown", world(0, "overworld", actions=[action("camp_open")]), (504, {"status": "OUTCOME_UNKNOWN"}), "BRIDGE_OUTCOME_UNKNOWN", 1),
            ("rejected", world(0, "overworld", actions=[action("camp_open")]), (409, {"status": "REJECTED", "errorCode": "INVALID_OPTION_INDEX"}),
             "AGENT_POLICY_MISTAKE", 3),
            ("budget", world(0, "overworld", actions=[action("camp_open")]), (200, {"status": "SUCCEEDED"}), "BUDGET_OR_STEP_LIMIT", 4),
        ]
        for name, frame, result, category, submissions in cases:
            with self.subTest(name=name):
                self.client.reset_mock()
                self.client.world_snapshot.return_value = frame
                self.client.submit_world_action.return_value = result
                report = run_episode(lambda *_: {"command_type": "camp_open"}, self.client, self.config,
                                     self.root / name, max_steps=4)
                self.assertEqual(report["termination"], category)
                self.assertEqual(self.client.submit_world_action.call_count, submissions)
                if name == "rejected":
                    self.assertEqual(report["stop_reason"], "REPEATED_REJECTION")

    def test_boundary_violation_stops_before_policy_raw_log_or_submit(self):
        self.client.world_snapshot.return_value = world(1, "battle", internalSeed="secret")
        policy = Mock()
        report = run_episode(policy, self.client, self.config, self.root)
        self.assertEqual(report["termination"], "BRIDGE_MISSING_INFO")
        self.assertEqual(report["fair_play_violations"], ["internal_field:internalSeed"])
        policy.assert_not_called()
        self.client.decision_snapshot.assert_not_called()
        self.assertEqual((self.root / "raw_frames.jsonl").read_bytes(), b"")

    def test_battle_route_obeys_query_limit(self):
        self.client.world_snapshot.return_value = world(1, "battle", "Stage1_1")
        policy = Mock()
        report = run_episode(policy, self.client, self.config, self.root, max_queries=1)
        self.assertEqual(report["termination"], "BUDGET_OR_STEP_LIMIT")
        self.assertEqual(replay_benchmark(self.root)["frames_verified"], 1)
        policy.assert_not_called()
        self.client.decision_snapshot.assert_not_called()

    def test_runner_can_use_existing_delta_observation_cache(self):
        self.client.world_snapshot.side_effect = [
            world(1, "overworld", "Stage1_1", actions=[action("camp_open")]), world(2, "overworld", "Stage1_2"),
        ]
        self.client.submit_world_action.return_value = 200, {"status": "SUCCEEDED"}
        config = EpisodeConfig("delta-run", "delta", "cold_start_blind", "mock", "72f0eec", "mock")
        report = run_episode(lambda *_: {"command_type": "camp_open"}, self.client, config, self.root,
                             stop_at_stage="Stage1_2")
        self.assertEqual(report["termination"], "COMPLETED")
        self.assertEqual(report["delta_hit_rate"], 0.5)
        self.assertEqual(replay_benchmark(self.root)["full_frame_fallbacks"], 1)

    def test_normalization_rejects_ambiguous_save_and_transport_metadata(self):
        action = parse_decision(command("play_card", {"cardInstanceId": 7, "expectedStateHash": "old"},
                                        target_actor_id="队友", protocolVersion=88))
        self.assertEqual(action["payload"], {"cardInstanceId": 7, "targetActorId": "队友"})
        for data in (
                command("save_slot_select", {"slotIndex": 0}, slotName="Save3"),
                command("save_slot_select", {"slotIndex": True}),
                '{"commandType":"save_slot_select","rationale":"x","payload":{"slotIndex":0,"slotIndex":2}}'):
            with self.subTest(data=data), self.assertRaises(ValueError):
                parse_decision(data)
        self.assertEqual((slot_index("Save3"), slot_index("2")), (2, 2))
        self.assertEqual(RunConditions().guard("save_slot_select", {"slotIndex": 2}, compact_view(world(1, "save_select"))),
                         "SAVE_SLOT_NOT_ALLOWED")

    def test_real_bridge_wire_protocol_receipt_and_chinese_roundtrip(self):
        def rejected(body):
            return {"commandId": body["commandId"], "commandType": body["commandType"],
                    "status": "REJECTED", "ok": False, "errorCode": "INVALID_OPTION_INDEX"}

        with mock_http([(200, {"inBattle": False}), (400, rejected)]) as (url, received):
            client = GameBridgeClient(base_url=url)
            binding = {"modalSessionId": "\u4e2d\u6587\u5b58\u6863"}
            client.world_snapshot = lambda: world(1, "gift_item", giftItemWindow=dict(binding, canConfirm=True),
                                                  actions=[action("gift_item_confirm", binding)])
            decision = parse_decision(command("gift_item_confirm", binding, expectedSequence=999))
            run_episode(lambda *_: decision, client, self.config, self.root, max_steps=1)
        self.assertEqual(received[1][0], "/action")
        body = received[1][2]
        self.assertIn("\u4e2d\u6587\u5b58\u6863".encode("utf-8"), body)
        payload = json.loads(body)
        self.assertEqual((payload["protocolVersion"], payload["expectedSequence"], payload["expectedStateHash"]),
                         (1, 1, "world-1"))
        self.assertEqual(payload["payload"], binding)

    def test_cli_query_budget_defaults_to_40_and_accepts_override(self):
        argv = ["--backend", "openai-api", "--model", "test", "--output-dir", str(self.root)]
        report = {"termination": "COMPLETED", "fair_play_violations": []}
        with patch.dict(os.environ, {"OPENAI_API_KEY": "test"}), patch("builtins.print"), \
                patch("playagent_runner.run_episode", return_value=report) as run:
            self.assertEqual(main(argv), 0)
            self.assertEqual(run.call_args.kwargs["max_queries"], 40)
            self.assertEqual(main(argv + ["--max-queries", "7"]), 0)
            self.assertEqual(run.call_args.kwargs["max_queries"], 7)

    def test_cli_exit_codes_for_every_episode_termination(self):
        controlled = {Termination.BUDGET_OR_STEP_LIMIT, Termination.APPROVAL_REQUIRED,
                      Termination.AGENT_POLICY_MISTAKE}
        cases = [(termination, [], 0 if termination == Termination.COMPLETED else
                  2 if termination in controlled else 1) for termination in Termination]
        cases.append((Termination.AGENT_POLICY_MISTAKE, ["CODEX_BOUNDARY_TOOL_USE"], 1))
        argv = ["--backend", "openai-api", "--model", "test", "--output-dir", str(self.root)]
        with patch.dict(os.environ, {"OPENAI_API_KEY": "test"}), patch("builtins.print"):
            for termination, violations, expected in cases:
                with self.subTest(termination=termination, violations=violations):
                    report = {"termination": termination, "fair_play_violations": violations}
                    with patch("playagent_runner.run_episode", return_value=report):
                        self.assertEqual(main(argv), expected)

    def test_cli_reports_runtime_oserror_to_stderr_with_exit_code_one(self):
        output_file = self.root / "occupied"
        output_file.touch()
        argv = ["--backend", "openai-api", "--model", "test", "--output-dir", str(output_file)]
        with patch.dict(os.environ, {"OPENAI_API_KEY": "test"}), patch("sys.stderr", new_callable=io.StringIO) as stderr:
            self.assertEqual(main(argv), 1)
        self.assertIn(repr(str(output_file)), stderr.getvalue())
        self.assertNotIn("usage:", stderr.getvalue())

    def test_cli_reconfigures_windows_console_output_to_utf8(self):
        capture = io.BytesIO()
        stdout = io.TextIOWrapper(capture, encoding="gbk")
        self.addCleanup(stdout.detach)
        with patch("sys.stdout", stdout), patch("playagent_runner.run_episode",
                                                return_value={"termination": "COMPLETED", "fair_play_violations": [], "name": "存档🌟"}):
            with patch.dict(os.environ, {"OPENAI_API_KEY": "test"}):
                code = main(["--backend", "openai-api", "--model", "m", "--output-dir", str(self.root)])
        stdout.flush()
        self.assertEqual(code, 0)
        self.assertEqual(stdout.encoding, "utf-8")
        self.assertEqual(json.loads(capture.getvalue().decode("utf-8"))["name"], "存档🌟")


if __name__ == "__main__":
    unittest.main()
