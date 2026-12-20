"""Offline regressions for executable observations and the external clients."""
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, call, patch

from agent_observation import ObservationCache, apply_delta, delta_scope, observation_scope
from bridge_client import compact_decision_view
from bridge_control.mcp_protocol import resolve, valid_selector, wire_view
from e2e_run_agent import SimpleExternalAgent, UnresolvedActionStop


class BattleBindingTests(unittest.TestCase):
    def test_same_battle_id_new_wave_requires_full_baseline(self):
        cache = ObservationCache()
        state = dict(sessionId="s", battleId="boss", battleWave=1, turn=3)
        before = compact_decision_view(dict(state=state))
        same = compact_decision_view(dict(state=dict(state, turn=4)))
        after = compact_decision_view(dict(state=dict(state, battleWave=2)))
        self.assertEqual(observation_scope(before), observation_scope(same))
        self.assertNotEqual(observation_scope(before), observation_scope(after))
        first = cache.observe(before, delta_scope(before))
        fresh = cache.observe(after, delta_scope(after), first["revision"])
        self.assertEqual(fresh["view"], after)
        forged = dict(base=first["revision"], revision=fresh["revision"],
                      changed={"battle": after["battle"]}, removed=[])
        with self.assertRaises(ValueError):
            apply_delta(first, forged)

    def test_single_candidate_never_supplies_missing_identity(self):
        # After swapping #6, the only playable card is the newly drawn #207.
        cases = (
            ("play_card", dict(cardInstanceId=207), dict(targetActorId="enemy_1")),
            ("play_card", dict(cardInstanceId=1), dict(targetCardInstanceId=207)),
            ("exchange_card", dict(cardInstanceId=207), {}),
            ("use_fixed_ability", dict(actorId="ally_1"), dict(targetActorId="enemy_1")),
        )
        for command, source, target in cases:
            with self.subTest(command=command, target=target):
                payload = {**source, **target}
                table = {"c0": (command, payload, "Visible")}
                for match in (target, dict(label="Visible"), dict.fromkeys(source, True)):
                    step = dict(command_type=command, match=match)
                    self.assertFalse(valid_selector(step, first=False))
                    self.assertEqual(resolve(table, step, {}, follow_up=True), (None, "MISSING_IDENTITY"))
                if target:
                    step = dict(command_type=command, match=dict(source, label="Visible"))
                    self.assertEqual(resolve(table, step, {}, follow_up=True), (None, "MISSING_IDENTITY"))
                    step = dict(command_type=command, match={**source, **dict.fromkeys(target, None)})
                    self.assertFalse(valid_selector(step, first=True))
                step = dict(command_type=command, match=payload)
                self.assertTrue(valid_selector(step, first=False))
                self.assertEqual(resolve(table, step, {}, follow_up=True), ("c0", None))

    def test_battle_item_label_and_target_do_not_identify_an_item(self):
        payload = dict(itemSource="active", itemIndex=0, targetActorId="a")
        table = {"c0": ("use_battle_item", payload, "Potion")}
        for match in (dict(label="Potion"), dict(targetActorId="a")):
            step = dict(command_type="use_battle_item", match=match)
            self.assertFalse(valid_selector(step, first=True))
            self.assertEqual(resolve(table, step, {}, follow_up=False), (None, "MISSING_IDENTITY"))

    def test_public_item_popups_do_not_inherit_inventory_or_skill_compression(self):
        items = [dict(name="Visible", identified=True, description="治疗 5"),
                 dict(name="Unknown", identified=False, description="隐藏效果")]
        world = compact_decision_view(dict(sceneMode="event", activeEvent=dict(eventInventory=items)))
        visible, unknown = wire_view(world, [])["modal"]["activeEvent"]["eventInventory"]
        self.assertEqual(visible["description"], "治疗 5")
        self.assertNotIn("description", unknown)
        for modal_type in ("SelectItemUI", "SelectSkillList"):
            raw = dict(state=dict(battleId="b"), modalSelection=dict(
                modalType=modal_type, options=[dict(optionId="o", description="公开说明")]))
            option = wire_view(compact_decision_view(raw), [])["modal"]["options"][0]
            self.assertEqual("description" in option, modal_type == "SelectItemUI")

    def test_modal_text_survives_without_revealing_inventory_or_inspectable_skills(self):
        raw = dict(sceneMode="modal_popup", activeUiType="PassiveUnlock",
                   passiveUnlock=dict(passiveName="被动", description="每回合恢复 1 点体力"),
                   starterSkills=dict(options=[dict(name="起始技能", description="抽 1 张牌")]),
                   fieldEventSelect=dict(options=[dict(index=0, description="前往商店")]),
                   activeEvent=dict(description="事件背景", optionDetails=[dict(description="支付金币")]),
                   enforce=dict(options=[dict(description="强化效果")]),
                   selectSkill=dict(optionsComplete=True, options=[dict(optionId="o", description="详情")]),
                   inventory=[dict(index=0, identified=False, description="不可见")])
        for choices in (None, []):
            view = wire_view(compact_decision_view(raw), choices)
            modal = view["modal"]
            for panel in ("passiveUnlock", "starterSkills", "fieldEventSelect", "activeEvent", "enforce"):
                self.assertEqual(modal[panel], raw[panel])
            self.assertNotIn("description", modal["selectSkill"]["options"][0])
            self.assertNotIn("description", view["inventory"]["columns"])


