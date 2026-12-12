import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

from e2e_run_agent import CAMP_CENTER_PROBE_MS, CAMP_FIELD_WAIT_LIMIT, CAMP_WALK_LIMIT, CampNavigationStop, SimpleExternalAgent


def action(command, enabled=True, **payload):
    return {"commandType": command, "enabled": enabled, "payload": payload}


def camp_world(*actions, mode="overworld", x=0, y=0, locked=False):
    return {
        "sceneMode": mode,
        "runMeta": {"stageKey": "Stage_Camp"},
        "overworld": {"stageKey": "Stage_Camp", "worldX": x, "worldY": y, "movementLocked": locked},
        "availableWorldActions": list(actions),
    }


class CampAgentTests(unittest.TestCase):
    def test_event_preview_cannot_trigger_pickup_even_if_old_server_published_it(self):
        world = camp_world(action("event_take_item", itemIndex=0), mode="event")
        event = {"eventInventory": [{"index": 0, "name": "黄金面包"}],
                 "optionDetails": [{"index": 0, "enabled": True}]}
        world["activeEvent"] = event
        self.agent._submit_world = Mock(return_value=(200, {"verification": {"effectObserved": True}}))
        self.agent._step_event(world)
        self.agent._submit_world.assert_called_once_with(world, "event_choose", {"optionIndex": 0})
        event["itemSlotCount"] = 1
        self.agent._step_event(world)
        self.agent._submit_world.assert_called_with(world, "event_take_item", {"itemIndex": 0})
        event["canTakeItem"] = False
        self.agent._step_event(world)
        self.agent._submit_world.assert_called_with(world, "event_choose", {"optionIndex": 0})
        event["canTakeItem"] = True
        self.agent._step_event(world)
        self.agent._submit_world.assert_called_with(world, "event_take_item", {"itemIndex": 0})
        world["availableWorldActions"][0]["enabled"] = False
        self.agent._step_event(world)
        self.agent._submit_world.assert_called_with(world, "event_choose", {"optionIndex": 0})

    def setUp(self):
        self.agent = SimpleExternalAgent(Mock(), "unused.jsonl")
        self.submit = Mock(return_value=(200, {"ok": True}))
        self.agent._submit_world = self.submit

    def test_battle_finishing_ignores_lingering_modal_and_waits_for_outcome(self):
        finishing = {
            "state": {"inBattle": True, "battleId": "boss"},
            "actionReadiness": {"ready": False, "reason": "BATTLE_FINISHING", "modalState": "OPEN"},
            "modalSelection": {"optionsComplete": True, "options": [{"interactable": True}]},
        }
        ended = {"state": {"inBattle": False, "battleEnded": True, "battleId": "boss"}}
        self.agent._timed_decision_snapshot = Mock(side_effect=[(finishing, 1), (ended, 1)])
        with patch("e2e_run_agent.time.sleep"):
            self.agent._step_battle()
        self.assertEqual(self.agent._timed_decision_snapshot.call_count, 2)
        self.agent.client.submit_action.assert_not_called()
        self.agent.client.submit_world_action.assert_not_called()

    def test_resume_refuses_to_start_a_new_run_or_play_the_wrong_party(self):
        with tempfile.TemporaryDirectory() as directory:
            agent = SimpleExternalAgent(Mock(), str(Path(directory) / "resume.jsonl"), max_steps=1,
                                        resume_stage="Stage2_1", resume_party=("Mement", "Joey"))
            agent._step_world = Mock()
            for world in ({"sceneMode": "ark"}, {"sceneMode": "overworld",
                                                "overworld": {"stageKey": "Stage2_1"},
                                                "party": [{"key": "Mement"}]}):
                agent._timed_world_snapshot = Mock(return_value=(world, 0))
                self.assertEqual(agent.run()["stopReason"], "RESUME_TARGET_MISMATCH")
            agent._step_world.assert_not_called()
            self.assertIsNone(agent._resume_mismatch({"sceneMode": "overworld",
                                                     "overworld": {"stageKey": "Stage2_1"},
                                                     "party": [{"key": "Mement"}, {"key": "Joey"}]}))
            self.assertTrue(agent.resume_verified)

    def test_later_camp_uses_published_camp_actions_and_waits_for_departure(self):
        self.agent._log = Mock()
        walk = action("overworld_move_direction", direction="D")
        world = camp_world(action("camp_open"), walk)
        world["runMeta"]["stageKey"] = "Stage2_Camp"
        world["overworld"].update(stageKey="Stage2_Camp", isCamp=True)
        self.agent._step_world(world)
        self.submit.assert_called_once_with(world, "camp_open", {})

        world["availableWorldActions"] = [action("camp_next_stage"), walk]
        self.submit.return_value = (200, {"ok": True, "commandId": "camp-exit"})
        self.agent._step_world(world)
        self.assertIsNotNone(self.agent.camp_transition_deadline)
        self.agent._step_world(world)
        self.assertIsNotNone(self.agent.camp_transition_deadline)
        self.assertEqual(self.submit.call_count, 2)

        self.agent._step_world({
            "sceneMode": "overworld",
            "overworld": {"stageKey": "Stage2_2", "isCamp": False},
            "availableWorldActions": [walk],
        })
        self.assertIsNone(self.agent.camp_transition_deadline)

    def test_guarded_resume_allows_the_native_startup_prompt(self):
        self.agent.resume_stage = "Stage2_Camp"
        world = {"sceneMode": "intro", "availableWorldActions": [action("intro_continue")]}
        self.assertIsNone(self.agent._resume_mismatch(world))
        self.assertFalse(self.agent.resume_verified)
        self.agent._step_world(world)
        self.submit.assert_called_once_with(world, "intro_continue", {})

    def test_explorer_defers_a_keyed_chest_until_it_has_a_key(self):
        chest = {"x": 2, "y": 1, "reachable": True, "walkable": False, "tileType": "ItemEvent",
                 "hasInteractable": True, "requiresKey": True, "distance": 1}
        road = {"x": 1, "y": 2, "reachable": True, "walkable": True, "tileType": "Road", "distance": 1}
        world = {"sceneMode": "overworld", "overworld": {"stageKey": "Stage2_2", "playerX": 1, "playerY": 1,
                                                          "visibleTiles": [chest, road]}}
        self.agent._step_world(world)
        self.submit.assert_called_once_with(world, "overworld_move_tile", {"x": 1, "y": 2})

        world["inventory"] = [{"index": 0, "key": "Item_Key", "stackCount": 1}]
        self.agent._step_world(world)
        self.submit.assert_called_with(world, "overworld_interact_tile", {"x": 2, "y": 1})

    def test_full_map_uses_published_boss_marker(self):
        world = {
            "sceneMode": "overworld",
            "overworld": {"stageKey": "Stage2_1", "fullMapOpen": True,
                          "visibleTiles": [{"x": 13, "y": 6, "isBossTile": True, "reachable": False}]},
            "availableWorldActions": [action("overworld_close_map"), action("overworld_map_fast_travel", x=13, y=6)],
        }
        self.agent._step_world(world)
        self.submit.assert_called_once_with(world, "overworld_map_fast_travel", {"x": 13, "y": 6})

    def test_camp_scans_for_a_relic_display_without_replacing_installed_relics(self):
        walk = action("overworld_move_direction", direction="D", durationMs=350)
        bag = [{"itemType": "relic"}]
        field = camp_world(walk)
        field["inventory"] = bag
        self.agent.camp_departed = True
        self.agent.last_stage_key = "Stage_Camp"
        self.agent._step_world(field)
        self.submit.assert_called_once_with(field, "overworld_move_direction",
                                            {"direction": "D", "durationMs": CAMP_CENTER_PROBE_MS})

        near = camp_world(walk, action("relic_display_open"))
        near["inventory"] = bag
        self.agent._step_world(near)
        self.submit.assert_called_with(near, "relic_display_open", {})
        panel = camp_world(action("relic_install", itemIndex=1, slotIndex=0), action("relic_display_close"),
                           mode="relic_display")
        panel["relicDisplay"] = {"emptySlots": 1}
        self.agent._step_world(panel)
        self.submit.assert_called_with(panel, "relic_install", {"itemIndex": 1, "slotIndex": 0})
        panel["relicDisplay"]["emptySlots"] = 0
        self.agent._step_world(panel)
        self.submit.assert_called_with(panel, "relic_display_close", {})

    def test_uses_public_direction_until_camp_open_is_available(self):
        up = action("overworld_move_direction", direction="W", durationMs=250)
        right = action("overworld_move_direction", direction="D", durationMs=350)
        outside = camp_world(up, right, action("camp_open", enabled=False))
        self.agent._step_world(outside)
        self.submit.assert_called_once_with(outside, "overworld_move_direction", up["payload"])

        # The same position after walking is a reason to try a different heading.
        self.agent._step_world(outside)
        self.submit.assert_called_with(outside, "overworld_move_direction", right["payload"])

        by_fire = camp_world(up, right, action("camp_open"), x=9, y=4)
        self.agent._step_world(by_fire)
        self.submit.assert_called_with(by_fire, "camp_open", {})
        self.agent._step_world(by_fire)
        self.submit.assert_called_with(by_fire, "overworld_move_direction", right["payload"])

    def test_after_leaving_ignores_repeat_fire_and_follows_public_exit_action(self):
        ui = camp_world(action("camp_leave"), mode="camp")
        self.agent._step_world(ui)
        self.submit.assert_called_once_with(ui, "camp_leave", {})

        walk = action("overworld_move_direction", direction="D", durationMs=350)
        tile = action("overworld_move_tile", x=4, y=1)
        closed = camp_world(action("camp_open"), action("overworld_interact_nearby"), walk, tile)
        closed["overworld"].update(playerX=0, playerY=1, visibleTiles=[
            {"x": x, "y": 1, "walkable": True} for x in range(9)
        ])
        self.agent._step_world(closed)
        self.submit.assert_called_with(closed, "overworld_move_direction", walk["payload"])
        exit_range = camp_world(action("camp_next_stage"), walk, x=2)
        self.agent._step_world(exit_range)
        self.submit.assert_called_with(exit_range, "camp_next_stage", {})

    def test_departure_uses_public_entrance_to_walk_away_from_fire(self):
        self.agent.camp_walk_heading = "W"
        self.agent._step_world(camp_world(action("camp_leave"), mode="camp"))
        north = action("overworld_move_direction", direction="W")
        east = action("overworld_move_direction", direction="D")
        field = camp_world(north, east, x=18, y=11)
        field["overworld"].update(playerX=3, playerY=3, visibleTiles=[
            {"x": 1, "y": 3, "tileType": "DemoEvent_Start"},
        ])
        self.agent._step_world(field)
        self.submit.assert_called_with(field, "overworld_move_direction", east["payload"])

    def test_departed_camp_waits_through_locked_frames_then_resumes_on_next_stage(self):
        self.agent._log = Mock()
        ui = camp_world(action("camp_leave"), mode="camp")
        self.agent._step_world(ui)
        for _ in range(CAMP_FIELD_WAIT_LIMIT + 6):
            self.agent._step_world(camp_world(locked=True))
        self.assertEqual(self.submit.call_count, 1)
        next_stage = {
            "sceneMode": "overworld",
            "runMeta": {"stageKey": "Stage2_1"},
            "overworld": {"stageKey": "Stage2_1", "playerX": 1, "playerY": 1},
            "availableWorldActions": [action("overworld_move_direction", direction="D")],
        }
        self.agent._step_world(next_stage)
        self.assertIsNone(self.agent.camp_transition_deadline)
        self.assertFalse(self.agent.camp_departed)
        self.assertTrue(any(item.args[0]["commandType"] == "CAMP_TRANSITION_RESUMED"
                            for item in self.agent._log.call_args_list))

    def test_confirmed_exit_does_not_repeat_during_loading_and_keeps_id_on_timeout(self):
        self.agent._log = Mock()
        self.agent._step_world(camp_world(action("camp_leave"), mode="camp"))
        self.submit.return_value = (200, {"ok": True, "commandId": "camp-exit"})
        eligible = camp_world(action("camp_next_stage"), action("overworld_move_direction", direction="D"))
        self.agent._step_world(eligible)
        self.agent._step_world(eligible)
        self.assertEqual(self.submit.call_count, 2)
        self.agent.camp_transition_deadline = 0.0
        with self.assertRaisesRegex(CampNavigationStop, "before the transition deadline"):
            self.agent._step_world(camp_world(locked=True))
        self.assertEqual(self.agent._log.call_args.args[0]["commandId"], "camp-exit")

    def test_camp_prefers_central_tiles_then_probes_between_tile_centers(self):
        walks = [action("overworld_move_direction", direction=direction, durationMs=350) for direction in "WDSA"]
        tiles = [{"x": x, "y": y, "walkable": True} for x in range(48, 56) for y in (-9, -8)]
        tiles.append({"x": 100, "y": -8, "walkable": False})
        north = action("overworld_move_tile", x=51, y=-8)
        south = action("overworld_move_tile", x=51, y=-9)
        start = camp_world(*walks, action("overworld_move_tile", x=49, y=-8), north, south)
        start["overworld"].update(visibleTiles=tiles, playerX=48, playerY=-8)
        self.agent._step_world(start)
        self.submit.assert_called_once_with(start, "overworld_move_tile", north["payload"])

        central = camp_world(*walks, south, x=8)
        central["overworld"].update(visibleTiles=tiles, playerX=51, playerY=-8)
        self.agent._step_world(central)
        self.submit.assert_called_with(central, "overworld_move_direction", {"direction": "S", "durationMs": CAMP_CENTER_PROBE_MS})
        self.agent._step_world(central)
        self.submit.assert_called_with(central, "overworld_move_direction", {"direction": "D", "durationMs": CAMP_CENTER_PROBE_MS})
        self.agent._step_world(central)
        self.submit.assert_called_with(central, "overworld_move_tile", south["payload"])

        in_range = camp_world(action("camp_open"), *walks, x=9)
        in_range["overworld"].update(visibleTiles=tiles, playerX=51, playerY=-9)
        self.agent._step_world(in_range)
        self.submit.assert_called_with(in_range, "camp_open", {})

    def test_stops_exploring_after_budget_and_while_movement_is_locked(self):
        walk = action("overworld_move_direction", direction="D", durationMs=350)
        self.agent._step_world(camp_world(walk, locked=True))
        self.submit.assert_not_called()
        for step in range(CAMP_WALK_LIMIT):
            self.agent._step_world(camp_world(walk, x=step))
        with self.assertRaisesRegex(CampNavigationStop, "within .* walks"):
            self.agent._step_world(camp_world(walk, x=CAMP_WALK_LIMIT))
        self.assertEqual(self.submit.call_count, CAMP_WALK_LIMIT)

    def test_no_available_actions_stops_with_a_reason(self):
        for _ in range(CAMP_FIELD_WAIT_LIMIT - 1):
            self.agent._step_world(camp_world())
        with self.assertRaisesRegex(CampNavigationStop, "did not offer usable movement"):
            self.agent._step_world(camp_world())
        self.submit.assert_not_called()

    def test_run_reports_camp_navigation_stop(self):
        self.agent._timed_world_snapshot = Mock(return_value=(camp_world(locked=True), 0))
        self.agent.step_delay_s = 0
        with tempfile.TemporaryDirectory() as directory:
            evidence = Path(directory) / "test.jsonl"
            self.agent.evidence_path = str(evidence)
            result = self.agent.run()
            self.assertFalse(result["terminatedNormally"])
            self.assertEqual(result["stopReason"], "CAMP_NAVIGATION_STOPPED")
            self.assertIn("did not offer usable movement", evidence.read_text(encoding="utf-8"))
        self.submit.assert_not_called()

    def test_run_stops_on_the_first_unresolved_write_without_clearing_governance(self):
        responses = (
            (500, "OUTCOME_UNKNOWN", "LOCOMOTION_UNVERIFIED", "OUTCOME_UNKNOWN"),
            (403, "REJECTED", "GOVERNANCE_RECONCILIATION_REQUIRED", "GOVERNANCE_RECONCILIATION_REQUIRED"),
        )
        for http, status, error, reason in responses:
            with self.subTest(error=error), tempfile.TemporaryDirectory() as directory:
                client = Mock()
                response = {"commandId": "walk-2", "commandType": "overworld_move_direction", "ok": False,
                            "status": status, "errorCode": error, "message": "A previous action requires reconciliation"}
                client.submit_world_action.side_effect = [
                    (409, {"status": "REJECTED", "errorCode": "PATH_BLOCKED_BY_COLLISION"}), (http, response),
                ]
                path = Path(directory) / "evidence.jsonl"
                agent = SimpleExternalAgent(client, str(path), step_delay_s=0)
                world = camp_world(action("overworld_move_direction", direction="D", durationMs=350))
                agent._timed_world_snapshot = Mock(return_value=(world, 0))
                summary = agent.run()
                self.assertEqual(summary["stopReason"], reason)
                self.assertEqual(summary["steps"], 2)
                self.assertEqual(client.submit_world_action.call_count, 2)
                self.assertEqual(client.governance.mock_calls, [])
                stop = json.loads(path.read_text(encoding="utf-8").splitlines()[-1])
                self.assertEqual(stop["commandType"], "UNRESOLVED_ACTION_STOP")
                self.assertEqual(stop["commandId"], "walk-2")
                self.assertEqual(stop["errorCode"], error)

    def test_enhancement_popup_uses_verified_close_instead_of_generic_click(self):
        world = camp_world(action("ui_click_button", optionIndex=0), action("world_cancel_ui"), mode="modal_popup")
        world.update(activeUiType="UI_EnforceComplete", fallbackButtons=[{"index": 0}])
        self.agent._step_world(world)
        self.submit.assert_called_once_with(world, "world_cancel_ui", {})

    def test_uses_published_door_and_next_stage_actions_before_walking(self):
        approach = action("overworld_move_tile", x=14, y=9)
        door = action("overworld_open_boss_door")
        onward = action("overworld_next_stage")
        world = {
            "sceneMode": "overworld",
            "runMeta": {"stageKey": "Stage2_2", "bossClear": True},
            "overworld": {"stageKey": "Stage2_2", "playerX": 14, "playerY": 9,
                          "visibleTiles": [{"x": 14, "y": 9, "isBossTile": True}]},
            "availableWorldActions": [approach, door],
        }
        self.agent._step_world(world)
        self.submit.assert_called_once_with(world, "overworld_open_boss_door", {})
        world["availableWorldActions"] = [approach, onward]
        self.agent._step_world(world)
        self.submit.assert_called_with(world, "overworld_next_stage", {})

    def test_leaves_a_visited_store_and_moves_toward_a_new_encounter(self):
        shop = {"x": 5, "y": 9, "tileType": "Store", "reachable": True, "walkable": True,
                "hasInteractable": True, "distance": 1}
        patrol = {"x": 6, "y": 9, "tileType": "Monster", "reachable": True, "walkable": True,
                  "distance": 2}
        field = {"sceneMode": "overworld", "overworld": {"stageKey": "Stage2_2", "visibleTiles": [shop, patrol]}}
        store = {"sceneMode": "store", "overworld": {"stageKey": "Stage2_2"}, "storeDetail": {
            "subMode": "buy", "gold": 30, "items": [{"index": 0, "price": 50}],
        }}
        self.submit.side_effect = [(200, {"ok": True, "worldSnapshot": store}), (200, {"ok": True}),
                                   (200, {"ok": True})]
        self.agent._step_world(field)
        self.submit.assert_called_with(field, "overworld_interact_tile", {"x": 5, "y": 9})
        self.agent._step_world(store)
        self.submit.assert_called_with(store, "store_close", {})
        self.agent._step_world(field)
        self.submit.assert_called_with(field, "overworld_move_tile", {"x": 6, "y": 9})

    def test_recruit_uses_the_published_option_payload(self):
        disabled = action("camp_recruit_select", enabled=False, characterKey="disabled", optionIndex=5)
        enabled = action("camp_recruit_select", characterKey="candidate", optionIndex=3)
        ui = camp_world(disabled, enabled, mode="camp_recruit")
        self.agent._step_world(ui)
        self.submit.assert_called_once_with(ui, "camp_recruit_select", enabled["payload"])


if __name__ == "__main__":
    unittest.main()
