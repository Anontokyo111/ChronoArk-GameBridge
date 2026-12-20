"""Local presentation adapter for GameBridge hosts. No game policy or model downloads."""
import hashlib
from http.client import HTTPConnection, HTTPException
import inspect
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
CACHE = Path(os.getenv("LOCALAPPDATA") or Path.home()) / "ChronoArkGameBridge" / "companion"
MOTIONS = "idle tilt nod shake wave celebrate defeat surprise bow".split()
EXPRESSIONS = "idle thinking confident confused worried happy".split()


HOSTS = {"dsh": "DSH", "antigravity": "Antigravity", "codex": "Codex", "mcp": "MCP"}


def declaration(host, model, *, integrated=False, resolve=True):
    # A standalone process cannot inject prompts, even when launched for DSH.
    live = integrated and host == "dsh"
    return dict(source="HOST", host=dict(id=host, displayName=HOSTS[host]),
                model=dict(family=role_for(model)),
                capabilities=dict(observe=True, express=True, takeover=True, ask=live, chat=not live,
                                  resume=live, resolveUnknown=resolve))


def role_for(model):
    name = (model or "").lower().split("/")[-1]
    if re.search(r"(^|[-_.: ])deepseek($|[-_.: ])", name):
        return "deepseek"
    if re.search(r"(^|[-_.: ])(gpt[0-9]*|chatgpt|codex|o[134])($|[-_.: ])", name):
        return "gpt"
    return "gemini"


def public_cue(data):
    speech = data["speech"]
    if (not isinstance(speech, str) or len(speech)>32 or any(c in speech for c in "<>\r\n") or data["motion"] not in MOTIONS
            or data["expression"] not in EXPRESSIONS or
            (not speech.strip() and data["motion"] == data["expression"] == "idle")):
        return None
    return dict(data, source="AVATAR")


def request(port, route):
    conn = HTTPConnection("127.0.0.1", port, timeout=3)
    try:
        conn.request("GET", route)
        response = conn.getresponse()
        if response.status != 200:
            raise ValueError("游戏连接中断")
        return json.load(response)
    except HTTPException as exc:
        raise ValueError("游戏连接中断") from exc
    finally:
        conn.close()


def granted(h, slot):
    required = h.get("requiresPlayerGrant")
    return bool(slot) and (required is False or (required is True and h.get("writeSlot") == slot))


def _snapshot_matches(state, session, slot, *, battle=False):
    if not isinstance(state, dict) or state.get("sessionId") != session:
        return False
    active = state.get("activeSaveSlot")
    if battle and active is None:
        return True
    return (isinstance(active, dict) and active.get("slotName") == slot
            and type(active.get("index")) is int and active["index"] == int(slot[4:]) - 1)


def resolution_problem(journal, health, cid, client):
    """Read-only preflight. resolve_unknown repeats the checks under its own interlock."""
    session, slot = journal.scope
    if (health.get("ok") is not True or health.get("sessionId") != session
            or health.get("actionInFlight") is not False or health.get("activeCommandId") is not None):
        return "游戏未连接或动作尚未结束，请等原回执。"
    if (not re.fullmatch(r"[a-zA-Z0-9_-]{1,80}", cid)
            or not re.fullmatch(r"[a-zA-Z0-9_-]{1,80}", session)
            or not re.fullmatch("Save[1-9][0-9]*", slot)):
        return "原操作标识不完整。"
    record = journal.pending().get(cid)
    if (not record or journal.ambiguous(cid)
            or not re.fullmatch("[0-9a-f]{64}", record.request_fingerprint or "")):
        return "原操作记录缺失或无法唯一核对。"
    code, result = client.get_result(cid)
    if code == 404:
        return "游戏里查不到这次操作的原回执，无法判断是否生效。"
    if (code not in (200, 504) or not isinstance(result, dict)
            or result.get("commandId") != cid or result.get("ok") is not False
            or result.get("commandType") != record.command_type
            or result.get("requestFingerprint") != record.request_fingerprint
            or result.get("sessionId", session) != session or result.get("writeSlot", slot) != slot):
        return "原回执与本次操作不匹配。"
    if record.reason == "FAILED:PHOENIX_DONT_ACT" or result.get("errorCode") == "PHOENIX_DONT_ACT":
        from bridge_control.outcomes import PHOENIX_STOP, ResultClassification
        from bridge_control.results import classify_recorded_command_result
        classified = classify_recorded_command_result(result, code, record)
        if code != 200 or classified.kind != ResultClassification.SAFE_STOP or classified.reason != PHOENIX_STOP:
            return "无法核实凤凰拒绝行动的原回执。"
    elif result.get("status") != "OUTCOME_UNKNOWN":
        return "原回执已有其他结果，请先在会话中核对。"
    world, battle = result.get("worldSnapshot"), result.get("snapshot")
    if ((world is not None and not _snapshot_matches(world, session, slot))
            or (battle is not None and (not isinstance(battle, dict)
                or not _snapshot_matches(battle.get("state"), session, slot, battle=True)))):
        return "原回执中的游戏会话或存档不匹配。"
    if (health.get("writeSlot") != slot
            or (health.get("activeSaveSlot", slot) != slot and not _snapshot_matches(health, session, slot))
            or not isinstance(health.get("grantId"), str)
            or not health["grantId"].strip() or type(health.get("humanControl")) is not bool
            or type(health.get("inBattle")) is not bool):
        return "请先核实当前存档及授权。"
    state = client.world_snapshot()
    if not _snapshot_matches(state, session, slot):
        return "当前存档与原操作不匹配。"
    if health["inBattle"]:
        state = client.decision_snapshot().get("state")
        if not _snapshot_matches(state, session, slot, battle=True) or state.get("inBattle") is not True:
            return "当前战斗尚未确认。"
    observed = state.get("stateHash")
    if not isinstance(observed, str) or observed.strip().lower() in ("", "hash_err"):
        return "当前画面尚未稳定。"
    return ""


