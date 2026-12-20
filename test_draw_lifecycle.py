import copy
import json
import os
import unittest
from pathlib import Path

from bridge_client import GameBridgeClient
from draw_results import PURCHASE, SELECT, PAYLOAD_KEYS, RECEIPT_KEYS, draw_fields, payload_binding
from governance import GovernanceGate, GovernanceState, ResultClassification, classify_command_result


def _state(souls, count, keys):
    return {"soulstones": souls, "purchaseCount": count, "lucySkills": keys}


def _candidates():
    return [
        {"candidateId": str(i) * 32, "instanceGuid": f"12345678-1234-4000-8000-12345678901{i}",
         "nativeSkillKey": f"S_LucyD_{i}", "name": "same name"}
        for i in range(1, 4)
    ]


def _response(purchase=True):
    stage = "SELECTION_PENDING" if purchase else "COMPLETED"
    cid = "buy" if purchase else "select"
    action = PURCHASE if purchase else SELECT
    candidates = _candidates()
    dto = {
        "requestId": cid, "purchaseCommandId": "buy", "operationId": "a" * 32,
        "candidateSetId": "b" * 32, "drawVersion": "c" * 32, "sessionId": "s2-test",
        "actionType": action, "targetCharacter": "Lucy", "stage": stage,
        "candidateId": None if purchase else candidates[1]["candidateId"],
        "candidateInstanceGuid": None if purchase else candidates[1]["instanceGuid"],
        "nativeSkillKey": None if purchase else candidates[1]["nativeSkillKey"],
        "before": _state(5, 0, ["base"]) if purchase else _state(3, 1, ["base"]),
        "after": _state(3, 1, ["base"] if purchase else ["base", "S_LucyD_2"]),
        "expectedCost": 2 if purchase else 0,
        "expectedEffect": "PAY_AND_OPEN_SELECTION" if purchase else "ADD_SELECTED_LUCY_SKILL",
        "observedEffect": "EXACT_PURCHASE_AND_SELECTION" if purchase else "EXACT_SELECTED_SKILL_ADDED",
        "verificationStatus": "PURCHASE_CONFIRMED" if purchase else "LEARNING_CONFIRMED",
        "evidenceSequence": 10 if purchase else 12, "candidates": candidates,
        "reason": "EXACT_NATIVE_PURCHASE" if purchase else "EXACT_NATIVE_LEARNING",
    }
    result = {
        "commandId": cid, "commandType": action, "requestFingerprint": "f" * 64,
        "status": "SUCCEEDED_AWAITING_MODAL_CHOICE" if purchase else "SUCCEEDED",
        "ok": True, "errorCode": None, "executionStage": "COMPLETED", "duplicate": False,
        "verification": {"accepted": True, "executed": True, "effectObserved": True,
                         "evidenceType": "DRAW_NATIVE_STATE", "lifecyclePhase": stage,
                         "beforeSequence": dto["evidenceSequence"], "draw": dto},
    }
    if not purchase:
        result["worldSnapshot"] = dict(sessionId=dto["sessionId"], sceneMode="char_stat",
                                       sequence=13, stateHash="finished")
        result["verification"].update(beforeStateHash="real", afterSequence=13, afterStateHash="finished")
    return result


def _payload(receipt):
    fields = draw_fields(receipt)
    return {key: fields[receipt_key] for key, receipt_key in zip(PAYLOAD_KEYS, RECEIPT_KEYS)}


def _live_purchase():
    purchase = _response()
    return {"stateHash": "real", "sceneMode": "select_skill", "sequence": 11, "sessionId": "s2-test",
            "writeProtection": {"drawWriteBlocked": True, "draw": draw_fields(purchase)}}


class _ReadOnlyClient(GameBridgeClient):
    def __init__(self, gate, recorded, snapshot):
        super().__init__(governance_gate=gate)
        self.recorded, self.snapshot = recorded, snapshot

    def get_result(self, command_id):
        return 200, self.recorded

    def world_snapshot_checked(self):
        return 200, self.snapshot


