"""将原生只读快照投影为面向模型的决策视图。"""

from copy import deepcopy
import re
from typing import Any, Dict


VIEW_VERSION = 1

BATTLE_FIELD_GUIDE = {
    "buffs.category": "pain 为痛苦，interference 为干扰，weakening 为弱化。",
    "waveRewardReady": "第一场战斗的奖励已打开。",
    "healingGauge": "绿色治疗条上限（原生 Recovery）。请与 hp 和 cantHeal 一起读取。",
    "nextCastSpeed": "该敌人公开队列中的最小倒计时。10 表示界面的 9+，null 表示无可确认的倒计时。",
}

_RECEIPT_FIELDS = (
    "schemaVersion", "protocolVersion", "modVersion", "gameBuild", "sessionId",
    "sequence", "stateHash", "battleId",
)
_WORLD_MODAL_FIELDS = (
    "title", "keepPlaying", "saveSelect", "modeSelect", "preRun", "starterSkills", "camp",
    "campRecruit", "campAnvil", "bloodyMist", "relicDisplay", "charStat", "activeReward", "rewardDetail",
    "activeStore", "storeDetail", "activeEvent", "fieldEventSelect", "selectButtons",
    "useNecklace", "endingChoice", "endingCredits",
    "giftItemWindow", "passiveUnlock", "selectItem", "itemIdentification", "midasScroll", "campItems", "selectSkill", "enforce", "enforceResult", "dialogue", "runResult", "fallbackButtons",
)
_WORLD_MODAL_ITEM_FIELDS = {
    "selectItem": "items",
    "rewardDetail": "items",
    "storeDetail": "items",
    "campAnvil": "materials",
    "activeEvent": "eventInventory",
}
_TILE_FIELDS = (
    "x", "y", "tileType", "distance", "open", "walkable", "reachable", "cursed",
    "isBossTile", "isTeleportTile", "hasInteractable", "interactableName",
    "interactableUsed", "guardedByMonster", "requiresKey",
)
_ACTOR_FIELDS = ("id", "name", "hp", "healingGauge", "cantHeal", "maxHP")
_BATTLE_ACTION_FAMILIES = {
    "cards": ("play_card", ("cardInstanceId",)),
    "swaps": ("exchange_card", ("cardInstanceId",)),
    "fixedAbilities": ("use_fixed_ability", ("actorId",)),
    "battleItems": ("use_battle_item", ("itemSource", "itemIndex")),
}


def compact_view(raw: Dict[str, Any]) -> Dict[str, Any]:
    """接收 /world-snapshot 或 /decision-snapshot 的 JSON 响应体。"""
    if not isinstance(raw, dict):
        raise ValueError("快照必须是 JSON 对象")
    # 调用方可安全缓存视图，输入和输出之间不共享可变对象。
    raw = deepcopy(raw)
    if isinstance(raw.get("state"), dict):
        kind = "battle"
        state = raw["state"]
    elif "sceneMode" in raw or "availableWorldActions" in raw:
        kind = "world"
        state = raw
    else:
        raise ValueError("无法识别快照类型")

    receipt = {key: raw[key] for key in _RECEIPT_FIELDS if key in raw}
    receipt.update({key: state[key] for key in _RECEIPT_FIELDS if key in state and key not in receipt})
    receipt.update(
        expectedBattleId=state.get("battleId") if kind == "battle" else None,
        expectedSequence=state.get("sequence"),
        expectedStateHash=state.get("stateHash"),
    )
    view = {
        "viewVersion": VIEW_VERSION,
        "kind": kind,
        "receipt": receipt,
        "readiness": None,
        "safety": raw.get("writeProtection"),
        "world": None,
        "map": None,
        "economy": None,
        "party": None,
        "inventory": None,
        "battle": None,
        "modal": None,
        "actions": None,
    }
    if kind == "world":
        _fill_world(view, raw)
    else:
        _fill_battle(view, raw)
    return view


