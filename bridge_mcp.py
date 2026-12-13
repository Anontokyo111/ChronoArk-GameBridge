"""Slot-scoped stdio adapter. No arbitrary HTTP or gameplay submission tools."""
import argparse
import re
from contextlib import contextmanager
from threading import Lock
from typing import Literal, Optional

from mcp.server import MCPServer
from mcp.server.mcpserver.exceptions import ToolError
from mcp.types import ToolAnnotations

from agent_observation import ObservationCache, observation_scope
from bridge_client import GameBridgeClient, PROTOCOL_VERSION, compact_decision_view, inspect_visible
from governance import AUTO_ACTION_TYPES
from bridge_control.feedback import explain, guidance, receipt_help, rejection_key
from playagent_runner import RunConditions, action_payloads


def inspect_target(client, view, scope, native, **target):
    """Keep native failure evidence and use only a server-recommended passive fallback."""
    command = "inspect-" + scope.replace("_", "-")
    status, body = inspect_visible(client, view, command, native=native, **target)
    response = {"httpStatus": status, "tooltip": body}
    if status != 409 or body.get("errorCode") != "TOOLTIP_UNAVAILABLE":
        return response
    if native and "Omit view=native for passive inspection." in (body.get("message") or ""):
        code, passive = inspect_visible(client, view, command, native=False, **target)
        result = {"httpStatus": code, "tooltip": passive, "nativeAttempt": response}
        if code == 200 and passive.get("source") in ("base_description", "base_effects", "hand_preview"):
            result["tooltip"] = dict(passive, partial=True, nativeViewHint=None)
            result["nextStep"] = ("Native preview blocked. Do not retry on this observation. "
                                  "Treat unresolved tokens as unknown. Inspect a matching visible panel when available.")
        return result
    if scope == "hand" and (view.get("modal") or {}).get("modalType") == "SelectSkillList":
        response["nextStep"] = "Inspect the active options first. After selection observe again before inspecting the hand."
    return response


