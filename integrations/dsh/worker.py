"""Native DSH tool worker. No listener, external model or independent game policy."""
import argparse
import contextlib
import hashlib
import asyncio
from dataclasses import dataclass
import json
import os
import queue
from pathlib import Path
import re
import subprocess
import sys
import threading
import tempfile
import time
import uuid


calls = {}
delivery_handler = None
output_lock = threading.Lock()


def publish(frame):
    with output_lock:
        print(json.dumps(frame), flush=True)


def receive(inbox, hosted=False):
    try:
        for line in sys.stdin:
            frame = json.loads(line)
            if "cancel" in frame:
                flag = calls.get(frame["cancel"])
                if flag is not None:
                    flag.set()
                continue
            if "delivery" in frame and delivery_handler:
                delivery_handler(frame)
                continue
            if "id" in frame:
                calls[frame["id"]] = threading.Event()
            inbox.put(frame)
    finally:
        if hosted:
            # The venv launcher can die while Python is still importing MCP or
            # blocked in a tool. Never drain queued actions after host loss.
            os._exit(0)
        inbox.put(None)


# Start listening before expensive imports. Standalone JSONL callers may close
# stdin immediately and still expect all queued replies.
host_inbox = None
if __name__ == "__main__" and os.environ.get("GB_DSH_HOST") == "1":
    host_inbox = queue.Queue()
    threading.Thread(target=receive, args=(host_inbox, True), daemon=True).start()

# Neither isolated Python nor PYTHONSAFEPATH supplies the script directory.
HERE = Path(__file__).resolve().parent
APP = Path(os.environ.get("GB_CONNECT_APP") or HERE.parents[1]).resolve(strict=True)
sys.path[:0] = [str(HERE), str(APP)]
from bridge_mcp import create_server
from bridge_control.journal import ActionJournal
try:
    from bridge_control.feedback import MESSAGES, explain, tool_help
except ModuleNotFoundError as exc:
    if exc.name != "bridge_control.feedback":
        raise
    # Companion can be upgraded before Connect. Old clients cannot certify rejections.
    from companion_feedback import MESSAGES, explain, tool_help
from mcp.server.mcpserver.exceptions import ToolError


def contain_companion():
    """Have Windows tear down WPF and its descendants even on worker kill."""
    import ctypes as c
    from ctypes import wintypes as w

    class ExtendedLimits(c.Structure):
        _fields_ = [("times", c.c_int64 * 2), ("flags", w.DWORD),
                    ("working_set", c.c_size_t * 2), ("process_limit", w.DWORD),
                    ("affinity", c.c_size_t), ("priority", w.DWORD), ("scheduling", w.DWORD),
                    ("io_counters", c.c_uint64 * 6), ("memory", c.c_size_t * 4)]

    kernel = c.WinDLL("kernel32", use_last_error=True)
    kernel.CreateJobObjectW.restype = w.HANDLE
    job = w.HANDLE(kernel.CreateJobObjectW(None, None))
    limits = ExtendedLimits(flags=0x2000)  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    # The non-inheritable job handle stays open for the lifetime of this process.
    if not job or not kernel.SetInformationJobObject(job, 9, c.byref(limits), c.sizeof(limits)):
        raise c.WinError(c.get_last_error())
    if not kernel.AssignProcessToJobObject(job, w.HANDLE(-1)):
        raise c.WinError(c.get_last_error())


def fresh(button, generation):
    expiry = button.get("expiresAt")
    limit = 31000 if button.get("action") == "question" else 5100
    return (isinstance(button.get("requestId"), str) and bool(button["requestId"])
            and generation and button.get("generation") == generation
            and type(expiry) is int and 0 < expiry - time.time()*1000 <= limit)


def may_resume(button, health, slot):
    if button.get("resumeRequested") is not True or not slot or button.get("slot") != slot:
        return False
    if health.get("requiresPlayerGrant") is False:
        return button.get("grantId") == "unrestricted"
    return (health.get("requiresPlayerGrant") is True and health.get("writeSlot") == slot
            and bool(health.get("grantId")) and button.get("grantId") == health["grantId"])


def matches_slot(active, expected):
    if not isinstance(active, dict):
        return False
    index = active.get("index")
    return (type(index) is int and index >= 0 and active.get("slotName") == f"Save{index+1}"
            and (not expected or active["slotName"] == expected))


def confirmed_slot(request, port, health, expected, *, snapshot=True):
    """Check the active save independently of any (possibly stale) write grant."""
    active = health.get("activeSaveSlot")
    name = active if isinstance(active, str) else active.get("slotName") if matches_slot(active, expected) else None
    mismatch = "当前存档不符，控制已冻结，请切回" + (expected or "原存档")
    if "activeSaveSlot" in health and active is not None and (
            not name or not re.fullmatch("Save[1-9][0-9]*", name) or expected and name != expected):
        raise ValueError(mismatch)
    if expected and health.get("writeSlot") not in (None, expected):
        raise ValueError(mismatch)
    if name and not snapshot:
        return name
    world = request(port, "/world-snapshot")
    if not isinstance(world, dict) or world.get("sessionId") != health.get("sessionId"):
        raise ValueError("游戏会话已改变")
    slot = world.get("activeSaveSlot")
    if (not expected and not active and slot is None and world.get("sceneMode") in ("intro", "title", "save_select")
            and health.get("requiresPlayerGrant") is True and not health.get("writeSlot")):
        return None
    if ("activeSaveSlot" in health and active is None) or not matches_slot(slot, expected or name):
        raise ValueError(mismatch)
    return slot["slotName"]


