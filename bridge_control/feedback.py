"""Advisory messages only. Never grant control, submit, or change a receipt."""
import re

if __package__:
    from .outcomes import PHOENIX_DONT_ACT
    from .results import is_human_control_rejection
else:  # package_companion.py also ships this file alone for older Connect versions.
    PHOENIX_DONT_ACT = "PHOENIX_DONT_ACT"

_PATH_CODES = ("BLOCKED_BY_COLLISION", "BLOCKED_BY_WALL", "PATH_BLOCKED_BY_COLLISION", "LOCOMOTION_BLOCKED")
ARK_PASSAGE_NOT_INVOKED = "ARK_PASSAGE_NOT_INVOKED"

# Short public copy is deliberately independent of game, mod and exception text.
MESSAGES = {
    "phoenix": ("凤凰拒绝行动，可能已扣费。请核对手牌和费用，勿重试。",
                "Phoenix refused the skill. Do not retry. Ask the player to check the hand, AP and cooldowns, then confirm via tools/resolve_unknown.py."),
    "inventory": ("背包满了，可接管整理后交还。", "Explain the space needed. Recheck inventory and remaining rewards after handback."),
    "partial": ("奖励只领了一部分，背包满了。可接管整理。", "请勿重复一键领取。整理后刷新画面，核对已领取物品和剩余奖励。"),
    "path": ("前面走不通，可接管绕开障碍后交还。", "请先查看可通行的路线。手动绕行后，重新核对位置和打开的窗口。"),
    "modal": ("有窗口挡住操作，请接管查看后交还。", "Inspect the foreground window. Ask the player before making any irreversible choice."),
    "refresh": ("画面变了，我会先重新查看。", "Read bridge_health and a full bridge_observe without since. Discard old choices."),
    "inspect": ("说明暂时看不到，可接管后悬停查看。", "Use visible information only. If necessary ask the player to take control and inspect this option."),
    "manual": ("这一步需要你接管处理，完成后请交还。", "Explain the blocked step in chat. Wait for player takeover and handback, then read health and a full view."),
    "grant": ("请先核对存档，再按 F8、F9 授权。", "Ask the player to check the intended slot before granting control. Do not switch saves."),
    "human": ("现在由你操作，我会等你交还。", "Read only. Wait for handback, then read health and a full view."),
    "connection": ("暂时连不上游戏，请检查游戏和连接。", "Check bridge_health before a fresh view. Never repeat a write on connection loss."),
    "session": ("游戏会话有变化，请先核对存档。", "Stop writes. Verify bridge_health, session and slot. Do not carry over old actions."),
    "unknown": ("上一步结果待核实，请勿重复操作。", "Stop writes. Use bridge_result with the original ID, then bridge_reconcile for pending actions in the same session. Never replay."),
    "blocked": ("自动操作已暂停，请在会话里核对原因。", "Explain the block in chat. Check health and original receipt. Do not bypass the stop or repeat the action."),
}


def guidance(kind, code, command_id=None, command_type=None):
    text, step = MESSAGES[kind]
    info = dict(kind=kind, playerMessage=text, nextStep=step, code=code, autoRetry=False)
    if command_id:
        info["commandId"] = command_id
    if command_type:
        info["commandType"] = command_type
    return info


def tool_help(message):
    for token, kind in (
        ("HUMAN_CONTROL", "human"), ("PLAYER_GRANT_REQUIRED", "grant"),
        ("SAVE_SLOT", "session"), ("Session", "session"), ("session", "session"), ("identity mismatch", "blocked"),
        ("command ID", "blocked"), ("pending action", "blocked"),
        ("unavailable", "connection"), ("STALE_", "refresh"), ("revision", "refresh"),
        ("state binding", "refresh"), ("Control changed", "refresh"), ("ACTION_NOT_ADVERTISED", "refresh"),
        ("Not available for autonomous play", "manual"), ("Observe the current scene", "refresh"),
    ):
        if token in message:
            return kind
    return "blocked"


def explain(message, kind=None):
    kind = kind or tool_help(message)
    text, step = MESSAGES[kind]
    return f"{message} GB_HELP[{kind}] {text} {step}"


