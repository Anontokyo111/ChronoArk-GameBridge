from copy import deepcopy
import os
import tempfile
import unittest
from unittest.mock import patch
import bridge_client
import governance
from tests.governance_support import (
    _ENDGAME_ACTIONS, _CAMP_FIELD, _UNKNOWN_SPACE, _ADVANCED_DIALOGUE, _endgame_world_receipt,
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

    def test_mp_success_binds_fingerprint_and_session_live_and_in_history(self):
        for slot in (None, "Save3"):
            pending = governance.PendingUnknownCommand(
                command_id=self.command_id, command_type=self.command_type, expected_battle_id=None,
                reconciliation_epoch=1, reason="transport", request_fingerprint="fp", session_id="s", grant_slot=slot)
            for fp, session in (("fp", "s"), ("other", "s"), ("fp", "other"), (None, "s"), ("fp", None)):
                with self.subTest(slot=slot, fp=fp, session=session):
                    body = self.receipt()
                    if fp:
                        body["requestFingerprint"] = fp
                    if session:
                        body["worldSnapshot"] = {"sessionId": session}
                    live = governance.classify_command_result(
                        body, self.command_id, 200, expected_command_type=self.command_type,
                        expected_fingerprint="fp", expected_session_id="s")
                    history = governance.classify_recorded_command_result(body, 200, pending)
                    expected = (governance.ResultClassification.TERMINAL_OK if (fp, session) == ("fp", "s")
                                else governance.ResultClassification.UNKNOWN)
                    self.assertEqual((live.kind, history.kind), (expected, expected))

    def test_mp_lease_without_journal_retains_identity_for_history(self):
        gate = governance.GovernanceGate()
        gate.evaluate_action(self.command_type, {}, command_id=self.command_id, expected_session_id="s",
                             expected_sequence=10, expected_state_hash="h10", acquire_lease=True)
        fingerprint = gate.active_command.request_fingerprint
        self.assertTrue(fingerprint)
        body = dict(self.receipt(), requestFingerprint="unrelated", worldSnapshot={"sessionId": "s"})
        gate.observe_command_result(body, self.command_id, http_status=200)
        pending = gate.pending_unknown_commands[self.command_id]
        self.assertEqual((pending.request_fingerprint, pending.session_id), (fingerprint, "s"))
        self.assertEqual(governance.classify_recorded_command_result(body, 200, pending).kind,
                         governance.ResultClassification.UNKNOWN)

    def reserve_shared(self, action, payload):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.enterContext(patch.dict(os.environ, LOCALAPPDATA=tmp.name))
        gate = governance.GovernanceGate()
        gate.bind_journal("s", "Save3")
        lease = gate.evaluate_action(action, payload, command_id=self.command_id, expected_session_id="s",
                                     expected_sequence=100, expected_state_hash="h100", acquire_lease=True)
        self.assertTrue(lease.allowed)
        self.assertTrue(gate.reserve_action(("s", "Save3"), self.command_id, lease.lease_token, None))
        return gate, lease.lease_token

    def assert_shared_lock(self, gate):
        self.assertIn(self.command_id, gate.journal.pending())
        self.assertIsNone(gate.journal.resolution())
        other = governance.GovernanceGate()
        other.bind_journal("s", "Save3")
        self.assertEqual(other.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
        decision = other.evaluate_action("event_choose", {"optionIndex": 1}, command_id="next", acquire_lease=True)
        self.assertFalse(decision.allowed)
        self.assertIsNone(other.active_command)

    def test_partial_safe_stop_keeps_shared_reservation(self):
        gate, token = self.reserve_shared(self.command_type, {})
        partial = self.receipt("CONFIRMED_PARTIAL_EFFECT")
        partial["requestFingerprint"] = gate.active_command.request_fingerprint
        gate.complete_command(self.command_id, self.command_type, None, 504, partial, lease_token=token)
        self.assertEqual(gate.state, governance.GovernanceState.SAFE_STOP)
        self.assert_shared_lock(gate)

    def test_ready_world_cannot_archive_shared_event(self):
        gate, token = self.reserve_shared("event_choose", {"optionIndex": 0})
        gate.mark_transport_unknown(self.command_id, None, "TRANSPORT_DROP", lease_token=token)
        client = bridge_client.GameBridgeClient(governance_gate=gate)
        client.world_snapshot_checked = lambda: (200, dict(
            sessionId="s", activeSaveSlot=dict(slotName="Save3", index=2), sequence=101,
            stateHash="h101", decisionReadiness="READY", sceneMode="overworld", writeProtection={}))
        self.assertFalse(client.archive_world_pending(self.command_id, "re-observed"))
        self.assertFalse(gate.archived_history_unknown)
        self.assert_shared_lock(gate)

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

    def test_settlement_history_unavailable_consistency_and_missing_evidence(self):
        fallback = {
            "commandId": self.command_id,
            "commandType": self.command_type,
            "requestFingerprint": "fp-mp",
            "status": "OUTCOME_UNKNOWN",
            "ok": False,
            "errorCode": "SETTLEMENT_HISTORY_UNAVAILABLE",
            "executionStage": "SIDE_EFFECT_POSSIBLE",
            "verification": None,
        }
        pending = governance.PendingUnknownCommand(
            command_id=self.command_id,
            expected_battle_id=None,
            reconciliation_epoch=1,
            reason="TRANSPORT",
            command_type=self.command_type,
            request_fingerprint="fp-mp",
            session_id="s",
        )
        for http_status in (200, 409, 500):
            with self.subTest(http_status=http_status):
                live = governance.classify_command_result(
                    fallback, self.command_id, http_status, expected_command_type=self.command_type
                )
                recorded = governance.classify_recorded_command_result(fallback, 200, pending)
                self.assertEqual(live.kind, governance.ResultClassification.UNKNOWN)
                self.assertEqual(live.error_code, "SETTLEMENT_HISTORY_UNAVAILABLE")
                self.assertEqual(recorded.kind, governance.ResultClassification.UNKNOWN)
                self.assertEqual(recorded.error_code, "SETTLEMENT_HISTORY_UNAVAILABLE")

        gate = governance.GovernanceGate()
        gate.complete_command(self.command_id, self.command_type, None, 200, fallback)
        self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)
        client = bridge_client.GameBridgeClient(governance_gate=gate)
        client.world_snapshot_checked = lambda: (200, {"sequence": 2, "stateHash": "later-world"})
        client.get_result = lambda _: (200, fallback)
        self.assertFalse(client.reconcile_world_pending(self.command_id)[0])
        self.assertEqual(gate.state, governance.GovernanceState.RECONCILIATION_REQUIRED)

        # Clean pre-execution rejection without verification remains TERMINAL_REJECT_CLEAN,
        # whereas post-invocation FAILED (PARTY_MP_NOT_APPLIED) without verification is UNKNOWN.
        pre_reject = {
            "commandId": self.command_id,
            "commandType": self.command_type,
            "status": "REJECTED",
            "ok": False,
            "errorCode": "UPGRADE_NOT_AVAILABLE",
            "executionStage": "VALIDATING",
            "verification": None,
        }
        self.assertEqual(self.classify(pre_reject, 409), governance.ResultClassification.TERMINAL_REJECT_CLEAN)
        stripped_fail = self.receipt("CONFIRMED_NOT_APPLIED")
        stripped_fail["verification"] = None
        self.assertEqual(self.classify(stripped_fail, 200), governance.ResultClassification.UNKNOWN)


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
    def test_field_victory_history_needs_later_outside_snapshot(self):
        for kind, summary, ended in (
            ("PROGRAM_MASTER_BATTLE_VICTORY", "win actionWitness=BOUND_SKILL_USED", False),
            ("STAGE_BOSS_VICTORY_HANDOFF", "use_fixed_ability nativeWitness=BOUND_SKILL_USED "
                                          "nativeVictory=True stage_boss_victory surface=field", True),
        ):
            with self.subTest(kind=kind), tempfile.TemporaryDirectory() as root, patch.dict(os.environ, LOCALAPPDATA=root):
                client = bridge_client.GameBridgeClient("http://127.0.0.1:1")
                gate = client.governance
                gate.bind_journal("s", "Save3")
                pending = governance.PendingUnknownCommand("cmd", "battle", 1, "transport", "use_fixed_ability",
                    request_fingerprint="fp", session_id="s", submitted_state_version="battle:9:h9")
                self.assertTrue(gate.journal.reserve(pending))
                gate.bind_journal("s", "Save3")
                state = dict(sessionId="s", inBattle=False, battleEnded=ended, battleId=None,
                             sequence=16, stateHash="h16", stageBossVictorySurface="field", status="outside")
                receipt = dict(commandId="cmd", commandType=pending.command_type, ok=True, errorCode=None,
                               status="SUCCEEDED", requestFingerprint="fp", executionStage="COMPLETED",
                               snapshot=dict(state=state), verification=dict(accepted=True, executed=True,
                               effectObserved=True, beforeSequence=10, beforeStateHash="h9", afterSequence=16,
                               afterStateHash="h16", diffSummary=summary, evidenceType=kind))
                client.get_result = lambda _: (200, receipt)
                later = dict(sessionId="s", inBattle=False, battleId=None, status="outside", sequence=17, stateHash="h17")
                for bad in (dict(sessionId="alien"), dict(sequence=16), dict(sequence=15), dict(inBattle=True),
                            dict(battleId="other"), dict(battleId="battle"), dict(status="between_waves"),
                            dict(stateHash="hash_err"), dict(activeSaveSlot=dict(index=1, slotName="Save2"))):
                    client.decision_snapshot_checked = lambda: (200, dict(state=dict(later, **bad)))
                    self.assertFalse(client.reconcile_pending("cmd")[0], bad)
                    self.assertIn("cmd", gate.journal.pending())
                client.decision_snapshot_checked = lambda: (200, dict(state=later))
                self.assertTrue(client.reconcile_pending("cmd")[0])
                self.assertFalse(gate.journal.pending())

    def test_reward_history_clears_only_after_bound_delivery(self):
        for kind, facts in (
            ("ANVIL_RELIC_DELIVERED", ["exact_selected_relic_delivered", "reward_slot_cleared"]),
            ("REWARD_PARTIAL_INVENTORY_FULL", ["REWARD_PARTIAL_INVENTORY_FULL", "inventory_free_slots:0",
                "remaining:bookx1", "gold_gain:0", "soul_gain:0", "time_money_gain:0", "special_rewards_delivered:1"]),
        ):
            with self.subTest(kind=kind):
                client = bridge_client.GameBridgeClient("http://127.0.0.1:1")
                pending = governance.PendingUnknownCommand("claim", None, 1, "timeout", "reward_claim_all",
                    request_fingerprint="fp", session_id="s", submitted_state_version="world:9:h9")
                client.governance.pending_unknown_commands["claim"] = pending
                world = dict(sessionId="s", sequence=16, stateHash="h16", sceneMode="reward",
                             inventoryFreeSlots=0, rewardDetail=dict(itemCount=1))
                receipt = dict(commandId="claim", commandType=pending.command_type, ok=True, errorCode=None,
                               status="SUCCEEDED", requestFingerprint="fp", executionStage="COMPLETED",
                               worldSnapshot=world, verification=dict(accepted=True, executed=True, effectObserved=True,
                               beforeSequence=10, beforeStateHash="h9", afterSequence=16, afterStateHash="h16",
                               lifecyclePhase=kind, evidenceType=kind, riskTier="IRREVERSIBLE",
                               retryPolicy="DO_NOT_RETRY_SAME_INTENT", provenFacts=facts))
                client.world_snapshot_checked = lambda: (200, dict(world, sequence=17))
                client.get_result = lambda _: (200, dict(receipt, requestFingerprint="wrong"))
                self.assertFalse(client.reconcile_world_pending("claim")[0])
                client.get_result = lambda _: (200, receipt)
                self.assertTrue(client.reconcile_world_pending("claim")[0])

    def test_wait_paid_wave_and_scripted_victory(self):
        state = dict(sessionId="s", battleId="battle", sequence=16, stateHash="h16",
                     inBattle=True, battleEnded=False)

        def check(summary, kind="WAIT_TURN_USED", **changes):
            return self.classify_receipt("wait_turn", kind, None, dict(diffSummary=summary),
                                         snapshot=dict(state=dict(state, **changes)), executionStage="COMPLETED")

        ok = governance.ResultClassification.TERMINAL_OK
        paid = "WaitAct entered EnemyTurn(false), AP -1"
        self.assertEqual(check(paid).kind, ok)
        self.assert_invalid_settlement(check(paid, victoryRewardReady=True))
        self.assert_invalid_settlement(check(paid, inBattle=False, battleEnded=True))
        wave = dict(battleWave=1, waveRewardReady=True, battleEnded=True, inBattle=False)
        self.assertEqual(check("WAIT_TURN_USED first_wave_reward_ready", **wave).kind, ok)
        self.assert_invalid_settlement(check(paid, **wave))
        self.assert_invalid_settlement(check(paid, "FIRST_WAVE_ACTION_OBSERVED", **wave))
        end = dict(inBattle=False, battleEnded=True)
        boss = "STAGE_BOSS_VICTORY_HANDOFF"
        for surface in ("field", "unlock", "dialogue"):
            summary = "WAIT_TURN_USED nativeVictory=True surface=" + surface
            self.assertEqual(check(summary, boss, stageBossVictorySurface=surface, **end).kind, ok)
            self.assert_invalid_settlement(check(summary, boss, stageBossVictorySurface=surface,
                                                 victoryRewardReady=True, **end))
        scripted = "PROGRAM_MASTER_BATTLE_VICTORY"
        self.assertEqual(check("win actionWitness=WAIT_TURN_USED", scripted, **end).kind, ok)
        self.assert_invalid_settlement(check("win", scripted, **end))

    def classify(self, command, evidence, phase, extra, **changes):
        return self.classify_receipt(command, evidence, phase, extra, **changes).kind

    def classify_receipt(self, command, evidence, phase, extra, **changes):
        snapshot = dict(sessionId="s", sequence=16, stateHash="h16")
        if command == "use_battle_item" and evidence != "BATTLE_DEFEAT_SETTLED":
            snapshot["battleId"] = "battle"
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
                # A mismatched request fingerprint still invalidates the receipt.
                tampered = dict(world, overworld=dict(fullMapOpen=not opened, mapReady=False))
                self.assertEqual(self.classify(command, evidence, evidence, v,
                                               worldSnapshot=tampered, requestFingerprint="wrong"),
                                 governance.ResultClassification.UNKNOWN)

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

    def test_ordinary_item_receipt_requires_bound_battle_live_and_in_history(self):
        pending = governance.PendingUnknownCommand(
            command_id="cmd", command_type="use_battle_item", expected_battle_id="battle", reconciliation_epoch=1,
            reason="transport", request_fingerprint="fp", session_id="s", submitted_state_version="battle:9:h9")
        for kind in ("BATTLE_POTION_USED", "BATTLE_CONSUMABLE_USED", "BATTLE_ACTIVE_ITEM_USED"):
            for battle in ("battle", "other", None):
                with self.subTest(kind=kind, battle=battle):
                    state = dict(sessionId="s", sequence=16, stateHash="h16", battleId=battle)
                    body = dict(commandId="cmd", commandType="use_battle_item", requestFingerprint="fp",
                                ok=True, status="SUCCEEDED", errorCode=None, snapshot={"state": state},
                                verification=dict(accepted=True, executed=True, effectObserved=True, evidenceType=kind,
                                                  beforeSequence=10, beforeStateHash="h9", afterSequence=16, afterStateHash="h16"))
                    live = governance.classify_command_result(
                        body, "cmd", 200, expected_command_type=pending.command_type, expected_fingerprint="fp",
                        expected_battle_id="battle", expected_session_id="s", submitted_state_version="battle:9:h9")
                    history = governance.classify_recorded_command_result(body, 200, pending)
                    expected = (governance.ResultClassification.TERMINAL_OK if battle == "battle"
                                else governance.ResultClassification.UNKNOWN)
                    self.assertEqual((live.kind, history.kind), (expected, expected))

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
