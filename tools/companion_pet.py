"""Standalone Windows companion. No game decisions or prompt injection."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from contextlib import closing
import json
import os
from pathlib import Path
import queue
import re
import sqlite3
import subprocess
import sys
import threading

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


def control(port, session, slot, host, action):
    if not re.fullmatch("[0-9a-f]{32}", session):
        raise ValueError("会话无效")
    journal = ActionJournal(session, slot)
    hold = journal.path.parent / ("human-" + session + ".hold")
    marker = f"companion:{host}:{port}:{slot}".encode("ascii")

    def check(human):
        h = pet.request(port, "/health")
        if (h.get("ok") is not True or h.get("sessionId") != session
                or h.get("humanControl") is not human):
            raise ValueError("控制权已变化")
        if h.get("writeSlot") not in (None, slot):
            raise ValueError("授权存档不符")
        if human and (h.get("actionInFlight") is not False or h.get("activeCommandId")
                      or journal.pending()):
            raise ValueError("动作或存档待核对，保留接管")

    if action == "take":
        check(False)
        with hold.open("xb") as out:
            out.write(marker)
    elif action == "question":
        h = pet.request(port, "/health")
        if (h.get("ok") is not True or h.get("sessionId") != session or h.get("humanControl") is not True
                or h.get("writeSlot") not in (None, slot) or h.get("actionInFlight") is not False or h.get("activeCommandId")):
            raise ValueError("请先接管并等待当前动作结束")
    elif action == "handback":
        check(True)
        world = pet.request(port, "/world-snapshot")
        active = world.get("activeSaveSlot")
        menu = active is None and world.get("sceneMode") in ("intro", "title", "save_select")
        matches = (isinstance(active, dict) and active.get("slotName") == slot
                   and type(active.get("index")) is int and active["index"] == int(slot[4:]) - 1)
        if world.get("sessionId") != session or not (menu or matches):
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


def deliver(chat, after, send):
    for row in chat.replies(after):
        send(dict(source="AVATAR", speech=row["text"], motion=row["motion"], expression=row["expression"]))
        after = row["id"]
    return after


def launch(args):
    command = pet.build(pet.HERE)
    declaration = pet.declaration(args.host, args.model)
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
    h = pet.request(args.port, "/health")
    if h.get("ok") is not True or not h.get("sessionId"):
        raise ValueError("游戏未连接")
    if getattr(args, "auto", False) and active_slot(args.port, h) != args.slot:
        raise ValueError("当前存档已变化，请载入目标存档后重新打开桌宠。")
    session = h["sessionId"]
    chat = None
    chat_unavailable = False
    notes = {}
    events = queue.Queue()
    offset = args.cues.stat().st_size if args.cues and args.cues.exists() else 0
    # WPF exits on stdin EOF. Popen otherwise closes stdout first, while
    # the button reader holds its lock waiting for WPF to exit.
    with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, env=env) as child, closing(child.stdin):
        def send(data):
            child.stdin.write((json.dumps(data) + "\n").encode())
            child.stdin.flush()

        def buttons():
            for line in child.stdout:
                events.put(json.loads(line))

        threading.Thread(target=buttons, daemon=True).start()
        send(declaration)
        for item in pet.agent(session, args.slot, lambda: True, args.port, notes):
            if child.poll() is not None:
                break
            if item:
                send(item)
            try:
                if chat is None:
                    candidate = PetChat(session, args.slot, timeout=.05)
                    after = candidate.latest()
                    chat = candidate
                else:
                    after = deliver(chat, after, send)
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
                if button.get("action") == "question":
                    try:
                        if chat_unavailable:
                            raise ValueError("聊天暂不可用")
                        control(args.port, session, args.slot, args.host, "question")
                        chat.ask(button["question"])
                        mode = "ok"
                    except (KeyError, ValueError, OSError, RuntimeError, sqlite3.Error):
                        mode = "failed"
                    send(dict(source="DELIVERY", questionId=button.get("questionId"), mode=mode))
                elif button.get("action") == "resolve":
                    pet.handle_resolution(args.port, session, args.slot, button, send)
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


def detect_slot(port):
    try:
        health = pet.request(port, "/health")
    except (OSError, ValueError):
        return False, None
    if not isinstance(health, dict) or health.get("ok") is not True:
        return False, None
    return True, active_slot(port, health)


def active_slot(port, health):
    slot = health.get("writeSlot") or health.get("activeSaveSlot")
    if not slot and "activeSaveSlot" not in health:
        try:
            world = pet.request(port, "/world-snapshot")
        except (OSError, ValueError):
            return None
        if not isinstance(world, dict) or world.get("sessionId") != health.get("sessionId"):
            return None
        slot = world.get("activeSaveSlot")
        if isinstance(slot, dict):
            name = slot.get("slotName")
            if "index" in slot and (type(slot["index"]) is not int or name != f"Save{slot['index'] + 1}"):
                return None
            slot = name
    if isinstance(slot, str) and re.fullmatch(r"Save[1-9][0-9]*", slot):
        return slot
    return None


def discover(port, slot):
    first = port or 18765
    found, active = detect_slot(first)
    if active and slot in (None, active):
        return first, active
    # Windows can take seconds to refuse each connection. Probe the rest together.
    ports = [p for p in range(18765, 18775) if p != first]
    with ThreadPoolExecutor(max_workers=len(ports)) as pool:
        for candidate, (ok, active) in zip(ports, pool.map(detect_slot, ports)):
            found |= ok
            if active and slot in (None, active):
                return candidate, active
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
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--auto", action="store_true")
    parser.add_argument("--host", choices=pet.HOSTS)
    parser.add_argument("--model")
    parser.add_argument("--slot")
    parser.add_argument("--port", type=int)
    parser.add_argument("--asset-dir", type=Path)
    parser.add_argument("--cues", type=Path, help="Optional append-only UTF-8 JSONL")
    args = parser.parse_args(argv)
    if (args.slot is not None and not re.fullmatch("Save[1-9][0-9]*", args.slot)
            or args.port is not None and not 1 <= args.port <= 65535):
        parser.error("Invalid slot or port")
    if not args.auto:
        if None in (args.host, args.model, args.slot):
            parser.error("请提供 --host、--model 和 --slot，或使用 --auto")
        args.port = args.port or 18765
        launch(args)
        return
    args.host = args.host or "mcp"
    args.model = args.model or "auto"
    try:
        args.port, args.slot = discover(args.port, args.slot)
        launch(args)
    except (ValueError, OSError, subprocess.SubprocessError) as exc:
        report_error(f"桌宠启动失败：{exc}")
        return 1


if __name__ == "__main__":
    sys.exit(main())