def hold_path(game):
    if not re.fullmatch("[0-9a-f]{32}", game):
        raise ValueError("游戏会话无效")
    return Path(os.environ["LOCALAPPDATA"]) / "ChronoArkGameBridge" / ("human-" + game + ".hold")


def owner_token(game, owner):
    return b"dsh:" + hashlib.sha256((game + ":" + owner).encode()).hexdigest().encode("ascii")


def hold_token(game, owner, slot):
    return owner_token(game, owner) + f":{os.getpid()}:{slot or 'menu'}".encode("ascii")


def orphan_token(path, game, owner, slot):
    """A legacy hash has no PID. Only the player can attest that its session ended."""
    if not slot or not owner or path.is_symlink():
        return None
    try:
        with path.open("rb") as stream:
            token = stream.read(160)
    except FileNotFoundError:
        return None
    match = re.fullmatch(rb"(dsh:[0-9a-f]{64})(?::([1-9][0-9]{0,9}):(Save[1-9][0-9]*|menu))?", token)
    if not match:
        return None
    if match[2]:
        from tools.resolve_unknown import _pid_gone
        if match[3] != slot.encode("ascii") or not _pid_gone(int(match[2])):
            return None
    elif slot == "menu" or token == owner_token(game, owner):
        return None
    return token


def recover_hold(journal, path, token, owner):
    from tools.resolve_unknown import _remove_marker
    game, slot = journal.scope
    if path != hold_path(game):
        raise ValueError("游戏会话已变化，保留接管")
    # Hold off cross-process reservations between the last check and removal.
    with journal.connection() as db:
        db.execute("PRAGMA busy_timeout=0")
        db.execute("BEGIN IMMEDIATE")
        if db.execute("SELECT 1 FROM actions WHERE session=? AND pending IS NOT NULL", (game,)).fetchone():
            raise ValueError("仍有未核实的操作，保留接管")
        if not token or orphan_token(path, game, owner, slot) != token:
            raise ValueError("接管来源已变化，保留接管")
        _remove_marker(path, token, orphan=True)


def last_command(previous, name, args, value):
    """Track the command to check on handback, including a competing writer."""
    single = name == "bridge_act"
    receipts = (value,) if single else value.get("receipts", [])
    for receipt in receipts:
        result = receipt.get("result") or {}
        cid = args.get("command_id") if single else result.get("commandId")
        if receipt.get("httpStatus") == 403 or (
                receipt.get("httpStatus") == 503 and cid and cid == result.get("commandId")
                and result.get("errorCode") == "TRANSPORT_NOT_SENT"
                and result.get("executionStage") == "NOT_STARTED" and result.get("status") == "REJECTED"
                and result.get("ok") is False):
            # A local denial has no history. Its ID can also appear in an
            # older OUTCOME_UNKNOWN batch summary, so stop here.
            if result.get("executionStage") == "NOT_STARTED":
                feedback = receipt.get("feedback") or value.get("feedback") or {}
                peer = feedback.get("commandId") or value.get("offendingCommandId")
                if cid and isinstance(peer, str) and peer and peer != cid:
                    return peer
            return previous
        previous = cid or value.get("offendingCommandId") or previous
    if value.get("stoppedReason") == "OUTCOME_UNKNOWN":
        return value.get("offendingCommandId") or previous
    return previous


@dataclass(frozen=True)
class LastAction:
    command_id: str
    session: str
    slot: str
    command_type: str | None = None
    fingerprint: str | None = None
    collision_possible: bool = False


def collision_evidence(result, session, slot):
    if (result.get("sessionId", session) != session or result.get("writeSlot", slot) != slot
            or result.get("ok") is True or result.get("status") in ("SUCCEEDED", "SUCCEEDED_AWAITING_MODAL_CHOICE")
            or result.get("success") or result.get("succeeded")):
        return False
    for key in ("worldSnapshot", "snapshot"):
        snapshot = result.get(key)
        if snapshot is None:
            continue
        if key == "snapshot" and isinstance(snapshot, dict):
            snapshot = snapshot.get("state")
        if (not isinstance(snapshot, dict) or snapshot.get("sessionId") != session
                or not matches_slot(snapshot.get("activeSaveSlot"), slot)):
            return False
    # Native zero-progress collisions have no verification. Never accept a
    # positive execution/effect witness as evidence of a clean rejection.
    verification = result.get("verification")
    return verification is None or (
        isinstance(verification, dict)
        and all(verification.get(k) is False for k in ("accepted", "executed", "effectObserved"))
        and not any(verification.values()))


