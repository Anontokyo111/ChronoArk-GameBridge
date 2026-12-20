"""Offline episode schema, single-writer journal and deterministic scorecards."""
from __future__ import annotations
import json
import math
import os
import tempfile
from collections import Counter
from dataclasses import asdict, dataclass, field
from enum import Enum
from pathlib import Path

from governance import KNOWN_TERMINAL_OK_STATUSES, KNOWN_TERMINAL_REJECT_STATUSES, UNKNOWN_OUTCOME_ERROR_CODES
from playagent_recovery import COMMAND as RECOVERY_COMMAND


class Termination(str, Enum):
    COMPLETED = "COMPLETED"
    GAME_DEFEAT = "GAME_DEFEAT"
    BRIDGE_UNSUPPORTED_UI = "BRIDGE_UNSUPPORTED_UI"
    BRIDGE_MISSING_INFO = "BRIDGE_MISSING_INFO"
    BRIDGE_OUTCOME_UNKNOWN = "BRIDGE_OUTCOME_UNKNOWN"
    AGENT_POLICY_MISTAKE = "AGENT_POLICY_MISTAKE"
    APPROVAL_REQUIRED = "APPROVAL_REQUIRED"
    BUDGET_OR_STEP_LIMIT = "BUDGET_OR_STEP_LIMIT"
    INFRA_ERROR = "INFRA_ERROR"


@dataclass(frozen=True)
class EpisodeConfig:
    run_id: str
    observation_mode: str
    knowledge_mode: str
    model_id: str
    bridge_version: str
    seed_checkpoint: str
    policy_backend: str | None = None

    def __post_init__(self):
        if self.observation_mode not in {"raw", "compact", "delta"}:
            raise ValueError("invalid observation_mode")
        if self.knowledge_mode not in {"cold_start_blind", "wiki_allowed", "guided_drill"}:
            raise ValueError("invalid knowledge_mode")


@dataclass
class DecisionStepRecord:
    step_index: int
    timestamp: str
    kind: str
    scene_mode: str | None
    observation_mode: str
    is_delta: bool = False
    obs_bytes: int = 0
    queries_before_action: int = 0
    command_type: str | None = None
    outcome_status: str | None = None
    outcome_code: str | None = None
    battle_outcome: str | None = None
    provider_input_tokens: int | None = None
    provider_cached_tokens: int | None = None
    provider_output_tokens: int | None = None
    latency_ms: float | None = None
    stall_category: str | None = None
    command_id: str | None = None
    milestone: str | None = None
    calls: list = field(default_factory=list)
    policy_usage: list = field(default_factory=list)
    violations: list = field(default_factory=list)
    stop_reason: str | None = None
    approval_id: str | None = None
    is_recovery: bool | None = None  # Older logs did not distinguish other inventory uses.


