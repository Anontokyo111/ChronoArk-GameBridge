"""Offline parity between the production C# receipt producers and both Python classifiers."""

from collections import defaultdict
from copy import deepcopy
from dataclasses import replace
from pathlib import Path
import re
import unittest
from unittest.mock import Mock

from bridge_client import GameBridgeClient
from bridge_control import settlement
from bridge_control.outcomes import ResultClassification as Kind
from bridge_control.requests import normalize_payload_hash
from bridge_control.results import classify_command_result, classify_recorded_command_result, is_later_outside_snapshot
from governance import GovernanceGate
from test_settlement_fuzz import cases, context, mutate, receipt


# Command bindings for the shared native helpers. The phases, success status and
# modal arguments are read from production calls, not from the Python allowlist.
WORLD = """
endgame_necklace_open NECKLACE_ALTAR_READY
endgame_necklace_submit NECKLACE_PORTAL_ACTIVATED
endgame_master_portal_enter MASTER_PORTAL_DIALOGUE_READY UNKNOWN_SPACE_ENTERED CAMP_FACILITY_REACHED LOCOMOTION_CAMP_EXIT_ADVANCED
endgame_ending_choose ENDING_CHOICE_ADVANCED ENDING_CHOICE_CREDITS_READY ENDING_CHOICE_RUN_RESULT
gift_item_confirm GIFT_ITEMS_CLAIMED
dialogue_advance DIALOGUE_PROGRESSED
dialogue_skip DIALOGUE_SKIP_VERIFIED
dialogue_stop_skip DIALOGUE_STOP_SKIP_VERIFIED
dialogue_choose DIALOGUE_CHOICE_VERIFIED
result_continue RESULT_CONTINUED
intro_continue INTRO_ANIMATION_ADVANCED INTRO_TITLE_READY
title_open_saves TITLE_SAVE_SELECT_OPENED
title_start_game TITLE_LOADING_STARTED TITLE_CONTINUE_OPENED TITLE_SAVE_SELECT_OPENED
keep_playing_continue TEMP_SAVE_RESUMED
keep_playing_cancel KEEP_PLAYING_CLOSED
save_slot_select SAVE_SLOT_LOADED
ui_click_button POPUP_BUTTON_TRANSITION
ark_start_run ARK_STAGE_1_1_CONFIRMED ARK_RUN_TRANSITIONED
field_interact_object HUB_OBJECT_INTERACTED ARK_STAGE_1_1_ENTERED ARK_BEDROOM_EXIT_SETTLED ARK_DEPARTURE_HALL_ENTERED
mode_select MODE_SELECTED
pre_run_toggle_char PRE_RUN_CHAR_TOGGLED
pre_run_random_select PRE_RUN_PARTY_CHANGED
pre_run_set_difficulty PRE_RUN_DIFFICULTY_CHANGED ALREADY_SATISFIED
pre_run_toggle_difficulty PRE_RUN_DIFFICULTY_CHANGED
pre_run_toggle_mode PRE_RUN_MODE_SELECTOR_OPENED
pre_run_start STARTER_SKILL_SELECTION_OPENED STARTING_PARTY_READY
skin_skill_confirm STARTER_SKILL_CONFIRMED
skin_skill_select STARTER_SKILL_SELECTED
overworld_move_direction LOCOMOTION_MOVED LOCOMOTION_COMPLETED ARK_DEPARTURE_HALL_ENTERED TEMP_SAVE_RESUMED KING_INTRO_OPENED KING_BATTLE_ENTERED MASTER_MAP_ENTRANCE_ENTERED PROGRAM_MASTER_BATTLE_STARTED PROGRAM_MASTER_STORY_STARTED RED_WILDERNESS_ENTERED RED_WILDERNESS_DIALOGUE_READY LOCOMOTION_CAMP_EXIT_ADVANCED LOCOMOTION_BOSS_EXIT_AVAILABLE
overworld_move_tile CAMP_FACILITY_REACHED LOCOMOTION_BOSS_EXIT_ADVANCED LOCOMOTION_TILE_REACHED LOCOMOTION_ENCOUNTER_TRIGGERED LOCOMOTION_MODAL_OPENED LOCOMOTION_CAMP_EXIT_ADVANCED LOCOMOTION_BOSS_EXIT_AVAILABLE
overworld_teleport_tile TELEPORT_TILE_ARRIVED TELEPORT_TILE_BATTLE_STARTED TELEPORT_TILE_INTERACTION_OPENED
overworld_open_map MAP_TOGGLED
overworld_close_map MAP_TOGGLED
overworld_map_fast_travel MAP_FAST_TRAVEL_ARRIVED MAP_FAST_TRAVEL_BATTLE_STARTED MAP_FAST_TRAVEL_INTERACTION_OPENED
overworld_interact_nearby MASTER_MAP_ENTRANCE_ENTERED UNKNOWN_SPACE_STORE_READY SANCTUARY_CHEST_REWARD_READY KING_INTRO_OPENED KING_BATTLE_ENTERED FIELD_EVENT_DIALOGUE_OPENED FIELD_EVENT_SELECTION_OPENED MAP_EVENT_REWARD_READY STORE_BUY_OPENED LOCOMOTION_FIELD_EVENT_CHOOSER_OPENED LOCOMOTION_ITEM_EVENT_CHOOSER_OPENED
overworld_interact_tile KING_ROOM_ENTERED KING_INTRO_OPENED KING_BATTLE_ENTERED SANCTUARY_CHEST_REWARD_READY CRIMSON_CAMP_ITEMS_OPENED TILE_BATTLE_STARTED CAMP_OPENED TILE_EVENT_OPENED TILE_EVENT_APPLIED LOCOMOTION_BOSS_BATTLE_ENTERED LOCOMOTION_BOSS_DIALOGUE_OPENED LOCOMOTION_FIELD_EVENT_CHOOSER_OPENED LOCOMOTION_ITEM_EVENT_CHOOSER_OPENED MAP_EVENT_REWARD_READY STORE_BUY_OPENED
overworld_next_stage FIELD_NEXT_STAGE_READY
overworld_open_boss_door CLEARED_BOSS_DOOR_OPENED FIELD_NEXT_STAGE_READY
use_inventory_item GIFT_WINDOW_OPENED IDENTIFICATION_WINDOW_OPENED INVENTORY_REWARD_OPENED INVENTORY_ITEM_CHOOSER_OPENED INVENTORY_SKILL_CHOOSER_OPENED INVENTORY_ENFORCEMENT_OPENED INVENTORY_EQUIPMENT_TARGET_OPENED INVENTORY_TARGETED_REVIVAL_APPLIED INVENTORY_TARGETED_ITEM_APPLIED INVENTORY_ITEM_CONSUMED MAPPING_SCROLL_USED MAPPING_SCROLL_REVEALED_TILES TELEPORT_SCROLL_USED TELEPORT_SCROLL_RELOCATED
identify_item_select ITEM_IDENTIFIED
camp_item_select CAMP_ITEM_CONSUMED
midas_scroll_select MIDAS_GOLD_REWARD_READY
equip_inventory_item EQUIP_CONSERVATION_FASTPATH EQUIP_ASYNC_CONFIRMED
equip_reconcile_verify EQUIP_RECONCILE_VERIFIED
discard_inventory_item INVENTORY_ITEM_DISCARDED
open_char_stat CHAR_STAT_OPENED
char_stat_select_char CHAR_STAT_SELECTED
char_stat_set_fixed_skill CHAR_FIXED_SKILL_CHANGED
char_stat_forget_skill CHAR_SKILL_FORGOTTEN
char_stat_level_up UPGRADE_MODAL_ATTRIBUTED UPGRADE_PASSIVE_UNLOCK_ATTRIBUTED
char_stat_upgrade_mp PARTY_MP_NATIVE_STATE
char_stat_upgrade_draw DRAW_NATIVE_STATE
char_stat_close CHAR_STAT_CLOSED WORLD_SETTLED_HANDOFF
close_char_stat CHAR_STAT_CLOSED WORLD_SETTLED_HANDOFF
reward_claim_all REWARD_CLAIM_VERIFIED REWARD_PARTIAL_INVENTORY_FULL ANVIL_RELIC_DELIVERED
reward_claim_item REWARD_ITEM_CLAIMED ANVIL_RELIC_DELIVERED
reward_close REWARD_CLOSED REWARD_ABANDONED REWARD_CONFIRM_OPENED
store_open_buy STORE_BUY_OPENED
store_show_identify STORE_TAB_CHANGED
store_show_shelf STORE_TAB_CHANGED
store_buy_item STORE_BUY_DELIVERY
store_close STORE_BUY_CLOSED STORE_CLOSED
relic_display_open RELIC_DISPLAY_OPENED
relic_install RELIC_INSTALLED
relic_remove RELIC_REMOVED
relic_display_close RELIC_DISPLAY_CLOSED
camp_open CAMP_OPENED
camp_next_stage CAMP_NEXT_STAGE_ENTERED CAMP_EXIT_DIALOGUE_READY
camp_use_item CAMP_ITEM_PANEL_OPENED
camp_heal CAMP_ITEM_PANEL_OPENED
camp_recruit CAMP_RECRUIT_OPENED
camp_enforce CAMP_ENFORCE_OPENED
camp_anvil CAMP_ANVIL_OPENED
camp_anvil_stage ANVIL_MATERIAL_STAGED
camp_anvil_combine ANVIL_COMBINATION_RESULT_OPENED
camp_blood_mist CAMP_BLOOD_MIST_OPENED
bloody_mist_apply BLOODY_MIST_LEVEL_APPLIED
bloody_mist_continue BLOODY_MIST_COMPLETION_CLOSED
camp_red_wilderness_open RED_WILDERNESS_PASSAGE_OPENED
camp_vending_open CAMP_VENDING_OPENED
camp_leave CAMP_LEFT
camp_recruit_select CAMP_RECRUIT_SELECTED
field_event_choose FIELD_EVENT_SELECTION_OPENED STALE_FIELD_EVENT_CHOOSER_CLOSED
field_event_reroll FIELD_EVENT_REROLLED
event_choose EVENT_DIALOGUE_OPENED EVENT_OPTION_APPLIED OVEN_REWARD_READY KEY_VENDING_REWARD_READY EVENT_CONVERSION_REWARD_READY EVENT_REFINEMENT_CHOICE_READY
event_stage_item EVENT_ITEM_STAGED
event_take_item EVENT_ITEM_TAKEN
event_close EVENT_CLOSED
select_button_click SELECT_BUTTON_TRANSITION
world_select_skill UPGRADE_MODAL_ATTRIBUTED UPGRADE_SKILL_KEY_ADDED DRAW_NATIVE_STATE BOOK_SKILL_LEARNED KNOWLEDGE_SACRIFICED BLOODY_MIST_OPTION_APPLIED NATIVE_UPGRADE_SKILL_LEARNED LUCY_SKILL_LEARNED SKILL_PREVIEW_CLOSED GRAVEYARD_CURSE_AND_REWARD PARTY_SKILL_LEARNED SKILL_REPLACEMENT_CHOICE_OPENED LUCY_SKILL_REPLACED PARTY_SKILL_REPLACED FIXED_SKILL_SET PARTY_SKILL_FORGOTTEN PARTY_SKILL_LOCKED SKILL_ENFORCEMENT_CHOICE_OPENED HOPE_STATUE_SKILL_CHOICE_APPLIED SMALL_CHEST_REWARD_READY SKILL_ENFORCEMENT_APPLIED UI_CANCELLED BOOK_RETURNED
world_select_item CRAFTING_ITEM_CHOICE_APPLIED DLC_TICKET_ITEM_CHOSEN ANVIL_RESULT_CHOSEN ITEM_CHOICE_REWARD_OPENED
world_select_enforce SKILL_ENFORCEMENT_TARGETS_OPENED
world_cancel_ui UI_CANCELLED PASSIVE_UNLOCK_DISMISSED REWARD_CONFIRM_DISMISSED BOOK_RETURNED NECKLACE_WINDOW_CLOSED BLOODY_MIST_OFFER_CLOSED IDENTIFICATION_CANCELLED
"""
BATTLE = """
play_card PLAY_CARD_REMOVED PLAY_CARD_VICTORY_REWARD_READY BOUND_SKILL_USED
use_fixed_ability FIXED_ABILITY_USED
end_turn TURN_ADVANCED TURN_END_ENTERED_ENEMY_TURN END_TURN_VICTORY_REWARD_READY END_TURN_MODAL_CHOICE_READY
wait_turn WAIT_TURN_USED WAIT_TURN_MODAL_CHOICE_READY
exchange_card EXCHANGE_CARD_VERIFIED EXCHANGE_CARD_ORACLE_CHOICE EXCHANGE_CARD_CRIMSON_CHOICE
select_modal_skill MODAL_CHOICE_VERIFIED MODAL_CHOICE_ADVANCED_NATIVE_WINDOW
use_battle_item BATTLE_CONSUMABLE_USED BATTLE_POTION_USED BATTLE_ACTIVE_ITEM_USED
"""
OK = "SUCCEEDED"
CHOICE = "SUCCEEDED_AWAITING_MODAL_CHOICE"
PASSIVE = "UPGRADE_PASSIVE_UNLOCK_ATTRIBUTED"
PENDING = "UPGRADE_PASSIVE_UNLOCK_PENDING"
DISMISSED = "PASSIVE_UNLOCK_DISMISSED"
SUMMARY = ("char_stat->modal_popup (char=0_lv=1->2_soul=2->0_maxHp=21->22_expectedChoices=1)"
           " | enqueueMs=5; triggerMs=395; frameCount=2; captureCount=2; totalMs=642")