def step_card(journal, health, note="", *, client=None):
    step = journal.step_failure
    try:
        inspect.signature(step).bind(health)
    except TypeError:
        failure = step()
        # Legacy Connect synthesizes OUTCOME_UNKNOWN for reservations.
        # report_failure always writes errorMessage, even when empty.
        if (failure and failure["unknown"] and failure.get("errorCode", "OUTCOME_UNKNOWN") == "OUTCOME_UNKNOWN"
                and "errorMessage" not in failure
                and (health.get("ok") is not True or health.get("sessionId") != journal.scope[0]
                     or health.get("actionInFlight") is not False or health.get("activeCommandId"))):
            return dict(source="STEP")
    else:
        failure = step(health)
    if not failure:
        return dict(source="STEP")
    code = failure.get("errorCode")
    unknown = failure["unknown"] or code in ("OUTCOME_UNKNOWN", "RECONCILIATION_REQUIRED")
    auto_show = unknown or code not in ("HUMAN_CONTROL", "CANCELLED_BEFORE_SEND",
                                        "REWARD_PARTIAL_INVENTORY_FULL")
    card = dict(failure, source="STEP", unknown=unknown, autoShow=auto_show, canResolve=False,
                resolutionHint="写入已锁定。正在核对原回执，请保持暂停，禁止重发。" if unknown else "", note=note)
    return checked_card(card, journal, health, client) if unknown and client is not None else card


def checked_card(card, journal, health, client):
    try:
        problem = resolution_problem(journal, health, card["commandId"], client)
    except (AttributeError, ImportError, KeyError, TypeError, ValueError, RuntimeError, OSError, HTTPException):
        problem = "暂时无法核对原回执或当前画面。"
    if problem:
        problem += " 写入仍锁定，禁止重发。请保留记录，在 AI 会话中按原命令编号查回执并对账。仍无回执时保持暂停，联系维护者。"
    return dict(card, canResolve=not problem, resolutionHint=problem)


def resolve_button(client, session, slot, button):
    # Called exclusively from the child window stdout reader. No cue or MCP route.
    from tools.resolve_unknown import resolve_unknown
    if button.get("action") != "resolve":
        raise ValueError("Not a resolution")
    return resolve_unknown(client, session, slot, button["commandId"], button["resolution"])


def handle_resolution(port, session, slot, button, send):
    from bridge_client import GameBridgeClient
    try:
        resolve_button(GameBridgeClient(f"http://127.0.0.1:{port}"), session, slot, button)
    except (ValueError, RuntimeError, OSError, HTTPException, KeyError, TypeError):
        send(dict(source="RESOLUTION_FAILED", commandId=button.get("commandId")))
    else:
        send(dict(source="NOTICE", speech="已记录人工确认。请重新观察，不要重发原命令。"))


