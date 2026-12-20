"""Run a cold-start PlayAgent episode through the public GameBridge endpoints."""

import argparse
from contextlib import ExitStack
from pathlib import Path
import re
import subprocess
import sys
from uuid import uuid4

from bridge_client import DEFAULT_BASE_URL, GameBridgeClient
from governance import AUTO_ACTION_TYPES, CONFIRM_ACTION_TYPES
from playagent_eval import DEFAULT_MAX_QUERIES, PlayAgentSession, live_stage_context
from playagent_telemetry import EpisodeConfig, Termination, wire, write_report
from playagent_policy import (
    SYSTEM_PROMPT, REPAIR_PROMPT, CODEX_DISABLED_FEATURES, PAYLOAD_FIELDS, PAYLOAD_KEYS,
    ENVELOPE_KEYS, slot_index, normalize_payload, unique_object, parse_decision,
    ProviderFailure, provider_usage, DecisionPolicy, NoRedirect, OpenAIAPIPolicy,
    CodexCliPolicy,
)


def action_payloads(view, command):
    actions = view.get("actions") or {}
    if view["kind"] == "world":
        for action in actions.get("world") or []:
            if (isinstance(action, dict) and action.get("commandType") == command and action.get("enabled") is True
                    and not action.get("blockedReason") and isinstance(action.get("payload"), dict)):
                yield action["payload"]
        moves = actions.get("moves") or {}
        if moves.get("commandType") == command and moves.get("enabled") is True:
            for row in moves["coordinates"]:
                yield dict(zip(moves["payloadColumns"], row))
        return

    # Modal actions have their own readiness even when the ordinary battle input is locked.
    for action in [*(actions.get("modalActions") or []), actions.get("modalCancel") or {}]:
        if action.get("commandType") == command and isinstance(action.get("payload"), dict):
            yield action["payload"]
    if actions.get("ready") is not True:
        return
    if (actions.get(command) or {}).get("commandType") == command:
        yield actions[command]["payload"]
    for group in ("cards", "swaps", "fixedAbilities", "battleItems"):
        table = actions.get(group) or {}
        if table.get("commandType") != command:
            continue
        for row in table["rows"]:
            if row is None:
                continue
            entry = dict(zip(table["columns"], row))
            if entry.get("blockedReason"):
                continue
            if group == "swaps":
                if entry.get("enabled") is not True:
                    continue
            elif (entry.get("valid") is not True or entry.get("feasible") is not True
                    or group != "battleItems" and entry.get("supported") is not True):
                continue
            binding = {key: entry[key] for key in table["payloadColumns"]}
            if any(value is None for value in binding.values()):
                continue
            if group == "cards" and entry.get("targetMode") == "single_hand_card":
                for target in entry.get("candidateCardInstanceIds") or []:
                    if type(target) is int and target > 0 and target != binding["cardInstanceId"]:
                        yield dict(binding, targetCardInstanceId=target)
            elif group == "battleItems" and entry.get("targetMode") == "single_hand_card":
                for target in entry.get("candidateCardInstanceIds") or []:
                    yield dict(binding, cardInstanceId=target)
            elif entry.get("targetMode") == "single_char":
                targets = entry.get("candidateTargetActorIds" if group == "battleItems" else "validTargetIds")
                for target in targets or []:
                    yield dict(binding, targetActorId=target)
            elif entry.get("requiresTarget") is not True:
                yield binding