def _fill_world(view: Dict[str, Any], raw: Dict[str, Any]) -> None:
    readiness_fields = ("activeUiType", "nonCombatActionsSupported", "decisionReadiness", "unreadableDecisionReason")
    view["readiness"] = {key: raw.pop(key) for key in readiness_fields if key in raw}
    view["modal"] = {
        key: raw.pop(key) for key in _WORLD_MODAL_FIELDS if key in raw and raw[key] is not None
    }
    modal = view["modal"]
    for key, fields in (
        ("useNecklace", ("canSubmit", "eligibleInventorySlots")),
        ("endingCredits", ("endingType",)),
        ("runResult", ("endingType", "outcome", "stageText", "deadCountText", "goldText",
                       "playTimeText", "message", "canContinue")),
    ):
        panel = modal.get(key)
        if isinstance(panel, dict):
            modal[key] = {field: panel[field] for field in fields if field in panel}
    necklace = modal.get("useNecklace")
    if isinstance(necklace, dict):
        necklace["eligibleInventorySlots"] = [
            index for index in necklace.get("eligibleInventorySlots") or []
            if type(index) is int and index >= 0
        ]
    if isinstance(modal.get("endingChoice"), list):
        modal["endingChoice"] = [
            {k: row[k] for k in ("index", "label", "interactable") if k in row}
            for row in modal["endingChoice"] if isinstance(row, dict)
        ]
    pre_run = modal.get("preRun")
    if isinstance(pre_run, dict) and isinstance(pre_run.get("difficulty"), dict):
        difficulty = pre_run["difficulty"]
        pre_run["difficulty"] = {key: difficulty.get(key) for key in ("current", "label", "available", "canChange")}
    if isinstance(pre_run, dict) and isinstance(pre_run.get("characters"), list):
        for row in pre_run["characters"]:
            if isinstance(row, dict) and row.get("locked") is True:
                for key in ("role", "passiveName", "passiveDescription", "summary"):
                    row.pop(key, None)
    starter = modal.get("starterSkills")
    if isinstance(starter, dict):
        modal["starterSkills"] = {k: starter[k] for k in ("characterName",) if k in starter}
        modal["starterSkills"]["options"] = [
            {k: row[k] for k in ("name", "selected", "description", "costText") if k in row}
            for row in starter.get("options") or [] if isinstance(row, dict)
        ]
    mist = modal.get("bloodyMist")
    if isinstance(mist, dict):
        modal["bloodyMist"] = {k: mist[k] for k in (
            "phase", "targetLevel", "levelText", "advantage", "penalty", "canApply", "canContinue",
        ) if k in mist and mist[k] is not None}
    gift = modal.get("giftItemWindow")
    if isinstance(gift, dict):
        public = {k: gift[k] for k in ("modalSessionId", "mode", "prompt", "canConfirm", "rewardDestination") if k in gift}
        public["entries"] = [{k: row[k] for k in ("index", "displayName", "icon") if k in row}
                             for row in gift.get("entries") or [] if isinstance(row, dict)]
        view["modal"] = modal = {"giftItemWindow": public}
        raw["availableWorldActions"] = [
            action for action in raw.get("availableWorldActions") or []
            if public.get("canConfirm") is True and isinstance(public.get("modalSessionId"), str)
            and isinstance(action, dict) and action.get("commandType") == "gift_item_confirm"
            and action.get("payload") == {"modalSessionId": public["modalSessionId"]}
        ]
    for modal_key, private_slots in (
        ("campAnvil", ("materialInstances", "eligibleInventoryInstances")),
        ("selectItem", ("itemInstances",)),
    ):
        panel = modal.get(modal_key)
        if isinstance(panel, dict):
            for key in private_slots:
                panel.pop(key, None)
    for key, item_key in _WORLD_MODAL_ITEM_FIELDS.items():
        _mark_unknown_item_descriptions((modal.get(key) or {}).get(item_key))
    for key in ("activeReward", "activeStore"):
        _mark_unknown_item_descriptions(modal.get(key))
    for key in ("inventory", "activeItems", "relics"):
        _mark_unknown_item_descriptions(raw.get(key))
    for member in raw.get("party") or []:
        if isinstance(member, dict):
            _mark_unknown_item_descriptions(member.get("equips"))

    for key in ("economy", "party", "inventory"):
        view[key] = raw.pop(key, None)

    map_state = raw.pop("overworld", None)
    moves, world_actions = _compact_moves(raw.pop("availableWorldActions", None))
    if raw.get("sceneMode") == "select_skill" and (
            view["readiness"].get("decisionReadiness") == "UNREADABLE_DECISION"
            or not _complete_modal(modal.get("selectSkill"))):
        # Draw binds a separate purchase and candidate set, independent of the generic selector.
        draw_fields = {"drawOperationId", "drawCandidateSetId", "drawCandidateId", "drawVersion"}
        world_actions = [a for a in world_actions or [] if isinstance(a, dict)
                         and a.get("commandType") == "world_select_skill"
                         and set(a.get("payload") or {}) == draw_fields
                         and (view["safety"] or {}).get("drawWriteBlocked") is True]
    view["actions"] = {"world": world_actions, "moves": moves}
    if map_state is not None:
        for key, fields in (
            ("endgameCamp", ("necklaceAltarVisible", "masterPortalReady")),
            ("unknownSpace", ("specialShopVisible", "entranceVisible", "visibleChests")),
        ):
            panel = map_state.get(key)
            if isinstance(panel, dict):
                map_state[key] = {field: panel[field] for field in fields if field in panel}
        markers = map_state.get("mapPreviewMarkers")
        if isinstance(markers, list):
            fields = ("x", "y", "mapIcon")
            if markers:
                map_state["mapPreviewMarkers"] = _as_table([
                    {k: marker[k] for k in fields if k in marker}
                    for marker in markers if isinstance(marker, dict)
                ], fields)
            else:
                map_state.pop("mapPreviewMarkers")
        tiles = map_state.get("visibleTiles")
        if isinstance(tiles, list):
            for tile in tiles:
                chest = tile.get("sanctuaryChest") if isinstance(tile, dict) else None
                if isinstance(chest, dict):
                    tile["sanctuaryChest"] = {k: chest[k] for k in ("requiresKey", "canOpen") if k in chest}
            fields = _TILE_FIELDS
            if any(isinstance(tile, dict) and tile.get("sanctuaryChest") is not None for tile in tiles):
                fields += ("sanctuaryChest",)
            map_state["visibleTiles"] = _as_table(tiles, fields)
    view["map"] = map_state
    excluded = {*_RECEIPT_FIELDS, *_WORLD_MODAL_FIELDS, "timestamp", "writeProtection"}
    view["world"] = {key: value for key, value in raw.items() if key not in excluded and value is not None}


