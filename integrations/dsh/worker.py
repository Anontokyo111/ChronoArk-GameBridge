"""Native DSH tool worker. No listener, external model or independent game policy."""
import argparse
import contextlib
import hashlib
import asyncio
import json
import os
import queue
from pathlib import Path
import subprocess
import sys
import threading
import tempfile
import time
import uuid


def receive(inbox, hosted=False):
    try:
        for line in sys.stdin:
            inbox.put(json.loads(line))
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

sys.path.insert(0, os.environ.get("GB_CONNECT_APP") or str(Path(__file__).resolve().parents[2]))
from bridge_mcp import create_server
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


class Pet:
    def __init__(self, directory, events=None, slot=None, port=18765):
        self.port = port
        self.events = events
        self.epoch = 0
        self.directory = directory
        self.slot = slot
        self.bound = False
        self.acks = queue.Queue()
        self.displayed = None
        if events is not None:
            import desktop_pet as companion
        else:
            sys.path.insert(0, str(directory.resolve(strict=True)))
            import companion
        self.api = companion
        self.lock = threading.Lock()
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

    def send(self, data):
        with self.lock:
            if not self.process or self.process.poll() is not None or self.process.stdin.closed:
                raise ValueError("Companion is not running")
            self.process.stdin.write((json.dumps(data) + "\n").encode())
            self.process.stdin.flush()

    def express(self, cue):
        # WPF echoes the original line only after the UI dispatcher handled it.
        stamp = uuid.uuid4().hex
        self.send(dict(cue, cueId=stamp))
        deadline = time.monotonic() + 4
        if self.events is not None:
            while time.monotonic() < deadline:
                try:
                    msg = self.acks.get(timeout=max(0,deadline-time.monotonic()))
                except queue.Empty:
                    break
                if msg["ack"] == stamp:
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

    def follow(self):
        try:
            stream = (self.api.agent(self.session,self.slot,lambda: self.bound, self.port)
                      if self.events is not None else self.api.agent())
            for item in stream:
                if not self.process or self.process.poll() is not None:
                    break
                if item and item["source"] == "STEP" and self.events is not None:
                    self.send(item)
                if item and item["source"] == "PILOT":
                    if self.events is not None and item["mode"] in ("offline","draining","human"):
                        self.epoch += 1
                    self.send(item)
        except (OSError, ValueError):
            pass
        finally:
            self.close()

    def read_buttons(self):
        for line in self.process.stdout:
            msg = json.loads(line)
            if "ack" in msg:
                self.acks.put(msg)
                continue
            self.epoch += 1
            if msg.get("action") == "resolve":
                self.api.handle_resolution(self.port, self.session, self.slot, msg, self.send)
                continue
            self.events.put({"button": msg, "session": self.session})

    def attach(self, health, model):
        if (not model and self.events is None) or not health.get("ok") or not health.get("sessionId"):
            return
        role = self.api.role_for(model)
        if self.process is None:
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
            if self.events is not None:
                threading.Thread(target=self.read_buttons, daemon=True).start()
            threading.Thread(target=self.follow, daemon=True).start()
        if self.session != health["sessionId"]:
            raise ValueError("Game session changed. Reconnect the plugin.")
        if role != self.role:
            if self.events is not None:
                from bridge_control.journal import ActionJournal
                self.send(self.api.declaration("dsh", model, integrated=True,
                                               resolve=bool(self.slot and hasattr(ActionJournal, "step_failure"))))
            else:
                self.send(dict(source="IDENTITY", mode=role))
            self.role = role

    def close(self):
        with self.lock:
            if self.process and not self.process.stdin.closed:
                self.process.stdin.close()


