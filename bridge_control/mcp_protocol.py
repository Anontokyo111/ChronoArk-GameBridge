"""MCP wire projection and selectors. Never use the lossy wire view to authorize actions."""
from collections import Counter
import json

from bridge_control.policy import MCP_AUTO_ACTION_TYPES, NON_MCP_ACTION_TYPES
from playagent_runner import action_payloads


def encode(value):
    return json.dumps(value, ensure_ascii=False, separators=(",", ":"), sort_keys=True)


def records(table):
    for row in (table or {}).get("rows", []):
        if row is not None:
            yield dict(zip(table["columns"], row))


def candidates(view, guard):
    actions = view.get("actions") or {}
    labels = {(a["commandType"], encode(a["payload"])): a.get("label")
              for a in actions.get("world") or [] if isinstance(a, dict) and a.get("enabled") and "payload" in a}
    counts = Counter((command, label) for (command, _), label in labels.items())
    table = {}
    choices = []
    for command in sorted(MCP_AUTO_ACTION_TYPES):
        for payload in action_payloads(view, command):
            if guard.guard(command, payload, view):
                continue
            key = f"c{len(table)}"
            label = labels.get((command, encode(payload)))
            if label and counts[command, label] > 1:
                # Only expose public positional indices, never the hidden item/skill key.
                slots = [f"{k}={payload[k]}" for k in ("itemIndex", "equipSlot", "optionIndex", "slotIndex", "charIndex")
                         if type(payload.get(k)) is int]
                if slots:
                    label += " (" + ", ".join(slots) + ")"
            if command in ("play_card", "exchange_card", "use_fixed_ability"):
                label = ("#" + str(payload["cardInstanceId"]) if "cardInstanceId" in payload
                         else str(payload["actorId"]))
                if "targetCardInstanceId" in payload:
                    label += " → #" + str(payload["targetCardInstanceId"])
                if "targetActorId" in payload:
                    label += " → " + str(payload["targetActorId"])
            if not label:
                # Never render arbitrary bindings such as unidentified item keys.
                public = ("cardInstanceId", "targetCardInstanceId", "actorId", "targetActorId", "itemSource", "itemIndex",
                          "modalOptionId", "modalOptionIndex", "modalCancel", "x", "y", "direction",
                          "charIndex", "slotIndex", "optionIndex")
                label = " ".join(f"{k}={payload[k]}" for k in public if k in payload) or command
            table[key] = (command, payload, label)
            choices.append(dict(id=key, commandType=command, label=label))
    return table, choices


def step_context(view, table, command_type, payload):
    """Use only the visible choice label, never raw payloads or hidden item keys."""
    label = next((label for cmd, args, label in table.values()
                  if cmd == command_type and args == payload), command_type)
    world = view.get("world") or {}
    stage = (view.get("map") or {}).get("stageKey") or (world.get("runMeta") or {}).get("stageKey")
    scene = "battle" if view["kind"] == "battle" else world.get("sceneMode")
    scene = {"overworld": "大地图", "battle": "战斗", "camp": "营地", "dialogue": "对话",
             "select_skill": "选择技能", "reward": "奖励"}.get(scene, scene or "游戏")
    scene = f"{stage} {scene}" if stage else scene
    verb = {"play_card": "出牌", "exchange_card": "换牌", "camp_open": "打开营地",
            "end_turn": "结束回合", "use_fixed_ability": "使用固定技能",
            "overworld_move_tile": "移动", "use_inventory_item": "使用物品"}.get(command_type)
    if command_type == "use_inventory_item" and label.startswith("Use "):
        label = "使用" + label[4:].replace(" on ", " → ", 1)
    elif verb and (label == command_type or label.startswith("#") or "=" in label):
        label = verb if label == command_type else f"{verb} {label}"
    return dict(sceneLabel=scene, actionLabel=label, summary=f"{scene} · {label}", commandType=command_type)


# These rendered descriptions have no bridge_inspect binding. Keep the
# allowlist at the row level so nested inventories don't inherit it.
_PUBLIC_DESCRIPTIONS = {
    ("modal", "passiveUnlock"),
    ("modal", "starterSkills", "options"),
    ("modal", "fieldEventSelect", "options"),
    ("modal", "activeEvent"),
    ("modal", "activeEvent", "options"),
    ("modal", "activeEvent", "optionDetails"),
    ("modal", "enforce", "options"),
    ("modal", "SelectItemUI", "options"),
}


