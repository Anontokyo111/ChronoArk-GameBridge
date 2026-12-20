"""Standalone Windows companion. No game decisions or prompt injection."""
import argparse
from concurrent.futures import ThreadPoolExecutor, wait
from contextlib import contextmanager, suppress
import json
import os
from pathlib import Path
import queue
import re
import sqlite3
import subprocess
import sys
import threading
import uuid

ROOT = Path(__file__).resolve().parents[1]
if (ROOT / "desktop_pet.py").is_file():  # Companion archive beside Connect
    sys.path[:0] = [str(ROOT), str(ROOT.parent / "GameBridge-Connect/app")]
else:
    sys.path[:0] = [str(ROOT / "integrations/dsh"), str(ROOT)]

import desktop_pet as pet
from bridge_control.journal import ActionJournal
if (ROOT / "desktop_pet.py").is_file():
    from pet_chat import PetChat  # Companion archive
else:
    from bridge_control.pet_chat import PetChat


def valid_health(h, *, probe=False, port=None):
    if not isinstance(h, dict) or h.get("ok") is not True:
        return False
    if port is not None and "httpPort" in h and (type(h["httpPort"]) is not int or h["httpPort"] != port):
        return False
    # Older builds omit both version fields. Never accept an explicit mismatch.
    versions = ("protocolVersion", "schemaVersion")
    if any(key in h for key in versions):
        if not all(type(h.get(key)) is int and h[key] == 1 for key in versions):
            return False
    elif probe and "sessionId" not in h:
        return True  # Legacy slot hint only. Launch always requires a session.
    session = h.get("sessionId")
    return isinstance(session, str) and bool(session.strip())


def control(port, session, slot, host, action):
    if not re.fullmatch("[0-9a-f]{32}", session):
        raise ValueError("会话无效")
    journal = ActionJournal(session, slot)
    hold = journal.path.parent / ("human-" + session + ".hold")
    marker = f"companion:{host}:{port}:{slot}".encode("ascii")

    def matches(active):
        return (isinstance(active, dict) and active.get("slotName") == slot
                and type(active.get("index")) is int and active["index"] == int(slot[4:]) - 1)

    def check(human):
        h = pet.request(port, "/health")
        if (not valid_health(h, port=port) or h.get("sessionId") != session
                or h.get("humanControl") is not human):
            raise ValueError("控制权已变化")
        if h.get("writeSlot") not in (None, slot):
            raise ValueError("授权存档不符")
        if not human and active_slot(port, h) != slot:
            raise ValueError("当前存档已变化")
        if human and (h.get("actionInFlight") is not False or h.get("activeCommandId")
                      or journal.pending()):
            raise ValueError("动作或存档待核对，保留接管")

    if action == "take":
        check(False)
        with hold.open("xb") as out:
            out.write(marker)
    elif action == "question":
        h = pet.request(port, "/health")
        if (not valid_health(h, port=port) or h.get("sessionId") != session or h.get("humanControl") is not True
                or active_slot(port, h) != slot or h.get("actionInFlight") is not False or h.get("activeCommandId")):
            raise ValueError("请先接管并等待当前动作结束")
    elif action == "handback":
        check(True)
        world = pet.request(port, "/world-snapshot")
        active = world.get("activeSaveSlot")
        menu = active is None and world.get("sceneMode") in ("intro", "title", "save_select")
        if world.get("sessionId") != session or not (menu or matches(active)):
            raise ValueError("存档不符，保留接管")
        check(True)
        if hold.read_bytes() != marker:
            raise ValueError("请在原接管方交还")
        hold.unlink()
    else:
        raise ValueError("未知按钮")


def cue(line, session, notes):
    # Never forward a file's source, button, host, or resolution fields to WPF.
    try:
        item = json.loads(line)
        if not isinstance(item, dict) or item.get("session") != session:
            return
        if item.get("source") == "NOTE":
            cid, note = item["commandId"], item["note"]
            if (isinstance(cid, str) and isinstance(note, str) and 0 < len(note) <= 120
                    and len(note.splitlines()) == 1):
                notes.clear()
                notes[cid] = note
        elif item.get("source") == "AVATAR":
            return pet.public_cue(dict(speech=item.get("speech", ""), motion=item.get("motion", "idle"),
                                       expression=item.get("expression", "idle")))
    except (ValueError, KeyError, TypeError, AttributeError):
        return


