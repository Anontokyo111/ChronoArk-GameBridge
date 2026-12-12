"""External Autonomous E2E Verification Agent for ChronoArkGameBridge v1.3.0-rc1.

Strictly an EXTERNAL HTTP client (zero Computer Use, zero manual play, zero strategy in GameBridge DLL).
Drives a full run of Chrono Ark end-to-end purely via GET /world-snapshot, GET /decision-snapshot,
and POST /action, recording every action and state transition to a JSONL evidence log.
"""

import argparse
import json
import sys
import time
from typing import Any, Dict, List, Optional, Set, Tuple

from bridge_client import GameBridgeClient


AMBIGUOUS_ERROR_CODES = {
    "STATE_STABILIZING",
    "STALE_STATE",
    "STALE_MODAL_STATE",
    "ACTION_IN_FLIGHT",
    "OUTCOME_UNKNOWN",
    "MAIN_THREAD_NOT_STARTED_TIMEOUT",
    "BATTLE_NOT_READY",
    "NOT_READY",
    "STAGE_NOT_READY",
    "MODAL_STATE_UNKNOWN",
    "PLAYER_MOVEMENT_LOCKED",
}

# Budgets for this example client. The bridge does not impose these exploration limits.
CAMP_WALK_LIMIT = 48
CAMP_FIELD_WAIT_LIMIT = 3
CAMP_TRANSITION_TIMEOUT_S = 25.0
CAMP_WALK_DIRECTIONS = ("W", "D", "S", "A")
CAMP_CENTER_PROBE_MS = 140


def _is_camp_field(world: Dict[str, Any]) -> bool:
    overworld = world.get("overworld") or {}
    if "isCamp" in overworld:
        return overworld["isCamp"] is True
    stage_key = overworld.get("stageKey") or (world.get("runMeta") or {}).get("stageKey")
    return stage_key == "Stage_Camp"


class CampNavigationStop(RuntimeError):
    """The public observation offers no productive next camp step to this client."""


class UnresolvedActionStop(RuntimeError):
    def __init__(self, reason: str, result: Dict[str, Any]) -> None:
        super().__init__(result.get("message") or reason)
        self.reason = reason
        self.result = result


def _stop_if_outcome_unresolved(result: Dict[str, Any]) -> None:
    error = result.get("errorCode")
    if error == "GOVERNANCE_RECONCILIATION_REQUIRED":
        raise UnresolvedActionStop(error, result)
    if result.get("status") == "OUTCOME_UNKNOWN" or error in ("OUTCOME_UNKNOWN", "TRANSPORT_OUTCOME_UNKNOWN"):
        raise UnresolvedActionStop("OUTCOME_UNKNOWN", result)


def _summarize_ms(samples: List[float]) -> Dict[str, Any]:
    if not samples:
        return {"count": 0, "minMs": None, "p50Ms": None, "p95Ms": None, "maxMs": None, "meanMs": None}
    s = sorted(samples)
    n = len(s)
    p50 = s[int(0.50 * (n - 1))]
    p95 = s[int(0.95 * (n - 1))]
    return {
        "count": n,
        "minMs": round(s[0], 2),
        "p50Ms": round(p50, 2),
        "p95Ms": round(p95, 2),
        "maxMs": round(s[-1], 2),
        "meanMs": round(sum(s) / n, 2),
    }


