"""Bind native action evidence to the submitted request and observed game session."""

import hashlib
import re
from typing import Any

from draw_results import PURCHASE, SELECT

from .outcomes import (
    ClassifiedResult, KNOWN_TERMINAL_OK_STATUSES, KNOWN_TERMINAL_REJECT_STATUSES,
    PHOENIX_DONT_ACT, ResultClassification,
)
from .requests import _world_version_sequence, normalize_payload_hash


_SETTLEMENT_PHASES = {
    "WORLD_SETTLED_HANDOFF": "SETTLED_HANDOFF",
    "BATTLE_DEFEAT_SETTLED": "BATTLE_TERMINAL",
    "GIFT_ITEMS_CLAIMED": "GIFT_CLAIM_SETTLED",
}
_DEFEAT_WITNESSES = {
    "wait_turn": "WAIT_TURN_USED",
    "end_turn": "TURN_END_ENTERED_ENEMY_TURN",
    "use_battle_item": "BOUND_ITEM_CONSUMED",
    "play_card": "BOUND_SKILL_USED",
    "use_fixed_ability": "BOUND_SKILL_USED",
}
_HANDOFF_COMMANDS = ("char_stat_close", "close_char_stat")
_KING_UNLOCK_PENDING = "FORGOTTEN_KING_UNLOCK_CONFIRMATION_PENDING"
_FIELD_VICTORIES = ("PROGRAM_MASTER_BATTLE_VICTORY", "STAGE_BOSS_VICTORY_HANDOFF")
_SCRIPTED_VICTORY_EVIDENCE = (
    "AZAR_PHASE_DIALOGUE_READY", "AZAR_NEXT_PHASE_READY", "AZAR_BATTLE_VICTORY",
    "PROGRAM_MASTER_BATTLE_VICTORY",
    "FORGOTTEN_KING_REWARD_READY", "FORGOTTEN_KING_VICTORY_DIALOGUE_READY",
    "FORGOTTEN_KING_CREDITS_READY", "STANDARD_RUN_CLEAR", _KING_UNLOCK_PENDING,
)
# These handoffs can outlive BattleSystem. Phase changes and the King's
# in-battle UnlockWindow still require the original encounter ID.
_SCRIPTED_EXITS = (
    "PROGRAM_MASTER_BATTLE_VICTORY", "AZAR_BATTLE_VICTORY", "FORGOTTEN_KING_REWARD_READY",
    "FORGOTTEN_KING_VICTORY_DIALOGUE_READY", "FORGOTTEN_KING_CREDITS_READY", "STANDARD_RUN_CLEAR",
)
_ENDGAME_WORLD_EVIDENCE = {
    "endgame_necklace_submit": ("NECKLACE_PORTAL_ACTIVATED",),
    "endgame_master_portal_enter": ("MASTER_PORTAL_DIALOGUE_READY", "UNKNOWN_SPACE_ENTERED",
                                   "CAMP_FACILITY_REACHED", "LOCOMOTION_CAMP_EXIT_ADVANCED"),
    "endgame_ending_choose": ("ENDING_CHOICE_ADVANCED", "ENDING_CHOICE_CREDITS_READY", "ENDING_CHOICE_RUN_RESULT"),
}
# These shared commands also have ordinary receipts. Only the named endgame evidence opts in.
_SHARED_ENDGAME_WORLD_EVIDENCE = {
    "overworld_interact_nearby": ("MASTER_MAP_ENTRANCE_ENTERED",),
    "overworld_move_direction": ("MASTER_MAP_ENTRANCE_ENTERED", "PROGRAM_MASTER_BATTLE_STARTED",
                                 "PROGRAM_MASTER_STORY_STARTED"),
    "use_inventory_item": ("MAPPING_SCROLL_USED", "MAPPING_SCROLL_REVEALED_TILES",
                           "TELEPORT_SCROLL_USED", "TELEPORT_SCROLL_RELOCATED"),
}
_ENDGAME_WORLD_CONTRACTS = {**_ENDGAME_WORLD_EVIDENCE, **_SHARED_ENDGAME_WORLD_EVIDENCE}
_ENDGAME_WORLD_KINDS = frozenset(kind for kinds in _ENDGAME_WORLD_CONTRACTS.values() for kind in kinds)
_TRAVEL_EVIDENCE = {
    command: tuple(prefix + suffix for suffix in ("ARRIVED", "BATTLE_STARTED", "INTERACTION_OPENED"))
    for command, prefix in (("overworld_teleport_tile", "TELEPORT_TILE_"),
                            ("overworld_map_fast_travel", "MAP_FAST_TRAVEL_"))
}
_TRAVEL_INTERACTIONS = frozenset(("dialogue", "field_event_select", "event", "select_buttons",
                                  "select_item", "select_skill", "reward", "modal_popup",
                                  "store", "event_minigame", "enforce", "enforce_complete"))