def reply_cue(row):
    return dict(source="AVATAR", speech=row["text"], motion=row["motion"], expression=row["expression"])


def deliver(chat, after, send):
    """Synchronous consumer. The desktop pipe uses ReplyDisplay for asynchronous ACKs."""
    for row in chat.replies(after):
        send(reply_cue(row))
        after = row["id"]
    return after


class ReplyDisplay:
    """Only one outstanding reply, so a later ACK can never skip an earlier one."""
    def __init__(self, chat):
        self.chat = chat
        self.after = chat.displayed()
        self.pending = None
        self.lock = threading.Lock()
        self.confirmed = False

    def acknowledge(self, token):
        with self.lock:
            if self.pending and token == self.pending[0]:
                self.confirmed = True
        # Commit on ACK, even if the game or window closes before the next poll.
        # A temporary lock keeps the ACK in memory for flush() to retry.
        with suppress(sqlite3.Error, OSError):
            self.flush()

    def flush(self):
        with self.lock:
            if self.confirmed:
                self.chat.mark_displayed(self.pending[1])
                self.after = self.pending[1]
                self.pending = None
                self.confirmed = False

    def poll(self, send):
        self.flush()
        with self.lock:
            if self.pending:
                return
            after = self.after
        rows = self.chat.replies(after)
        if rows:
            row = rows[0]
            token = uuid.uuid4().hex
            with self.lock:
                self.pending = (token, row["id"])
            send(dict(reply_cue(row), cueId=token))


def _agent_events(session, slot, bound, port, notes):
    try:
        yield from pet.agent(session, slot, bound, port, notes)
    except AttributeError as exc:
        # The shared agent calls health.get before bound() can validate the
        # payload. A non-object JSON response invalidates this connection.
        if exc.name != "get" or not isinstance(exc.obj, (type(None), list, str, int, float)):
            raise


class ChildJob:
    """Assign the suspended child before it can start a renderer."""
    def __init__(self, child):
        import ctypes as c
        from ctypes import wintypes as w

        class Limits(c.Structure):
            _fields_ = [("times", c.c_int64 * 2), ("flags", w.DWORD),
                        ("working_set", c.c_size_t * 2), ("count", w.DWORD),
                        ("affinity", c.c_size_t), ("priority", w.DWORD), ("schedule", w.DWORD),
                        ("io", c.c_uint64 * 6), ("memory", c.c_size_t * 4)]

        self.kernel = k = c.WinDLL("kernel32", use_last_error=True)
        k.CreateJobObjectW.restype = w.HANDLE
        self.handle = w.HANDLE(k.CreateJobObjectW(None, None))
        if not self.handle:
            raise c.WinError(c.get_last_error())
        try:
            limits = Limits(flags=0x2000)  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            process = w.HANDLE(int(child._handle))
            if (not k.SetInformationJobObject(self.handle, 9, c.byref(limits), c.sizeof(limits))
                    or not k.AssignProcessToJobObject(self.handle, process)):
                raise c.WinError(c.get_last_error())
            # Popen closes the primary thread handle before returning.
            if c.WinDLL("ntdll").NtResumeProcess(process) != 0:
                raise OSError("无法启动桌宠进程")
        except BaseException:
            self.close()
            raise

    def close(self):
        self.kernel.CloseHandle(self.handle)


def shutdown(child, job):
    # EOF first. A pipe lock must not defeat the grace period.
    def eof():
        with suppress(OSError, ValueError):
            child.stdin.close()
    closer = threading.Thread(target=eof, daemon=True)
    closer.start()
    closer.join(.1)
    try:
        child.wait(timeout=1.5)
    except subprocess.TimeoutExpired:
        if not job and sys.platform != "win32":
            import signal
            with suppress(OSError):
                os.killpg(child.pid, signal.SIGKILL)
        with suppress(OSError):
            child.kill()
    finally:
        if job:
            job.close()  # Also reap renderers if WPF already exited.
    with suppress(subprocess.TimeoutExpired, OSError):
        child.wait(timeout=.5)
    closer.join(.2)
    if child.stdout:
        def close_output():
            with suppress(OSError, ValueError, AttributeError):
                child.stdout.close()
        threading.Thread(target=close_output, daemon=True).start()