def rows(table):
    return {command: kinds for command, *kinds in map(str.split, table.strip().splitlines())}


def literals(expr):
    return re.findall(r'"([A-Z0-9_]+)"', expr)


def native_calls(source):
    """Split only the receipt helper calls, respecting nested arguments, lambdas and strings."""
    names = (r"CustomSettleDecision\.Succeeded|EndgameFrameBinding\.Verified|WorldTriggerResult\.Verified|"
             r"VerifyTransition|VerifyStartup|VerifyNativeChoice|InventoryChoicePending|ClaimSingleItem|ExecuteTravelWithSettlement")
    for call in re.finditer(r"\b(" + names + r")\s*\(", source):
        start = call.end()
        args = []
        depth = 1
        for token in re.finditer(r'"(?:\\.|[^"\\])*"|//[^\n]*|[(){},]', source[start:]):
            value = token[0]
            if value in "({":
                depth += 1
            elif value in ")}":
                depth -= 1
            if depth == 0 or (depth == 1 and value == ","):
                args.append(source[start:call.end() + token.start()].strip())
                start = call.end() + token.end()
            if depth == 0:
                break
        if args[0].startswith(("WorldSnapshotDto ", "string ")):
            continue  # helper declaration
        yield call[1], args


def world_producers(sources):
    """Extract evidence, phase, status, modal and risk from the native success paths."""
    emitted = defaultdict(set)
    for name, src in sources.items():
        for helper, args in native_calls(src):
            status, modal, risk = OK, None, None
            if helper == "CustomSettleDecision.Succeeded":
                if name in ("WorldReceipts", "InventoryUseActions") and args[-1] == "evidence":
                    continue  # VerifyTransition and InventoryChoicePending are expanded at call sites.
                status = {"CommandStatus.Succeeded": OK, "CommandStatus.SucceededAwaitingModalChoice": CHOICE}[args[0]]
                evidence, phase = args[-1], args[1]
                modal = args[4] if len(args) == 6 else None
                if phase == "pending.phase":
                    phase = re.search(r'pending\.phase = ("[A-Z_]+");', src)[1]
                if phase == "evidence.stage":
                    phase = re.search(r'evidence\.stage = ("[A-Z_]+");\s*evidence\.verificationStatus = "LEARNING_CONFIRMED"', src)[1]
                if evidence == phase == "evidence":
                    evidence = phase = re.findall(r'string evidence = ([^;]+);', src)[-1]
                if evidence == phase == "kind":
                    evidence = phase = re.search(r'string kind = [^?]+(\?[^;]+);', src)[1]
            elif helper == "WorldTriggerResult.Verified":
                proof = args[-1]
                if proof.startswith("DrawVerification"):
                    phase = re.search(r'op\.stage = ("SELECTION_PENDING");', src)[1]
                    evidence = re.search(r'evidenceType = ("[A-Z_]+"), lifecyclePhase = evidence\.stage', src)[1]
                    status = CHOICE
                else:
                    if proof == "verification":
                        proof = re.search(r'var verification = new CommandVerificationDto\s*{([^}]*partyMp[^}]*)}', src)[1]
                    evidence = re.search(r'evidenceType = ("[A-Z0-9_]+")', proof)[1]
                    phase = re.search(r'lifecyclePhase = ("[A-Z0-9_]+")', proof)[1]
            elif helper == "EndgameFrameBinding.Verified":
                evidence = phase = args[0]
                if len(args) == 3:
                    modal, status = args[2], CHOICE
            elif helper == "InventoryChoicePending":
                phase, modal, evidence = args[:3]
                status = CHOICE
            else:
                evidence = args[{"ClaimSingleItem": 4, "ExecuteTravelWithSettlement": 5}.get(helper, 2)]
                if evidence == "evidence":
                    if name in ("MapTravel", "EventActions", "StartupActions") or helper == "VerifyTransition" and name == "WorldNativeChoiceSettlement":
                        continue  # forwarding helpers
                    assignments = re.findall(r'\bevidence = ([^;]+);', src)
                    evidence = assignments[0] if name == "ArkDeparture" else " ".join(assignments)
                phase = evidence
                if helper == "VerifyTransition" and args[4].startswith('"'):
                    risk = args[4].strip('"')
            if modal == "typeof(PassiveUnlock).Name":
                modal = '"PassiveUnlock"'
            if modal and "?" in modal:
                # MasterMap may enter a cutscene or a dialogue.
                emitted[literals(evidence)[0]].add((literals(phase)[0], OK, None, risk))
                modal = re.search(r'\? ("[^"]+")', modal)[1]
            modal = None if modal in (None, "null", "latest.activeUiType") else modal.strip('"')
            if not literals(evidence) or not literals(phase):
                raise AssertionError((name, helper, evidence, phase))
            for kind in literals(evidence):
                emitted[kind].add((kind if evidence == phase else literals(phase)[0], status, modal, risk))
    legacy = sources["WorldActionExecutor"]
    evidence, phase = re.search(r'evidenceType = "(\w+)",\s*lifecyclePhase = "(\w+)"', legacy).groups()
    emitted[evidence].add((phase, OK, None, None))
    return emitted


