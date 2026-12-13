"""Interactive local operator tool. Never register with MCP."""
import argparse
from contextlib import contextmanager
import json
from pathlib import Path
import re
import sys
import time
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from bridge_client import GameBridgeClient
from bridge_control.journal import ActionJournal, RESOLUTIONS


@contextmanager
def _operator_hold(path):
    # Keep the handle open through COMMIT so Windows also blocks handback by unlink.
    try:
        stream = path.open("xb")
    except FileExistsError:
        with path.open("rb") as existing:
            if existing.read(9) == b"operator:":
                raise ValueError("Another operator holds control")
            yield False
        return

    marker = b"operator:" + uuid4().hex.encode("ascii")
    try:
        with stream:
            stream.write(marker)
            stream.flush()
            yield True
    finally:
        if path.exists() and path.read_bytes() == marker:
            path.unlink()


def resolve_unknown(client, session, slot, cid, resolution):
    if (not re.fullmatch(r"[a-zA-Z0-9_-]{1,80}", session) or not re.fullmatch(r"Save[1-9][0-9]*", slot)
            or not re.fullmatch(r"[a-zA-Z0-9_-]{1,80}", cid) or resolution not in RESOLUTIONS):
        raise ValueError("Invalid operator request")

    def health():
        h = client.health()
        if (h.get("ok") is not True or h.get("actionInFlight") is not False or h.get("activeCommandId") is not None
                or type(h.get("humanControl")) is not bool
                or not isinstance(h.get("grantId"), str) or not h["grantId"].strip()
                or h.get("sessionId") != session or h.get("writeSlot") != slot
                or type(h.get("inBattle")) is not bool):
            raise ValueError("Busy bridge or wrong session/slot")
        return (h["inBattle"], h["grantId"]), h["humanControl"]

    def validate(state, require_slot):
        if not isinstance(state, dict) or state.get("sessionId") != session:
            raise ValueError("Snapshot session mismatch")
        active = state.get("activeSaveSlot")
        if require_slot or active is not None:
            if (not isinstance(active, dict) or active.get("slotName") != slot
                    or type(active.get("index")) is not int or active["index"] != int(slot[4:]) - 1):
                raise ValueError("Snapshot slot mismatch")

    binding, _ = health()
    journal = ActionJournal(session, slot)
    pending = journal.pending().get(cid)
    if not pending or journal.ambiguous(cid) or not re.fullmatch("[0-9a-f]{64}", pending.request_fingerprint or ""):
        raise ValueError("Missing or ambiguous original reservation")
    code, result = client.get_result(cid)
    if (code not in (200, 504) or not isinstance(result, dict)
            or result.get("commandId") != cid or result.get("ok") is not False
            or result.get("commandType") != pending.command_type or result.get("status") != "OUTCOME_UNKNOWN"
            or result.get("requestFingerprint") != pending.request_fingerprint
            or result.get("sessionId", session) != session or result.get("writeSlot", slot) != slot):
        raise ValueError("Original unknown receipt mismatch")
    if result.get("worldSnapshot") is not None:
        validate(result["worldSnapshot"], True)
    if result.get("snapshot") is not None:
        battle = result["snapshot"]
        validate(battle.get("state") if isinstance(battle, dict) else None, False)
    hold = journal.path.parent / f"human-{session}.hold"
    with _operator_hold(hold) as temporary:
        deadline = time.monotonic() + 2
        while True:
            current, human = health()
            if current != binding:
                raise ValueError("Control changed")
            if human:
                break
            if not temporary or time.monotonic() >= deadline:
                raise ValueError("Human control not acknowledged")
            time.sleep(0.05)

        state = client.world_snapshot()
        validate(state, True)
        if binding[0]:
            state = client.decision_snapshot()["state"]
            validate(state, False)
            if state.get("inBattle") is not True:
                raise ValueError("Battle changed")
        observed = state.get("stateHash")
        if (not isinstance(observed, str) or not observed.strip() or observed.strip().lower() == "hash_err"
                or health() != (binding, True)):
            raise ValueError("Unstable snapshot or control changed")
        return journal.record_human_resolution(pending, resolution, observed)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=18765)
    parser.add_argument("--session", required=True)
    parser.add_argument("--slot", required=True)
    parser.add_argument("--command-id", required=True)
    parser.add_argument("--resolution", choices=RESOLUTIONS, required=True)
    args = parser.parse_args()
    if not sys.stdin.isatty() or not 1 <= args.port <= 65535:
        parser.error("Interactive operator terminal and valid local port required")
    print(args.session, args.slot, args.command_id, args.resolution)
    if input("Confirm the displayed decision by typing the original command ID: ") != args.command_id:
        parser.error("Cancelled")
    client = GameBridgeClient(f"http://127.0.0.1:{args.port}")
    try:
        print(json.dumps(resolve_unknown(client, args.session, args.slot, args.command_id, args.resolution)))
    except (ValueError, RuntimeError, OSError) as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()
