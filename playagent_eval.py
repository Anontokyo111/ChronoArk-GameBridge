"""PlayAgent offline CLI and injectable policy loop."""
import argparse
import base64
from copy import deepcopy
from datetime import datetime, timezone
import json
import math
import re
from hashlib import sha256
from pathlib import Path
from time import monotonic, sleep
from uuid import uuid4

from agent_observation import ObservationCache, delta_scope
from bridge_client import GameBridgeClient, bind_visible_tooltip, compact_decision_view, inspect_bound_tooltip
from governance import SAFE_STOP_ERROR_CODES
from playagent_policy import TOOLTIP_SCOPES
from playagent_recovery import COMMAND as RECOVERY_COMMAND, RecoveryPlan, Replan
from playagent_telemetry import (
    DecisionStepRecord, EpisodeRecorder, Termination, action_class, audit_boundary,
    read_episode, summarize_episode as summarize_telemetry, wire, write_report,
)


DEFAULT_MAX_QUERIES = 40


def summarize_episode(config, steps):
    report = summarize_telemetry(config, steps)
    samples = [sample for step in steps for sample in (step.policy_usage or [vars(step)])]
    for field in ("provider_input_tokens", "provider_cached_tokens", "provider_output_tokens"):
        counts = [sample[field] for sample in samples if sample.get(field) is not None]
        report[field] = sum(counts) if counts else None
    return report


def frames(source):
    source = Path(source)
    if source.is_dir() and (source / "raw_frames.jsonl").is_file():
        source = source / "raw_frames.jsonl"
    paths = sorted(p for p in source.iterdir() if p.suffix in {".json", ".jsonl"}) if source.is_dir() else [source]
    for path in paths:
        with path.open(encoding="utf-8-sig") as stream:
            if path.suffix == ".jsonl":
                for line in stream:
                    if line.strip():
                        yield json.loads(line)
            else:
                yield json.load(stream)


def offline_tokenizer(ranks_path):
    """Optional local cl100k_base vocabulary. Never invoke a network-backed loader."""
    if ranks_path is None:
        return None
    try:
        import tiktoken
    except ImportError:
        return None
    data = ranks_path.read_bytes()
    if sha256(data).hexdigest() != "223921b76ee99bde995b7ff738513eef100fb51d18c93597a113bcffe865b2a7":
        raise ValueError("unexpected cl100k_base vocabulary")
    ranks = {base64.b64decode(token): int(rank) for token, rank in
             (line.split() for line in data.splitlines())}
    pattern = r"'(?i:[sdmt]|ll|ve|re)|[^\r\n\p{L}\p{N}]?+\p{L}++|\p{N}{1,3}+| ?[^\s\p{L}\p{N}]++[\r\n]*+|\s++$|\s*[\r\n]|\s+(?!\S)|\s"
    return tiktoken.Encoding(name="cl100k_base", pat_str=pattern, mergeable_ranks=ranks, special_tokens={})


def replay_benchmark(source, tokenizer=None):
    cache = ObservationCache()
    totals = {mode: {"bytes": 0, "chars": 0, "tokens": 0 if tokenizer else None}
              for mode in ("raw", "compact", "delta")}
    previous = revision = scope = None
    resets = full = count = 0
    for raw in frames(source):
        view = compact_decision_view(raw)
        current = delta_scope(view)
        envelope = cache.observe(view, current, revision)
        resets += scope is not None and scope != current
        if "view" in envelope:
            previous = deepcopy(envelope["view"])
            full += 1
        else:
            if previous is None or envelope["base"] != revision or current != scope:
                raise ValueError(f"invalid delta base at frame {count + 1}")
            for key in envelope["removed"]:
                del previous[key]
            previous.update(deepcopy(envelope["changed"]))
        if wire(previous) != wire(view):
            raise ValueError(f"reconstruction mismatch at frame {count + 1}")
        revision, scope = envelope["revision"], current
        count += 1
        for mode, value in (("raw", raw), ("compact", view), ("delta", envelope)):
            data = wire(value)
            totals[mode]["bytes"] += len(data.encode())
            totals[mode]["chars"] += len(data)
            if tokenizer:
                totals[mode]["tokens"] += len(tokenizer.encode_ordinary(data))
    if not count:
        raise ValueError("no frames")
    for stats in totals.values():
        for unit in ("bytes", "chars", "tokens"):
            base = totals["raw"][unit]
            stats[unit + "_saved_vs_raw"] = base - stats[unit] if base is not None else None
    return dict(frames_verified=count, full_frame_fallbacks=full, scope_resets=resets,
                delta_hit_rate=(count - full) / count, modes=totals,
                tokenEstimator=tokenizer.name if tokenizer else "none (UTF-8 bytes and Unicode characters)",
                provider_input_tokens=None, provider_cached_tokens=None)


