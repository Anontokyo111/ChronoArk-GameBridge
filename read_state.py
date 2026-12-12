"""Chrono Ark 最小只读状态读取器（仅使用 Python 标准库）。"""

import argparse
import json
import os
from pathlib import Path
import sys
import time
from typing import Any, Dict, List, Optional


SUPPORTED_SCHEMA_VERSION = 1


def default_state_path() -> Path:
    local_app_data = os.environ.get("LOCALAPPDATA", ".")
    return Path(local_app_data) / "ChronoArkGameBridge" / "state.json"


def read_state(path: Path) -> Dict[str, Any]:
    with path.open("r", encoding="utf-8") as stream:
        state = json.load(stream)
    if not isinstance(state, dict):
        raise ValueError("state.json 根节点不是 JSON 对象")
    if state.get("schemaVersion") != SUPPORTED_SCHEMA_VERSION:
        raise ValueError(f"不支持的 schemaVersion: {state.get('schemaVersion')}")
    return state


def format_buffs(buffs: Optional[List[Dict[str, Any]]]) -> str:
    if not buffs:
        return "无"
    parts = []
    for b in buffs:
        tag = "[D]" if b.get("debuff") else "[B]"
        parts.append(f"{tag}{b.get('name', '?')}x{b.get('stacks', 0)}")
    return ", ".join(parts)


def format_actor(actor: Dict[str, Any], show_actions: bool = False) -> str:
    name = actor.get("name") or "未知"
    hp = actor.get("hp")
    max_hp = actor.get("maxHP")
    shield = actor.get("shield")
    hp_text = f"{hp}/{max_hp}" if hp is not None and max_hp is not None else "隐藏"
    shield_text = f" 护盾:{shield}" if shield not in (None, 0) else ""
    dead_text = " [阵亡]" if actor.get("dead") else ""
    buff_text = format_buffs(actor.get("buffs"))
    line = f"  - {name}{dead_text} | HP {hp_text}{shield_text} | 状态: {buff_text}"

    if show_actions:
        actions = actor.get("queuedActions") or []
        if actions:
            act_parts = [f"行动倒计时:{act.get('castSpeedDisplay') or act.get('castSpeed')}" for act in actions]
            line += " | 队列: " + ", ".join(act_parts)
    return line


def format_card(card: Dict[str, Any]) -> str:
    idx = card.get("handIndex")
    inst_id = card.get("instanceId")
    if card.get("masked"):
        return f"  - [{idx}] (id={inst_id}) <隐藏/未就绪卡牌>"
    name = card.get("name") or "未知"
    key = card.get("key") or "-"
    owner = card.get("owner") or "未知"
    disp = card.get("displayedCost")
    inst_cost = card.get("instanceCost")
    base_cost = card.get("baseCost")
    cost_text = f"{disp}" if disp is not None else f"{inst_cost}"
    if base_cost is not None and str(base_cost) != cost_text:
        cost_text = f"{cost_text}(基础:{base_cost})"
    return f"  - [{idx}] (id={inst_id}) {name} [{key}] | 所属:{owner} | 费用:{cost_text}"