class RunConditions:
    STARTUP_SCENES = {"title", "keep_playing", "save_select", "intro"}
    TRANSITION_SCENES = {"field_loading", "battle_ending", "ending_credits"}

    def __init__(self, stage=None, allowed_save_slot=None, camp_target=None):
        self.allowed_save_slot = allowed_save_slot
        self.bound_session = None
        self.slot_verified = False
        self.stage = stage
        if stage and stage.startswith("camp_count="):
            count = stage.removeprefix("camp_count=")
            if camp_target is not None or not re.fullmatch(r"[1-9][0-9]*", count):
                raise ValueError("invalid or duplicate camp count")
            camp_target = int(count)
            self.stage = None
        if camp_target is not None and (type(camp_target) is not int or camp_target < 1):
            raise ValueError("camp count must be a positive integer")
        self.camp_target = camp_target
        self.in_camp = False
        self.camps = 0

    def matches_slot(self, slot):
        return (self.allowed_save_slot is not None and isinstance(slot, dict)
                and type(slot.get("index")) is int and slot["index"] == self.allowed_save_slot
                and slot.get("slotName") == f"Save{self.allowed_save_slot + 1}")

    def guard(self, command, payload, view):
        scene = (view.get("world") or {}).get("sceneMode")
        if command == "equip_reconcile_verify" or "operatorReason" in payload:
            return "OPERATOR_ACTION_FORBIDDEN"
        if "mode" in payload:
            reward = (view.get("modal") or {}).get("rewardDetail") or {}
            # The exact enabled payload must also match the advertisement below.
            abandon = (command == "reward_close" and payload == {"mode": "abandon_remaining"}
                       and view["kind"] == "world" and scene == "reward"
                       and reward.get("cancelConfirmOpen") is True and reward.get("confirmOnly") is not True
                       and type(reward.get("itemCount")) is int and reward["itemCount"] > 0)
            if not abandon and (command != "mode_select" or payload["mode"] not in ("normal", "hope")):
                return "OPERATOR_ACTION_FORBIDDEN"
        if command == "save_slot_select":
            panel = (view.get("modal") or {}).get("saveSelect") or {}
            slots = panel.get("slots") or []
            if (scene != "save_select" or type(payload.get("slotIndex")) is not int
                    or payload["slotIndex"] != self.allowed_save_slot
                    or not any(self.matches_slot(slot) for slot in slots)):
                return "SAVE_SLOT_NOT_ALLOWED"
        if scene == "save_select" and command == "ui_click_button":
            return "SAVE_SLOT_NOT_ALLOWED"
        if (self.allowed_save_slot is not None and not self.slot_verified
                and command not in {"title_open_saves", "save_slot_select"}
                and (scene, command) not in {("keep_playing", "keep_playing_cancel"),
                                             ("intro", "intro_continue")}):
            return "SAVE_SLOT_UNVERIFIED"
        if (command not in AUTO_ACTION_TYPES | CONFIRM_ACTION_TYPES
                or not any(wire(candidate) == wire(payload) for candidate in action_payloads(view, command))):
            return "ACTION_NOT_ADVERTISED"
        return None

    def observe(self, step, raw, world):
        if world is None:
            return None
        scene = world.get("sceneMode")
        if scene in self.TRANSITION_SCENES or world.get("unitySceneName") == "Load":
            self.slot_verified = False
            step.milestone = None
            return None
        if self.allowed_save_slot is not None:
            session = world.get("sessionId")
            observed_session = (raw.get("state") or raw).get("sessionId")
            self.slot_verified = (isinstance(session, str) and bool(session) and session == observed_session
                                  and self.bound_session in (None, session)
                                  and self.matches_slot(world.get("activeSaveSlot")))
            if self.slot_verified:
                self.bound_session = session
            else:
                step.milestone = None
                if scene not in self.STARTUP_SCENES:
                    return Termination.AGENT_POLICY_MISTAKE, "SAVE_SLOT_UNVERIFIED"
                return None
        if scene == "run_result":
            outcome = (world.get("runResult") or {}).get("outcome")
            if outcome == "game_over":
                return Termination.GAME_DEFEAT, "GAME_OVER"
            if outcome == "victory":
                return Termination.COMPLETED, "GAME_VICTORY"
        stage, in_camp = live_stage_context(world)
        if stage or in_camp:
            if in_camp and not self.in_camp:
                self.camps += 1
            self.in_camp = in_camp
            if ((self.stage and self.stage == stage)
                    or (self.camp_target is not None and self.camps >= self.camp_target)):
                return Termination.COMPLETED, "STOP_AT_STAGE"
        return None


def run_episode(policy, client, config, output_dir, *, max_steps=100, max_queries=DEFAULT_MAX_QUERIES,
                stop_at_stage=None, stop_at_camp_count=None, allowed_save_slot=None, rejection_limit=3,
                settle_timeout_sec=10.0, settle_poll_sec=0.4):
    allowed_index = None if allowed_save_slot is None else slot_index(allowed_save_slot)
    conditions = RunConditions(stop_at_stage, allowed_index, stop_at_camp_count)
    directory = Path(output_dir)
    directory.mkdir(parents=True, exist_ok=True)
    def on_frame(step, raw, world):
        raw_log.write(wire(raw) + "\n")
        raw_log.flush()
        if not step.stall_category:
            return conditions.observe(step, raw, world)
        return None

    if any((directory / name).exists() for name in ("episode.jsonl", "raw_frames.jsonl", "report.json", "report.md")):
        raise FileExistsError("输出目录已包含运行产物")
    session = PlayAgentSession(config, directory / "episode.jsonl", client, auto_scene=True,
                               on_frame=on_frame, action_guard=conditions.guard,
                               world_context_in_battle=allowed_index is not None,
                               settle_timeout_sec=settle_timeout_sec, settle_poll_sec=settle_poll_sec)
    with (directory / "raw_frames.jsonl").open("x", encoding="utf-8", newline="\n") as raw_log:
        report = session.run(policy, max_steps=max_steps, max_queries=max_queries, rejection_limit=rejection_limit,
                             history_limit=policy.max_history_turns if isinstance(policy, DecisionPolicy) else None)
    write_report(directory, "report", report)
    return report


