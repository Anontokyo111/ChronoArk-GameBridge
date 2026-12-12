"""Task 006 §2, TASK 006-HF, & TASK 006-HF2 (Round 3 Audit Closure) Tests.

Covers:
- Item 1: Scoped reconciliation (reconciliation_epoch + command_id + evidence_source +
  strict exact-type booleans/strings + read_error fail-closed).
- Item 2: Sticky pending unknown outcome (late STALE_STATE, invalid result, approval
  cancel, clear_safe_stop never overwrite/clear it) + threading.Barrier concurrency tests.
- Item 4: Explicit bound request fields (including commandId & timeoutMs) with 0 HTTP on
  mismatch; test clock injected only at GovernanceGate construction (separated from prod time).
"""

from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from copy import deepcopy
import inspect
import json
from pathlib import Path
import re
import socket
import threading
import time
import unittest
from unittest.mock import Mock, patch
from typing import Any, Dict, List, Optional

import bridge_client
from tests.stalled_post import stalled_response
import governance


_ENDGAME_ACTIONS = (
    ("endgame_necklace_submit", {"itemIndex": 3, "itemKey": "LucysNecklace4"}, "NECKLACE_PORTAL_ACTIVATED"),
    ("endgame_master_portal_enter", {}, "UNKNOWN_SPACE_ENTERED"),
    ("endgame_ending_choose", {"optionIndex": 0, "optionLabel": "Continue"}, "ENDING_CHOICE_ADVANCED"),
)
_CAMP_FIELD = {"sceneMode": "overworld", "overworld": {"stageKey": "Stage3_Camp", "mapReady": True}}
_UNKNOWN_SPACE = {"sceneMode": "overworld", "overworld": {"stageKey": "MasterMap", "mapReady": True}}
_ADVANCED_DIALOGUE = {"sceneMode": "dialogue", "dialogue": {"isChoice": False, "lineRevision": 5}}
_ENDGAME_DESTINATIONS = (_CAMP_FIELD, _UNKNOWN_SPACE, _ADVANCED_DIALOGUE)


def _endgame_world_receipt(command, payload, evidence, destination, *, modal=None, status=None,
                           command_id="endgame", sequence=9, before_hash="h9"):
    request = governance.build_authorized_request(
        command, expected_sequence=sequence, expected_state_hash=before_hash, payload=payload,
    )
    return dict(
        protocolVersion=1, commandId=command_id, commandType=command, executionStage="COMPLETED",
        requestFingerprint=governance._settlement_fingerprint(request),
        status=status or ("SUCCEEDED_AWAITING_MODAL_CHOICE" if modal else "SUCCEEDED"),
        ok=True, errorCode=None, modalType=modal,
        worldSnapshot=dict(sessionId="run", sequence=sequence + 3, stateHash="next", **deepcopy(destination)),
        verification=dict(accepted=True, executed=True, effectObserved=True, evidenceType=evidence,
                          lifecyclePhase=evidence, beforeSequence=sequence + 1, beforeStateHash=before_hash,
                          afterSequence=sequence + 3, afterStateHash="next"),
    )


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


class _FakeClock:
    def __init__(self, initial: float = 1000.0) -> None:
        self.t = float(initial)

    def __call__(self) -> float:
        return self.t

    def advance(self, delta: float) -> None:
        self.t += float(delta)


def _sample_brief(action_type: str = "blood_mist_upgrade") -> governance.ApprovalBrief:
    return governance.ApprovalBrief(
        action_type=action_type,
        party_summary="Azar + Pressel Lv1",
        resources_summary="Gold 0, Soul 0",
        route_summary="Misty Garden 1 -> Camp 1",
        prerequisites="Camp 1 reached",
        expected_reward="Relic slot +1, Boss Relic Pouch",
        expected_cost="Enemy HP +25%, Shop +25%",
        failure_risk="Low-Moderate",
        knowledge_confidence="REPORTED",
        recommendation="Approve Blood Mist 1",
    )


def _valid_reconcile_report(
    epoch: int,
    command_id: str,
    state_ver: str = "b1:10:h10",
    source: str = "bridge_readonly_reconcile",
) -> governance.ReconciliationReport:
    return governance.ReconciliationReport(
        reconciliation_epoch=epoch,
        command_id=command_id,
        evidence_source=source,
        snapshot_read=True,
        observed_state_version=state_ver,
        recorded_result_checked=True,
        prior_effect_determined=True,
        unresolved_uncertainty=False,
        read_error=None,
        summary="Verified current snapshot and recorded command result.",
    )


def _event_window_receipt(scene, window):
    return {
        "protocolVersion": 1,
        "commandId": "event-option",
        "commandType": "event_choose",
        "status": "SUCCEEDED",
        "ok": True,
        "errorCode": None,
        "executionStage": "COMPLETED",
        "verification": {
            "evidenceType": "EVENT_OPTION_APPLIED",
            "accepted": True,
            "executed": True,
            "effectObserved": True,
            "beforeSequence": 10,
            "afterSequence": 11,
            "riskTier": "IRREVERSIBLE",
            "retryPolicy": "DO_NOT_RETRY_SAME_INTENT",
            "provenFacts": ["event_option_clicked:2", f"event_window_opened:{window}"],
        },
        "worldSnapshot": {
            "sessionId": "run",
            "sequence": 11,
            "stateHash": "next",
            "sceneMode": scene,
            "activeUiType": window,
        },
    }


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


