"""Interactive local operator tool. Never register with MCP."""
import argparse
from contextlib import contextmanager
import json
import os
from pathlib import Path
import re
import sys
import time
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from bridge_client import GameBridgeClient
from bridge_control.journal import ActionJournal, RESOLUTIONS
from bridge_control.outcomes import PHOENIX_DONT_ACT, PHOENIX_STOP, ResultClassification
from bridge_control.results import classify_recorded_command_result


def _pid_gone(pid):
    # PID reuse or access denied must leave the hold intact. os.kill(pid, 0)
    # is not a non-destructive existence check on Windows.
    if os.name == "nt":
        import _winapi
        if pid > 0xffffffff:
            return False
        try:
            handle = _winapi.OpenProcess(0x00100000, False, pid)  # SYNCHRONIZE
        except OSError as exc:
            return exc.winerror == 87  # ERROR_INVALID_PARAMETER: no such PID
        _winapi.CloseHandle(handle)
        return False
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return True
    except (OSError, OverflowError):
        pass
    return False


def _remove_marker(path, expected, *, orphan=False):
    # A player may have taken over since the PID check. Pin the file against
    # writes and replacement on Windows and delete by the verified handle.
    if path.is_symlink():
        raise ValueError("Unexpected hold link")
    if os.name == "nt":
        import _winapi
        import ctypes
        import msvcrt
        # GENERIC_READ | DELETE, FILE_SHARE_READ, OPEN_EXISTING, OPEN_REPARSE_POINT.
        handle = _winapi.CreateFile(str(path), 0x80010000, 1, 0, 3, 0x00200000, 0)
        try:
            fd = msvcrt.open_osfhandle(handle, os.O_RDONLY | os.O_BINARY)
        except Exception:
            _winapi.CloseHandle(handle)
            raise
        stream = os.fdopen(fd, "rb")
    else:
        import fcntl
        stream = path.open("rb")
    with stream:
        if os.name != "nt":
            fcntl.flock(stream, fcntl.LOCK_EX)
        if stream.read(len(expected) + 1) != expected:
            raise ValueError("Control marker changed")
        if orphan:
            # Retain the exact dead operator token outside the game's .hold
            # namespace. If the audit copy fails, do not remove the marker.
            audit = path.with_name(f"{path.name}.orphan-{time.time_ns()}")
            with audit.open("xb") as out:
                out.write(expected)
                out.flush()
                os.fsync(out.fileno())
        if os.name == "nt":
            disposition = ctypes.c_int(1)  # FileDispositionInfo.DeleteFile
            if not ctypes.windll.kernel32.SetFileInformationByHandle(
                    ctypes.c_void_p(handle), 4, ctypes.byref(disposition), ctypes.sizeof(disposition)):
                raise ctypes.WinError()
        else:
            if not os.path.samestat(os.fstat(stream.fileno()), path.lstat()):
                raise ValueError("Control marker replaced")
            path.unlink()


def _check_operator(path, marker):
    match = re.fullmatch(rb"operator:([1-9][0-9]{0,9}):[0-9a-f]{32}", marker)
    if not match or not _pid_gone(int(match[1])):
        raise ValueError("Another operator holds control or ownership cannot be verified")
    _remove_marker(path, marker, orphan=True)
    # A recovery is never a human confirmation. Require a new explicit decision.
    raise ValueError("Orphan operator hold archived. Recheck the original receipt and confirm again.")


def _check_previous_hold(path):
    # Even an operator killed *after* COMMIT can leave a stale hold, with
    # neither a pending row nor an available receipt on the next invocation.
    try:
        with path.open("rb") as stream:
            token = stream.read(64)
    except FileNotFoundError:
        return
    if token.startswith(b"operator:"):
        _check_operator(path, token)


@contextmanager
def _operator_hold(path):
    # Keep the handle open through COMMIT so Windows also blocks handback by unlink.
    try:
        stream = path.open("xb")
    except FileExistsError:
        with path.open("rb") as existing:
            token = existing.read(64)
            if not token.startswith(b"operator:"):
                yield False
                return
        _check_operator(path, token)

    marker = f"operator:{os.getpid()}:{uuid4().hex}".encode("ascii")
    try:
        with stream:
            stream.write(marker)
            stream.flush()
            yield True
    finally:
        if path.exists():
            _remove_marker(path, marker)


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
    hold = journal.path.parent / f"human-{session}.hold"
    _check_previous_hold(hold)
    pending = journal.pending().get(cid)
    if not pending or journal.ambiguous(cid) or not re.fullmatch("[0-9a-f]{64}", pending.request_fingerprint or ""):
        raise ValueError("Missing or ambiguous original reservation")
    code, result = client.get_result(cid)
    if (code not in (200, 504) or not isinstance(result, dict)
            or result.get("commandId") != cid or result.get("ok") is not False
            or result.get("commandType") != pending.command_type
            or result.get("requestFingerprint") != pending.request_fingerprint
            or result.get("sessionId", session) != session or result.get("writeSlot", slot) != slot):
        raise ValueError("Original unknown receipt mismatch")
    if pending.reason == PHOENIX_STOP or result.get("errorCode") == PHOENIX_DONT_ACT:
        classified = classify_recorded_command_result(result, code, pending)
        if (code != 200 or classified.kind != ResultClassification.SAFE_STOP
                or classified.reason != PHOENIX_STOP):
            raise ValueError("Original Phoenix refusal mismatch")
    elif result.get("status") != "OUTCOME_UNKNOWN":
        raise ValueError("Original unknown receipt mismatch")
    if result.get("worldSnapshot") is not None:
        validate(result["worldSnapshot"], True)
    if result.get("snapshot") is not None:
        battle = result["snapshot"]
        validate(battle.get("state") if isinstance(battle, dict) else None, False)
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
    pending = ActionJournal(args.session, args.slot).pending().get(args.command_id)
    if pending and pending.reason == PHOENIX_STOP:
        print("PHOENIX_DONT_ACT: check AP, cooldowns and the hand before confirming. Do not retry.")
    if input("Confirm the displayed decision by typing the original command ID: ") != args.command_id:
        parser.error("Cancelled")
    client = GameBridgeClient(f"http://127.0.0.1:{args.port}")
    try:
        print(json.dumps(resolve_unknown(client, args.session, args.slot, args.command_id, args.resolution)))
    except (ValueError, RuntimeError, OSError) as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()