_WORLD_ACTION_SETTLEMENT_EVIDENCE = {
    "pre_run_set_difficulty": ("PRE_RUN_DIFFICULTY_CHANGED", "ALREADY_SATISFIED"),
    "camp_item_select": ("CAMP_ITEM_CONSUMED",),
    "discard_inventory_item": ("INVENTORY_ITEM_DISCARDED",),
    "reward_claim_item": ("REWARD_ITEM_CLAIMED", "ANVIL_RELIC_DELIVERED"),
    "event_take_item": ("EVENT_ITEM_TAKEN",),
    "field_interact_object": ("HUB_OBJECT_INTERACTED", "ARK_STAGE_1_1_ENTERED",
                              "ARK_BEDROOM_EXIT_SETTLED", "ARK_DEPARTURE_HALL_ENTERED"),
    **_TRAVEL_EVIDENCE,
}
# These native routes also have intermediate UI receipts with distinct lifecycle phases.
_STAGE_ROUTE_PHASES = {
    "ark_start_run": {"ARK_STAGE_1_1_CONFIRMED": "ARK_START_STAGE1_1_ENTERED",
                      "ARK_RUN_TRANSITIONED": "ARK_START_CONFIRMED"},
    "camp_next_stage": {k: k for k in ("CAMP_NEXT_STAGE_ENTERED", "CAMP_EXIT_DIALOGUE_READY")},
    "overworld_next_stage": {"FIELD_NEXT_STAGE_READY": "FIELD_NEXT_STAGE_READY"},
    "camp_red_wilderness_open": {"RED_WILDERNESS_PASSAGE_OPENED": "RED_WILDERNESS_PASSAGE_OPENED"},
}
_REWARD_PARTIAL_INVENTORY_FULL = "REWARD_PARTIAL_INVENTORY_FULL"
# VerifyTransition emits the same name for the observed effect and its phase.
# Upgrade and Draw selections have dedicated contracts below and in results.py.
_WORLD_TRANSITIONS = {
    "camp_anvil_combine": ("ANVIL_COMBINATION_RESULT_OPENED",),
    "relic_install": ("RELIC_INSTALLED",),
    "overworld_open_boss_door": ("CLEARED_BOSS_DOOR_OPENED", "FIELD_NEXT_STAGE_READY"),
    "keep_playing_continue": ("TEMP_SAVE_RESUMED",),
    "camp_leave": ("CAMP_LEFT",),
    # Require a bound transition even when history has stripped all evidence.
    # PASSIVE_UNLOCK_DISMISSED goes through _valid_upgrade_result below.
    "world_cancel_ui": ("UI_CANCELLED", "REWARD_CONFIRM_DISMISSED", "BOOK_RETURNED",
                        "NECKLACE_WINDOW_CLOSED", "BLOODY_MIST_OFFER_CLOSED", "IDENTIFICATION_CANCELLED"),
    SELECT: (
        "BOOK_SKILL_LEARNED", "KNOWLEDGE_SACRIFICED", "BLOODY_MIST_OPTION_APPLIED",
        "NATIVE_UPGRADE_SKILL_LEARNED", "LUCY_SKILL_LEARNED", "SKILL_PREVIEW_CLOSED",
        "GRAVEYARD_CURSE_AND_REWARD", "PARTY_SKILL_LEARNED", "SKILL_REPLACEMENT_CHOICE_OPENED",
        "LUCY_SKILL_REPLACED", "PARTY_SKILL_REPLACED", "FIXED_SKILL_SET", "PARTY_SKILL_FORGOTTEN",
        "PARTY_SKILL_LOCKED", "SKILL_ENFORCEMENT_CHOICE_OPENED", "HOPE_STATUE_SKILL_CHOICE_APPLIED",
        "SMALL_CHEST_REWARD_READY", "SKILL_ENFORCEMENT_APPLIED", "UI_CANCELLED", "BOOK_RETURNED",
    ),
}
_BATTLE_ITEM_EVIDENCE = ("BATTLE_CONSUMABLE_USED", "BATTLE_POTION_USED", "BATTLE_ACTIVE_ITEM_USED")
_BUTTON_TRANSITIONS = {
    "ui_click_button": "POPUP_BUTTON_TRANSITION",
    "select_button_click": "SELECT_BUTTON_TRANSITION",
}
_LEVEL_UP_CHOICES = {
    "UPGRADE_MODAL_ATTRIBUTED": ("UPGRADE_READY", "SelectSkillList"),
    "UPGRADE_PASSIVE_UNLOCK_ATTRIBUTED": ("UPGRADE_PASSIVE_UNLOCK_PENDING", "PassiveUnlock"),
}
_UPGRADE_FOLLOW_UP = {
    "PASSIVE_UNLOCK_DISMISSED": ("world_cancel_ui", "PASSIVE_UNLOCK_DISMISSED"),
    "UPGRADE_MODAL_ATTRIBUTED": ("world_select_skill", "UPGRADE_READY"),
    "UPGRADE_SKILL_KEY_ADDED": ("world_select_skill", "UPGRADE_COMPLETED"),
}
_UPGRADE_PHASES = {phase for phase, _ in _LEVEL_UP_CHOICES.values()} | {
    phase for _, phase in _UPGRADE_FOLLOW_UP.values()
}
_WORLD_DELIVERY = {
    "store_buy_item": (("STORE_BUY_DELIVERY",), "STORE_BUY_CONFIRMED"),
    "equip_inventory_item": (("EQUIP_CONSERVATION_FASTPATH", "EQUIP_ASYNC_CONFIRMED"), "EQUIP_EFFECT_CONFIRMED"),
    "reward_claim_all": (("REWARD_CLAIM_VERIFIED",), "REWARD_CLAIM_CONFIRMED"),
}
_DIRECT_SETTLEMENT_EVIDENCE = {
    "wait_turn": ("WAIT_TURN_USED",),
    "char_stat_level_up": tuple(_LEVEL_UP_CHOICES),
    **{cmd: (kind,) for cmd, kind in _BUTTON_TRANSITIONS.items()},
    **{cmd: contract[0] for cmd, contract in _WORLD_DELIVERY.items()},
    "select_modal_skill": ("MODAL_CHOICE_VERIFIED", "MODAL_CHOICE_ADVANCED_NATIVE_WINDOW"),
    "exchange_card": ("EXCHANGE_CARD_VERIFIED", "EXCHANGE_CARD_ORACLE_CHOICE", "EXCHANGE_CARD_CRIMSON_CHOICE"),
    "dialogue_advance": ("DIALOGUE_PROGRESSED",),
    "end_turn": ("TURN_END_ENTERED_ENEMY_TURN", "TURN_ADVANCED", "END_TURN_VICTORY_REWARD_READY", "END_TURN_MODAL_CHOICE_READY"),
    "play_card": ("PLAY_CARD_REMOVED", "PLAY_CARD_VICTORY_REWARD_READY", "BOUND_SKILL_USED"),
    "use_fixed_ability": ("FIXED_ABILITY_USED",),
    "use_battle_item": _BATTLE_ITEM_EVIDENCE,
    **dict.fromkeys(_HANDOFF_COMMANDS, ("CHAR_STAT_CLOSED",)),
    **_WORLD_ACTION_SETTLEMENT_EVIDENCE,
    **{cmd: tuple(phases) for cmd, phases in _STAGE_ROUTE_PHASES.items()},
}
for _command in _DEFEAT_WITNESSES:
    _DIRECT_SETTLEMENT_EVIDENCE[_command] += _SCRIPTED_VICTORY_EVIDENCE + ("STAGE_BOSS_VICTORY_HANDOFF",)
    if _command != "wait_turn":  # Wait retains its own witness across waves.
        _DIRECT_SETTLEMENT_EVIDENCE[_command] += ("FIRST_WAVE_ACTION_OBSERVED",)

_TURN_MODAL_EVIDENCE = {
    "end_turn": "END_TURN_MODAL_CHOICE_READY",
    "wait_turn": "WAIT_TURN_MODAL_CHOICE_READY",
}


def _settlement_fingerprint(req, *, journal=False):
    # Mirror BridgeProtocol.ComputeRequestFingerprint for the settlement command vocabulary.
    bound_choice = req.expected_sequence is not None and req.action_type == PURCHASE
    if not journal and req.action_type == SELECT and req.expected_sequence is None:
        return None  # Legacy Draw callers submit just the candidate binding.
    if not journal and not bound_choice and req.action_type not in (*_DIRECT_SETTLEMENT_EVIDENCE, *_WORLD_TRANSITIONS,
                               *_ENDGAME_WORLD_EVIDENCE, *_SHARED_ENDGAME_WORLD_EVIDENCE, *_STAGE_ROUTE_PHASES,
                               "gift_item_confirm", "char_stat_upgrade_mp"):
        return None
    aliases = (
        ("ci", "cardInstanceId"), ("tc", "targetCardInstanceId"), ("ta", "targetActorId"), ("ms", "modalSessionId"),
        ("mr", "modalRevision"), ("mo", "modalOptionId"), ("mi", "modalOptionIndex"),
        ("mc", "modalCancel"), ("ac", "actorId"), ("x", "x"), ("y", "y"),
        ("oi", "optionIndex"), ("is", "itemSource"), ("ii", "itemIndex"),
        ("ch", "charIndex"), ("sl", "slotIndex"), ("eq", "equipSlot"),
        ("ck", "characterKey"), ("md", "mode"), ("dir", "direction"), ("dx", "dx"),
        ("dy", "dy"), ("dur", "durationMs"), ("stc", "stopOnTileChange"), ("or", "operatorReason"),
    )
    seq = req.expected_sequence if req.expected_sequence is not None else ""
    parts = [f"v1|t={req.action_type}|b={req.expected_battle_id or ''}|s={seq}|h={req.expected_state_hash or ''}"]
    for short, key in aliases:
        value = req.payload.get(key)
        if short == "tc" and value is None:
            continue
        if value is not None and short in ("dx", "dy"):
            import struct
            try:
                packed = struct.pack("f", value)
                single = struct.unpack("f", packed)[0]
                value = format(single, ".7G")
                if struct.pack("f", float(value)) != packed:
                    value = format(single, ".9G")
            except (TypeError, ValueError, OverflowError, struct.error):
                return None
        if type(value) is bool:
            value = int(value)
        if short == "is":
            if value is None:
                continue
            if type(value) is not str:
                return None
            value = f"{len(value.encode('utf-16-le')) // 2}:{value}"
        parts.append(f"|{short}={value if value is not None else ''}")
    for short, key in (("ik", "itemKey"), ("ol", "optionLabel"), ("df", "difficulty")):
        value = req.payload.get(key)
        if value is not None:
            if type(value) is not str:
                return None
            parts.append(f"|{short}={len(value.encode('utf-16-le')) // 2}:{value}")
    draw = [req.payload.get(k) for k in ("drawOperationId", "drawCandidateSetId", "drawCandidateId", "drawVersion")]
    if any(field is not None for field in draw):
        for field in draw:
            if field is not None and type(field) is not str:
                return None
            encoded = "-1:" if field is None else f"{len(field.encode('utf-16-le')) // 2}:{field}"
            parts.append(f"|draw={encoded}")
    return hashlib.sha256("".join(parts).encode("utf-8")).hexdigest()