async def run(options):
    if options.companion and sys.platform == "win32" and os.environ.get("GB_DSH_HOST") == "1":
        contain_companion()
    port = getattr(options, "port", 18765)
    writes = ("bridge_act", "bridge_act_batch")
    epoch = 0
    server = create_server(port, options.play_slot, interrupted=lambda: bool(
        options.desktop and pet and pet.epoch != epoch))
    inbox = host_inbox or queue.Queue()
    pet = Pet(options.companion, inbox if options.desktop else None, options.play_slot, port) if options.companion else None
    latest_epoch = None
    action_epoch = None
    last_action = None
    game = None
    owner = None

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
                or (options.desktop and health.get("humanControl") is not False)
                or health.get("governanceState") != "AUTONOMOUS"):
            raise ToolError("Cannot release an active or unresolved command.")
        owner = None
        if pet:
            pet.bound = False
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
        nonlocal latest_epoch, action_epoch
        latest_epoch = action_epoch = None
        resume = False
        if not owner or msg["session"] != game:
            raise ValueError("请先在 DSH 里观察本局")
        kind = msg["button"]["action"]
        if kind not in ("question", "handback", "take"):
            raise ValueError("未知操作")
        if kind in ("take", "handback"):
            h = await call("bridge_health", {})
            if h.get("sessionId") != game or uuid.UUID(hex=game).hex != game or not h.get("ok"):
                raise ValueError("游戏会话已改变")
            hold = Path(os.environ["LOCALAPPDATA"]) / "ChronoArkGameBridge" / ("human-" + game + ".hold")
            # The game checks only existence. Keep the marker attributable across a plugin restart.
            marker = "dsh:" + hashlib.sha256((game + ":" + owner).encode()).hexdigest()
            if kind == "take":
                if h.get("humanControl") is False:
                    with hold.open("x", encoding="ascii") as file:
                        file.write(marker)
                return
            if h.get("humanControl") is not True or h.get("actionInFlight") is not False:
                raise ValueError("尚未完成接管")
            if not options.play_slot or h.get("governanceState") != "AUTONOMOUS":
                raise ValueError("当前只读或需要对账，未续玩")
            from desktop_pet import granted
            resume = granted(h, options.play_slot)
            world = pet.api.request(port, "/world-snapshot")
            slot = world.get("activeSaveSlot")
            # Before slot selection the player can still ask a question. End that
            # hold only in read-only mode, never schedule a follow-up from here.
            menu_only = (slot is None and world.get("sceneMode") in ("intro", "title", "save_select")
                         and h.get("requiresPlayerGrant") is True and not h.get("writeSlot"))
            matches = (isinstance(slot, dict) and slot.get("slotName") == options.play_slot
                       and slot.get("index") == int(options.play_slot[4:])-1)
            if world.get("sessionId") != game or not (matches or menu_only):
                raise ValueError("存档未确认，未续玩")
            if last_action:
                check = await call("bridge_result", dict(session_id=game, command_id=last_action))
                receipt = check.get("result") or {}
                succeeded = receipt.get("ok") is True and receipt.get("status") in (
                    "SUCCEEDED", "SUCCEEDED_AWAITING_MODAL_CHOICE")
                rejected = (check.get("verifiedNotStarted") is True and receipt.get("status") == "REJECTED"
                            and receipt.get("ok") is False and receipt.get("commandId") == last_action)
                if check["httpStatus"] != 200 or not (succeeded or rejected):
                    from bridge_control.journal import ActionJournal
                    journal = ActionJournal(game, options.play_slot)
                    if not hasattr(journal, "resolution") or not journal.resolution(last_action):
                        raise ValueError("上个动作待核实，未续玩")
            # Recheck after potentially slow snapshot and receipt reads.
            h = await call("bridge_health", {})
            if (h.get("sessionId") != game or h.get("humanControl") is not True
                    or h.get("actionInFlight") is not False or not h.get("ok")
                    or h.get("governanceState") != "AUTONOMOUS"):
                raise ValueError("控制权发生变化，请重新检查")
            resume = resume and granted(h, options.play_slot)
            if menu_only and (h.get("requiresPlayerGrant") is not True or h.get("writeSlot")):
                raise ValueError("授权已变化，请重新核实存档")
            if not hold.is_file() or hold.read_bytes() != marker.encode("ascii"):
                raise ValueError("请从发起接管的原会话交还控制权")
            hold.unlink()
        asking = kind == "question"
        for _ in range(24):
            h = await call("bridge_health", {})
            if h.get("sessionId") != game or not h.get("ok"):
                raise ValueError("游戏已切换，请重新连接")
            if h.get("humanControl") is asking and h.get("actionInFlight") is False:
                break
            await asyncio.sleep(.12)
        else:
            raise ValueError("控制权尚未确认，未发送")
        question = msg["button"].get("question", "").strip()
        if asking:
            if not question or len(question) > 320:
                raise ValueError("请重新输入问题")
        else:
            if h.get("governanceState") != "AUTONOMOUS":
                raise ValueError("当前需要对账，未续玩")
            if not resume or not granted(h, options.play_slot):
                warn("已结束接管，当前只读。按 F8 核对游戏授权。")
                return
        print(json.dumps(dict(event=kind, agent=owner, session=game, question=question,
                              last=last_action, questionId=msg["button"].get("questionId"), requestId=str(uuid.uuid4()))), flush=True)

    definitions = [dict(name=t.name, description=t.description, parameters=t.input_schema)
                   for t in await server.list_tools()]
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

    try:
        if host_inbox is None:
            threading.Thread(target=receive, args=(inbox,), daemon=True).start()
        while True:
            req = inbox.get()
            if req is None:
                break
            if "button" in req:
                if req["session"] != pet.session or not pet.bound:
                    continue
                try:
                    await button(req)
                except (ValueError, ToolError, OSError) as exc:
                    if req["button"]["action"] == "question":
                        with contextlib.suppress(OSError,ValueError):
                            pet.send(dict(source="DELIVERY",questionId=req["button"].get("questionId"),mode="failed"))
                    if isinstance(exc, (ToolError, OSError)):
                        warn(MESSAGES["connection" if isinstance(exc, OSError) else "blocked"][0])
                    else:
                        warn(str(exc))
                continue
            if "delivery" in req:
                if not pet or req.get("session") != game or req.get("agent") != owner:
                    continue
                if req.get("kind") == "question":
                    with contextlib.suppress(OSError, ValueError):
                        pet.send(dict(source="DELIVERY",questionId=req.get("questionId"),mode="ok" if req["delivery"] else "failed"))
                if not req["delivery"]:
                    warn("会话未收到消息，请回到 DSH 检查")
                continue
            reply = dict(id=req["id"])
            try:
                if req.get("list"):
                    reply["value"] = definitions
                else:
                    name, agent = req["tool"], req["agent"]
                    if owner and owner != agent and name not in ("bridge_health", "bridge_result"):
                        raise ToolError("GameBridge is active in another DSH session.")
                    if name in (*writes, "bridge_inspect", "bridge_choices", "bridge_reconcile") and owner != agent:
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
                    if name in writes:
                        action_epoch = epoch
                        latest_epoch = None
                    value = await call(name, req["args"])
                    if name in writes:
                        if name == "bridge_act" and value.get("httpStatus") != 403:
                            last_action = req["args"].get("command_id")
                        for receipt in value.get("receipts", []):
                            if receipt.get("httpStatus") != 403:
                                last_action = receipt["result"].get("commandId") or value.get("offendingCommandId")
                        if value.get("nextObservation") and (not pet or pet.epoch == epoch):
                            latest_epoch = epoch
                            action_epoch = None
                    if name == "bridge_observe":
                        if agent != owner:
                            latest_epoch = None
                        owner = agent
                        if pet:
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
                            and value.get("ok") and value.get("sessionId")
                            and value.get("governanceState") == "AUTONOMOUS"
                            and value.get("actionInFlight") is False):
                        if game and game != value["sessionId"]:
                            game = owner = last_action = latest_epoch = action_epoch = None
                        if pet.session and (pet.session != value["sessionId"] or
                                            not pet.process or pet.process.poll() is not None):
                            pet.close()
                            pet = Pet(options.companion, inbox, options.play_slot, port)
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
                kind = next((k for k in MESSAGES if f"GB_HELP[{k}]" in message), None)
                if not kind:
                    kind = tool_help(message)
                    message = explain(message, kind)
                notify(kind, req.get("agent"), req.get("args") or {})
                reply["error"] = message
            print(json.dumps(reply), flush=True)
    finally:
        if pet:
            if pet.process and pet.process.poll() is None:
                with contextlib.suppress(OSError, subprocess.TimeoutExpired):
                    pet.process.kill()
                    pet.process.wait(timeout=0.1)
            if pet.temp:
                with contextlib.suppress(OSError):
                    pet.temp.cleanup()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--desktop", action="store_true")
    parser.add_argument("--play-slot")
    parser.add_argument("--port", type=int, default=18765)
    parser.add_argument("--companion", type=Path)
    asyncio.run(run(parser.parse_args()))