def action(command, **payload):
    return dict(commandType=command, enabled=True, payload=payload)


class E2EProtocolTests(unittest.TestCase):
    def setUp(self):
        directory = self.enterContext(tempfile.TemporaryDirectory())
        self.path = Path(directory) / "evidence.jsonl"
        self.client = Mock()
        self.agent = SimpleExternalAgent(self.client, str(self.path), target_save_slot=2, max_steps=3, step_delay_s=0)
        self.gate = self.client.governance
        self.gate.state.value = "AUTONOMOUS"
        self.client.world_snapshot.return_value = dict(sceneMode="battle")
        self.battle = dict(state=dict(inBattle=True, battleId="b", sequence=1, stateHash="h"),
                           actionReadiness=dict(ready=True), availableActions=dict(ready=True, canEndTurn=True))
        self.client.decision_snapshot.return_value = self.battle
        self.client.submit_action.return_value = (200, dict(ok=True, status="SUCCEEDED"))
        self.enterContext(patch("e2e_run_agent.print"))

    def test_hard_stop_first_receipt_owns_command_id(self):
        for status, error in (("FAILED", "PHOENIX_DONT_ACT"), ("REJECTED", "HUMAN_CONTROL"),
                              ("REJECTED", "GOVERNANCE_SAFE_STOP")):
            with self.subTest(error=error):
                self.client.reset_mock()
                self.gate.state.value = "SAFE_STOP"
                self.gate.last_stop_reason = status + ":" + error
                self.client.submit_action.return_value = (409, dict(
                    ok=False, status=status, errorCode=error, commandId="original", commandType="end_turn"))
                summary = self.agent.run()
                self.assertEqual((summary["steps"], summary["stopReason"]), (1, error))
                self.assertEqual(summary["stopCommandId"], "original")
                stop = json.loads(self.path.read_text(encoding="utf8").splitlines()[-1])
                self.assertEqual((stop["commandId"], stop["actionCommandType"]), ("original", "end_turn"))
                self.client.submit_action.assert_called_once()
                self.client.decision_snapshot.assert_called_once()
                self.gate.clear_safe_stop.assert_not_called()

    def test_only_matching_rejected_stale_locks_recover_after_refresh(self):
        self.gate.state.value = "SAFE_STOP"
        fresh = dict(sequence=10, stateHash="new")
        self.client.decision_snapshot.return_value = dict(state=dict(fresh, battleId="b"))
        self.client.world_snapshot.return_value = fresh
        for battle, code in ((True, "STALE_STATE"), (False, "STALE_MODAL_STATE")):
            with self.subTest(code=code):
                self.gate.last_stop_reason = "REJECTED:" + code
                self.agent._check_outcome(dict(status="REJECTED", errorCode=code, ok=False), battle=battle)
                self.gate.clear_safe_stop.assert_called_once_with("reobserved_after_stale_state",
                                                                   ("b" if battle else "") + ":10:new")
                self.gate.clear_safe_stop.reset_mock()
        self.client.decision_snapshot.assert_called_once()
        self.client.world_snapshot.assert_called_once()

    def test_different_or_failed_stop_and_missing_refresh_keep_lock(self):
        self.gate.state.value = "SAFE_STOP"
        result = dict(commandId="blocked", status="REJECTED", errorCode="STALE_STATE", ok=False)
        for status, lock in (("REJECTED", "FAILED:PHOENIX_DONT_ACT"), ("FAILED", "REJECTED:STALE_STATE"),
                             ("REJECTED", "REJECTED:STALE_MODAL_STATE"), ("REJECTED", "REJECTED:STALE_STATE")):
            self.gate.last_stop_reason = lock
            self.client.decision_snapshot.return_value = dict(state={})
            with self.assertRaises(UnresolvedActionStop) as stop:
                self.agent._check_outcome(dict(result, status=status), battle=True)
            self.assertEqual(stop.exception.result["commandId"], "blocked")
        self.client.decision_snapshot.assert_called_once()
        self.gate.clear_safe_stop.assert_not_called()

    def test_world_refresh_cannot_unlock_a_new_stop(self):
        self.gate.state.value = "SAFE_STOP"
        self.gate.last_stop_reason = "REJECTED:STALE_STATE"
        self.client.submit_world_action.return_value = 409, dict(
            status="REJECTED", ok=False, errorCode="STALE_STATE", commandId="stale")

        def refresh():
            self.gate.last_stop_reason = "FAILED:PHOENIX_DONT_ACT"
            return dict(sequence=2, stateHash="new")

        self.client.world_snapshot.side_effect = refresh
        with self.assertRaises(UnresolvedActionStop) as stop:
            self.agent._submit_world(dict(sequence=1, stateHash="old"), "camp_open")
        self.assertEqual(stop.exception.result["commandId"], "stale")
        self.gate.clear_safe_stop.assert_not_called()

    def test_slot_progress_only_after_success(self):
        choose = action("save_slot_select", slotIndex=2)
        world = dict(sceneMode="save_select", availableWorldActions=[
            action("save_slot_select", slotIndex=0), dict(choose, enabled=False)])
        submit = self.agent._submit_world = Mock()
        self.agent._step_world(world)
        submit.assert_not_called()
        world["availableWorldActions"].append(choose)
        submit.side_effect = [(409, dict(ok=False, status="REJECTED")), (200, dict(ok=True, status="SUCCEEDED"))]
        for expected in (False, True):
            self.agent._step_world(world)
            self.assertEqual(self.agent.slot_selected, expected)
        self.agent._step_world(world)
        self.assertEqual(submit.call_args_list, [call(world, "save_slot_select", dict(slotIndex=2))] * 2)

    def test_startup_follows_current_passages_and_selection(self):
        submit = self.agent._submit_world = Mock(return_value=(200, dict(ok=True, status="SUCCEEDED")))

        def check(mode, expected, *others, **fields):
            world = dict(sceneMode=mode, availableWorldActions=[*others, expected], **fields)
            self.agent._step_world(world)
            submit.assert_called_once_with(world, expected["commandType"], expected["payload"])
            submit.reset_mock()

        for area, label, idx in (("bedroom", "Exit Lucy's Bedroom", 4), ("exterior", "Enter Departure Hall", 9),
                                 ("departure_hall", "Depart for Stage 1-1", 3)):
            check("ark", dict(action("field_interact_object", optionIndex=idx), label=label),
                  dict(action("field_interact_object", optionIndex=0), label="Interact"), ark=dict(area=area))
        check("ark", action("overworld_move_direction", direction="W", durationMs=1800),
              action("overworld_move_direction", direction="D"), ark=dict(area="exterior", eastDoorDirection="W"))
        check("ark", action("ark_start_run"), ark=dict(area="departure_hall"))
        check("mode_select", action("mode_select", mode="normal"), action("mode_select", mode="hope"))
        check("pre_run_char_select", action("pre_run_toggle_char", charIndex=2, characterKey="Lucy"),
              action("pre_run_toggle_char", charIndex=1), dict(action("pre_run_start"), enabled=False),
              preRun=dict(characters=[dict(index=1, selected=True), dict(index=2, selected=False)]))
        confirm, pick = action("skin_skill_confirm"), action("skin_skill_select", optionIndex=1)
        check("skin_skill_select", pick, dict(confirm, blockedReason="STARTER_SKILL_NOT_SELECTED"),
              starterSkills=dict(options=[dict(selected=False), dict(selected=False)]))
        check("skin_skill_select", confirm, pick, starterSkills=dict(options=[dict(selected=True)]))
        for mode in ("intro", "title", "keep_playing", "ark", "skin_skill_select", "pre_run_char_select"):
            self.agent._step_world(dict(sceneMode=mode, availableWorldActions=[]))
        submit.assert_not_called()

    def test_acceleration_uses_hand_target_and_respects_disabled_rows(self):
        card = dict(valid=True, feasible=True, supported=True, requiresTarget=True, targetMode="single_hand_card",
                    candidateCardInstanceIds=[7, True, 0, 11], cardInstanceId=7, displayedCost=1)
        self.battle["availableActions"]["cards"] = [dict(card, cardInstanceId=3, displayedCost=0,
                                                         blockedReason="DISABLED"), card]
        self.agent._step_battle()
        self.client.submit_action.assert_called_once_with("play_card", "b", 1, "h",
                                                         payload=dict(cardInstanceId=7, targetCardInstanceId=11))

    def test_fixed_ability_avoids_immune_target(self):
        self.battle["state"]["enemies"] = [dict(id="e1"), dict(id="e2")]
        self.battle["availableActions"]["fixedAbilities"] = [dict(
            actorId="a", valid=True, feasible=True, supported=True, requiresTarget=True,
            targetMode="single_char", validTargetIds=["e1", "e2"], directDamageImmuneTargetIds=["e1"])]
        self.agent._step_battle()
        self.client.submit_action.assert_called_once_with("use_fixed_ability", "b", 1, "h",
                                                         payload=dict(actorId="a", targetActorId="e2"))

    def test_battle_modal_uses_exact_published_option(self):
        options = [dict(optionId="x", optionIndex=3, interactable=True)]
        self.battle.update(actionReadiness=dict(ready=False, modalState="OPEN"),
                           modalSelection=dict(modalSessionId="m", modalRevision=4,
                                               optionsComplete=True, options=options),
                           availableActions=dict(ready=False, modalActions=options))
        self.agent._step_battle()
        self.client.submit_action.assert_called_once_with("select_modal_skill", "b", 1, "h", payload=dict(
            modalSessionId="m", modalRevision=4, modalOptionId="x", modalOptionIndex=3))

    def test_draw_binding_is_independent_of_generic_skill_options(self):
        submit = self.agent._submit_world = Mock()
        draw = dict(drawOperationId="operation", drawCandidateSetId="set", drawCandidateId="id", drawVersion="v")
        generic = dict(modalSessionId="m", modalRevision=1, modalOptionId="g", optionIndex=2)
        world = dict(sceneMode="select_skill", writeProtection=dict(drawWriteBlocked=True),
                     decisionReadiness="UNREADABLE_DECISION", selectSkill=dict(optionsComplete=False, canCancel=True),
                     availableWorldActions=[action("world_cancel_ui"), action("world_select_skill", **generic),
                                            action("world_select_skill", drawCandidateId="partial"),
                                            dict(action("world_select_skill", **draw), enabled=False)])
        self.agent._step_world(world)
        submit.assert_not_called()
        world["availableWorldActions"].append(action("world_select_skill", **draw))
        self.agent._step_world(dict(world, writeProtection=dict(drawWriteBlocked=True, drawRecoveryRequired=True)))
        submit.assert_not_called()
        self.agent._step_world(world)
        submit.assert_called_once_with(world, "world_select_skill", draw)
        submit.reset_mock()
        world.update(writeProtection=None, decisionReadiness="READY", selectSkill=dict(optionsComplete=True),
                     availableWorldActions=[action("world_select_skill", **generic)])
        self.agent._step_world(world)
        submit.assert_called_once_with(world, "world_select_skill", generic)


if __name__ == "__main__":
    unittest.main()
