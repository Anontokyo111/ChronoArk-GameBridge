"""Validate evidence for clearing an unresolved command without mutating the gate."""

from dataclasses import dataclass
from typing import Any, Dict, Optional, Set


ALLOWED_RECONCILIATION_SOURCES: Set[str] = {
    "bridge_readonly_reconcile",
    "operator_verified_snapshot",
}

ALLOWED_DETERMINED_OUTCOMES: Set[str] = {
    "CONFIRMED_APPLIED",
    "CONFIRMED_NOT_APPLIED",
    "CONFIRMED_PARTIAL_EFFECT",
    "CONFIRMED_DEFECT_CONTAINED",
}


def _party_mp_outcome(fields: Any) -> Optional[str]:
    """Validate same-dispatch native evidence against the C# completion rule."""
    if not isinstance(fields, dict):
        return None
    if fields.get("targetScope") != "current_run_party" or fields.get("evidenceSource") != "same_dispatch_native":
        return None
    before, after, cost = fields.get("before"), fields.get("after"), fields.get("expectedCost")
    for sample in (before, after):
        if not isinstance(sample, dict):
            return None
        if any(type(sample.get(key)) is not int for key in ("soulstones", "upgradeCount", "effectiveAp")):
            return None
        if sample["soulstones"] < 0 or sample["upgradeCount"] < 0:
            return None
    if type(cost) is not int or not 0 <= cost <= before["soulstones"] or before["upgradeCount"] >= 5:
        return None
    delta = (
        after["upgradeCount"] - before["upgradeCount"],
        after["effectiveAp"] - before["effectiveAp"],
        before["soulstones"] - after["soulstones"],
    )
    if delta == (1, 1, cost):
        outcome, reasons = "CONFIRMED_APPLIED", ("EXACT_NATIVE_DELTA",)
    elif delta == (0, 0, 0):
        outcome, reasons = "CONFIRMED_NOT_APPLIED", ("NO_NATIVE_DELTA",)
    else:
        outcome, reasons = "CONFIRMED_PARTIAL_EFFECT", ("UNEXPECTED_NATIVE_DELTA", "NATIVE_EXCEPTION")
    if fields.get("outcome") == outcome and fields.get("reason") in reasons:
        return outcome
    return None