def exit_code(report):
    """0 completed, 2 controlled stop, 1 error, defeat or boundary violation."""
    if report["fair_play_violations"]:
        return 1
    termination = report["termination"]
    if termination == Termination.COMPLETED:
        return 0
    if termination in (Termination.APPROVAL_REQUIRED, Termination.BUDGET_OR_STEP_LIMIT,
                       Termination.AGENT_POLICY_MISTAKE):
        return 2
    return 1


def main(argv=None):
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--backend", choices=("openai-api", "codex-cli"), required=True)
    parser.add_argument("--model")
    parser.add_argument("--api-style", choices=("chat", "responses"), default="chat")
    parser.add_argument("--base-url", help="OpenAI-compatible API root (includes /v1)")
    parser.add_argument("--reasoning-effort")
    parser.add_argument("--timeout", type=float, default=90, help="policy request timeout in seconds")
    parser.add_argument("--max-history-turns", type=int, default=4)
    parser.add_argument("--observation-mode", choices=("delta", "compact", "raw"), default="delta")
    parser.add_argument("--settle-timeout-sec", type=float, default=10.0)
    parser.add_argument("--settle-poll-sec", type=float, default=0.4)
    parser.add_argument("--codex-path")
    parser.add_argument("--codex-resume", action="store_true", help="resume only the thread started by this episode")
    parser.add_argument("--bridge-url", default=DEFAULT_BASE_URL)
    parser.add_argument("--bridge-version", default="unknown")
    parser.add_argument("--seed-checkpoint", default="unspecified")
    parser.add_argument("--output-dir", type=Path, required=True)
    parser.add_argument("--allowed-save-slot", help="SaveN or a zero-based slot index")
    parser.add_argument("--max-steps", type=int, default=100)
    parser.add_argument("--max-queries", type=int, default=DEFAULT_MAX_QUERIES)
    parser.add_argument("--rejection-limit", type=int, default=3)
    parser.add_argument("--stop-at-stage", help="stage key or camp_count=N")
    parser.add_argument("--stop-at-camp-count", type=int, help="stop after entering this many camps")
    args = parser.parse_args(argv)
    try:
        if min(args.max_steps, args.max_queries, args.rejection_limit) < 1:
            raise ValueError("步数、查询数和拒绝次数限制必须为正整数")
        allowed = slot_index(args.allowed_save_slot) if args.allowed_save_slot is not None else None
        options = dict(model=args.model, reasoning_effort=args.reasoning_effort, timeout=args.timeout,
                       max_history_turns=args.max_history_turns, allowed_save_slot=allowed)
        with ExitStack() as resources:
            if args.backend == "openai-api":
                policy = OpenAIAPIPolicy(base_url=args.base_url, api_style=args.api_style, **options)
            else:
                policy = resources.enter_context(CodexCliPolicy(
                    codex_path=args.codex_path, resume=args.codex_resume, **options))
            config = EpisodeConfig(uuid4().hex, args.observation_mode, "cold_start_blind",
                                   args.model or "codex-cli-default", args.bridge_version, args.seed_checkpoint,
                                   policy_backend=args.backend)
            report = run_episode(policy, GameBridgeClient(base_url=args.bridge_url), config, args.output_dir,
                                 max_steps=args.max_steps, max_queries=args.max_queries,
                                 stop_at_stage=args.stop_at_stage, stop_at_camp_count=args.stop_at_camp_count,
                                 allowed_save_slot=allowed,
                                 rejection_limit=args.rejection_limit,
                                 settle_timeout_sec=args.settle_timeout_sec, settle_poll_sec=args.settle_poll_sec)
    except ValueError as exc:
        parser.error(str(exc))
    except OSError as exc:
        print(str(exc), file=sys.stderr)
        return 1
    print(wire(report))
    return exit_code(report)


if __name__ == "__main__":
    sys.exit(main())