@contextmanager
def child_tree(command, env):
    windows = sys.platform == "win32"
    child = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, env=env,
                             creationflags=0x4 if windows else 0, start_new_session=not windows).__enter__()
    job = None
    try:
        if windows and isinstance(child.pid, int):
            try:
                job = ChildJob(child)
            except BaseException:
                child.kill()
                raise
        yield child
    finally:
        shutdown(child, job)


@contextmanager
def pipe_sender(child):
    # One outstanding write at a time. Failure must reach child_tree even when
    # the renderer has stopped draining stdin.
    from concurrent.futures import Future
    writes = queue.SimpleQueue()

    def writer():
        while (item := writes.get()) is not None:
            data, done = item
            try:
                child.stdin.write(data)
                child.stdin.flush()
            except (OSError, ValueError) as exc:
                done.set_exception(exc)
                return
            done.set_result(None)

    def send(data):
        done = Future()
        writes.put(((json.dumps(data) + "\n").encode(), done))
        done.result(timeout=4)

    threading.Thread(target=writer, daemon=True).start()
    try:
        yield send
    finally:
        writes.put(None)


def launch(args):
    binding = f"端口 {args.port} · {args.slot}"
    command = pet.build(pet.HERE)
    declaration = pet.declaration(args.host, args.model)
    declaration["host"]["displayName"] += f" ({args.port} · {args.slot})"
    env = dict(os.environ, GB_AGENT_ROLE=declaration["model"]["family"])
    if args.asset_dir:
        assets = args.asset_dir.resolve(strict=True)
        if (assets / "rig.json").is_file():
            command.append(assets)
        if (assets / "native/live2d").is_dir():
            env["GB_CUBISM_LIB"] = str(assets / "native")
        for role in ("gpt", "deepseek"):
            models = list((assets / role).glob("*.model3.json"))
            if len(models) == 1:
                env["GB_MODEL_" + role.upper()] = str(models[0])
    # Compilation may take time. Recheck the selected instance immediately before launch.
    if getattr(args, "auto", False) and hasattr(args, "session") and not args.session:
        raise ValueError(f"{binding} 扫描未确认会话，请重新连接。")
    h = _health(args.port)
    if not h or not h.get("sessionId") or getattr(args, "session", None) not in (None, h["sessionId"]):
        raise ValueError(f"{binding} 游戏未连接或实例已变化。")
    if active_slot(args.port, h) != args.slot:
        raise ValueError(f"{binding} 当前存档不匹配，请载入目标存档后重新打开桌宠。")
    session = h["sessionId"]
    chat = None
    display = None
    chat_unavailable = False
    notes = {}
    events = queue.Queue()
    offset = args.cues.stat().st_size if args.cues and args.cues.exists() else 0
    with child_tree(command, env) as child, pipe_sender(child) as send:
        def buttons():
            for line in child.stdout:
                event = json.loads(line)
                if "ack" in event:
                    if display:
                        display.acknowledge(event["ack"])
                else:
                    events.put(event)

        last_pilot = current = None

        def bound():
            nonlocal current
            try:
                current = pet.request(args.port, "/health")
            except (OSError, ValueError):
                return False
            return (valid_health(current, port=args.port) and current["sessionId"] == session
                    and active_slot(args.port, current) == args.slot)

        threading.Thread(target=buttons, daemon=True).start()
        send(declaration)
        offline = False
        for item in _agent_events(session, args.slot, bound, args.port, notes):
            if child.poll() is not None:
                break
            was_offline = offline
            show_binding = False
            if item and item.get("source") == "PILOT":
                show_binding = last_pilot is None or was_offline
                last_pilot = item
                offline = item["mode"] in ("offline", "unbound")
                if item["mode"] == "unbound":
                    item = dict(item, mode="offline", slot="")
                    send(dict(source="NOTICE", speech=f"{binding} 不匹配，聊天和控制已冻结。"))
            if offline or was_offline:
                # Never replay a button press when the connection recovers.
                while not events.empty():
                    button = events.get_nowait()
                    if button.get("action") == "question":
                        send(dict(source="DELIVERY", questionId=button.get("questionId"), mode="failed"))
                    elif button.get("action") == "resolve":
                        send(dict(source="RESOLUTION_FAILED", commandId=button.get("commandId")))
                    else:
                        send(dict(source="NOTICE", speech="游戏连接中断，切换失败。"))
            if item and (not offline or item.get("source") == "PILOT"):
                send(item)
            if offline:
                if display:
                    with suppress(sqlite3.Error, OSError):
                        display.flush()
                continue
            if show_binding:
                send(dict(source="NOTICE", speech=f"已连接 · {binding}"))
            try:
                if chat is None:
                    candidate = PetChat(session, args.slot, timeout=.05)
                    display = ReplyDisplay(candidate)
                    chat = candidate
                display.poll(send)
            except (sqlite3.Error, OSError):
                if not chat_unavailable:
                    send(dict(source="NOTICE", speech="聊天暂不可用，正在重试。接管和人工核对仍可用。"))
                chat_unavailable = True
            else:
                if chat_unavailable:
                    send(dict(source="NOTICE", speech="聊天已恢复。"))
                chat_unavailable = False
            while not events.empty():
                button = events.get_nowait()
                if button.get("action") == "verify":
                    if last_pilot and bound() and type(current.get("humanControl")) is bool:
                        mode = ("agent" if not current["humanControl"] else
                                "human" if current.get("actionInFlight") is False else "draining")
                        send(dict(last_pilot, mode=mode, requestId=button.get("requestId")))
                    continue
                if button.get("action") == "question":
                    try:
                        if chat_unavailable:
                            raise ValueError("聊天暂不可用")
                        control(args.port, session, args.slot, args.host, "question")
                        chat.ask(button["question"])
                        mode = "queued"
                    except (KeyError, ValueError, OSError, RuntimeError, sqlite3.Error):
                        mode = "failed"
                    send(dict(source="DELIVERY", questionId=button.get("questionId"), mode=mode))
                elif button.get("action") == "resolve":
                    if bound():
                        pet.handle_resolution(args.port, session, args.slot, button, send)
                    else:
                        send(dict(source="RESOLUTION_FAILED", commandId=button.get("commandId")))
                else:
                    try:
                        control(args.port, session, args.slot, args.host, button["action"])
                    except (OSError, ValueError, RuntimeError):
                        send(dict(source="NOTICE", speech="切换失败，请核对存档、待确认动作及接管来源。"))
            if args.cues and args.cues.is_file():
                with args.cues.open("rb") as stream:
                    stream.seek(offset if args.cues.stat().st_size >= offset else 0)
                    for _ in range(32):
                        line = stream.readline(4096)
                        if not line.endswith(b"\n") and len(line) < 4096:
                            break
                        offset = stream.tell()
                        event = cue(line, session, notes)
                        if event:
                            send(event)
    if display:
        with suppress(sqlite3.Error, OSError):
            display.flush()