def example(kind, command=None):
    return next(b for b in cases() if b["verification"]["evidenceType"] == kind
                and (command is None or b["commandType"] == command))


def facts(v, risk, *values):
    v.update(riskTier=risk, provenFacts=list(values),
             retryPolicy="REOBSERVE_AND_DECIDE" if risk == "REVERSIBLE" else "DO_NOT_RETRY_SAME_INTENT")


def world_example(command, kind, phase, status, modal, risk):
    body = receipt(command, kind, phase)
    body.update(protocolVersion=1, status=status, modalType=modal)
    v, world = body["verification"], body["worldSnapshot"]
    payload = {}
    if risk:
        facts(v, risk, kind)
    if kind == PASSIVE:
        v.update(riskTier="IRREVERSIBLE", retryPolicy="DO_NOT_RETRY_SAME_INTENT", diffSummary=SUMMARY)
        world.update(sceneMode="modal_popup", activeUiType="PassiveUnlock",
                     safety=dict(upgradePendingPhase=PENDING))
    elif kind == "UPGRADE_MODAL_ATTRIBUTED":
        world.update(sceneMode="select_skill", activeUiType="SelectSkillList")
    elif kind == DISMISSED:
        facts(v, "REVERSIBLE", "ui_closed:PassiveUnlock")
        world.update(sceneMode="select_skill", activeUiType="SelectSkillList")
    elif kind == "CHAR_STAT_CLOSED":
        facts(v, "REVERSIBLE", "ui_closed:CharStatV4")
        world.update(sceneMode="overworld")
    elif kind == "WORLD_SETTLED_HANDOFF":
        facts(v, "REVERSIBLE", "source_closed", "destination_stable", "protected_ledgers_unchanged")
        v.update(openQuestions=[], handoff=dict(sourceToken="s2-test/charstat/2/3",
                 destinationKind="scene", destinationToken="s2-test/scene/5", stableFrames=2,
                 saveBindingMatched=True, conservationComplete=True, unexpectedDeltaCount=0))
    elif kind == "ANVIL_RELIC_DELIVERED":
        facts(v, "IRREVERSIBLE", "exact_selected_relic_delivered", "reward_slot_cleared")
    elif kind == "CAMP_ITEM_CONSUMED":
        facts(v, "IRREVERSIBLE", "camp_item_consumed:1", "camp_sweet_potato_roasted", "camp_upgrade_reward_opened")
        world.update(sceneMode="reward", rewardDetail=dict(itemCount=1, items=[dict(key="SweetPotato_0", stackCount=1)]))
    elif kind == "REWARD_ITEM_CLAIMED":
        facts(v, "IRREVERSIBLE", kind, "source_slot_emptied:0", "special_rewards_delivered:1")
    elif kind == "EVENT_ITEM_TAKEN":
        facts(v, "IRREVERSIBLE", kind, "source_slot_emptied:0", "delivered:unidentifiedx1")
    elif kind == "ARK_STAGE_1_1_ENTERED":
        facts(v, "IRREVERSIBLE", "stage_1_1_entered", "confirmed_party_and_starter_skill_retained")
    elif kind in ("ARK_BEDROOM_EXIT_SETTLED", "ARK_DEPARTURE_HALL_ENTERED") and command == "field_interact_object":
        facts(v, "REVERSIBLE", "source_area_closed", "destination_area_stable", "protected_ledgers_unchanged")
    elif command == "pre_run_set_difficulty":
        payload = {"difficulty": "expert"}
        world.update(sceneMode="pre_run_char_select", preRun=dict(difficulty=dict(current="expert")))
    elif command in ("overworld_teleport_tile", "overworld_map_fast_travel"):
        scene = "battle" if kind.endswith("BATTLE_STARTED") else "dialogue" if kind.endswith("OPENED") else "overworld"
        facts(v, "REVERSIBLE", kind, "native_travel_executed", "scene:" + scene)
        world.update(sceneMode=scene, decisionReadiness="READY", availableWorldActions=[
            dict(commandType="dialogue_advance", enabled=True)])
    elif kind in ("PARTY_MP_NATIVE_STATE", "GIFT_ITEMS_CLAIMED", "DRAW_NATIVE_STATE", "REWARD_PARTIAL_INVENTORY_FULL"):
        native = example(kind, command)
        native.update(status=status, modalType=modal)
        native["verification"]["lifecyclePhase"] = phase
        return native, context(native)
    elif kind in settlement._ENDGAME_WORLD_KINDS:
        if command == "endgame_master_portal_enter" and kind.startswith(("CAMP_", "LOCOMOTION_")):
            payload = {"x": 1, "y": 2, "optionLabel": "Main Story Portal"}
        stage = ("MasterMap3" if kind.startswith("PROGRAM_MASTER") else
                 "MasterMap" if kind in ("MASTER_MAP_ENTRANCE_ENTERED", "UNKNOWN_SPACE_ENTERED")
                 or kind == "LOCOMOTION_CAMP_EXIT_ADVANCED" and not modal else "Stage3_Camp")
        world.update(sceneMode="overworld", runMeta=dict(stageKey=stage), overworld=dict(stageKey=stage, mapReady=True))
        if modal or kind == "ENDING_CHOICE_ADVANCED":
            world.update(sceneMode="dialogue", dialogue=dict(isChoice=False))
        elif kind == "PROGRAM_MASTER_BATTLE_STARTED":
            world.update(sceneMode="battle")
        elif kind in ("MASTER_MAP_ENTRANCE_ENTERED", "PROGRAM_MASTER_STORY_STARTED"):
            world.update(sceneMode="master_cutscene")
        elif kind == "ENDING_CHOICE_CREDITS_READY":
            world.update(sceneMode="ending_credits", endingCredits=dict(endingType="Normal"))
        elif kind == "ENDING_CHOICE_RUN_RESULT":
            world.update(sceneMode="run_result", runResult=dict(outcome="victory", endingType="TrueEnd"))
    # world_select_skill also carries ordinary choices with no Draw binding.
    pending = replace(context(receipt("world", kind)), command_type=command, payload_hash=normalize_payload_hash(payload))
    return body, pending