def wire(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"), allow_nan=False)


PUBLIC = {"/world-snapshot", "/decision-snapshot", "/inspect-tooltip", "/action"}


def audit_boundary(endpoint, value, *, compact_battle=False):
    """Inspect public payloads before delivery. Persist finding names only."""
    flags = [] if endpoint in PUBLIC else ["non_public_endpoint"]

    queue_entries = set()
    if compact_battle:
        for enemy in value["state"].get("enemies") or []:
            if isinstance(enemy, dict):
                queue_entries.update(id(e) for e in enemy.get("queuedActions") or [])

    def scan(node):
        if isinstance(node, list):
            for item in node:
                scan(item)
        elif isinstance(node, dict):
            if node.get("masked") is True and any(node.get(k) for k in ("key", "name", "description")):
                flags.append("masked_card_identity")
            if (node.get("identified") is False or node.get("identificationStatus") == "UNIDENTIFIED") and node.get("key"):
                flags.append("unidentified_item_key")
            if node.get("identificationStatus") in {"UNIDENTIFIED", "IDENTIFICATION_READ_FAILED"} and (
                    node.get("description") or node.get("name") not in {
                        None, "Unidentified Scroll", "Unidentified Equipment", "Unidentified Item"}):
                flags.append("unidentified_item_details")
            for entry in node.get("queuedActions") or []:
                if isinstance(entry, dict) and entry.keys() - {"castSpeed", "castSpeedDisplay"}:
                    flags.append("non_public_enemy_queue")
            for key, item in node.items():
                name = key.lower().replace("_", "")
                sensitive = name.startswith(("debug", "internal", "hidden")) or name in {
                    "rngstate", "randomseed", "draworder", "deckorder", "stacktrace"}
                if sensitive and item is not None and item != "[REDACTED]":
                    flags.append("internal_field:" + key)
                if name == "castspeed" and type(item) is int and not 0 <= item <= 10 and id(node) not in queue_entries:
                    flags.append("internal_countdown")
                scan(item)
    scan(value)
    return sorted(set(flags))


def action_class(step):
    if (step.outcome_code in UNKNOWN_OUTCOME_ERROR_CODES
            or step.outcome_code == "GOVERNANCE_RECONCILIATION_REQUIRED"
            or step.stall_category == Termination.BRIDGE_OUTCOME_UNKNOWN):
        return "unknown"
    if step.outcome_status in KNOWN_TERMINAL_OK_STATUSES:
        return "success"
    if step.outcome_status in KNOWN_TERMINAL_REJECT_STATUSES:
        return "rejected"
    return "unknown"


def atomic_text(path, content, *, exclusive=False):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as temp:
        name = temp.name
    try:
        Path(name).write_bytes(content.encode("utf-8"))
        if exclusive:
            os.link(name, path)
        else:
            os.replace(name, path)
    finally:
        Path(name).unlink(missing_ok=True)


class EpisodeRecorder:
    """One writer per new run path. Publish complete JSONL prefixes by rename."""
    def __init__(self, path, config):
        self.path = Path(path)
        self.config = config
        self.lines = [wire({"config": asdict(config)})]
        atomic_text(self.path, self.lines[0] + "\n", exclusive=True)

    def _publish(self):
        atomic_text(self.path, "\n".join(self.lines) + "\n")

    def record(self, step):
        if step.step_index != len(self.lines) or step.observation_mode != self.config.observation_mode:
            raise ValueError("step index or mode mismatch")
        if step.stall_category:
            Termination(step.stall_category)
        self.lines.append(wire(asdict(step)))
        try:
            self._publish()
        except OSError:
            self.lines.pop()
            raise


def _finite_float(value):
    number = float(value)
    if not math.isfinite(number):
        raise ValueError("non-finite JSON number")
    return number


def _unique_fields(pairs):
    fields = {}
    for key, value in pairs:
        if key in fields:
            raise ValueError("duplicate JSON field")
        fields[key] = value
    return fields


def _validate_step(config, step, previous):
    if (type(step.step_index) is not int or step.step_index < 1
            or previous and step.step_index != previous.step_index + 1):
        raise ValueError("invalid step index")
    if previous and (previous.stall_category is not None
                     or previous.command_type and action_class(previous) == "unknown"):
        raise ValueError("step after termination")
    if step.stall_category is not None:
        Termination(step.stall_category)
    if (step.observation_mode != config.observation_mode or step.kind not in ("world", "battle")
            or not isinstance(step.timestamp, str) or not step.timestamp):
        raise ValueError("invalid step context")
    for name in ("scene_mode", "command_type", "command_id", "outcome_status", "outcome_code",
                 "battle_outcome", "milestone", "stop_reason", "approval_id"):
        value = getattr(step, name)
        if value is not None and not isinstance(value, str):
            raise ValueError(f"invalid {name}")
    if (step.command_type == "" or (not step.command_type
                                    and (step.command_id or step.outcome_status not in (None, "BLOCKED")))):
        raise ValueError("invalid action fields")
    if ((step.is_recovery is not None and type(step.is_recovery) is not bool)
            or (step.is_recovery and step.command_type != RECOVERY_COMMAND)):
        raise ValueError("invalid recovery marker")
    if type(step.is_delta) is not bool or any(type(n) is not int or n < 0
                                              for n in (step.obs_bytes, step.queries_before_action)):
        raise ValueError("invalid observation metrics")
    for values in (step.calls, step.violations):
        if not isinstance(values, list) or not all(isinstance(v, str) for v in values):
            raise ValueError("invalid audit fields")
    if not isinstance(step.policy_usage, list):
        raise ValueError("invalid policy usage")
    for sample in [vars(step), *step.policy_usage]:
        if not isinstance(sample, dict):
            raise ValueError("invalid usage sample")
        for name in ("provider_input_tokens", "provider_cached_tokens", "provider_output_tokens"):
            value = sample.get(name)
            if value is not None and (type(value) is not int or value < 0):
                raise ValueError(f"invalid {name}")
        latency = sample.get("latency_ms")
        if latency is not None and (type(latency) not in (int, float) or latency < 0
                                    or type(latency) is float and not math.isfinite(latency)):
            raise ValueError("invalid latency")


def read_episode(path):
    # Decode each physical line separately so corrupt UTF-8 cannot obscure its location.
    config = None
    steps = []
    with Path(path).open("rb") as src:
        for number, line in enumerate(src, 1):
            try:
                row = json.loads(line.decode("utf-8"), object_pairs_hook=_unique_fields,
                                 parse_constant=_finite_float, parse_float=_finite_float)
                if number == 1:
                    config = EpisodeConfig(**row["config"])
                    continue
                if not isinstance(row, dict) or not {"command_type", "outcome_status", "outcome_code",
                                                     "stall_category"} <= row.keys():
                    raise ValueError("missing step outcome fields")
                step = DecisionStepRecord(**row)
                _validate_step(config, step, steps[-1] if steps else None)
                if step.step_index != number - 1:
                    raise ValueError("episode must start at step 1")
                steps.append(step)
            except (KeyError, TypeError, ValueError, OverflowError, RecursionError) as exc:
                raise ValueError(f"invalid episode line {number}: {exc}") from exc
    if config is None:
        raise ValueError("invalid episode line 1: missing config")
    return config, steps


def ratio(a, b):
    return a / b if b else None


def summarize_episode(config, steps):
    previous = None
    for step in steps:
        _validate_step(config, step, previous)
        previous = step
    actions = [s for s in steps if s.command_type]
    counts = Counter(map(action_class, actions))
    action_counts = {k: counts[k] for k in ("success", "unknown", "rejected")}
    item_actions = [s for s in actions if s.command_type == RECOVERY_COMMAND]
    recovery_steps = (None if any(s.is_recovery is None for s in item_actions)
                      else sum(s.is_recovery for s in item_actions))
    observed = [s for s in steps if s.obs_bytes]
    measured = []
    measured_steps = 0
    for step in steps:
        pairs = [(u["provider_input_tokens"], u["provider_cached_tokens"])
                 for u in step.policy_usage or [vars(step)]
                 if u.get("provider_input_tokens") is not None and u.get("provider_cached_tokens") is not None]
        measured.extend(pairs)
        measured_steps += bool(pairs)
    total = sum(s.obs_bytes for s in observed)
    pending_queries = committed_queries = 0
    for step in steps:
        pending_queries += step.queries_before_action
        if step.command_type:
            committed_queries += pending_queries
            pending_queries = 0
    return dict(config=asdict(config), total_steps=len(steps), committed_actions=len(actions),
                battle_outcomes=[s.battle_outcome for s in steps if s.battle_outcome],
                milestones=list(dict.fromkeys(s.milestone for s in steps if s.milestone)),
                termination=steps[-1].stall_category if steps else None,
                termination_code=steps[-1].outcome_code if steps else None,
                stop_reason=steps[-1].stop_reason if steps else None,
                approval_id=steps[-1].approval_id if steps else None,
                blocked_steps=sum(s.outcome_status == "BLOCKED" for s in steps if not s.command_type),
                recovery_steps=recovery_steps, action_counts=action_counts,
                action_rates={k: ratio(n, len(actions)) for k, n in action_counts.items()},
                avg_queries_per_committed_action=ratio(committed_queries, len(actions)),
                total_obs_bytes=total, avg_obs_bytes=ratio(total, len(observed)),
                delta_hit_rate=ratio(sum(s.is_delta for s in observed), len(observed)) if config.observation_mode == "delta" else None,
                cache_measured_steps=measured_steps, cache_measured_requests=len(measured),
                cache_hit_ratio=ratio(sum(cached for _, cached in measured), sum(inp for inp, _ in measured)),
                fair_play_violations=sorted({v for s in steps for v in s.violations} |
                                            {"non_public_endpoint" for s in steps for ep in s.calls if ep not in PUBLIC}))


def write_report(directory, stem, report):
    directory = Path(directory)
    atomic_text(directory / (stem + ".json"), json.dumps(report, ensure_ascii=False, indent=2) + "\n")
    rows = ["# " + stem, "", "| 指标 | 值 |", "|---|---|"]
    def render(prefix, value):
        if isinstance(value, dict):
            for key, item in value.items():
                render(prefix + "." + key if prefix else key, item)
        else:
            cell = wire(value).replace("|", "\\|")
            rows.append(f"| {prefix} | {cell} |")
    render("", report)
    atomic_text(directory / (stem + ".md"), "\n".join(rows) + "\n")