def _public_description(path, key, row):
    if (path[:1] != ("modal",) or row.get("masked") or row.get("hidden") or row.get("locked")
            or row.get("identified") is False or row.get("identificationStatus") not in (None, "IDENTIFIED")):
        return False
    if key == "passiveDescription":
        return path in (("modal", "preRun", "characters"), ("modal", "campRecruit", "characters"))
    # An identified reward, shop or event item is not an inventory slot.
    return key == "description" and (path in _PUBLIC_DESCRIPTIONS or row.get("identified") is True)


def _clean(value, path=()):
    if isinstance(value, dict):
        if path == ("modal",) and value.get("modalType") == "SelectItemUI":
            path += ("SelectItemUI",)
        if "columns" in value and "rows" in value:
            table = _table(list(records(value)), path)
            # Read-only consumers can still expand action tables by their original bindings.
            for field in ("commandType", "payloadColumns", "displayFrom", "targetModePayloadFields",
                          "targetModePayloadFieldOverridesByCommand"):
                if field in value:
                    table[field] = value[field]
            return table
        out = {}
        for key, item in value.items():
            if key.lower().endswith("description") and not _public_description(path, key, value):
                continue
            if key.lower().endswith("lore") or key in (
                    "skillKeys", "fixedAbilityKey", "storyGoalDesc", "icons", "displayFrom"):
                continue
            if key == "key" and value.get("name"):
                continue
            if key == "identificationStatus" and "identified" in value and item == (
                    "IDENTIFIED" if value["identified"] else "UNIDENTIFIED"):
                continue
            if key == "queuedActions" and isinstance(item, list):
                item = [{k: a[k] for k in ("castSpeed", "castSpeedDisplay") if k in a}
                        for a in item if isinstance(a, dict)]
            if key == "summary" and isinstance(item, str) and len(item) > 64:
                item = item[:63] + "…"
            if key == "payload":
                out[key] = item
                continue
            item = _clean(item, path + (key,))
            if item not in (None, "", [], {}):
                out[key] = item
        return out
    if isinstance(value, list):
        return [_clean(v, path) for v in value]
    return value


def _table(rows, path):
    rows = [_clean(row, path) for row in rows]
    columns = list(dict.fromkeys(k for row in rows for k in row))
    return dict(columns=columns, rows=[[row.get(k) for k in columns] for row in rows]) if columns else {}


def wire_view(view, choices):
    """Project the wire response and restrict the retained play-session view."""
    actions = view.get("actions") or {}
    data = _clean({k: v for k, v in view.items() if k != "actions"})
    for key in ("inventory", "party"):
        if view.get(key) and all(isinstance(row, dict) for row in view[key]):
            data[key] = _table(view[key], (key,))
    battle = data.get("battle")
    if battle and battle.get("hand"):
        modes = {r["cardInstanceId"]: r.get("targetMode") for r in records(actions.get("cards"))}
        hand = []
        for row in records(battle["hand"]):
            if row.get("masked"):
                row = {k: row[k] for k in ("masked", "instanceId", "handIndex") if k in row}
            else:
                if not row.get("targetMode"):
                    row["targetMode"] = modes.get(row.get("instanceId"))
                if not row.get("summary"):
                    row["summary"] = " ".join(f"{label}{row[k]}" for k, label in
                                             (("previewDamage", "伤"), ("previewHeal", "疗"))
                                             if k in row) or "inspect"
            hand.append(row)
        battle["hand"] = _table(hand, ("battle", "hand"))
    if choices is None:
        data["actions"] = _clean(actions, ("actions",))
    else:
        # bridge_choices and explicit payloads re-expand the retained view even
        # when no grant was active at observation time. Preserve the raw rows.
        if actions.get("world"):
            view["actions"] = dict(actions, world=[
                a for a in actions["world"] if isinstance(a, dict) and a.get("commandType") not in NON_MCP_ACTION_TYPES])
        data["actions"] = {"enabled": sorted({c["commandType"] for c in choices})}
        if "ready" in actions:
            data["actions"]["ready"] = actions["ready"]
    return data


def _bound_identity(command, match):
    if "targetActorId" in match and not (isinstance(match["targetActorId"], str) and match["targetActorId"].strip()):
        return False
    if "targetCardInstanceId" in match and not (
            type(match["targetCardInstanceId"]) is int and match["targetCardInstanceId"] > 0):
        return False
    if command in ("play_card", "exchange_card"):
        return type(match.get("cardInstanceId")) is int and match["cardInstanceId"] > 0
    if command == "use_fixed_ability":
        return isinstance(match.get("actorId"), str) and bool(match["actorId"].strip())
    if command == "use_battle_item":
        # A first-step slot is bound to the supplied revision. Follow-ups
        # additionally require the visible instance in resolve().
        return type(match.get("instanceId")) is int or (
            match.get("itemSource") in ("inventory", "active") and type(match.get("itemIndex")) is int)
    return True


