"""Exercise verification against synthetic tests only."""
import io
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from tools import verify_python


class VerifyPythonTests(unittest.TestCase):
    def run_fixture(self, *flags, env=None, count=234, omit=None, duplicate=False):
        names = ["test_real_csharp_receipts_match_python_schema",
                 "test_csharp_settlement_contract_matches_governance"]
        if omit is not None:
            names[omit] = "test_other"
        names.extend(f"test_case_{i}" for i in range(count - 2))
        if duplicate:
            names[-1] = names[-2]
        names.append("test_wpf_controls")
        seen = []
        suite = unittest.TestSuite()
        for name in names:
            identity = "fixture.Sample." + name
            case = unittest.FunctionTestCase(lambda key=identity: seen.append(key))
            case.id = lambda key=identity: key
            suite.addTest(case)

        with tempfile.TemporaryDirectory() as tmp, patch.dict(os.environ), \
                patch.object(unittest.defaultTestLoader, "discover", return_value=unittest.TestSuite([suite])), \
                patch("os.chdir"), patch("sys.stderr", new=io.StringIO()):
            os.environ.pop("GB_HEADLESS", None)
            if env is not None:
                os.environ["GB_HEADLESS"] = env
            path = Path(tmp) / "report.json"
            verify_python.main([str(path), *flags])
            report = json.loads(path.read_text(encoding="utf8"))
        self.assertEqual(report["passed"], sorted(seen))
        self.assertEqual(report["tests"], len(seen))
        for key in ("missing", "skipped", "failures"):
            self.assertEqual(report[key], [])
        self.assertGreaterEqual(report["seconds"], 0)
        return report

    def test_headless_flag_and_environment(self):
        for flags, env in [(("--headless",), None), ((), "1")]:
            with self.subTest(flags=flags, env=env):
                report = self.run_fixture(*flags, env=env)
                self.assertIs(report["headless"], True)
                self.assertEqual(report["excluded_gui_tests"], ["fixture.Sample.test_wpf_controls"])
                self.assertEqual(report["tests"], 234)
                self.assertNotIn("fixture.Sample.test_wpf_controls", report["passed"])

    def test_default_includes_entire_fixture(self):
        for env in (None, "0"):
            with self.subTest(env=env):
                report = self.run_fixture(env=env)
                self.assertEqual(report["tests"], 235)
                self.assertIn("fixture.Sample.test_wpf_controls", report["passed"])
                self.assertNotIn("headless", report)
                self.assertNotIn("excluded_gui_tests", report)

    def test_headless_keeps_both_parity_checks_and_unique_pass_gate(self):
        for options in (dict(omit=0), dict(omit=1), dict(count=233), dict(duplicate=True)):
            with self.subTest(options=options), self.assertRaisesRegex(SystemExit, "234 unique"):
                self.run_fixture("--headless", **options)