def _settlement_window(body, v, battle, session, submitted_version, battle_id=None):
    if not isinstance(session, str) or not session.strip() or not isinstance(submitted_version, str):
        return False
    scope, _, rest = submitted_version.partition(":")
    submitted_seq, _, submitted_hash = rest.partition(":")
    if (not submitted_seq.isascii() or not submitted_seq.isdecimal() or len(submitted_seq) > 19
            or not submitted_hash.strip() or submitted_hash.strip().lower() == "hash_err" or ":" in submitted_hash
            or battle_id is not None and scope != battle_id
            or not battle and battle_id is None and scope not in ("", "world")):
        return False
    return (_receipt_window(body, v, battle, session)
            and int(submitted_seq) <= v["beforeSequence"] and v["beforeStateHash"] == submitted_hash)


def _receipt_window(body, v, battle, session):
    """Check the native before/after pair independently of the caller's submitted version."""
    snapshot = body.get("snapshot" if battle else "worldSnapshot")
    if battle and isinstance(snapshot, dict):
        snapshot = snapshot.get("state")
    before, after = v.get("beforeSequence"), v.get("afterSequence")
    before_hash = v.get("beforeStateHash")
    return (isinstance(snapshot, dict) and snapshot.get("sessionId") == session
            and type(before) is int and type(after) is int and 0 <= before < after < 2**63
            and isinstance(before_hash, str) and before_hash.strip()
            and before_hash.strip().lower() != "hash_err" and ":" not in before_hash
            and type(snapshot.get("sequence")) is int and snapshot["sequence"] == after
            and isinstance(snapshot.get("stateHash"), str) and snapshot["stateHash"].strip()
            and snapshot["stateHash"].strip().lower() != "hash_err" and v.get("afterStateHash") == snapshot["stateHash"])


def _ready_battle_modal_receipt(body, battle_id):
    snap = body.get("snapshot")
    if not isinstance(snap, dict):
        return False
    state, readiness, modal = (snap.get(key) for key in ("state", "actionReadiness", "modalSelection"))
    if not all(isinstance(part, dict) for part in (state, readiness, modal)):
        return False
    modal_type = body.get("modalType")
    binding = modal.get("modalSessionId")
    revision = modal.get("modalRevision")
    options = modal.get("options")
    option_count = modal.get("rawOptionCount", 0)
    reasons = {"SelectSkillList": "MODAL_SKILL_SELECT_OPEN", "DialogueUI": "BATTLE_DIALOGUE_OPEN",
               "TutorialObject": "BATTLE_TUTORIAL_OPEN", "SelectItemUI": "BATTLE_ITEM_CHOICE_OPEN"}
    reason = reasons.get(modal_type) if isinstance(modal_type, str) else None
    return (reason is not None and state.get("battleId") == battle_id and bool(battle_id)
            and state.get("inBattle") is True and state.get("battleEnded") is False
            and readiness.get("ready") is False and readiness.get("reason") == reason
            and modal.get("modalType") == modal_type and modal.get("optionsComplete") is True
            and isinstance(binding, str) and bool(binding) and type(revision) is int and revision > 0
            and type(modal.get("unreadableOptionCount", 0)) is int
            and modal.get("unreadableOptionCount", 0) == 0 and isinstance(options, list)
            and type(option_count) is int and 0 <= option_count <= len(options)
            and (modal.get("canCancel") is True or any(isinstance(option, dict) and
                 option.get("interactable") is True and isinstance(option.get("optionId"), str)
                 and bool(option["optionId"]) for option in options)))


def _endgame_world_surface(snapshot, evidence, modal, status, payload_hash):
    scene = snapshot.get("sceneMode")
    overworld, run, dialogue, credits, result = (
        snapshot.get(key) for key in ("overworld", "runMeta", "dialogue", "endingCredits", "runResult")
    )
    run_stage = run.get("stageKey") if isinstance(run, dict) else None
    ready_field = scene == "overworld" and isinstance(overworld, dict) and overworld.get("mapReady") is True
    camp_field = ready_field and overworld.get("stageKey") in ("Stage3_Camp", "Stage4_Camp")
    destination = ready_field and overworld.get("stageKey") == "MasterMap"
    visible_dialogue = scene == "dialogue" and isinstance(dialogue, dict)
    if (scene in ("modal_popup", "dialogue") and run_stage == "MasterMap" and isinstance(overworld, dict)
            and overworld.get("stageKey") == run_stage
            and any(all(type(overworld.get(prefix + axis)) in (int, float) for axis in ("X", "Y"))
                    for prefix in ("world", "player"))
            and snapshot.get("decisionReadiness") == "READY"
            and isinstance(snapshot.get("availableWorldActions"), list)
            and any(isinstance(action, dict) and action.get("enabled") is True
                    and (action.get("commandType") in ("ui_click_button", "dialogue_advance", "dialogue_choose")
                         or scene == "modal_popup" and snapshot.get("activeUiType") == "UnlockWindow"
                         and action.get("commandType") == "world_cancel_ui")
                    for action in snapshot["availableWorldActions"])):
        destination = True
    camp_dialogue = visible_dialogue and run_stage in ("Stage3_Camp", "Stage4_Camp")
    approach = payload_hash is not None and payload_hash != normalize_payload_hash({})

    if evidence == "MASTER_PORTAL_DIALOGUE_READY":
        return not approach and camp_dialogue and modal == "dialogue" and status == "SUCCEEDED_AWAITING_MODAL_CHOICE"
    if evidence == "PROGRAM_MASTER_BATTLE_STARTED":
        return run_stage in ("MasterMap2", "MasterMap3") and scene == "battle" and modal is None and status == "SUCCEEDED"
    if evidence == "PROGRAM_MASTER_STORY_STARTED":
        return run_stage in ("MasterMap2", "MasterMap3") and (
            scene == "master_cutscene" and modal is None and status == "SUCCEEDED"
            or visible_dialogue and modal == "dialogue" and status == "SUCCEEDED_AWAITING_MODAL_CHOICE"
        )
    if evidence == "MASTER_MAP_ENTRANCE_ENTERED":
        return run_stage == "MasterMap" and (
            (visible_dialogue and modal == "dialogue" and status == "SUCCEEDED_AWAITING_MODAL_CHOICE")
            or (scene in ("master_cutscene", "battle") and modal is None and status == "SUCCEEDED")
        )
    if evidence == "LOCOMOTION_CAMP_EXIT_ADVANCED" and approach and camp_dialogue:
        return modal == "DialogueUI" and status == "SUCCEEDED"
    if status != "SUCCEEDED" or modal is not None:
        return False
    if evidence == "NECKLACE_PORTAL_ACTIVATED":
        return camp_field and snapshot.get("useNecklace") is None
    if evidence == "UNKNOWN_SPACE_ENTERED":
        return not approach and (destination or visible_dialogue and run_stage == "MasterMap")
    if evidence == "CAMP_FACILITY_REACHED":
        return approach and camp_field
    if evidence == "LOCOMOTION_CAMP_EXIT_ADVANCED":
        return approach and destination
    if evidence == "ENDING_CHOICE_ADVANCED":
        return visible_dialogue and dialogue.get("isChoice") is False and snapshot.get("endingChoice") is None
    if evidence == "ENDING_CHOICE_CREDITS_READY":
        return scene == "ending_credits" and isinstance(credits, dict) and credits.get("endingType") in ("Normal", "TrueEnd")
    if evidence == "ENDING_CHOICE_RUN_RESULT":
        return (scene == "run_result" and isinstance(result, dict) and result.get("outcome") == "victory"
                and result.get("endingType") in ("Normal", "TrueEnd"))
    return ready_field  # Map scrolls settle in the playable field.


def _valid_button_transition(command, v):
    # These two native button callbacks deliberately make no claim about reversibility.
    kind = _BUTTON_TRANSITIONS.get(command)
    return (kind is not None and v.get("evidenceType") == v.get("lifecyclePhase") == kind
            and v.get("riskTier") == "UNKNOWN" and v.get("retryPolicy") == "DO_NOT_RETRY_SAME_INTENT"
            and v.get("provenFacts") == [kind] and v.get("openQuestions") in (None, []))