def create_server(port: int, play_slot: Optional[str] = None):
    if play_slot is not None and not re.fullmatch(r"Save[1-9][0-9]*", play_slot):
        raise ValueError("Expected SaveN, for example Save3")
    guard = RunConditions(allowed_save_slot=int(play_slot[4:]) - 1) if play_slot else None
    current = None
    last_rejection = None
    if not 1 <= port <= 65535:
        raise ValueError("Invalid GameBridge port")
    client = GameBridgeClient(f"http://127.0.0.1:{port}")
    client.play_slot = play_slot
    cache = ObservationCache()
    lock = Lock()
    server = MCPServer("ChronoArk GameBridge", instructions=(
        "Read health first. Use only player-visible observations. On HUMAN_CONTROL allow "
        "ordinary observation only. After handback request a full view. Never replay an "
        "OUTCOME_UNKNOWN action. Check its original receipt and refresh the view. "
        "On feedback or GB_HELP, explain the affected step and playerMessage in chat. "
        "Keep the connection open. For manual help wait for takeover and handback. "
        "Never repeat a write automatically."
    ))
    read = ToolAnnotations(readOnlyHint=True, destructiveHint=False, openWorldHint=False)

    @contextmanager
    def request():
        with lock:
            try:
                yield
            except ToolError as exc:
                raise ToolError(explain(str(exc))) from exc
            except (OSError, RuntimeError, ValueError) as exc:
                if client.governance.state.value == "RECONCILIATION_REQUIRED":
                    raise ToolError(explain("Check original command ID.", "unknown")) from exc
                raise ToolError(explain("Bridge unavailable. Check game and local port.")) from exc

    def pending_feedback(session_id, code):
        pending = next((p for p in client.governance.pending_unknown_commands.values()
                        if p.session_id and p.session_id == session_id), None)
        return guidance("unknown", code, pending.command_id if pending else None,
                        pending.command_type if pending else None)

    def health_now():
        nonlocal current
        health = client.health()
        if current and (health.get("humanControl") is not False
                        or current[1]["receipt"]["sessionId"] != health.get("sessionId")):
            current = None
        return health

    def check(session_id):
        health = health_now()
        if (not session_id or health.get("ok") is not True
                or health.get("protocolVersion") != PROTOCOL_VERSION
                or health.get("schemaVersion") != 1
                or health.get("sessionId") != session_id):
            raise ToolError("Session or protocol changed. Read bridge_health again.")

        return health

    def observed(session_id, revision, *, write=False):
        health = check(session_id)
        if health.get("humanControl") is not False:
            raise ToolError("HUMAN_CONTROL. Wait for handback and observe again.")
        if write and health.get("requiresPlayerGrant") and health.get("writeSlot") != play_slot:
            raise ToolError("PLAYER_GRANT_REQUIRED. Ask the player to load the intended save, press F8 and confirm with F9.")
        if not current or current[0] != revision:
            raise ToolError("Missing or stale revision. Observe again.")
        return current[1]

    @server.tool(annotations=read)
    def bridge_health() -> dict:
        """Get sessionId, protocolVersion, schemaVersion, inBattle humanControl and writeSlot. When requiresPlayerGrant is true, only the player can grant control with F8 then F9."""
        with request():
            gov = client.governance
            data = dict(health_now(), mcpPlaySlot=play_slot, governanceState=gov.state.value)
            if gov.state.value == "RECONCILIATION_REQUIRED":
                data["feedback"] = pending_feedback(data.get("sessionId"), "RECONCILIATION_REQUIRED")
            elif gov.state.value == "SAFE_STOP":
                data["feedback"] = guidance("blocked", gov.last_stop_reason)
            elif data.get("ok") is not True:
                data["feedback"] = guidance("connection", "HEALTH_UNAVAILABLE")
            return data

    @server.tool(annotations=read)
    def bridge_observe(session_id: str, scene: Literal["world", "battle"],
                       since: Optional[str] = None) -> dict:
        """Get full player view. Supply since only with a retained revision for a delta."""
        with request():
            nonlocal current
            current = None
            health = check(session_id)
            raw = client.world_snapshot() if scene == "world" else client.decision_snapshot()
            view = compact_decision_view(raw)
            if view["kind"] != scene or view["receipt"].get("sessionId") != session_id:
                raise ToolError("Snapshot belongs to another session. Refresh health.")
            data = cache.observe(view, observation_scope(view), since)
            if health.get("humanControl") is False:
                current = (data["revision"], view)
            return data

    @server.tool(annotations=read)
    def bridge_result(session_id: str, command_id: str) -> dict:
        """Look up an original receipt. Missing history does not imply action failure."""
        if not command_id.strip() or command_id in (".", ".."):
            raise ToolError("Expected original command ID")
        with request():
            check(session_id)
            status, body = client.get_result(command_id)
            check(session_id)
            if status == 200 and body.get("commandId") != command_id:
                raise ToolError("Receipt identity mismatch")
            data = {"httpStatus": status, "result": body}
            if status == 200 and last_rejection and body.get("status") == "REJECTED":
                data["verifiedNotStarted"] = last_rejection == rejection_key(
                    body, session_id, command_id, last_rejection[2])
            if status != 200 or body.get("status") == "OUTCOME_UNKNOWN":
                data["feedback"] = guidance("unknown", body.get("errorCode") or "OUTCOME_UNKNOWN", command_id)
            return data

    @server.tool(annotations=read)
    def bridge_inspect(session_id: str, revision: str,
                       scope: Literal["option", "character_skill", "hand", "fixed", "buff"],
                       option_id: Optional[str] = None, slot_index: Optional[int] = None,
                       instance_id: Optional[int] = None, actor_id: Optional[str] = None,
                       buff_index: Optional[int] = None, native: bool = False) -> dict:
        """Inspect a visible option_id, skill slot_index, hand instance_id, fixed actor_id or actor_id + buff_index. Read text AND lines.
        Use native=True for a template hint. A nativeAttempt records a refused preview.
        Never infer unresolvedTokens from other cards or previous observations.
        """
        with request():
            view = observed(session_id, revision)
            required = {"option": option_id, "character_skill": slot_index, "hand": instance_id,
                        "fixed": actor_id, "buff": actor_id}
            if required[scope] is None or (scope == "buff" and buff_index is None):
                raise ToolError("Missing target for inspection scope")
            try:
                data = inspect_target(client, view, scope, native, option_id=option_id,
                                      slot_index=slot_index, instance_id=instance_id,
                                      actor_id=actor_id, buff_index=buff_index)
                tip = data.get("tooltip") or {}
                if data["httpStatus"] != 200 or tip.get("partial"):
                    code = tip.get("errorCode") or "INCOMPLETE_TOOLTIP"
                    kind = "refresh" if code in ("STALE_STATE", "STALE_MODAL_STATE") else "inspect"
                    data["feedback"] = guidance(kind, code)
                return data
            except ValueError as exc:
                raise ToolError(str(exc)) from exc

    if guard is None:
        return server

    def verify_world(session_id, view):
        nonlocal current
        world = client.world_snapshot()
        if world.get("sessionId") != session_id:
            current = None
            raise ToolError("World session changed")
        guard.slot_verified = guard.matches_slot(world.get("activeSaveSlot"))
        if view["kind"] == "world" and (world.get("stateHash") != view["receipt"]["expectedStateHash"]
                or world.get("sceneMode") != view["world"]["sceneMode"]):
            current = None
            raise ToolError("STALE_STATE. Observe again.")

    @server.tool(annotations=read)
    def bridge_choices(session_id: str, revision: str, command_type: str) -> dict:
        """Expand one advertised command type into exact candidate payloads for bridge_act."""
        with request():
            view = observed(session_id, revision)
            verify_world(session_id, view)
            if command_type not in AUTO_ACTION_TYPES or command_type == "equip_reconcile_verify":
                raise ToolError("Not available for autonomous play.")
            options = [p for p in action_payloads(view, command_type)
                       if not guard.guard(command_type, p, view)]
            return {"commandType": command_type, "payloads": options}

    @server.tool(annotations=ToolAnnotations(readOnlyHint=False, destructiveHint=True, openWorldHint=False))
    def bridge_act(session_id: str, revision: str, command_id: str, command_type: str, payload: dict) -> dict:
        """Submit one advertised action with its exact payload and a fresh unique command_id. Observe again after each attempt. Never repeat an uncertain action."""
        nonlocal current, last_rejection
        with request():
            view = observed(session_id, revision, write=True)
            journal = client.governance.journal
            if not re.fullmatch(r"[a-zA-Z0-9_-]{1,80}", command_id) or not journal or journal.used(command_id):
                raise ToolError("Invalid or used command ID. Check bridge_result for existing commands.")
            if command_type not in AUTO_ACTION_TYPES:
                raise ToolError("Not available for autonomous play. Return control to the player.")
            receipt = view["receipt"]
            if (type(receipt.get("expectedSequence")) is not int or not receipt.get("expectedStateHash")
                    or (view["kind"] == "battle" and not receipt.get("expectedBattleId"))):
                raise ToolError("Incomplete state binding")
            verify_world(session_id, view)
            reason = guard.guard(command_type, payload, view)
            if reason:
                raise ToolError(reason)
            gov = client.governance
            if gov.last_stop_reason in {"REJECTED:STALE_STATE", "REJECTED:STALE_MODAL_STATE"}:
                gov.clear_safe_stop("reobserved_after_stale_state", f"{receipt['expectedSequence']}:{receipt['expectedStateHash']}")
            current = None
            last_rejection = None
            status, result = client.submit_action(
                command_type, receipt["expectedBattleId"], receipt["expectedSequence"],
                receipt["expectedStateHash"], payload=payload, command_id=command_id,
                expected_session_id=session_id)
            # Snapshot history remains available through bridge_result.
            summary = {k: v for k, v in result.items() if k not in ("snapshot", "worldSnapshot")}
            data = {"httpStatus": status, "result": summary, "governanceState": gov.state.value}
            if gov.state.value == "AUTONOMOUS" and status in (200, 409):
                last_rejection = rejection_key(result, session_id, command_id, command_type)
            feedback = receipt_help(result, gov.state.value, command_id, command_type,
                                    verified_rejection=last_rejection is not None)
            if gov.state.value == "RECONCILIATION_REQUIRED":
                # A blocked later attempt must refer back to the original uncertain intent.
                feedback = pending_feedback(session_id, feedback["code"])
            if feedback:
                data["feedback"] = feedback
            return data

    @server.tool(annotations=read)
    def bridge_reconcile(session_id: str, command_id: str) -> dict:
        """Check an uncertain action against server history and a fresh snapshot. Never resubmits."""
        nonlocal current
        with request():
            check(session_id)
            pending = client.governance.get_pending_unknown(command_id)
            if not pending or pending.session_id != session_id:
                raise ToolError("No matching pending action here. Look up bridge_result.")
            current = None
            if pending.expected_battle_id:
                cleared, _ = client.reconcile_pending(command_id)
            else:
                cleared, _, _ = client.reconcile_world_pending(command_id)
            data = {"commandId": command_id, "cleared": cleared,
                    "governanceState": client.governance.state.value}
            if not cleared:
                data["feedback"] = guidance("unknown", "RECONCILIATION_REQUIRED", command_id)
            return data

    return server


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=18765)
    parser.add_argument("--play-slot", help="Opt into writes for one SaveN. Default is read-only.")
    args = parser.parse_args()
    create_server(args.port, args.play_slot).run(transport="stdio")