def _health(port):
    try:
        health = pet.request(port, "/health")
    except (OSError, ValueError, RecursionError, StopIteration):
        return None
    if not valid_health(health, probe=True, port=port):
        return None
    return health


def _probe(port, legacy=None):
    health = _health(port)
    if not health:
        return False, None, None
    if legacy is not None and "activeSaveSlot" not in health:
        legacy[port] = health
    return True, active_slot(port, health), health.get("sessionId")


def detect_slot(port):
    return _probe(port)[:2]


def active_slot(port, health):
    slot = health.get("activeSaveSlot")
    if "activeSaveSlot" not in health:
        # Legacy writeSlot is a grant, not proof of the currently loaded save.
        session = health.get("sessionId")
        if not isinstance(session, str) or not session.strip():
            return None
        try:
            world = pet.request(port, "/world-snapshot")
        except (OSError, ValueError, RecursionError):
            return None
        if not isinstance(world, dict) or world.get("ok", True) is not True or world.get("sessionId") != session:
            return None
        slot = world.get("activeSaveSlot")
        if not isinstance(slot, dict):
            return None
    if isinstance(slot, dict):
        name = slot.get("slotName")
        if type(slot.get("index")) is not int or name != f"Save{slot['index'] + 1}":
            return None
        slot = name
    if health.get("writeSlot") not in (None, slot):
        return None
    if isinstance(slot, str) and re.fullmatch(r"Save[1-9][0-9]*", slot):
        return slot
    return None