class PolicyError(ValueError):
    pass


def add_usage(step, usage, first):
    if not isinstance(usage, dict):
        raise PolicyError("invalid usage")
    sample = {}
    for name in ("provider_input_tokens", "provider_cached_tokens", "provider_output_tokens", "latency_ms"):
        value = usage.get(name)
        if value is not None and (type(value) not in ((int, float) if name == "latency_ms" else (int,)) or value < 0):
            raise PolicyError("invalid usage")
        if type(value) is float and not math.isfinite(value):
            raise PolicyError("invalid latency")
        previous = getattr(step, name)
        sample[name] = value
        if not first:
            value = previous + value if previous is not None and value is not None else None
        setattr(step, name, value)
    step.policy_usage.append(sample)


def live_stage_context(raw):
    if (raw.get("decisionReadiness", "READY") != "READY" or raw.get("unitySceneName") == "Load"
            or raw.get("nonCombatActionsSupported") is False):
        return None, False
    overworld = raw.get("overworld") or {}
    scene = raw.get("sceneMode")
    camp_ui = scene == "camp" and isinstance(raw.get("camp"), dict)
    if camp_ui or (scene == "overworld" and overworld.get("mapReady") is True
                   and not overworld.get("movementLocked")):
        stage = overworld.get("stageKey")
        return stage, camp_ui or overworld.get("isCamp") is True or stage == "Stage_Camp"
    return None, False


