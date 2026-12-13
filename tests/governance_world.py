import governance
from tests.governance_support import GovernanceHttpCase


class WorldSettlementHttpTests(GovernanceHttpCase):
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
