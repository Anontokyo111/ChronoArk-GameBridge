"""Local presentation adapter for DSH. No game policy or model downloads."""
import hashlib
from http.client import HTTPConnection, HTTPException
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time

HERE = Path(__file__).resolve().parent
CACHE = Path(os.environ["LOCALAPPDATA"]) / "ChronoArkGameBridge" / "companion"
MOTIONS = "idle tilt nod shake wave celebrate defeat surprise bow".split()
EXPRESSIONS = "idle thinking confident confused worried happy".split()


def role_for(model):
    name = (model or "").lower().split("/")[-1]
    if re.search(r"(^|[-_.: ])deepseek($|[-_.: ])", name):
        return "deepseek"
    if re.search(r"(^|[-_.: ])(gpt[0-9]*|chatgpt|codex|o[134])($|[-_.: ])", name):
        return "gpt"
    return "gemini"


def public_cue(data):
    speech = data["speech"]
    if (len(speech)>32 or any(c in speech for c in "<>\r\n") or data["motion"] not in MOTIONS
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


def agent(session, slot, bound, port=18765):
    previous = None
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
            current = ("offline", "")
        if current != previous:
            yield dict(source="PILOT", session=session, mode=current[0], slot=current[1])
            previous = current
        else:
            yield None
        time.sleep(.3)


def build(directory):
    sources = [HERE/name for name in ("Actor.cs","AvatarLayer.cs","Beacon.cs","DesktopPet.cs")]
    key = hashlib.sha256(b"".join(p.read_bytes() for p in sources)).hexdigest()[:16]
    CACHE.mkdir(parents=True,exist_ok=True)
    exe = CACHE / ("DshPet-" + key + ".exe")
    if not exe.exists():
        fw = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"
        refs = ["/r:" + str(fw / "WPF" / (lib + ".dll")) for lib in
                ("PresentationFramework", "PresentationCore", "WindowsBase")]
        subprocess.run([fw / "csc.exe", "/nologo", "/target:winexe", "/main:DesktopPet", "/codepage:65001",
                        "/out:" + str(exe), "/r:System.Xaml.dll", "/r:System.Web.Extensions.dll",
                        *refs, *sources], check=True, stdout=sys.stderr)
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
