"""Offline regressions for ARCH-E002 world actions and reconciliation."""

import json
import os
import unittest
from typing import Any, Dict, List
from unittest.mock import Mock, patch

import e2e_run_agent
from bridge_client import GameBridgeClient
from governance import (
    CommandOutcomeEvidence,
    GovernanceGate,
    GovernanceState,
    ReconciliationReport,
)


class _DummyClient:
    def __init__(self) -> None:
        self.governance = GovernanceGate()


class ArchE002Tests(unittest.TestCase):
    def test_credit_confirmation_waits_for_the_bound_action_and_receipt(self):
        agent = e2e_run_agent.SimpleExternalAgent(_DummyClient(), evidence_path=os.devnull)
        agent._submit_world = Mock(return_value=(500, {"status": "OUTCOME_UNKNOWN"}))
        world = {"sceneMode": "reward", "rewardDetail": {"confirmOnly": True, "itemCount": 1},
                 "stateHash": "bound", "decisionReadiness": "TRANSITIONING"}
        agent._step_world(world)
        world["decisionReadiness"] = "READY"
        agent._step_world(world)
        agent._submit_world.assert_not_called()
        world["availableWorldActions"] = [{"commandType": "reward_claim_all", "enabled": True}]
        agent._step_world(world)
        agent._submit_world.assert_called_once_with(world, "reward_claim_all", {})
        self.assertEqual(agent.rewards_claimed, 0)

    def test_camp_save_blind_spot_replay_never_skips_dialogue(self) -> None:
        """Replay Astra's Addendum / Sol E004 Camp Save scenario: isChoice=true, choices=[], canSkip=true."""
        captured_submissions: List[Dict[str, Any]] = []
        agent = e2e_run_agent.SimpleExternalAgent(_DummyClient(), evidence_path=os.devnull)
        agent._log = lambda entry: None
        agent._submit_world = lambda world, cmd_type, payload: captured_submissions.append(
            {"commandType": cmd_type, "payload": payload}
        )

        camp_save_snapshot: Dict[str, Any] = {
            "sceneMode": "dialogue",
            "stateHash": "live_camp_save_hash",
            "sequence": 900,
            "decisionReadiness": "READY",
            "dialogue": {
                "speaker": "",
                "text": "Save and quit?",
                "nowPrinting": False,
                "canSkip": True,
                "isChoice": True,
                "choices": [],
            },
        }

        # 1) Unreadable choice (isChoice=True, choices=[]) MUST NOT emit dialogue_skip or dialogue_advance!
        done = agent._step_world(camp_save_snapshot)
        self.assertFalse(done)
        self.assertEqual(captured_submissions, [], "Must send ZERO commands when dialogue choices are unreadable")

        # 2) Explicit decisionReadiness == UNREADABLE_DECISION MUST also yield without sending commands.
        blind_world = dict(camp_save_snapshot, decisionReadiness="UNREADABLE_DECISION", unreadableDecisionReason="DIALOGUE_CHOICE_UNREADABLE")
        agent._step_world(blind_world)
        self.assertEqual(captured_submissions, [])

        # 3) Control A: plain non-choice dialogue (isChoice=False, canSkip=True) still skips normally.
        plain_world = dict(
            camp_save_snapshot,
            decisionReadiness="READY",
            dialogue=dict(camp_save_snapshot["dialogue"], isChoice=False, choices=[]),
        )
        agent._step_world(plain_world)
        self.assertEqual(len(captured_submissions), 1)
        self.assertEqual(captured_submissions[0]["commandType"], "dialogue_skip")

        captured_submissions.clear()
        agent._step_world(dict(plain_world, dialogue=dict(plain_world["dialogue"], skipActive=True)))
        self.assertEqual(captured_submissions, [], "Native fast-forward already advances the dialogue")

        # 4) Control B: readable choice dialogue selects the first interactable ChoiceButton.
        captured_submissions.clear()
        readable_choice_world = dict(
            camp_save_snapshot,
            decisionReadiness="READY",
            dialogue=dict(
                camp_save_snapshot["dialogue"],
                isChoice=True,
                choices=[
                    {"index": 0, "text": "Disabled Option", "interactable": False},
                    {"index": 1, "text": "Cancel", "interactable": True},
                ],
            ),
        )
        agent._step_world(readable_choice_world)
        self.assertEqual(len(captured_submissions), 1)
        self.assertEqual(captured_submissions[0]["commandType"], "dialogue_choose")
        self.assertEqual(captured_submissions[0]["payload"], {"optionIndex": 1})

    def _pending(self, action="event_choose", payload=None, via_response=False, session_id=None):
        client = GameBridgeClient()
        gate = client.governance
        lease = gate.evaluate_action(
            action_type=action, payload={"optionIndex": 0} if payload is None else payload,
            command_id="first", expected_sequence=100, expected_state_hash="h100", acquire_lease=True,
            expected_session_id=session_id,
        )
        self.assertTrue(lease.allowed)
        if via_response:
            gate.complete_command(
                "first", action, None, 500,
                {"commandId": "first", "commandType": action, "status": "OUTCOME_UNKNOWN", "ok": False},
                lease_token=lease.lease_token,
            )
        else:
            gate.mark_transport_unknown("first", None, "TRANSPORT_DROP", lease_token=lease.lease_token)
        self.assertEqual(gate.state, GovernanceState.RECONCILIATION_REQUIRED)
        client.world_snapshot_checked = lambda: (200, self._snapshot())
        return client

    @staticmethod
    def _snapshot(**overrides):
        return {
            "sceneMode": "overworld", "sequence": 101, "stateHash": "h101",
            "decisionReadiness": "READY", "writeProtection": {}, **overrides,
        }

    @staticmethod
    def _recorded_result(**overrides):
        return {
            "commandId": "first", "commandType": "event_choose", "status": "SUCCEEDED", "ok": True,
            "verification": {
                "accepted": True, "executed": True, "effectObserved": True, "evidenceType": "EVENT_OPTION_APPLIED",
                "riskTier": "IRREVERSIBLE", "provenFacts": ["event_option_clicked:0"],
                "openQuestions": None, "retryPolicy": "DO_NOT_RETRY_SAME_INTENT",
            },
            **overrides,
        }

    def test_dropped_camp_leave_response_reads_original_receipt_and_never_resends(self):
        client = self._pending(action="camp_leave", payload={}, session_id="camp-session")
        pending = client.governance.get_pending_unknown("first")
        world = self._snapshot(sessionId="camp-session")
        read_ids = []
        client.world_snapshot_checked = lambda: (200, dict(world, sequence=102))
        client.submit_world_action = lambda *args, **kwargs: self.fail("reconciliation must not resend camp_leave")

        def get_result(command_id):
            read_ids.append(command_id)
            return 200, self._recorded_result(commandType="camp_leave", requestFingerprint=pending.request_fingerprint,
                errorCode=None, executionStage="COMPLETED", worldSnapshot=world, verification={
                "accepted": True, "executed": True, "effectObserved": True,
                "lifecyclePhase": "CAMP_LEFT", "beforeSequence": 100, "afterSequence": 101,
                "beforeStateHash": "h100", "afterStateHash": "h101",
                "evidenceType": "CAMP_LEFT", "provenFacts": ["ui_closed:CampUI"],
                "riskTier": "REVERSIBLE", "retryPolicy": "REOBSERVE_AND_DECIDE",
            })

        client.get_result = get_result
        ok, report, _ = client.reconcile_world_pending("first")
        self.assertTrue(ok)
        self.assertEqual(read_ids, ["first"])
        self.assertEqual(report.command_id, "first")
        self.assertEqual(client.governance.state, GovernanceState.AUTONOMOUS)

    def test_caller_factored_evidence_cannot_reconcile_404(self):
        client = self._pending()
        receipt = self._recorded_result()
        client.get_result = lambda _: (404, receipt)
        fabricated = CommandOutcomeEvidence(
            command_id="first", command_type="event_choose", determined_outcome="CONFIRMED_APPLIED",
            evidence_fields=dict(receipt["verification"], receiptSource="server_factored_receipt"),
            verifier_note="Caller-supplied receipt",
        )
        self.assertFalse(fabricated.is_valid("first", "event_choose"))
        self.assertFalse(client.reconcile_world_pending("first", outcome_evidence=fabricated)[0])
        report = ReconciliationReport(
            reconciliation_epoch=client.governance.get_pending_unknown("first").reconciliation_epoch,
            command_id="first", evidence_source="bridge_readonly_reconcile",
            snapshot_read=True, observed_state_version="world:101:h101",
            recorded_result_checked=True, prior_effect_determined=True,
            recorded_result=receipt, recorded_http_status=200,
        )
        self.assertFalse(client.governance.reconcile(report))
        self.assertEqual(client.governance.state, GovernanceState.RECONCILIATION_REQUIRED)

    def test_factored_receipt_binds_status_action_id_and_verified_effect(self):
        base = self._recorded_result()["verification"]
        for code, result in (
            (404, self._recorded_result()),
            (200, self._recorded_result(commandId="unrelated")),
            (200, self._recorded_result(commandType="dialogue_choose")),
            (200, self._recorded_result(commandType=None)),
            (200, self._recorded_result(verification=dict(base, effectObserved=False))),
            (200, self._recorded_result(verification=dict(base, retryPolicy="SAFE_TO_RETRY"))),
            (200, self._recorded_result(verification=dict(base, openQuestions=["pending"]))),
        ):
            with self.subTest(code=code, result=result):
                client = self._pending()
                client.get_result = lambda _: (code, result)
                self.assertFalse(client.reconcile_world_pending("first")[0])
                self.assertEqual(client.governance.state, GovernanceState.RECONCILIATION_REQUIRED)
        client = self._pending()
        client.get_result = lambda _: (200, self._recorded_result())
        self.assertTrue(client.reconcile_world_pending("first")[0])
        self.assertEqual(client.governance.state, GovernanceState.AUTONOMOUS)

    def test_only_explicit_server_verified_partial_effect_enters_safe_stop(self):
        client = self._pending(action="reward_claim_all", payload={})
        result = self._recorded_result(
            commandType="reward_claim_all", status="OUTCOME_UNKNOWN", ok=False, errorCode="REWARD_CLAIM_PARTIAL",
        )
        result["verification"].update(
            evidenceType="NONE_UNVERIFIED", effectObserved=False,
            provenFacts=["delivered:WeakPotionx1"], openQuestions=["delivery_incomplete"],
        )
        client.get_result = lambda _: (200, result)
        self.assertFalse(client.reconcile_world_pending("first")[0])
        self.assertEqual(client.governance.state, GovernanceState.RECONCILIATION_REQUIRED)
        result["verification"]["evidenceType"] = "FACTORED_PARTIAL_EFFECT"
        self.assertTrue(client.reconcile_world_pending("first")[0])
        self.assertEqual(client.governance.state, GovernanceState.SAFE_STOP)

    def test_archive_requires_newer_snapshot_with_matching_version_and_readiness(self):
        gate = self._pending().governance
        for version, snapshot in (
            ("world:99:h99", self._snapshot(sequence=99, stateHash="h99")),
            ("world:100:h100", self._snapshot(sequence=100, stateHash="h100")),
            ("world:101:h101", self._snapshot(sequence=102)),
            ("world:101:wrong_hash", self._snapshot()),
            ("battle:101:h101", self._snapshot()),
            ("world:101:hash_err", self._snapshot(stateHash="hash_err")),
            ("world:101:h101", self._snapshot(sequence=True)),
            ("world:101:h101", self._snapshot(decisionReadiness="UNREADABLE_DECISION")),
            ("world:101:h101", self._snapshot(dialogue={"isChoice": True, "choices": []})),
            ("world:101:h101", self._snapshot(writeProtection={"drawWriteBlocked": True})),
            ("world:101:h101", self._snapshot(writeProtection={"drawWriteBlocked": "false"})),
            ("world:101:h101", self._snapshot(writeProtection=None)),
            ("world:101:h101", self._snapshot(sceneMode="unknown")),
        ):
            with self.subTest(version=version, snapshot=snapshot):
                self.assertFalse(gate.archive_history_unknown_and_resume("first", version, snapshot, "re-observed"))
                self.assertEqual(gate.state, GovernanceState.RECONCILIATION_REQUIRED)

    def test_archived_intent_blocks_same_payload_under_new_id_until_explicit_clear(self):
        for via_response in (False, True):
            with self.subTest(via_response=via_response):
                original_payload = {"optionIndex": 0, "characterKey": "Lucy"}
                client = self._pending(payload=original_payload, via_response=via_response)
                gate = client.governance
                original_payload["optionIndex"] = 9
                self.assertTrue(client.archive_world_pending("first", "re-observed"))
                self.assertEqual(gate.state, GovernanceState.AUTONOMOUS)
                self.assertEqual(gate.archived_history_unknown["first"]["historicalStatus"], "HISTORY_UNKNOWN")

                def attempt(payload):
                    return gate.evaluate_action(
                        action_type="event_choose", payload=payload, command_id="new-id",
                        expected_sequence=102, expected_state_hash="h102",
                    )

                same_intent = {"characterKey": "Lucy", "optionIndex": 0}
                self.assertEqual(attempt(same_intent).error_code, "GOVERNANCE_ARCHIVED_INTENT_BLOCKED")
                self.assertTrue(attempt(dict(same_intent, optionIndex=1)).allowed)
                self.assertFalse(gate.clear_archived_intent_block("first", " "))
                self.assertTrue(gate.clear_archived_intent_block("first", "Operator reviewed the original intent."))
                self.assertTrue(attempt(same_intent).allowed)
                self.assertEqual(gate.archived_history_unknown["first"]["historicalStatus"], "HISTORY_UNKNOWN")

    def test_camp_agent_opens_optional_item_panel_once_then_can_leave(self):
        sent = []
        agent = e2e_run_agent.SimpleExternalAgent(_DummyClient(), evidence_path=os.devnull)

        def submit(_world, action, _payload):
            sent.append(action)
            return 200, {"ok": True}

        agent._submit_world = submit
        camp = {
            "sceneMode": "camp",
            "availableWorldActions": [
                {"commandType": "camp_use_item"}, {"commandType": "camp_heal"}, {"commandType": "camp_leave"},
            ],
        }
        self.assertFalse(agent._step_world(camp))
        self.assertFalse(agent._step_world({
            "sceneMode": "modal_popup", "activeUiType": "UI_Camp",
            "availableWorldActions": [{"commandType": "world_cancel_ui", "enabled": True, "payload": {}}],
        }))
        self.assertFalse(agent._step_world(camp))
        self.assertEqual(sent, ["camp_use_item", "world_cancel_ui", "camp_leave"])
        camp["availableWorldActions"] = [
            {"commandType": "camp_use_item", "enabled": False}, {"commandType": "camp_leave"},
        ]
        self.assertFalse(agent._step_world(camp))
        self.assertEqual(sent[-1], "camp_leave")