def describe_state(state: Dict[str, Any], stale_seconds: float = 5.0) -> str:
    ts = state.get("timestamp")
    age = (time.time() - ts / 1000.0) if isinstance(ts, (int, float)) else None
    status = state.get("status", "unknown")
    seq = state.get("sequence")
    in_battle = state.get("inBattle")
    battle_ended = state.get("battleEnded")
    turn = state.get("turn")

    header = (
        f"[seq={seq}] status={status} | inBattle={in_battle} | "
        f"battleEnded={battle_ended} | turn={turn}"
    )
    if age is not None and age > stale_seconds:
        header += f" | 警告: 快照已过期 {age:.1f}s"

    lines = [header]
    if not in_battle or status != "battle":
        return "\n".join(lines)

    phase = state.get("phase") or {}
    lines.append(
        "阶段: "
        f"actionWindow={phase.get('actionWindow')} "
        f"delayWait={phase.get('delayWait')} "
        f"targetSelecting={phase.get('targetSelecting')} "
        f"cantTurnEnd={phase.get('cantTurnEnd')} "
        f"nowEndedTurn={phase.get('nowEndedTurn')}"
    )

    mana = state.get("mana") or {}
    lines.append(f"法力: {mana.get('current')}/{mana.get('maximum')} (基础上限)")

    actions = state.get("turnActions")
    if actions:
        lines.append(
            f"回合操作: 可结束回合={actions.get('canEndTurn')} "
            f"| 等待次数={actions.get('waitCount')} "
            f"| 换牌次数={actions.get('discardCount')}"
        )

    deck = state.get("deck")
    if deck:
        rem = deck.get("remainingCards") or []
        rem_text = ", ".join(
            f"{c.get('name', '?')}({c.get('owner', '?')})x{c.get('count', 1)}"
            for c in rem
        ) or "空"
        lines.append(
            f"牌库: 剩余 {deck.get('remainingCount')} 张 (弃牌堆 {deck.get('usedDeckCount')} 张) "
            f"| 剩余牌表(无序): {rem_text}"
        )

    lines.append("玩家角色:")
    allies = state.get("allies") or []
    lines.extend(format_actor(a) for a in allies) if allies else lines.append("  (无)")

    lines.append("敌人:")
    enemies = state.get("enemies") or []
    lines.extend(format_actor(e, show_actions=True) for e in enemies) if enemies else lines.append("  (无)")

    lines.append(f"手牌 ({len(state.get('hand') or [])}):")
    hand = state.get("hand") or []
    lines.extend(format_card(c) for c in hand) if hand else lines.append("  (无)")

    return "\n".join(lines)


def main() -> int:
    parser = argparse.ArgumentParser(description="读取 Chrono Ark 只读战斗状态 JSON。")
    parser.add_argument(
        "path",
        nargs="?",
        type=Path,
        default=default_state_path(),
        help="state.json 路径（默认：%LOCALAPPDATA%\\ChronoArkGameBridge\\state.json）",
    )
    parser.add_argument(
        "--watch",
        action="store_true",
        help="持续监听 state.json 更新并打印变化",
    )
    parser.add_argument(
        "--interval",
        type=float,
        default=0.25,
        help="--watch 模式下的轮询间隔秒数（默认 0.25）",
    )
    parser.add_argument(
        "--stale-seconds",
        type=float,
        default=5.0,
        help="超过该秒数视为快照过期（默认 5.0）",
    )
    parser.add_argument(
        "--raw",
        action="store_true",
        help="直接输出格式化后的原始 JSON",
    )
    args = parser.parse_args()

    last_marker = None
    while True:
        try:
            state = read_state(args.path)
            ts = state.get("timestamp")
            is_stale = isinstance(ts, (int, float)) and (time.time() - ts / 1000.0 > args.stale_seconds)
            marker = (state.get("sessionId"), state.get("sequence"), is_stale)
            if marker != last_marker:
                if args.raw:
                    print(json.dumps(state, ensure_ascii=False, indent=2), flush=True)
                else:
                    print(describe_state(state, stale_seconds=args.stale_seconds), flush=True)
                    print("-" * 60, flush=True)
                last_marker = marker
        except (OSError, ValueError, KeyError, TypeError) as exc:
            err_marker = ("error", str(exc))
            if err_marker != last_marker:
                print(f"快照暂不可用: {exc}", file=sys.stderr, flush=True)
                last_marker = err_marker
            if not args.watch:
                return 1

        if not args.watch:
            return 0
        time.sleep(max(0.05, args.interval))


if __name__ == "__main__":
    try:
        sys.exit(main())
    except KeyboardInterrupt:
        sys.exit(0)