def _complete_modal(modal):
    return (isinstance(modal, dict) and modal.get("optionsComplete") is True
            and modal.get("unreadableOptionCount", 0) == 0)


def _mark_unknown_item_descriptions(items: Any) -> None:
    for item in items or []:
        if not isinstance(item, dict):
            continue
        description = item.get("description")
        if not isinstance(description, str) or not description.strip():
            item["description"] = None
            item["descriptionStatus"] = "UNKNOWN"


def _as_table(records: list, leading_fields: tuple = ()) -> Dict[str, Any]:
    fields = dict.fromkeys(leading_fields)
    for record in records:
        if isinstance(record, dict):
            fields.update(dict.fromkeys(record))
    columns = list(fields)
    return {
        "columns": columns,
        "rows": [[record.get(key) for key in columns] if isinstance(record, dict) else None for record in records],
    }


def _compact_moves(actions: Any) -> Any:
    """将普通移动的重复模板折叠为坐标。特殊或额外约束的动作原样保留。"""
    if actions is None:
        return None, None
    coordinates = []
    other_actions = []
    for action in actions:
        payload = action.get("payload") if isinstance(action, dict) else None
        if (
            isinstance(payload, dict) and set(payload) == {"x", "y"}
            and all(type(value) is int for value in payload.values())
            and action.get("commandType") == "overworld_move_tile"
            and action.get("enabled") is True and action.get("blockedReason") is None
            and set(action) <= {"commandType", "payload", "enabled", "blockedReason", "label", "description"}
            and isinstance(action.get("label"), str)
            and isinstance(action.get("description"), str)
            and action["label"] in {
                f"Walk to ({payload['x']},{payload['y']}) {tile_type}"
                for tile_type in ("Tile", "NormalTile", "Road", "DebugRoad", "Start", "DemoEvent_Start")
            }
            and re.fullmatch(
                r"Continuously walk via physics along revealed path to tile \(movementMode=walk_path, dist=[0-9]+\)",
                action["description"],
            )
        ):
            coordinates.append([payload["x"], payload["y"]])
        else:
            other_actions.append(action)
    moves = {"commandType": "overworld_move_tile", "payloadColumns": ["x", "y"], "enabled": True,
             "coordinates": coordinates} if coordinates else None
    return moves, other_actions


