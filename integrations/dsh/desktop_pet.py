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
    return bool(slot) and (not h.get("requiresPlayerGrant") or h.get("writeSlot") == slot)


def step_card(journal, health, note=""):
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
    session, slot = journal.scope
    allowed = (failure["unknown"] and health.get("ok") is True and health.get("sessionId") == session
               and health.get("writeSlot") == slot and health.get("actionInFlight") is False
               and not health.get("activeCommandId"))
    return dict(failure, source="STEP", canResolve=allowed, note=note)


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
    journal = ActionJournal(session, slot) if slot and hasattr(ActionJournal, "step_failure") else None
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
            except (TypeError, ValueError, RuntimeError, OSError):
                card = dict(last_card or {"source": "STEP"}, canResolve=False)
            if card != last_card:
                yield card
                last_card = card
        time.sleep(.3)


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
    if not exe.exists():
        fw = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"
        refs = ["/r:" + str(fw / "WPF" / (lib + ".dll")) for lib in
                ("PresentationFramework", "PresentationCore", "WindowsBase")]
        subprocess.run([fw / "csc.exe", "/nologo", "/target:winexe", "/main:DesktopPet", "/codepage:65001",
                        "/out:" + str(exe), "/r:System.Xaml.dll", "/r:System.Web.Extensions.dll",
                        *refs, *resources, *sources], check=True, stdout=sys.stderr)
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