@dataclass(frozen=True)
class CommandOutcomeEvidence:
    """Action-specific evidence proving the concrete outcome of an unknown command.

    Prevents clearing a pending unknown world command using only an unrelated valid snapshot
    or a generic/default summary string.
    """

    command_id: str
    command_type: str
    determined_outcome: str
    evidence_fields: Dict[str, Any]
    verifier_note: str

    def is_valid(
        self,
        expected_command_id: Optional[str] = None,
        expected_command_type: Optional[str] = None,
    ) -> bool:
        if type(self.command_id) is not str or not self.command_id.strip():
            return False
        if expected_command_id is not None and self.command_id.strip() != expected_command_id.strip():
            return False
        if type(self.command_type) is not str or not self.command_type.strip():
            return False
        if expected_command_type is not None and self.command_type.strip() != expected_command_type.strip():
            return False
        if type(self.determined_outcome) is not str or self.determined_outcome not in ALLOWED_DETERMINED_OUTCOMES:
            return False
        if type(self.verifier_note) is not str or not self.verifier_note.strip():
            return False
        if not isinstance(self.evidence_fields, dict) or len(self.evidence_fields) == 0:
            return False
        if self.evidence_fields.get("receiptSource") == "server_factored_receipt":
            return False

        # Reject generic snapshot metadata pretending to be action-outcome proof.
        non_generic_keys = {
            k for k in self.evidence_fields.keys()
            if type(k) is str and k.strip() and k not in ("stateHash", "sequence", "sceneMode", "timestamp")
        }
        if not non_generic_keys:
            return False

        ctype = self.command_type.strip()
        outcome = self.determined_outcome
        defect_contained = self.evidence_fields.get("defectContained")
        if outcome == "CONFIRMED_DEFECT_CONTAINED" and defect_contained is not True:
            # Never allow defectContained=False or missing defectContained under CONFIRMED_DEFECT_CONTAINED!
            return False

        if ctype == "store_buy_item":
            # E004-HF3: Require exact parity with online ExecStoreBuyItem price verification!
            # Must provide itemDelivered (exact bool), goldDelta (exact int >= 0), AND expectedCost (exact int >= 0).
            item_delivered = self.evidence_fields.get("itemDelivered")
            gold_delta = self.evidence_fields.get("goldDelta")
            expected_cost = self.evidence_fields.get("expectedCost")
            if type(item_delivered) is not bool:
                return False
            if type(gold_delta) is not int or gold_delta < 0:
                return False
            if type(expected_cost) is not int or expected_cost < 0:
                return False
            if outcome == "CONFIRMED_NOT_APPLIED":
                # Zero side effects only: gold deducted without delivery is a PARTIAL EFFECT, NEVER NOT_APPLIED!
                return item_delivered is False and gold_delta == 0
            if outcome == "CONFIRMED_APPLIED":
                # Must match online ExecStoreBuyItem rule: item delivered AND goldDelta == expectedCost
                # (covers exact price AND valid zero-price 0==0; rejects overcharge & undercharge!).
                return item_delivered is True and gold_delta == expected_cost
            if outcome == "CONFIRMED_PARTIAL_EFFECT":
                # Must reflect a real partial effect / price discrepancy:
                # 1) gold deducted without item delivery (itemDelivered=False, goldDelta>0), OR
                # 2) item delivered with wrong charge (overcharge or undercharge: goldDelta != expectedCost).
                is_undelivered_charge = (item_delivered is False and gold_delta > 0)
                is_wrong_charge_delivery = (item_delivered is True and gold_delta != expected_cost)
                return is_undelivered_charge or is_wrong_charge_delivery
            if outcome == "CONFIRMED_DEFECT_CONTAINED":
                return defect_contained is True
            return False

        if ctype == "equip_inventory_item":
            # Must explicitly record equip/inventory slot inspection or strict defectContained=True!
            has_slot_check = (
                "equipSlotObserved" in self.evidence_fields
                and "inventorySlotObserved" in self.evidence_fields
            )
            if outcome == "CONFIRMED_DEFECT_CONTAINED":
                return defect_contained is True
            if outcome in ("CONFIRMED_APPLIED", "CONFIRMED_NOT_APPLIED"):
                return has_slot_check and defect_contained is not False
            if outcome == "CONFIRMED_PARTIAL_EFFECT":
                return has_slot_check or type(defect_contained) is bool
            return False

        if ctype == "reward_claim_all":
            # E005-HF / E005-HF2: Exact parity with C# ExecRewardClaimAll:
            # - Distinguishes readable-and-empty panel (panelWasEmpty=True + rewardContainerReadable=True)
            #   from unreadable container (rewardContainerReadable=False -> NEVER CONFIRMED_APPLIED!).
            # - Non-empty panels require exact gold, exact soulstones, and per-key non-currency delivery.
            reward_closed = self.evidence_fields.get("rewardClosed")
            container_readable = self.evidence_fields.get("rewardContainerReadable")
            expected_gold = self.evidence_fields.get("expectedGoldGain")
            actual_gold = self.evidence_fields.get("actualGoldGain")
            expected_soul = self.evidence_fields.get("expectedSoulGain")
            actual_soul = self.evidence_fields.get("actualSoulGain")
            expected_items = self.evidence_fields.get("expectedItems")
            delivered_items = self.evidence_fields.get("deliveredItems")

            if type(reward_closed) is not bool:
                return False
            if type(container_readable) is not bool:
                return False
            for val in (expected_gold, actual_gold, expected_soul, actual_soul):
                if type(val) is not int or val < 0:
                    return False
            if not self._is_valid_item_stack_map(expected_items):
                return False
            if not self._is_valid_item_stack_map(delivered_items):
                return False

            any_actual_gain = (
                actual_gold > 0
                or actual_soul > 0
                or any(v > 0 for v in delivered_items.values())
            )

            if container_readable is False:
                if outcome == "CONFIRMED_APPLIED":
                    return False
                if outcome == "CONFIRMED_NOT_APPLIED":
                    return reward_closed is False and not any_actual_gain
                if outcome == "CONFIRMED_PARTIAL_EFFECT":
                    return reward_closed is True or any_actual_gain
                if outcome == "CONFIRMED_DEFECT_CONTAINED":
                    return defect_contained is True
                return False

            total_expected_items = sum(expected_items.values())
            is_empty_expected = (expected_gold == 0 and expected_soul == 0 and total_expected_items == 0)
            if is_empty_expected:
                # Matches C# ExecRewardClaimAll Case 1: a readable, verified-empty reward panel closing cleanly.
                if self.evidence_fields.get("panelWasEmpty") is not True:
                    return False
                if outcome == "CONFIRMED_APPLIED":
                    return reward_closed is True and not any_actual_gain
                if outcome == "CONFIRMED_NOT_APPLIED":
                    return reward_closed is False and not any_actual_gain
                if outcome == "CONFIRMED_PARTIAL_EFFECT":
                    return any_actual_gain
                if outcome == "CONFIRMED_DEFECT_CONTAINED":
                    return defect_contained is True
                return False

            gold_exact = (actual_gold == expected_gold)
            soul_exact = (actual_soul == expected_soul)
            all_expected_items_delivered = all(
                delivered_items.get(k, 0) >= req
                for k, req in expected_items.items()
                if req > 0
            )
            full_delivery = (
                reward_closed is True
                and gold_exact
                and soul_exact
                and all_expected_items_delivered
            )

            if outcome == "CONFIRMED_APPLIED":
                return full_delivery
            if outcome == "CONFIRMED_NOT_APPLIED":
                return reward_closed is False and not any_actual_gain
            if outcome == "CONFIRMED_PARTIAL_EFFECT":
                # Partial currency, missing/swapped item, or panel closed without full exact delivery -> SAFE_STOP!
                return (reward_closed is True or any_actual_gain) and not full_delivery
            if outcome == "CONFIRMED_DEFECT_CONTAINED":
                return defect_contained is True
            return False

        if ctype == "dialogue_advance":
            # E005-HF P1 / P0-3: Exact parity with C# ExecDialogueAdvance (excludes typewriter currentText animation).
            dialogue_closed = self.evidence_fields.get("dialogueClosed")
            now_printing_before = self.evidence_fields.get("nowPrintingBefore")
            now_printing_after = self.evidence_fields.get("nowPrintingAfter")
            text_index_before = self.evidence_fields.get("textIndexBefore")
            text_index_after = self.evidence_fields.get("textIndexAfter")
            line_changed = self.evidence_fields.get("lineChanged")
            choice_opened = self.evidence_fields.get("choiceOpened")

            for bval in (dialogue_closed, now_printing_before, now_printing_after, line_changed, choice_opened):
                if type(bval) is not bool:
                    return False
            if type(text_index_before) is not int or type(text_index_after) is not int:
                return False
            if dialogue_closed is True and now_printing_after is True:
                return False

            print_finished = (now_printing_before is True and now_printing_after is False)
            index_advanced = (text_index_after != text_index_before)
            authoritative_transition = (
                dialogue_closed
                or print_finished
                or index_advanced
                or line_changed
                or choice_opened
            )

            if outcome == "CONFIRMED_APPLIED":
                return authoritative_transition
            if outcome == "CONFIRMED_NOT_APPLIED":
                return not authoritative_transition
            if outcome == "CONFIRMED_PARTIAL_EFFECT":
                partial_reason = self.evidence_fields.get("partialReason")
                return (
                    not authoritative_transition
                    and type(partial_reason) is str
                    and bool(partial_reason.strip())
                )
            if outcome == "CONFIRMED_DEFECT_CONTAINED":
                return defect_contained is True
            return False

        if ctype == "ark_start_run":
            # E005-HF P0-1 / P0-3: Separate loading-only from confirmed Stage1_1 entry / Ark UI open,
            # and enforce Ark source-scene prerequisite.
            source_scene_in_ark = self.evidence_fields.get("sourceSceneInArk")
            loading_only = self.evidence_fields.get("loadingOnly")
            stage11_entered = self.evidence_fields.get("stage11Entered")
            ark_ui_opened = self.evidence_fields.get("arkUiOpened")
            observed_stage_key = self.evidence_fields.get("observedStageKey")

            for bval in (source_scene_in_ark, loading_only, stage11_entered, ark_ui_opened):
                if type(bval) is not bool:
                    return False
            if observed_stage_key is not None and type(observed_stage_key) is not str:
                return False
            if stage11_entered is True and (loading_only is True or observed_stage_key != "Stage1_1"):
                return False

            if outcome == "CONFIRMED_APPLIED":
                return (
                    source_scene_in_ark is True
                    and loading_only is False
                    and ((stage11_entered is True and observed_stage_key == "Stage1_1") or ark_ui_opened is True)
                )
            if outcome == "CONFIRMED_NOT_APPLIED":
                if source_scene_in_ark is True and observed_stage_key not in (None, ""):
                    return False
                return loading_only is False and stage11_entered is False and ark_ui_opened is False
            if outcome == "CONFIRMED_PARTIAL_EFFECT":
                # Loading started without reaching Stage1_1, unintended transition from non-Ark scene,
                # or transition into an unexpected non-Stage1_1 stage -> SAFE_STOP!
                wrong_stage_entered = (
                    source_scene_in_ark is True
                    and observed_stage_key not in (None, "", "Stage1_1")
                )
                return loading_only is True or wrong_stage_entered or (
                    source_scene_in_ark is False and (stage11_entered or ark_ui_opened)
                )
            if outcome == "CONFIRMED_DEFECT_CONTAINED":
                return defect_contained is True
            return False

        if ctype == "char_stat_upgrade_mp":
            return _party_mp_outcome(self.evidence_fields) == outcome

        if ctype == "pre_run_toggle_char":
            # E006: Exact parity with C# ExecPreRunToggleChar — binds target by characterKey,
            # verifies exact selected flip + selectedCount delta + all other characters unchanged!
            target_key = self.evidence_fields.get("targetCharacterKey")
            selected_before = self.evidence_fields.get("selectedBefore")
            selected_after = self.evidence_fields.get("selectedAfter")
            count_before = self.evidence_fields.get("selectedCountBefore")
            count_after = self.evidence_fields.get("selectedCountAfter")
            others_unchanged = self.evidence_fields.get("otherSelectionsUnchanged")

            if type(target_key) is not str or not target_key.strip():
                return False
            for bval in (selected_before, selected_after, others_unchanged):
                if type(bval) is not bool:
                    return False
            for ival in (count_before, count_after):
                if type(ival) is not int or ival < 0:
                    return False

            expected_selected_after = not selected_before
            expected_count_after = count_before + (1 if expected_selected_after else -1)
            exact_toggle = (
                selected_after is expected_selected_after
                and count_after == expected_count_after
                and others_unchanged is True
            )
            no_effect = (
                selected_after is selected_before
                and count_after == count_before
                and others_unchanged is True
            )

            if outcome == "CONFIRMED_APPLIED":
                return exact_toggle
            if outcome == "CONFIRMED_NOT_APPLIED":
                return no_effect
            if outcome == "CONFIRMED_PARTIAL_EFFECT":
                # Wrong character selected or bystander selection drifted -> SAFE_STOP!
                return not exact_toggle and not no_effect
            if outcome == "CONFIRMED_DEFECT_CONTAINED":
                return defect_contained is True
            return False

        # E005-HF P0-3: FAIL-CLOSED by default! Any command_type without an explicit schema validator is REJECTED.
        return False

    @staticmethod
    def _is_valid_item_stack_map(obj: Any) -> bool:
        if not isinstance(obj, dict):
            return False
        for k, v in obj.items():
            if type(k) is not str or not k.strip():
                return False
            if type(v) is not int or v < 0:
                return False
        return True