def passive():
    return world_example("char_stat_level_up", PASSIVE, PENDING, CHOICE, "PassiveUnlock", None)


class ContractTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.sources = {path.stem: path.read_text(encoding="utf-8-sig")
                       for path in (Path(__file__).resolve().parent / "src").rglob("*.cs")}
        cls.emitted = world_producers(cls.sources)

    def pair(self, body, pending, expected=Kind.TERMINAL_OK):
        current = classify_command_result(
            body, pending.command_id, 200, expected_command_type=pending.command_type,
            expected_fingerprint=pending.request_fingerprint, expected_session_id=pending.session_id,
            expected_battle_id=pending.expected_battle_id, expected_modal=pending.modal_session_id,
            submitted_state_version=pending.submitted_state_version, expected_payload_hash=pending.payload_hash,
            expected_draw_binding=pending.draw_binding, expected_draw_purchase_id=pending.draw_purchase_id)
        history = classify_recorded_command_result(body, 200, pending)
        self.assertEqual((current.kind, history.kind), (expected, expected), (current, history))
        return current

    def reject_mutations(self, body, pending, mutations):
        for path, value in [("requestFingerprint", "foreign"), ("verification.beforeStateHash", "bad"),
                            ("verification.lifecyclePhase", "UNRELATED"), ("verification.effectObserved", False),
                            ("verification.giftClaim", {}), *mutations]:
            with self.subTest(path=path, value=value):
                self.pair(mutate(body, path.split("."), value), pending, Kind.UNKNOWN)

    def test_world_success_requires_bound_evidence_before_releasing_pending(self):
        for command, kind in (
            ("world_cancel_ui", "UI_CANCELLED"),
            ("world_cancel_ui", DISMISSED),
            ("camp_anvil_combine", "ANVIL_COMBINATION_RESULT_OPENED"),
            ("relic_install", "RELIC_INSTALLED"),
            ("world_select_skill", "PARTY_SKILL_LEARNED"),
            ("overworld_open_boss_door", "CLEARED_BOSS_DOOR_OPENED"),
            ("keep_playing_continue", "TEMP_SAVE_RESUMED"),
            ("camp_leave", "CAMP_LEFT"),
            ("overworld_move_direction", "TEMP_SAVE_RESUMED"),
        ):
            with self.subTest(command=command, evidence=kind):
                client = GameBridgeClient("http://127.0.0.1:1")
                client._request_json = Mock(side_effect=AssertionError("unexpected HTTP request"))
                gate = client.governance
                lease = gate.evaluate_action(command, {}, command_id="cmd", expected_session_id="s2-test",
                                             expected_sequence=10, expected_state_hash="before", acquire_lease=True)
                self.assertTrue(lease.allowed, lease)
                if command == "world_cancel_ui":
                    body, _ = world_example(command, kind, kind, OK, None, "REVERSIBLE")
                else:
                    body = receipt(command, kind, kind)
                body["requestFingerprint"] = gate.active_command.request_fingerprint
                bare = {k: body[k] for k in ("commandId", "commandType", "requestFingerprint", "status", "ok")}
                forged = mutate(body, ("verification", "beforeStateHash"), "foreign")
                bad = forged if command == "overworld_move_direction" else bare
                gate.complete_command("cmd", command, None, 200, bad, lease.lease_token)
                self.assertIn("cmd", gate.pending_unknown_command_ids)
                pending = gate.get_pending_unknown("cmd")
                self.pair(body, pending)
                self.reject_mutations(body, pending, [
                    ("verification", None), ("worldSnapshot", None), ("verification.executed", False),
                    ("verification.accepted", False), ("verification.afterStateHash", "foreign"),
                    ("verification.evidenceType", "UNRELATED"), ("verification.beforeSequence", None),
                ])
                client.world_snapshot_checked = Mock(return_value=(200, dict(body["worldSnapshot"], sequence=14)))
                for broken in (bare, forged, dict(body, verification=None), dict(body, worldSnapshot=None)):
                    self.pair(broken, pending, Kind.UNKNOWN)
                    client.get_result = Mock(return_value=(200, broken))
                    self.assertFalse(client.reconcile_world_pending("cmd")[0])
                    self.assertEqual(gate.get_pending_unknown("cmd"), pending)
                client.get_result = Mock(return_value=(200, body))
                self.assertTrue(client.reconcile_world_pending("cmd")[0])
                self.assertFalse(gate.pending_unknown_command_ids)
                client._request_json.assert_not_called()

    def test_production_world_routes_and_success_calls(self):
        routes = rows(WORLD)
        def resolve(name):
            if name.startswith('"'):
                return name.strip('"')
            file, _, key = name.rpartition(".")
            src = self.sources[file or "CharStatSkillActions"]
            return re.search(r'const string ' + key + r' = "(\w+)"', src)[1]

        keys = re.findall(r'{\s*([.\w"]+),\s*new WorldRoute\(', self.sources["WorldCommandRouting"])
        self.assertEqual(set(map(resolve, keys)), set(routes))
        self.assertEqual(set(self.emitted), {k for kinds in routes.values() for k in kinds}
                         | set(settlement._SCRIPTED_VICTORY_EVIDENCE))
        self.assertRegex(self.sources["WorldReceipts"], r'Succeeded\(CommandStatus\.Succeeded, evidence,[^;]+null, evidence\)')
        self.assertRegex(self.sources["WorldReceipts"], r'draw\.stage == "SELECTION_PENDING"\s*\? CommandStatus\.SucceededAwaitingModalChoice')
        self.assertRegex(self.sources["EndgameSanctuaryActions"], r'Settle\.Succeeded\(modal == null \? CommandStatus\.Succeeded : CommandStatus\.SucceededAwaitingModalChoice,\s*evidence,.*evidenceType: evidence\)')
        for command, kinds in routes.items():
            for kind in kinds:
                for phase, status, modal, risk in self.emitted[kind]:
                    if kind == "DRAW_NATIVE_STATE" and (phase == "COMPLETED") != (command == "world_select_skill"):
                        continue
                    if kind == "ARK_DEPARTURE_HALL_ENTERED" and (risk == "IRREVERSIBLE") != (command == "overworld_move_direction"):
                        continue
                    if kind in ("STORE_BUY_OPENED", "CAMP_OPENED") and bool(modal) != command.startswith("overworld_"):
                        continue
                    if kind == "FIELD_EVENT_SELECTION_OPENED" and bool(modal) == (command == "field_event_choose"):
                        continue
                    with self.subTest(command=command, evidence=kind, phase=phase, status=status, modal=modal):
                        body, pending = world_example(command, kind, phase, status, modal, risk)
                        expected = Kind.DRAW_SELECTION_PENDING if phase == "SELECTION_PENDING" else Kind.TERMINAL_OK
                        self.pair(body, pending, expected)

    def test_production_battle_witnesses_and_handoffs(self):
        routes = rows(BATTLE)
        dispatch = re.findall(r'case "(\w+)": return BattleCommand\.', self.sources["CommandDispatch"])
        self.assertEqual(set(dispatch), set(routes))
        src = "\n".join(self.sources[n] for n in ("EffectObservation", "ItemActions", "ModalSelection", "CommandSettlement"))
        expressions = re.findall(r'\bEvidenceType\s*=(?!=)([^;,}]+)', src)
        assigned = {name for expr in expressions for name in literals(expr)} - {"PHOENIX_DONT_ACT"}
        terminal = self.sources["BattleTerminalSettlement"].split("private static string RequiredActionWitness(")[1].split("default:")[0]
        required = {command: witness for group, witness in re.findall(r'((?:case "\w+":\s*)+)return "(\w+)";', terminal)
                    for command in re.findall(r'case "(\w+)"', group)}
        self.assertEqual(required, settlement._DEFEAT_WITNESSES)
        self.assertEqual(assigned | set(required.values()),
                         {k for kinds in routes.values() for k in kinds} |
                         {"FIRST_WAVE_ACTION_OBSERVED", "STAGE_BOSS_VICTORY_HANDOFF",
                          "BATTLE_DEFEAT_SETTLED", "BOUND_ITEM_CONSUMED"})
        phase = re.search(r'lifecyclePhase = defeat != null \? "(\w+)" : null', src)[1]
        for command, kinds in routes.items():
            if command in required:
                kinds += [*settlement._SCRIPTED_VICTORY_EVIDENCE, "STAGE_BOSS_VICTORY_HANDOFF"]
                if command != "wait_turn":
                    kinds.append("FIRST_WAVE_ACTION_OBSERVED")
            self.assertEqual(set(kinds), set(settlement._DIRECT_SETTLEMENT_EVIDENCE[command])
                             | ({"WAIT_TURN_MODAL_CHOICE_READY"} if command == "wait_turn" else set()))
            for kind in kinds:
                with self.subTest(command=command, evidence=kind):
                    body = receipt(command, kind, battle=True)
                    state = body["snapshot"]["state"]
                    if kind in settlement._SCRIPTED_VICTORY_EVIDENCE:
                        (_, status, modal, _), = self.emitted[kind]
                        body.update(status=status, modalType=modal)
                        body["verification"]["diffSummary"] = "win actionWitness=" + required[command]
                        if modal == "UnlockWindow":
                            state.update(inBattle=True)
                            body["snapshot"].update(actionReadiness=dict(ready=False, blockingUiOpen=True,
                                modalType=modal, reason="BATTLE_UNLOCK_CONFIRMATION_PENDING"))
                    elif kind == "STAGE_BOSS_VICTORY_HANDOFF":
                        state.update(inBattle=False, battleEnded=True, stageBossVictorySurface="dialogue")
                        if command == "wait_turn":
                            body["verification"]["diffSummary"] = "WAIT_TURN_USED nativeVictory=True surface=dialogue"
                    elif kind == "FIRST_WAVE_ACTION_OBSERVED":
                        state.update(battleWave=2, inBattle=True, battleEnded=False)
                    elif kind.endswith("_MODAL_CHOICE_READY") or kind in (
                            "EXCHANGE_CARD_CRIMSON_CHOICE", "EXCHANGE_CARD_ORACLE_CHOICE", "MODAL_CHOICE_ADVANCED_NATIVE_WINDOW"):
                        body.update(status=CHOICE, modalType="SelectSkillList",
                                    snapshot=example("END_TURN_MODAL_CHOICE_READY")["snapshot"])
                    self.pair(body, context(body))
            if command in required:
                for native, outcome in ((1, "DEFEAT_GAME_OVER"), (2, "DEFEAT_NO_GAME_OVER")):
                    with self.subTest(command=command, defeat=outcome):
                        body = example("BATTLE_DEFEAT_SETTLED")
                        body.update(commandType=command)
                        v = body["verification"]
                        v.update(lifecyclePhase=phase, diffSummary=outcome)
                        v["battleTerminal"].update(actionEvidenceType=required[command], nativeEndType=native, outcome=outcome)
                        state = body["snapshot"]["state"]
                        state.update(battleId=None, inBattle=False, battleEnded=False, status="outside",
                                     battleTerminal=deepcopy(v["battleTerminal"]))
                        result = self.pair(body, context(body))
                        self.assertTrue(is_later_outside_snapshot(body, result, dict(state, sequence=14)))
                        self.reject_mutations(body, context(body), [("verification.battleTerminal.sourceBattleId", "other"),
                                              ("verification.battleTerminal.actionEvidenceType", "foreign"),
                                              ("snapshot.state.battleTerminal.terminalSeq", 11),
                                              ("verification.diffSummary", "VICTORY"),
                                              ("snapshot.state.victoryRewardReady", True)])

    def test_native_proof_fields_are_exercised(self):
        # Pin the non-default facts that cannot be inferred from the evidence name.
        for file, tokens in {
            "CharStatSkillActions": ['"ui_closed:PassiveUnlock"', 'result.riskTier = "IRREVERSIBLE"',
                                     'result.retryPolicy = "DO_NOT_RETRY_SAME_INTENT"'],
            "CharacterActions": ['"ui_closed:CharStatV4"',
                                 'char={0}_lv={1}->{2}_soul={3}->{4}_maxHp={5}->{6}_expectedChoices={7}'],
            "CampItemActions": ['"camp_item_consumed:1"', '"camp_sweet_potato_roasted"',
                                '"camp_upgrade_reward_opened"', '"camp_panel_reopened"'],
            "CommandSettlement": ['" nativeWitness=CAST_ENQUEUED"', '" nativeWitness=BOUND_SKILL_USED"',
                                  '" battle_ended_or_exited status="', '" actionWitness="'],
            "EffectObservation": ['" nativeWitness=BOUND_SKILL_USED"'],
        }.items():
            for token in tokens:
                self.assertIn(token, self.sources[file], file)

    def test_history_after_exit_never_resubmits_or_accepts_an_old_battle(self):
        for kind, summary in (
            ("PLAY_CARD_REMOVED", "cardRemoved=True ap=3->2 hand=3->2 nativeWitness=CAST_ENQUEUED"
                                  " battle_ended_or_exited status=outside"),
            ("PROGRAM_MASTER_BATTLE_VICTORY", "The bound Program Master battle reached its victory handoff."
                                             " actionWitness=BOUND_SKILL_USED"),
        ):
            client = GameBridgeClient("http://127.0.0.1:1")
            body = receipt("play_card", kind, battle=True)
            body["verification"]["diffSummary"] = summary
            state = body["snapshot"]["state"]
            state.update(status="outside", inBattle=False, battleEnded=False, battleId=None)
            client.governance.pending_unknown_commands["cmd"] = context(body)
            client.get_result = Mock(return_value=(200, body))
            client._request_json = Mock(side_effect=AssertionError("unexpected HTTP request"))
            for snapshot in (dict(state, battleId="b", inBattle=True), state, dict(state, sessionId="other", sequence=14)):
                client.decision_snapshot_checked = Mock(return_value=(200, dict(state=snapshot)))
                self.assertFalse(client.reconcile_pending("cmd")[0])
                self.assertIn("cmd", client.governance.pending_unknown_command_ids)
            client.decision_snapshot_checked = Mock(return_value=(200, dict(state=dict(state, sequence=14))))
            self.assertTrue(client.reconcile_pending("cmd")[0])
            self.assertFalse(client.governance.pending_unknown_command_ids)
            client._request_json.assert_not_called()

    def test_level_up_governance_passive_and_chained_choice(self):
        gate = GovernanceGate()
        for n, (body, payload) in enumerate([
            (passive()[0], {"charIndex": 0}),
            (world_example("world_cancel_ui", DISMISSED, DISMISSED, OK, None, "REVERSIBLE")[0], {}),
            (world_example("world_select_skill", "UPGRADE_MODAL_ATTRIBUTED", "UPGRADE_READY",
                           CHOICE, "SelectSkillList", None)[0], {"optionIndex": 1}),
            (world_example("world_select_skill", "UPGRADE_SKILL_KEY_ADDED", "UPGRADE_COMPLETED",
                           OK, None, None)[0], {"optionIndex": 0}),
        ]):
            command = body["commandType"]
            cid, seq = f"up-{n}", 10 + n * 3
            lease = gate.evaluate_action(command, payload, command_id=cid, acquire_lease=True,
                                         expected_session_id="s2-test", expected_sequence=seq, expected_state_hash=f"h{seq}")
            self.assertTrue(lease.allowed, lease)
            body.update(commandId=cid, requestFingerprint=gate.active_command.request_fingerprint)
            body["verification"].update(beforeSequence=seq, beforeStateHash=f"h{seq}",
                                        afterSequence=seq+3, afterStateHash=f"h{seq+3}")
            body["worldSnapshot"].update(sequence=seq+3, stateHash=f"h{seq+3}")
            if not n:
                body["verification"]["diffSummary"] = SUMMARY.replace("expectedChoices=1", "expectedChoices=2")
                body["worldSnapshot"]["writeProtection"] = dict(upgradePendingPhase="UPGRADE_TRIGGERED",
                    upgradeWriteBlocked=True, upgradeCharIndex=0, upgradeOriginCommandId=cid)
            code, result = gate.complete_command(cid, command, None, 200, body, lease.lease_token)
            self.assertEqual((code, result["status"], gate.state.value), (200, body["status"], "AUTONOMOUS"))
            self.assertFalse(gate.pending_unknown_command_ids)

    def test_captured_passive_unlock_and_failed_bindings(self):
        body, pending = passive()
        self.pair(body, pending)
        self.reject_mutations(body, pending, [
            ("modalType", "SelectSkillList"), ("status", OK), ("verification.evidenceType", "UPGRADE_MODAL_ATTRIBUTED"),
            ("verification.lifecyclePhase", "UPGRADE_READY"), ("verification.retryPolicy", "SAFE_TO_RETRY"),
            ("worldSnapshot.sceneMode", "select_skill"), ("worldSnapshot.activeUiType", "UnlockWindow"),
            ("worldSnapshot.safety.upgradePendingPhase", "UPGRADE_UNKNOWN"),
            ("worldSnapshot.writeProtection", dict(upgradePendingPhase=PENDING, upgradeOriginCommandId="other")),
            ("verification.diffSummary", SUMMARY.replace("1->2", "2->3")),
            ("verification.diffSummary", SUMMARY.replace("2->0", "2->2")),
            ("verification.diffSummary", SUMMARY.replace("Choices=1", "Choices=3")),
            ("verification.diffSummary", None), ("verification.draw", {}), ("verification.partyMp", {}),
            ("worldSnapshot.sequence", 11), ("worldSnapshot.sessionId", "foreign"),
        ])
        for scene in ("char_stat", "select_skill"):
            body, p = world_example("world_cancel_ui", DISMISSED, DISMISSED, OK, None, "REVERSIBLE")
            body["worldSnapshot"].update(sceneMode=scene, activeUiType=None,
                                         writeProtection=dict(upgradePendingPhase=PENDING))
            self.pair(body, p)
            self.reject_mutations(body, p, [
                ("worldSnapshot.activeUiType", "PassiveUnlock"), ("worldSnapshot.sceneMode", "reward"),
                ("verification.provenFacts", [DISMISSED]), ("status", CHOICE)])
            # A generic cancel cannot stand in for this specific closure witness.
            downgraded = dict(body["verification"], evidenceType="UI_CANCELLED", lifecyclePhase="UI_CANCELLED")
            self.pair(dict(body, verification=downgraded), p, Kind.UNKNOWN)
        body, p = world_example("world_select_skill", "UPGRADE_SKILL_KEY_ADDED", "UPGRADE_COMPLETED", OK, None, None)
        self.pair(body, replace(p, draw_binding=("a", "b", "c", "d")), Kind.UNKNOWN)

    def test_reversible_close_and_unknown_risk_are_scoped(self):
        for command in ("char_stat_close", "close_char_stat"):
            body, p = world_example(command, "CHAR_STAT_CLOSED", "CHAR_STAT_CLOSED", OK, None, "REVERSIBLE")
            self.pair(body, p)
            self.reject_mutations(body, p, [("verification.provenFacts", ["ui_closed:UI_Camp"]),
                                           ("worldSnapshot.sceneMode", "char_stat")])
        for command, kind in settlement._BUTTON_TRANSITIONS.items():
            body, p = world_example(command, kind, kind, OK, None, "UNKNOWN")
            self.pair(body, p)
            self.reject_mutations(body, p, [("verification.provenFacts", ["generic"]), ("status", CHOICE),
                                           ("verification.retryPolicy", "SAFE_TO_RETRY"), ("modalType", "UI_Camp")])
            self.pair(dict(body, commandType="camp_open"), replace(p, command_type="camp_open"), Kind.UNKNOWN)

    def test_roast_requires_bound_single_reward_or_reopened_fire(self):
        kind = "CAMP_ITEM_CONSUMED"
        body, p = world_example("camp_item_select", kind, kind, OK, None, "IRREVERSIBLE")
        for key in ("SweetPotato_0", "SweetPotato_1"):
            body["worldSnapshot"]["rewardDetail"]["items"][0]["key"] = key
            self.pair(body, p)
        proof = body["verification"]["provenFacts"]
        self.reject_mutations(body, p, [
            ("verification.provenFacts", proof[:i] + proof[i+1:]) for i in range(len(proof))
        ] + [("worldSnapshot.rewardDetail", dict(itemCount=1, items=[row])) for row in (
            dict(key="SweetPotato", stackCount=1), dict(key="SweetPotato_0", stackCount=True),
            dict(key="SweetPotato_1", stackCount=2), None)])
        body["worldSnapshot"].update(sceneMode="modal_popup", activeUiType="UI_Camp",
                                     rewardDetail=None, campItems=dict(targets=[], modalSessionId="fire"))
        self.pair(body, p, Kind.UNKNOWN)
        proof[-1] = "camp_panel_reopened"
        self.pair(body, p)

    def test_master_arrival_and_map_three(self):
        for kind, scene, modal in [("PROGRAM_MASTER_STORY_STARTED", "dialogue", "dialogue"),
                                   ("PROGRAM_MASTER_STORY_STARTED", "master_cutscene", None),
                                   ("PROGRAM_MASTER_BATTLE_STARTED", "battle", None)]:
            b, p = world_example("overworld_move_direction", kind, kind, CHOICE if modal else OK, modal, None)
            self.assertEqual(b["worldSnapshot"]["sceneMode"], scene)
            self.pair(b, p)
            self.reject_mutations(b, p, [("worldSnapshot.runMeta.stageKey", "MasterMap4"),
                                         ("worldSnapshot.sceneMode", "title"), ("modalType", "wrong")])
        for kind in ("UNKNOWN_SPACE_ENTERED", "LOCOMOTION_CAMP_EXIT_ADVANCED"):
            b, p = world_example("endgame_master_portal_enter", kind, kind, OK, None, None)
            b["worldSnapshot"].update(sceneMode="modal_popup", activeUiType="UnlockWindow", decisionReadiness="READY",
                overworld=dict(stageKey="MasterMap", playerX=2, playerY=3),
                availableWorldActions=[dict(enabled=True, commandType="world_cancel_ui")])
            self.pair(b, p)
            self.reject_mutations(b, p, [("worldSnapshot.activeUiType", "Other"),
                                         ("worldSnapshot.decisionReadiness", "TRANSITIONING")])

    def test_cleared_encounter_id_needs_the_native_witness(self):
        cached = " battle_ended_or_exited status=outside"
        field = " stage_boss_victory surface=field"
        plays = ["cardRemoved=True ap=4->2 hand=5->4 nativeWitness=" + w for w in ("BOUND_SKILL_USED", "CAST_ENQUEUED")]
        fixed = "fixedAbility=ally_1 nativeWitness=BOUND_SKILL_USED"
        examples = [
            ("use_fixed_ability", "FIXED_ABILITY_USED", fixed + cached),
            ("end_turn", "TURN_ADVANCED", "turn=1->2" + cached),
            ("exchange_card", "EXCHANGE_CARD_VERIFIED", "exchange cardId=12 discard=1->0 replacementObserved=True" + cached),
            ("select_modal_skill", "MODAL_CHOICE_VERIFIED", "modalClosed=True" + cached),
            ("select_modal_skill", "MODAL_CHOICE_ADVANCED_NATIVE_WINDOW", "modalChoice=1 closedWindow=old nextWindow=new" + cached),
            ("use_fixed_ability", "STAGE_BOSS_VICTORY_HANDOFF", fixed + field),
        ] + [("play_card", "PLAY_CARD_REMOVED", play + cached) for play in plays] + [
            ("play_card", "STAGE_BOSS_VICTORY_HANDOFF", play + field) for play in plays]
        for kind in settlement._SCRIPTED_EXITS:
            for cmd, witness in settlement._DEFEAT_WITNESSES.items():
                examples.append((cmd, kind, "win actionWitness=" + witness))
        for command, kind, summary in examples:
            with self.subTest(command=command, evidence=kind, summary=summary):
                body = receipt(command, kind, battle=True,
                               modal="reward" if kind == "FORGOTTEN_KING_REWARD_READY" else None)
                body["verification"]["diffSummary"] = summary
                state = body["snapshot"]["state"]
                state.update(status="outside", battleId=None, inBattle=False, battleEnded=summary.endswith(field))
                if state["battleEnded"]:
                    state["stageBossVictorySurface"] = "field"
                p = context(body)
                classified = self.pair(body, p)
                self.assertTrue(is_later_outside_snapshot(body, classified, dict(state, sequence=14)))
                self.assertFalse(is_later_outside_snapshot(body, classified, state))
                self.reject_mutations(body, p, [
                    ("verification.diffSummary", "win actionWitness=OTHER"), ("snapshot.state.battleId", "foreign"),
                    ("snapshot.state.inBattle", True), ("snapshot.state.status", "between_waves"),
                    ("snapshot.state.battleEnded", not state["battleEnded"]),
                    ("snapshot.state.stageBossVictorySurface", "dialogue"), ("snapshot.state.battleTerminal", {})])

    def test_victory_with_original_id_can_reconcile_later_exit(self):
        for cmd, kind, summary in (
            ("play_card", "PLAY_CARD_VICTORY_REWARD_READY",
             "cardRemoved=True ap=4->2 hand=5->4 nativeWitness=CAST_ENQUEUED victory_reward_ready battle=b"),
            ("end_turn", "END_TURN_VICTORY_REWARD_READY", "victory_reward_ready battle=b"),
            ("wait_turn", "WAIT_TURN_USED", "WAIT_TURN_USED nativeVictory=True surface="),
            ("use_fixed_ability", "FIXED_ABILITY_USED",
             "fixedAbility=ally_2 nativeWitness=BOUND_SKILL_USED victory_reward_ready battle=b"),
            ("use_battle_item", "BATTLE_POTION_USED",
             "battle_item_consumed source=inventory slot=2 key=potion battle_ended_or_exited status=ended"),
        ):
            body = receipt(cmd, kind, battle=True)
            state = body["snapshot"]["state"]
            state.update(status="ended", battleEnded=True, inBattle=False, victoryRewardReady=True)
            body["verification"]["diffSummary"] = summary
            result = self.pair(body, context(body))
            outside = dict(sessionId="s2-test", status="outside", battleId=None, inBattle=False, sequence=14, stateHash="next")
            self.assertTrue(is_later_outside_snapshot(body, result, outside))
            bad = mutate(body, ("verification", "diffSummary"), "unrelated")
            self.assertFalse(is_later_outside_snapshot(bad, result, outside))
            for changes in (dict(battleId="other"), dict(sessionId="other"), dict(sequence=13), dict(inBattle=True)):
                self.assertFalse(is_later_outside_snapshot(body, result, dict(outside, **changes)))


if __name__ == "__main__":
    unittest.main()