def discover(port, slot, *, identity=False):
    if port is not None:
        found, active, session = _probe(port)
        if not found or (identity and not session):
            raise ValueError(f"端口 {port} 未确认 GameBridge 会话。请先启动《超时空方舟》并核对端口。")
        if not active or slot not in (None, active):
            target = f"存档 {slot}" if slot else "目标存档"
            raise ValueError(f"端口 {port} 当前存档为 {active or '未确认'}，请载入{target}后重试。")
        return (port, active, session) if identity else (port, active)
    ports = list(range(18765, 18775))
    found = False
    pool = ThreadPoolExecutor(max_workers=len(ports))
    try:
        legacy = {}
        first = ports.pop(0)
        preferred = pool.submit(_probe, first, legacy)
        wait([preferred], timeout=.1)
        probes = {pool.submit(_probe, p, legacy): p for p in ports}
        probes[preferred] = first
        # Launch waits for every bounded HTTP probe. A quick slot hint may
        # return earlier, but cannot authorize a launch.
        done, pending = wait(probes, timeout=6.5 if identity else .7)
        if identity and pending:
            raise ValueError("扫描超时，无法确认唯一实例，请指定 --port。")
        matches, hints = [], []
        for future in done:
            ok, active, session = future.result()
            found |= ok
            if active and slot in (None, active):
                (matches if session else hints).append((probes[future], active, session))
    finally:
        pool.shutdown(wait=False, cancel_futures=True)
    choices = matches or hints
    if len(choices) > 1:
        raise ValueError("多个匹配的游戏实例，请用 --port 指定端口：" +
                         ", ".join(str(p) for p, _, _ in sorted(choices)))
    if choices:
        candidate, active, session = choices[0]
        if candidate in legacy:
            # The legacy health response cannot pin a slot across the scan.
            with suppress(StopIteration):
                if active_slot(candidate, legacy[candidate]) != active:
                    raise ValueError("扫描期间存档发生变化，请重新连接。")
        return choices[0] if identity else choices[0][:2]
    if found:
        raise ValueError(f"未找到{slot or '当前存档'}。请在《超时空方舟》中载入存档后，再打开桌宠。")
    raise ValueError("未连接到 GameBridge。请先启动《超时空方舟》，启用 GameBridge 并载入存档，再打开桌宠。")


def report_error(message):
    if sys.platform == "win32" and (sys.stderr is None or Path(sys.executable).name.lower() == "pythonw.exe"):
        import ctypes
        ctypes.windll.user32.MessageBoxW(None, message, "GameBridge 桌宠", 0x30)
    else:
        print(message, file=sys.stderr)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--auto", action="store_true")
    parser.add_argument("--host", choices=pet.HOSTS)
    parser.add_argument("--model")
    parser.add_argument("--slot")
    parser.add_argument("--port", type=int, help="仅连接指定端口。--auto 省略此项时才扫描多个端口。")
    parser.add_argument("--asset-dir", type=Path)
    parser.add_argument("--cues", type=Path, help="Optional append-only UTF-8 JSONL")
    args = parser.parse_args(argv)
    if (args.slot is not None and not re.fullmatch("Save[1-9][0-9]*", args.slot)
            or args.port is not None and not 1 <= args.port <= 65535):
        parser.error("Invalid slot or port")
    if not args.auto and None in (args.host, args.model, args.slot):
        parser.error("请提供 --host、--model 和 --slot，或使用 --auto")
    try:
        if args.auto:
            args.host = args.host or "mcp"
            args.model = args.model or "auto"
            args.port, args.slot, args.session = discover(args.port, args.slot, identity=True)
        else:
            args.port = args.port or 18765
        launch(args)
    except RuntimeError:
        report_error("无法读取上次操作记录，已停止连接，请勿重复执行。请保留原记录并检查读取权限。")
        return 1
    except (ValueError, OSError, subprocess.SubprocessError) as exc:
        report_error(f"桌宠启动失败：{exc}")
        return 1


if __name__ == "__main__":
    sys.exit(main())