class DefeatHistoryTests(unittest.TestCase):
    def test_only_verified_defeat_reconciles_on_a_newer_outside_snapshot(self):
        client = GameBridgeClient()
        source = {"state": dict(sessionId="session", battleId="original", sequence=10, stateHash="h10")}
        with patch.object(client, "_request_json", return_value=(200, source)):
            client.decision_snapshot()
        with patch("bridge_client.http.client.HTTPConnection") as connection:
            response = connection.return_value.getresponse.return_value
            response.status = 504
            response.read.return_value = json.dumps(dict(commandId="defeat", commandType="end_turn",
                                                        status="OUTCOME_UNKNOWN", ok=False)).encode()
            client.submit_action("end_turn", "original", 10, "h10", command_id="defeat")

        pending = client.governance.get_pending_unknown("defeat")
        self.assertEqual(pending.session_id, "session")
        verification = dict(
            accepted=True, executed=True, effectObserved=True, lifecyclePhase="BATTLE_TERMINAL",
            evidenceType="BATTLE_DEFEAT_SETTLED", beforeSequence=11, afterSequence=16,
            beforeStateHash="h10", afterStateHash="h16",
            battleTerminal=dict(commandId="defeat", requestFingerprint=pending.request_fingerprint,
                                sessionId="session", sourceBattleId="original", sourceTurn=3, triggerSeq=12,
                                terminalSeq=14, nativeEndType=1, outcome="DEFEAT_GAME_OVER",
                                actionEvidenceType="TURN_END_ENTERED_ENEMY_TURN"),
        )
        outside = dict(sessionId="session", battleId=None, inBattle=False, status="outside", sequence=17, stateHash="h17")
        receipt = dict(commandId="defeat", commandType="end_turn", requestFingerprint=pending.request_fingerprint,
                       status="SUCCEEDED", ok=True, errorCode=None, verification=verification,
                       snapshot={"state": dict(outside, sequence=16, stateHash="h16")})
        client.get_result = Mock(return_value=(200, receipt))
        for change in ({"sequence": 16}, {"battleId": "different"}, {"status": "ended"},
                       {"sessionId": "different"}, {"inBattle": True}, {"stateHash": "hash_err"}):
            with self.subTest(change=change):
                client.decision_snapshot_checked = Mock(return_value=(200, {"state": dict(outside, **change)}))
                self.assertFalse(client.reconcile_pending("defeat")[0])
        client.decision_snapshot_checked = Mock(return_value=(200, {"state": outside}))
        client.get_result.return_value = (200, dict(receipt, verification=None))
        self.assertFalse(client.reconcile_pending("defeat")[0])
        client.get_result.return_value = (200, receipt)
        self.assertTrue(client.reconcile_pending("defeat")[0])
        self.assertEqual(client.governance.state, GovernanceState.AUTONOMOUS)