def valid_selector(step, first):
    if first and set(step) == {"choice_id"}:
        return isinstance(step["choice_id"], str)
    if set(step) != {"command_type", "match"} or not isinstance(step["command_type"], str):
        return False
    match = step["match"]
    if (not isinstance(match, dict) or step["command_type"] not in MCP_AUTO_ACTION_TYPES
            or not _bound_identity(step["command_type"], match)):
        return False
    # A position alone never identifies a stable object across observations.
    return set(match) <= {"commandType"} or any(
        k != "commandType" and not k.lower().endswith("index") for k in match)


def visible_item(view, source, index):
    if type(index) is not int or index < 0 or source not in ("inventory", "active"):
        return None
    if view["kind"] == "battle":
        items = (view["battle"].get("battleItems") or {}).get(source)
        field = "itemIndex"
    else:
        items = view.get("inventory") if source == "inventory" else view["world"].get("activeItems")
        field = "index"
    rows = [r for r in items or [] if isinstance(r, dict) and type(r.get(field)) is int
            and r[field] == index and not r.get("hidden") and not r.get("masked")]
    return rows[0] if len(rows) == 1 else None


def resolve(table, step, view, *, follow_up):
    if "choice_id" in step:
        if follow_up:
            return None, "MISSING_IDENTITY"
        key = step["choice_id"]
        return (key, None) if key in table else (None, "UNKNOWN_CHOICE")
    match = step["match"]
    if not _bound_identity(step["command_type"], match):
        return None, "MISSING_IDENTITY"
    hits = []
    for key, (command, payload, label) in table.items():
        if command != step["command_type"]:
            continue
        fields = dict(payload, commandType=command, label=label)
        if "itemIndex" in payload and (follow_up or "instanceId" in match):
            if type(match.get("instanceId")) is not int:
                return None, "MISSING_IDENTITY"
            source = payload.get("itemSource", "inventory")
            item = visible_item(view, source, payload["itemIndex"])
            if not item or type(item.get("instanceId")) is not int:
                continue
            identity = item["instanceId"]
            if command == "use_battle_item" and any(
                    row.get("instanceId") not in (None, identity)
                    for row in records(view["actions"].get("battleItems"))
                    if row.get("itemSource") == source and row.get("itemIndex") == payload["itemIndex"]):
                continue
            # Match-only metadata. Never add it to the Core command payload.
            fields["instanceId"] = identity
        if all(k in fields and encode(fields[k]) == encode(v) for k, v in match.items()):
            # A unique remaining target is still a choice, even for a bound source.
            if command in ("play_card", "use_fixed_ability") and any(
                    k in payload and k not in match for k in ("targetActorId", "targetCardInstanceId")):
                return None, "MISSING_IDENTITY"
            hits.append(key)
    if len(hits) != 1:
        return None, "AMBIGUOUS_MATCH" if hits else "NO_MATCH"
    if set(match) <= {"commandType"} and table[hits[0]][1]:
        return None, "MISSING_IDENTITY"
    return hits[0], None


def interruption(view, table, dialogue):
    modal = view.get("modal") or {}
    line = modal.get("dialogue") or {}
    world = view.get("world") or {}
    readiness = view.get("readiness") or {}
    if dialogue and (world.get("sceneMode") != "dialogue" or world.get("inBattle")):
        return "DIALOGUE_ENDED"
    if (line.get("isChoice") or line.get("choices") or line.get("choicesUnreadable")
            or readiness.get("decisionReadiness") == "UNREADABLE_DECISION"
            or any(isinstance(a, dict) and a.get("commandType") == "dialogue_choose" for a in (view.get("actions") or {}).get("world") or [])):
        return "CHOICE"
    if (set(modal) - {"dialogue"} or readiness.get("blockingUiOpen") or readiness.get("modalType")
            or readiness.get("selectSkillModalOpen") or readiness.get("modalState") == "OPEN"
            or world.get("sceneMode") == "modal_popup" or world.get("modal")
            or world.get("choices") or world.get("modalSelection")
            or (view.get("actions") or {}).get("modalActions")):
        return "MODAL"
    if dialogue:
        allowed = (["dialogue_advance"], ["dialogue_advance", "dialogue_skip"])
        enabled = sorted(a.get("commandType") or "" for a in view["actions"].get("world") or []
                         if isinstance(a, dict) and a.get("enabled") is True)
        if (line.get("skipActive") or enabled not in allowed
                or sorted(c for c, _, _ in table.values()) not in allowed):
            return "NOT_PURE_DIALOGUE"
    return None