class GovernanceGateTests(unittest.TestCase):
    def test_event_window_settlement_receipts_are_accepted_live_and_from_history(self):
        pending = governance.PendingUnknownCommand("event-option", None, 1, "transport", command_type="event_choose")
        for scene, window in (
            ("enforce", "UI_Enforce"),
            ("enforce_complete", "UI_EnforceComplete"),
            ("modal_popup", "UnlockWindow"),
            ("event_minigame", "UI_TrialofWisdom"),
            ("event_minigame", "UI_MiniGame_Roulette"),
        ):
            with self.subTest(scene=scene, window=window):
                receipt = _event_window_receipt(scene, window)
                classified = governance.classify_command_result(
                    receipt, "event-option", 200, expected_command_type="event_choose")
                self.assertEqual(classified.kind, governance.ResultClassification.TERMINAL_OK)
                classified = governance.classify_recorded_command_result(receipt, 200, pending)
                self.assertEqual(classified.kind, governance.ResultClassification.TERMINAL_OK)
                receipt["verification"]["effectObserved"] = False
                classified = governance.classify_recorded_command_result(receipt, 200, pending)
                self.assertEqual(classified.kind, governance.ResultClassification.UNKNOWN)

    def test_auto_actions_allowed(self) -> None:
        gate = governance.GovernanceGate()
        for act in (
            "play_card",
            "end_turn",
            "select_modal_skill",
            "wait_turn",
            "use_fixed_ability",
            "overworld_move",
            "camp_heal",
            "bloody_mist_continue",
            "camp_vending_open",
            "store_show_identify",
            "store_show_shelf",
            "overworld_open_map",
            "overworld_close_map",
            "overworld_map_fast_travel",
        ):
            dec = gate.evaluate_action(act)
            self.assertTrue(dec.allowed, act)
            self.assertEqual(dec.state, governance.GovernanceState.AUTONOMOUS)
            self.assertEqual(dec.risk_tier, governance.ActionRiskTier.AUTO)

    def test_r2_irreversible_commands_require_bound_approval(self) -> None:
        for action in ("bloody_mist_apply", "camp_red_wilderness_open", "camp_blood_mist"):
            with self.subTest(action=action):
                gate = governance.GovernanceGate()
                binding = dict(command_id="r2-command", expected_sequence=1, expected_state_hash="camp")
                pending = gate.evaluate_action(action, **binding)
                self.assertEqual(pending.error_code, "APPROVAL_REQUIRED")
                self.assertEqual(pending.risk_tier, governance.ActionRiskTier.CONFIRM)
                gate.approve(pending.approval_id)
                verified = gate.evaluate_action(action, approval_id=pending.approval_id, **binding)
                self.assertTrue(verified.allowed)
                self.assertEqual(verified.risk_tier, governance.ActionRiskTier.CONFIRM)

    def test_endgame_scripted_battle_receipts_are_recognized(self):
        for command in ("play_card", "end_turn", "use_fixed_ability", "use_battle_item"):
            for evidence, modal in (("AZAR_PHASE_DIALOGUE_READY", None), ("AZAR_NEXT_PHASE_READY", None),
                                    ("AZAR_BATTLE_VICTORY", None), ("PROGRAM_MASTER_BATTLE_VICTORY", None),
                                    ("FORGOTTEN_KING_REWARD_READY", "reward"),
                                    ("FORGOTTEN_KING_VICTORY_DIALOGUE_READY", None), ("STANDARD_RUN_CLEAR", None)):
                with self.subTest(command=command, evidence=evidence):
                    receipt = dict(
                        commandId="move", commandType=command, requestFingerprint="bound",
                        status="SUCCEEDED_AWAITING_MODAL_CHOICE" if modal else "SUCCEEDED",
                        ok=True, errorCode=None, modalType=modal,
                        verification=dict(evidenceType=evidence, accepted=True, executed=True,
                                          effectObserved=True, beforeSequence=10, afterSequence=11,
                                          beforeStateHash="origin", afterStateHash="next"),
                        snapshot={"state": {"sessionId": "run", "sequence": 11, "stateHash": "next"}},
                    )
                    kwargs = dict(expected_command_type=command, expected_fingerprint="bound",
                                  expected_session_id="run", submitted_state_version="encounter:10:origin")
                    result = governance.classify_command_result(receipt, "move", 200, **kwargs)
                    self.assertEqual(result.kind, governance.ResultClassification.TERMINAL_OK)
                    receipt["verification"]["afterSequence"] = 10
                    invalid = governance.classify_command_result(receipt, "move", 200, **kwargs)
                    self.assertEqual(invalid.reason, "INVALID_SETTLEMENT_RECEIPT")
                    del receipt["verification"]
                    bare = governance.classify_command_result(receipt, "move", 200, **kwargs)
                    self.assertEqual(bare.reason, "INVALID_SETTLEMENT_RECEIPT")

    def test_turn_modal_receipt_requires_fresh_actionable_choice_in_the_same_battle(self):
        for command, evidence in (("end_turn", "END_TURN_MODAL_CHOICE_READY"),
                                  ("wait_turn", "WAIT_TURN_MODAL_CHOICE_READY")):
            with self.subTest(command=command):
                state = dict(battleId="encounter", sessionId="run", sequence=11, stateHash="next",
                             inBattle=True, battleEnded=False)
                option = dict(optionId="opt_1", interactable=True)
                modal = dict(modalType="SelectSkillList", modalSessionId="modal_1", modalRevision=1,
                             optionsComplete=True, options=[option])
                receipt = dict(
                    commandId="move", commandType=command, requestFingerprint="bound",
                    status="SUCCEEDED_AWAITING_MODAL_CHOICE", ok=True, errorCode=None,
                    modalType="SelectSkillList",
                    verification=dict(evidenceType=evidence, accepted=True, executed=True,
                                      effectObserved=True, beforeSequence=10, afterSequence=11,
                                      beforeStateHash="origin", afterStateHash="next"),
                    snapshot=dict(state=state, modalSelection=modal,
                                  actionReadiness={"reason": "MODAL_SKILL_SELECT_OPEN", "ready": False}),
                )
                kwargs = dict(expected_command_type=command, expected_fingerprint="bound", expected_session_id="run",
                              expected_battle_id="encounter", submitted_state_version="encounter:10:origin")

                def classify():
                    return governance.classify_command_result(receipt, "move", 200, **kwargs)

                self.assertEqual(classify().kind, governance.ResultClassification.TERMINAL_OK)
                option["interactable"] = False
                self.assertEqual(classify().reason, "INVALID_SETTLEMENT_RECEIPT")
                option["interactable"] = True
                state["battleId"] = "other"
                self.assertEqual(classify().reason, "INVALID_SETTLEMENT_RECEIPT")
                state["battleId"] = "encounter"
                receipt["verification"]["evidenceType"] = None
                self.assertEqual(classify().reason, "INVALID_SETTLEMENT_RECEIPT")

    def test_round4_request_fingerprints_match_live_receipts(self):
        azar = "aadf3eba5c6345cfbe8bac45b327e630"
        for command, battle, seq, state_hash, payload, expected in (
            ("dialogue_advance", None, 1368, "7f8a9740f5a8f098", {},
             "9ab06b3ea52a3eddb2ba4829b4e53541c32715306c4d269e6861f9866db17d75"),
            ("exchange_card", azar, 5271, "34761aa450dc57eb", {"cardInstanceId": 102},
             "26416014444ba0155d1f1f310da8fa60a3b24c08a19009bccfb387d0739809be"),
            ("select_modal_skill", azar, 4516, "c0191f03ba5a8774",
             dict(modalSessionId="modal_14", modalRevision=1, modalOptionId="opt_98", modalOptionIndex=0),
             "bdb4689978e48b98e9a95dc4110f6a81c4f251c046c42d289b1b229d5763e6f9"),
            ("select_modal_skill", "bede37bc9847411296f9ee165047c70c", 10785, "d4b7b6d9113b954b",
             dict(modalSessionId="modal_29", modalRevision=1, modalOptionId="opt_10", modalOptionIndex=0),
             "bdcd07db4f5d32a5775003f67b89b243502f05c7c5b7c4ca376e3767415be2bc"),
        ):
            with self.subTest(command=command, sequence=seq):
                request = governance.build_authorized_request(command, battle, seq, state_hash, payload)
                self.assertEqual(governance._settlement_fingerprint(request), expected)

    def test_camp_consumption_requires_reopened_fire_and_debit(self):
        world = dict(sessionId="run", sequence=11, stateHash="next", sceneMode="modal_popup",
                     activeUiType="UI_Camp", campItems=dict(modalSessionId="second", targets=[]))
        facts = ["camp_item_consumed:1", "camp_panel_reopened"]
        evidence = dict(accepted=True, executed=True, effectObserved=True, evidenceType="CAMP_ITEM_CONSUMED",
                        lifecyclePhase="CAMP_ITEM_CONSUMED", beforeSequence=10, afterSequence=11,
                        beforeStateHash="old", afterStateHash="next", riskTier="IRREVERSIBLE",
                        retryPolicy="DO_NOT_RETRY_SAME_INTENT", provenFacts=facts)
        body = dict(commandId="id", commandType="camp_item_select", requestFingerprint="bound",
                    ok=True, errorCode=None, status="SUCCEEDED", verification=evidence, worldSnapshot=world)

        def classify():
            return governance.classify_command_result(body, "id", 200, expected_command_type="camp_item_select",
                expected_fingerprint="bound", expected_session_id="run", submitted_state_version="world:10:old").kind

        self.assertEqual(classify(), governance.ResultClassification.TERMINAL_OK)
        world["activeUiType"] = "UI_Midas"
        self.assertEqual(classify(), governance.ResultClassification.UNKNOWN)
        world["activeUiType"] = "UI_Camp"
        facts.pop(0)
        self.assertEqual(classify(), governance.ResultClassification.UNKNOWN)

    def test_round4_bound_receipts(self):
        for command, evidence, modal in (
            ("play_card", "BOUND_SKILL_USED", "SelectItemUI"),
            ("select_modal_skill", "MODAL_CHOICE_VERIFIED", "SelectItemUI"),
            ("exchange_card", "EXCHANGE_CARD_VERIFIED", "SelectItemUI"),
            ("exchange_card", "EXCHANGE_CARD_CRIMSON_CHOICE", "SelectSkillList"),
            ("select_modal_skill", "MODAL_CHOICE_VERIFIED", None),
            ("end_turn", "TURN_END_ENTERED_ENEMY_TURN", None),
            ("dialogue_advance", "DIALOGUE_PROGRESSED", None),
        ):
            with self.subTest(command=command, modal=modal):
                state = dict(sessionId="run", battleId="battle", sequence=11, stateHash="next",
                             inBattle=True, battleEnded=False)
                receipt = dict(commandId="id", commandType=command, requestFingerprint="bound",
                               status="SUCCEEDED_AWAITING_MODAL_CHOICE" if modal else "SUCCEEDED",
                               ok=True, errorCode=None, modalType=modal, worldSnapshot=state,
                               snapshot=dict(state=state, actionReadiness=dict(ready=False, reason=(
                                   "MODAL_SKILL_SELECT_OPEN" if modal == "SelectSkillList" else "BATTLE_ITEM_CHOICE_OPEN")),
                                             modalSelection=dict(modalType=modal, modalSessionId="relics", modalRevision=1,
                                                 optionsComplete=True, options=[dict(optionId="item_1", interactable=True)])),
                               verification=dict(accepted=True, executed=True, effectObserved=True, evidenceType=evidence,
                                                 lifecyclePhase="DIALOGUE_ADVANCED" if command == "dialogue_advance" else None,
                                                 beforeSequence=10, afterSequence=11, beforeStateHash="old", afterStateHash="next"))

                def classify():
                    return governance.classify_command_result(receipt, "id", 200, expected_command_type=command,
                        expected_fingerprint="bound", expected_session_id="run", expected_battle_id="battle",
                        submitted_state_version="battle:10:old").kind

                self.assertEqual(classify(), governance.ResultClassification.TERMINAL_OK)
                if evidence == "EXCHANGE_CARD_CRIMSON_CHOICE":
                    receipt["status"] = "SUCCEEDED"
                    self.assertEqual(classify(), governance.ResultClassification.UNKNOWN)
                    receipt["status"] = "SUCCEEDED_AWAITING_MODAL_CHOICE"
                receipt["verification"]["effectObserved"] = False
                self.assertEqual(classify(), governance.ResultClassification.UNKNOWN)
                del receipt["verification"]
                receipt["status"] = "SUCCEEDED"
                self.assertEqual(classify(), governance.ResultClassification.UNKNOWN)

    def test_confirm_action_bound_approval_positive_and_single_use(self) -> None:
        clk = _FakeClock(1000.0)
        gate = governance.GovernanceGate(default_approval_ttl_s=60.0, clock=clk)
        payload = {"targetLevel": 1, "campNode": "camp_1"}

        dec1 = gate.evaluate_action(
            "blood_mist_upgrade",
            payload=payload,
            expected_battle_id="world",
            expected_sequence=12,
            expected_state_hash="h12",
            command_id="cmd-bm-1",
            timeout_ms=8000,
            brief=_sample_brief(),
        )
        self.assertFalse(dec1.allowed)
        self.assertEqual(dec1.state, governance.GovernanceState.AWAITING_APPROVAL)
        self.assertEqual(dec1.error_code, "APPROVAL_REQUIRED")
        aid = dec1.approval_id
        assert aid is not None

        clk.advance(5.0)
        dec_unapproved = gate.evaluate_action(
            "blood_mist_upgrade",
            payload=payload,
            expected_battle_id="world",
            expected_sequence=12,
            expected_state_hash="h12",
            command_id="cmd-bm-1",
            timeout_ms=8000,
            approval_id=aid,
        )
        self.assertFalse(dec_unapproved.allowed)
        self.assertEqual(dec_unapproved.error_code, "APPROVAL_NOT_APPROVED")

        clk.advance(5.0)
        gate.approve(aid)
        clk.advance(2.0)
        dec2 = gate.evaluate_action(
            "blood_mist_upgrade",
            payload=payload,
            expected_battle_id="world",
            expected_sequence=12,
            expected_state_hash="h12",
            command_id="cmd-bm-1",
            timeout_ms=8000,
            approval_id=aid,
        )
        self.assertTrue(dec2.allowed)
        self.assertEqual(dec2.state, governance.GovernanceState.AUTONOMOUS)

        clk.advance(3.0)
        dec3 = gate.evaluate_action(
            "blood_mist_upgrade",
            payload=payload,
            expected_battle_id="world",
            expected_sequence=12,
            expected_state_hash="h12",
            command_id="cmd-bm-1",
            timeout_ms=8000,
            approval_id=aid,
        )
        self.assertFalse(dec3.allowed)
        self.assertEqual(dec3.error_code, "APPROVAL_ALREADY_USED")

    # ==================== Item 1: Scoped & Strictly-Typed Reconciliation ====================

    def test_hf2r3_item1_scoped_reconciliation_and_strict_types(self) -> None:
        gate = governance.GovernanceGate()
        gate.observe_command_result({"commandId": "cmd-A", "status": "OUTCOME_UNKNOWN", "errorCode": "EFFECT_INDETERMINATE"})
        ep_a = gate.reconciliation_epoch
        rep_a = _valid_reconcile_report(ep_a, "cmd-A", "b1:1:h1")

        # Reconcile cmd-A cleanly.
        self.assertTrue(gate.reconcile(rep_a))
        self.assertEqual(gate.state, governance.GovernanceState.AUTONOMOUS)

        # Now cmd-B fails with OUTCOME_UNKNOWN (epoch increments to ep_b).
        gate.observe_command_result({"commandId": "cmd-B", "status": "OUTCOME_UNKNOWN", "errorCode": "TRANSPORT_OUTCOME_UNKNOWN"})
        ep_b = gate.reconciliation_epoch
        self.assertGreater(ep_b, ep_a)
        self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Report valid for A MUST NOT clear B!
        self.assertFalse(gate.reconcile(rep_a))
        self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Report with ep_b but wrong commandId MUST NOT clear B!
        self.assertFalse(gate.reconcile(_valid_reconcile_report(ep_b, "cmd-A", "b1:2:h2")))
        self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Malformed reports: string booleans, ints as bools, untrusted source, missing fields, read_error!
        bad_reports: List[Any] = [
            None,
            {"reconciliation_epoch": ep_b, "command_id": "cmd-B"},
            governance.ReconciliationReport(ep_b, "cmd-B", "bridge_readonly_reconcile", "true", "b1:2:h2", True, True, False),  # type: ignore[arg-type]
            governance.ReconciliationReport(ep_b, "cmd-B", "bridge_readonly_reconcile", True, "b1:2:h2", "true", True, False),  # type: ignore[arg-type]
            governance.ReconciliationReport(ep_b, "cmd-B", "bridge_readonly_reconcile", True, "b1:2:h2", True, True, "false"),  # type: ignore[arg-type]
            governance.ReconciliationReport(ep_b, "cmd-B", "bridge_readonly_reconcile", 1, "b1:2:h2", True, True, False),  # type: ignore[arg-type]
            governance.ReconciliationReport(ep_b, "cmd-B", "untrusted_llm_guess", True, "b1:2:h2", True, True, False),
            governance.ReconciliationReport(ep_b, "cmd-B", "bridge_readonly_reconcile", True, "   ", True, True, False),
            governance.ReconciliationReport(ep_b, "cmd-B", "bridge_readonly_reconcile", True, "b1:2:h2", False, True, False),
            governance.ReconciliationReport(ep_b, "cmd-B", "bridge_readonly_reconcile", True, "b1:2:h2", True, True, False, read_error="socket timeout"),
        ]
        for bad in bad_reports:
            self.assertFalse(gate.reconcile(bad), f"must reject malformed report: {bad}")
            self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Valid scoped report for cmd-B succeeds.
        self.assertTrue(gate.reconcile(_valid_reconcile_report(ep_b, "cmd-B", "b1:2:h2")))
        self.assertEqual(gate.state, governance.GovernanceState.AUTONOMOUS)

    # ==================== Item 2: Sticky Unknown Outcome & Concurrency ====================

    def test_hf2r3_item2_sticky_unknown_outcome_survives_late_stale_invalid_and_clear_safe_stop(self) -> None:
        gate = governance.GovernanceGate()
        gate.observe_command_result({"commandId": "cmd-unk-1", "status": "OUTCOME_UNKNOWN", "errorCode": "EFFECT_INDETERMINATE"})
        ep = gate.reconciliation_epoch
        self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Late STALE_STATE MUST NOT overwrite RECONCILIATION_REQUIRED!
        st1 = gate.observe_command_result({"commandId": "cmd-late", "status": "REJECTED", "errorCode": "STALE_STATE"})
        self.assertEqual(st1, governance.GovernanceState.RECONCILIATION_REQUIRED)
        self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Invalid non-dict result MUST NOT overwrite RECONCILIATION_REQUIRED!
        st2 = gate.observe_command_result("corrupt_payload")  # type: ignore[arg-type]
        self.assertEqual(st2, governance.GovernanceState.RECONCILIATION_REQUIRED)
        self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Approval ops MUST raise GovernanceStateError and leave RECONCILIATION_REQUIRED intact!
        for fn in (
            lambda: gate.request_approval("blood_mist_upgrade", {"level": 1}),
            lambda: gate.approve_pending_approval(),
            lambda: gate.cancel_pending_approval(),
        ):
            with self.assertRaises(governance.GovernanceStateError):
                fn()
            self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # clear_safe_stop() MUST NOT clear pending unknown outcome!
        self.assertFalse(gate.clear_safe_stop("operator attempted clear", "b1:2:h2"))
        self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
        self.assertFalse(gate.evaluate_action("end_turn").allowed)

        # Reconciling cmd-unk-1 clears unknown outcome, and because STALE_STATE was also latched,
        # gate transitions safely to SAFE_STOP (NOT AUTONOMOUS) until clear_safe_stop() is also run!
        self.assertTrue(gate.reconcile(_valid_reconcile_report(ep, "cmd-unk-1", "b1:2:h2")))
        self.assertEqual(gate.state, governance.GovernanceState.SAFE_STOP)
        self.assertFalse(gate.evaluate_action("end_turn").allowed)

        # Now explicit clear_safe_stop() restores AUTONOMOUS.
        self.assertTrue(gate.clear_safe_stop("verified snapshot after late stale", "b1:2:h2"))
        self.assertEqual(gate.state, governance.GovernanceState.AUTONOMOUS)
        self.assertTrue(gate.evaluate_action("end_turn").allowed)

    def test_hf2_p101_property_no_approval_op_can_exit_protected_states(self) -> None:
        for protected_state in (governance.GovernanceState.RECONCILIATION_REQUIRED, governance.GovernanceState.SAFE_STOP):
            gate = governance.GovernanceGate()
            dec = gate.evaluate_action(
                "blood_mist_upgrade", {"level": 1}, expected_battle_id="b1", expected_sequence=1, expected_state_hash="h1", command_id="cmd-p"
            )
            assert dec.approval_id is not None
            gate.approve(dec.approval_id)

            if protected_state == governance.GovernanceState.RECONCILIATION_REQUIRED:
                gate.observe_command_result({"commandId": "cmd-p", "status": "OUTCOME_UNKNOWN", "errorCode": "EFFECT_INDETERMINATE"})
            else:
                gate.observe_command_result({"commandId": "cmd-p", "status": "REJECTED", "errorCode": "STALE_MODAL_STATE"})
            self.assertEqual(gate.state, protected_state)

            for fn in (
                lambda: gate.request_approval("blood_mist_upgrade", {"level": 1}),
                lambda: gate.approve(dec.approval_id),
                lambda: gate.approve_pending_approval(),
                lambda: gate.cancel_pending_approval(),
            ):
                with self.assertRaises(governance.GovernanceStateError):
                    fn()
                self.assertEqual(gate.state, protected_state)

            for act in ("end_turn", "play_card", "blood_mist_upgrade"):
                res = gate.evaluate_action(
                    act, {"level": 1}, approval_id=dec.approval_id, expected_battle_id="b1", expected_sequence=1, expected_state_hash="h1", command_id="cmd-p"
                )
                self.assertFalse(res.allowed)
                self.assertEqual(gate.state, protected_state)

    def test_hf2r3_item4_production_apis_do_not_expose_forged_now_parameter(self) -> None:
        for fn in (
            governance.GovernanceGate.evaluate_action,
            governance.GovernanceGate.request_approval,
            governance.GovernanceGate.approve,
            governance.GovernanceGate.approve_pending_approval,
            bridge_client.GameBridgeClient.submit_action,
        ):
            self.assertNotIn("now", inspect.signature(fn).parameters, f"{fn.__qualname__} must not accept caller-forged 'now'")