def _valid_passive_unlock(world, v, cid):
    if (world.get("sceneMode") != "modal_popup" or world.get("activeUiType") != "PassiveUnlock"
            or v.get("riskTier") != "IRREVERSIBLE" or v.get("retryPolicy") != "DO_NOT_RETRY_SAME_INTENT"
            or v.get("provenFacts") not in (None, [])):
        return False
    # CharacterActions records the native deltas. Frame settlement appends timing diagnostics.
    summary = v.get("diffSummary")
    match = isinstance(summary, str) and re.fullmatch(
        r"char_stat->modal_popup \(char=([0-9]{1,10})_lv=1->2_soul=([0-9]{1,10})->([0-9]{1,10})"
        r"_maxHp=-?[0-9]{1,10}->-?[0-9]{1,10}_expectedChoices=[12]\)"
        r"(?: \| enqueueMs=[0-9]+; triggerMs=[0-9]+; frameCount=[0-9]+; captureCount=[0-9]+; totalMs=[0-9]+)?",
        summary)
    if not match:
        return False
    index, before, after = map(int, match.groups())
    if not (index < 2**31 and after < before < 2**31):
        return False
    # Capture precedes MatchUpgradePassiveUnlock. The snapshot can still carry the trigger phase.
    for key in ("writeProtection", "safety"):
        protection = world.get(key)
        if protection is None:
            continue
        if (not isinstance(protection, dict)
                or protection.get("upgradePendingPhase") not in ("UPGRADE_TRIGGERED", v["lifecyclePhase"])
                or protection.get("upgradeOriginCommandId", cid) != cid
                or protection.get("upgradeWriteBlocked", True) is not True
                or type(protection.get("upgradeCharIndex", index)) is not int
                or protection.get("upgradeCharIndex", index) != index):
            return False
    return True


def _valid_upgrade_result(body, command, v):
    kind = v.get("evidenceType")
    phase = v.get("lifecyclePhase")
    world = body["worldSnapshot"]
    if command != "char_stat_level_up" and _UPGRADE_FOLLOW_UP.get(kind) != (command, phase):
        return False
    if kind in _LEVEL_UP_CHOICES:
        if ((phase, body.get("modalType")) != _LEVEL_UP_CHOICES[kind]
                or body.get("status") != "SUCCEEDED_AWAITING_MODAL_CHOICE"):
            return False
        if kind == "UPGRADE_PASSIVE_UNLOCK_ATTRIBUTED":
            return _valid_passive_unlock(world, v, body.get("commandId"))
        return world.get("sceneMode", "select_skill") == "select_skill"
    if command == "char_stat_level_up" or body.get("status") != "SUCCEEDED" or body.get("modalType") is not None:
        return False
    if kind == "PASSIVE_UNLOCK_DISMISSED":
        # A recruitment passive has no pending level-up. An upgrade can first return
        # to the sheet before the native skill selector opens on a later frame.
        scene = world.get("sceneMode")
        for key in ("writeProtection", "safety"):
            protection = world.get(key)
            if protection is None:
                continue
            if not isinstance(protection, dict):
                return False
            pending = protection.get("upgradePendingPhase")
            if pending is not None and (pending not in ("UPGRADE_PASSIVE_UNLOCK_PENDING", "UPGRADE_TRIGGERED", "UPGRADE_READY")
                                        or scene not in ("char_stat", "select_skill")):
                return False
        return (isinstance(scene, str) and bool(scene)
                and world.get("activeUiType") != "PassiveUnlock"
                and v.get("riskTier") == "REVERSIBLE" and v.get("retryPolicy") == "REOBSERVE_AND_DECIDE"
                and v.get("provenFacts") == ["ui_closed:PassiveUnlock"])
    return kind == "UPGRADE_SKILL_KEY_ADDED"


def _valid_camp_consumption(world, facts):
    if facts.count("camp_item_consumed:1") != 1:
        return False
    if world.get("sceneMode") == "reward":
        reward = world.get("rewardDetail")
        items = reward.get("items") if isinstance(reward, dict) else None
        return (sorted(facts) == ["camp_item_consumed:1", "camp_sweet_potato_roasted", "camp_upgrade_reward_opened"]
                and isinstance(items, list) and len(items) == 1 and isinstance(items[0], dict)
                and type(reward.get("itemCount")) is int and reward["itemCount"] == 1
                and items[0].get("key") in ("SweetPotato_0", "SweetPotato_1")
                and type(items[0].get("stackCount")) is int and items[0]["stackCount"] == 1)
    panel = world.get("campItems")
    return (world.get("sceneMode") == "modal_popup" and world.get("activeUiType") == "UI_Camp"
            and isinstance(panel, dict) and isinstance(panel.get("modalSessionId"), str)
            and bool(panel["modalSessionId"]) and isinstance(panel.get("targets"), list)
            and sorted(facts) in (["camp_item_consumed:1", "camp_panel_reopened"],
                                  ["camp_item_consumed:1", "camp_panel_reopened", "camp_sweet_potato_roasted"]))


def _valid_remainder(facts, count):
    # Public stacks have a positive quantity. Native redaction coalesces hidden stacks.
    if facts.count("inventory_free_slots:0") != 1 or facts.count(_REWARD_PARTIAL_INVENTORY_FULL) != 1:
        return False
    limits = {"gold_gain": 2**31, "soul_gain": 2**31, "time_money_gain": 2**63}
    gains = {}
    remaining = []
    delivered = False
    special = False
    for fact in facts:
        name, _, value = fact.partition(":")
        if name in limits:
            if (name in gains or not value.isascii() or not value.isdecimal()
                    or len(value) > 19 or int(value) >= limits[name]):
                return False
            gains[name] = int(value)
        elif name == "special_rewards_delivered":
            if (special or not value.isascii() or not value.isdecimal()
                    or len(value) > 10 or not 0 < int(value) < 2**31):
                return False
            special = True
        elif name in ("remaining", "delivered"):
            if value != "unidentified":
                key, _, quantity = value.rpartition("x")
                if (not key.strip() or not quantity.isascii() or not quantity.isdecimal()
                        or len(quantity) > 10 or not 0 < int(quantity) < 2**31):
                    return False
            if name == "remaining":
                remaining.append(value)
            else:
                delivered = True
        elif fact not in (_REWARD_PARTIAL_INVENTORY_FULL, "inventory_free_slots:0"):
            return False
    return (gains.keys() == limits.keys() and (delivered or special or any(gains.values()))
            and 0 < len(remaining) <= count < 2**31
            and (len(remaining) == count or "unidentified" in remaining))


_CARD_DELTA = r"cardRemoved=True ap=-?[0-9]+->-?[0-9]+ hand=[0-9]+->[0-9]+"
_CARD_WITNESS = r" nativeWitness=(?:CAST_ENQUEUED|BOUND_SKILL_USED)"
_FIXED_DELTA = (r"fixedAbility=\S+ (?:nativeWitness=BOUND_SKILL_USED|ap=-?[0-9]+->-?[0-9]+ "
                r"used=(?:True|False) cd=-?[0-9]+->-?[0-9]+)")


def _field_victory_witness(kind, command, summary, surface="field"):
    if not isinstance(summary, str) or command not in _DEFEAT_WITNESSES:
        return False
    if kind in _SCRIPTED_EXITS:
        return summary.endswith(" actionWitness=" + _DEFEAT_WITNESSES[command])
    if kind != "STAGE_BOSS_VICTORY_HANDOFF" or surface not in ("field", "dialogue", "unlock"):
        return False
    if command == "wait_turn":
        return summary == "WAIT_TURN_USED nativeVictory=True surface=" + surface
    witness, separator, tail = summary.partition(" stage_boss_victory surface=" + surface)
    if not separator or tail:
        return False
    if command == "end_turn":
        return witness == "end_turn"
    if command == "use_battle_item":
        return bool(re.fullmatch(r"battle_item_consumed source=\S+ slot=[0-9]+ key=.+", witness))
    if witness == command + " nativeWitness=BOUND_SKILL_USED nativeVictory=True":
        return True
    if command == "play_card":
        return witness == "Bound card skill executed." or bool(re.fullmatch(
            _CARD_DELTA + "(?:" + _CARD_WITNESS + ")?", witness))
    return bool(re.fullmatch(_FIXED_DELTA, witness))