@dataclass(frozen=True)
class ReconciliationReport:
    """Scoped, strictly-typed evidence required to clear a specific pending unknown command (I-05)."""

    reconciliation_epoch: int
    command_id: str
    evidence_source: str
    snapshot_read: bool
    observed_state_version: str
    recorded_result_checked: bool
    prior_effect_determined: bool
    unresolved_uncertainty: bool = False
    read_error: Optional[str] = None
    summary: str = ""
    battle_id: Optional[str] = None
    recorded_result: Optional[Dict[str, Any]] = None
    recorded_http_status: Optional[int] = None
    outcome_evidence: Optional[CommandOutcomeEvidence] = None
    draw_world: Optional[Dict[str, Any]] = None
    observed_snapshot: Optional[Dict[str, Any]] = None

    def is_valid(self) -> bool:
        if type(self.reconciliation_epoch) is not int or self.reconciliation_epoch <= 0:
            return False
        if type(self.command_id) is not str or not self.command_id.strip():
            return False
        if type(self.evidence_source) is not str or self.evidence_source not in ALLOWED_RECONCILIATION_SOURCES:
            return False
        if type(self.snapshot_read) is not bool or self.snapshot_read is not True:
            return False
        if type(self.observed_state_version) is not str or not self.observed_state_version.strip():
            return False
        if ":" not in self.observed_state_version:
            return False
        sv_parts = self.observed_state_version.split(":")
        if len(sv_parts) >= 3:
            sv_hash = sv_parts[-1].strip()
            if not sv_hash or sv_hash.lower() == "hash_err":
                return False
        if type(self.recorded_result_checked) is not bool or self.recorded_result_checked is not True:
            return False
        if type(self.prior_effect_determined) is not bool or self.prior_effect_determined is not True:
            return False
        if type(self.unresolved_uncertainty) is not bool or self.unresolved_uncertainty is not False:
            return False
        if self.read_error is not None:
            if type(self.read_error) is not str or self.read_error.strip() != "":
                return False
        if self.battle_id is not None:
            if type(self.battle_id) is not str or not self.battle_id.strip():
                return False
        if self.outcome_evidence is not None:
            if not isinstance(self.outcome_evidence, CommandOutcomeEvidence):
                return False
            if not self.outcome_evidence.is_valid(expected_command_id=self.command_id):
                return False
        return True