class DrawLifecycleTests(unittest.TestCase):
    def test_purchase_is_pending_and_only_bound_selection_can_complete(self):
        gate = GovernanceGate()
        lease = gate.evaluate_action(PURCHASE, command_id="buy", acquire_lease=True)
        receipt = _response()
        _, pending = gate.complete_command("buy", PURCHASE, None, 200, receipt, lease.lease_token)
        self.assertEqual(classify_command_result(pending).kind, ResultClassification.DRAW_SELECTION_PENDING)
        self.assertIsNone(gate.active_command)
        self.assertFalse(gate.evaluate_action(PURCHASE, command_id="other-buy").allowed)
        self.assertFalse(gate.evaluate_action(SELECT, payload={"optionIndex": 1}).allowed)
        receipt["verification"]["draw"]["candidates"].clear()
        done = _response(False)
        payload = _payload(done)
        lease = gate.evaluate_action(SELECT, payload, command_id="select", acquire_lease=True)
        self.assertTrue(lease.allowed)
        code, completed = gate.complete_command("select", SELECT, None, 200, done, lease.lease_token,
                                                payload_binding(SELECT, payload))
        self.assertEqual((code, completed["status"]), (200, "SUCCEEDED"))
        self.assertTrue(gate.evaluate_action(PURCHASE, command_id="next").allowed)

    def test_counters_keys_identity_and_terminal_postconditions(self):
        buy, learn = _response(), _response(False)
        binding = payload_binding(SELECT, _payload(learn))
        self.assertEqual(classify_command_result(learn, expected_draw_binding=binding).kind,
                         ResultClassification.TERMINAL_OK)
        self.assertEqual(classify_command_result(learn).kind, ResultClassification.UNKNOWN)
        for field, data in (
            ("nativeSkillKey", draw_fields(learn)["candidateInstanceGuid"]),
            ("targetCharacter", "Priest"),
            ("after", _state(3, 1, ["base"])),
            ("after", _state(3, 1, ["S_LucyD_2"])),
            ("after", _state(3, 1, ["base", "S_LucyD_3"])),
            ("after", _state(2, 1, ["base", "S_LucyD_2"])),
            ("after", _state(3, 1, ["base", "S_LucyD_2", "S_LucyD_2"])),
            ("evidenceSequence", True),
            ("before", _state(True, 1, ["base"])),
            ("candidateSetId", "d" * 32),
        ):
            with self.subTest(field=field, data=data):
                forged = copy.deepcopy(learn)
                draw_fields(forged)[field] = data
                self.assertEqual(classify_command_result(forged, expected_draw_binding=binding).kind,
                                 ResultClassification.UNKNOWN)
        buy["status"] = "SUCCEEDED"
        self.assertEqual(classify_command_result(buy).kind, ResultClassification.UNKNOWN)

    def test_partial_receipt_recomputes_delta_and_does_not_release_writes(self):
        receipt = _response()
        evidence = draw_fields(receipt)
        evidence.update({"after": _state(3, 0, ["base"]), "stage": "PARTIAL",
                         "verificationStatus": "PARTIAL", "observedEffect": "NONFINAL_NATIVE_DELTA",
                         "reason": "PURCHASE_DELTA_NOT_EXACT"})
        receipt["verification"].update({"lifecyclePhase": "PARTIAL", "effectObserved": False})
        receipt.update({"ok": False, "status": "OUTCOME_UNKNOWN", "errorCode": "DRAW_PARTIAL",
                        "executionStage": "SIDE_EFFECT_POSSIBLE"})
        gate = GovernanceGate()
        gate.complete_command("buy", PURCHASE, None, 500, receipt)
        self.assertEqual(gate.state, GovernanceState.SAFE_STOP)
        evidence["after"] = evidence["before"]
        self.assertEqual(classify_command_result(receipt).kind, ResultClassification.UNKNOWN)

    def test_lost_responses_reconcile_by_original_binding_and_history(self):
        gate = GovernanceGate()
        lease = gate.evaluate_action(PURCHASE, command_id="buy", acquire_lease=True)
        gate.mark_transport_unknown("buy", None, "transport", lease.lease_token)
        self.assertEqual(gate.state, GovernanceState.RECONCILIATION_REQUIRED)
        stale = _live_purchase()
        stale["sessionId"] = "other"
        client = _ReadOnlyClient(gate, _response(), stale)
        self.assertFalse(client.reconcile_world_pending("buy")[0])
        client.snapshot = _live_purchase()
        self.assertTrue(client.reconcile_world_pending("buy")[0])
        self.assertFalse(client.reconcile_world_pending("buy")[0])
        self.assertFalse(gate.evaluate_action(PURCHASE, command_id="other").allowed)

        done = _response(False)
        payload = _payload(done)
        lease = gate.evaluate_action(SELECT, payload, command_id="select", acquire_lease=True)
        gate.mark_transport_unknown("select", None, "transport", lease.lease_token, payload_binding(SELECT, payload))
        client.recorded = copy.deepcopy(done)
        draw_fields(client.recorded)["purchaseCommandId"] = "wrong"
        self.assertFalse(client.reconcile_world_pending("select")[0])
        client.recorded = copy.deepcopy(done)
        draw_fields(client.recorded)["candidates"][0]["nativeSkillKey"] = "wrong"
        self.assertFalse(client.reconcile_world_pending("select")[0])
        client.recorded = done
        client.snapshot = {"stateHash": "finished", "sequence": 13, "sceneMode": "char_stat", "sessionId": "s2-test"}
        self.assertTrue(client.reconcile_world_pending("select")[0])
        self.assertFalse(client.reconcile_world_pending("select")[0])
        self.assertTrue(gate.evaluate_action(PURCHASE, command_id="next").allowed)

    def test_client_restart_read_only_adoption_needs_pending_state(self):
        client = _ReadOnlyClient(GovernanceGate(), _response(), _live_purchase())
        self.assertFalse(client.governance.evaluate_action(SELECT, _payload(_response(False))).allowed)
        self.assertTrue(client.recover_draw_pending("buy"))
        self.assertTrue(client.governance.evaluate_action(SELECT, _payload(_response(False))).allowed)
        client = _ReadOnlyClient(GovernanceGate(), _response(), {"sequence": 20, "stateHash": "after"})
        self.assertFalse(client.recover_draw_pending("buy"))

    def test_real_csharp_receipts_match_python_schema(self):
        # Portable runs replay the synthetic C# DrawFixture. Full verification supplies a fresh export.
        fixture = Path(__file__).parent / "tests/fixtures/draw_parity.json"
        path = Path(os.environ.get("CHRONOARK_DRAW_PARITY_PATH", fixture))
        first, second = json.loads(path.read_text(encoding="utf-8-sig"))
        gate = GovernanceGate()
        self.assertEqual(classify_command_result(first).kind, ResultClassification.DRAW_SELECTION_PENDING)
        command_id = first["commandId"]
        gate.complete_command(command_id, PURCHASE, None, 200, first)
        binding = payload_binding(SELECT, _payload(second))
        self.assertEqual(classify_command_result(second, expected_draw_binding=binding).kind,
                         ResultClassification.TERMINAL_OK)
        code, response = gate.complete_command(second["commandId"], SELECT, None, 200, second, draw_binding=binding)
        self.assertEqual((code, response["status"]), (200, "SUCCEEDED"))
