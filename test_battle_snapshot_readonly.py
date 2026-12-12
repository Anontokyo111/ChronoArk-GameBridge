"""Guard against cost getters that write to live countdown skills."""

import re
import unittest
from pathlib import Path


class BattleCostReadTests(unittest.TestCase):
    def test_observation_paths_do_not_call_mutating_cost_getters(self):
        root = Path(__file__).resolve().parent / "src" / "Battle"
        for filename in ("GameStateReader.cs", "ActionEnumerator.cs"):
            with self.subTest(filename=filename):
                source = (root / filename).read_text(encoding="utf-8-sig")
                code = re.sub(r"//[^\n]*|/\*.*?\*/", "", source, flags=re.S)
                self.assertNotRegex(code, r"\.AP_OverloadViewOnly\b")
                # Skill.AP writes the same cache. BattleTeam.AP is safe to read.
                for variable in set(re.findall(r"\bSkill\s+(\w+)", code)):
                    self.assertNotRegex(code, rf"\b{re.escape(variable)}\s*\.\s*AP\b")
