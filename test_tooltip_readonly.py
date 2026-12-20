"""Guard the read-only native tooltip boundary without starting Unity."""

import re
import unittest
from pathlib import Path


class TooltipReadOnlyTests(unittest.TestCase):
    def test_reads_matching_panels_without_rendering_live_instances(self):
        source = (Path(__file__).parent / "src" / "Protocol" / "PlayerTooltip.cs").read_text(encoding="utf-8-sig")
        code = re.sub(r"//[^\n]*|/\*.*?\*/", "", source, flags=re.DOTALL)

        # Both native calls can dispatch extension logic on live skill / buff objects.
        self.assertNotRegex(code, r"\b(?:Input|BuffDes|Instantiate)\s*\(")
        self.assertRegex(
            code, r"ReferenceEquals\(tip\.Values\.SkillData, skill\)\s*\? tip : null",
        )
        self.assertRegex(code, r"ReferenceEquals\(icon\.MyBuff, buff\)\s*&&")
        self.assertIn("ToolTipWindow.TooltipParant", code)
        self.assertNotIn("tip.transform.parent", code)
        self.assertIn("open ? tip.Desc.text : buff.BuffData.Description", code)
        self.assertIn('var text = Plain(skill.MySkill.Description)', code)
        self.assertIn('return PassiveSkill(skill, row.name, null)', code)
        self.assertIn('return PassiveSkill(skill, name, hand)', code)
        self.assertIn('buff == null || buff.Hide', code)
        self.assertNotRegex(code, r"\bnew\s+(?:GameDataEditor\.)?GDE(?:Buff|SkillExtended)Data\s*\(")
