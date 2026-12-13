import inspect
import unittest
from typing import Any, List
import bridge_client
import governance
from tests.governance_support import (
    _FakeClock, _sample_brief, _valid_reconcile_report, _event_window_receipt,
)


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