class _MockServerState:
    def __init__(self) -> None:
        self.lock = threading.Lock()
        self.post_count = 0
        self.received_bodies: List[Dict[str, Any]] = []
        self.result_ids: List[str] = []
        self.next_code = 200
        self.next_response: Optional[Dict[str, Any]] = None
        self.next_get_snap_code = 200
        self.next_get_snap_body: Optional[Dict[str, Any]] = None
        self.next_get_world_code = 200
        self.next_get_world_body: Optional[Dict[str, Any]] = None
        self.next_get_res_code = 200
        self.next_get_res_body: Optional[Dict[str, Any]] = None
        self.get_res_entered: Optional[threading.Event] = None
        self.get_res_release: Optional[threading.Event] = None
        self.post_received = threading.Event()
        self.disconnect_next = False
        self.post_release: Optional[threading.Event] = None


def _make_mock_handler(state: _MockServerState):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, format: str, *args: Any) -> None:
            return

        def do_GET(self) -> None:
            if self.path.startswith("/result/"):
                if state.get_res_entered is not None:
                    state.get_res_entered.set()
                if state.get_res_release is not None:
                    state.get_res_release.wait(timeout=3.0)
                cid = self.path[len("/result/"):]
                with state.lock:
                    state.result_ids.append(cid)
                code = state.next_get_res_code
                resp = state.next_get_res_body if state.next_get_res_body is not None else {
                    "commandId": cid, "status": "SUCCEEDED", "ok": True
                }
            elif self.path.startswith("/world-snapshot"):
                code = state.next_get_world_code
                resp = state.next_get_world_body if state.next_get_world_body is not None else {
                    "sequence": 10,
                    "stateHash": "world_h10",
                    "sceneMode": "overworld",
                    "writeProtection": {
                        "equipWriteBlocked": False,
                        "equipReconciliationReason": None,
                        "upgradeWriteBlocked": False,
                    },
                }
            else:
                code = state.next_get_snap_code
                resp = state.next_get_snap_body if state.next_get_snap_body is not None else {
                    "state": {"battleId": "battleA", "sequence": 5, "stateHash": "h5"}
                }
            raw = json.dumps(resp).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(raw)))
            self.end_headers()
            self.wfile.write(raw)

        def do_POST(self) -> None:
            length = int(self.headers.get("Content-Length", "0"))
            body = json.loads(self.rfile.read(length).decode("utf-8"))
            with state.lock:
                state.post_count += 1
                state.received_bodies.append(body)
                state.post_received.set()
                resp = state.next_response if state.next_response is not None else {
                    "protocolVersion": 1,
                    "commandId": body.get("commandId"),
                    "commandType": body.get("commandType"),
                    "status": "SUCCEEDED",
                    "ok": True,
                }
                code = state.next_code
                state.next_code = 200
                state.next_response = None
                disconnect = state.disconnect_next
                state.disconnect_next = False
                post_release = state.post_release
            if disconnect:
                return
            if post_release is not None:
                post_release.wait(timeout=2.0)
            raw = json.dumps(resp, ensure_ascii=False).encode("utf-8")
            try:
                self.send_response(code)
                self.send_header("Content-Type", "application/json; charset=utf-8")
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)
            except OSError:
                pass

    return Handler