def rejection_key(body, session, command_id, command_type):
    """Only a strongly bound, pre-execution rejection may stand in for a success on handback."""
    if not __package__ or not isinstance(body, dict) or not session or not command_id or not command_type:
        return None
    fingerprint = body.get("requestFingerprint")
    if body.get("errorCode") == "HUMAN_CONTROL":
        if is_human_control_rejection(body, session, command_id, command_type):
            return session, command_id, command_type, fingerprint, "HUMAN_CONTROL"
        return None
    if (body.get("status") != "REJECTED" or body.get("ok") is not False
            or body.get("commandId") != command_id or body.get("commandType") != command_type
            or not isinstance(fingerprint, str) or not fingerprint.strip()
            or body.get("executionStage") not in ("VALIDATING", "NOT_STARTED")):
        return None
    world = body.get("worldSnapshot")
    battle = body.get("snapshot")
    if body.get("sessionId", session) != session:
        return None
    snapshots = [s for s in (world, battle.get("state") if isinstance(battle, dict) else None) if s is not None]
    if not snapshots or any(not isinstance(s, dict) or s.get("sessionId") != session for s in snapshots):
        return None
    ver = body.get("verification")
    if ver is None and body["executionStage"] == "VALIDATING":
        # Native world validation rejects before producing a verification DTO.
        ver = dict(accepted=False, executed=False, effectObserved=False)
    if not isinstance(ver, dict) or not all(ver.get(k) is False for k in ("accepted", "executed", "effectObserved")):
        return None
    phase = ver.get("lifecyclePhase")
    # The approach may have moved the player. Only the native passage call was not started.
    if phase and not (phase == ARK_PASSAGE_NOT_INVOKED and body["executionStage"] == "NOT_STARTED"
                      and command_type in ("field_interact_object", "overworld_interact_nearby")
                      and world is not None and battle is None):
        return None
    if any(ver.get(k) for k in ("provenFacts", "openQuestions", "compensationAttempted",
                                "compensationVerified", "evidenceType", "draw",
                                "partyMp", "giftClaim", "battleTerminal", "handoff")):
        return None
    code = body.get("errorCode")
    if not isinstance(code, str) or not re.fullmatch("[A-Z][A-Z0-9_]{0,79}", code):
        return None
    key = session, command_id, command_type, fingerprint, code
    return key + (phase,) if phase else key


def receipt_help(body, state, command_id, command_type=None, *, verified_rejection=False, session=None):
    code = body.get("errorCode") or body.get("status") or "NO_RECEIPT"
    if state == "RECONCILIATION_REQUIRED" or body.get("status") == "OUTCOME_UNKNOWN":
        kind = "unknown"
    elif code == PHOENIX_DONT_ACT and body.get("status") == "FAILED" and body.get("ok") is False:
        kind = "phoenix"
    elif state != "AUTONOMOUS":
        kind = "blocked"
    elif body.get("ok") is True:
        ver = body.get("verification")
        if (command_type == "reward_claim_all" and body.get("status") == "SUCCEEDED" and isinstance(ver, dict)
                and ver.get("evidenceType") == "REWARD_PARTIAL_INVENTORY_FULL"
                and ver.get("effectObserved") is True):
            return guidance("partial", ver["evidenceType"], command_id, command_type)
        return None
    # Native movement can finish against a wall. This is advice only, never
    # evidence of a pre-execution rejection for handback.
    elif (code in _PATH_CODES and body.get("status") == "REJECTED" and body.get("ok") is False
          and body.get("executionStage") == "COMPLETED" and body.get("verification") is None
          and body.get("commandId") == command_id and body.get("commandType") == command_type
          and isinstance(body.get("requestFingerprint"), str) and body["requestFingerprint"].strip()
          and session and body.get("sessionId", session) == session
          and isinstance(body.get("worldSnapshot"), dict) and body["worldSnapshot"].get("sessionId") == session):
        kind = "path"
    elif verified_rejection and body.get("status") == "REJECTED":
        if code == "HUMAN_CONTROL":
            kind = "human"
        elif code in ("STALE_STATE", "STALE_MODAL_STATE", "STALE_MODAL_OPTION"):
            kind = "refresh"
        elif code == "INVENTORY_FULL":
            kind = "inventory"
        elif code in _PATH_CODES:
            kind = "path"
        elif code in ("INVENTORY_MODAL_ALREADY_OPEN", "LEARNING_MODAL_STILL_OPEN"):
            kind = "modal"
        else:
            kind = "manual"
    else:
        kind = "blocked"
    return guidance(kind, code, command_id, command_type)
