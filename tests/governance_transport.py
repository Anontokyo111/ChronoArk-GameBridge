from copy import deepcopy
import json
from pathlib import Path
import socket
import threading
import unittest
from unittest.mock import Mock, patch
from typing import Any, List
import bridge_client
from tests.stalled_post import stalled_response
import governance
from tests.governance_support import (
    _ENDGAME_ACTIONS, _ENDGAME_DESTINATIONS, _endgame_world_receipt, _valid_reconcile_report,
    _event_window_receipt, GovernanceHttpCase,
)


class CommandHttpTimeoutTests(unittest.TestCase):
    def test_all_known_world_writes_get_a_full_server_budget(self):
        actions = (governance.AUTO_ACTION_TYPES | governance.CONFIRM_ACTION_TYPES) - governance.BATTLE_ACTION_TYPES
        self.assertTrue({"event_choose", "field_event_choose", "world_select_skill", "world_select_item",
                         "camp_next_stage", "use_inventory_item", "reward_claim_all", "overworld_move_direction",
                         "dialogue_choose", "endgame_master_portal_enter"} <= actions)
        for action in actions:
            for timeout_ms in (None, 50, 8_000, 15_000, 60_000):
                with self.subTest(action=action, timeout_ms=timeout_ms):
                    self.assertGreaterEqual(bridge_client._command_http_timeout_s(action, timeout_ms), 35)

    def test_combat_transport_covers_dispatch_and_capped_settlement(self):
        for action, timeout_ms, server_s in (
            ("play_card", None, 38.06),
            ("end_turn", None, 35.06),
            ("exchange_card", None, 23.06),
            ("exchange_card", 25_000, 33.06),
            ("use_fixed_ability", None, 28.06),
            ("use_battle_item", None, 28.06),
            ("select_modal_skill", None, 16.06),
            ("wait_turn", 50, 8.16),
            ("use_battle_item", 60_000, 38.06),
        ):
            with self.subTest(action=action, timeout_ms=timeout_ms):
                self.assertGreaterEqual(bridge_client._command_http_timeout_s(action, timeout_ms), server_s + 5)

    def test_event_client_accepts_receipt_after_old_socket_deadline(self):
        receipt = _event_window_receipt("enforce", "UI_Enforce")
        response = Mock(status=200)
        response.read.return_value = json.dumps(receipt).encode()
        connection = Mock()

        def http_connection(host, port, timeout):
            def receive():
                if timeout < 15.721:
                    raise socket.timeout("socket expired before the server response")
                return response
            connection.getresponse.side_effect = receive
            return connection

        for http_timeout_s in (None, 13):
            with self.subTest(http_timeout_s=http_timeout_s):
                client = bridge_client.GameBridgeClient()
                connection.reset_mock()
                with patch.object(bridge_client.http.client, "HTTPConnection", side_effect=http_connection):
                    status, result = client.submit_action(
                        "event_choose", None, 10, "origin", {"optionIndex": 2},
                        command_id="event-option", http_timeout_s=http_timeout_s)
                self.assertEqual((status, result), (200, receipt))
                connection.endheaders.assert_called_once()
                self.assertFalse(client.governance.pending_unknown_commands)