def track_action(previous, name, args, value, slot):
    cid = last_command(None, name, args, value)
    if not cid or (previous and cid == previous.command_id):
        return previous
    session = args["session_id"]
    # A peer or an unknown step without a receipt has an ID to look up, but
    # cannot borrow the type or fingerprint of another submission.
    unbound = LastAction(cid, session, slot)
    if name == "bridge_act":
        selector, receipt = args, value
    else:
        for index, receipt in enumerate(value.get("receipts", []), 1):
            if cid == f"{args['command_id_prefix']}-{index}":
                selector = args["steps"][index - 1] if args.get("steps") else dict(command_type=args["mode"])
                break
        else:
            return unbound
    result = receipt.get("result") or {}
    command = selector.get("command_type") or result.get("commandType")
    if result.get("commandId") != cid or result.get("commandType") != command:
        return unbound
    return LastAction(cid, session, slot, command, result.get("requestFingerprint"),
                      collision_possible=collision_evidence(result, session, slot))


def verified_handback(check, action):
    receipt = check.get("result") or {}
    if (not isinstance(action, LastAction) or not action.command_id or not isinstance(receipt, dict)
            or receipt.get("commandId") != action.command_id):
        return False
    status = check.get("httpStatus")
    if receipt.get("ok") is True:
        return (status == 200 and receipt.get("errorCode") is None
                and receipt.get("status") in ("SUCCEEDED", "SUCCEEDED_AWAITING_MODAL_CHOICE"))
    if receipt.get("status") != "REJECTED" or receipt.get("ok") is not False:
        return False
    if receipt.get("executionStage") == "COMPLETED":
        fingerprint = action.fingerprint
        return (status == 200 and action.collision_possible and bool(action.session) and bool(action.slot)
                and action.command_type in ("overworld_move_tile", "overworld_move_direction",
                                            "overworld_interact_tile", "field_interact_object")
                and receipt.get("commandType") == action.command_type
                and receipt.get("requestFingerprint") == fingerprint
                and (fingerprint is None or isinstance(fingerprint, str) and bool(fingerprint.strip()))
                and receipt.get("errorCode") in ("LOCOMOTION_BLOCKED", "PATH_BLOCKED_BY_COLLISION",
                                                 "BLOCKED_BY_WALL", "BLOCKED_BY_COLLISION")
                and collision_evidence(receipt, action.session, action.slot))
    if check.get("verifiedNotStarted") is not True:
        return False
    # History normally wraps the original 409 in 200. Only the MCP-verified
    # pre-execution takeover rejection is safe with the original status.
    if receipt.get("errorCode") == "HUMAN_CONTROL":
        return status in (200, 409) and receipt.get("executionStage") == "NOT_STARTED"
    return status == 200


def handback_guard(button, health, journal):
    """Return the one protected command for which only ending the hold is safe."""
    pending = journal.pending() if journal else {}
    state = health.get("governanceState")
    if state == "AUTONOMOUS" and not pending:
        return None
    feedback = health.get("feedback") or {}
    if (button.get("resumeRequested") is False and state == "SAFE_STOP" and isinstance(feedback, dict)
            and feedback.get("kind") == "phoenix" and feedback.get("code") == "PHOENIX_DONT_ACT"):
        record = pending.get(feedback.get("commandId"))
        if record and record.reason == "FAILED:PHOENIX_DONT_ACT":
            return record
    raise ValueError("当前需要对账，未续玩")


