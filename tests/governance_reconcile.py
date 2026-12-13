import threading
from typing import Any, Dict
import bridge_client
import governance
from tests.governance_support import GovernanceHttpCase


class ReconciliationHttpTests(GovernanceHttpCase):
    def test_e003_unknown_and_pending_codes_block_subsequent_writes(self) -> None:
        unknown_codes = [
            "EQUIP_COMPENSATION_FAILED",
            "EQUIP_OUTCOME_UNKNOWN",
            "EQUIP_EFFECT_PENDING",
            "UPGRADE_SKILL_SELECT_PENDING",
            "UPGRADE_SKILL_ADD_NOT_VERIFIED",
        ]
        for err_code in unknown_codes:
            cls = governance.classify_command_result(
                {"commandId": "cmd-e003", "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": err_code},
                expected_command_id="cmd-e003",
                http_status=500,
            )
            self.assertEqual(cls.kind, governance.ResultClassification.UNKNOWN, f"{err_code} must classify as UNKNOWN")

        # Verified compensation rollback (status=FAILED, EQUIP_ROLLED_BACK_AFTER_FAULT) classifies cleanly without false OK
        cls_comp = governance.classify_command_result(
            {"commandId": "cmd-e003-comp", "status": "FAILED", "ok": False, "errorCode": "EQUIP_ROLLED_BACK_AFTER_FAULT"},
            expected_command_id="cmd-e003-comp",
            http_status=500,
        )
        self.assertEqual(cls_comp.kind, governance.ResultClassification.TERMINAL_REJECT_CLEAN)

    def test_e004_new_unknown_and_hash_invalid_error_codes(self) -> None:
        for err_code in ("ACTION_EVIDENCE_UNVERIFIED", "STORE_BUY_NOT_DELIVERED", "STORE_BUY_DELIVERY_UNVERIFIED", "STORE_BUY_EXCEPTION"):
            cls = governance.classify_command_result(
                {"commandId": "cmd-e004", "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": err_code},
                expected_command_id="cmd-e004",
                http_status=500,
            )
            self.assertEqual(cls.kind, governance.ResultClassification.UNKNOWN, f"{err_code} must classify as UNKNOWN")

        cls_hash = governance.classify_command_result(
            {"commandId": "cmd-hash", "status": "REJECTED", "ok": False, "errorCode": "STATE_HASH_INVALID"},
            expected_command_id="cmd-hash",
            http_status=409,
        )
        self.assertEqual(cls_hash.kind, governance.ResultClassification.SAFE_STOP)

    def test_e004_client_reconcile_vs_server_equip_write_block_and_recovery_loop(self) -> None:
        """Counterexample 3: Explicitly separate (1) client evidence recorded, (2) server equip writes still blocked,
        and (3) server equip writes verified restored after game-side integrity check."""
        # Step 1: Equip compensation failure -> server sets equipWriteBlocked=True and returns 500 OUTCOME_UNKNOWN.
        self.mock.next_code = 500
        self.mock.next_response = {
            "protocolVersion": 1,
            "commandId": "cmd-eq-fail",
            "commandType": "equip_inventory_item",
            "status": "OUTCOME_UNKNOWN",
            "ok": False,
            "errorCode": "EQUIP_COMPENSATION_FAILED",
            "message": "Dual-slot compensation failed; equip writes blocked.",
            "worldSnapshot": {
                "sequence": 11,
                "stateHash": "world_h11",
                "sceneMode": "overworld",
                "writeProtection": {
                    "equipWriteBlocked": True,
                    "equipReconciliationReason": "EQUIP_COMPENSATION_FAILED:invRestored=False",
                    "upgradeWriteBlocked": False,
                },
            },
        }
        code1, res1 = self.client.submit_world_action(
            "equip_inventory_item",
            payload={"itemIndex": 0, "charIndex": 0, "equipSlot": 0},
            expected_state_hash="world_h10",
            command_id="cmd-eq-fail",
        )
        self.assertEqual(code1, 500)
        self.assertEqual(res1["errorCode"], "EQUIP_COMPENSATION_FAILED")
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Step 2: /result/cmd-eq-fail is STILL OUTCOME_UNKNOWN, and server STILL has equipWriteBlocked=True.
        self.mock.next_get_res_code = 200
        self.mock.next_get_res_body = {
            "commandId": "cmd-eq-fail",
            "status": "OUTCOME_UNKNOWN",
            "ok": False,
            "errorCode": "EQUIP_COMPENSATION_FAILED",
        }
        self.mock.next_get_world_body = {
            "sequence": 12,
            "stateHash": "world_h12",
            "sceneMode": "overworld",
            "writeProtection": {
                "equipWriteBlocked": True,
                "equipReconciliationReason": "EQUIP_COMPENSATION_FAILED:invRestored=False",
                "upgradeWriteBlocked": False,
            },
        }
        # First confirm hash_err snapshot fails closed during world reconciliation.
        self.mock.next_get_world_body["stateHash"] = "hash_err"
        bad_ok, _, _ = self.client.reconcile_world_pending("cmd-eq-fail")
        self.assertFalse(bad_ok)
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Bare valid snapshot + default summary WITHOUT CommandOutcomeEvidence MUST ALSO fail closed!
        self.mock.next_get_world_body["stateHash"] = "world_h12"
        bare_ok, _, _ = self.client.reconcile_world_pending("cmd-eq-fail")
        self.assertFalse(bare_ok)
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Explicit CommandOutcomeEvidence allows client evidence to be recorded, WITHOUT falsely claiming server writes restored!
        equip_evidence = governance.CommandOutcomeEvidence(
            command_id="cmd-eq-fail",
            command_type="equip_inventory_item",
            determined_outcome="CONFIRMED_DEFECT_CONTAINED",
            evidence_fields={
                "equipSlotObserved": "Old_Blade",
                "inventorySlotObserved": "Old_Blade",
                "defectContained": True,
            },
            verifier_note="Inspected snapshot; duplicate Old_Blade confirmed contained pending repair.",
        )
        rec_ok, rep, summary_after_client_rec = self.client.reconcile_world_pending(
            "cmd-eq-fail",
            summary="Inspected snapshot; duplicate ref still pending repair.",
            outcome_evidence=equip_evidence,
        )
        self.assertTrue(rec_ok)
        self.assertIsNotNone(rep)
        self.assertEqual(self.gate.state, governance.GovernanceState.AUTONOMOUS)
        # Distinct State 1 + State 2: client evidence recorded, YET server equip writes remain blocked!
        self.assertTrue(summary_after_client_rec["clientEvidenceRecorded"])
        self.assertTrue(summary_after_client_rec["serverEquipWriteBlocked"])
        self.assertFalse(summary_after_client_rec["equipWriteCapabilityRestored"])
        self.assertEqual(
            summary_after_client_rec["status"],
            governance.EquipWriteCapabilityStatus.EVIDENCE_RECORDED_SERVER_STILL_BLOCKED.value,
        )

        # Querying server again confirms equip writes are still blocked on the game side.
        summary_queried = self.client.query_server_equip_write_protection()
        self.assertTrue(summary_queried["clientEvidenceRecorded"])
        self.assertTrue(summary_queried["serverEquipWriteBlocked"])
        self.assertFalse(summary_queried["equipWriteCapabilityRestored"])

        # Step 3: Premature verify_and_restore while integrity defect remains -> server rejects 409 EQUIP_INTEGRITY_NOT_RESTORED.
        self.mock.next_code = 409
        self.mock.next_response = {
            "protocolVersion": 1,
            "commandId": "cmd-eq-rec-fail",
            "commandType": "equip_reconcile_verify",
            "status": "REJECTED",
            "ok": False,
            "errorCode": "EQUIP_INTEGRITY_NOT_RESTORED",
            "message": "Duplicate item reference still exists.",
            "worldSnapshot": self.mock.next_get_world_body,
        }
        vcode_fail, vbody_fail, vsummary_fail = self.client.verify_and_restore_equip_writes(
            operator_reason="premature attempt",
            expected_state_hash="world_h12",
            command_id="cmd-eq-rec-fail",
        )
        self.assertEqual(vcode_fail, 409)
        self.assertEqual(vbody_fail["errorCode"], "EQUIP_INTEGRITY_NOT_RESTORED")
        self.assertTrue(vsummary_fail["serverEquipWriteBlocked"])
        self.assertFalse(vsummary_fail["equipWriteCapabilityRestored"])

        # Step 4: Integrity repaired -> server verify_and_clear succeeds AND fresh /world-snapshot reports equipWriteBlocked=False!
        restored_world = {
            "sequence": 13,
            "stateHash": "world_h13",
            "sceneMode": "overworld",
            "writeProtection": {
                "equipWriteBlocked": False,
                "equipReconciliationReason": None,
                "upgradeWriteBlocked": False,
            },
        }
        self.mock.next_code = 200
        self.mock.next_response = {
            "protocolVersion": 1,
            "commandId": "cmd-eq-rec-ok",
            "commandType": "equip_reconcile_verify",
            "status": "SUCCEEDED",
            "ok": True,
            "verification": {
                "accepted": True,
                "executed": True,
                "effectObserved": True,
                "evidenceType": "EQUIP_RECONCILE_VERIFIED",
                "lifecyclePhase": "EQUIP_WRITE_RESTORED",
            },
            "worldSnapshot": restored_world,
        }
        self.mock.next_get_world_body = restored_world
        vcode_ok, vbody_ok, vsummary_ok = self.client.verify_and_restore_equip_writes(
            operator_reason="operator verified unique refs",
            expected_state_hash="world_h12",
            command_id="cmd-eq-rec-ok",
        )
        self.assertEqual(vcode_ok, 200)
        self.assertTrue(vbody_ok["ok"])
        # Distinct State 3: verified restored!
        self.assertTrue(vsummary_ok["clientEvidenceRecorded"])
        self.assertFalse(vsummary_ok["serverEquipWriteBlocked"])
        self.assertTrue(vsummary_ok["equipWriteCapabilityRestored"])
        self.assertEqual(
            vsummary_ok["status"],
            governance.EquipWriteCapabilityStatus.VERIFIED_RESTORED.value,
        )

    def test_e004hf_p0_2_unrelated_valid_snapshot_never_clears_unknown_store_buy(self) -> None:
        """P0-2 Counterexample: Gold deducted, store purchase delivery unknown.
        A subsequent valid snapshot, unrelated stateHash change, or default summary MUST NOT clear pending
        until action-specific evidence proving the purchase outcome is provided."""
        # Step 1: store_buy_item returns 500 OUTCOME_UNKNOWN / STORE_BUY_DELIVERY_UNVERIFIED.
        self.mock.next_code = 500
        self.mock.next_response = {
            "protocolVersion": 1,
            "commandId": "cmd-buy-unk",
            "commandType": "store_buy_item",
            "status": "OUTCOME_UNKNOWN",
            "ok": False,
            "errorCode": "STORE_BUY_DELIVERY_UNVERIFIED",
            "message": "Gold deducted but item delivery could not be verified.",
        }
        code, body = self.client.submit_world_action(
            "store_buy_item",
            payload={"optionIndex": 0},
            expected_state_hash="store_h10",
            command_id="cmd-buy-unk",
        )
        self.assertEqual(code, 500)
        self.assertEqual(body["errorCode"], "STORE_BUY_DELIVERY_UNVERIFIED")
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
        self.assertIn("cmd-buy-unk", self.gate.pending_unknown_command_ids)

        # Server /result/cmd-buy-unk still reports OUTCOME_UNKNOWN.
        self.mock.next_get_res_code = 200
        self.mock.next_get_res_body = {
            "commandId": "cmd-buy-unk",
            "status": "OUTCOME_UNKNOWN",
            "ok": False,
            "errorCode": "STORE_BUY_DELIVERY_UNVERIFIED",
        }

        # Attempt 1: Next valid /world-snapshot arrives with default summary -> MUST stay pending!
        self.mock.next_get_world_body = {
            "sequence": 20,
            "stateHash": "store_h20",
            "sceneMode": "store",
        }
        ok1, rep1, _ = self.client.reconcile_world_pending("cmd-buy-unk")
        self.assertFalse(ok1)
        self.assertIsNone(rep1)
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
        self.assertIn("cmd-buy-unk", self.gate.pending_unknown_command_ids)

        # Attempt 2: Unrelated snapshot state change arrives + generic summary -> MUST stay pending!
        self.mock.next_get_world_body = {
            "sequence": 21,
            "stateHash": "store_h21_unrelated_change",
            "sceneMode": "store",
        }
        ok2, rep2, _ = self.client.reconcile_world_pending("cmd-buy-unk", summary="World snapshot inspected")
        self.assertFalse(ok2)
        self.assertIsNone(rep2)
        self.assertIn("cmd-buy-unk", self.gate.pending_unknown_command_ids)

        # Attempt 3: Direct governance.reconcile() with operator_verified_snapshot but NO CommandOutcomeEvidence -> MUST reject!
        pending = self.gate.get_pending_unknown("cmd-buy-unk")
        assert pending is not None
        bare_report = governance.ReconciliationReport(
            reconciliation_epoch=pending.reconciliation_epoch,
            command_id="cmd-buy-unk",
            evidence_source="operator_verified_snapshot",
            snapshot_read=True,
            observed_state_version="world:21:store_h21_unrelated_change",
            recorded_result_checked=True,
            prior_effect_determined=True,
            unresolved_uncertainty=False,
            summary="Default summary without purchase outcome evidence",
            recorded_result=None,
            outcome_evidence=None,
        )
        self.assertFalse(self.gate.reconcile(bare_report))
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Attempt 4: Malformed / incomplete CommandOutcomeEvidence (generic hash fields, missing itemDelivered bool, or wrong command_type) -> MUST reject!
        bad_evidences = [
            governance.CommandOutcomeEvidence(
                command_id="cmd-buy-unk",
                command_type="store_buy_item",
                determined_outcome="CONFIRMED_NOT_APPLIED",
                evidence_fields={"stateHash": "store_h21_unrelated_change"},
                verifier_note="only snapshot hash",
            ),
            governance.CommandOutcomeEvidence(
                command_id="cmd-buy-unk",
                command_type="store_buy_item",
                determined_outcome="CONFIRMED_NOT_APPLIED",
                evidence_fields={"goldDelta": 200},  # missing itemDelivered bool!
                verifier_note="missing delivery determination",
            ),
            governance.CommandOutcomeEvidence(
                command_id="cmd-buy-unk",
                command_type="equip_inventory_item",  # wrong command_type!
                determined_outcome="CONFIRMED_NOT_APPLIED",
                evidence_fields={"defectContained": True},
                verifier_note="wrong action type",
            ),
        ]
        for bad_ev in bad_evidences:
            ok_bad, _, _ = self.client.reconcile_world_pending("cmd-buy-unk", outcome_evidence=bad_ev)
            self.assertFalse(ok_bad)
            self.assertIn("cmd-buy-unk", self.gate.pending_unknown_command_ids)

        # Confirm subsequent write is STILL blocked with zero HTTP sent!
        posts_before = self.mock.post_count
        blk_code, blk_body = self.client.submit_world_action(
            "store_buy_item", payload={"optionIndex": 0}, expected_state_hash="store_h21_unrelated_change", command_id="cmd-buy-dup"
        )
        self.assertEqual(blk_code, 403)
        self.assertEqual(self.mock.post_count, posts_before)

        # Attempt 5 (P0-1): "200 gold deducted, item NOT delivered" MUST NEVER be accepted as CONFIRMED_NOT_APPLIED!
        # Nor may defectContained=False be accepted as CONFIRMED_DEFECT_CONTAINED!
        contradictory_evidences = [
            governance.CommandOutcomeEvidence(
                command_id="cmd-buy-unk",
                command_type="store_buy_item",
                determined_outcome="CONFIRMED_NOT_APPLIED",
                evidence_fields={"itemKey": "Item_Relic", "expectedCost": 200, "goldDelta": 200, "itemDelivered": False},
                verifier_note="Contradictory: gold was deducted yet labeled CONFIRMED_NOT_APPLIED",
            ),
            governance.CommandOutcomeEvidence(
                command_id="cmd-buy-unk",
                command_type="store_buy_item",
                determined_outcome="CONFIRMED_APPLIED",
                evidence_fields={"itemKey": "Item_Relic", "expectedCost": 200, "goldDelta": 200, "itemDelivered": False},
                verifier_note="Contradictory: item not delivered yet labeled CONFIRMED_APPLIED",
            ),
            governance.CommandOutcomeEvidence(
                command_id="cmd-buy-unk",
                command_type="store_buy_item",
                determined_outcome="CONFIRMED_DEFECT_CONTAINED",
                evidence_fields={"itemKey": "Item_Relic", "expectedCost": 200, "goldDelta": 200, "itemDelivered": False, "defectContained": False},
                verifier_note="Contradictory: defectContained=False",
            ),
        ]
        for bad_sem in contradictory_evidences:
            ok_sem, _, _ = self.client.reconcile_world_pending("cmd-buy-unk", outcome_evidence=bad_sem)
            self.assertFalse(ok_sem, f"must reject semantically contradictory evidence: {bad_sem}")
            self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
            self.assertIn("cmd-buy-unk", self.gate.pending_unknown_command_ids)

        # Also prove equip_inventory_item rejects defectContained=False under CONFIRMED_DEFECT_CONTAINED!
        bad_eq_ev = governance.CommandOutcomeEvidence(
            command_id="cmd-eq-check",
            command_type="equip_inventory_item",
            determined_outcome="CONFIRMED_DEFECT_CONTAINED",
            evidence_fields={"defectContained": False},
            verifier_note="uncontained defect",
        )
        self.assertFalse(bad_eq_ev.is_valid(expected_command_id="cmd-eq-check", expected_command_type="equip_inventory_item"))

        # Attempt 6 (P0-1): Recording "200 gold deducted, item NOT delivered" as CONFIRMED_PARTIAL_EFFECT
        # records the verified loss and clears pending_unknown, YET ATOMICALLY ENTERS SAFE_STOP to keep
        # blocking automatic retries / duplicate purchases until explicit operator disposition!
        partial_buy_ev = governance.CommandOutcomeEvidence(
            command_id="cmd-buy-unk",
            command_type="store_buy_item",
            determined_outcome="CONFIRMED_PARTIAL_EFFECT",
            evidence_fields={
                "itemKey": "Item_Relic",
                "expectedCost": 200,
                "goldDelta": 200,
                "itemDelivered": False,
            },
            verifier_note="Verified partial effect: 200 gold deducted but Item_Relic was NOT delivered.",
        )
        ok_partial, rep_partial, _ = self.client.reconcile_world_pending("cmd-buy-unk", outcome_evidence=partial_buy_ev)
        self.assertTrue(ok_partial)
        self.assertIsNotNone(rep_partial)
        self.assertEqual(self.gate.pending_unknown_command_ids, set())
        self.assertEqual(self.gate.state, governance.GovernanceState.SAFE_STOP)

        # Automatic retry / subsequent store_buy_item MUST STILL BE BLOCKED with ZERO HTTP sent!
        posts_in_safestop = self.mock.post_count
        blk2_code, _ = self.client.submit_world_action(
            "store_buy_item", payload={"optionIndex": 0}, expected_state_hash="store_h21_unrelated_change", command_id="cmd-buy-retry"
        )
        self.assertEqual(blk2_code, 403)
        self.assertEqual(self.mock.post_count, posts_in_safestop)

        # clear_safe_stop rejects hash_err state version, and restores AUTONOMOUS only after explicit operator disposition!
        self.assertFalse(self.gate.clear_safe_stop("operator reviewed loss", "world:21:hash_err"))
        self.assertEqual(self.gate.state, governance.GovernanceState.SAFE_STOP)
        self.assertTrue(self.gate.clear_safe_stop("operator accepted 200g loss and decided not to re-buy", "world:21:store_h21_unrelated_change"))
        self.assertEqual(self.gate.state, governance.GovernanceState.AUTONOMOUS)

    def test_e004hf2_p0_2_normal_http_response_lease_handoff_blocks_concurrent_writer(self) -> None:
        """P0-2 Concurrency Counterexample: Thread A receives a normal HTTP response carrying OUTCOME_UNKNOWN.
        Thread B is deterministically scheduled AFTER Thread A reads/closes the HTTP response and BEFORE Thread A
        enters governance.complete_command(). Thread A MUST still hold active_command lease so Thread B is rejected
        with 403 and sends ZERO HTTP writes!"""
        self.mock.next_code = 500
        self.mock.next_response = {
            "protocolVersion": 1,
            "commandId": "cmd-race-A",
            "commandType": "store_buy_item",
            "status": "OUTCOME_UNKNOWN",
            "ok": False,
            "errorCode": "STORE_BUY_DELIVERY_UNVERIFIED",
            "message": "Gold deducted, delivery unverified.",
        }

        b_result: Dict[str, Any] = {}

        def _schedule_thread_b_before_complete() -> None:
            # Verify lease is STILL held by Thread A before complete_command() runs!
            self.assertIsNotNone(self.gate.active_command)
            self.assertEqual(self.gate.active_command.command_id, "cmd-race-A")

            def _run_b() -> None:
                c_b, r_b = self.client.submit_world_action(
                    "store_buy_item",
                    payload={"optionIndex": 0},
                    expected_state_hash="store_h10",
                    command_id="cmd-race-B",
                )
                b_result["code"] = c_b
                b_result["body"] = r_b

            tb = threading.Thread(target=_run_b)
            tb.start()
            tb.join(timeout=3.0)
            self.assertFalse(tb.is_alive(), "Thread B must finish immediately with 403 rejection")

        self.client._before_complete_hook = _schedule_thread_b_before_complete
        try:
            code_a, body_a = self.client.submit_world_action(
                "store_buy_item",
                payload={"optionIndex": 0},
                expected_state_hash="store_h10",
                command_id="cmd-race-A",
            )
        finally:
            self.client._before_complete_hook = None

        # Thread A recorded OUTCOME_UNKNOWN and transitioned governance to RECONCILIATION_REQUIRED.
        self.assertEqual(code_a, 500)
        self.assertEqual(body_a["errorCode"], "STORE_BUY_DELIVERY_UNVERIFIED")
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
        self.assertIn("cmd-race-A", self.gate.pending_unknown_command_ids)
        self.assertIsNone(self.gate.active_command)

        # Thread B was blocked with 403 and sent ZERO HTTP requests!
        self.assertEqual(b_result.get("code"), 403)
        self.assertEqual(b_result.get("body", {}).get("errorCode"), "COMMAND_IN_FLIGHT")
        self.assertEqual(self.mock.post_count, 1, "ONLY Thread A may hit HTTP POST; Thread B must have 0 HTTP writes!")

    def test_e004hf3_store_buy_price_parity_exact_overcharge_undercharge_and_zero(self) -> None:
        """E004-HF3 #1: Online ExecStoreBuyItem and Python reconciliation MUST agree on exact price,
        overcharge, undercharge, and valid zero-price purchases."""
        # 1) Exact price (expectedCost=100, goldDelta=100, delivered=True): APPLIED valid, PARTIAL_EFFECT rejected.
        ev_exact_ok = governance.CommandOutcomeEvidence(
            command_id="cmd-p1", command_type="store_buy_item", determined_outcome="CONFIRMED_APPLIED",
            evidence_fields={"expectedCost": 100, "goldDelta": 100, "itemDelivered": True}, verifier_note="exact price",
        )
        ev_exact_partial = governance.CommandOutcomeEvidence(
            command_id="cmd-p1", command_type="store_buy_item", determined_outcome="CONFIRMED_PARTIAL_EFFECT",
            evidence_fields={"expectedCost": 100, "goldDelta": 100, "itemDelivered": True}, verifier_note="not partial",
        )
        self.assertTrue(ev_exact_ok.is_valid("cmd-p1", "store_buy_item"))
        self.assertFalse(ev_exact_partial.is_valid("cmd-p1", "store_buy_item"))

        # 2) Valid zero-price item (expectedCost=0, goldDelta=0, delivered=True): APPLIED valid, PARTIAL_EFFECT rejected.
        ev_zero_ok = governance.CommandOutcomeEvidence(
            command_id="cmd-p2", command_type="store_buy_item", determined_outcome="CONFIRMED_APPLIED",
            evidence_fields={"expectedCost": 0, "goldDelta": 0, "itemDelivered": True}, verifier_note="valid free item",
        )
        ev_zero_partial = governance.CommandOutcomeEvidence(
            command_id="cmd-p2", command_type="store_buy_item", determined_outcome="CONFIRMED_PARTIAL_EFFECT",
            evidence_fields={"expectedCost": 0, "goldDelta": 0, "itemDelivered": True}, verifier_note="free item is not partial",
        )
        self.assertTrue(ev_zero_ok.is_valid("cmd-p2", "store_buy_item"))
        self.assertFalse(ev_zero_partial.is_valid("cmd-p2", "store_buy_item"))

        # 3) Overcharge (expectedCost=100, goldDelta=200, delivered=True): APPLIED MUST FAIL; PARTIAL_EFFECT MUST PASS & enter SAFE_STOP!
        ev_over_applied = governance.CommandOutcomeEvidence(
            command_id="cmd-over", command_type="store_buy_item", determined_outcome="CONFIRMED_APPLIED",
            evidence_fields={"expectedCost": 100, "goldDelta": 200, "itemDelivered": True}, verifier_note="wrongly marked applied",
        )
        ev_over_partial = governance.CommandOutcomeEvidence(
            command_id="cmd-over", command_type="store_buy_item", determined_outcome="CONFIRMED_PARTIAL_EFFECT",
            evidence_fields={"expectedCost": 100, "goldDelta": 200, "itemDelivered": True}, verifier_note="overcharged 200 vs 100",
        )
        self.assertFalse(ev_over_applied.is_valid("cmd-over", "store_buy_item"))
        self.assertTrue(ev_over_partial.is_valid("cmd-over", "store_buy_item"))

        # 4) Undercharge (expectedCost=100, goldDelta=50, delivered=True): APPLIED MUST FAIL; PARTIAL_EFFECT MUST PASS!
        ev_under_applied = governance.CommandOutcomeEvidence(
            command_id="cmd-under", command_type="store_buy_item", determined_outcome="CONFIRMED_APPLIED",
            evidence_fields={"expectedCost": 100, "goldDelta": 50, "itemDelivered": True}, verifier_note="wrongly marked applied",
        )
        ev_under_partial = governance.CommandOutcomeEvidence(
            command_id="cmd-under", command_type="store_buy_item", determined_outcome="CONFIRMED_PARTIAL_EFFECT",
            evidence_fields={"expectedCost": 100, "goldDelta": 50, "itemDelivered": True}, verifier_note="undercharged 50 vs 100",
        )
        self.assertFalse(ev_under_applied.is_valid("cmd-under", "store_buy_item"))
        self.assertTrue(ev_under_partial.is_valid("cmd-under", "store_buy_item"))

        # End-to-end check on GovernanceGate: overcharged purchase reconciled via PARTIAL_EFFECT enters SAFE_STOP!
        self.mock.next_code = 500
        self.mock.next_response = {
            "protocolVersion": 1, "commandId": "cmd-over", "commandType": "store_buy_item",
            "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": "STORE_BUY_DELIVERY_UNVERIFIED",
        }
        self.client.submit_world_action("store_buy_item", payload={"optionIndex": 0}, expected_state_hash="h1", command_id="cmd-over")
        self.mock.next_get_res_code = 200
        self.mock.next_get_res_body = {"commandId": "cmd-over", "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": "STORE_BUY_DELIVERY_UNVERIFIED"}
        self.mock.next_get_world_body = {"sequence": 30, "stateHash": "h30", "sceneMode": "store"}
        ok_bad, _, _ = self.client.reconcile_world_pending("cmd-over", outcome_evidence=ev_over_applied)
        self.assertFalse(ok_bad)
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        ok_part, _, _ = self.client.reconcile_world_pending("cmd-over", outcome_evidence=ev_over_partial)
        self.assertTrue(ok_part)
        self.assertEqual(self.gate.state, governance.GovernanceState.SAFE_STOP)

    def test_e004hf3_same_command_id_lease_token_prevents_old_finally_clearing_new_lease(self) -> None:
        """E004-HF3 #2: After caller A finishes complete_command() with terminal OK, caller B acquires a NEW lease
        with the EXACT SAME commandId before A's outer finally runs. A's finally MUST NOT clear B's lease,
        so a third concurrent write C is still blocked with 403 COMMAND_IN_FLIGHT!"""
        self.mock.next_code = 200
        self.mock.next_response = {
            "protocolVersion": 1, "commandId": "cmd-same-id", "commandType": "store_buy_item",
            "status": "SUCCEEDED", "ok": True,
        }
        b_lease: Dict[str, Any] = {}

        def _acquire_b_same_id_before_a_finally() -> None:
            # A's complete_command() already released A's lease; B now acquires a new lease with the SAME commandId!
            self.assertIsNone(self.gate.active_command)
            dec_b = self.gate.evaluate_action(
                action_type="store_buy_item",
                payload={"optionIndex": 0},
                expected_state_hash="h10",
                command_id="cmd-same-id",
                acquire_lease=True,
            )
            self.assertTrue(dec_b.allowed)
            self.assertIsNotNone(dec_b.lease_token)
            b_lease["token"] = dec_b.lease_token

        self.client._after_complete_before_finally_hook = _acquire_b_same_id_before_a_finally
        try:
            code_a, body_a = self.client.submit_world_action(
                "store_buy_item", payload={"optionIndex": 0}, expected_state_hash="h10", command_id="cmd-same-id"
            )
        finally:
            self.client._after_complete_before_finally_hook = None

        self.assertEqual(code_a, 200)
        self.assertTrue(body_a["ok"])

        # B's lease MUST STILL BE HELD even though A's outer finally executed release_lease_if_held("cmd-same-id", tok_A)!
        self.assertIsNotNone(self.gate.active_command)
        self.assertEqual(self.gate.active_command.command_id, "cmd-same-id")
        self.assertEqual(self.gate.active_command.lease_token, b_lease["token"])

        # Third caller C MUST be blocked with 403 COMMAND_IN_FLIGHT and ZERO HTTP sent!
        posts_before_c = self.mock.post_count
        code_c, body_c = self.client.submit_world_action(
            "store_buy_item", payload={"optionIndex": 1}, expected_state_hash="h10", command_id="cmd-third-C"
        )
        self.assertEqual(code_c, 403)
        self.assertEqual(body_c["errorCode"], "COMMAND_IN_FLIGHT")
        self.assertEqual(self.mock.post_count, posts_before_c)

        # Releasing with B's token cleans up cleanly.
        self.gate.release_lease_if_held("cmd-same-id", lease_token=b_lease["token"])
        self.assertIsNone(self.gate.active_command)

    def test_e005_route_action_unknown_codes_classify_as_unknown(self) -> None:
        e005_codes = (
            ("DIALOGUE_ADVANCE_UNVERIFIED", 500),
            ("DIALOGUE_ADVANCE_EXCEPTION", 500),
            ("ARK_START_LOADING_PENDING", 504),
            ("ARK_START_UNVERIFIED", 500),
            ("ARK_START_EXCEPTION", 500),
            ("REWARD_CLAIM_UNVERIFIED", 500),
            ("REWARD_CLAIM_PARTIAL", 500),
            ("REWARD_CLAIM_EXCEPTION", 500),
        )
        for err_code, status_code in e005_codes:
            cls = governance.classify_command_result(
                {"commandId": "cmd-e005", "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": err_code},
                expected_command_id="cmd-e005",
                http_status=status_code,
            )
            self.assertEqual(cls.kind, governance.ResultClassification.UNKNOWN, f"{err_code} must classify as UNKNOWN")

    def test_e005hf_p0_3_fail_closed_reconcile_rejects_generic_fields_on_route_actions(self) -> None:
        """E005-HF P0-3 Counterexample: CommandOutcomeEvidence.is_valid() MUST fail-closed by default.
        Submitting {'checked': False} MUST NEVER clear dialogue_advance, ark_start_run, reward_claim_all,
        or any unlisted world command (e.g. camp_heal)."""
        cases = [
            ("dialogue_advance", "DIALOGUE_ADVANCE_UNVERIFIED", 500),
            ("ark_start_run", "ARK_START_LOADING_PENDING", 504),
            ("reward_claim_all", "REWARD_CLAIM_UNVERIFIED", 500),
            ("camp_heal", "ACTION_EVIDENCE_UNVERIFIED", 500),
        ]
        for idx, (action_type, err_code, http_code) in enumerate(cases):
            gate = governance.GovernanceGate()
            client = bridge_client.GameBridgeClient(
                self.client.base_url,
                read_timeout_s=2.0,
                governance_gate=gate,
            )
            cmd_id = f"cmd-fc-{idx}-{action_type}"
            self.mock.next_code = http_code
            self.mock.next_response = {
                "protocolVersion": 1,
                "commandId": cmd_id,
                "commandType": action_type,
                "status": "OUTCOME_UNKNOWN",
                "ok": False,
                "errorCode": err_code,
            }
            client.submit_world_action(action_type, payload={}, expected_state_hash="h1", command_id=cmd_id)
            self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
            self.assertIn(cmd_id, gate.pending_unknown_command_ids)

            self.mock.next_get_res_code = 200
            self.mock.next_get_res_body = {
                "commandId": cmd_id,
                "status": "OUTCOME_UNKNOWN",
                "ok": False,
                "errorCode": err_code,
            }
            self.mock.next_get_world_body = {"sequence": 50 + idx, "stateHash": f"h_after_{idx}", "sceneMode": "overworld"}

            for outcome in ("CONFIRMED_APPLIED", "CONFIRMED_NOT_APPLIED", "CONFIRMED_PARTIAL_EFFECT"):
                fake_ev = governance.CommandOutcomeEvidence(
                    command_id=cmd_id,
                    command_type=action_type,
                    determined_outcome=outcome,
                    evidence_fields={"checked": False},
                    verifier_note="bogus placeholder evidence",
                )
                ok_rec, rep, _ = client.reconcile_world_pending(cmd_id, outcome_evidence=fake_ev)
                self.assertFalse(ok_rec, f"{action_type}/{outcome} must reject {{'checked': False}}")
                self.assertIsNone(rep)
                self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
                self.assertIn(cmd_id, gate.pending_unknown_command_ids)

            # Unlisted command type (camp_heal) must stay fail-closed even with rich ad-hoc evidence fields!
            if action_type == "camp_heal":
                adhoc_ev = governance.CommandOutcomeEvidence(
                    command_id=cmd_id,
                    command_type="camp_heal",
                    determined_outcome="CONFIRMED_APPLIED",
                    evidence_fields={"healed": True, "hpDelta": 20},
                    verifier_note="unlisted action has no registered schema",
                )
                ok_adhoc, _, _ = client.reconcile_world_pending(cmd_id, outcome_evidence=adhoc_ev)
                self.assertFalse(ok_adhoc, "unlisted command type without explicit schema must fail-closed")
                self.assertIn(cmd_id, gate.pending_unknown_command_ids)