def _fill_battle(view: Dict[str, Any], raw: Dict[str, Any]) -> None:
    state = raw["state"]
    view["readiness"] = raw.get("actionReadiness")
    battle = {key: value for key, value in state.items() if key not in {*_RECEIPT_FIELDS, "timestamp"}}
    # 敌方队列只给出公开倒计时。最小值可以并列，缺失值也可能影响顺序。
    for enemy in battle.get("enemies") or []:
        if not isinstance(enemy, dict):
            continue
        queue = enemy.get("queuedActions")
        if isinstance(queue, list):
            # Replays from older Bridge versions can still contain internal countdowns.
            public_queue = []
            for entry in queue:
                speed = entry.get("castSpeed") if isinstance(entry, dict) else None
                if type(speed) is int and speed >= 900000:
                    continue
                if type(speed) is int:
                    entry["castSpeed"] = min(10, max(0, speed))
                    if speed >= 10:
                        entry["castSpeedDisplay"] = "9+"
                public_queue.append(entry)
            enemy["queuedActions"] = public_queue
            speeds = [entry.get("castSpeed") for entry in public_queue if isinstance(entry, dict)]
            enemy["nextCastSpeed"] = (
                min(speeds) if speeds and len(speeds) == len(public_queue) and all(type(speed) is int for speed in speeds)
                else None
            )
            if enemy["nextCastSpeed"] == 10:
                enemy["nextCastSpeedDisplay"] = "9+"
    view["modal"] = raw.get("modalSelection")
    actions = raw.get("availableActions")
    swaps = battle.pop("swapCandidates", None)
    if isinstance(swaps, list) and (actions is None or isinstance(actions, dict)):
        if actions is None:
            actions = {}
        actions.setdefault("swaps", swaps)
    view["actions"] = _battle_actions(actions, battle, view["modal"], view["receipt"])
    for key in ("allies", "enemies"):
        if isinstance(battle.get(key), list):
            for actor in battle[key]:
                if isinstance(actor, dict) and isinstance(actor.get("buffs"), list):
                    actor["buffs"] = [
                        {k: row[k] for k in ("name", "stacks", "debuff", "category")
                         if k in row and (k != "category" or row[k] in ("pain", "interference", "weakening"))}
                        for row in actor["buffs"] if isinstance(row, dict)
                        and not row.get("hidden") and not row.get("masked")
                    ]
            battle[key] = _as_table(battle[key], _ACTOR_FIELDS)
    if isinstance(battle.get("hand"), list):
        battle["hand"] = _as_table(battle["hand"])
    deck = battle.get("deck")
    if isinstance(deck, dict) and isinstance(deck.get("remainingCards"), list):
        deck["remainingCards"] = _as_table(deck["remainingCards"])
    view["battle"] = battle


