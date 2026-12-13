"""Task 006 §2, TASK 006-HF, & TASK 006-HF2 (Round 3 Audit Closure) Tests.

Covers:
- Item 1: Scoped reconciliation (reconciliation_epoch + command_id + evidence_source +
  strict exact-type booleans/strings + read_error fail-closed).
- Item 2: Sticky pending unknown outcome (late STALE_STATE, invalid result, approval
  cancel, clear_safe_stop never overwrite/clear it) + threading.Barrier concurrency tests.
- Item 4: Explicit bound request fields (including commandId & timeoutMs) with 0 HTTP on
  mismatch; test clock injected only at GovernanceGate construction (separated from prod time).
"""

import os
from pathlib import Path
import re
import unittest
from unittest.mock import patch
import bridge_client
import governance

# Keep the original unittest discovery entry point. The domain modules are not discovered twice.
from tests.governance_gate import GovernanceGateTests
from tests.governance_receipts import PartyMpReceiptTests, EndgameReceiptTests, SettlementReceiptTests
from tests.governance_transport import CommandHttpTimeoutTests, BridgeClientGovernanceIntegrationTests
from tests.governance_reconcile import ReconciliationHttpTests
from tests.governance_world import WorldSettlementHttpTests


class WorldSettlementSourceParityTests(unittest.TestCase):
    def test_csharp_settlement_contract_matches_governance(self):
        sources = {
            str(path): path.read_text(encoding="utf-8-sig")
            for path in (Path(__file__).resolve().parent / "src").rglob("*.cs")
        }
        self.assertTrue(sources, "No production C# sources found")
        unsafe_sources = sorted(
            name for name, source in sources.items()
            if re.search(r"\bimmediateConfirm\s*:\s*true\b", source)
        )
        self.assertEqual(unsafe_sources, [], "Immediate confirmation bypasses settlement")

        expected = sorted(
            (command, kind) for command, kinds in governance._WORLD_ACTION_SETTLEMENT_EVIDENCE.items()
            for kind in kinds
        )
        # Portable CI reads the explicit contract rows. Full runs also exercise
        # the compiled table and validate its keys against registered routes.
        policy = next(key for key in sources if Path(key).name == "WorldEvidencePolicy.cs")
        table = sources.pop(policy)
        rows = re.findall(r'^\s*\{ "([a-z0-9_]+)", new\[\] \{ ([^}]+) \} \}', table, re.M)
        pairs = sorted((command, kind) for command, values in rows
                       for kind in re.findall(r'"([A-Z0-9_]+)"', values))
        self.assertEqual(pairs, expected, "C# command-to-evidence bindings drifted")
        if os.environ.get("CHRONOARK_WORLD_PARITY_PATH"):
            lines = Path(os.environ["CHRONOARK_WORLD_PARITY_PATH"]).read_text(encoding="utf-8-sig").splitlines()
            self.assertEqual(sorted(tuple(line.split("\t")) for line in lines), expected)
        csharp = "\n".join(sources.values())
        missing_evidence = sorted(
            (command, evidence)
            for command, evidence_types in governance._WORLD_ACTION_SETTLEMENT_EVIDENCE.items()
            for evidence in evidence_types
            if f'"{evidence}"' not in csharp
        )
        self.assertEqual(missing_evidence, [], "Governance evidence has no C# producer string")


class OverworldGateProjectionTests(unittest.TestCase):
    def test_gate_diagnostics_stay_in_raw_snapshot_and_out_of_delta(self):
        before = {"sceneMode": "overworld", "stateHash": "same", "overworld": {"mapReady": True}}
        diagnostics = {"gates": {"camera_settled": False}, "failedGates": []}
        after = dict(before, overworld=dict(before["overworld"], **diagnostics))
        client = bridge_client.GameBridgeClient()
        with patch.object(client, "_request_json", side_effect=[(200, before), (200, after), (200, after)]):
            full = client.agent_observation("world")
            delta = client.agent_observation("world", since=full["revision"])
            self.assertEqual(client.world_snapshot()["overworld"]["gates"], diagnostics["gates"])
        self.assertEqual(delta["revision"], full["revision"])
        self.assertEqual(delta["changed"], {})
        self.assertEqual(bridge_client.compact_decision_view(after)["map"], before["overworld"])
        self.assertEqual(after["overworld"]["failedGates"], diagnostics["failedGates"])


if __name__ == "__main__":
    unittest.main()