def agent(session, slot, bound, port=18765, notes=None):
    from bridge_control.journal import ActionJournal
    from bridge_client import GameBridgeClient
    journal = ActionJournal(session, slot) if slot and hasattr(ActionJournal, "step_failure") else None
    client = GameBridgeClient(f"http://127.0.0.1:{port}", read_timeout_s=1) if journal else None
    previous = last_card = None
    while True:
        try:
            h = request(port, "/health")
            if not h.get("ok") or type(h.get("humanControl")) is not bool:
                raise ValueError()
            if session != h.get("sessionId"):
                return
            mode = "agent"
            if not bound():
                mode = "unbound"
            elif h["humanControl"]:
                mode = "human" if h.get("actionInFlight") is False else "draining"
            current = (mode, slot if granted(h,slot) else "")
        except (ValueError, OSError):
            h = {}
            current = ("offline", "")
        # The standalone pipe discards STEP while detached. Resend the whole
        # state on rebind, including an empty STEP that clears an old lock.
        rebound = (previous is not None and previous[0] in ("offline", "unbound")
                   and current[0] not in ("offline", "unbound"))
        if current != previous:
            yield dict(source="PILOT", session=session, mode=current[0], slot=current[1])
            previous = current
        else:
            yield None
        if journal:
            try:
                card = step_card(journal, h)
                if notes and card.get("commandId") in notes:
                    card["note"] = notes[card["commandId"]]
                if card.get("unknown"):
                    # Show the lock before any potentially slow history/snapshot reads.
                    if rebound or not last_card or not last_card.get("unknown") or card["commandId"] != last_card["commandId"]:
                        yield card
                        last_card = card
                        rebound = False
                    card = checked_card(card, journal, h, client)
            except (TypeError, ValueError, RuntimeError, OSError):
                card = dict(last_card or {"source": "STEP"}, canResolve=False,
                            resolutionHint="记录暂时无法读取，请保持暂停，禁止重发。")
            if rebound or card != last_card:
                yield card
                last_card = card
        time.sleep(.3)


def _compile(exe, resources, sources):
    # Keep a stable lock file per build key. Closing the handle (including on
    # process exit) releases the lock without racing waiters on a new file.
    with exe.with_suffix(".lock").open("a+b") as lock:
        if os.name == "nt":
            import msvcrt
            lock.seek(0)
            msvcrt.locking(lock.fileno(), msvcrt.LK_LOCK, 1)
        else:
            import fcntl
            fcntl.flock(lock, fcntl.LOCK_EX)
        if exe.is_file():
            return
        fw = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"
        refs = ["/r:" + str(fw / "WPF" / (lib + ".dll")) for lib in
                ("PresentationFramework", "PresentationCore", "WindowsBase")]
        with tempfile.TemporaryDirectory(dir=exe.parent) as tmp:
            output = Path(tmp) / exe.name
            subprocess.run([fw / "csc.exe", "/nologo", "/target:winexe", "/main:DesktopPet", "/codepage:65001",
                            "/out:" + str(output), "/r:System.Xaml.dll", "/r:System.Web.Extensions.dll",
                            *refs, *resources, *sources], check=True, stdout=sys.stderr)
            os.replace(output, exe)


def build(directory):
    sources = [HERE/name for name in ("Actor.cs","AvatarLayer.cs","Beacon.cs","DesktopPet.cs")]
    icon = HERE / "pet.ico"
    resources = ["/win32icon:" + str(icon), "/resource:" + str(icon) + ",pet.ico"] if icon.is_file() else []
    digest = hashlib.sha256(b"".join(p.read_bytes() for p in sources))
    if resources:
        digest.update(icon.read_bytes())
    key = digest.hexdigest()[:16]
    CACHE.mkdir(parents=True,exist_ok=True)
    exe = CACHE / ("BridgePet-" + key + ".exe")
    if not exe.is_file():
        _compile(exe, resources, sources)
    os.environ["GB_CUBISM_SCRIPT"] = str(HERE/"cubism_worker.py")
    os.environ["GB_CUBISM_PYTHON"] = sys.executable
    # Optional existing local asset library. The public bundle contains no model or runtime.
    if directory.resolve() == HERE:
        return [exe]  # Standalone installs use explicit model settings only.
    library = directory.resolve().parent
    assets = library.parent/"dist/pet"
    if (assets/"native/live2d").is_dir():
        os.environ.setdefault("GB_CUBISM_LIB",str(assets/"native"))
    for role, name in (("GPT","gpt/outputs/live2d-model-v4/dragon-working.model3.json"),
                       ("DEEPSEEK","ds/dsh-live2d-pet/pets/ds-whale-girl/c_0120.model3.json")):
        path = assets/"source"/name
        if path.is_file():
            os.environ.setdefault("GB_MODEL_"+role,str(path))
    rig = library/"web/gemini"
    return [exe, rig] if (rig/"rig.json").is_file() else [exe]