class BridgeClientGovernanceIntegrationTests(GovernanceHttpCase):
    def test_camp2_stale_state_requires_bound_pre_execution_proof(self):
        # Verbatim JSON values from Sol's authoritative 409 response.
        receipt = json.loads((Path(__file__).parent / "fixtures/camp2_stale_state.json").read_text(encoding="utf-8"))
        session = "1be2aa75462f40adbf7245feeadc6914"
        command_id = "sol-bf7dafc5b6a94791"
        def classify(body):
            return governance.classify_command_result(body, command_id, 409,
                expected_command_type="use_inventory_item", expected_session_id=session,
                expected_fingerprint=receipt["requestFingerprint"]).kind

        clean = governance.ResultClassification.TERMINAL_REJECT_CLEAN
        self.assertEqual(classify(receipt), clean)
        self.assertEqual(classify(dict(receipt, executionStage=None)), clean)
        self.assertEqual(classify(dict(receipt, verification=None)), clean)
        self.mock.next_code, self.mock.next_response = 409, receipt
        code, result = self.client.submit_world_action("use_inventory_item", payload={"itemIndex": 3},
            expected_sequence=8712, expected_state_hash="6be935da1d4d1ba6",
            expected_session_id=session, command_id=command_id)
        self.assertEqual((code, result["status"]), (409, "REJECTED"))
        self.assertEqual(self.gate.state, governance.GovernanceState.AUTONOMOUS)
        self.assertFalse(self.gate.pending_unknown_command_ids)
        ver = receipt["verification"]
        dirty = [dict(receipt, verification=dict(ver, **{k: True}))
                 for k in ("accepted", "executed", "effectObserved")]
        dirty.extend([dict(receipt, executionStage="SIDE_EFFECT_POSSIBLE"),
                      dict(receipt, executionStage=None, verification=None),
                      dict(receipt, verification={"executed": False}),
                      dict(receipt, commandId="other"), dict(receipt, commandType="end_turn"),
                      dict(receipt, requestFingerprint="wrong"), dict(receipt, worldSnapshot=None),
                      dict(receipt, worldSnapshot={"sessionId": "other"})])
        for body in dirty:
            self.assertIn(classify(body), (governance.ResultClassification.UNKNOWN,
                                           governance.ResultClassification.SAFE_STOP))

        self.mock.next_code, self.mock.next_response = 409, dict(receipt, commandId="dirty", verification=dict(ver, executed=True))
        self.client.submit_world_action("use_inventory_item", payload={"itemIndex": 3},
            expected_sequence=8712, expected_state_hash="6be935da1d4d1ba6",
            expected_session_id=session, command_id="dirty")
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

    def test_endgame_routes_submit_through_client_with_bound_approval(self):
        actions = (
            ("overworld_interact_tile", {"x": 4, "y": 5}, False),
            ("overworld_interact_nearby", {}, False),
            ("use_inventory_item", {"itemIndex": 4, "itemKey": "Scroll_Mapping"}, False),
            ("endgame_necklace_open", {}, False),
            ("endgame_necklace_submit", {"itemIndex": 3, "itemKey": "LucysNecklace4"}, True),
            ("endgame_master_portal_enter", {}, True),
            ("endgame_ending_choose", {"optionIndex": 0, "optionLabel": "Continue"}, True),
        )
        for index, (action, payload, requires_approval) in enumerate(actions):
            with self.subTest(action=action):
                binding = dict(payload=payload, expected_battle_id=None, expected_sequence=index,
                               expected_state_hash="endgame", command_id=f"endgame-{index}",
                               expected_session_id="run")
                if action == "overworld_interact_nearby":
                    self.mock.next_response = _endgame_world_receipt(
                        action, payload, "MASTER_MAP_ENTRANCE_ENTERED",
                        dict(sceneMode="master_cutscene", runMeta={"stageKey": "MasterMap"}),
                        command_id=binding["command_id"], sequence=index, before_hash="endgame",
                    )
                code, receipt = self.client.submit_action(action, **binding)
                if requires_approval:
                    self.assertEqual((code, receipt["errorCode"]), (403, "APPROVAL_REQUIRED"))
                    self.assertEqual(self.mock.post_count, index)
                    aid = receipt["approvalId"]
                    self.gate.approve(aid)
                    if payload:
                        changed = dict(binding, payload=dict(payload, itemIndex=999))
                        blocked, rejection = self.client.submit_action(action, approval_id=aid, **changed)
                        self.assertEqual((blocked, rejection["errorCode"]), (403, "APPROVAL_PAYLOAD_MISMATCH"))
                        self.assertEqual(self.mock.post_count, index)
                    _, _, evidence = _ENDGAME_ACTIONS[index - 4]
                    self.mock.next_response = _endgame_world_receipt(
                        action, payload, evidence, _ENDGAME_DESTINATIONS[index - 4],
                        command_id=binding["command_id"], sequence=index, before_hash="endgame",
                    )
                    code, receipt = self.client.submit_action(action, approval_id=aid, **binding)
                self.assertEqual((code, receipt.get("status")), (200, "SUCCEEDED"))
                self.assertEqual(self.mock.post_count, index + 1)
                self.assertEqual(self.mock.received_bodies[-1]["payload"], payload)

    def _approve_endgame(self, action_index):
        action, payload, evidence = _ENDGAME_ACTIONS[action_index]
        original = _endgame_world_receipt(action, payload, evidence, _ENDGAME_DESTINATIONS[action_index])
        self.mock.next_get_world_body = dict(
            sequence=9, stateHash="h9", sessionId="run", sceneMode="overworld",
        )
        self.client.world_snapshot()  # Exercise the normal session cache through the approval path.
        binding = dict(command_type=action, payload=payload, expected_battle_id=None,
                       expected_sequence=9, expected_state_hash="h9", command_id=original["commandId"])
        code, approval = self.client.submit_action(**binding)
        self.assertEqual((code, approval["errorCode"]), (403, "APPROVAL_REQUIRED"))
        self.gate.approve(approval["approvalId"])
        return dict(binding, approval_id=approval["approvalId"]), original

    def _assert_endgame_no_resend(self, original):
        code, blocked = self.client.submit_world_action("overworld_interact_nearby", command_id="next-write")
        self.assertEqual((code, blocked["errorCode"]), (403, "GOVERNANCE_RECONCILIATION_REQUIRED"))
        self.assertFalse(blocked["retryable"])
        self.assertEqual([post["commandId"] for post in self.mock.received_bodies], [original["commandId"]])

    def test_endgame_server_settlement_deadline_stays_unknown_in_history(self):
        binding, original = self._approve_endgame(0)
        error = "NECKLACE_SUBMISSION_UNVERIFIED"
        deadline = deepcopy(original)
        deadline.update(ok=False, status="OUTCOME_UNKNOWN", errorCode=error, executionStage="SIDE_EFFECT_POSSIBLE")
        deadline["verification"].update(effectObserved=False, evidenceType="NONE_UNVERIFIED",
                                         lifecyclePhase=error, retryPolicy="DO_NOT_RETRY_SAME_INTENT")
        self.mock.next_code, self.mock.next_response = 504, deadline
        self.mock.next_get_res_body = deadline
        code, receipt = self.client.submit_action(**binding)
        self.assertEqual((code, receipt), (504, deadline))
        cid = original["commandId"]
        read_status, recorded = self.client.get_result(cid)
        self.assertEqual((read_status, recorded), (200, deadline))
        pending = self.gate.get_pending_unknown(cid)
        classified = governance.classify_recorded_command_result(recorded, read_status, pending)
        self.assertEqual((classified.kind, classified.error_code), (governance.ResultClassification.UNKNOWN, error))
        self.assertFalse(self.client.reconcile_world_pending(cid)[0])
        self.assertEqual(self.mock.result_ids, [cid, cid])
        self._assert_endgame_no_resend(original)

    def test_endgame_disconnect_reads_original_id_and_rejects_bare_history(self):
        binding, original = self._approve_endgame(1)
        cid = original["commandId"]
        self.mock.disconnect_next = True
        self.mock.next_get_res_body = dict(commandId=cid, commandType=original["commandType"], ok=True, status="SUCCEEDED")
        code, receipt = self.client.submit_action(**binding)
        self.assertEqual((code, receipt["errorCode"]), (504, "TRANSPORT_OUTCOME_UNKNOWN"))
        self.assertIn("RemoteDisconnected", receipt["reconciliation"]["transportError"])
        self.assertTrue(receipt["reconciliation"]["recordedResultFound"])
        self.assertEqual(self.mock.result_ids, [cid])
        self.assertFalse(self.client.reconcile_world_pending(cid)[0])
        self.assertEqual(self.mock.result_ids, [cid, cid])
        self._assert_endgame_no_resend(original)

    def test_endgame_client_read_timeout_can_reconcile_matching_choice_without_post(self):
        binding, original = self._approve_endgame(2)
        cid = original["commandId"]
        self.mock.post_release = threading.Event()
        self.mock.next_get_res_code = 404
        try:
            with patch.object(bridge_client, "_command_http_timeout_s", return_value=0.25):
                code, receipt = self.client.submit_action(**binding)
            self.assertEqual((code, receipt["errorCode"]), (504, "TRANSPORT_OUTCOME_UNKNOWN"))
            self.assertTrue(receipt["reconciliation"]["transportError"].startswith(socket.timeout.__name__ + ":"))
            self.assertEqual(receipt["reconciliation"]["resultQueryError"], "HTTP_404")
            self.assertEqual(self.mock.result_ids, [cid])
            self._assert_endgame_no_resend(original)
        finally:
            self.mock.post_release.set()

        self.mock.next_get_res_code = 200
        self.mock.next_get_world_body = original["worldSnapshot"]
        self.mock.next_get_res_body = original
        reconciled, report, _ = self.client.reconcile_world_pending(cid)
        self.assertTrue(reconciled)
        self.assertEqual(report.command_id, cid)
        self.assertEqual(self.mock.result_ids, [cid, cid])
        self.assertEqual(self.mock.post_count, 1)

    def test_endgame_bare_online_success_blocks_the_next_write(self):
        binding, original = self._approve_endgame(0)
        self.mock.next_response = dict(original, verification={})
        code, receipt = self.client.submit_action(**binding)
        self.assertEqual((code, receipt["status"], receipt["errorCode"]),
                         (502, "OUTCOME_UNKNOWN", "INVALID_SETTLEMENT_RECEIPT"))
        self._assert_endgame_no_resend(original)

    def _request_and_approve_battle_a(self, command_id: str = "cmd-bm-a", timeout_ms: int = 8000) -> str:
        code, res = self.client.submit_action(
            "blood_mist_upgrade",
            "battleA",
            5,
            "hashA",
            payload={"targetNode": "camp_1", "level": 1},
            command_id=command_id,
            timeout_ms=timeout_ms,
        )
        self.assertEqual(code, 403)
        self.assertEqual(res["errorCode"], "APPROVAL_REQUIRED")
        self.assertEqual(self.mock.post_count, 0)
        aid = res["approvalId"]
        assert aid is not None
        self.clock.advance(1.0)
        self.client.governance.approve(aid)
        return aid

    def test_hf2r3_item4_all_bound_field_mismatches_including_idempotency_and_timeout_zero_http(self) -> None:
        aid = self._request_and_approve_battle_a(command_id="cmd-bm-a", timeout_ms=8000)

        mismatches = [
            ("true_ending_choice", "battleA", 5, "hashA", {"targetNode": "camp_1", "level": 1}, "cmd-bm-a", 8000, None, "APPROVAL_ACTION_MISMATCH"),
            ("blood_mist_upgrade", "battleA", 5, "hashA", {"targetNode": "camp_2", "level": 1}, "cmd-bm-a", 8000, None, "APPROVAL_PAYLOAD_MISMATCH"),
            ("blood_mist_upgrade", "battleB", 5, "hashA", {"targetNode": "camp_1", "level": 1}, "cmd-bm-a", 8000, None, "APPROVAL_BATTLE_MISMATCH"),
            ("blood_mist_upgrade", "battleA", 6, "hashA", {"targetNode": "camp_1", "level": 1}, "cmd-bm-a", 8000, None, "APPROVAL_SEQUENCE_MISMATCH"),
            ("blood_mist_upgrade", "battleA", 5, "hashB", {"targetNode": "camp_1", "level": 1}, "cmd-bm-a", 8000, None, "APPROVAL_STATE_HASH_MISMATCH"),
            ("blood_mist_upgrade", "battleA", 5, "hashA", {"targetNode": "camp_1", "level": 2}, "cmd-bm-a", 8000, None, "APPROVAL_PAYLOAD_MISMATCH"),
            ("blood_mist_upgrade", "battleB", 99, "hashB", {"targetNode": "camp_1", "level": 1}, "cmd-bm-a", 8000, "battleA:5:hashA", "APPROVAL_STATE_OVERRIDE_REJECTED"),
            # Item 4: changing bound idempotency key (commandId) or settle timeoutMs MUST be rejected with 0 HTTP!
            ("blood_mist_upgrade", "battleA", 5, "hashA", {"targetNode": "camp_1", "level": 1}, "cmd-bm-OTHER", 8000, None, "APPROVAL_COMMAND_ID_MISMATCH"),
            ("blood_mist_upgrade", "battleA", 5, "hashA", {"targetNode": "camp_1", "level": 1}, "cmd-bm-a", 500, None, "APPROVAL_TIMEOUT_MISMATCH"),
            ("blood_mist_upgrade", "battleA", 5, "hashA", {"targetNode": "camp_1", "level": 1}, "cmd-bm-a", None, None, "APPROVAL_TIMEOUT_MISMATCH"),
        ]

        for act, bid, seq, sh, pl, cid, tms, obs_sv, expected_err in mismatches:
            code, res = self.client.submit_action(
                act, bid, seq, sh, payload=pl, command_id=cid, timeout_ms=tms, approval_id=aid, observed_state_version=obs_sv
            )
            self.assertEqual(code, 403, f"expected 403 for {expected_err}")
            self.assertEqual(res["errorCode"], expected_err)
            self.assertEqual(self.mock.post_count, 0, f"HTTP must NOT be sent on {expected_err}")

        # Exact match succeeds with 1 HTTP POST.
        code_ok, res_ok = self.client.submit_action(
            "blood_mist_upgrade",
            "battleA",
            5,
            "hashA",
            payload={"targetNode": "camp_1", "level": 1},
            command_id="cmd-bm-a",
            timeout_ms=8000,
            approval_id=aid,
        )
        self.assertEqual(code_ok, 200)
        self.assertTrue(res_ok["ok"])
        self.assertEqual(self.mock.post_count, 1)
        sent = self.mock.received_bodies[-1]
        self.assertEqual(sent["commandId"], "cmd-bm-a")
        self.assertEqual(sent["timeoutMs"], 8000)

        # Reusing consumed approval -> 403 APPROVAL_ALREADY_USED, post_count still 1.
        code_dup, res_dup = self.client.submit_action(
            "blood_mist_upgrade",
            "battleA",
            5,
            "hashA",
            payload={"targetNode": "camp_1", "level": 1},
            command_id="cmd-bm-a",
            timeout_ms=8000,
            approval_id=aid,
        )
        self.assertEqual(code_dup, 403)
        self.assertEqual(res_dup["errorCode"], "APPROVAL_ALREADY_USED")
        self.assertEqual(self.mock.post_count, 1)

    def test_hf2_p102_expired_approval_zero_http(self) -> None:
        aid = self._request_and_approve_battle_a(command_id="cmd-exp", timeout_ms=8000)
        self.clock.advance(200.0)  # past 120s TTL via test clock only
        code, res = self.client.submit_action(
            "blood_mist_upgrade",
            "battleA",
            5,
            "hashA",
            payload={"targetNode": "camp_1", "level": 1},
            command_id="cmd-exp",
            timeout_ms=8000,
            approval_id=aid,
        )
        self.assertEqual(code, 403)
        self.assertEqual(res["errorCode"], "APPROVAL_EXPIRED")
        self.assertEqual(self.mock.post_count, 0)

    def test_hf2r3_item2_barrier_concurrent_single_use_and_sticky_unknown(self) -> None:
        """Item 2 concurrency barrier tests:
        1) Two threads race to submit the same approved transaction -> strictly 1 HTTP POST.
        2) Thread A injects OUTCOME_UNKNOWN while Thread B injects late STALE_STATE + clear_safe_stop
           + end_turn -> gate stays RECONCILIATION_REQUIRED and end_turn sends 0 HTTP requests.
        """
        aid = self._request_and_approve_battle_a(command_id="cmd-race", timeout_ms=8000)
        b1 = threading.Barrier(2)
        results: List[int] = []
        res_lock = threading.Lock()

        def worker_submit() -> None:
            b1.wait()
            code, _ = self.client.submit_action(
                "blood_mist_upgrade",
                "battleA",
                5,
                "hashA",
                payload={"targetNode": "camp_1", "level": 1},
                command_id="cmd-race",
                timeout_ms=8000,
                approval_id=aid,
            )
            with res_lock:
                results.append(code)

        t1 = threading.Thread(target=worker_submit)
        t2 = threading.Thread(target=worker_submit)
        t1.start()
        t2.start()
        t1.join(3.0)
        t2.join(3.0)

        self.assertEqual(sorted(results), [200, 403])
        self.assertEqual(self.mock.post_count, 1)

        # Phase 2 of barrier test: concurrent OUTCOME_UNKNOWN vs late STALE_STATE + clear_safe_stop + end_turn.
        b2 = threading.Barrier(2)
        after_unknown = threading.Event()
        end_turn_code: List[int] = []

        def worker_unknown() -> None:
            b2.wait()
            self.gate.observe_command_result({"commandId": "cmd-c-unk", "status": "OUTCOME_UNKNOWN", "errorCode": "EFFECT_INDETERMINATE"})
            after_unknown.set()

        def worker_late_stale() -> None:
            b2.wait()
            after_unknown.wait(timeout=2.0)
            self.gate.observe_command_result({"commandId": "cmd-c-stale", "status": "REJECTED", "errorCode": "STALE_STATE"})
            self.gate.clear_safe_stop("attempted premature clear", "battleA:6:h6")
            code, _ = self.client.submit_action("end_turn", "battleA", 6, "h6")
            end_turn_code.append(code)

        ta = threading.Thread(target=worker_unknown)
        tb = threading.Thread(target=worker_late_stale)
        ta.start()
        tb.start()
        ta.join(3.0)
        tb.join(3.0)

        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
        self.assertEqual(end_turn_code, [403])
        self.assertEqual(self.mock.post_count, 1)  # Zero extra HTTP posts!

    def test_select_modal_skill_sends_modal_identity_fields(self) -> None:
        payload = dict(modalSessionId="modal_1", modalRevision=2, modalOptionId="opt_42")
        request = governance.build_authorized_request("select_modal_skill", expected_battle_id="b1",
            expected_sequence=20, expected_state_hash="h20", payload=payload)
        self.mock.next_response = dict(commandId="select", commandType="select_modal_skill", status="SUCCEEDED",
            ok=True, errorCode=None, requestFingerprint=governance._settlement_fingerprint(request),
            verification=dict(accepted=True, executed=True, effectObserved=True, evidenceType="MODAL_CHOICE_VERIFIED"))
        code, res = self.client.select_modal_skill(
            expected_battle_id="b1",
            expected_sequence=20,
            expected_state_hash="h20",
            modal_session_id="modal_1",
            modal_revision=2,
            modal_option_id="opt_42", command_id="select",
        )
        self.assertEqual(code, 200)
        self.assertTrue(res["ok"])
        sent = self.mock.received_bodies[-1]["payload"]
        self.assertEqual(sent["modalSessionId"], "modal_1")
        self.assertEqual(sent["modalRevision"], 2)
        self.assertEqual(sent["modalOptionId"], "opt_42")

    # ==================== HF3 FIX-01 & FIX-02 Tests ====================

    def test_hf3_fix01_mismatched_response_cid_and_cross_battle_reconcile_rejected(self) -> None:
        # Send real cmd-A in battleA, but server returns OUTCOME_UNKNOWN with bogus cmd-B!
        self.mock.next_code = 504
        self.mock.next_response = {"commandId": "cmd-B", "status": "OUTCOME_UNKNOWN", "errorCode": "EFFECT_INDETERMINATE"}
        code, body = self.client.submit_action("end_turn", "battleA", 5, "h5", command_id="cmd-A")
        self.assertEqual(code, 502)
        self.assertEqual(body["errorCode"], "RESPONSE_COMMAND_ID_MISMATCH")
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
        # Gate MUST register actual submitted cmd-A (NOT bogus cmd-B) bound to battleA!
        self.assertIn("cmd-A", self.gate.pending_unknown_command_ids)
        self.assertNotIn("cmd-B", self.gate.pending_unknown_command_ids)
        ep = self.gate.get_pending_unknown("cmd-A").reconciliation_epoch  # type: ignore[union-attr]

        # Reconciling with cmd-B fails.
        self.assertFalse(self.gate.reconcile(_valid_reconcile_report(ep, "cmd-B", "battleA:6:h6")))
        # Reconciling cmd-A with OTHER_BATTLE snapshot version fails!
        self.assertFalse(self.gate.reconcile(_valid_reconcile_report(ep, "cmd-A", "OTHER_BATTLE:99:hOther")))
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Production reconcile_pending() with matching battleA HTTP 200 snapshot + result succeeds!
        self.assertFalse(self.client.reconcile_pending("cmd-A")[0], "bare successful history cannot clear a pending turn")
        self.mock.next_get_res_body = {
            "commandId": "cmd-A", "commandType": "end_turn", "status": "SUCCEEDED", "ok": True, "errorCode": None,
            "requestFingerprint": self.gate.get_pending_unknown("cmd-A").request_fingerprint,
            "verification": dict(accepted=True, executed=True, effectObserved=True, evidenceType="TURN_ADVANCED"),
        }
        ok, rep = self.client.reconcile_pending("cmd-A")
        self.assertTrue(ok)
        self.assertIsNotNone(rep)
        self.assertEqual(self.gate.state, governance.GovernanceState.AUTONOMOUS)

    def test_hf3_fix01_http500_snapshot_fails_closed(self) -> None:
        self.mock.next_get_snap_code = 500
        self.mock.next_get_snap_body = {"ok": False}
        rec = self.client._reconcile_after_transport_failure("cmd-500", "end_turn", "timeout")
        self.assertFalse(rec["reconciliation"]["latestSnapshotRead"])
        self.assertEqual(rec["reconciliation"]["snapshotQueryError"], "HTTP_500")

        # Also prove reconcile_pending fails closed on HTTP 500 snapshot.
        self.gate.observe_command_result({"status": "OUTCOME_UNKNOWN", "errorCode": "TRANSPORT_OUTCOME_UNKNOWN"}, submitted_command_id="cmd-500", submitted_battle_id="battleA")
        ok, _ = self.client.reconcile_pending("cmd-500", prior_effect_determined=True)
        self.assertFalse(ok)
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

    def test_hf3_fix02_barrier_gate_to_post_race_revokes_send_zero_http(self) -> None:
        """Exact Astra HF3-P1-02 repro: Thread A passes evaluate_action(), pauses on Barrier,
        Thread B triggers RECONCILIATION_REQUIRED, Thread A resumes -> SEND_PERMIT_REVOKED, 0 POSTs!"""
        entered_before_send = threading.Event()
        release_thread_a = threading.Event()

        def before_send_hook() -> None:
            entered_before_send.set()
            release_thread_a.wait(timeout=3.0)

        self.client._before_send_hook = before_send_hook
        out: List[Any] = []

        def thread_a() -> None:
            out.append(self.client.submit_action("end_turn", "battleA", 5, "h5", command_id="cmd-race-a"))

        ta = threading.Thread(target=thread_a)
        ta.start()
        self.assertTrue(entered_before_send.wait(timeout=2.0))

        # Thread B transitions governance into RECONCILIATION_REQUIRED while Thread A is paused before send!
        self.gate.observe_command_result(
            {"status": "OUTCOME_UNKNOWN", "errorCode": "EFFECT_INDETERMINATE"},
            submitted_command_id="cmd-b-unk",
            submitted_battle_id="battleA",
        )
        release_thread_a.set()
        ta.join(3.0)

        self.assertEqual(len(out), 1)
        code, body = out[0]
        self.assertEqual(code, 403)
        self.assertEqual(body["errorCode"], "SEND_PERMIT_REVOKED")
        self.assertEqual(self.mock.post_count, 0)
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

    def test_hf3_fix02_empty_dict_and_http500_fail_closed(self) -> None:
        # Direct empty dict {} fails closed!
        g_standalone = governance.GovernanceGate()
        self.assertEqual(g_standalone.observe_command_result({}), governance.GovernanceState.SAFE_STOP)

        # HTTP 200 with empty dict {} on submit_action fails closed into RECONCILIATION_REQUIRED bound to real cid!
        self.mock.next_code = 200
        self.mock.next_response = {}
        code, body = self.client.submit_action("end_turn", "battleA", 5, "h5", command_id="cmd-empty-resp")
        self.assertEqual(code, 502)
        self.assertEqual(body["status"], "OUTCOME_UNKNOWN")
        self.assertFalse(body["ok"])
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
        self.assertIn("cmd-empty-resp", self.gate.pending_unknown_command_ids)

    # ==================== HF4 Command Lifecycle & 5 Safety Invariants ====================

    def test_hf4_i05_string_false_and_404_never_reconcile(self) -> None:
        self.gate.observe_command_result(
            {"status": "OUTCOME_UNKNOWN", "errorCode": "TRANSPORT_OUTCOME_UNKNOWN"},
            submitted_command_id="cmd-i05",
            submitted_battle_id="battleA",
        )
        # String "false" MUST NOT be coerced via bool("false") -> True!
        ok1, rep1 = self.client.reconcile_pending("cmd-i05", prior_effect_determined="false")  # type: ignore[arg-type]
        self.assertFalse(ok1)
        self.assertIsNone(rep1)
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # /result/cmd-i05 returning 404 (even with HTTP 200 snapshot!) MUST NOT reconcile!
        self.mock.next_get_res_code = 404
        self.mock.next_get_res_body = {"ok": False, "errorCode": "COMMAND_NOT_FOUND"}
        ok2, rep2 = self.client.reconcile_pending("cmd-i05", prior_effect_determined=True)
        self.assertFalse(ok2)
        self.assertIsNone(rep2)
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

    def test_hf4_i01_i02_counterexample_b_timeout_reconcile_blocks_c_zero_http(self) -> None:
        """Exact Counterexample B: POST A times out -> GET /result/A blocks -> concurrent C MUST be blocked with 0 POSTs!"""
        # The POST and its /result lookup run on independent server threads.
        # Hold A's response until C is rejected and verify which POST actually arrived.
        release_post = threading.Event()
        self.mock.post_release = release_post
        entered_get_res = threading.Event()
        release_get_res = threading.Event()
        self.mock.get_res_entered = entered_get_res
        self.mock.get_res_release = release_get_res

        res_a: List[Any] = []

        def run_a() -> None:
            with stalled_response(self.mock.post_received, release_post) as timeout:
                status, _ = self.client.submit_action("end_turn", "battleA", 5, "h5",
                    command_id="cmd-A-timeout", http_timeout_s=3.0)
                res_a.append((status, timeout.is_set()))

        ta = threading.Thread(target=run_a)
        ta.start()
        try:
            self.assertTrue(self.mock.post_received.wait(timeout=4.0), repr(res_a))
            self.assertTrue(entered_get_res.wait(timeout=3.0), repr(res_a))
            code_c, body_c = self.client.submit_action("end_turn", "battleA", 5, "h5", command_id="cmd-C-sneak")
            self.assertEqual(code_c, 403)
            self.assertEqual(body_c["errorCode"], "GOVERNANCE_RECONCILIATION_REQUIRED")
            self.assertEqual(self.mock.post_count, 1)
            self.assertEqual([body["commandId"] for body in self.mock.received_bodies], ["cmd-A-timeout"])
        finally:
            release_get_res.set()
            release_post.set()
            ta.join(3.0)
        self.assertFalse(ta.is_alive())
        self.assertEqual(res_a, [(504, True)], "Expected a response timeout after delivery")
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
        self.assertIn("cmd-A-timeout", self.gate.pending_unknown_command_ids)

    def test_hf4_i02_single_writer_blocks_concurrent_command_in_flight(self) -> None:
        entered = threading.Event()
        release = threading.Event()

        def hook() -> None:
            entered.set()
            release.wait(timeout=3.0)

        self.client._before_send_hook = hook
        out_a: List[Any] = []
        ta = threading.Thread(target=lambda: out_a.append(self.client.submit_action("end_turn", "battleA", 5, "h5", command_id="cmd-sw-A")))
        ta.start()
        self.assertTrue(entered.wait(timeout=2.0))

        # Concurrent B MUST be rejected immediately by single-writer lease with 0 POSTs!
        code_b, body_b = self.client.submit_action("end_turn", "battleA", 5, "h5", command_id="cmd-sw-B")
        self.assertEqual(code_b, 403)
        self.assertEqual(body_b["errorCode"], "COMMAND_IN_FLIGHT")
        self.assertEqual(self.mock.post_count, 0)

        self.mock.next_response = {
            "commandId": "cmd-sw-A", "commandType": "end_turn", "status": "SUCCEEDED", "ok": True, "errorCode": None,
            "requestFingerprint": self.gate.active_command.request_fingerprint,
            "verification": dict(accepted=True, executed=True, effectObserved=True, evidenceType="TURN_ADVANCED"),
        }
        release.set()
        ta.join(3.0)
        self.assertEqual(out_a[0][0], 200)
        self.assertEqual(self.mock.post_count, 1)

    def test_hf4_i04_missing_cid_mismatched_cid_and_list_status_fail_closed(self) -> None:
        cases = [
            ("cmd-i04-missing", {"status": "SUCCEEDED", "ok": True}, "RESPONSE_MISSING_COMMAND_ID"),
            ("cmd-i04-wrongb", {"commandId": "cmd-B", "status": "SUCCEEDED", "ok": True}, "RESPONSE_COMMAND_ID_MISMATCH"),
            ("cmd-i04-listst", {"commandId": "cmd-i04-listst", "status": ["SUCCEEDED"], "ok": True}, "RESPONSE_INVALID_STATUS_TYPE"),
        ]
        for cid, bad_resp, expected_err in cases:
            # Fresh gate per case
            self.client.governance = governance.GovernanceGate(clock=self.clock)
            self.mock.next_code = 200
            self.mock.next_response = bad_resp
            code, body = self.client.submit_action("end_turn", "battleA", 5, "h5", command_id=cid)
            self.assertEqual(code, 502, expected_err)
            self.assertFalse(body["ok"], expected_err)
            self.assertEqual(body["status"], "OUTCOME_UNKNOWN", expected_err)
            self.assertEqual(body["commandId"], cid, expected_err)
            self.assertEqual(body["errorCode"], expected_err)
            self.assertEqual(self.client.governance.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
            self.assertIn(cid, self.client.governance.pending_unknown_command_ids)

    def test_hf5_01_truncated_http_response_records_unknown_and_releases_lease(self) -> None:
        import socket as _sock
        srv = _sock.socket(_sock.AF_INET, _sock.SOCK_STREAM)
        srv.bind(("127.0.0.1", 0))
        port = srv.getsockname()[1]
        srv.listen(1)

        def serve_truncated() -> None:
            conn, _ = srv.accept()
            try:
                conn.recv(4096)
                # Claim Content-Length: 500 but send only 10 bytes and close -> http.client.IncompleteRead!
                conn.sendall(b"HTTP/1.1 200 OK\r\nContent-Length: 500\r\nContent-Type: application/json\r\n\r\n{\"partial\"")
            finally:
                conn.close()
                srv.close()

        t = threading.Thread(target=serve_truncated, daemon=True)
        t.start()
        gate = governance.GovernanceGate(clock=self.clock)
        cli = bridge_client.GameBridgeClient(base_url=f"http://127.0.0.1:{port}", read_timeout_s=2.0, governance_gate=gate)
        code, body = cli.submit_action("end_turn", "battleA", 1, "h1", command_id="cmd-hf5-trunc")
        t.join(2.0)

        self.assertEqual(code, 504)
        self.assertEqual(body["status"], "OUTCOME_UNKNOWN")
        self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
        self.assertIn("cmd-hf5-trunc", gate.pending_unknown_command_ids)
        self.assertIsNone(gate.active_command)  # Lease MUST be released!

    def test_hf5_02_atomic_transmit_if_permitted_blocks_race(self) -> None:
        gate = governance.GovernanceGate(clock=self.clock)
        dec = gate.evaluate_action("end_turn", expected_battle_id="battleA", expected_sequence=1, expected_state_hash="h1", command_id="cmd-hf5-race", acquire_lease=True)
        self.assertTrue(dec.allowed)
        # Concurrent protection enters BEFORE transmit_if_permitted runs:
        gate.mark_transport_unknown("other-cmd", "battleA", "external_trigger")
        sent = []
        permitted = gate.transmit_if_permitted("cmd-hf5-race", lambda: sent.append(True))
        self.assertFalse(permitted)
        self.assertEqual(sent, [])
        self.assertIsNone(gate.active_command)

    def test_hf5_04_reconcile_stale_state_enters_safe_stop(self) -> None:
        self.mock.next_get_res_code = 200
        self.mock.next_get_res_body = {
            "commandId": "cmd-hf5-stale",
            "commandType": "end_turn",
            "status": "REJECTED",
            "ok": False,
            "errorCode": "STALE_STATE",
        }
        self.mock.next_get_snap_code = 200
        self.mock.next_get_snap_body = {
            "state": {"battleId": "battleA", "sequence": 7, "stateHash": "h7"}
        }
        self.gate.mark_transport_unknown("cmd-hf5-stale", "battleA", "timeout")
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        ok, report = self.client.reconcile_pending("cmd-hf5-stale")
        self.assertTrue(ok)
        self.assertIsNotNone(report)
        # HF5-04: STALE_STATE on reconciliation MUST enter SAFE_STOP, NOT AUTONOMOUS!
        self.assertEqual(self.gate.state, governance.GovernanceState.SAFE_STOP)
        self.assertEqual(self.gate.pending_unknown_command_ids, set())