def _cached_exit_witness(command, kind, summary):
    """CommandSettlement preserves a same-encounter confirmation on a later ordinary exit."""
    suffix = " battle_ended_or_exited status=outside"
    if not isinstance(summary, str) or not summary.endswith(suffix):
        return False
    witness = summary[:-len(suffix)]
    if command == "play_card" and kind == "PLAY_CARD_REMOVED":
        return bool(re.fullmatch(_CARD_DELTA + _CARD_WITNESS, witness))
    if command == "use_fixed_ability" and kind == "FIXED_ABILITY_USED":
        return bool(re.fullmatch(_FIXED_DELTA, witness))
    if command == "end_turn" and kind == "TURN_ADVANCED":
        turns = re.fullmatch(r"turn=([0-9]{1,10})->([0-9]{1,10})", witness)
        return bool(turns and int(turns[1]) < int(turns[2]) < 2**31)
    if command == "exchange_card" and kind == "EXCHANGE_CARD_VERIFIED":
        exchange = re.fullmatch(r"exchange cardId=[1-9][0-9]* discard=([0-9]{1,10})->([0-9]{1,10})"
                                r"(?: discardOnly=(?:True|False))? replacementObserved=(?:True|False)", witness)
        return bool(exchange and int(exchange[1]) == int(exchange[2]) + 1)
    if command == "select_modal_skill":
        if kind == "MODAL_CHOICE_ADVANCED_NATIVE_WINDOW":
            return bool(re.fullmatch(r"modalChoice=\S+ closedWindow=\S+ nextWindow=\S+", witness))
        return kind == "MODAL_CHOICE_VERIFIED" and bool(re.fullmatch(
            r"modalClosed=True|modalNewSession=\S+->\S+@[0-9]+|modalOptionConsumed=\S+ session=\S+@[0-9]+", witness))
    return False


def _valid_cleared_exit(body, state, command, kind, summary):
    if (state.get("inBattle") is not False or type(state.get("battleEnded")) is not bool
            or state.get("victoryRewardReady", False) is not False or state.get("waveRewardReady", False) is not False
            or state.get("battleTerminal") is not None or state.get("status", "outside") != "outside"):
        return False
    surface = state.get("stageBossVictorySurface")
    if surface == "field":
        return (kind in _FIELD_VICTORIES and body.get("modalType") is None
                and (kind != "STAGE_BOSS_VICTORY_HANDOFF" or state["battleEnded"])
                and _field_victory_witness(kind, command, summary))
    # Only ordinary bosses publish stageBossVictorySurface. A reset reader
    # reports outside/false/false for scripted and cached action exits.
    if (surface is not None or state["battleEnded"] or state.get("status") != "outside"
            or body.get("executionStage") != "COMPLETED"):
        return False
    if kind in _SCRIPTED_EXITS:
        return _field_victory_witness(kind, command, summary)
    return (body.get("status") == "SUCCEEDED" and body.get("modalType") is None
            and _cached_exit_witness(command, kind, summary))


def _settled_victory(result, v, state):
    """Require the action witness when the next poll, but not the receipt, has lost the ID."""
    if (not isinstance(state, dict) or not isinstance(v, dict) or not state.get("battleId")
            or state.get("inBattle") is not False or state.get("battleEnded") is not True
            or state.get("battleTerminal") is not None or state.get("waveRewardReady") is True):
        return False
    kind, summary = v.get("evidenceType"), v.get("diffSummary")
    command = result.get("commandType")
    if kind in _SCRIPTED_EXITS or kind == "STAGE_BOSS_VICTORY_HANDOFF":
        return _field_victory_witness(kind, command, summary, state.get("stageBossVictorySurface"))
    if (state.get("victoryRewardReady") is not True or state.get("status") != "ended"
            or not isinstance(summary, str) or result.get("status") != "SUCCEEDED"):
        return False
    if command == "wait_turn":
        return _valid_wait_evidence(kind, state, summary)
    if command == "use_battle_item":
        return kind in _BATTLE_ITEM_EVIDENCE and bool(re.fullmatch(
            r"battle_item_consumed source=\S+ slot=[0-9]+ key=.+ battle_ended_or_exited status=ended", summary))
    reward = "victory_reward_ready battle=" + state["battleId"]
    if command == "end_turn":
        return kind == "END_TURN_VICTORY_REWARD_READY" and summary == reward
    if command not in ("play_card", "use_fixed_ability") or not summary.endswith(" " + reward):
        return False
    witness = summary[:-(len(reward) + 1)]
    if kind != ("PLAY_CARD_VICTORY_REWARD_READY" if command == "play_card" else "FIXED_ABILITY_USED"):
        return False
    return (witness == command + " nativeWitness=BOUND_SKILL_USED nativeVictory=True"
            or bool(re.fullmatch(_CARD_DELTA + _CARD_WITNESS if command == "play_card" else _FIXED_DELTA, witness)))


def _valid_wait_evidence(kind, state, summary):
    # CommandSettlement emits the action witness in diffSummary for victory surfaces.
    if kind in _SCRIPTED_VICTORY_EVIDENCE:
        return isinstance(summary, str) and summary.endswith(" actionWitness=WAIT_TURN_USED")
    surface = state.get("stageBossVictorySurface")
    reward = state.get("victoryRewardReady")
    ended = state.get("battleEnded")
    if kind == "STAGE_BOSS_VICTORY_HANDOFF" or reward is True:
        return (ended is True and state.get("inBattle") is False
                and kind == ("WAIT_TURN_USED" if reward is True else "STAGE_BOSS_VICTORY_HANDOFF")
                and summary == f"WAIT_TURN_USED nativeVictory=True surface={surface or ''}")
    if kind != "WAIT_TURN_USED":
        return True
    if surface is not None or reward is not None and reward is not False:
        return False
    if state.get("waveRewardReady") is True:
        return (type(state.get("battleWave")) is int and state["battleWave"] == 1
                and ended is True and summary == "WAIT_TURN_USED first_wave_reward_ready")
    return (ended is None or ended is False) and state.get("inBattle", True) is True


