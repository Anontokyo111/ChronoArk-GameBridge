"""离线单元测试：验证 read_state.py 对各类快照和异常场景的处理。"""

import json
import tempfile
import time
import unittest
from pathlib import Path

import read_state


class ReadStateOfflineTests(unittest.TestCase):
    def _now_ms(self) -> int:
        return int(time.time() * 1000)

    def test_battle_snapshot_formatting(self) -> None:
        sample = {
            "schemaVersion": 1,
            "gameBuild": "24139319",
            "sessionId": "sess-001",
            "battleId": "battle-001",
            "sequence": 12,
            "timestamp": self._now_ms(),
            "status": "battle",
            "inBattle": True,
            "battleEnded": False,
            "turn": 2,
            "phase": {
                "actionWindow": True,
                "delayWait": False,
                "targetSelecting": False,
                "cantTurnEnd": False,
                "nowEndedTurn": False,
                "hasSelectedSkill": False,
            },
            "mana": {"current": 3, "maximum": 4},
            "turnActions": {"canEndTurn": True, "waitCount": 1, "discardCount": 1},
            "deck": {
                "remainingCount": 3,
                "usedDeckCount": 1,
                "remainingCards": [
                    {"key": "S_Azar_1", "name": "剑气", "owner": "阿扎尔", "count": 2},
                    {"key": "S_Azar_2", "name": "防卫", "owner": "阿扎尔", "count": 1},
                ],
            },
            "allies": [
                {
                    "id": "ally_1",
                    "name": "阿扎尔",
                    "hp": 22,
                    "maxHP": 26,
                    "shield": 5,
                    "dead": False,
                    "buffs": [{"name": "幻影剑", "stacks": 2, "debuff": False}],
                }
            ],
            "enemies": [
                {
                    "id": "enemy_1",
                    "name": "扭曲怪",
                    "hp": 40,
                    "maxHP": 40,
                    "shield": 0,
                    "dead": False,
                    "buffs": [{"name": "流血", "stacks": 1, "debuff": True}],
                    "queuedActions": [
                        {
                            "castSpeed": 2,
                        }
                    ],
                }
            ],
            "hand": [
                {
                    "instanceId": 1,
                    "handIndex": 0,
                    "key": "S_Azar_0",
                    "name": "幻影剑击",
                    "owner": "阿扎尔",
                    "baseCost": 1,
                    "instanceCost": 1,
                    "displayedCost": 1,
                    "masked": False,
                },
                {
                    "instanceId": 2,
                    "handIndex": 1,
                    "key": "S_Azar_0",
                    "name": "幻影剑击",
                    "owner": "阿扎尔",
                    "baseCost": 1,
                    "instanceCost": 0,
                    "displayedCost": 0,
                    "masked": False,
                },
            ],
        }

        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "state.json"
            path.write_text(json.dumps(sample, ensure_ascii=False), encoding="utf-8")
            loaded = read_state.read_state(path)
            rendered = read_state.describe_state(loaded)

        self.assertIn("inBattle=True", rendered)
        self.assertIn("法力: 3/4", rendered)
        self.assertIn("等待次数=1 | 换牌次数=1", rendered)
        self.assertIn("剩余 3 张 (弃牌堆 1 张)", rendered)
        self.assertIn("剑气(阿扎尔)x2", rendered)
        self.assertIn("阿扎尔 | HP 22/26 护盾:5", rendered)
        self.assertIn("行动倒计时:2", rendered)
        self.assertIn("(id=1) 幻影剑击", rendered)
        self.assertIn("(id=2) 幻影剑击", rendered)

    def test_outside_and_ended_snapshots(self) -> None:
        sample = {
            "schemaVersion": 1,
            "gameBuild": "24139319",
            "sessionId": "sess-001",
            "battleId": None,
            "sequence": 13,
            "timestamp": self._now_ms(),
            "status": "outside",
            "inBattle": False,
            "battleEnded": False,
            "turn": None,
            "phase": None,
            "mana": None,
            "allies": [],
            "enemies": [],
            "hand": [],
        }
        rendered = read_state.describe_state(sample)
        self.assertIn("status=outside", rendered)
        self.assertIn("inBattle=False", rendered)
        self.assertNotIn("手牌", rendered)

    def test_stale_snapshot_warning(self) -> None:
        sample = {
            "schemaVersion": 1,
            "sequence": 1,
            "timestamp": self._now_ms() - 10_000,
            "status": "outside",
            "inBattle": False,
            "battleEnded": False,
            "turn": None,
        }
        rendered = read_state.describe_state(sample, stale_seconds=5.0)
        self.assertIn("快照已过期", rendered)

    def test_invalid_schema_version_raises(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "state.json"
            path.write_text(json.dumps({"schemaVersion": 99}), encoding="utf-8")
            with self.assertRaises(ValueError):
                read_state.read_state(path)


if __name__ == "__main__":
    unittest.main()