class SimpleExternalAgent:
    def __init__(
        self,
        client: GameBridgeClient,
        evidence_path: str,
        target_save_slot: Optional[int] = None,
        max_steps: int = 800,
        step_delay_s: float = 0.25,
        resume_stage: Optional[str] = None,
        resume_party: Tuple[str, ...] = (),
    ) -> None:
        self.client = client
        self.evidence_path = evidence_path
        self.target_save_slot = target_save_slot
        self.resume_stage = resume_stage
        self.resume_party = set(resume_party)
        self.resume_verified = False
        self.boss_map_attempts: Set[str] = set()
        self.max_steps = max_steps
        self.step_delay_s = step_delay_s
        self.visited_tiles: Set[Tuple[int, int]] = set()
        self.interacted_tiles: Set[Tuple[int, int]] = set()
        self.last_stage_key: Optional[str] = None
        self.camp_item_attempted = False
        self.camp_relic_display_opened = False
        self.camp_departed = False
        self.camp_walk_heading: Optional[str] = None
        self.camp_walk_attempts: Dict[Tuple[Any, str], int] = {}
        self.camp_center_tiles_tried: Set[Tuple[int, int]] = set()
        self.camp_interaction_attempts: Set[Tuple[Any, str]] = set()
        self.camp_field_waits = 0
        self.camp_transition_deadline: Optional[float] = None
        self.camp_exit_command_id: Optional[str] = None
        self.stuck_hash: Optional[str] = None
        self.stuck_count: int = 0
        self.step_num: int = 0
        self.battles_started: int = 0
        self.in_battle_before: bool = False
        self.rewards_claimed: int = 0
        self.events_resolved: int = 0
        self.stages_seen: List[str] = []
        self.scene_modes_seen: List[str] = []
        self.slot_selected: bool = False
        self.opened_char_stat_at_soul: int = -1

        # Telemetry metrics requested by user:
        # 1. State read latency (ms)
        self.state_read_ms: List[float] = []
        self.world_read_ms: List[float] = []
        self.battle_read_ms: List[float] = []
        # 2. Action execution latency (ms)
        self.action_exec_ms: List[float] = []
        self.battle_action_exec_ms: List[float] = []
        self.world_action_exec_ms: List[float] = []
        # 3. Inter-decision latency (ms between consecutive decisions)
        self._last_decision_ts: Optional[float] = None
        self.inter_decision_ms: List[float] = []
        # 4. Total decisions per battle
        self.battle_decisions: Dict[str, Dict[str, Any]] = {}
        self._current_battle_id: Optional[str] = None
        # 5. Retries caused by ambiguous/transient states
        self.ambiguous_state_retries: int = 0
        self.ambiguous_retry_breakdown: Dict[str, int] = {}

    def _record_ambiguous_retry(self, reason: str, battle_id: Optional[str] = None) -> None:
        self.ambiguous_state_retries += 1
        key = reason or "UNKNOWN_AMBIGUOUS"
        self.ambiguous_retry_breakdown[key] = self.ambiguous_retry_breakdown.get(key, 0) + 1
        if battle_id and battle_id in self.battle_decisions:
            self.battle_decisions[battle_id]["ambiguousRetries"] += 1

    def _record_decision_tick(self) -> Optional[float]:
        now = time.perf_counter()
        delta_ms: Optional[float] = None
        if self._last_decision_ts is not None:
            delta_ms = round((now - self._last_decision_ts) * 1000.0, 2)
            self.inter_decision_ms.append(delta_ms)
        self._last_decision_ts = now
        return delta_ms

    def _ensure_battle_entry(self, battle_id: str) -> Dict[str, Any]:
        if battle_id not in self.battle_decisions:
            self.battle_decisions[battle_id] = {
                "battleIndex": len(self.battle_decisions) + 1,
                "battleId": battle_id,
                "totalDecisions": 0,
                "cardsPlayed": 0,
                "fixedAbilitiesUsed": 0,
                "modalSelections": 0,
                "endTurns": 0,
                "ambiguousRetries": 0,
            }
        return self.battle_decisions[battle_id]

    def _timed_world_snapshot(self) -> Tuple[Dict[str, Any], float]:
        t0 = time.perf_counter()
        ws = self.client.world_snapshot()
        ms = round((time.perf_counter() - t0) * 1000.0, 2)
        self.state_read_ms.append(ms)
        self.world_read_ms.append(ms)
        return ws, ms

    def _timed_decision_snapshot(self) -> Tuple[Dict[str, Any], float]:
        t0 = time.perf_counter()
        ds = self.client.decision_snapshot()
        ms = round((time.perf_counter() - t0) * 1000.0, 2)
        self.state_read_ms.append(ms)
        self.battle_read_ms.append(ms)
        return ds, ms

    def _log(self, rec: Dict[str, Any]) -> None:
        rec["ts"] = time.strftime("%Y-%m-%dT%H:%M:%S")
        rec["step"] = self.step_num
        with open(self.evidence_path, "a", encoding="utf-8") as f:
            f.write(json.dumps(rec, ensure_ascii=False) + "\n")
        print(
            f"[step {self.step_num:03d}] mode={rec.get('sceneMode')} cmd={rec.get('commandType')} "
            f"http={rec.get('http')} status={rec.get('status')} msg={str(rec.get('message') or '')[:90]}",
            flush=True,
        )

    def _submit_world(
        self,
        world: Dict[str, Any],
        command_type: str,
        payload: Optional[Dict[str, Any]] = None,
    ) -> Tuple[int, Dict[str, Any]]:
        inter_ms = self._record_decision_tick()
        t_act = time.perf_counter()
        code, body = self.client.submit_world_action(
            command_type=command_type,
            payload=payload or {},
            expected_sequence=world.get("sequence"),
            expected_state_hash=world.get("stateHash"),
        )
        exec_ms = round((time.perf_counter() - t_act) * 1000.0, 2)
        self.action_exec_ms.append(exec_ms)
        self.world_action_exec_ms.append(exec_ms)
        err_code = body.get("errorCode")
        if err_code in AMBIGUOUS_ERROR_CODES or body.get("status") == "OUTCOME_UNKNOWN":
            self._record_ambiguous_retry(err_code or "OUTCOME_UNKNOWN")
        self._log(
            {
                "sceneMode": world.get("sceneMode"),
                "unitySceneName": world.get("unitySceneName"),
                "commandType": command_type,
                "payload": payload or {},
                "commandId": body.get("commandId"),
                "http": code,
                "status": body.get("status"),
                "ok": body.get("ok"),
                "errorCode": err_code,
                "message": body.get("message"),
                "stageKey": (world.get("runMeta") or {}).get("stageKey"),
                "gold": (world.get("economy") or {}).get("gold"),
                "soulstones": (world.get("economy") or {}).get("soulstones"),
                "stateReadMs": getattr(self, "_last_read_ms", None),
                "actionExecMs": exec_ms,
                "interDecisionMs": inter_ms,
            }
        )
        _stop_if_outcome_unresolved(body)
        # Recover from an ordinary stale-state rejection after reading the latest version.
        if err_code in ("STALE_STATE", "STALE_MODAL_STATE") and self.client.governance.state.value == "SAFE_STOP":
            fresh, _ = self._timed_world_snapshot()
            self.client.governance.clear_safe_stop(
                "refreshed_world_snapshot_after_transition",
                f":{fresh.get('sequence')}:{fresh.get('stateHash')}",
            )
        return code, body

    def _step_battle(self) -> None:
        # Timed polling for actionable battle snapshot so every read & ambiguous wait is measured accurately.
        deadline = time.monotonic() + 10.0
        snap: Dict[str, Any] = {}
        last_read_ms = 0.0
        while True:
            snap, last_read_ms = self._timed_decision_snapshot()
            st = snap.get("state") or {}
            bid_poll = st.get("battleId")
            if bid_poll:
                self._current_battle_id = bid_poll
                self._ensure_battle_entry(bid_poll)
            readiness = snap.get("actionReadiness") or {}
            if not st.get("inBattle") or st.get("battleEnded"):
                return
            reason = readiness.get("reason") or "BATTLE_NOT_READY"
            if reason != "BATTLE_FINISHING" and (
                readiness.get("ready") or readiness.get("modalState") == "OPEN"
                or readiness.get("selectSkillModalOpen") or reason == "CHAR_STAT_UI_OPEN"
            ):
                break
            # Count ambiguous/stabilizing waits (excluding normal enemy-turn wait)
            if reason not in ("ENEMY_TURN", "NOT_PLAYER_TURN", "BATTLE_ENDED", "BATTLE_FINISHING"):
                self._record_ambiguous_retry(f"READINESS:{reason}", battle_id=bid_poll)
            if time.monotonic() >= deadline:
                break
            time.sleep(0.25)

        st = snap.get("state") or {}
        if not st.get("inBattle") or st.get("battleEnded"):
            return
        readiness = snap.get("actionReadiness") or {}
        if readiness.get("reason") == "BATTLE_FINISHING":
            return
        avail = snap.get("availableActions") or {}
        modal = snap.get("modalSelection")

        bid = st.get("battleId")
        seq = st.get("sequence")
        sh = st.get("stateHash")
        b_entry = self._ensure_battle_entry(bid) if bid else None

        # Handle blocking CharStatUI if open during battle
        if readiness.get("reason") == "CHAR_STAT_UI_OPEN":
            _, body = self.client.submit_world_action("close_char_stat", {})
            _stop_if_outcome_unresolved(body)
            return

        # Handle SelectSkillList modal in battle
        if readiness.get("modalState") == "OPEN" or readiness.get("selectSkillModalOpen"):
            if modal and modal.get("optionsComplete") and modal.get("options"):
                opt = next((o for o in modal["options"] if o.get("interactable") is True), None)
                if opt is None:
                    self._record_ambiguous_retry("NO_INTERACTABLE_MODAL_OPTION", battle_id=bid)
                    return
                inter_ms = self._record_decision_tick()
                if b_entry is not None:
                    b_entry["totalDecisions"] += 1
                    b_entry["modalSelections"] += 1
                t_act = time.perf_counter()
                code, body = self.client.submit_action(
                    "select_modal_skill",
                    bid,
                    seq,
                    sh,
                    payload={
                        "modalSessionId": modal["modalSessionId"],
                        "modalRevision": modal["modalRevision"],
                        "modalOptionId": opt["optionId"],
                    },
                )
                exec_ms = round((time.perf_counter() - t_act) * 1000.0, 2)
                self.action_exec_ms.append(exec_ms)
                self.battle_action_exec_ms.append(exec_ms)
                err_code = body.get("errorCode")
                if err_code in AMBIGUOUS_ERROR_CODES or body.get("status") == "OUTCOME_UNKNOWN":
                    self._record_ambiguous_retry(err_code or "OUTCOME_UNKNOWN", battle_id=bid)
                self._log(
                    {
                        "sceneMode": "battle_modal",
                        "battleId": bid,
                        "commandType": "select_modal_skill",
                        "payload": {"modalOptionId": opt["optionId"], "name": opt.get("name")},
                        "commandId": body.get("commandId"),
                        "http": code,
                        "status": body.get("status"),
                        "ok": body.get("ok"),
                        "errorCode": err_code,
                        "message": body.get("message"),
                        "stateReadMs": last_read_ms,
                        "actionExecMs": exec_ms,
                        "interDecisionMs": inter_ms,
                    }
                )
                _stop_if_outcome_unresolved(body)
                self._clear_stale_if_needed()
            else:
                self._record_ambiguous_retry("MODAL_OPTIONS_INCOMPLETE", battle_id=bid)
            return

        if not readiness.get("ready"):
            time.sleep(0.3)
            return

        # 1. Play any feasible supported card (prefer lowest cost, attack enemy or heal lowest ally)
        enemies = [e for e in (st.get("enemies") or []) if not e.get("dead")]
        allies = [a for a in (st.get("allies") or []) if not a.get("dead")]
        enemy_ids = {e["id"] for e in enemies}
        ally_hp = {a["id"]: (a.get("hp", 100) / max(1, a.get("maxHP", 100))) for a in allies}

        feasible_cards = [
            c for c in (avail.get("cards") or []) if c.get("feasible") and c.get("supported") and not c.get("masked")
        ]
        feasible_cards.sort(key=lambda c: (c.get("displayedCost") if c.get("displayedCost") is not None else 99))

        for card in feasible_cards:
            payload: Dict[str, Any] = {"cardInstanceId": card["cardInstanceId"]}
            immune = set(card.get("directDamageImmuneTargetIds") or [])
            valid_targets = [tid for tid in card.get("validTargetIds") or [] if tid not in immune]
            if immune and not valid_targets:
                continue
            if card.get("requiresTarget"):
                if not valid_targets:
                    continue
                enemy_targets = [tid for tid in valid_targets if tid in enemy_ids]
                if enemy_targets:
                    e_map = {e["id"]: e.get("hp", 9999) for e in enemies}
                    enemy_targets.sort(key=lambda tid: e_map.get(tid, 9999))
                    payload["targetActorId"] = enemy_targets[0]
                else:
                    valid_targets.sort(key=lambda tid: ally_hp.get(tid, 1.0))
                    payload["targetActorId"] = valid_targets[0]
            inter_ms = self._record_decision_tick()
            if b_entry is not None:
                b_entry["totalDecisions"] += 1
                b_entry["cardsPlayed"] += 1
            t_act = time.perf_counter()
            code, body = self.client.submit_action("play_card", bid, seq, sh, payload=payload)
            exec_ms = round((time.perf_counter() - t_act) * 1000.0, 2)
            self.action_exec_ms.append(exec_ms)
            self.battle_action_exec_ms.append(exec_ms)
            err_code = body.get("errorCode")
            if err_code in AMBIGUOUS_ERROR_CODES or body.get("status") == "OUTCOME_UNKNOWN":
                self._record_ambiguous_retry(err_code or "OUTCOME_UNKNOWN", battle_id=bid)
            self._log(
                {
                    "sceneMode": "battle",
                    "battleId": bid,
                    "turn": st.get("turn"),
                    "ap": (st.get("mana") or {}).get("current"),
                    "commandType": "play_card",
                    "payload": {**payload, "cardName": card.get("name")},
                    "commandId": body.get("commandId"),
                    "http": code,
                    "status": body.get("status"),
                    "ok": body.get("ok"),
                    "errorCode": err_code,
                    "message": body.get("message"),
                    "stateReadMs": last_read_ms,
                    "actionExecMs": exec_ms,
                    "interDecisionMs": inter_ms,
                }
            )
            _stop_if_outcome_unresolved(body)
            self._clear_stale_if_needed()
            return

        # 2. Try feasible fixed ability
        for fa in (avail.get("fixedAbilities") or []):
            if not (fa.get("feasible") and fa.get("supported")):
                continue
            payload = {"actorId": fa["actorId"]}
            immune = set(fa.get("directDamageImmuneTargetIds") or [])
            valid_targets = [tid for tid in fa.get("validTargetIds") or [] if tid not in immune]
            if immune and not valid_targets:
                continue
            if fa.get("requiresTarget"):
                if not valid_targets:
                    continue
                enemy_targets = [tid for tid in valid_targets if tid in enemy_ids]
                payload["targetActorId"] = enemy_targets[0] if enemy_targets else valid_targets[0]
            inter_ms = self._record_decision_tick()
            if b_entry is not None:
                b_entry["totalDecisions"] += 1
                b_entry["fixedAbilitiesUsed"] += 1
            t_act = time.perf_counter()
            code, body = self.client.submit_action("use_fixed_ability", bid, seq, sh, payload=payload)
            exec_ms = round((time.perf_counter() - t_act) * 1000.0, 2)
            self.action_exec_ms.append(exec_ms)
            self.battle_action_exec_ms.append(exec_ms)
            err_code = body.get("errorCode")
            if err_code in AMBIGUOUS_ERROR_CODES or body.get("status") == "OUTCOME_UNKNOWN":
                self._record_ambiguous_retry(err_code or "OUTCOME_UNKNOWN", battle_id=bid)
            self._log(
                {
                    "sceneMode": "battle",
                    "battleId": bid,
                    "turn": st.get("turn"),
                    "commandType": "use_fixed_ability",
                    "payload": payload,
                    "commandId": body.get("commandId"),
                    "http": code,
                    "status": body.get("status"),
                    "ok": body.get("ok"),
                    "errorCode": err_code,
                    "message": body.get("message"),
                    "stateReadMs": last_read_ms,
                    "actionExecMs": exec_ms,
                    "interDecisionMs": inter_ms,
                }
            )
            _stop_if_outcome_unresolved(body)
            self._clear_stale_if_needed()
            return

        # 3. End turn
        if avail.get("canEndTurn"):
            inter_ms = self._record_decision_tick()
            if b_entry is not None:
                b_entry["totalDecisions"] += 1
                b_entry["endTurns"] += 1
            t_act = time.perf_counter()
            code, body = self.client.submit_action("end_turn", bid, seq, sh, payload={})
            exec_ms = round((time.perf_counter() - t_act) * 1000.0, 2)
            self.action_exec_ms.append(exec_ms)
            self.battle_action_exec_ms.append(exec_ms)
            err_code = body.get("errorCode")
            if err_code in AMBIGUOUS_ERROR_CODES or body.get("status") == "OUTCOME_UNKNOWN":
                self._record_ambiguous_retry(err_code or "OUTCOME_UNKNOWN", battle_id=bid)
            self._log(
                {
                    "sceneMode": "battle",
                    "battleId": bid,
                    "turn": st.get("turn"),
                    "commandType": "end_turn",
                    "commandId": body.get("commandId"),
                    "http": code,
                    "status": body.get("status"),
                    "ok": body.get("ok"),
                    "errorCode": err_code,
                    "message": body.get("message"),
                    "stateReadMs": last_read_ms,
                    "actionExecMs": exec_ms,
                    "interDecisionMs": inter_ms,
                }
            )
            _stop_if_outcome_unresolved(body)
            self._clear_stale_if_needed()
            return

        time.sleep(0.3)

    def _clear_stale_if_needed(self) -> None:
        if self.client.governance.state.value == "SAFE_STOP":
            try:
                s = self.client.decision_snapshot().get("state") or {}
                self.client.governance.clear_safe_stop(
                    "auto_refresh_after_stale_state",
                    f"{s.get('battleId') or ''}:{s.get('sequence')}:{s.get('stateHash')}",
                )
            except Exception:
                pass

    def _step_camp_center(self, world: Dict[str, Any], overworld: Dict[str, Any],
                          actions: List[Dict[str, Any]], walks: Dict[str, Dict[str, Any]]) -> bool:
        walkable = {(t["x"], t["y"]) for t in (overworld.get("visibleTiles") or []) if t.get("walkable")}
        current = (overworld.get("playerX"), overworld.get("playerY"))
        if not walkable or None in current:
            return False
        self.visited_tiles.add(current)

        xs, ys = zip(*walkable)
        center = ((min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2)
        central = {point for point in walkable if max(abs(point[0] - center[0]), abs(point[1] - center[1])) <= 1}

        if current in central:
            # A collider can sit between tile centers. Observe after a short move toward
            # the middle on each available axis before walking to another tile center.
            dx, dy = center[0] - current[0], center[1] - current[1]
            directions = []
            if dy:
                directions.append("W" if dy > 0 else "S")
            if dx:
                directions.append("D" if dx > 0 else "A")
            for direction in directions or CAMP_WALK_DIRECTIONS:
                attempt = (current, f"center:{direction}")
                if direction in walks and not self.camp_walk_attempts.get(attempt):
                    payload = walks[direction]
                    self.camp_walk_attempts[attempt] = 1
                    duration = min(payload.get("durationMs") or 350, CAMP_CENTER_PROBE_MS)
                    self._submit_world(world, "overworld_move_direction", dict(payload, durationMs=duration))
                    return True

        targets = []
        for action in actions:
            if action.get("commandType") != "overworld_move_tile":
                continue
            payload = action.get("payload") or {}
            point = (payload.get("x"), payload.get("y"))
            if point in central and point not in self.visited_tiles and point not in self.camp_center_tiles_tried:
                targets.append((point, payload))
        if not targets:
            return False

        target, payload = min(targets, key=lambda item: (
            (item[0][0] - center[0]) ** 2 + (item[0][1] - center[1]) ** 2,
            abs(item[0][0] - current[0]) + abs(item[0][1] - current[1]),
            abs(item[0][0] - current[0]),
        ))
        self.camp_center_tiles_tried.add(target)
        self._submit_world(world, "overworld_move_tile", payload)
        return True

    def _step_camp_field(self, world: Dict[str, Any], overworld: Dict[str, Any]) -> None:
        actions = [a for a in (world.get("availableWorldActions") or []) if a.get("enabled") is True]
        x, y = overworld.get("worldX"), overworld.get("worldY")
        # Positions only group attempts. They do not identify the fire or the exit.
        position = (round(x * 2), round(y * 2)) if x is not None and y is not None else None
        interactions = ("camp_next_stage",) if self.camp_departed else ("camp_open", "camp_next_stage")
        has_relic = any(item.get("itemType") == "relic" for item in world.get("inventory") or [])
        if has_relic and not self.camp_relic_display_opened:
            interactions = ("relic_display_open",) + interactions
        for command in interactions:
            action = next((item for item in actions if item.get("commandType") == command), None)
            attempt = (position, command)
            if action is not None and attempt not in self.camp_interaction_attempts:
                self.camp_field_waits = 0
                self.camp_interaction_attempts.add(attempt)
                _, receipt = self._submit_world(world, command, action.get("payload"))
                if command == "relic_display_open" and receipt.get("ok"):
                    self.camp_relic_display_opened = True
                if command == "camp_next_stage" and receipt.get("ok"):
                    self.camp_exit_command_id = receipt.get("commandId")
                    self.camp_transition_deadline = time.monotonic() + CAMP_TRANSITION_TIMEOUT_S
                return

        walks = {}
        for action in actions:
            if action.get("commandType") == "overworld_move_direction":
                payload = action.get("payload") or {}
                direction = payload.get("direction")
                if direction in CAMP_WALK_DIRECTIONS:
                    walks[direction] = payload
        if not self.camp_departed and not overworld.get("movementLocked") and self._step_camp_center(world, overworld, actions, walks):
            self.camp_field_waits = 0
            return
        if overworld.get("movementLocked") or not walks:
            if self.camp_departed:
                self.camp_transition_deadline = time.monotonic() + CAMP_TRANSITION_TIMEOUT_S
                self._log({"commandType": "CAMP_TRANSITION_WAIT", "sceneMode": world.get("sceneMode"),
                           "stateHash": world.get("stateHash"), "movementLockSource": overworld.get("movementLockSource")})
                return
            self.camp_field_waits += 1
            if self.camp_field_waits >= CAMP_FIELD_WAIT_LIMIT:
                raise CampNavigationStop("Camp field did not offer usable movement or a new interaction")
            return

        if sum(self.camp_walk_attempts.values()) + len(self.camp_center_tiles_tried) >= CAMP_WALK_LIMIT:
            goal = "exit" if self.camp_departed else "fire"
            raise CampNavigationStop(f"Did not find a camp {goal} interaction within {CAMP_WALK_LIMIT} walks")

        # Continue along the same heading on newly observed ground. At repeated positions,
        # try the least-used direction and prefer a turn over immediately walking back.
        heading = self.camp_walk_heading
        if heading is None and self.camp_departed:
            # Start by walking away from the publicly marked camp entrance.
            entrance = next((tile for tile in overworld.get("visibleTiles") or []
                             if tile.get("tileType") == "DemoEvent_Start"), None)
            px, py = overworld.get("playerX"), overworld.get("playerY")
            if entrance and px is not None and py is not None:
                dx, dy = px - entrance["x"], py - entrance["y"]
                if abs(dx) >= abs(dy) and dx:
                    heading = "D" if dx > 0 else "A"
                elif dy:
                    heading = "W" if dy > 0 else "S"
        start = CAMP_WALK_DIRECTIONS.index(heading or CAMP_WALK_DIRECTIONS[0])
        preferences = [CAMP_WALK_DIRECTIONS[(start + offset) % 4] for offset in (0, 1, 3, 2)]
        direction = min((direction for direction in preferences if direction in walks),
                        key=lambda direction: self.camp_walk_attempts.get((position, direction), 0))
        attempt = (position, direction)
        if position is None and attempt in self.camp_walk_attempts:
            raise CampNavigationStop("Camp field position is unavailable after trying the published directions")
        self.camp_field_waits = 0
        self.camp_walk_heading = direction
        self.camp_walk_attempts[attempt] = self.camp_walk_attempts.get(attempt, 0) + 1
        payload = walks[direction]
        if has_relic and self.camp_departed and not self.camp_relic_display_opened:
            # A longer walk can pass through the stand's interaction range between observations.
            payload = dict(payload, durationMs=min(payload.get("durationMs", 350), CAMP_CENTER_PROBE_MS))
        self._submit_world(world, "overworld_move_direction", payload)

    def _step_world(self, world: Dict[str, Any]) -> bool:
        """Execute one non-combat step. Returns True if run reached terminal completion."""
        mode = world.get("sceneMode") or "unknown"
        if mode not in self.scene_modes_seen:
            self.scene_modes_seen.append(mode)

        stage_key = (world.get("overworld") or {}).get("stageKey") or (world.get("runMeta") or {}).get("stageKey")
        if self.camp_transition_deadline is not None:
            ow = world.get("overworld") or {}
            ready = mode == "overworld" and not ow.get("movementLocked") and any(
                item.get("enabled") and item.get("commandType") in
                ("overworld_move_direction", "overworld_move_tile", "camp_next_stage")
                for item in world.get("availableWorldActions") or []
            )
            is_camp = _is_camp_field(world)
            arrived = ready and stage_key and stage_key != self.last_stage_key and not is_camp
            camp_resumed = ready and is_camp and self.camp_exit_command_id is None
            if arrived or camp_resumed:
                self._log({"commandType": "CAMP_TRANSITION_RESUMED", "sceneMode": mode, "stageKey": stage_key,
                           "commandId": self.camp_exit_command_id, "stateHash": world.get("stateHash")})
                self.camp_transition_deadline = None
                self.camp_exit_command_id = None
            elif time.monotonic() >= self.camp_transition_deadline:
                self._log({"commandType": "CAMP_TRANSITION_TIMEOUT", "sceneMode": mode, "stageKey": stage_key,
                           "commandId": self.camp_exit_command_id, "stateHash": world.get("stateHash")})
                raise CampNavigationStop("Camp exit did not reach an actionable field before the transition deadline")
            else:
                return False

        if stage_key and stage_key != self.last_stage_key:
            self.last_stage_key = stage_key
            self.camp_item_attempted = False
            self.camp_relic_display_opened = False
            self.camp_departed = False
            self.camp_walk_heading = None
            self.camp_walk_attempts.clear()
            self.camp_center_tiles_tried.clear()
            self.camp_interaction_attempts.clear()
            self.camp_field_waits = 0
            self.visited_tiles.clear()
            self.interacted_tiles.clear()
            if hasattr(self, "_blocked_tiles"):
                self._blocked_tiles.clear()
            if stage_key not in self.stages_seen:
                self.stages_seen.append(stage_key)

        if mode == "run_result":
            rr = world.get("runResult") or {}
            self._log(
                {
                    "sceneMode": "run_result",
                    "commandType": "RUN_TERMINATED",
                    "status": rr.get("outcome") or "ended",
                    "ok": True,
                    "message": json.dumps(rr, ensure_ascii=False),
                }
            )
            self._submit_world(world, "result_continue", {})
            return True

        if world.get("decisionReadiness") == "UNREADABLE_DECISION":
            self._log(
                {
                    "sceneMode": mode,
                    "commandType": "DECISION_BLIND_SPOT",
                    "status": "PAUSED_REOBSERVE",
                    "ok": False,
                    "message": str(world.get("unreadableDecisionReason") or "UNREADABLE_DECISION"),
                }
            )
            return False

        if mode == "dialogue":
            return self._step_dialogue(world)

        if mode == "intro":
            self._submit_world(world, "intro_continue", {})
            return False

        if mode == "title":
            if self.target_save_slot is not None and not self.slot_selected:
                self._submit_world(world, "title_open_saves", {})
            else:
                self._submit_world(world, "title_start_game", {})
            return False

        if mode == "save_select":
            slot = self.target_save_slot if self.target_save_slot is not None else 2
            self.slot_selected = True
            self._submit_world(world, "save_slot_select", {"slotIndex": slot})
            return False

        if mode == "keep_playing":
            self._submit_world(world, "keep_playing_continue", {})
            return False

        if mode == "ark":
            self._submit_world(world, "ark_start_run", {})
            return False

        if mode == "mode_select":
            self._submit_world(world, "mode_select", {"mode": "normal"})
            return False

        if mode == "skin_skill_select":
            self._submit_world(world, "skin_skill_confirm", {})
            return False

        if mode == "pre_run_char_select":
            pr = world.get("preRun") or {}
            if pr.get("canStart") and (pr.get("selectedCount") or 0) >= (pr.get("requiredCount") or 2):
                self._submit_world(world, "pre_run_start", {})
            else:
                chars = [c for c in (pr.get("characters") or []) if not c.get("locked") and not c.get("selected")]
                if chars:
                    self._submit_world(world, "pre_run_toggle_char", {"charIndex": chars[0]["index"]})
                else:
                    self._submit_world(world, "pre_run_random_select", {})
            return False

        if mode == "reward":
            rd = world.get("rewardDetail") or {}
            if rd.get("confirmOnly"):
                actions = world.get("availableWorldActions") or []
                if (world.get("decisionReadiness") != "READY" or not world.get("stateHash")
                        or len(actions) != 1 or not actions[0].get("enabled")
                        or actions[0].get("commandType") != "reward_claim_all"):
                    return False
                _, receipt = self._submit_world(world, "reward_claim_all", {})
                if receipt.get("ok") and (receipt.get("verification") or {}).get("evidenceType") == "REWARD_CLAIM_VERIFIED":
                    self.rewards_claimed += 1
                return False
            self.rewards_claimed += 1
            if (rd.get("itemCount") or 0) > 0:
                self._submit_world(world, "reward_claim_all", {})
            else:
                self._submit_world(world, "reward_close", {})
            return False

        if mode == "select_skill":
            return self._step_select_skill(world)

        if mode == "select_item":
            si = world.get("selectItem") or {}
            items = si.get("items") or []
            if items:
                self._submit_world(world, "world_select_item", {"optionIndex": items[0].get("index", 0)})
            else:
                self._submit_world(world, "world_cancel_ui", {})
            return False

        if mode == "enforce":
            ef = world.get("enforce") or {}
            opts = ef.get("options") or []
            if opts:
                self._submit_world(world, "world_select_enforce", {"optionIndex": opts[0].get("index", 0)})
            else:
                self._submit_world(world, "world_cancel_ui", {})
            return False

        if mode == "camp_recruit":
            actions = [a for a in (world.get("availableWorldActions") or []) if a.get("enabled") is True]
            for command in ("camp_recruit_select", "world_cancel_ui"):
                action = next((a for a in actions if a.get("commandType") == command), None)
                if action is not None:
                    self._submit_world(world, command, action.get("payload"))
                    break
            return False

        if mode == "relic_display":
            display = world.get("relicDisplay")
            if display is None:
                return False
            enabled = [action for action in world.get("availableWorldActions") or [] if action.get("enabled")]
            install = next((action for action in enabled if action["commandType"] == "relic_install"),
                           None) if display.get("emptySlots", 0) > 0 else None
            if install is not None:
                self._submit_world(world, install["commandType"], install["payload"])
            elif any(action["commandType"] == "relic_display_close" for action in enabled):
                self._submit_world(world, "relic_display_close", {})
            return False

        if mode == "camp_anvil":
            self._submit_world(world, "world_cancel_ui", {})
            return False

        if mode == "camp":
            return self._step_camp(world)

        if mode == "field_event_select":
            fes = world.get("fieldEventSelect") or {}
            opts = fes.get("options") or []
            if opts:
                self._submit_world(world, "field_event_choose", {"optionIndex": 0})
            return False

        if mode == "event":
            return self._step_event(world)

        if mode == "select_buttons":
            sb = world.get("selectButtons") or {}
            opts = [o for o in (sb.get("options") or []) if o.get("interactable", True)]
            if opts:
                self._submit_world(world, "select_button_click", {"optionIndex": opts[0]["index"]})
            else:
                self._submit_world(world, "world_cancel_ui", {})
            return False

        if mode == "store":
            return self._step_store(world)

        if mode == "char_stat":
            return self._step_char_stat(world)

        if mode == "overworld":
            return self._step_overworld(world, stage_key)

        if mode == "modal_popup":
            return self._step_modal_popup(world)

        # Fallback for unknown UI with clickable buttons
        fb = world.get("fallbackButtons") or []
        if fb:
            self._submit_world(world, "ui_click_button", {"optionIndex": fb[0]["index"]})
            return False

        time.sleep(0.5)
        return False

    def _step_dialogue(self, world: Dict[str, Any]) -> bool:
        d = world.get("dialogue") or {}
        if d.get("isChoice"):
            choices = d.get("choices") or []
            interactable_choices = [c for c in choices if c.get("interactable", True) is not False]
            if interactable_choices:
                self._submit_world(world, "dialogue_choose", {"optionIndex": interactable_choices[0].get("index", 0)})
            else:
                # Never fall through to dialogue_skip or dialogue_advance when a choice is present but unreadable!
                self._log(
                    {
                        "sceneMode": "dialogue",
                        "commandType": "DIALOGUE_CHOICE_UNREADABLE",
                        "status": "PAUSED_REOBSERVE",
                        "ok": False,
                        "message": "Dialogue signals isChoice=true with no readable interactable ChoiceButton; refusing blind skip/advance.",
                    }
                )
        elif d.get("skipActive"):
            return False
        elif d.get("canSkip"):
            self._submit_world(world, "dialogue_skip", {})
        elif not d.get("nowPrinting"):
            self._submit_world(world, "dialogue_advance", {})
        return False

    def _step_select_skill(self, world: Dict[str, Any]) -> bool:
        ss = world.get("selectSkill") or {}
        opts = [o for o in (ss.get("options") or []) if o.get("interactable", True)]
        if opts:
            self._submit_world(
                world,
                "world_select_skill",
                {
                    "modalSessionId": ss.get("modalSessionId"),
                    "modalRevision": ss.get("modalRevision"),
                    "modalOptionId": opts[0].get("optionId"),
                    "optionIndex": opts[0].get("optionIndex", 0),
                },
            )
        elif ss.get("canCancel"):
            self._submit_world(world, "world_cancel_ui", {})
        return False

    def _step_camp(self, world: Dict[str, Any]) -> bool:
        enabled_actions = {
            a.get("commandType"): a.get("payload")
            for a in (world.get("availableWorldActions") or [])
            if a.get("enabled", True)
        }
        if "camp_recruit" in enabled_actions:
            self._submit_world(world, "camp_recruit", enabled_actions["camp_recruit"])
        elif "camp_enforce" in enabled_actions:
            self._submit_world(world, "camp_enforce", enabled_actions["camp_enforce"])
        elif not self.camp_item_attempted and enabled_actions.keys() & {"camp_use_item", "camp_heal"}:
            self.camp_item_attempted = True
            command = "camp_use_item" if "camp_use_item" in enabled_actions else "camp_heal"
            self._submit_world(world, command, enabled_actions[command])
        elif "camp_leave" in enabled_actions:
            _, result = self._submit_world(world, "camp_leave", enabled_actions["camp_leave"])
            if result.get("ok") is True:
                self.camp_departed = True
                self.camp_walk_heading = None
                self.camp_walk_attempts.clear()
                self.camp_center_tiles_tried.clear()
        return False

    def _step_event(self, world: Dict[str, Any]) -> bool:
        self.events_resolved += 1
        ev = world.get("activeEvent") or {}
        take = next((action for action in world.get("availableWorldActions") or []
                     if action.get("commandType") == "event_take_item" and action.get("enabled") is True
                     and not action.get("blockedReason") and (action.get("payload") or {}).get("itemIndex") == 0), None)
        # Old versions published a pickup for display samples, too. Require a
        # positive input-slot signal on those versions.
        if ev.get("canTakeItem", ev.get("itemSlotCount") == 1) is True and take:
            self._submit_world(world, "event_take_item", take["payload"])
            return False
        if not hasattr(self, "_event_no_effect_opts"):
            self._event_no_effect_opts: Set[Tuple[str, int]] = set()
        ev_sig = f"{ev.get('title')}:{world.get('stateHash')}"
        opts = [
            o for o in (ev.get("optionDetails") or [])
            if o.get("enabled", True) and (ev_sig, o["index"]) not in self._event_no_effect_opts
        ]
        if opts:
            idx = opts[0]["index"]
            code, body = self._submit_world(world, "event_choose", {"optionIndex": idx})
            ver = body.get("verification") or {}
            if code != 200 or not ver.get("effectObserved", True):
                self._event_no_effect_opts.add((ev_sig, idx))
        else:
            self._event_no_effect_opts.clear()
            self._submit_world(world, "event_close", {})
        return False

    def _step_store(self, world: Dict[str, Any]) -> bool:
        sd = world.get("storeDetail") or {}
        if sd.get("subMode") == "menu":
            self._submit_world(world, "store_open_buy", {})
            return False
        gold = sd.get("gold") or 0
        if not hasattr(self, "_tried_store_items"):
            self._tried_store_items: Set[int] = set()
        affordable = [
            it for it in (sd.get("items") or [])
            if not it.get("soldOut")
            and (it.get("price") or 99999) <= gold
            and it["index"] not in self._tried_store_items
        ]
        if affordable:
            idx = affordable[0]["index"]
            self._tried_store_items.add(idx)
            self._submit_world(world, "store_buy_item", {"optionIndex": idx})
        else:
            self._tried_store_items.clear()
            self._submit_world(world, "store_close", {})
        return False

    def _step_char_stat(self, world: Dict[str, Any]) -> bool:
        econ = world.get("economy") or {}
        souls = econ.get("soulstones") or 0
        cs = world.get("charStat") or {}
        party = world.get("party") or []
        for p in party:
            cost = p.get("levelUpSoulCost") or 0
            if cost > 0 and souls >= cost and p["index"] not in getattr(self, "_failed_lvl", set()):
                code, _ = self._submit_world(world, "char_stat_level_up", {"charIndex": p["index"]})
                if code != 200:
                    if not hasattr(self, "_failed_lvl"):
                        self._failed_lvl = set()
                    self._failed_lvl.add(p["index"])
                return False
        if cs.get("canUpgradeMp"):
            self._submit_world(world, "char_stat_upgrade_mp", {})
            return False
        self._submit_world(world, "char_stat_close", {})
        return False

    def _step_overworld(self, world: Dict[str, Any], stage_key: Optional[str]) -> bool:
        ow = world.get("overworld") or {}
        if ow.get("fullMapOpen"):
            unreachable_bosses = {(tile["x"], tile["y"]) for tile in ow.get("visibleTiles") or []
                                 if tile.get("isBossTile") and not tile.get("reachable")}
            actions = [item for item in world.get("availableWorldActions") or [] if item.get("enabled")]
            travel = next((item for item in actions if item["commandType"] == "overworld_map_fast_travel"
                           and (item["payload"]["x"], item["payload"]["y"]) in unreachable_bosses), None)
            if travel is not None:
                self._submit_world(world, travel["commandType"], travel["payload"])
            else:
                self._submit_world(world, "overworld_close_map", {})
            return False
        if _is_camp_field(world):
            self._step_camp_field(world, ow)
            return False
        px, py = ow.get("playerX"), ow.get("playerY")
        if px is not None and py is not None:
            self.visited_tiles.add((px, py))

        # 1a. On first arrival in Stage1_1 overworld, exercise physics-driven directional walk (WASD equivalent) once
        if (world.get("runMeta") or {}).get("stageKey") == "Stage1_1" and not getattr(self, "_verified_directional_walk", False) and (ow.get("visibleTiles") or []):
            self._verified_directional_walk = True
            self._submit_world(world, "overworld_move_direction", {"direction": "D", "durationMs": 350})
            return False

        # Apply the native exit action when available, otherwise approach the boss tile.
        for command in ("overworld_next_stage", "overworld_open_boss_door"):
            exit_action = next((action for action in world.get("availableWorldActions") or []
                                if action.get("commandType") == command and action.get("enabled")), None)
            if exit_action:
                self._submit_world(world, command, exit_action.get("payload") or {})
                return False

        if (world.get("runMeta") or {}).get("bossClear"):
            goals = {
                (tile["x"], tile["y"]) for tile in ow.get("visibleTiles", [])
                if tile.get("isBossTile")
            }
            for action in world.get("availableWorldActions", []):
                if action.get("commandType") != "overworld_move_tile" or not action.get("enabled"):
                    continue
                payload = action.get("payload") or {}
                point = (payload.get("x"), payload.get("y"))
                attempt = (self.last_stage_key, px, py, point)
                if point in goals and attempt != getattr(self, "_last_boss_tile_walk", None):
                    self._last_boss_tile_walk = attempt
                    self._submit_world(world, "overworld_move_tile", payload)
                    return False

        # 2. Use published inventory slots and eligible targets.
        inventory = {item.get("index"): item for item in (world.get("inventory") or [])}
        if self._try_inventory_action(world, inventory):
            return False

        souls = (world.get("economy") or {}).get("soulstones") or 0
        can_lvl = any((p.get("levelUpSoulCost") or 999) <= souls and (p.get("levelUpSoulCost") or 0) > 0 for p in (world.get("party") or []))
        if can_lvl and souls != self.opened_char_stat_at_soul and ow.get("canOpenCharStat"):
            self.opened_char_stat_at_soul = souls
            self._submit_world(world, "open_char_stat", {})
            return False
        return self._explore_field(world, ow, stage_key, inventory, (px, py))

    def _try_inventory_action(self, world, inventory) -> bool:
        """Return whether we attempted a write, including a rejected one."""
        party = {member.get("index"): member for member in (world.get("party") or [])}
        actions = [action for action in (world.get("availableWorldActions") or []) if action.get("enabled")]
        if not hasattr(self, "_equipped_inventory_items"):
            self._equipped_inventory_items: Set[Tuple[Any, Any]] = set()
            self._rejected_inventory_actions: Set[Tuple[Any, ...]] = set()

        def replaces_equipment(action: Dict[str, Any]) -> bool:
            payload = action.get("payload") or {}
            member = party.get(payload.get("charIndex")) or {}
            return any(e.get("index") == payload.get("equipSlot") for e in (member.get("equips") or []))

        gear_choices = sorted(
            (action for action in actions if action.get("commandType") == "equip_inventory_item"),
            key=replaces_equipment,
        )
        for action in gear_choices + [a for a in actions if a.get("commandType") == "use_inventory_item"]:
            command = action["commandType"]
            payload = action.get("payload") or {}
            item = inventory.get(payload.get("itemIndex"))
            if not item or not item.get("identified"):
                continue
            item_key = item.get("key") or item.get("name") or ""
            item_id = (payload.get("itemIndex"), item_key)
            attempt = (command, *item_id, payload.get("charIndex"), payload.get("equipSlot"))
            if attempt in self._rejected_inventory_actions:
                continue
            if command == "equip_inventory_item":
                if item_id in self._equipped_inventory_items:
                    continue
            elif "Book" not in item_key and "Skill" not in item_key:
                continue
            code, body = self._submit_world(world, command, payload)
            if body.get("ok") and command == "equip_inventory_item":
                self._equipped_inventory_items.add(item_id)
            elif 400 <= code < 500 and body.get("status") != "OUTCOME_UNKNOWN" and body.get("errorCode") not in AMBIGUOUS_ERROR_CODES:
                self._rejected_inventory_actions.add(attempt)
            return True
        return False

    def _explore_field(self, world, ow, stage_key, inventory, position) -> bool:
        # Interact with nearest reachable unused non-boss interactable (skip reusable TeleportTile),
        #    or walk onto unvisited Monster/MiniBoss/Event tiles.
        if not hasattr(self, "_blocked_tiles"):
            self._blocked_tiles: Set[Tuple[int, int]] = set()
        tiles = ow.get("visibleTiles") or []
        has_key = any(item.get("key") == "Item_Key" and (item.get("stackCount") or 0) > 0
                      for item in inventory.values())
        interactables = [
            t for t in tiles
            if t.get("reachable") and t.get("hasInteractable") and not t.get("interactableUsed")
            and t.get("tileType") != "TeleportTile"
            and (has_key or not t.get("requiresKey") or t.get("guardedByMonster"))
            and (t["x"], t["y"]) not in self.interacted_tiles
            and (t["x"], t["y"]) not in self._blocked_tiles
        ]
        if interactables:
            interactables.sort(key=lambda t: (1 if t.get("isBossTile") else 0, t.get("distance", 99)))
            t = interactables[0]
            code, body = self._submit_world(world, "overworld_interact_tile", {"x": t["x"], "y": t["y"]})
            msg = str(body.get("message") or "")
            if self._tile_blocked(code, body):
                self._blocked_tiles.add((t["x"], t["y"]))
            elif "INTERACTED_" in msg or "BOSS_ENTER" in msg or (
                body.get("ok") and (body.get("worldSnapshot") or {}).get("sceneMode") in ("store", "event")
            ):
                self.interacted_tiles.add((t["x"], t["y"]))
            return False

        # Monster / BlockEvent / Treasure / Store / Event tiles trigger encounter when walked onto via PlayerCollider/UpdateMove()
        encounters = [
            t for t in tiles
            if t.get("reachable") and t.get("walkable")
            and not t.get("isBossTile")
            and (t["x"], t["y"]) not in self.visited_tiles
            and (t["x"], t["y"]) not in self._blocked_tiles
            and t.get("tileType") in ("Monster", "BlockEvent", "Treasure", "Store", "Event")
            and (t["x"], t["y"]) not in self.interacted_tiles
        ]
        if encounters:
            encounters.sort(key=lambda t: t.get("distance", 99))
            t = encounters[0]
            code, body = self._submit_world(world, "overworld_move_tile", {"x": t["x"], "y": t["y"]})
            if self._tile_blocked(code, body):
                self._blocked_tiles.add((t["x"], t["y"]))
            elif body.get("ok") and (body.get("worldSnapshot") or {}).get("sceneMode") == "store":
                self.interacted_tiles.add((t["x"], t["y"]))
            return False

        boss_tiles = [
            t for t in tiles
            if t.get("reachable") and t.get("isBossTile")
            and not ow.get("clearMap")
            and not (world.get("runMeta") or {}).get("bossClear")
            and (t["x"], t["y"]) not in self._blocked_tiles
        ]
        if boss_tiles:
            t = boss_tiles[0]
            code, body = self._submit_world(world, "overworld_interact_tile", {"x": t["x"], "y": t["y"]})
            if self._tile_blocked(code, body):
                self._blocked_tiles.add((t["x"], t["y"]))
            return False

        if (stage_key and stage_key not in self.boss_map_attempts and not (world.get("runMeta") or {}).get("bossClear")
                and any(t.get("isBossTile") and not t.get("reachable") for t in tiles)
                and any(a.get("commandType") == "overworld_open_map" and a.get("enabled")
                        for a in world.get("availableWorldActions") or [])):
            self.boss_map_attempts.add(stage_key)
            self._submit_world(world, "overworld_open_map", {})
            return False

        # Explore nearest unvisited revealed walkable tile (frontier expansion)
        walkables = [
            t for t in tiles
            if t.get("reachable") and t.get("walkable")
            and (t["x"], t["y"]) not in self.visited_tiles
            and (t["x"], t["y"]) not in self._blocked_tiles
        ]
        if walkables:
            walkables.sort(key=lambda t: (t.get("distance", 99), 0 if not t.get("open") else 1))
            t = walkables[0]
            code, body = self._submit_world(world, "overworld_move_tile", {"x": t["x"], "y": t["y"]})
            if self._tile_blocked(code, body):
                self._blocked_tiles.add((t["x"], t["y"]))
            return False

        # Fallback: revisit furthest revealed tile to refresh sight
        any_walk = [
            t for t in tiles
            if t.get("reachable") and t.get("walkable")
            and (t["x"], t["y"]) != position
            and (t["x"], t["y"]) not in self._blocked_tiles
        ]
        if any_walk:
            any_walk.sort(key=lambda t: -t.get("distance", 0))
            t = any_walk[0]
            code, body = self._submit_world(world, "overworld_move_tile", {"x": t["x"], "y": t["y"]})
            if self._tile_blocked(code, body):
                self._blocked_tiles.add((t["x"], t["y"]))
            return False

        # Other field scenes without hex tiles.
        fobjs = [fo for fo in (world.get("fieldObjects") or []) if not fo.get("used")]
        if fobjs and not tiles:
            fobjs.sort(key=lambda fo: (0 if "Camp" in (fo.get("name") or "") else 1, fo.get("index", 0)))
            self._submit_world(world, "field_interact_object", {"optionIndex": fobjs[0]["index"]})
            return False

        time.sleep(0.5)
        return False

    @staticmethod
    def _tile_blocked(code, body) -> bool:
        return code == 409 and body.get("errorCode") in (
            "PATH_BLOCKED_BY_COLLISION", "LOCOMOTION_TARGET_NOT_REACHED",
        )

    def _step_modal_popup(self, world: Dict[str, Any]) -> bool:
        popup = world.get("activeUiType")
        if popup == "UI_Camp":
            self.camp_item_attempted = True
        if popup in ("UI_Camp", "UI_EnforceComplete", "PassiveUnlock"):
            close = next((a for a in world.get("availableWorldActions") or []
                          if a.get("commandType") == "world_cancel_ui" and a.get("enabled")), None)
            if close is not None:
                self._submit_world(world, close["commandType"], close.get("payload"))
            return False
        fb = world.get("fallbackButtons") or []
        if fb:
            self._submit_world(world, "ui_click_button", {"optionIndex": fb[0]["index"]})
        else:
            self._submit_world(world, "world_cancel_ui", {})
        return False

    def _resume_mismatch(self, world: Dict[str, Any]) -> Optional[str]:
        if not self.resume_stage or self.resume_verified:
            return None
        mode = world.get("sceneMode")
        if mode in ("intro", "title", "save_select", "keep_playing"):
            return None
        stage = (world.get("overworld") or {}).get("stageKey") or (world.get("runMeta") or {}).get("stageKey")
        party = {member.get("key") for member in world.get("party") or []}
        if mode == "overworld" and stage == self.resume_stage and (not self.resume_party or party == self.resume_party):
            self.resume_verified = True
            return None
        return f"Expected stage {self.resume_stage} and party {sorted(self.resume_party)}, observed {mode}/{stage} {sorted(key for key in party if key)}"

    def run(self) -> Dict[str, Any]:
        # Start fresh evidence log for this run so metrics & records reflect a single clean run.
        with open(self.evidence_path, "w", encoding="utf-8"):
            pass
        t0 = time.time()
        terminated_normally = False
        stop_reason = "MAX_STEPS_REACHED"

        for i in range(1, self.max_steps + 1):
            self.step_num = i
            try:
                world, read_ms = self._timed_world_snapshot()
                self._last_read_ms = read_ms
            except Exception as exc:
                self._record_ambiguous_retry("POLL_ERROR")
                self._log({"sceneMode": "error", "commandType": "POLL_ERROR", "message": str(exc)})
                time.sleep(1.0)
                continue

            mode = world.get("sceneMode")
            unity_scene = world.get("unitySceneName") or ""
            ow_meta = world.get("overworld") or {}
            waiting_for_camp = self.camp_transition_deadline is not None
            if not waiting_for_camp and (mode in ("battle_ending", "field_loading") or
                                         (mode == "unknown" and unity_scene in ("IntroScene", "Load", ""))):
                self._record_ambiguous_retry(f"TRANSITION_WAIT:{mode}:{unity_scene}")
                time.sleep(0.5)
                continue
            resume_mismatch = self._resume_mismatch(world)
            if resume_mismatch:
                stop_reason = "RESUME_TARGET_MISMATCH"
                self._log({"sceneMode": mode, "commandType": stop_reason, "message": resume_mismatch})
                break
            if (not waiting_for_camp and mode == "overworld" and ow_meta.get("movementLocked")
                    and not ow_meta.get("fullMapOpen") and not _is_camp_field(world)):
                self._record_ambiguous_retry(f"MOVEMENT_LOCKED:{ow_meta.get('movementLockSource')}")
                time.sleep(0.4)
                continue
            sh = f"{mode}:{world.get('stateHash')}"
            if mode == "dialogue":
                sh += f":{(world.get('dialogue') or {}).get('text')}"
            if not waiting_for_camp and sh == self.stuck_hash and mode != "battle":
                self.stuck_count += 1
                if self.stuck_count >= 12:
                    stop_reason = f"STUCK_IN_{mode}"
                    self._log({"sceneMode": mode, "commandType": "STUCK_ABORT", "message": f"No state change for 12 steps in {mode}"})
                    break
            else:
                self.stuck_hash = sh
                self.stuck_count = 0

            try:
                if mode == "battle" and not waiting_for_camp:
                    if not self.in_battle_before:
                        self.battles_started += 1
                        self.in_battle_before = True
                    self._step_battle()
                else:
                    self.in_battle_before = False
                    done = self._step_world(world)
                    if done:
                        terminated_normally = True
                        stop_reason = "RUN_RESULT_REACHED"
                        break
            except CampNavigationStop as exc:
                stop_reason = "CAMP_NAVIGATION_STOPPED"
                self._log({"sceneMode": mode, "commandType": stop_reason, "message": str(exc)})
                break
            except UnresolvedActionStop as exc:
                stop_reason = exc.reason
                self._log({
                    "sceneMode": mode, "commandType": "UNRESOLVED_ACTION_STOP", "message": str(exc),
                    "commandId": exc.result.get("commandId"), "actionCommandType": exc.result.get("commandType"),
                    "status": exc.result.get("status"), "errorCode": exc.result.get("errorCode"),
                })
                break

            time.sleep(self.step_delay_s)

        telemetry = {
            "stateReadLatencyMs": {
                "all": _summarize_ms(self.state_read_ms),
                "worldSnapshot": _summarize_ms(self.world_read_ms),
                "decisionSnapshot": _summarize_ms(self.battle_read_ms),
            },
            "actionExecutionLatencyMs": {
                "all": _summarize_ms(self.action_exec_ms),
                "battle": _summarize_ms(self.battle_action_exec_ms),
                "world": _summarize_ms(self.world_action_exec_ms),
            },
            "interDecisionIntervalMs": _summarize_ms(self.inter_decision_ms),
            "decisionsPerBattle": list(self.battle_decisions.values()),
            "ambiguousStateRetries": {
                "total": self.ambiguous_state_retries,
                "byReason": self.ambiguous_retry_breakdown,
            },
        }
        telemetry_path = self.evidence_path + ".telemetry.json"
        with open(telemetry_path, "w", encoding="utf-8") as tf:
            json.dump(telemetry, tf, ensure_ascii=False, indent=2)

        return {
            "terminatedNormally": terminated_normally,
            "stopReason": stop_reason,
            "steps": self.step_num,
            "elapsedSeconds": round(time.time() - t0, 1),
            "battlesStarted": self.battles_started,
            "rewardsClaimed": self.rewards_claimed,
            "eventsResolved": self.events_resolved,
            "stagesSeen": self.stages_seen,
            "sceneModesSeen": self.scene_modes_seen,
            "evidencePath": self.evidence_path,
            "telemetryPath": telemetry_path,
            "telemetry": telemetry,
        }


def main() -> None:
    parser = argparse.ArgumentParser(description="Autonomous E2E Verification Agent for ChronoArkGameBridge")
    parser.add_argument("--base-url", default="http://127.0.0.1:18765")
    parser.add_argument("--slot", type=int, default=None, help="Save slot index to load from title screen (0/1/2)")
    parser.add_argument("--max-steps", type=int, default=600)
    parser.add_argument("--resume-stage", help="Require this stage before performing any gameplay action")
    parser.add_argument("--resume-party", nargs="+", default=(), help="Require these character keys on resume")
    parser.add_argument("--evidence", default="e2e_run_evidence.jsonl")
    args = parser.parse_args()
    if args.resume_party and not args.resume_stage:
        parser.error("--resume-party requires --resume-stage")

    client = GameBridgeClient(base_url=args.base_url)
    agent = SimpleExternalAgent(
        client=client,
        evidence_path=args.evidence,
        target_save_slot=args.slot,
        max_steps=args.max_steps,
        resume_stage=args.resume_stage,
        resume_party=tuple(args.resume_party),
    )
    summary = agent.run()
    print("\n=== E2E SUMMARY ===")
    print(json.dumps(summary, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