class GiftHistoryTests(unittest.TestCase):
    def test_partial_gift_receipt_requires_pending_request_and_no_retry(self):
        from governance import PendingUnknownCommand, ResultClassification, classify_recorded_command_result
        pending = PendingUnknownCommand("cmd", None, 2, "timeout", "gift_item_confirm",
                                        request_fingerprint="fp", modal_session_id="gift")
        v = dict(evidenceType="FACTORED_PARTIAL_EFFECT", lifecyclePhase="GIFT_CLAIM_UNVERIFIED",
                 accepted=True, executed=True, effectObserved=False, riskTier="IRREVERSIBLE",
                 retryPolicy="DO_NOT_RETRY_SAME_INTENT", provenFacts=["credit"], openQuestions=["close"],
                 giftClaim=dict(modalSessionId="gift", expectedCount=2, creditedCount=1,
                                exactDeltaMatched=False, windowClosed=False))
        receipt = dict(commandId="cmd", commandType="gift_item_confirm", requestFingerprint="fp",
                       ok=False, status="OUTCOME_UNKNOWN", errorCode="GIFT_CLAIM_UNVERIFIED", verification=v)
        classify = lambda body: classify_recorded_command_result(body, 200, pending).kind
        self.assertEqual(classify(receipt), ResultClassification.SAFE_STOP)
        self.assertEqual(classify(dict(receipt, requestFingerprint="old")), ResultClassification.UNKNOWN)
        self.assertEqual(classify(dict(receipt, verification=dict(v, retryPolicy="SAFE_TO_RETRY"))),
                         ResultClassification.UNKNOWN)

        gate = GovernanceGate()
        cmd = "gift_item_confirm"
        payload = {"modalSessionId": "gift"}
        permission = gate.evaluate_action(cmd, payload, expected_state_hash="hash", command_id="cmd", acquire_lease=True)
        self.assertTrue(permission.allowed)
        live = dict(receipt, requestFingerprint=gate.active_command.request_fingerprint)
        gate.complete_command("cmd", cmd, None, 409, live, lease_token=permission.lease_token)
        self.assertTrue(gate.clear_safe_stop("reviewed", "world:15:hash"))
        self.assertEqual(gate.evaluate_action(cmd, payload, command_id="retry").error_code, "DO_NOT_RETRY_SAME_INTENT")
        self.assertTrue(gate.evaluate_action(cmd, {"modalSessionId": "new-generation"}, command_id="new").allowed)

if __name__ == "__main__":
    unittest.main()