class PlayAgentSession:
    def __init__(self, config, log_path, client=None, *, auto_scene=False, on_frame=None, action_guard=None,
                 world_context_in_battle=False, settle_timeout_sec=0.0, settle_poll_sec=0.4):
        if (not math.isfinite(settle_timeout_sec) or settle_timeout_sec < 0
                or not math.isfinite(settle_poll_sec) or settle_poll_sec <= 0):
            raise ValueError("invalid transition settle limits")
        self.recorder = EpisodeRecorder(log_path, config)
        self.client = client if client is not None else GameBridgeClient()
        self.cache = ObservationCache()
        self.revision = None
        self.auto_scene = auto_scene
        self.world_context_in_battle = world_context_in_battle
        self.settle_timeout_sec = settle_timeout_sec
        self.settle_poll_sec = settle_poll_sec
        self.on_frame = on_frame
        self.action_guard = action_guard
        self.recovery = None

    @staticmethod
    def _interrupt_recovery(step, history, reason):
        step.outcome_status = "BLOCKED"
        step.outcome_code = str(reason)
        history.append({"command": RECOVERY_COMMAND, "status": "BLOCKED", "code": str(reason),
                        "remainingCancelled": True})

    def _snapshot(self, s, kind):
        endpoint = "/decision-snapshot" if kind == "battle" else "/world-snapshot"
        s.calls.append(endpoint)
        s.queries_before_action += 1
        raw = self.client.decision_snapshot() if kind == "battle" else self.client.world_snapshot()
        compact_battle = kind == "battle" and s.observation_mode != "raw"
        s.violations.extend(audit_boundary(endpoint, raw, compact_battle=compact_battle))
        if s.violations:
            s.stall_category = Termination.BRIDGE_MISSING_INFO
        return raw

    @staticmethod
    def _battle_modal_pending(view):
        modal = view.get("modal") or {}
        return (modal.get("modalType") in {"DialogueUI", "TutorialObject"}
                and modal.get("optionsComplete") is False)

    @staticmethod
    def _ui_stall(raw, view, scene):
        if raw.get("decisionReadiness") == "UNREADABLE_DECISION":
            return Termination.BRIDGE_MISSING_INFO
        gift = (view.get("modal") or {}).get("giftItemWindow")
        gift_window = raw.get("activeUiType") == "GiftItemWindow" or raw.get("sceneMode") == "gift_item"
        gift_playable = isinstance(gift, dict) and gift.get("canConfirm") is True and any(
            isinstance(action, dict) and action.get("commandType") == "gift_item_confirm"
            and action.get("enabled") is True for action in (view.get("actions") or {}).get("world") or []
        )
        if (gift_window and not gift_playable or not gift_window
                and raw.get("nonCombatActionsSupported") is False and raw.get("sceneMode", scene) != "battle"):
            return Termination.BRIDGE_UNSUPPORTED_UI
        if scene == "battle":
            readiness = view.get("readiness") or {}
            reason = readiness.get("reason")
            if reason == "CHAR_STAT_UI_OPEN" or readiness.get("modalType") == "CharstatUI":
                return Termination.BRIDGE_UNSUPPORTED_UI
            if reason == "MODAL_STATE_UNKNOWN":
                return Termination.BRIDGE_MISSING_INFO
            modal = view.get("modal")
            if (modal is not None or readiness.get("modalState") == "OPEN"
                    or readiness.get("selectSkillModalOpen") or reason == "MODAL_SKILL_SELECT_OPEN"):
                if PlayAgentSession._battle_modal_pending(view):
                    return None
                actions = view.get("actions") or {}
                if not actions.get("modalCancel") and not any(
                        isinstance(row, dict) and row.get("commandType") == "select_modal_skill"
                        for row in actions.get("modalActions") or []):
                    return Termination.BRIDGE_MISSING_INFO
        return None

    @staticmethod
    def _transient(raw, view, scene, health):
        if health.get("actionInFlight") is True:
            return True
        if scene == "battle":
            readiness = view.get("readiness") or {}
            return (raw["state"].get("inBattle") is False
                    or PlayAgentSession._battle_modal_pending(view)
                    or (readiness.get("ready") is False and view.get("modal") is None))
        if (raw.get("sceneMode") in {"loading", "field_loading", "battle_ending", "battle"}
                or raw.get("unitySceneName") == "Load"
                or raw.get("decisionReadiness") in {"LOADING", "TRANSITIONING"}):
            return True
        actions = view["actions"]
        return ((raw.get("overworld") or {}).get("movementLocked") is True
                and not view["modal"] and not raw.get("activeUiType")
                and not actions.get("moves")
                and not any(action.get("enabled") is True for action in actions.get("world") or []))

    def _step(self, s, policy_fn, history, max_queries):
        # A queued action belongs to this frame only, even if observation fails.
        plan, self.recovery = self.recovery, None
        deadline = monotonic() + self.settle_timeout_sec
        read_health = getattr(self.client, "health", None)
        while True:
            # Health is a control signal. Only snapshot reads enter the observation audit.
            health = read_health() if callable(read_health) else None
            health = health if isinstance(health, dict) else {}
            in_battle = health.get("inBattle")
            if isinstance(in_battle, bool):
                scene = "battle" if in_battle else "world"
            else:
                scene = "world" if self.auto_scene else s.kind
            s.kind = scene

            world = None
            if scene == "battle" and self.world_context_in_battle:
                world = self._snapshot(s, "world")
                if s.stall_category:
                    return scene
                # Health already routed this to battle. The battle snapshot owns combat dialogue
                # readiness while the world snapshot supplies stage context.
                if world.get("sceneMode") != "dialogue":
                    s.stall_category = self._ui_stall(world, compact_decision_view(world), "world")
                if s.stall_category:
                    return scene
                if s.queries_before_action >= max_queries:
                    s.stall_category = Termination.BUDGET_OR_STEP_LIMIT
                    return scene
            raw = self._snapshot(s, scene)
            if s.stall_category:
                return scene
            view = compact_decision_view(raw)
            s.stall_category = self._ui_stall(raw, view, scene)
            if scene == "world":
                world = raw
                if (not s.stall_category and self.auto_scene and in_battle is None
                        and raw.get("sceneMode") == "battle" and s.queries_before_action < max_queries):
                    scene = s.kind = "battle"
                    raw = self._snapshot(s, scene)
                    if s.stall_category:
                        return scene
                    view = compact_decision_view(raw)
                    s.stall_category = self._ui_stall(raw, view, scene)
            if scene != view["kind"]:
                raise RuntimeError("unexpected snapshot kind")
            s.scene_mode = raw.get("sceneMode", scene)
            if s.stall_category or not self._transient(raw, view, scene, health):
                break
            if plan:
                # Polling past a scene transition could resume a cancelled queue.
                self.revision = None
                self._interrupt_recovery(s, history, "RECOVERY_CONTEXT_UNAVAILABLE")
                break
            remaining = deadline - monotonic()
            if s.queries_before_action < max_queries and remaining > 0:
                sleep(min(remaining, self.settle_poll_sec))
                continue
            s.stall_category = Termination.BUDGET_OR_STEP_LIMIT
            s.outcome_code = ("TRANSITION_QUERY_LIMIT" if s.queries_before_action >= max_queries
                              else "TRANSITION_SETTLE_TIMEOUT")
            break
        s.milestone = live_stage_context(world)[0] if world else None
        if s.stall_category or s.outcome_status == "BLOCKED":
            if self.on_frame:
                terminal = self.on_frame(s, raw, world)
                if not s.stall_category and terminal is not None:
                    s.stall_category, s.outcome_code = terminal
            return scene
        receipt = view["receipt"]
        granted = health.get("requiresPlayerGrant") is True
        human = health.get("humanControl", False) is not False
        slot = health.get("writeSlot")
        active = (world or {}).get("activeSaveSlot")
        if (human or health.get("ok", True) is not True
                or type(health.get("requiresPlayerGrant", False)) is not bool or granted and (
                health.get("ok") is not True or not all(isinstance(value, str) and value.strip()
                    for value in (slot, health.get("sessionId"), health.get("grantId")))
                or not re.fullmatch(r"Save[1-9][0-9]*", slot)
                or health["sessionId"] != receipt.get("sessionId")
                or active is not None and (not isinstance(active, dict) or active.get("slotName") != slot
                    or type(active.get("index")) is not int or active["index"] != int(slot[4:]) - 1)
                or health.get("activeSaveSlot", slot) != slot)):
            self.revision = None
            s.outcome_status = "BLOCKED"
            s.outcome_code = "HUMAN_CONTROL" if human else "PLAYER_GRANT_REQUIRED"
            return scene
        observation = raw if s.observation_mode == "raw" else view
        if s.observation_mode == "delta":
            observation = self.cache.observe(view, delta_scope(view), self.revision)
            self.revision = observation["revision"]
            s.is_delta = "changed" in observation
        s.obs_bytes = len(wire(observation).encode())
        if self.on_frame:
            terminal = self.on_frame(s, raw, world)
            if terminal is not None:
                s.stall_category, s.outcome_code = terminal
                return scene
        decision = None
        if plan:
            try:
                decision = plan.advance(view, health)
            except Replan as reason:
                self.revision = None
                self._interrupt_recovery(s, history, reason)
                return scene
            if decision is None:
                plan = None
            else:
                # The provider never received this frame. Force a full baseline next time.
                self.revision = None
        while decision is None:
            decision = policy_fn(deepcopy(observation), deepcopy(history))
            if not isinstance(decision, dict):
                raise PolicyError("expected policy decision")
            usage = decision.get("usage", {})
            for sample in usage if isinstance(usage, list) else [usage]:
                add_usage(s, sample, not s.policy_usage)
            if "stop" in decision:
                try:
                    s.stall_category = Termination(decision["stop"])
                except ValueError as exc:
                    raise PolicyError("invalid stop category") from exc
                s.stop_reason = decision.get("reason")
                s.outcome_code = decision.get("code")
                if s.outcome_code == "CODEX_BOUNDARY_TOOL_USE":
                    s.violations.append(s.outcome_code)
                return scene
            if "inspect" not in decision:
                break
            if s.queries_before_action >= max_queries:
                s.stall_category = Termination.BUDGET_OR_STEP_LIMIT
                return scene
            target = decision["inspect"]
            decision = None
            if not isinstance(target, dict) or target.get("scope") not in TOOLTIP_SCOPES:
                raise PolicyError("unsupported inspect")
            if target["scope"] in ("hand", "fixed"):
                # Resolve fixed skillKey/name and hand visibility from the full
                # current frame, even if the policy was sent only a delta.
                try:
                    bound_target = bind_visible_tooltip(
                        view, "inspect-" + target["scope"], native=target.get("view") == "native",
                        actor_id=target.get("actorId"), instance_id=target.get("cardInstanceId"))
                except ValueError as exc:
                    raise PolicyError("invalid battle tooltip target") from exc
            else:
                bound_target = {**target, "stateHash": receipt["expectedStateHash"],
                                "sessionId": receipt.get("sessionId"), "battleId": receipt["expectedBattleId"]}
            s.calls.append("/inspect-tooltip")
            s.queries_before_action += 1
            http, tooltip = inspect_bound_tooltip(self.client, bound_target)
            s.violations.extend(audit_boundary("/inspect-tooltip", tooltip))
            if s.violations:
                s.stall_category = Termination.BRIDGE_MISSING_INFO
                return scene
            if http != 200:
                history.append({"inspect": bound_target, "tooltipError": {"http": http, "body": tooltip}})
                continue
            history.append({"inspect": bound_target, "tooltip": tooltip})
        if plan is None:
            try:
                plan = RecoveryPlan.from_decision(decision, view, health)
                if plan:
                    # The model may have spent seconds choosing. Bind against its input,
                    # then check the target on the snapshot actually used for submission.
                    if s.queries_before_action >= max_queries:
                        s.stall_category = Termination.BUDGET_OR_STEP_LIMIT
                        return scene
                    latest = read_health() if callable(read_health) else {}
                    latest = latest if isinstance(latest, dict) else {}
                    raw = self._snapshot(s, "world")
                    if s.stall_category:
                        return scene
                    view = compact_decision_view(raw)
                    receipt = view["receipt"]
                    if self._ui_stall(raw, view, "world") or self._transient(raw, view, "world", latest):
                        raise Replan("RECOVERY_CONTEXT_UNAVAILABLE")
                    decision = plan.advance(view, latest)
            except Replan as reason:
                self._interrupt_recovery(s, history, reason)
                return scene
        next_scene = decision.get("next_kind", scene)
        if next_scene not in ("battle", "world"):
            raise PolicyError("invalid next_kind")
        if decision.get("observe"):
            history.append({"observation": observation})
            return next_scene
        command = decision.get("command_type")
        payload = decision.get("payload", {})
        if not isinstance(command, str) or not command or not isinstance(payload, dict):
            raise PolicyError("invalid command")
        if self.action_guard:
            reason = self.action_guard(command, payload, view)
            if reason:
                s.outcome_status = "BLOCKED"
                s.outcome_code = reason
                history.append({"observation": observation, "command": command, "payload": payload,
                                "status": s.outcome_status, "code": reason})
                return scene
        if receipt["expectedSequence"] is None or not receipt["expectedStateHash"] or (
                scene == "battle" and not receipt["expectedBattleId"]):
            s.stall_category = Termination.BRIDGE_MISSING_INFO
            return scene
        gov = getattr(self.client, "governance", None)
        if gov is not None and getattr(gov, "last_stop_reason", None) in {"REJECTED:STALE_STATE", "REJECTED:STALE_MODAL_STATE"}:
            gov.clear_safe_stop("reobserved_after_stale_state", f"{receipt['expectedSequence']}:{receipt['expectedStateHash']}")
        s.command_type = command
        s.is_recovery = plan is not None
        s.command_id = str(uuid4())
        args = dict(command_type=command, payload=payload, command_id=s.command_id,
                    expected_sequence=receipt["expectedSequence"], expected_state_hash=receipt["expectedStateHash"],
                    expected_session_id=receipt.get("sessionId"))
        if granted:
            args.update(expected_grant_id=health["grantId"], expected_write_slot=slot)
        s.calls.append("/action")
        if scene == "world":
            if plan:
                args["expected_grant_id"] = plan.grant_id
            http, result = self.client.submit_world_action(**args)
        else:
            http, result = self.client.submit_action(expected_battle_id=receipt["expectedBattleId"], **args)
        s.outcome_status = result.get("status")
        verification = result.get("verification") or {}
        s.outcome_code = result.get("errorCode") or verification.get("evidenceType")
        if http == 403 and s.outcome_code in {"APPROVAL_REQUIRED", "GOVERNANCE_AWAITING_APPROVAL"}:
            s.stall_category = Termination.APPROVAL_REQUIRED
            s.stop_reason = "OPERATOR_APPROVAL_REQUIRED"
            s.approval_id = result.get("approvalId")
        elif s.outcome_code == "BATTLE_DEFEAT_SETTLED":
            terminal = verification.get("battleTerminal")
            outcome = terminal.get("outcome") if isinstance(terminal, dict) else None
            if scene != "battle" or http != 200 or result.get("ok") is not True or s.outcome_status != "SUCCEEDED":
                s.stall_category = Termination.BRIDGE_OUTCOME_UNKNOWN
            elif outcome == "DEFEAT_GAME_OVER":
                s.battle_outcome = outcome
                s.stall_category = Termination.GAME_DEFEAT
            elif outcome == "DEFEAT_NO_GAME_OVER":
                s.battle_outcome = outcome
                next_scene = "world"
            else:
                s.stall_category = Termination.BRIDGE_OUTCOME_UNKNOWN
        elif (scene == "battle" and s.outcome_code == "STAGE_BOSS_VICTORY_HANDOFF"
              and http == 200 and result.get("ok") is True and s.outcome_status == "SUCCEEDED"):
            next_scene = "world"
        if (action_class(s) == "unknown"
                or gov is not None and gov.get_pending_unknown(s.command_id) is not None):
            s.stall_category = Termination.BRIDGE_OUTCOME_UNKNOWN
        if plan and not s.stall_category and action_class(s) == "success":
            if (http == 200 and result.get("ok") is True and s.outcome_status == "SUCCEEDED"
                    and verification.get("evidenceType") == "INVENTORY_TARGETED_ITEM_APPLIED"
                    and plan.record_settlement(result)):
                self.recovery = plan
            else:
                s.stall_category = Termination.BRIDGE_OUTCOME_UNKNOWN
        history.append({"observation": observation, "command": command, "payload": payload, "status": s.outcome_status,
                        "code": s.outcome_code, "command_id": s.command_id, "battle_outcome": s.battle_outcome})
        return next_scene

    def run(self, policy_fn, *, kind="world", max_steps=100, max_queries=DEFAULT_MAX_QUERIES, rejection_limit=None,
            history_limit=None):
        if len(self.recorder.lines) != 1:
            raise ValueError("episode already started")
        if (kind not in ("world", "battle") or min(max_steps, max_queries) < 1
                or rejection_limit is not None and rejection_limit < 1
                or history_limit is not None and history_limit < 0):
            raise ValueError("invalid session limits or kind")
        history = []
        mode = self.recorder.config.observation_mode
        rejections = 0
        for index in range(1, max_steps + 1):
            step = DecisionStepRecord(index, datetime.now(timezone.utc).isoformat(), kind, None, mode)
            try:
                kind = self._step(step, policy_fn, history, max_queries)
            except PolicyError as exc:
                step.stall_category = Termination.AGENT_POLICY_MISTAKE
                step.outcome_code = str(exc)
            except Exception as exc:
                step.stall_category = Termination.BRIDGE_OUTCOME_UNKNOWN if step.command_type else Termination.INFRA_ERROR
                step.outcome_code = type(exc).__name__
            if rejection_limit is not None and not step.stall_category:
                if step.outcome_status == "BLOCKED" or (step.command_type and action_class(step) == "rejected"):
                    rejections += 1
                    if step.outcome_code in (SAFE_STOP_ERROR_CODES - {"STALE_STATE", "STALE_MODAL_STATE"}) | {"GOVERNANCE_SAFE_STOP"}:
                        step.stall_category = Termination.AGENT_POLICY_MISTAKE
                        step.stop_reason = "BRIDGE_SAFE_STOP"
                    elif rejections >= rejection_limit:
                        step.stall_category = Termination.AGENT_POLICY_MISTAKE
                        step.stop_reason = "REPEATED_REJECTION"
                elif step.command_type:
                    rejections = 0
            if not step.stall_category and index == max_steps:
                step.stall_category = Termination.BUDGET_OR_STEP_LIMIT
            # Re-arm only after recording a nonterminal step successfully.
            pending, self.recovery = self.recovery, None
            self.recorder.record(step)
            if step.stall_category:
                break
            self.recovery = pending
            if history_limit is not None:
                keep = max(history_limit, int(bool(history and history[-1].get("remainingCancelled"))))
                del history[:max(0, len(history) - keep)]
        return summarize_episode(*read_episode(self.recorder.path))


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for name in ("scorecard", "replay-benchmark"):
        sub = commands.add_parser(name)
        sub.add_argument("input", type=Path)
        sub.add_argument("--output-dir", type=Path, required=True)
        if name == "replay-benchmark":
            sub.add_argument("--cl100k-ranks", type=Path, help="optional local cl100k_base.tiktoken file")
    args = parser.parse_args(argv)
    if args.command == "scorecard":
        report = summarize_episode(*read_episode(args.input))
    else:
        report = replay_benchmark(args.input, offline_tokenizer(args.cl100k_ranks))
    write_report(args.output_dir, args.command, report)


if __name__ == "__main__":
    main()