class Pet:
    timeout = 4

    def __init__(self, directory, events=None, slot=None, port=18765, play_slot=None):
        self.port = port
        self.events = events
        self.epoch = 0
        self.directory = directory
        self.slot = slot
        self.play_slot = play_slot
        self.bound = False
        self.owner = None
        self.recovery = None
        self.read_only = False
        self.acks = queue.Queue()
        self.displayed = None
        if events is not None:
            import desktop_pet as companion
        else:
            sys.path.insert(0, str(directory.resolve(strict=True)))
            import companion
        self.api = companion
        self.outbox = queue.Queue(64)
        self.closed = threading.Event()
        self.control_lock = threading.RLock()
        self.generation = uuid.uuid4().hex
        self.pilot = None
        self.pilot_changes = 0
        self.seen = {}
        self.refresh = threading.Event()
        self.pending_control = None
        self.latest_control = None
        companion.CACHE.mkdir(parents=True, exist_ok=True)
        # Desktop sends acknowledgements on stdout. Avoid orphaning a temporary
        # directory on every forced stop.
        self.temp = None
        if events is None:
            self.temp = tempfile.TemporaryDirectory(prefix='cues-', dir=companion.CACHE)
            self.ack = Path(self.temp.name) / "received.jsonl"
        self.process = None
        self.session = None
        self.role = None

    def send(self, data, deadline=None):
        if self.closed.is_set() or not self.process or self.process.poll() is not None:
            raise ValueError("Companion is not running")
        try:
            self.outbox.put_nowait((data, deadline))
        except queue.Full:
            self.close()
            raise ValueError("Companion pipe stalled")

    def write_pipe(self):
        try:
            with self.process.stdin as pipe:
                while not self.closed.is_set():
                    item = self.outbox.get()
                    if item is None:
                        return
                    data, deadline = item
                    if deadline is None or time.monotonic() < deadline:
                        pipe.write((json.dumps(data) + "\n").encode())
                        pipe.flush()
        except (ValueError, OSError):
            pass
        finally:
            self.close()

    def express(self, cue):
        # WPF echoes the original line only after the UI dispatcher handled it.
        stamp = uuid.uuid4().hex
        deadline = time.monotonic() + self.timeout
        self.send(dict(cue, cueId=stamp), deadline)
        if self.events is not None:
            while time.monotonic() < deadline:
                try:
                    msg = self.acks.get(timeout=max(0,deadline-time.monotonic()))
                except queue.Empty:
                    break
                if msg is None:  # The desktop acknowledgement pipe closed.
                    return False
                if msg["ack"] == stamp and time.monotonic() < deadline:
                    self.displayed = msg["displayed"]
                    return True
            return False
        while time.monotonic() < deadline:
            try:
                if stamp.encode() in self.ack.read_bytes():
                    return True
            except OSError:
                pass
            time.sleep(0.05)
        return False

    def pilot_state(self, item, recovery=None):
        with self.control_lock:
            if not self.play_slot or self.read_only:
                item = dict(item, slot="", grantId=None)
            state = (item["mode"], item.get("slot"), item.get("grantId"))
            changed = state != self.pilot or self.recovery != recovery
            if not changed and not self.pending_control:
                return
            if changed:
                self.recovery = recovery
                self.pilot_changes += 1
                self.pilot = state
                self.epoch += 1
                self.generation = uuid.uuid4().hex
                publish(dict(event="generation", generation=self.generation))
            self.send(dict(item, generation=self.generation, requestId=self.pending_control))
            if item["mode"] not in ("offline", "unbound"):
                self.pending_control = None

    def current_pilot(self, previous):
        h = self.api.request(self.port, "/health")
        if (not isinstance(h, dict) or h.get("sessionId") != self.session
                or h.get("ok") is not True or type(h.get("humanControl")) is not bool):
            raise ValueError()
        if self.read_only:
            return dict(previous, mode="readonly", slot="", grantId=None), None
        if not self.bound:
            return dict(previous, mode="unbound", slot="", grantId=None), None
        try:
            slot = confirmed_slot(self.api.request, self.port, h, self.slot, snapshot=False)
        except ValueError:
            return dict(previous, mode="mismatch", slot="", grantId=None), None
        mode = ("agent" if not h["humanControl"] else "human"
                if h.get("actionInFlight") is False and not h.get("activeCommandId") else "draining")
        recovery = None
        if mode == "human" and self.owner:
            recovery = orphan_token(hold_path(self.session), self.session, self.owner, slot or "menu")
            if recovery:
                mode = "orphan"
        grant = ("unrestricted" if h.get("requiresPlayerGrant") is False else h.get("grantId")
                 if h.get("requiresPlayerGrant") is True and h.get("writeSlot") == self.slot else None)
        return dict(previous, mode=mode, grantId=grant, slot=self.slot if grant else ""), recovery

    def follow(self):
        try:
            stream = (self.api.agent(self.session, self.slot, lambda: self.bound, self.port)
                      if self.events is not None else self.api.agent())
            previous = None
            for item in stream:
                if not self.process or self.process.poll() is not None:
                    break
                if item and item["source"] == "STEP" and self.events is not None:
                    if self.read_only and item.get("unknown"):
                        item = dict(item, canResolve=False, resolutionHint=item.get("resolutionHint") or
                                    "当前桌宠仅供查看。请在原会话核对回执并处理写锁，禁止重发。")
                    self.send(item)
                    continue
                if self.events is None:
                    if item and item["source"] == "PILOT":
                        self.send(item)
                    continue
                if item and item["source"] == "PILOT":
                    previous = item
                if previous:
                    with self.control_lock:
                        self.refresh.clear()
                        generation, pending = self.generation, self.pending_control
                    try:
                        state, recovery = self.current_pilot(previous)
                    except (OSError, ValueError):
                        state, recovery = dict(previous, mode="offline", slot=""), None
                    with self.control_lock:
                        if (generation, pending) == (self.generation, self.pending_control):
                            self.pilot_state(state, recovery)
        except (OSError, ValueError):
            pass
        finally:
            self.close()

    def read_buttons(self):
        try:
            for line in self.process.stdout:
                msg = json.loads(line)
                if "ack" in msg:
                    self.acks.put(msg)
                    continue
                if self.read_only:
                    continue
                if msg.get("action") == "resolve":
                    if not self.play_slot:
                        self.send(dict(source="RESOLUTION_FAILED", commandId=msg.get("commandId")))
                        continue
                    self.epoch += 1
                    self.api.handle_resolution(self.port, self.session, self.slot, msg, self.send)
                    continue
                if msg.get("action") == "verify":
                    with self.control_lock:
                        self.pending_control = msg.get("requestId")
                        self.refresh.set()
                    continue
                with self.control_lock:
                    key = msg.get("questionId") if msg.get("action") == "question" else msg.get("requestId")
                    if not isinstance(key, str) or not key or key in self.seen or not fresh(msg, self.generation):
                        continue
                    now = time.time() * 1000
                    self.seen = {k: until for k, until in self.seen.items() if until > now}
                    self.seen[key] = msg["expiresAt"]
                    self.epoch += 1
                    if msg.get("action") in ("take", "handback", "recover"):
                        if msg["action"] == "recover":
                            msg["token"] = self.recovery
                        msg["pilotChanges"] = self.pilot_changes
                        self.latest_control = msg["requestId"]
                        # Invalidate queued questions and abort outstanding prompts immediately.
                        self.generation = msg["generation"] = uuid.uuid4().hex
                        publish(dict(event="generation", generation=self.generation))
                    self.events.put({"button": msg, "session": self.session, "pet": self})
        finally:
            # Wake an in-flight cue even if the pet exited mid-line.
            self.acks.put(None)

    def attach(self, health, model):
        if (not model and self.events is None) or not health.get("ok") or not health.get("sessionId"):
            return
        role = self.api.role_for(model)
        starting = self.process is None
        if starting:
            os.environ.update(GB_AVATAR="auto", GB_AGENT_ROLE=role)
            self.session = health["sessionId"]
            with contextlib.redirect_stdout(sys.stderr):
                if self.events is not None:
                    import desktop_pet
                    command = desktop_pet.build(self.directory)
                else:
                    command = self.api.build()
            self.process = subprocess.Popen(command, stdin=subprocess.PIPE,
                                            stdout=subprocess.PIPE if self.events is not None else subprocess.DEVNULL,
                                            env=dict(os.environ, GAMEBRIDGE_PET_ACK=str(self.ack)) if self.temp else None)
            threading.Thread(target=self.write_pipe, daemon=True).start()
            if self.events is not None:
                threading.Thread(target=self.read_buttons, daemon=True).start()
        if self.session != health["sessionId"]:
            raise ValueError("Game session changed. Reconnect the plugin.")
        if role != self.role:
            if self.events is not None:
                declaration = self.api.declaration("dsh", model, integrated=True,
                                                   resolve=bool(self.play_slot and hasattr(ActionJournal, "step_failure")))
                declaration["capabilities"]["resume"] = bool(self.play_slot)
                if self.read_only:
                    declaration["capabilities"].update(takeover=False, ask=False, resume=False, resolveUnknown=False)
                self.send(declaration)
            else:
                self.send(dict(source="IDENTITY", mode=role))
            self.role = role
        if starting:
            threading.Thread(target=self.follow, daemon=True).start()

    def close(self):
        if self.closed.is_set():
            return
        self.closed.set()
        self.bound = False
        if self.pilot:
            self.generation = uuid.uuid4().hex
            publish(dict(event="generation", generation=self.generation))
        self.acks.put(None)
        with contextlib.suppress(queue.Full):
            self.outbox.put_nowait(None)


