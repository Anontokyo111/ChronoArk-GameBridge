"""Run standard-library regressions, preserving test identities and skip counts."""
import json
import os
from pathlib import Path
import sys
import tempfile
import time
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))


class Report(unittest.TextTestResult):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.passed = []

    def addSuccess(self, test):
        super().addSuccess(test)
        self.passed.append(test.id())


def main():
    os.chdir(ROOT)
    output = Path(sys.argv[1])
    suite = unittest.defaultTestLoader.discover(str(ROOT))
    start = time.monotonic()
    # Offline mocks must never pick up the running player's grant or journal.
    with tempfile.TemporaryDirectory() as root, patch.dict(os.environ, LOCALAPPDATA=root):
        result = unittest.TextTestRunner(verbosity=2, resultclass=Report).run(suite)
    passed = sorted(result.passed)
    required = {"test_real_csharp_receipts_match_python_schema",
                "test_csharp_settlement_contract_matches_governance"}
    missing = sorted(required - {name.split(".")[-1] for name in passed})
    report = dict(tests=result.testsRun, passed=passed, missing=missing,
                  skipped=[(case.id(), why) for case, why in result.skipped],
                  failures=[case.id() for case, _ in result.failures + result.errors],
                  seconds=round(time.monotonic() - start, 3))
    output.write_text(json.dumps(report, indent=2), encoding="utf8")
    if missing or len(passed) < 234 or len(set(passed)) != result.testsRun or not result.wasSuccessful():
        raise SystemExit("Verification requires at least 234 unique passing tests and both parity checks")


if __name__ == "__main__":
    main()
