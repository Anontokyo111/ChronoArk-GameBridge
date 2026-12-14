"""Bind native action evidence to the submitted request and observed game session."""

import hashlib
from typing import Any

from .outcomes import (
    ClassifiedResult, KNOWN_TERMINAL_OK_STATUSES, KNOWN_TERMINAL_REJECT_STATUSES,
    ResultClassification,
)
from .requests import _world_version_sequence, normalize_payload_hash


_SETTLEMENT_PHASES = {
    "WORLD_SETTLED_HANDOFF": "SETTLED_HANDOFF",
    "BATTLE_DEFEAT_SETTLED": "BATTLE_TERMINAL",
    "GIFT_ITEMS_CLAIMED": "GIFT_CLAIM_SETTLED",
}
_DEFEAT_WITNESSES = {
    "end_turn": "TURN_END_ENTERED_ENEMY_TURN",
    "use_battle_item": "BOUND_ITEM_CONSUMED",
    "play_card": "BOUND_SKILL_USED",
    "use_fixed_ability": "BOUND_SKILL_USED",
}
_HANDOFF_COMMANDS = ("char_stat_close", "close_char_stat")
_KING_UNLOCK_PENDING = "FORGOTTEN_KING_UNLOCK_CONFIRMATION_PENDING"
_SCRIPTED_VICTORY_EVIDENCE = (
    "AZAR_PHASE_DIALOGUE_READY", "AZAR_NEXT_PHASE_READY", "AZAR_BATTLE_VICTORY",
    "PROGRAM_MASTER_BATTLE_VICTORY",
    "FORGOTTEN_KING_REWARD_READY", "FORGOTTEN_KING_VICTORY_DIALOGUE_READY",
    "FORGOTTEN_KING_CREDITS_READY", "STANDARD_RUN_CLEAR", _KING_UNLOCK_PENDING,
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
_DIRECT_SETTLEMENT_EVIDENCE = {
    "select_modal_skill": ("MODAL_CHOICE_VERIFIED", "MODAL_CHOICE_ADVANCED_NATIVE_WINDOW"),
    "exchange_card": ("EXCHANGE_CARD_VERIFIED", "EXCHANGE_CARD_ORACLE_CHOICE", "EXCHANGE_CARD_CRIMSON_CHOICE"),
    "dialogue_advance": ("DIALOGUE_PROGRESSED",),
    "end_turn": ("TURN_END_ENTERED_ENEMY_TURN", "TURN_ADVANCED", "END_TURN_VICTORY_REWARD_READY", "END_TURN_MODAL_CHOICE_READY"),
    "play_card": ("PLAY_CARD_REMOVED", "PLAY_CARD_VICTORY_REWARD_READY", "BOUND_SKILL_USED"),
    "use_fixed_ability": ("FIXED_ABILITY_USED",),
    "use_battle_item": ("BATTLE_CONSUMABLE_USED", "BATTLE_POTION_USED", "BATTLE_ACTIVE_ITEM_USED"),
    **dict.fromkeys(_HANDOFF_COMMANDS, ("CHAR_STAT_CLOSED",)),
    **_WORLD_ACTION_SETTLEMENT_EVIDENCE,
    **{cmd: tuple(phases) for cmd, phases in _STAGE_ROUTE_PHASES.items()},
}
for _command in _DEFEAT_WITNESSES:
    _DIRECT_SETTLEMENT_EVIDENCE[_command] += _SCRIPTED_VICTORY_EVIDENCE + (
        "STAGE_BOSS_VICTORY_HANDOFF", "FIRST_WAVE_ACTION_OBSERVED",
    )

_TURN_MODAL_EVIDENCE = {
    "end_turn": "END_TURN_MODAL_CHOICE_READY",
    "wait_turn": "WAIT_TURN_MODAL_CHOICE_READY",
}


def _settlement_fingerprint(req, *, journal=False):
    # Mirror BridgeProtocol.ComputeRequestFingerprint for the settlement command vocabulary.
    if not journal and req.action_type not in (*_DIRECT_SETTLEMENT_EVIDENCE,
                               *_ENDGAME_WORLD_EVIDENCE, *_SHARED_ENDGAME_WORLD_EVIDENCE, *_STAGE_ROUTE_PHASES,
                               "gift_item_confirm", "wait_turn", "reward_claim_all"):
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


def _settlement_window(body, v, battle, session, submitted_version):
    if not isinstance(session, str) or not session or not isinstance(submitted_version, str):
        return False
    _, _, rest = submitted_version.partition(":")
    submitted_seq, _, submitted_hash = rest.partition(":")
    if not submitted_seq.isascii() or not submitted_seq.isdecimal() or not submitted_hash:
        return False
    snapshot = body.get("snapshot" if battle else "worldSnapshot")
    if battle and isinstance(snapshot, dict):
        snapshot = snapshot.get("state")
    before, after = v.get("beforeSequence"), v.get("afterSequence")
    return (isinstance(snapshot, dict) and snapshot.get("sessionId") == session
            and type(before) is int and type(after) is int and int(submitted_seq) <= before < after
            and v.get("beforeStateHash") == submitted_hash
            and type(snapshot.get("sequence")) is int and snapshot["sequence"] == after
            and isinstance(snapshot.get("stateHash"), str) and snapshot["stateHash"]
            and snapshot["stateHash"] != "hash_err" and v.get("afterStateHash") == snapshot["stateHash"])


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
            and overworld.get("stageKey") == run_stage and overworld.get("worldX") is not None
            and overworld.get("worldY") is not None and snapshot.get("decisionReadiness") == "READY"
            and any(isinstance(action, dict) and action.get("enabled") is True
                    and action.get("commandType") in ("ui_click_button", "dialogue_advance", "dialogue_choose")
                    for action in snapshot.get("availableWorldActions") or [])):
        destination = True
    camp_dialogue = visible_dialogue and run_stage in ("Stage3_Camp", "Stage4_Camp")
    approach = payload_hash is not None and payload_hash != normalize_payload_hash({})

    if evidence == "MASTER_PORTAL_DIALOGUE_READY":
        return not approach and camp_dialogue and modal == "dialogue" and status == "SUCCEEDED_AWAITING_MODAL_CHOICE"
    if evidence == "PROGRAM_MASTER_BATTLE_STARTED":
        return run_stage == "MasterMap2" and scene == "battle" and modal is None and status == "SUCCEEDED"
    if evidence == "PROGRAM_MASTER_STORY_STARTED":
        return run_stage == "MasterMap2" and (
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
    missing_master_evidence = master_input and not v
    endgame_world = status in KNOWN_TERMINAL_OK_STATUSES and (
        endgame_command or missing_master_evidence or isinstance(kind, str) and kind in _ENDGAME_WORLD_KINDS and (
            kind not in ("CAMP_FACILITY_REACHED", "LOCOMOTION_CAMP_EXIT_ADVANCED")
        )
    )
    endgame_reject = endgame_command and status in KNOWN_TERMINAL_REJECT_STATUSES
    turn_modal = (isinstance(kind, str) and kind in _TURN_MODAL_EVIDENCE.values()
                  or status == "SUCCEEDED_AWAITING_MODAL_CHOICE" and "wait_turn" in (command, response_type))
    direct = (status in KNOWN_TERMINAL_OK_STATUSES and
              (command in _DIRECT_SETTLEMENT_EVIDENCE or
               isinstance(response_type, str) and response_type in _DIRECT_SETTLEMENT_EVIDENCE))
    if command == "gift_item_confirm" and status == "OUTCOME_UNKNOWN" and kind != "FACTORED_PARTIAL_EFFECT" and body.get("errorCode") == "GIFT_CLAIM_UNVERIFIED":
        return ClassifiedResult(ResultClassification.UNKNOWN, "GIFT_CLAIM_UNVERIFIED", "GIFT_CLAIM_UNVERIFIED", body.get("commandId"))
    if not (endgame_world or endgame_reject or type(kind) is str and kind in _SETTLEMENT_PHASES or partial or direct or turn_modal
            or kind == _REWARD_PARTIAL_INVENTORY_FULL
            or v.get("lifecyclePhase") in _SETTLEMENT_PHASES.values()
            or any(v.get(k) is not None for k in ("handoff", "battleTerminal", "giftClaim"))
            or "gift_item_confirm" in (command, body.get("commandType")) and (status in KNOWN_TERMINAL_OK_STATUSES or
                status in KNOWN_TERMINAL_REJECT_STATUSES and body.get("executionStage") not in ("NOT_STARTED", "VALIDATING"))):
        return None
    cid = body.get("commandId")
    invalid = ClassifiedResult(ResultClassification.UNKNOWN, "INVALID_SETTLEMENT_RECEIPT",
                               "INVALID_SETTLEMENT_RECEIPT", cid, 502, "Settlement evidence did not match the request.")
    if endgame_reject:
        if (command != response_type or not fingerprint or fingerprint != body.get("requestFingerprint")
                or body.get("ok") is not False):
            return invalid
        return None
    if not (fingerprint and fingerprint == body.get("requestFingerprint") and body.get("commandType") == command
            and v.get("accepted") is True and v.get("executed") is True):
        return invalid
    if direct and command in _STAGE_ROUTE_PHASES:
        if (not isinstance(kind, str) or kind not in _STAGE_ROUTE_PHASES[command]
                or v.get("lifecyclePhase") != _STAGE_ROUTE_PHASES[command][kind]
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
    if command in _WORLD_ACTION_SETTLEMENT_EVIDENCE or kind == _REWARD_PARTIAL_INVENTORY_FULL:
        partial_full = kind == _REWARD_PARTIAL_INVENTORY_FULL
        facts = v.get("provenFacts")
        reversible = command == "pre_run_set_difficulty" or command in _TRAVEL_EVIDENCE or kind in ("ARK_BEDROOM_EXIT_SETTLED", "ARK_DEPARTURE_HALL_ENTERED")
        matches_command = command == "reward_claim_all" if partial_full else kind in _WORLD_ACTION_SETTLEMENT_EVIDENCE[command]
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
                    or kind not in facts or "inventory_free_slots:0" not in facts
                    or not any(fact.startswith("remaining:") for fact in facts)):
                return invalid
        elif command == "camp_item_select":
            world = body.get("worldSnapshot")
            panel = world.get("campItems") if isinstance(world, dict) else None
            if (not _settlement_window(body, v, False, session, submitted_version)
                    or world.get("sceneMode") != "modal_popup" or world.get("activeUiType") != "UI_Camp"
                    or not isinstance(panel, dict) or not isinstance(panel.get("modalSessionId"), str)
                    or not panel["modalSessionId"] or not isinstance(panel.get("targets"), list)
                    or "camp_item_consumed:1" not in facts or "camp_panel_reopened" not in facts):
                return invalid
        elif not kind.startswith("ARK_") and kind != "ANVIL_RELIC_DELIVERED" and kind not in facts:
            return invalid
        return ClassifiedResult(ResultClassification.TERMINAL_OK, status, None, cid)
    if turn_modal or direct and kind in _DIRECT_SETTLEMENT_EVIDENCE[command]:
        if kind == "EXCHANGE_CARD_CRIMSON_CHOICE" and (
                status != "SUCCEEDED_AWAITING_MODAL_CHOICE" or body.get("modalType") != "SelectSkillList"):
            return invalid
        battle_modal = turn_modal or (status == "SUCCEEDED_AWAITING_MODAL_CHOICE"
                                     and (command in _DEFEAT_WITNESSES or command in ("select_modal_skill", "exchange_card"))
                                     and kind not in _SCRIPTED_VICTORY_EVIDENCE
                                     and command != "end_turn")
        scripted_modal = ("UnlockWindow" if kind == _KING_UNLOCK_PENDING else
                          "reward" if kind == "FORGOTTEN_KING_REWARD_READY" else None)
        modal_ready = battle_modal or scripted_modal is not None
        if scripted_modal is not None and body.get("modalType") != scripted_modal:
            return invalid
        if kind == _KING_UNLOCK_PENDING:
            snapshot = body.get("snapshot")
            state, readiness = (snapshot.get("state"), snapshot.get("actionReadiness")) if isinstance(snapshot, dict) else (None, None)
            if (not isinstance(state, dict) or not battle_id or state.get("battleId") != battle_id
                    or state.get("inBattle") is not True or not isinstance(readiness, dict)
                    or readiness.get("ready") is not False or readiness.get("blockingUiOpen") is not True
                    or readiness.get("reason") != "BATTLE_UNLOCK_CONFIRMATION_PENDING"
                    or readiness.get("modalType") != scripted_modal
                    or not _settlement_window(body, v, True, session, submitted_version)):
                return invalid
        if kind in ("STAGE_BOSS_VICTORY_HANDOFF", "FIRST_WAVE_ACTION_OBSERVED"):
            snapshot = body.get("snapshot")
            state = snapshot.get("state") if isinstance(snapshot, dict) else None
            if (not isinstance(state, dict) or not battle_id or state.get("battleId") != battle_id
                    or status != "SUCCEEDED"):
                return invalid
            if kind == "STAGE_BOSS_VICTORY_HANDOFF" and (
                    state.get("battleEnded") is not True or state.get("inBattle") is not False
                    or state.get("victoryRewardReady") is True
                    or state.get("stageBossVictorySurface") not in ("unlock", "dialogue", "field")):
                return invalid
        world = command in _HANDOFF_COMMANDS or command == "dialogue_advance"
        lifecycle = "CHAR_STAT_CLOSED" if command in _HANDOFF_COMMANDS else None
        if command == "dialogue_advance":
            lifecycle = v.get("lifecyclePhase")
            if lifecycle not in ("DIALOGUE_ADVANCED", "DIALOGUE_CLOSED"):
                return invalid
        if (http_status == 200 and body.get("ok") is True and "errorCode" in body and body["errorCode"] is None
                and v.get("effectObserved") is True and v.get("lifecyclePhase") == lifecycle
                and v.get("openQuestions") in (None, [])
                and all(v.get(k) is None for k in ("handoff", "battleTerminal", "giftClaim"))
                and (session is None or _settlement_window(body, v, not world, session, submitted_version))
                and (not turn_modal or kind == _TURN_MODAL_EVIDENCE.get(command))
                and (not battle_modal or _ready_battle_modal_receipt(body, battle_id))
                and (command not in _HANDOFF_COMMANDS or (v.get("riskTier") == "REVERSIBLE" and v.get("retryPolicy") == "REOBSERVE_AND_DECIDE"
                                   and _valid_receipt_entries(v.get("provenFacts")) and lifecycle in v["provenFacts"]))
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
        valid = (isinstance(t, dict) and command in _DEFEAT_WITNESSES and t.get("actionEvidenceType") == _DEFEAT_WITNESSES[command]
                 and t.get("commandId") == cid and t.get("requestFingerprint") == fingerprint and t.get("sessionId") == session
                 and _settlement_window(body, v, True, session, submitted_version)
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
        valid = valid and g["exactDeltaMatched"] and g["windowClosed"] and g["expectedCount"] == g["creditedCount"]
    return ClassifiedResult(ResultClassification.TERMINAL_OK, status, None, cid) if valid else invalid


def _valid_receipt_entries(entries: Any) -> bool:
    return isinstance(entries, list) and all(type(entry) is str and entry.strip() for entry in entries)