def _omit_repeated_columns(
    candidates: list, sources: dict, candidate_id: str, repeated_fields: tuple, inherit_absent: bool = False,
) -> list:
    """完整匹配时省略重复显示列，引用仍使用服务端实例 ID。"""
    matched = [sources.get(row.get(candidate_id)) if isinstance(row, dict) else None for row in candidates]
    omitted = []
    for field in repeated_fields:
        if candidates and all(
            native is not None and field in native
            and (candidate[field] == native[field] if field in candidate else inherit_absent)
            for candidate, native in zip(candidates, matched)
        ):
            for candidate in candidates:
                candidate.pop(field, None)
            omitted.append(field)
    return omitted


def _battle_actions(actions: Any, battle: dict, modal: Any, receipt: dict) -> Any:
    if not isinstance(actions, dict):
        return actions
    for key in ("battleId", "sequence", "stateHash"):
        if key in receipt and actions.get(key) == receipt[key]:
            actions.pop(key, None)

    hand = {card["instanceId"]: card for card in battle.get("hand") or []
            if isinstance(card, dict) and card.get("instanceId") is not None}
    inventory = battle.get("battleItems") or {}
    for source in ("active", "inventory"):
        _mark_unknown_item_descriptions(inventory.get(source))
    items = {item["instanceId"]: item for source in ("active", "inventory") for item in inventory.get(source) or []
             if isinstance(item, dict) and item.get("instanceId") is not None}
    target_overrides = {}
    for group, (command_type, fields) in _BATTLE_ACTION_FAMILIES.items():
        candidates = actions.get(group)
        if isinstance(candidates, list):
            from_hand = group in ("cards", "swaps")
            from_inventory = group == "battleItems"
            inherited = []
            if from_hand:
                inherited = _omit_repeated_columns(
                    candidates, hand, "cardInstanceId", ("handIndex", "key", "name", "owner", "displayedCost", "masked"),
                    inherit_absent=group == "swaps",
                )
            elif from_inventory:
                _mark_unknown_item_descriptions(candidates)
                inherited = _omit_repeated_columns(
                    candidates, items, "instanceId", ("key", "name", "description", "descriptionStatus", "identified", "kind"),
                )
            table = {
                "commandType": command_type,
                "payloadColumns": list(fields),
                **_as_table(candidates, fields),
            }
            if inherited:
                table["displayFrom"] = {
                    "path": "battle.hand" if from_hand else "battle.battleItems",
                    "rowId": "cardInstanceId" if from_hand else "instanceId",
                    "sourceId": "instanceId",
                    "fields": inherited,
                }
            actions[group] = table
            if group in ("cards", "battleItems") and any(
                    c and c.get("targetMode") == "single_hand_card" for c in candidates):
                field = "targetCardInstanceId" if group == "cards" else "cardInstanceId"
                table["targetModePayloadFields"] = {"single_hand_card": field}
                target_overrides[command_type] = table["targetModePayloadFields"]
    # Preserve legacy defaults. Command-specific fields take precedence.
    actions["targetModePayloadFields"] = {"single_char": "targetActorId", "single_hand_card": "cardInstanceId"}
    if target_overrides:
        actions["targetModePayloadFieldOverridesByCommand"] = target_overrides

    for key, command_type in (("canWait", "wait_turn"), ("canEndTurn", "end_turn")):
        if actions.get(key) is True:
            actions[command_type] = {"commandType": command_type, "payload": {}}

    if not _complete_modal(modal):
        actions.pop("modalActions", None)
        actions.pop("modalCancel", None)
    elif modal.get("modalSessionId") and type(modal.get("modalRevision")) is int:
        binding = {key: modal[key] for key in ("modalSessionId", "modalRevision")}
        for option in actions.get("modalActions") or []:
            if isinstance(option, dict) and option.get("optionId") and option.get("interactable") is True:
                option["commandType"] = "select_modal_skill"
                option["payload"] = dict(binding, modalOptionId=option["optionId"])
                if type(option.get("optionIndex")) is int:
                    option["payload"]["modalOptionIndex"] = option["optionIndex"]
        if modal.get("canCancel") is True:
            actions["modalCancel"] = {"commandType": "select_modal_skill", "payload": dict(binding, modalCancel=True)}
    return actions