class BridgeClientGovernanceIntegrationTests(unittest.TestCase):
    """End-to-end tests proving GameBridgeClient enforces bound fields, zero HTTP on mismatch, and concurrency safety."""

    def setUp(self) -> None:
        self.clock = _FakeClock(2000.0)
        self.gate = governance.GovernanceGate(default_approval_ttl_s=120.0, clock=self.clock)
        self.mock = _MockServerState()
        self.server = ThreadingHTTPServer(("127.0.0.1", 0), _make_mock_handler(self.mock))
        port = self.server.server_address[1]
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.client = bridge_client.GameBridgeClient(
            f"http://127.0.0.1:{port}", read_timeout_s=2.0, governance_gate=self.gate
        )

    def tearDown(self) -> None:
        self.server.shutdown()
        self.server.server_close()

    def test_camp2_stale_state_requires_bound_pre_execution_proof(self):
        # Verbatim JSON values from Sol's authoritative 409 response.
        receipt = json.loads((Path(__file__).parent / "tests/fixtures/camp2_stale_state.json").read_text(encoding="utf-8"))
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

    def _submit_world_settlement(self, command, evidence, facts, payload=None, sequence=9, **snapshot_changes):
        command_id = f"world-{command}-{sequence}"
        state_hash = f"h{sequence}"
        request = governance.build_authorized_request(
            command, expected_sequence=sequence, expected_state_hash=state_hash, payload=payload,
        )
        reversible = command in ("overworld_teleport_tile", "overworld_map_fast_travel")
        snapshot = dict(sessionId="field-session", sceneMode="reward", sequence=sequence + 1,
                        stateHash=f"h{sequence + 1}")
        snapshot.update(snapshot_changes)
        self.mock.next_response = dict(
            commandId=command_id, commandType=command,
            requestFingerprint=governance._settlement_fingerprint(request),
            status="SUCCEEDED", ok=True, errorCode=None, worldSnapshot=snapshot,
            verification=dict(
                accepted=True, executed=True, effectObserved=True, lifecyclePhase=evidence, evidenceType=evidence,
                riskTier="REVERSIBLE" if reversible else "IRREVERSIBLE",
                retryPolicy="REOBSERVE_AND_DECIDE" if reversible else "DO_NOT_RETRY_SAME_INTENT",
                beforeSequence=sequence, beforeStateHash=state_hash,
                afterSequence=snapshot["sequence"], afterStateHash=snapshot["stateHash"], provenFacts=facts,
            ),
        )
        return self.client.submit_world_action(
            command, payload=payload, expected_sequence=sequence, expected_state_hash=state_hash,
            expected_session_id="field-session", command_id=command_id,
        )

    def test_full_bag_partial_is_settled_and_allows_discard_and_reclaim(self):
        evidence = "REWARD_PARTIAL_INVENTORY_FULL"
        facts = [evidence, "inventory_free_slots:0", "remaining:SkillBookCharacterx1",
                 "gold_gain:166", "soul_gain:4", "time_money_gain:2"]
        code, receipt = self._submit_world_settlement(
            "reward_claim_all", evidence, facts, inventoryFreeSlots=0, rewardDetail={"itemCount": 1},
        )
        self.assertEqual(code, 200)
        self.assertEqual(receipt["verification"]["evidenceType"], evidence)
        self.assertEqual(self.gate.state, governance.GovernanceState.AUTONOMOUS)
        self.assertFalse(self.gate.pending_unknown_command_ids)
        for sequence, command, kind in (
            (10, "discard_inventory_item", "INVENTORY_ITEM_DISCARDED"),
            (11, "reward_claim_item", "REWARD_ITEM_CLAIMED"),
        ):
            code, receipt = self._submit_world_settlement(command, kind, [kind], {"itemIndex": 2}, sequence)
            self.assertEqual((code, receipt["status"]), (200, "SUCCEEDED"))
            self.assertEqual(self.gate.state, governance.GovernanceState.AUTONOMOUS)

    def test_reward_partial_missing_items_still_locks_client(self):
        self.mock.next_code = 500
        self.mock.next_response = dict(commandId="missing", commandType="reward_claim_all", ok=False,
                                       status="OUTCOME_UNKNOWN", errorCode="REWARD_CLAIM_PARTIAL")
        code, receipt = self.client.submit_world_action(
            "reward_claim_all", expected_sequence=9, expected_state_hash="h9", command_id="missing",
        )
        self.assertEqual((code, receipt["errorCode"]), (500, "REWARD_CLAIM_PARTIAL"))
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
        code, receipt = self.client.submit_world_action(
            "discard_inventory_item", payload={"itemIndex": 0}, expected_state_hash="h9",
        )
        self.assertEqual((code, receipt["errorCode"]), (403, "GOVERNANCE_RECONCILIATION_REQUIRED"))

    def test_full_bag_partial_requires_visible_remaining_rewards(self):
        evidence = "REWARD_PARTIAL_INVENTORY_FULL"
        self._submit_world_settlement(
            "reward_claim_all", evidence, [evidence, "inventory_free_slots:0", "remaining:SkillBookCharacterx1"],
            inventoryFreeSlots=0, rewardDetail={"itemCount": 0},
        )
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

    def test_wall_open_receipt_stays_distinct_from_red_wilderness_entry(self):
        cmd, kind = "camp_red_wilderness_open", "RED_WILDERNESS_PASSAGE_OPENED"
        req = governance.build_authorized_request(cmd, expected_sequence=7, expected_state_hash="source")
        fingerprint = governance._settlement_fingerprint(req)
        receipt = dict(commandType=cmd, commandId="wall", status="SUCCEEDED", ok=True, errorCode=None,
                       requestFingerprint=fingerprint, worldSnapshot=dict(sessionId="run", sequence=9, stateHash="open"))
        verification = dict(accepted=True, executed=True, effectObserved=True, evidenceType=kind, lifecyclePhase=kind,
                            beforeSequence=8, beforeStateHash="source", afterSequence=9, afterStateHash="open")
        for ver, expected in ((verification, governance.ResultClassification.TERMINAL_OK),
                              (None, governance.ResultClassification.UNKNOWN),
                              (dict(verification, evidenceType="RED_WILDERNESS_ENTERED"), governance.ResultClassification.UNKNOWN)):
            result = governance.classify_command_result(dict(receipt, verification=ver), "wall", 200,
                expected_command_type=cmd, expected_fingerprint=fingerprint, expected_session_id="run",
                submitted_state_version="world:7:source")
            self.assertEqual(result.kind, expected)

    def test_stage_arrival_receipts_allow_foreground_decision(self):
        for cmd, kind, scene, stage, n in (
            ("field_interact_object", "ARK_STAGE_1_1_ENTERED", "modal_popup", "Stage1_1", 0),
            ("camp_next_stage", "CAMP_NEXT_STAGE_ENTERED", "dialogue", "Stage1_2", 1),
            ("overworld_next_stage", "FIELD_NEXT_STAGE_READY", "modal_popup", "Stage_Camp", 1),
        ):
            with self.subTest(command=cmd):
                facts = (["stage_1_1_entered", "confirmed_party_and_starter_skill_retained"] if n == 0 else
                         ["left_camp", "arrived_on_new_field", "party_preserved"] if scene == "dialogue" else [kind])
                code, receipt = self._submit_world_settlement(
                    cmd, kind, facts, {"optionIndex": 1} if n == 0 else {}, sceneMode=scene,
                    unitySceneName="Field", activeUiType="DialogueUI" if scene == "dialogue" else "UnlockWindow",
                    runMeta=dict(stageKey=stage, stageNum=n, gameStarted=True),
                    party=[{"key": "Hein"}, {"key": "Sizz"}], lucySkills=["S_LucySwimDLC_0"],
                    overworld=dict(stageKey=stage, movementLocked=True, playerX=4, playerY=5))
                self.assertEqual((code, receipt["status"]), (200, "SUCCEEDED"))
                self.assertEqual(self.gate.state, governance.GovernanceState.AUTONOMOUS)
                bare = dict(receipt)
                del bare["verification"]
                classified = governance.classify_command_result(
                    bare, bare["commandId"], 200, expected_command_type=cmd,
                    expected_fingerprint=bare["requestFingerprint"])
                self.assertEqual(classified.kind, governance.ResultClassification.UNKNOWN)

    def test_migrated_world_commands_accept_bound_evidence(self):
        for command, evidence, payload in (
            ("discard_inventory_item", "INVENTORY_ITEM_DISCARDED", {"itemIndex": 2}),
            ("reward_claim_item", "REWARD_ITEM_CLAIMED", {"itemIndex": 1}),
            ("event_take_item", "EVENT_ITEM_TAKEN", {"itemIndex": 0}),
            ("field_interact_object", "HUB_OBJECT_INTERACTED", {"optionIndex": 2}),
            ("overworld_teleport_tile", "TELEPORT_TILE_ARRIVED", {"x": 12, "y": 7}),
            ("overworld_map_fast_travel", "MAP_FAST_TRAVEL_ARRIVED", {"x": 12, "y": 7}),
        ):
            with self.subTest(command=command):
                code, receipt = self._submit_world_settlement(command, evidence, [evidence], payload)
                self.assertEqual((code, receipt["status"]), (200, "SUCCEEDED"))
                self.assertEqual(self.gate.state, governance.GovernanceState.AUTONOMOUS)
                self.assertFalse(self.gate.pending_unknown_command_ids)

    def test_migrated_world_command_rejects_generic_success_evidence(self):
        self._submit_world_settlement(
            "event_take_item", "GENERIC_HASH_DELTA", ["genericHashDelta:true"], {"itemIndex": 0},
        )
        self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

    def test_e005hf_reward_claim_all_online_reconcile_parity(self) -> None:
        """E005-HF E2E Parity: Same expected vs actual reward dataset as C# Test_E005HF_P0_2_RewardClaimAll_ExactMatch
        (Item_Potion x1 + 150 Gold + 2 Soulstones), plus ark_start_run loadingOnly & dialogue_advance typewriter parity."""
        # 1) Full exact delivery -> CONFIRMED_APPLIED restores AUTONOMOUS.
        self.mock.next_code = 500
        self.mock.next_response = {
            "protocolVersion": 1, "commandId": "cmd-rew-full", "commandType": "reward_claim_all",
            "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": "REWARD_CLAIM_UNVERIFIED",
        }
        self.client.submit_world_action("reward_claim_all", payload={}, expected_state_hash="h1", command_id="cmd-rew-full")
        self.mock.next_get_res_code = 200
        self.mock.next_get_res_body = {"commandId": "cmd-rew-full", "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": "REWARD_CLAIM_UNVERIFIED"}
        self.mock.next_get_world_body = {"sequence": 60, "stateHash": "h60", "sceneMode": "overworld"}

        full_fields = {
            "rewardClosed": True,
            "rewardContainerReadable": True,
            "expectedGoldGain": 150,
            "actualGoldGain": 150,
            "expectedSoulGain": 2,
            "actualSoulGain": 2,
            "expectedItems": {"Item_Potion": 1},
            "deliveredItems": {"Item_Potion": 1},
        }
        ev_full_partial = governance.CommandOutcomeEvidence(
            command_id="cmd-rew-full", command_type="reward_claim_all",
            determined_outcome="CONFIRMED_PARTIAL_EFFECT", evidence_fields=full_fields, verifier_note="wrong label",
        )
        self.assertFalse(ev_full_partial.is_valid("cmd-rew-full", "reward_claim_all"))

        ev_full_ok = governance.CommandOutcomeEvidence(
            command_id="cmd-rew-full", command_type="reward_claim_all",
            determined_outcome="CONFIRMED_APPLIED", evidence_fields=full_fields, verifier_note="exact potion+150g+2soul",
        )
        ok_full, _, _ = self.client.reconcile_world_pending("cmd-rew-full", outcome_evidence=ev_full_ok)
        self.assertTrue(ok_full)
        self.assertEqual(self.gate.state, governance.GovernanceState.AUTONOMOUS)

        # 2) Partial currency (+1/150 gold, +0/2 soul, Item_Potion delivered, panel closed):
        #    MUST reject CONFIRMED_APPLIED & CONFIRMED_NOT_APPLIED; CONFIRMED_PARTIAL_EFFECT enters SAFE_STOP!
        self.mock.next_code = 500
        self.mock.next_response = {
            "protocolVersion": 1, "commandId": "cmd-rew-part", "commandType": "reward_claim_all",
            "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": "REWARD_CLAIM_PARTIAL",
        }
        self.client.submit_world_action("reward_claim_all", payload={}, expected_state_hash="h60", command_id="cmd-rew-part")
        self.mock.next_get_res_body = {"commandId": "cmd-rew-part", "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": "REWARD_CLAIM_PARTIAL"}
        self.mock.next_get_world_body = {"sequence": 61, "stateHash": "h61", "sceneMode": "overworld"}

        partial_fields = {
            "rewardClosed": True,
            "rewardContainerReadable": True,
            "expectedGoldGain": 150,
            "actualGoldGain": 1,
            "expectedSoulGain": 2,
            "actualSoulGain": 0,
            "expectedItems": {"Item_Potion": 1},
            "deliveredItems": {"Item_Potion": 1},
        }
        for wrong_outcome in ("CONFIRMED_APPLIED", "CONFIRMED_NOT_APPLIED"):
            ev_bad = governance.CommandOutcomeEvidence(
                command_id="cmd-rew-part", command_type="reward_claim_all",
                determined_outcome=wrong_outcome, evidence_fields=partial_fields, verifier_note="partial currency",
            )
            ok_bad, _, _ = self.client.reconcile_world_pending("cmd-rew-part", outcome_evidence=ev_bad)
            self.assertFalse(ok_bad, f"partial currency reward MUST reject {wrong_outcome}")
            self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        ev_part_ok = governance.CommandOutcomeEvidence(
            command_id="cmd-rew-part", command_type="reward_claim_all",
            determined_outcome="CONFIRMED_PARTIAL_EFFECT", evidence_fields=partial_fields, verifier_note="partial currency loss",
        )
        ok_part, _, _ = self.client.reconcile_world_pending("cmd-rew-part", outcome_evidence=ev_part_ok)
        self.assertTrue(ok_part)
        self.assertEqual(self.gate.state, governance.GovernanceState.SAFE_STOP)

        # Subsequent write blocked with 403 and 0 HTTP in SAFE_STOP!
        posts_before = self.mock.post_count
        blk_code, _ = self.client.submit_world_action("reward_claim_all", payload={}, expected_state_hash="h61", command_id="cmd-rew-retry")
        self.assertEqual(blk_code, 403)
        self.assertEqual(self.mock.post_count, posts_before)

        # 3) Swapped item (expected Item_Potion x1, delivered Item_Other x1, panel closed):
        #    MUST reject CONFIRMED_APPLIED, accept CONFIRMED_PARTIAL_EFFECT!
        swapped_fields = {
            "rewardClosed": True,
            "rewardContainerReadable": True,
            "expectedGoldGain": 0,
            "actualGoldGain": 0,
            "expectedSoulGain": 0,
            "actualSoulGain": 0,
            "expectedItems": {"Item_Potion": 1},
            "deliveredItems": {"Item_Other": 1},
        }
        self.assertFalse(
            governance.CommandOutcomeEvidence(
                command_id="cmd-swap", command_type="reward_claim_all",
                determined_outcome="CONFIRMED_APPLIED", evidence_fields=swapped_fields, verifier_note="swapped item",
            ).is_valid("cmd-swap", "reward_claim_all")
        )
        self.assertTrue(
            governance.CommandOutcomeEvidence(
                command_id="cmd-swap", command_type="reward_claim_all",
                determined_outcome="CONFIRMED_PARTIAL_EFFECT", evidence_fields=swapped_fields, verifier_note="swapped item loss",
            ).is_valid("cmd-swap", "reward_claim_all")
        )

        # 4) ark_start_run loadingOnly=True CANNOT pass CONFIRMED_APPLIED; Stage1_1 confirmed from Ark CAN!
        ark_loading = {
            "sourceSceneInArk": True, "loadingOnly": True, "stage11Entered": False,
            "arkUiOpened": False, "observedStageKey": None,
        }
        self.assertFalse(
            governance.CommandOutcomeEvidence(
                command_id="cmd-ark1", command_type="ark_start_run",
                determined_outcome="CONFIRMED_APPLIED", evidence_fields=ark_loading, verifier_note="loading only",
            ).is_valid("cmd-ark1", "ark_start_run")
        )
        self.assertTrue(
            governance.CommandOutcomeEvidence(
                command_id="cmd-ark1", command_type="ark_start_run",
                determined_outcome="CONFIRMED_PARTIAL_EFFECT", evidence_fields=ark_loading, verifier_note="stuck loading",
            ).is_valid("cmd-ark1", "ark_start_run")
        )
        ark_non_ark = {
            "sourceSceneInArk": False, "loadingOnly": False, "stage11Entered": True,
            "arkUiOpened": False, "observedStageKey": "Stage1_1",
        }
        self.assertFalse(
            governance.CommandOutcomeEvidence(
                command_id="cmd-ark2", command_type="ark_start_run",
                determined_outcome="CONFIRMED_APPLIED", evidence_fields=ark_non_ark, verifier_note="wrong source scene",
            ).is_valid("cmd-ark2", "ark_start_run")
        )
        ark_ok = {
            "sourceSceneInArk": True, "loadingOnly": False, "stage11Entered": True,
            "arkUiOpened": False, "observedStageKey": "Stage1_1",
        }
        self.assertTrue(
            governance.CommandOutcomeEvidence(
                command_id="cmd-ark3", command_type="ark_start_run",
                determined_outcome="CONFIRMED_APPLIED", evidence_fields=ark_ok, verifier_note="Stage1_1 entered from Ark",
            ).is_valid("cmd-ark3", "ark_start_run")
        )

        # 5) dialogue_advance typewriter animation (still printing same line) CANNOT pass CONFIRMED_APPLIED!
        diag_typewriter = {
            "dialogueClosed": False, "nowPrintingBefore": True, "nowPrintingAfter": True,
            "textIndexBefore": 0, "textIndexAfter": 0, "lineChanged": False, "choiceOpened": False,
        }
        self.assertFalse(
            governance.CommandOutcomeEvidence(
                command_id="cmd-d1", command_type="dialogue_advance",
                determined_outcome="CONFIRMED_APPLIED", evidence_fields=diag_typewriter, verifier_note="typewriter only",
            ).is_valid("cmd-d1", "dialogue_advance")
        )
        diag_print_done = {
            "dialogueClosed": False, "nowPrintingBefore": True, "nowPrintingAfter": False,
            "textIndexBefore": 0, "textIndexAfter": 0, "lineChanged": False, "choiceOpened": False,
        }
        self.assertTrue(
            governance.CommandOutcomeEvidence(
                command_id="cmd-d2", command_type="dialogue_advance",
                determined_outcome="CONFIRMED_APPLIED", evidence_fields=diag_print_done, verifier_note="print finished",
            ).is_valid("cmd-d2", "dialogue_advance")
        )

    def test_e005hf2_reward_empty_and_unreadable_and_ark_wrong_stage_parity(self) -> None:
        """E005-HF2 Alignment: C# and Python MUST agree on:
        1) Readable-and-empty reward panel closing cleanly (CONFIRMED_APPLIED allowed ONLY with rewardContainerReadable=True & panelWasEmpty=True);
        2) Unreadable reward container (rewardContainerReadable=False -> NEVER CONFIRMED_APPLIED);
        3) ark_start_run entering an unexpected non-Stage1_1 stage (NEVER CONFIRMED_APPLIED, CONFIRMED_PARTIAL_EFFECT -> SAFE_STOP)."""
        # 1) Readable-and-empty reward panel closing cleanly matches C# ExecRewardClaimAll Case 1:
        empty_ok_fields = {
            "rewardClosed": True,
            "rewardContainerReadable": True,
            "panelWasEmpty": True,
            "expectedGoldGain": 0,
            "actualGoldGain": 0,
            "expectedSoulGain": 0,
            "actualSoulGain": 0,
            "expectedItems": {},
            "deliveredItems": {},
        }
        self.assertTrue(
            governance.CommandOutcomeEvidence(
                command_id="cmd-emp-ok", command_type="reward_claim_all",
                determined_outcome="CONFIRMED_APPLIED", evidence_fields=empty_ok_fields, verifier_note="readable empty closed",
            ).is_valid("cmd-emp-ok", "reward_claim_all")
        )
        # Missing panelWasEmpty=True with all-zero expectations MUST reject!
        empty_missing_flag = dict(empty_ok_fields)
        del empty_missing_flag["panelWasEmpty"]
        self.assertFalse(
            governance.CommandOutcomeEvidence(
                command_id="cmd-emp-noflag", command_type="reward_claim_all",
                determined_outcome="CONFIRMED_APPLIED", evidence_fields=empty_missing_flag, verifier_note="missing empty flag",
            ).is_valid("cmd-emp-noflag", "reward_claim_all")
        )

        # 2) Unreadable reward container (MyInven / InventoryItems null) MUST NEVER pass CONFIRMED_APPLIED!
        unreadable_closed = {
            "rewardClosed": True,
            "rewardContainerReadable": False,
            "panelWasEmpty": True,
            "expectedGoldGain": 0,
            "actualGoldGain": 0,
            "expectedSoulGain": 0,
            "actualSoulGain": 0,
            "expectedItems": {},
            "deliveredItems": {},
        }
        self.assertFalse(
            governance.CommandOutcomeEvidence(
                command_id="cmd-unr-1", command_type="reward_claim_all",
                determined_outcome="CONFIRMED_APPLIED", evidence_fields=unreadable_closed, verifier_note="unreadable closed",
            ).is_valid("cmd-unr-1", "reward_claim_all")
        )
        self.assertTrue(
            governance.CommandOutcomeEvidence(
                command_id="cmd-unr-1", command_type="reward_claim_all",
                determined_outcome="CONFIRMED_PARTIAL_EFFECT", evidence_fields=unreadable_closed, verifier_note="unreadable deleted",
            ).is_valid("cmd-unr-1", "reward_claim_all")
        )
        unreadable_open = dict(unreadable_closed, rewardClosed=False)
        self.assertTrue(
            governance.CommandOutcomeEvidence(
                command_id="cmd-unr-2", command_type="reward_claim_all",
                determined_outcome="CONFIRMED_NOT_APPLIED", evidence_fields=unreadable_open, verifier_note="rejected before call",
            ).is_valid("cmd-unr-2", "reward_claim_all")
        )

        # 3) ark_start_run entering non-Stage1_1 stage (Stage1_2): NEVER CONFIRMED_APPLIED or CONFIRMED_NOT_APPLIED;
        #    CONFIRMED_PARTIAL_EFFECT accepted (enters SAFE_STOP)!
        ark_wrong_stage = {
            "sourceSceneInArk": True,
            "loadingOnly": False,
            "stage11Entered": False,
            "arkUiOpened": False,
            "observedStageKey": "Stage1_2",
        }
        for wrong_outcome in ("CONFIRMED_APPLIED", "CONFIRMED_NOT_APPLIED"):
            self.assertFalse(
                governance.CommandOutcomeEvidence(
                    command_id="cmd-ark-wrong", command_type="ark_start_run",
                    determined_outcome=wrong_outcome, evidence_fields=ark_wrong_stage, verifier_note="wrong stage",
                ).is_valid("cmd-ark-wrong", "ark_start_run")
            )
        self.assertTrue(
            governance.CommandOutcomeEvidence(
                command_id="cmd-ark-wrong", command_type="ark_start_run",
                determined_outcome="CONFIRMED_PARTIAL_EFFECT", evidence_fields=ark_wrong_stage, verifier_note="unexpected Stage1_2",
            ).is_valid("cmd-ark-wrong", "ark_start_run")
        )

    def test_e006_pre_run_toggle_char_unknown_codes_and_reconcile_parity(self) -> None:
        """E006: pre_run_toggle_char unknown codes classify as UNKNOWN, generic {'checked': False} is rejected,
        valid target flip restores AUTONOMOUS, and count+1 wrong-character selection enters SAFE_STOP."""
        for err_code in ("PRE_RUN_TOGGLE_UNVERIFIED", "PRE_RUN_TOGGLE_MISMATCH", "PRE_RUN_TOGGLE_EXCEPTION"):
            cls = governance.classify_command_result(
                {"commandId": "cmd-pr-err", "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": err_code},
                expected_command_id="cmd-pr-err",
                http_status=500,
            )
            self.assertEqual(cls.kind, governance.ResultClassification.UNKNOWN, f"{err_code} must classify as UNKNOWN")

        # 1) Generic placeholder evidence rejected!
        self.assertFalse(
            governance.CommandOutcomeEvidence(
                command_id="cmd-pr-1", command_type="pre_run_toggle_char",
                determined_outcome="CONFIRMED_APPLIED", evidence_fields={"checked": False}, verifier_note="placeholder",
            ).is_valid("cmd-pr-1", "pre_run_toggle_char")
        )

        # 2) Valid select Hein (false -> true, count 0 -> 1, others unchanged) restores AUTONOMOUS.
        self.mock.next_code = 500
        self.mock.next_response = {
            "protocolVersion": 1, "commandId": "cmd-pr-ok", "commandType": "pre_run_toggle_char",
            "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": "PRE_RUN_TOGGLE_UNVERIFIED",
        }
        self.client.submit_world_action(
            "pre_run_toggle_char", payload={"charIndex": 0, "characterKey": "Hein"},
            expected_state_hash="h_sel0", command_id="cmd-pr-ok",
        )
        self.mock.next_get_res_code = 200
        self.mock.next_get_res_body = {"commandId": "cmd-pr-ok", "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": "PRE_RUN_TOGGLE_UNVERIFIED"}
        self.mock.next_get_world_body = {"sequence": 70, "stateHash": "h_sel1", "sceneMode": "pre_run_char_select"}

        valid_select = {
            "targetCharacterKey": "Hein",
            "selectedBefore": False,
            "selectedAfter": True,
            "selectedCountBefore": 0,
            "selectedCountAfter": 1,
            "otherSelectionsUnchanged": True,
        }
        ev_ok = governance.CommandOutcomeEvidence(
            command_id="cmd-pr-ok", command_type="pre_run_toggle_char",
            determined_outcome="CONFIRMED_APPLIED", evidence_fields=valid_select, verifier_note="Hein selected 0->1",
        )
        ok_rec, _, _ = self.client.reconcile_world_pending("cmd-pr-ok", outcome_evidence=ev_ok)
        self.assertTrue(ok_rec)
        self.assertEqual(self.gate.state, governance.GovernanceState.AUTONOMOUS)

        # 3) Counterexample: count 0 -> 1, but WRONG character selected (Hein stayed False, otherSelectionsUnchanged=False)!
        #    MUST reject CONFIRMED_APPLIED & CONFIRMED_NOT_APPLIED; CONFIRMED_PARTIAL_EFFECT enters SAFE_STOP!
        self.mock.next_code = 500
        self.mock.next_response = {
            "protocolVersion": 1, "commandId": "cmd-pr-wrong", "commandType": "pre_run_toggle_char",
            "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": "PRE_RUN_TOGGLE_MISMATCH",
        }
        self.client.submit_world_action(
            "pre_run_toggle_char", payload={"charIndex": 0, "characterKey": "Hein"},
            expected_state_hash="h_sel1", command_id="cmd-pr-wrong",
        )
        self.mock.next_get_res_body = {"commandId": "cmd-pr-wrong", "status": "OUTCOME_UNKNOWN", "ok": False, "errorCode": "PRE_RUN_TOGGLE_MISMATCH"}
        self.mock.next_get_world_body = {"sequence": 71, "stateHash": "h_sel_wrong", "sceneMode": "pre_run_char_select"}

        wrong_char_fields = {
            "targetCharacterKey": "Hein",
            "selectedBefore": False,
            "selectedAfter": False,
            "selectedCountBefore": 0,
            "selectedCountAfter": 1,
            "otherSelectionsUnchanged": False,
        }
        for wrong_outcome in ("CONFIRMED_APPLIED", "CONFIRMED_NOT_APPLIED"):
            ev_bad = governance.CommandOutcomeEvidence(
                command_id="cmd-pr-wrong", command_type="pre_run_toggle_char",
                determined_outcome=wrong_outcome, evidence_fields=wrong_char_fields, verifier_note="wrong char",
            )
            ok_bad, _, _ = self.client.reconcile_world_pending("cmd-pr-wrong", outcome_evidence=ev_bad)
            self.assertFalse(ok_bad, f"wrong char selected MUST reject {wrong_outcome}")
            self.assertEqual(self.gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        ev_part = governance.CommandOutcomeEvidence(
            command_id="cmd-pr-wrong", command_type="pre_run_toggle_char",
            determined_outcome="CONFIRMED_PARTIAL_EFFECT", evidence_fields=wrong_char_fields, verifier_note="wrong char Joey selected",
        )
        ok_part, _, _ = self.client.reconcile_world_pending("cmd-pr-wrong", outcome_evidence=ev_part)
        self.assertTrue(ok_part)
        self.assertEqual(self.gate.state, governance.GovernanceState.SAFE_STOP)

        # 4) Silent no-op (0->0, Hein False->False, others unchanged): NOT_APPLIED passes, APPLIED rejected.
        noop_fields = {
            "targetCharacterKey": "Hein",
            "selectedBefore": False,
            "selectedAfter": False,
            "selectedCountBefore": 0,
            "selectedCountAfter": 0,
            "otherSelectionsUnchanged": True,
        }
        self.assertFalse(
            governance.CommandOutcomeEvidence(
                command_id="cmd-pr-noop", command_type="pre_run_toggle_char",
                determined_outcome="CONFIRMED_APPLIED", evidence_fields=noop_fields, verifier_note="noop",
            ).is_valid("cmd-pr-noop", "pre_run_toggle_char")
        )
        self.assertTrue(
            governance.CommandOutcomeEvidence(
                command_id="cmd-pr-noop", command_type="pre_run_toggle_char",
                determined_outcome="CONFIRMED_NOT_APPLIED", evidence_fields=noop_fields, verifier_note="noop",
            ).is_valid("cmd-pr-noop", "pre_run_toggle_char")
        )


class PartyMpReceiptTests(unittest.TestCase):
    command_id = "kt002-mp"
    command_type = "char_stat_upgrade_mp"

    def receipt(self, result="CONFIRMED_APPLIED"):
        cases = {
            "CONFIRMED_APPLIED": ("SUCCEEDED", None, "EXACT_NATIVE_DELTA", 0, 2, 8),
            "CONFIRMED_NOT_APPLIED": ("FAILED", "PARTY_MP_NOT_APPLIED", "NO_NATIVE_DELTA", 3, 1, 7),
            "CONFIRMED_PARTIAL_EFFECT": ("OUTCOME_UNKNOWN", "PARTY_MP_PARTIAL_EFFECT", "UNEXPECTED_NATIVE_DELTA", 0, 1, 7),
        }
        status, code, reason, soul, count, ap = cases[result]
        return {
            "commandId": self.command_id, "commandType": self.command_type,
            "status": status, "ok": status == "SUCCEEDED", "errorCode": code,
            "executionStage": "SIDE_EFFECT_POSSIBLE" if status == "OUTCOME_UNKNOWN" else "COMPLETED",
            "verification": {
                "accepted": True, "executed": True, "effectObserved": status == "SUCCEEDED",
                "evidenceType": "PARTY_MP_NATIVE_STATE", "lifecyclePhase": "PARTY_MP_CHECKED",
                "partyMp": {
                    "targetScope": "current_run_party", "evidenceSource": "same_dispatch_native",
                    "expectedCost": 3, "before": {"soulstones": 3, "upgradeCount": 1, "effectiveAp": 7},
                    "after": {"soulstones": soul, "upgradeCount": count, "effectiveAp": ap},
                    "outcome": result, "reason": reason,
                },
            },
        }

    def classify(self, result, code=200, action_type=None):
        return governance.classify_command_result(
            result, self.command_id, code, expected_command_type=action_type or self.command_type
        ).kind

    def test_exact_success_clean_failure_and_partial_safe_stop(self):
        self.assertEqual(self.classify(self.receipt()), governance.ResultClassification.TERMINAL_OK)
        no_op = self.receipt("CONFIRMED_NOT_APPLIED")
        self.assertEqual(self.classify(no_op, 409), governance.ResultClassification.TERMINAL_REJECT_CLEAN)
        partial = self.receipt("CONFIRMED_PARTIAL_EFFECT")
        gate = governance.GovernanceGate()
        gate.complete_command(self.command_id, self.command_type, None, 500, partial)
        self.assertEqual(gate.state, governance.GovernanceState.SAFE_STOP)

    def test_http_ok_cannot_certify_wrong_or_missing_native_evidence(self):
        for field, value in (
            ("targetScope", "other_character"), ("after", None), ("expectedCost", True),
            ("evidenceSource", "later_snapshot"), ("reason", "NATIVE_EXCEPTION"),
            ("after", {"soulstones": 3, "upgradeCount": 1, "effectiveAp": 7}),
            ("after", {"soulstones": 0, "upgradeCount": 2, "effectiveAp": 9}),
        ):
            with self.subTest(field=field, value=value):
                result = self.receipt()
                result["verification"]["partyMp"][field] = value
                self.assertEqual(self.classify(result), governance.ResultClassification.UNKNOWN)
        result = self.receipt()
        del result["verification"]
        self.assertEqual(self.classify(result), governance.ResultClassification.UNKNOWN)
        result = self.receipt()
        result["commandId"] = "different-id"
        self.assertEqual(self.classify(result), governance.ResultClassification.UNKNOWN)
        draw = self.receipt()
        draw["commandType"] = "char_stat_upgrade_draw"
        self.assertEqual(self.classify(draw, action_type=draw["commandType"]), governance.ResultClassification.UNKNOWN)

    def test_lost_response_reconciles_once_only_using_matching_recorded_receipt(self):
        gate = governance.GovernanceGate()
        gate.complete_command(self.command_id, self.command_type, None, 504, {})
        client = bridge_client.GameBridgeClient(governance_gate=gate)
        client.world_snapshot_checked = lambda: (200, {"sequence": 2, "stateHash": "later-world"})
        client.get_result = lambda _: (404, {})
        result = self.receipt()
        evidence = governance.CommandOutcomeEvidence(
            self.command_id, self.command_type, "CONFIRMED_APPLIED",
            result["verification"]["partyMp"], "offline native receipt",
        )
        self.assertTrue(evidence.is_valid())
        self.assertFalse(client.reconcile_world_pending(self.command_id, outcome_evidence=evidence)[0])
        client.get_result = lambda _: (200, result)
        conflict = governance.CommandOutcomeEvidence(
            self.command_id, self.command_type, "CONFIRMED_NOT_APPLIED",
            self.receipt("CONFIRMED_NOT_APPLIED")["verification"]["partyMp"], "contradictory evidence",
        )
        self.assertTrue(conflict.is_valid())
        self.assertFalse(client.reconcile_world_pending(self.command_id, outcome_evidence=conflict)[0])
        self.assertTrue(client.reconcile_world_pending(self.command_id, outcome_evidence=evidence)[0])
        self.assertFalse(client.reconcile_world_pending(self.command_id)[0])

    def test_lost_partial_receipt_reconciles_into_safe_stop(self):
        gate = governance.GovernanceGate()
        gate.complete_command(self.command_id, self.command_type, None, 504, {})
        client = bridge_client.GameBridgeClient(governance_gate=gate)
        client.world_snapshot_checked = lambda: (200, {"sequence": 2, "stateHash": "later-world"})
        client.get_result = lambda _: (200, self.receipt("CONFIRMED_PARTIAL_EFFECT"))
        self.assertTrue(client.reconcile_world_pending(self.command_id)[0])
        self.assertEqual(gate.state, governance.GovernanceState.SAFE_STOP)


class EndgameReceiptTests(unittest.TestCase):
    def assert_live_and_recorded(self, receipt, request, accepted=True):
        pending = governance.PendingUnknownCommand(
            command_id="endgame", expected_battle_id=None, reconciliation_epoch=1, reason="transport",
            command_type=request.action_type, request_fingerprint=governance._settlement_fingerprint(request),
            session_id="run", submitted_state_version=":9:h9", payload_hash=request.normalized_payload_hash,
        )
        live = governance.classify_command_result(
            receipt, "endgame", 200, expected_command_type=pending.command_type,
            expected_fingerprint=pending.request_fingerprint, expected_session_id=pending.session_id,
            submitted_state_version=pending.submitted_state_version, expected_payload_hash=pending.payload_hash,
        )
        history = governance.classify_recorded_command_result(receipt, 200, pending)
        self.assertEqual(live, history)
        if accepted:
            self.assertEqual((live.kind, live.reason), (governance.ResultClassification.TERMINAL_OK, receipt["status"]))
        else:
            self.assertEqual((live.kind, live.error_code), (governance.ResultClassification.UNKNOWN,
                                                           "INVALID_SETTLEMENT_RECEIPT"))

    def test_world_endgame_receipt_matrix(self):
        necklace, portal, ending = (action for action, _, _ in _ENDGAME_ACTIONS)
        memory = dict(_ADVANCED_DIALOGUE, runMeta={"stageKey": "Stage3_Camp"})
        master_dialogue = dict(_ADVANCED_DIALOGUE, runMeta={"stageKey": "MasterMap"})
        camp_approach = {"x": 4, "y": 5, "optionLabel": "Main Story Portal"}
        cases = [
            (*_ENDGAME_ACTIONS[0], _CAMP_FIELD, None, None),
            (*_ENDGAME_ACTIONS[1], _UNKNOWN_SPACE, None, None),
            (portal, {}, "UNKNOWN_SPACE_ENTERED", master_dialogue, None, None),
            (portal, {}, "MASTER_PORTAL_DIALOGUE_READY", memory, "dialogue", None),
            (portal, camp_approach, "CAMP_FACILITY_REACHED", _CAMP_FIELD, None, None),
            (portal, camp_approach, "LOCOMOTION_CAMP_EXIT_ADVANCED", _UNKNOWN_SPACE, None, None),
            (portal, camp_approach, "LOCOMOTION_CAMP_EXIT_ADVANCED", memory, "DialogueUI", "SUCCEEDED"),
            (*_ENDGAME_ACTIONS[2], _ADVANCED_DIALOGUE, None, None),
            ("overworld_interact_nearby", {}, "MASTER_MAP_ENTRANCE_ENTERED", master_dialogue, "dialogue", None),
        ]
        walk = "overworld_move_direction"
        for key, evidence, scene, modal in (
            ("MasterMap", "MASTER_MAP_ENTRANCE_ENTERED", "master_cutscene", None),
            ("MasterMap2", "PROGRAM_MASTER_BATTLE_STARTED", "battle", None),
            ("MasterMap2", "PROGRAM_MASTER_STORY_STARTED", "master_cutscene", None),
            ("MasterMap2", "PROGRAM_MASTER_STORY_STARTED", "dialogue", "dialogue"),
        ):
            destination = dict(sceneMode=scene, runMeta={"stageKey": key})
            if modal:
                destination["dialogue"] = _ADVANCED_DIALOGUE["dialogue"]
            cases.append((walk, {"direction": "W", "durationMs": 350}, evidence, destination, modal, None))
        for scene in ("master_cutscene", "battle"):
            cases.append(("overworld_interact_nearby", {}, "MASTER_MAP_ENTRANCE_ENTERED",
                          dict(sceneMode=scene, runMeta={"stageKey": "MasterMap"}), None, None))
        for ending_type in ("Normal", "TrueEnd"):
            payload = _ENDGAME_ACTIONS[2][1]
            cases.extend([
                (ending, payload, "ENDING_CHOICE_CREDITS_READY",
                 dict(sceneMode="ending_credits", endingCredits={"endingType": ending_type}), None, None),
                (ending, payload, "ENDING_CHOICE_RUN_RESULT",
                 dict(sceneMode="run_result", runResult={"endingType": ending_type, "outcome": "victory"}), None, None),
            ])
        for key, evidence_types in (
            ("Scroll_Mapping", ("MAPPING_SCROLL_USED", "MAPPING_SCROLL_REVEALED_TILES")),
            ("Scroll_Teleport", ("TELEPORT_SCROLL_USED", "TELEPORT_SCROLL_RELOCATED")),
        ):
            cases.extend(("use_inventory_item", {"itemIndex": 4, "itemKey": key}, evidence, _CAMP_FIELD, None, None)
                         for evidence in evidence_types)
        for command, payload, evidence, destination, modal, status in cases:
            with self.subTest(command=command, evidence=evidence, destination=destination):
                request = governance.build_authorized_request(
                    command, expected_sequence=9, expected_state_hash="h9", payload=payload,
                )
                receipt = _endgame_world_receipt(command, payload, evidence, destination, modal=modal, status=status)
                self.assert_live_and_recorded(receipt, request)
                for scope, key, wrong in (
                    (None, "commandType", "dialogue_choose"),
                    (None, "requestFingerprint", "different-request"),
                    (None, "modalType", "OtherWindow"),
                    ("verification", "lifecyclePhase", "UNRELATED"),
                    ("verification", "effectObserved", 1),
                    ("verification", "beforeSequence", 8),
                    ("verification", "beforeStateHash", "different-origin"),
                    ("verification", "afterStateHash", "different-destination"),
                    ("worldSnapshot", "sessionId", "different-run"),
                    ("worldSnapshot", "sequence", 11),
                    ("worldSnapshot", "sceneMode", "title"),
                ):
                    with self.subTest(field=key):
                        invalid = deepcopy(receipt)
                        (invalid[scope] if scope else invalid)[key] = wrong
                        self.assert_live_and_recorded(invalid, request, accepted=False)
                if command in (walk, "overworld_interact_nearby"):
                    self.assert_live_and_recorded(dict(receipt, verification=None), request, accepted=False)
                if command in (necklace, portal, ending):
                    for missing in (None, {}):
                        invalid = dict(receipt, verification=missing)
                        if missing is None:
                            del invalid["verification"]
                        self.assert_live_and_recorded(invalid, request, accepted=False)
                    invalid = deepcopy(receipt)
                    invalid["verification"].update(evidenceType="MAP_TOGGLED", lifecyclePhase="MAP_TOGGLED")
                    self.assert_live_and_recorded(invalid, request, accepted=False)
                if command == ending or command == necklace:
                    changed = dict(payload)
                    if command == ending:
                        changed["optionLabel"] = "Other option"
                    else:
                        changed["itemKey"] = "LucysNecklace3"
                    other = governance.build_authorized_request(
                        command, expected_sequence=9, expected_state_hash="h9", payload=changed,
                    )
                    self.assert_live_and_recorded(receipt, other, accepted=False)

    def test_nearby_non_chest_interaction_retains_its_existing_contract(self):
        command = "overworld_interact_nearby"
        request = governance.build_authorized_request(command, expected_sequence=9, expected_state_hash="h9")
        receipt = _endgame_world_receipt(command, {}, "FIELD_EVENT_DIALOGUE_OPENED", _ADVANCED_DIALOGUE,
                                         modal="DialogueUI", status="SUCCEEDED")
        self.assert_live_and_recorded(receipt, request)

    def test_forgotten_king_unlock_is_a_bound_world_popup_during_battle(self):
        evidence = "FORGOTTEN_KING_UNLOCK_CONFIRMATION_PENDING"
        for command in ("end_turn", "play_card", "use_fixed_ability", "use_battle_item"):
            with self.subTest(command=command):
                receipt = dict(
                    commandId="king", commandType=command, requestFingerprint="bound", ok=True, errorCode=None,
                    status="SUCCEEDED_AWAITING_MODAL_CHOICE", modalType="UnlockWindow",
                    verification=dict(accepted=True, executed=True, effectObserved=True, evidenceType=evidence,
                                      beforeSequence=10, afterSequence=11, beforeStateHash="h9", afterStateHash="h11"),
                    snapshot=dict(state=dict(battleId="king-battle", inBattle=True, battleEnded=False,
                                             sequence=11, sessionId="run", stateHash="h11"),
                                  actionReadiness=dict(ready=False, blockingUiOpen=True, modalType="UnlockWindow",
                                                       reason="BATTLE_UNLOCK_CONFIRMATION_PENDING")),
                )
                pending = governance.PendingUnknownCommand(
                    command_id="king", expected_battle_id="king-battle", reconciliation_epoch=1, reason="transport",
                    command_type=command, request_fingerprint="bound", session_id="run",
                    submitted_state_version="king-battle:9:h9",
                )
                self.assertEqual(governance.classify_recorded_command_result(receipt, 200, pending).kind,
                                 governance.ResultClassification.TERMINAL_OK)
                for invalid in (dict(receipt, status="SUCCEEDED"), dict(receipt, modalType="reward"),
                                dict(receipt, snapshot={"state": receipt["snapshot"]["state"]})):
                    self.assertEqual(governance.classify_recorded_command_result(invalid, 200, pending).error_code,
                                     "INVALID_SETTLEMENT_RECEIPT")


class SettlementReceiptTests(unittest.TestCase):
    def classify(self, command, evidence, phase, extra, **changes):
        return self.classify_receipt(command, evidence, phase, extra, **changes).kind

    def classify_receipt(self, command, evidence, phase, extra, **changes):
        snapshot = dict(sessionId="s", sequence=16, stateHash="h16")
        world = command in ("char_stat_close", "close_char_stat", "ui_click_button", "gift_item_confirm",
                            "overworld_open_map", "overworld_close_map", "reward_claim_all")
        overrides = changes.pop("window", {})
        window = dict(beforeSequence=10, afterSequence=16, beforeStateHash="h9", afterStateHash="h16")
        window.update(overrides)
        body = dict(commandId="cmd", commandType=command, requestFingerprint="fp", status="SUCCEEDED",
                    errorCode=None, ok=True, verification=dict(accepted=True, executed=True, effectObserved=True,
                     lifecyclePhase=phase, evidenceType=evidence, **window, **extra))
        if world:
            body["worldSnapshot"] = snapshot
        else:
            body["snapshot"] = {"state": snapshot}
        body.update(changes)
        return governance.classify_command_result(body, "cmd", 200, expected_command_type=command,
                expected_fingerprint="fp", expected_battle_id=None if world else "battle", expected_modal="gift",
                expected_session_id="s", submitted_state_version="world:9:h9" if world else "battle:9:h9")

    def assert_invalid_settlement(self, result):
        self.assertEqual(result.kind, governance.ResultClassification.UNKNOWN)
        self.assertEqual(result.error_code, "INVALID_SETTLEMENT_RECEIPT")
        self.assertEqual(result.http_status_override, 502)

    def test_first_wave_action_observed_matches_native_battle_receipt(self):
        evidence = "FIRST_WAVE_ACTION_OBSERVED"
        for command in ("play_card", "end_turn", "use_fixed_ability", "use_battle_item"):
            for next_wave in (False, True):
                with self.subTest(command=command, next_wave=next_wave):
                    state = dict(sessionId="s", sequence=16, stateHash="h16", battleId="battle",
                                 battleWave=2 if next_wave else 1, waveRewardReady=not next_wave,
                                 battleEnded=not next_wave, inBattle=next_wave)
                    snapshot = {"state": state}
                    self.assertEqual(self.classify(command, evidence, None, {}, snapshot=snapshot),
                                     governance.ResultClassification.TERMINAL_OK)
                    self.assert_invalid_settlement(self.classify_receipt(
                        command, evidence, None, {}, snapshot=snapshot, requestFingerprint="wrong"))
                    self.assert_invalid_settlement(self.classify_receipt(
                        command, evidence, None, {}, snapshot={"state": dict(state, battleId="other")}))

    def test_travel_handoff_requires_bound_native_receipt_and_actionable_scene(self):
        for command, prefix in (("overworld_map_fast_travel", "MAP_FAST_TRAVEL_"),
                                ("overworld_teleport_tile", "TELEPORT_TILE_")):
            for scene in ("battle", "dialogue", "modal_popup", "reward"):
                with self.subTest(command=command, scene=scene):
                    kind = prefix + ("BATTLE_STARTED" if scene == "battle" else "INTERACTION_OPENED")
                    snapshot = dict(sessionId="field", sequence=12, stateHash="after", sceneMode=scene,
                                    decisionReadiness="READY", availableWorldActions=[
                                        {"commandType": "world_cancel_ui", "enabled": True}])
                    ver = dict(accepted=True, executed=True, effectObserved=True, evidenceType=kind,
                               lifecyclePhase=kind, provenFacts=[kind, "native_travel_executed", "scene:" + scene],
                               riskTier="REVERSIBLE", retryPolicy="REOBSERVE_AND_DECIDE",
                               beforeSequence=10, afterSequence=12, beforeStateHash="origin", afterStateHash="after")
                    receipt = dict(commandId="move", commandType=command, requestFingerprint="bound",
                                   status="SUCCEEDED", executionStage="COMPLETED", errorCode=None, ok=True,
                                   verification=ver, worldSnapshot=snapshot)
                    def classify(body):
                        return governance.classify_command_result(body, "move", 200, expected_command_type=command,
                            expected_fingerprint="bound", expected_session_id="field",
                            submitted_state_version="world:9:origin").kind
                    self.assertEqual(classify(receipt), governance.ResultClassification.TERMINAL_OK)
                    for bad in (dict(receipt, verification=None), dict(receipt, verification=dict(ver, executed=False)),
                                dict(receipt, worldSnapshot=dict(snapshot, sceneMode="field_loading"))):
                        self.assertEqual(classify(bad), governance.ResultClassification.UNKNOWN)
                    if scene != "battle":
                        self.assertEqual(classify(dict(receipt, worldSnapshot=dict(snapshot, availableWorldActions=[]))),
                                         governance.ResultClassification.UNKNOWN)

    def test_map_toggled_matches_native_world_receipt(self):
        evidence = "MAP_TOGGLED"
        v = dict(riskTier="REVERSIBLE", retryPolicy="REOBSERVE_AND_DECIDE", provenFacts=[evidence])
        for opened, command in ((True, "overworld_open_map"), (False, "overworld_close_map")):
            with self.subTest(command=command):
                world = dict(sessionId="s", sequence=16, stateHash="h16", sceneMode="overworld",
                             overworld=dict(fullMapOpen=opened, mapReady=True))
                self.assertEqual(self.classify(command, evidence, evidence, v, worldSnapshot=world),
                                 governance.ResultClassification.TERMINAL_OK)
                wrong_id = self.classify_receipt(command, evidence, evidence, v, worldSnapshot=world, commandId="other")
                self.assertEqual(wrong_id.kind, governance.ResultClassification.UNKNOWN)
                self.assertEqual(wrong_id.error_code, "RESPONSE_COMMAND_ID_MISMATCH")
                # Full-map readiness and direction are verified by C# VerifyFullMapToggle.
                # Python uses generic terminal classification for this command.
                tampered = dict(world, overworld=dict(fullMapOpen=not opened, mapReady=False))
                self.assertEqual(self.classify(command, evidence, evidence, v,
                                               worldSnapshot=tampered, requestFingerprint="wrong"),
                                 governance.ResultClassification.TERMINAL_OK)

    def test_partial_full_bag_requires_native_remainder_and_slot_facts(self):
        command = "reward_claim_all"
        evidence = "REWARD_PARTIAL_INVENTORY_FULL"
        world = dict(sessionId="s", sequence=16, stateHash="h16", sceneMode="reward",
                     inventoryFreeSlots=0, rewardDetail=dict(itemCount=1))
        facts = [evidence, "inventory_free_slots:0", "remaining:SkillBookCharacterx2",
                 "gold_gain:166", "soul_gain:4", "time_money_gain:2"]
        v = dict(riskTier="IRREVERSIBLE", retryPolicy="DO_NOT_RETRY_SAME_INTENT", provenFacts=facts)
        self.assertEqual(self.classify(command, evidence, evidence, v, worldSnapshot=world),
                         governance.ResultClassification.TERMINAL_OK)
        for missing in ("inventory_free_slots:0", "remaining:SkillBookCharacterx2"):
            with self.subTest(missing=missing):
                self.assert_invalid_settlement(self.classify_receipt(
                    command, evidence, evidence, dict(v, provenFacts=[f for f in facts if f != missing]),
                    worldSnapshot=world))

    def test_stage_boss_handoff_requires_bound_ended_snapshot(self):
        for command in ("play_card", "end_turn", "use_fixed_ability", "use_battle_item"):
            for surface in ("unlock", "dialogue", "field"):
                with self.subTest(command=command, surface=surface):
                    state = dict(sessionId="s", sequence=16, stateHash="h16", battleId="battle",
                                 battleEnded=True, inBattle=False, stageBossVictorySurface=surface)
                    for change in ({}, {"battleId": "other"}, {"battleEnded": False},
                                   {"stageBossVictorySurface": None}, {"sessionId": "other"}):
                        actual = self.classify(command, "STAGE_BOSS_VICTORY_HANDOFF", None, {},
                                               snapshot={"state": dict(state, **change)})
                        expected = governance.ResultClassification.UNKNOWN if change else governance.ResultClassification.TERMINAL_OK
                        self.assertEqual(actual, expected)

    def test_native_request_fingerprint_vectors(self):
        gift = governance.build_authorized_request("gift_item_confirm", expected_sequence=8, expected_state_hash="ab12",
                                                   payload={"modalSessionId": "gift-9"})
        item = governance.build_authorized_request("use_battle_item", expected_battle_id="battle", expected_state_hash="ab",
                                                   payload={"itemSource": "inventory", "itemIndex": 3, "targetActorId": "ally-1"})
        self.assertEqual(governance._settlement_fingerprint(gift), "8736375adcce37527a565bf9b333299f5f050cb434f26308a12580ae26bfcea6")
        self.assertEqual(governance._settlement_fingerprint(item), "8dcaca63841212bf0dad4fc62d59555815b602042f23d3215425e980d5864576")

    def test_handoff_requires_all_settlement_evidence(self):
        handoff = dict(sourceToken="s/charstat/1/1", destinationToken="s/ui/2", destinationKind="NovelUI", stableFrames=2,
                       saveBindingMatched=True, conservationComplete=True, unexpectedDeltaCount=0)
        v = dict(riskTier="REVERSIBLE", retryPolicy="REOBSERVE_AND_DECIDE",
                 provenFacts=["source_closed", "destination_stable", "protected_ledgers_unchanged"], openQuestions=[])
        def check(command, fields, **changes):
            return self.classify(command, "WORLD_SETTLED_HANDOFF", "SETTLED_HANDOFF", dict(v, handoff=fields), **changes)
        self.assertEqual(check("char_stat_close", handoff), governance.ResultClassification.TERMINAL_OK)
        self.assertEqual(check("ui_click_button", handoff), governance.ResultClassification.UNKNOWN)
        for bad in ({"sourceToken": ""}, {"stableFrames": True}, {"stableFrames": 1},
                    {"destinationToken": handoff["sourceToken"]}, {"destinationToken": "other/ui/2"},
                    {"conservationComplete": False}, {"unexpectedDeltaCount": False}, {"saveBindingMatched": None}):
            with self.subTest(bad=bad):
                self.assertEqual(check("char_stat_close", dict(handoff, **bad)), governance.ResultClassification.UNKNOWN)
        for bad in ({"beforeSequence": 8}, {"beforeStateHash": "wrong"}, {"afterSequence": 17}):
            self.assertEqual(check("char_stat_close", handoff, window=bad), governance.ResultClassification.UNKNOWN)
        self.assertEqual(check("close_char_stat", handoff, worldSnapshot=dict(sessionId="other", sequence=16, stateHash="h16")),
                         governance.ResultClassification.UNKNOWN)

    def test_defeat_requires_original_action_and_matching_end_type(self):
        t = dict(commandId="cmd", requestFingerprint="fp", sessionId="s", sourceBattleId="battle", sourceTurn=2,
                 actionEvidenceType="BOUND_ITEM_CONSUMED", nativeEndType=2, outcome="DEFEAT_NO_GAME_OVER",
                 triggerSeq=12, terminalSeq=14)
        def check(fields, **changes):
            return self.classify("use_battle_item", "BATTLE_DEFEAT_SETTLED", "BATTLE_TERMINAL", dict(battleTerminal=fields), **changes)
        self.assertEqual(check(t), governance.ResultClassification.TERMINAL_OK)
        for bad in ({"triggerSeq": 10}, {"terminalSeq": 17}, {"terminalSeq": 12}, {"sessionId": "other"},
                    {"nativeEndType": True}, {"nativeEndType": 1}, {"sourceBattleId": "new"},
                    {"actionEvidenceType": "BOUND_SKILL_USED"}, {"commandId": "old"}, {"requestFingerprint": "wrong"}):
            with self.subTest(bad=bad):
                self.assertEqual(check(dict(t, **bad)), governance.ResultClassification.UNKNOWN)
        self.assertEqual(check(t, window={"beforeStateHash": "wrong"}), governance.ResultClassification.UNKNOWN)

    def test_scoped_tier_one_success_requires_positive_action_evidence(self):
        close = dict(riskTier="REVERSIBLE", retryPolicy="REOBSERVE_AND_DECIDE", provenFacts=["CHAR_STAT_CLOSED"])
        for command, evidence, phase, fields in (
            ("char_stat_close", "CHAR_STAT_CLOSED", "CHAR_STAT_CLOSED", close),
            ("end_turn", "TURN_ADVANCED", None, {}),
            ("play_card", "PLAY_CARD_REMOVED", None, {}),
            ("use_fixed_ability", "FIXED_ABILITY_USED", None, {}),
            ("use_battle_item", "BATTLE_ACTIVE_ITEM_USED", None, {}),
        ):
            with self.subTest(command=command):
                self.assertEqual(self.classify(command, evidence, phase, fields), governance.ResultClassification.TERMINAL_OK)
                for v in (None, {}, {"effectObserved": True, "evidenceType": "CUSTOM_VERIFIED"}):
                    self.assertEqual(self.classify(command, evidence, phase, fields, verification=v),
                                     governance.ResultClassification.UNKNOWN)
                self.assertEqual(self.classify(command, evidence, phase, fields, requestFingerprint="old"),
                                 governance.ResultClassification.UNKNOWN)

    def test_gift_success_requires_exact_delta_binding_and_close(self):
        g = dict(modalSessionId="gift", expectedCount=2, creditedCount=2, exactDeltaMatched=True, windowClosed=True)
        def check(fields, **changes):
            return self.classify("gift_item_confirm", "GIFT_ITEMS_CLAIMED", "GIFT_CLAIM_SETTLED",
                    dict(riskTier="IRREVERSIBLE", retryPolicy="DO_NOT_RETRY_SAME_INTENT", giftClaim=fields), **changes)
        self.assertEqual(check(g), governance.ResultClassification.TERMINAL_OK)
        for bad in ({"expectedCount": True}, {"modalSessionId": "other"}, {"windowClosed": False},
                    {"creditedCount": 1}, {"exactDeltaMatched": False}):
            self.assertEqual(check(dict(g, **bad)), governance.ResultClassification.UNKNOWN)
        self.assertEqual(check(g, requestFingerprint="stale"), governance.ResultClassification.UNKNOWN)
        self.assertEqual(check(g, errorCode="error"), governance.ResultClassification.UNKNOWN)

if __name__ == "__main__":
    unittest.main()