def _settlement_result(body, command, fingerprint, battle_id, modal, http_status, session, submitted_version,
                       payload_hash):
    v = body.get("verification")
    v = v if isinstance(v, dict) else {}
    kind = v.get("evidenceType")
    status = body.get("status")
    partial = kind == "FACTORED_PARTIAL_EFFECT" and command == "gift_item_confirm"
    response_type = body.get("commandType")
    endgame_command = (command in _ENDGAME_WORLD_EVIDENCE or
                       isinstance(response_type, str) and response_type in _ENDGAME_WORLD_EVIDENCE)
    master_input = command in ("overworld_interact_nearby", "overworld_move_direction")
    phase = v.get("lifecyclePhase")
    missing_master_evidence = master_input and (
        not isinstance(kind, str) or not kind.strip()
        or isinstance(phase, str) and phase in _ENDGAME_WORLD_KINDS and phase != kind)
    endgame_world = status in KNOWN_TERMINAL_OK_STATUSES and (
        endgame_command or missing_master_evidence or isinstance(kind, str) and kind in _ENDGAME_WORLD_KINDS and (
            kind not in ("CAMP_FACILITY_REACHED", "LOCOMOTION_CAMP_EXIT_ADVANCED")
        )
    )
    endgame_reject = endgame_command and status in KNOWN_TERMINAL_REJECT_STATUSES
    turn_modal = (isinstance(kind, str) and kind in _TURN_MODAL_EVIDENCE.values()
                  or status == "SUCCEEDED_AWAITING_MODAL_CHOICE" and "wait_turn" in (command, response_type)
                  and kind not in _SCRIPTED_VICTORY_EVIDENCE)
    phoenix = kind == PHOENIX_DONT_ACT or body.get("errorCode") == PHOENIX_DONT_ACT
    wait_evidence = command == "wait_turn" and kind in _DIRECT_SETTLEMENT_EVIDENCE["wait_turn"]
    upgrade = (command == "char_stat_level_up"
               or isinstance(kind, str) and (kind in _UPGRADE_FOLLOW_UP or kind in _LEVEL_UP_CHOICES)
               or isinstance(phase, str) and phase in _UPGRADE_PHASES
               or command == "world_cancel_ui" and isinstance(v.get("provenFacts"), list)
               and "ui_closed:PassiveUnlock" in v["provenFacts"])
    button = command in _BUTTON_TRANSITIONS or kind in _BUTTON_TRANSITIONS.values() or phase in _BUTTON_TRANSITIONS.values()
    resume = "TEMP_SAVE_RESUMED" in (kind, phase)
    transition = (resume or command in _WORLD_TRANSITIONS
                  or isinstance(response_type, str) and response_type in _WORLD_TRANSITIONS)
    if response_type == SELECT and kind == "DRAW_NATIVE_STATE":
        transition = False  # Continue to the bound Draw verifier.
    direct = (status in KNOWN_TERMINAL_OK_STATUSES and
              (command in _DIRECT_SETTLEMENT_EVIDENCE or upgrade or button or transition or
               isinstance(response_type, str) and response_type in _DIRECT_SETTLEMENT_EVIDENCE))
    # Legacy v1 hash-only store calls have no session or sequence to bind a receipt window.
    if (command == response_type == "store_buy_item" and session is None
            and isinstance(submitted_version, str) and submitted_version.startswith("::")
            and type(body.get("protocolVersion")) is int and body["protocolVersion"] == 1
            and status == "SUCCEEDED" and not any(k in body for k in
                ("verification", "worldSnapshot", "snapshot", "requestFingerprint", "executionStage"))):
        return None
    if command == "gift_item_confirm" and status == "OUTCOME_UNKNOWN" and kind != "FACTORED_PARTIAL_EFFECT" and body.get("errorCode") == "GIFT_CLAIM_UNVERIFIED":
        return ClassifiedResult(ResultClassification.UNKNOWN, "GIFT_CLAIM_UNVERIFIED", "GIFT_CLAIM_UNVERIFIED", body.get("commandId"))
    if not (phoenix or wait_evidence or endgame_world or endgame_reject or type(kind) is str and kind in _SETTLEMENT_PHASES or partial or direct or turn_modal
            or kind in (_REWARD_PARTIAL_INVENTORY_FULL, "ANVIL_RELIC_DELIVERED")
            or kind in _FIELD_VICTORIES and status in KNOWN_TERMINAL_OK_STATUSES
            or v.get("lifecyclePhase") in _SETTLEMENT_PHASES.values()
            or any(v.get(k) is not None for k in ("handoff", "battleTerminal", "giftClaim"))
            or "gift_item_confirm" in (command, body.get("commandType")) and (status in KNOWN_TERMINAL_OK_STATUSES or
                status in KNOWN_TERMINAL_REJECT_STATUSES and body.get("executionStage") not in ("NOT_STARTED", "VALIDATING"))):
        return None
    cid = body.get("commandId")
    invalid = ClassifiedResult(ResultClassification.UNKNOWN, "INVALID_SETTLEMENT_RECEIPT",
                               "INVALID_SETTLEMENT_RECEIPT", cid, 502, "Settlement evidence did not match the request.")
    if (kind == "ANVIL_RELIC_DELIVERED" and command not in ("reward_claim_all", "reward_claim_item")
            or kind in (*_FIELD_VICTORIES, *_SCRIPTED_EXITS) and command not in _DEFEAT_WITNESSES):
        return invalid
    if phoenix:
        snapshot = body.get("snapshot")
        state = snapshot.get("state") if isinstance(snapshot, dict) else None
        # History lookups wrap the original 409 in HTTP 200.
        if not (http_status in (409, 200) and status == "FAILED" and body.get("ok") is False
                and body.get("sessionId", session) == session
                and command == response_type and command in ("play_card", "use_fixed_ability")
                and kind == body.get("errorCode") == PHOENIX_DONT_ACT
                and body.get("executionStage") == "COMPLETED" and body.get("retryable") is False
                and body.get("retryRequiresNewCommandId") is False
                and fingerprint and fingerprint == body.get("requestFingerprint")
                and v.get("accepted") is True and v.get("executed") is True and v.get("effectObserved") is False
                and all(v.get(k) is None for k in ("battleTerminal", "handoff", "giftClaim", "lifecyclePhase"))
                and battle_id and isinstance(state, dict) and state.get("battleId") == battle_id
                and _settlement_window(body, v, True, session, submitted_version, battle_id)):
            return invalid
        return None  # Shared SAFE_STOP classification.
    if wait_evidence and status not in KNOWN_TERMINAL_OK_STATUSES:
        return invalid
    if endgame_reject:
        if (command != response_type or not fingerprint or fingerprint != body.get("requestFingerprint")
                or body.get("ok") is not False):
            return invalid
        return None
    if not (fingerprint and fingerprint == body.get("requestFingerprint") and body.get("commandType") == command
            and v.get("accepted") is True and v.get("executed") is True):
        return invalid
    if kind not in (*_SETTLEMENT_PHASES, "FACTORED_PARTIAL_EFFECT") and any(
            v.get(k) is not None for k in ("handoff", "battleTerminal", "giftClaim")):
        return invalid
    if direct and not isinstance(kind, str):
        return invalid
    if direct and (upgrade or button or transition):
        if (http_status != 200 or body.get("executionStage") != "COMPLETED" or "errorCode" not in body
                or v.get("effectObserved") is not True or v.get("openQuestions") not in (None, [])
                or any(v.get(k) is not None for k in ("handoff", "battleTerminal", "giftClaim", "partyMp", "draw"))
                or not _settlement_window(body, v, False, session, submitted_version)):
            return invalid
        if button:
            if status != "SUCCEEDED" or body.get("modalType") is not None or not _valid_button_transition(command, v):
                return invalid
        elif upgrade:
            if not _valid_upgrade_result(body, command, v):
                return invalid
        elif (status != "SUCCEEDED" or body.get("modalType") is not None or phase != kind
              or not (kind in _WORLD_TRANSITIONS.get(command, ())
                      or command == "overworld_move_direction" and resume)):
            return invalid
        return ClassifiedResult(ResultClassification.TERMINAL_OK, status, None, cid)
    # The anvil's claim-all route shares the single-relic transition contract.
    anvil_all = command == "reward_claim_all" and kind == "ANVIL_RELIC_DELIVERED"
    if direct and command in _WORLD_DELIVERY and kind != _REWARD_PARTIAL_INVENTORY_FULL and not anvil_all:
        kinds, phase = _WORLD_DELIVERY[command]
        if (kind not in kinds or v.get("lifecyclePhase") != phase
                or status != "SUCCEEDED" or body.get("modalType") is not None
                or body.get("executionStage") != "COMPLETED" or "errorCode" not in body
                or v.get("effectObserved") is not True or v.get("openQuestions") not in (None, [])
                or not _settlement_window(body, v, False, session, submitted_version)):
            return invalid
        return ClassifiedResult(ResultClassification.TERMINAL_OK, status, None, cid)
    if direct and command in _STAGE_ROUTE_PHASES:
        if (not isinstance(kind, str) or kind not in _STAGE_ROUTE_PHASES[command]
                or v.get("lifecyclePhase") != _STAGE_ROUTE_PHASES[command][kind]
                or body.get("modalType") != ("DialogueUI" if kind == "CAMP_EXIT_DIALOGUE_READY" else None)
                or status != "SUCCEEDED" or http_status != 200 or body.get("ok") is not True
                or body.get("errorCode") is not None or v.get("effectObserved") is not True
                or not _settlement_window(body, v, False, session, submitted_version)):
            return invalid
        return ClassifiedResult(ResultClassification.TERMINAL_OK, status, None, cid)
    if endgame_world:
        if (kind not in _ENDGAME_WORLD_CONTRACTS.get(command, ()) or http_status != 200 or body.get("ok") is not True
                or "errorCode" not in body or body["errorCode"] is not None or body.get("executionStage") != "COMPLETED"
                or v.get("effectObserved") is not True or v.get("lifecyclePhase") != kind
                or v.get("openQuestions") not in (None, [])
                or any(v.get(key) is not None for key in ("handoff", "battleTerminal", "giftClaim", "partyMp", "draw"))
                or _world_version_sequence(submitted_version) is None
                or not _settlement_window(body, v, False, session, submitted_version)
                or not _endgame_world_surface(body["worldSnapshot"], kind, body.get("modalType"), status, payload_hash)):
            return invalid
        return ClassifiedResult(ResultClassification.TERMINAL_OK, status, None, cid)
    if command in _WORLD_ACTION_SETTLEMENT_EVIDENCE or kind == _REWARD_PARTIAL_INVENTORY_FULL or anvil_all:
        partial_full = kind == _REWARD_PARTIAL_INVENTORY_FULL
        facts = v.get("provenFacts")
        reversible = command == "pre_run_set_difficulty" or command in _TRAVEL_EVIDENCE or kind in ("ARK_BEDROOM_EXIT_SETTLED", "ARK_DEPARTURE_HALL_ENTERED")
        matches_command = (command == "reward_claim_all" if partial_full else
                           anvil_all or kind in _WORLD_ACTION_SETTLEMENT_EVIDENCE[command])
        if (not matches_command
                or http_status != 200 or status != "SUCCEEDED" or body.get("ok") is not True
                or "errorCode" not in body or body["errorCode"] is not None
                or v.get("effectObserved") is not True or v.get("lifecyclePhase") != kind
                or v.get("riskTier") != ("REVERSIBLE" if reversible else "IRREVERSIBLE")
                or v.get("retryPolicy") != ("REOBSERVE_AND_DECIDE" if reversible else "DO_NOT_RETRY_SAME_INTENT")
                or not facts or not _valid_receipt_entries(facts) or v.get("openQuestions") not in (None, [])
                or any(v.get(k) is not None for k in ("handoff", "battleTerminal", "giftClaim"))
                or (session is not None and not _settlement_window(body, v, False, session, submitted_version))):
            return invalid
        if command == "pre_run_set_difficulty":
            world = body.get("worldSnapshot")
            pre = world.get("preRun") if isinstance(world, dict) else None
            difficulty = pre.get("difficulty") if isinstance(pre, dict) else None
            if (not isinstance(difficulty, dict) or world.get("sceneMode") != "pre_run_char_select"
                    or difficulty.get("current") not in ("normal", "expert")
                    or payload_hash != normalize_payload_hash({"difficulty": difficulty["current"]})):
                return invalid
        if command in _TRAVEL_EVIDENCE and kind.endswith(("_BATTLE_STARTED", "_INTERACTION_OPENED")):
            world = body.get("worldSnapshot")
            if not isinstance(world, dict) or not _settlement_window(body, v, False, session, submitted_version):
                return invalid
            field = world.get("overworld")
            if field is not None and (not isinstance(field, dict) or field.get("fullMapOpen") is not False):
                return invalid
            scene = world.get("sceneMode")
            if (not isinstance(scene, str) or "scene:" + scene not in facts or "native_travel_executed" not in facts
                    or body.get("executionStage") != "COMPLETED"):
                return invalid
            if kind.endswith("_BATTLE_STARTED"):
                if scene != "battle":
                    return invalid
            else:
                actions = world.get("availableWorldActions")
                if (scene not in _TRAVEL_INTERACTIONS or world.get("decisionReadiness") != "READY"
                        or not isinstance(actions, list) or not any(isinstance(a, dict) and a.get("enabled") is True
                            and isinstance(a.get("commandType"), str) and a["commandType"] for a in actions)):
                    return invalid
        if partial_full:
            snapshot = body.get("worldSnapshot")
            reward = snapshot.get("rewardDetail") if isinstance(snapshot, dict) else None
            if (not isinstance(reward, dict) or snapshot.get("sceneMode") != "reward"
                    or type(snapshot.get("inventoryFreeSlots")) is not int or snapshot["inventoryFreeSlots"] != 0
                    or type(reward.get("itemCount")) is not int or reward["itemCount"] <= 0
                    or not _valid_remainder(facts, reward["itemCount"])):
                return invalid
        elif command == "camp_item_select":
            if (not _settlement_window(body, v, False, session, submitted_version)
                    or body.get("modalType") is not None
                    or not _valid_camp_consumption(body["worldSnapshot"], facts)):
                return invalid
        elif kind == "ANVIL_RELIC_DELIVERED":
            if (not _settlement_window(body, v, False, session, submitted_version)
                    or sorted(facts) != ["exact_selected_relic_delivered", "reward_slot_cleared"]):
                return invalid
        elif not kind.startswith("ARK_") and kind not in facts:
            return invalid
        return ClassifiedResult(ResultClassification.TERMINAL_OK, status, None, cid)
    if turn_modal or direct and kind in _DIRECT_SETTLEMENT_EVIDENCE[command]:
        snapshot = body.get("snapshot")
        state = snapshot.get("state") if isinstance(snapshot, dict) else None
        # A cleared encounter ID cannot prove continuity. Require the native
        # field transition and the bound command's own witness in its place.
        world = command in _HANDOFF_COMMANDS or command == "dialogue_advance"
        field_exit = not world and isinstance(state, dict) and "battleId" in state and state["battleId"] is None
        if kind in _FIELD_VICTORIES and battle_id and (not isinstance(state, dict) or "battleId" not in state):
            return invalid
        if field_exit:
            if (not battle_id or not session
                    or not _valid_cleared_exit(body, state, command, kind, v.get("diffSummary"))):
                return invalid
        elif command == "wait_turn":
            if (not session or not battle_id or not isinstance(state, dict) or state.get("battleId") != battle_id
                    or not _valid_wait_evidence(kind, state, v.get("diffSummary"))):
                return invalid
        if kind == "EXCHANGE_CARD_CRIMSON_CHOICE" and (
                status != "SUCCEEDED_AWAITING_MODAL_CHOICE" or body.get("modalType") != "SelectSkillList"):
            return invalid
        battle_modal = turn_modal or (status == "SUCCEEDED_AWAITING_MODAL_CHOICE"
                                     and (command in _DEFEAT_WITNESSES or command in ("select_modal_skill", "exchange_card"))
                                     and kind not in _SCRIPTED_VICTORY_EVIDENCE
                                     and command not in ("end_turn", "wait_turn"))
        scripted_modal = ("UnlockWindow" if kind == _KING_UNLOCK_PENDING else
                          "reward" if kind == "FORGOTTEN_KING_REWARD_READY" else None)
        modal_ready = battle_modal or scripted_modal is not None
        if not battle_modal and body.get("modalType") != scripted_modal:
            return invalid
        if kind == _KING_UNLOCK_PENDING:
            snapshot = body.get("snapshot")
            state, readiness = (snapshot.get("state"), snapshot.get("actionReadiness")) if isinstance(snapshot, dict) else (None, None)
            if (not isinstance(state, dict) or not battle_id or state.get("battleId") != battle_id
                    or state.get("inBattle") is not True or not isinstance(readiness, dict)
                    or readiness.get("ready") is not False or readiness.get("blockingUiOpen") is not True
                    or readiness.get("reason") != "BATTLE_UNLOCK_CONFIRMATION_PENDING"
                    or readiness.get("modalType") != scripted_modal
                    or not _settlement_window(body, v, True, session, submitted_version, battle_id)):
                return invalid
        if not field_exit and (kind in _BATTLE_ITEM_EVIDENCE or kind in ("STAGE_BOSS_VICTORY_HANDOFF", "FIRST_WAVE_ACTION_OBSERVED")):
            if (not isinstance(state, dict) or not battle_id or state.get("battleId") != battle_id
                    or kind not in _BATTLE_ITEM_EVIDENCE and status != "SUCCEEDED"):
                return invalid
            if kind == "FIRST_WAVE_ACTION_OBSERVED":
                wave = state.get("battleWave")
                if type(wave) is not int or not (
                    wave == 1 and state.get("waveRewardReady") is True and state.get("battleEnded") is True
                    or wave == 2 and (state.get("waveRewardReady") is None or state["waveRewardReady"] is False)
                ):
                    return invalid
            if kind == "STAGE_BOSS_VICTORY_HANDOFF" and (
                    state.get("battleEnded") is not True or state.get("inBattle") is not False
                    or state.get("victoryRewardReady") is True
                    or state.get("stageBossVictorySurface") not in ("unlock", "dialogue", "field")):
                return invalid
        if not world and not field_exit and battle_id is not None and (session is not None or "snapshot" in body):
            if (not isinstance(state, dict) or not battle_id
                    or ("battleId" in state or "executionStage" in body) and state.get("battleId") != battle_id):
                return invalid
        lifecycle = "CHAR_STAT_CLOSED" if command in _HANDOFF_COMMANDS else None
        if command == "dialogue_advance":
            lifecycle = v.get("lifecyclePhase")
            if lifecycle not in ("DIALOGUE_ADVANCED", "DIALOGUE_CLOSED"):
                return invalid
        if (http_status == 200 and body.get("ok") is True and "errorCode" in body and body["errorCode"] is None
                and v.get("effectObserved") is True and v.get("lifecyclePhase") == lifecycle
                and v.get("openQuestions") in (None, [])
                and all(v.get(k) is None for k in ("handoff", "battleTerminal", "giftClaim"))
                and (session is None or _settlement_window(body, v, not world, session, submitted_version, battle_id))
                and (not turn_modal or kind == _TURN_MODAL_EVIDENCE.get(command))
                and (not battle_modal or _ready_battle_modal_receipt(body, battle_id))
                and (command not in _HANDOFF_COMMANDS or (v.get("riskTier") == "REVERSIBLE" and v.get("retryPolicy") == "REOBSERVE_AND_DECIDE"
                                   and v.get("provenFacts") in (["CHAR_STAT_CLOSED"], ["ui_closed:CharStatV4"])
                                   and body.get("modalType") is None
                                   and (not isinstance(body.get("worldSnapshot"), dict)
                                        or body["worldSnapshot"].get("sceneMode") != "char_stat")))
                and status == ("SUCCEEDED_AWAITING_MODAL_CHOICE" if modal_ready else "SUCCEEDED")):
            return ClassifiedResult(ResultClassification.TERMINAL_OK, status, None, cid)
        return invalid
    def nonempty(value):
        return type(value) is str and bool(value.strip())
    def integer(value, minimum):
        return type(value) is int and value >= minimum
    if not partial and not (type(kind) is str and kind in _SETTLEMENT_PHASES and v.get("lifecyclePhase") == _SETTLEMENT_PHASES[kind]
            and http_status == 200 and status == "SUCCEEDED" and body.get("ok") is True
            and "errorCode" in body and body["errorCode"] is None and v.get("effectObserved") is True):
        return invalid
    required = {"BATTLE_DEFEAT_SETTLED": "battleTerminal", "GIFT_ITEMS_CLAIMED": "giftClaim",
                "WORLD_SETTLED_HANDOFF": "handoff", "FACTORED_PARTIAL_EFFECT": "giftClaim"}
    if type(kind) is not str or [k for k in ("battleTerminal", "giftClaim", "handoff") if v.get(k) is not None] != [required.get(kind)]:
        return invalid
    if kind == "BATTLE_DEFEAT_SETTLED":
        t = v.get("battleTerminal")
        # Take() binds the native commit, not BattleEndBool. After destruction
        # the reader can legitimately report outside with both flags false.
        valid = (isinstance(t, dict) and command in _DEFEAT_WITNESSES and t.get("actionEvidenceType") == _DEFEAT_WITNESSES[command]
                 and t.get("commandId") == cid and t.get("requestFingerprint") == fingerprint and t.get("sessionId") == session
                 and _settlement_window(body, v, True, session, submitted_version, battle_id)
                 and body.get("modalType") is None
                 and body["snapshot"]["state"].get("battleTerminal", t) == t
                 and v.get("diffSummary", t.get("outcome")) == t.get("outcome")
                 and body["snapshot"]["state"].get("battleId") in (None, "", battle_id)
                 and body["snapshot"]["state"].get("victoryRewardReady") is not True
                 and nonempty(battle_id) and t.get("sourceBattleId") == battle_id and integer(t.get("sourceTurn"), 0)
                 and integer(t.get("triggerSeq"), v["beforeSequence"] + 1)
                 and integer(t.get("terminalSeq"), t["triggerSeq"] + 1) and t["terminalSeq"] <= v["afterSequence"]
                 and integer(t.get("nativeEndType"), 1) and (t["nativeEndType"], t.get("outcome")) in
                 ((1, "DEFEAT_GAME_OVER"), (2, "DEFEAT_NO_GAME_OVER")))
    elif kind == "WORLD_SETTLED_HANDOFF":
        h = v.get("handoff")
        valid = (command in _HANDOFF_COMMANDS and isinstance(h, dict)
                 and _settlement_window(body, v, False, session, submitted_version)
                 and all(nonempty(h.get(k)) for k in ("sourceToken", "destinationToken", "destinationKind"))
                 and h["sourceToken"].startswith(session + "/charstat/")
                 and h["destinationToken"].startswith(session + "/")
                 and h["sourceToken"] != h["destinationToken"] and integer(h.get("stableFrames"), 2)
                 and h.get("saveBindingMatched") is True and h.get("conservationComplete") is True
                 and integer(h.get("unexpectedDeltaCount"), 0) and h["unexpectedDeltaCount"] == 0
                 and v.get("riskTier") == "REVERSIBLE" and v.get("retryPolicy") == "REOBSERVE_AND_DECIDE"
                 and _valid_receipt_entries(v.get("provenFacts"))
                 and {"source_closed", "destination_stable", "protected_ledgers_unchanged"} <= set(v["provenFacts"])
                 and v.get("openQuestions") == [])
    else:
        g = v.get("giftClaim")
        valid = (command == "gift_item_confirm" and isinstance(g, dict) and nonempty(modal) and g.get("modalSessionId") == modal
                 and integer(g.get("expectedCount"), 1) and integer(g.get("creditedCount"), 1)
                 and type(g.get("windowClosed")) is bool
                 and type(g.get("exactDeltaMatched")) is bool and v.get("riskTier") == "IRREVERSIBLE"
                 and v.get("retryPolicy") == "DO_NOT_RETRY_SAME_INTENT")
        if partial:
            if (valid and v.get("lifecyclePhase") == "GIFT_CLAIM_UNVERIFIED" and status == "OUTCOME_UNKNOWN" and body.get("ok") is False and body.get("errorCode") == "GIFT_CLAIM_UNVERIFIED"
                    and v.get("effectObserved") is False and _valid_receipt_entries(v.get("provenFacts")) and v["provenFacts"]
                    and _valid_receipt_entries(v.get("openQuestions")) and v["openQuestions"]):
                return ClassifiedResult(ResultClassification.SAFE_STOP, f"PARTIAL_EFFECT_CONFIRMED:{cid}:{command}",
                                        "GIFT_CLAIM_UNVERIFIED", cid)
            return invalid
        valid = (valid and g["exactDeltaMatched"] and g["windowClosed"] and g["expectedCount"] == g["creditedCount"]
                 and _settlement_window(body, v, False, session, submitted_version))
    return ClassifiedResult(ResultClassification.TERMINAL_OK, status, None, cid) if valid else invalid


def _valid_receipt_entries(entries: Any) -> bool:
    return isinstance(entries, list) and all(type(entry) is str and entry.strip() for entry in entries)