async def run(options):
    if options.companion and sys.platform == "win32" and os.environ.get("GB_DSH_HOST") == "1":
        contain_companion()
    port = getattr(options, "port", 18765)
    pet_slot = getattr(options, "pet_slot", None) or options.play_slot
    if pet_slot and (not re.fullmatch(r"Save[1-9][0-9]*", pet_slot)
                     or options.play_slot and options.play_slot != pet_slot):
        raise ValueError("Invalid companion or play slot")
    writes = ("bridge_act", "bridge_act_batch")
    play_tools = (*writes, "bridge_choices", "bridge_reconcile")
    epoch = 0
    cancelled = threading.Event()
    controls = queue.Queue()
    server = create_server(port, options.play_slot, interrupted=lambda: cancelled.is_set() or bool(
        options.desktop and pet and pet.epoch != epoch))
    inbox = host_inbox or queue.Queue()

    def new_pet():
        return Pet(options.companion, controls if options.desktop else None, pet_slot, port, options.play_slot)

    pet = new_pet() if options.companion else None
    latest_epoch = None
    action_epoch = None
    last_action = None
    game = None
    owner = None
    retired_game = None

    # Normal tools may hold bridge_mcp's private client lock. Never let a
    # handback wait behind one, or cross an unfinished receipt update.
    tool_busy = threading.Lock()

    async def call(name, args):
        result = await server.call_tool(name, args)
        if result.is_error:
            raise ToolError(result.content[0].text)
        return json.loads(result.content[0].text)

    @server.tool()
    async def bridge_release(session_id: str) -> dict:
        """Release this DSH conversation's observation lock for another conversation. Does not grant game control."""
        nonlocal owner
        health = await call("bridge_health", {})
        if (health.get("sessionId") != session_id or health.get("actionInFlight") is not False
                or health.get("activeCommandId")
                or (options.desktop and health.get("humanControl") is not False)
                or health.get("governanceState") != "AUTONOMOUS"
                # Health can now be bound to a different grant than the pinned slot.
                or (pet_slot and ActionJournal(session_id, pet_slot).pending())):
            raise ToolError("Cannot release an active or unresolved command.")
        owner = None
        if pet:
            with pet.control_lock:
                pet.bound = False
                pet.owner = None
                pet.generation = uuid.uuid4().hex
                publish(dict(event="generation", generation=pet.generation))
        return {"released": True}

    if pet:
        @server.tool()
        def bridge_express(session_id: str, speech: str = "", motion: str = "idle",
                           expression: str = "idle") -> dict:
            """Optional public Live2D cue for this game. Up to 32 characters, no private reasoning. Motion idle/tilt/nod/wave/shake/bow/surprise/celebrate/defeat. Expression idle/thinking/confident/confused/worried/happy. Confirm outcomes before celebrating."""
            health = pet.api.request(port, "/health")
            if not health.get("ok") or session_id != pet.session or session_id != health.get("sessionId"):
                raise ToolError("Different game session. Read bridge_health.")
            cue = pet.api.public_cue(dict(speech=speech, motion=motion, expression=expression))
            if not cue:
                raise ToolError("Invalid or empty cue. Use up to 32 characters.")
            handled = pet.express(cue)
            return {"sent": True, "windowHandled": handled, "role": pet.role,
                    "displayed": pet.displayed if handled else None}

    async def button(msg):
        nonlocal latest_epoch, action_epoch, retired_game
        b, original, identity = msg["button"], msg["pet"], (owner, game)

        def validate():
            if (original is not pet or not original.bound or original.read_only or identity != (owner, game)
                    or not fresh(b, original.generation)):
                raise ValueError("控制请求已过期，请重新核实")

        def check_slot(health, expected):
            try:
                return confirmed_slot(original.api.request, port, health, expected)
            except ValueError:
                with original.control_lock:
                    validate()
                    original.pilot_state(dict(source="PILOT", session=game, mode="mismatch", slot="", grantId=None))
                raise

        validate()
        latest_epoch = action_epoch = None
        resume = False
        protected = None
        if not owner or msg["session"] != game:
            raise ValueError("请先在 DSH 里观察本局")
        kind = msg["button"]["action"]
        if kind not in ("question", "handback", "take", "recover"):
            raise ValueError("未知操作")
        if kind in ("take", "handback", "recover"):
            h = (original.api.request(port, "/health") if kind == "take"
                 else await call("bridge_health", {}))
            validate()
            if h.get("sessionId") != game or h.get("ok") is not True:
                raise ValueError("游戏会话已改变")
            hold = hold_path(game)
            active = check_slot(h, pet_slot)
            if kind == "take":
                if h.get("humanControl") is False:
                    with original.control_lock:
                        validate()
                        with hold.open("xb") as file:
                            file.write(hold_token(game, owner, active))
                return
            if h.get("humanControl") is not True or h.get("actionInFlight") is not False or h.get("activeCommandId"):
                raise ValueError("尚未完成接管")
            # A read-only worker can also see an earlier writer's Phoenix stop.
            # Never use the journal's slot as permission to resume.
            # Only confirmed_slot can establish a slotless menu. Use the same
            # marker scope for recovery while still checking all session writes.
            journal_slot = active or ("menu" if kind == "recover" else None)
            journal = ActionJournal(game, journal_slot) if journal_slot else None
            if kind == "recover" and (b.get("confirmed") is not True or b.get("resumeRequested") is not False
                                      or not original.recovery
                                      or b.get("token") != original.recovery
                                      or h.get("governanceState") != "AUTONOMOUS" or h.get("journalUnavailable")):
                raise ValueError("失效会话尚未确认，保留接管")
            protected = handback_guard(b, h, journal)
            resume = bool(active) and may_resume(b, h, options.play_slot)
            # A scoped operator decision survives expiry of native history.
            if last_action and (last_action.session, last_action.slot) != (game, active):
                raise ValueError("上个动作的会话或存档不符，保留接管")
            if (last_action and not (protected and protected.command_id == last_action.command_id)
                    and not (journal and hasattr(journal, "resolution") and journal.resolution(last_action.command_id))):
                check = await call("bridge_result", dict(session_id=game, command_id=last_action.command_id))
                if not verified_handback(check, last_action):
                    raise ValueError("上个动作待核实，未续玩")
            # Recheck after potentially slow snapshot and receipt reads.
            h = await call("bridge_health", {})
            if (h.get("sessionId") != game or h.get("humanControl") is not True
                    or h.get("actionInFlight") is not False or h.get("activeCommandId") or h.get("ok") is not True
                    or h.get("journalUnavailable") or handback_guard(b, h, journal) != protected):
                raise ValueError("控制权发生变化，请重新检查")
            resume = resume and may_resume(b, h, options.play_slot)
            if check_slot(h, pet_slot) != active:
                raise ValueError("存档已变化，保留接管")
            with original.control_lock:
                validate()
                if kind == "recover":
                    recover_hold(journal, hold, original.recovery, owner)
                    retired_game = game
                    original.read_only = True
                    original.pilot_state(dict(source="PILOT", session=game, mode="readonly", slot="", grantId=None))
                    warn("已结束失效会话接管。保持只读，不会自动续玩。")
                    return
                marker = hold.read_bytes() if hold.is_file() else None
                if marker not in (owner_token(game, owner), hold_token(game, owner, active)) and not (
                        not pet_slot and marker == hold_token(game, owner, None)):
                    raise ValueError("请从发起接管的原会话交还控制权")
                from tools.resolve_unknown import _remove_marker
                _remove_marker(hold, marker)
        asking = kind == "question"
        for _ in range(24):
            h = (original.api.request(port, "/health") if asking else await call("bridge_health", {}))
            if not fresh(b, b["generation"]):
                return
            if h.get("sessionId") != game or not h.get("ok"):
                raise ValueError("游戏已切换，请重新连接")
            if h.get("humanControl") is asking and h.get("actionInFlight") is False and not h.get("activeCommandId"):
                break
            await asyncio.sleep(.12)
        else:
            raise ValueError("控制权尚未确认，未发送")
        question = msg["button"].get("question", "").strip()
        if asking:
            check_slot(h, pet_slot)
            if not question or len(question) > 320:
                raise ValueError("请重新输入问题")
        else:
            if protected:
                warn("已结束接管，未自动续玩。凤凰拒绝行动仍需人工核实。")
                return
            if h.get("governanceState") != "AUTONOMOUS":
                raise ValueError("当前需要对账，未续玩")
            if not resume or not may_resume(b, h, options.play_slot):
                warn("已结束接管，未自动续玩。")
                return
            confirmed_slot(original.api.request, port, h, options.play_slot)
        with original.control_lock:
            if asking:
                validate()
                if not b.get("questionId") or not original.pilot or original.pilot[0] != "human":
                    raise ValueError("接管已变化")
            else:
                if (original is not pet or not original.bound or identity != (owner, game)
                        or original.latest_control != b["requestId"] or original.pilot_changes > b["pilotChanges"] + 1
                        or not fresh(b, b["generation"]) or not original.pilot
                        or (original.generation != b["generation"] and
                            original.pilot != ("agent", options.play_slot, b["grantId"]))):
                    return
                original.pilot_state(dict(source="PILOT", mode="agent", session=game,
                                          slot=options.play_slot, grantId=b["grantId"]))
            publish(dict(event=kind, agent=owner, session=game, question=question,
                         last=last_action.command_id if last_action else None,
                         questionId=b.get("questionId"), requestId=b["requestId"],
                         generation=original.generation, expiresAt=b["expiresAt"],
                         resumeRequested=resume))

    definitions = [dict(name=t.name, description=t.description, parameters=t.input_schema)
                   for t in await server.list_tools() if options.play_slot or t.name not in play_tools]
    for definition in definitions:
        if definition["name"] in (*writes, "bridge_inspect", "bridge_observe", "bridge_health"):
            definition["description"] += (" 遇到 feedback 或 GB_HELP 请在会话说明受阻步骤和处理方法。"
                                          "需要接管时等待玩家交还，再完整观察。禁止自动重发。")
        if definition["name"] == "bridge_express":
            definition["parameters"]["properties"]["speech"]["maxLength"] = 32

    notices = {}

    def warn(message):
        if pet:
            with contextlib.suppress(OSError, ValueError):
                pet.send(dict(source="NOTICE", expression="worried", speech=message[:32]))

    def notify(kind, agent, args):
        # Never turn remote text, tracebacks or a different conversation's errors into speech.
        if (not pet or not pet.bound or not game or game != pet.session or owner != agent
                or args.get("session_id", game) != game or not isinstance(kind, str)
                or kind not in MESSAGES or kind == "human"):
            return
        now = time.monotonic()
        if now - notices.get(kind, -60) >= 15:
            notices[kind] = now
            warn(MESSAGES[kind][0])

    def deliver(req):
        original = pet
        if (not original or not original.bound or req.get("generation") != original.generation
                or req.get("session") != game or req.get("agent") != owner):
            return
        if req.get("kind") == "question":
            with contextlib.suppress(OSError, ValueError):
                original.send(dict(source="DELIVERY", questionId=req.get("questionId"),
                                   mode="ok" if req["delivery"] else "failed"))
        if not req["delivery"]:
            warn("会话未收到消息，请回到 DSH 检查")

    def control_loop():
        while True:
            req = controls.get()
            if req is None:
                return
            original = req["pet"]
            b = req["button"]
            if original is not pet or not original.bound or not fresh(b, original.generation):
                continue
            try:
                if b["action"] in ("handback", "recover"):
                    if not tool_busy.acquire(blocking=False):
                        raise ValueError("正在核对工具结果，保留接管，请稍后交还")
                    try:
                        asyncio.run(button(req))
                    finally:
                        tool_busy.release()
                else:
                    asyncio.run(button(req))
            except (ValueError, ToolError, OSError, RuntimeError, KeyError, TypeError) as exc:
                if b["action"] == "question":
                    with contextlib.suppress(OSError, ValueError):
                        original.send(dict(source="DELIVERY", questionId=b.get("questionId"), mode="failed"))
                warn(str(exc) if isinstance(exc, ValueError) else MESSAGES["blocked"][0])
            finally:
                if b["action"] != "question":
                    with original.control_lock:
                        original.pending_control = b["requestId"]
                        original.refresh.set()

    global delivery_handler
    delivery_handler = deliver
    try:
        if options.desktop and pet:
            threading.Thread(target=control_loop, daemon=True).start()
        if host_inbox is None:
            threading.Thread(target=receive, args=(inbox,), daemon=True).start()
        while True:
            req = inbox.get()
            if req is None:
                break
            if "delivery" in req:
                deliver(req)
                continue
            cancelled = calls[req["id"]]
            reply = dict(id=req["id"])
            guarded = options.desktop and req.get("tool") != "bridge_express"
            if guarded:
                tool_busy.acquire()
            try:
                if cancelled.is_set():
                    raise ToolError("Cancelled before dispatch")
                if req.get("list"):
                    reply["value"] = definitions
                else:
                    name, agent = req["tool"], req["agent"]
                    if (not options.play_slot or retired_game and game == retired_game) and name in play_tools:
                        raise ToolError("Read-only DSH session.")
                    if pet and pet.read_only and name in writes:
                        raise ToolError("Read-only companion. Check original receipts and observe again.")
                    if owner and owner != agent and name not in ("bridge_health", "bridge_result"):
                        raise ToolError("GameBridge is active in another DSH session.")
                    if name in (*play_tools, "bridge_inspect") and owner != agent:
                        raise ToolError("Observe the current scene first.")
                    if pet and options.desktop and name in (*writes, "bridge_inspect", "bridge_choices"):
                        if game != req["args"].get("session_id"):
                            raise ToolError("Game session changed. Read bridge_health and observe the current session.")
                        if latest_epoch is None and action_epoch == pet.epoch:
                            raise ToolError("Previous action invalidated the observation. Check its receipt and call bridge_observe without since before continuing.")
                        if latest_epoch != pet.epoch:
                            raise ToolError("Control changed. Read health and a fresh full observation first.")
                    if name == "bridge_express" and pet:
                        health = await call("bridge_health", {})
                        if health.get("sessionId") != req["args"].get("session_id"):
                            raise ToolError("Game session changed")
                        pet.attach(health, req.get("model"))
                    epoch = pet.epoch if pet else 0
                    if name in writes and pet and options.desktop and latest_epoch != epoch:
                        raise ToolError("Control changed. Observe again.")
                    if name in writes:
                        action_epoch = epoch
                        latest_epoch = None
                    value = await call(name, req["args"])
                    if name in writes:
                        last_action = track_action(last_action, name, req["args"], value, options.play_slot)
                        if cancelled.is_set():
                            value.update(cancelled=True, recovery="Check original command IDs. Do not retry.")
                        if not cancelled.is_set() and value.get("nextObservation") and (not pet or pet.epoch == epoch):
                            latest_epoch = epoch
                            action_epoch = None
                    if name == "bridge_observe":
                        if agent != owner:
                            latest_epoch = None
                        owner = agent
                        if pet:
                            pet.owner = agent
                            pet.bound = True
                        session = req["args"]["session_id"]
                        if session != game:
                            notices.clear()
                            last_action = None
                        game = session
                        if not req["args"].get("since") or latest_epoch == epoch:
                            latest_epoch = epoch
                            action_epoch = None
                    if (pet and options.desktop and name == "bridge_health"
                            and value.get("ok") is True and value.get("sessionId")):
                        session = value["sessionId"]
                        autonomous = (value.get("governanceState") == "AUTONOMOUS"
                                      and value.get("actionInFlight") is False and not value.get("activeCommandId"))
                        stopped = (value.get("governanceState") in ("RECONCILIATION_REQUIRED", "SAFE_STOP")
                                   and pet.session == session and game in (None, session))
                        if autonomous and game and game != session:
                            game = owner = last_action = latest_epoch = action_epoch = None
                        if (autonomous or stopped) and pet.session and (
                                pet.session != session or pet.closed.is_set()
                                or not pet.process or pet.process.poll() is not None):
                            pet.close()
                            pet = new_pet()
                            pet.read_only = stopped or session == retired_game
                            latest_epoch = None
                        elif autonomous and pet.read_only and session != retired_game:
                            # A cleared stop still requires a new observation before controls return.
                            pet.bound = pet.read_only = False
                            pet.role = None
                            latest_epoch = None
                    if pet and name == "bridge_health" and owner in (None, agent):
                        try:
                            pet.attach(value, req.get("model"))
                            value["avatarRole"] = pet.role
                        except (OSError, ValueError, subprocess.SubprocessError) as exc:
                            value["avatarError"] = str(exc)
                    feedback = value.get("feedback")
                    if (isinstance(feedback, dict) and name != "bridge_result"
                            and value.get("sessionId", game) == game):
                        notify(feedback.get("kind"), agent, req["args"])
                    reply["value"] = value
            except (ToolError, ValueError, OSError) as exc:
                message = str(exc)
                if cancelled.is_set() and req.get("tool") in writes:
                    args = req.get("args") or {}
                    original_id = args.get("command_id") or args.get("command_id_prefix")
                    message += f" Check original command ID or prefix {original_id}. Do not retry."
                kind = next((k for k in MESSAGES if f"GB_HELP[{k}]" in message), None)
                if not kind:
                    kind = tool_help(message)
                    message = explain(message, kind)
                notify(kind, req.get("agent"), req.get("args") or {})
                reply["error"] = message
            finally:
                if guarded:
                    tool_busy.release()
            calls.pop(req["id"], None)
            publish(reply)
    finally:
        delivery_handler = None
        if pet:
            controls.put(None)
            pet.close()
            if pet.process and pet.process.poll() is None:
                with contextlib.suppress(OSError, subprocess.TimeoutExpired):
                    pet.process.kill()
                    pet.process.wait(timeout=0.1)
            if pet.temp:
                with contextlib.suppress(OSError):
                    pet.temp.cleanup()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(allow_abbrev=False)
    parser.add_argument("--desktop", action="store_true")
    parser.add_argument("--play-slot")
    parser.add_argument("--pet-slot")
    parser.add_argument("--preflight", action="store_true")
    parser.add_argument("--port", type=int, default=18765)
    parser.add_argument("--companion", type=Path)
    options = parser.parse_args()
    if options.preflight:
        import desktop_pet
        create_server(options.port, options.play_slot, interrupted=lambda: False)
        desktop_pet.build(HERE)
    else:
        asyncio.run(run(options))
