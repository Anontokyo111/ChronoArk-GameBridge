"""Launch a one-shot DSH NEXT headless task with a per-run GameBridge overlay."""
import argparse
from contextlib import nullcontext
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def overlay(slot, port, model):
    args = [str(ROOT / "bridge_mcp.py"), "--port", str(port)]
    if slot:
        args.extend(["--play-slot", slot])
    services = [{"id": name, "disabled": False}
                for name in ("authorization", "credentials", "deepseek-account")]
    return services + [
        {"id": "agent-default-model", "config": {"provider": "deepseek-account", "model": model}},
        {"insert": [{"id": "gamebridge", "name": "@deepseek-ai/dsh-mcp-client", "config": {
            "serverName": "gamebridge", "transport": "stdio", "command": sys.executable,
            "args": args, "toolCallTimeoutMs": 75000, "failOnStartupError": True,
            "reconnect": {"enabled": False},
        }}]},
    ]


def native_entry(slot, companion=None, *, desktop=False, port=18765):
    for name in ("index.mjs", "worker.py"):
        path = ROOT / "integrations/dsh" / name
        if not path.is_file():
            raise ValueError(f"Missing DSH plugin file: {path}")
    config = {"python": sys.executable, "port": port}
    if slot:
        config["playSlot"] = slot
    if companion:
        folder = companion.resolve(strict=True)
        if not (folder / "companion.py").is_file():
            raise ValueError("Expected the GameBridge presentation/desktop directory")
        config["companion"] = str(folder)
    interaction = bool(desktop and companion and slot)
    if interaction:
        config["desktop"] = True
    return {"insert": [{"id": "chronoark-gamebridge",
                        **({"inject": ["tools", "sessionController"]} if interaction else {}),
                        "name": (ROOT / "integrations/dsh/index.mjs").as_posix(), "config": config}]}


def export_bundle(folder, entry):
    """Local installation only. The shim resolves the existing checkout and Python environment."""
    if folder.exists():
        raise FileExistsError(f"Bundle already exists, choose a new directory: {folder}")
    name = "@local/chronoark-gamebridge"
    manifest = {"name": name, "version": "0.1.0", "private": True, "type": "module",
                "description": "GameBridge and optional companion tools for Chrono Ark",
                "exports": {".": "./index.mjs"}, "dsh": {"bundle": {"patch": "./cordis.patch.yml"}}}
    module = Path(entry["insert"][0]["name"]).as_uri()
    shim = "export * from " + json.dumps(module) + "\n"
    layer = {"insert": [dict(entry["insert"][0], name=name)]}
    folder.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=folder.parent) as tmp:
        stage = Path(tmp) / "bundle"
        stage.mkdir()
        (stage / "index.mjs").write_text(shim, encoding="utf-8")
        (stage / "package.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
        (stage / "cordis.patch.yml").write_text(json.dumps([layer], indent=2), encoding="utf-8")
        stage.rename(folder)


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("task", nargs="?", default="")
    parser.add_argument("--native", action="store_true", help="Use native DSH tools without an MCP transport")
    parser.add_argument("--companion", type=Path, help="Trusted presentation/desktop path for native Live2D")
    parser.add_argument("--bundle", type=Path, help="Create a local DSH desktop bundle in a new directory")
    parser.add_argument("--export-native", type=Path, help="Write a desktop patch list and exit without launching")
    parser.add_argument("--play-slot", help="Enable gameplay in one SaveN, default read-only")
    parser.add_argument("--port", type=int, default=18765)
    parser.add_argument("--model", default="deepseek-flash")
    parser.add_argument("--log", type=Path, help="New JSONL file for game calls, usage and final answer")
    parser.add_argument("--install", type=Path, default=Path(os.getenv("LOCALAPPDATA", ".")) / "Programs/DSH NEXT")
    args = parser.parse_args()
    try:
        return run(args, parser)
    except (OSError, ValueError) as exc:
        parser.error(str(exc))


def run(args, parser):
    if args.play_slot is not None and not re.fullmatch(r"Save[1-9][0-9]*", args.play_slot):
        parser.error("Expected SaveN")
    if args.export_native and args.bundle:
        parser.error("Choose one export format")
    if args.export_native or args.native or args.bundle:
        if not 1 <= args.port <= 65535:
            parser.error("Invalid port")
        entry = native_entry(args.play_slot, args.companion, port=args.port, desktop=bool(args.bundle or args.export_native))
        if args.bundle:
            export_bundle(args.bundle, entry)
            return 0
        if args.export_native:
            out = args.export_native.open("x", encoding="utf-8")
            try:
                with out:
                    json.dump([entry], out, indent=2)
            except OSError:
                args.export_native.unlink()
                raise
            return 0
    elif args.companion:
        parser.error("--companion requires --native")
    if not 1 <= args.port <= 65535 or not args.task.strip():
        parser.error("Invalid port or empty task")
    exe = (args.install / "DSH NEXT.exe").resolve()
    if not exe.is_file():
        parser.error(f"Check --install, expected DSH NEXT.exe at {exe}")
    cli = exe.parent / "resources/app.asar/node_modules/@deepseek-ai/dsh/lib/bin.js"
    prefix = ("Use only mcp__gamebridge__ tools. No files, shell, web or other tools. "
              "Read bridge_health first. Stop on human control, wrong slot or uncertain action. "
              "Do not retry an uncertain action. Observe after each action. "
              "Use a new unique command_id per action. Answer in Simplified Chinese. ")
    layers = overlay(args.play_slot, args.port, args.model)
    if args.native:
        layers[-1] = entry
        prefix = prefix.replace("mcp__gamebridge__", "bridge_")
    with tempfile.TemporaryDirectory(prefix="gamebridge-dsh-") as folder, (
        args.log.open("x", encoding="utf-8") if args.log else nullcontext()
    ) as log:
        patch = Path(folder) / "bridge.yml"
        patch.write_text(json.dumps(layers), encoding="utf-8")
        work = Path(folder) / "work"
        work.mkdir()
        cmd = [str(exe), str(cli), "--profile", "headless", "--patch", str(patch), "--json", prefix + args.task]
        with subprocess.Popen(cmd, cwd=work, env=dict(os.environ, ELECTRON_RUN_AS_NODE="1"),
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT, encoding="utf-8",
                              errors="replace") as child:
            completed = False
            for line in child.stdout:
                try:
                    event = json.loads(line)
                except ValueError:
                    if line.startswith("dsh: ") and "reason" not in line.lower():
                        print(line.rstrip()[:300], file=sys.stderr)
                    continue
                if not isinstance(event, dict):
                    continue
                kind = event.get("type")
                if kind not in ("session", "tool_call", "tool_result", "final") and not (
                        kind == "status" and "usage" in event):
                    continue
                if log:
                    print(json.dumps(event, ensure_ascii=False), file=log, flush=True)
                if kind == "tool_call":
                    print(event.get("tool"), (event.get("input") or {}).get("command_type", ""), flush=True)
                if kind == "final":
                    reason = event.get("reason") or {}
                    completed = reason.get("kind") == "completed"
                    print(event.get("text") or reason.get("error", {}).get("code", "No answer"))
            return child.wait() or int(not completed)


if __name__ == "__main__":
    sys.exit(main())
