"""Install or remove only the Chrono Ark GameBridge Antigravity plugin."""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile

NAME = "chronoark-gamebridge"
ROOT = Path(__file__).resolve().parents[1]
TEMPLATE = ROOT / "integrations/antigravity"
FILES = ("plugin.json", "skills/chronoark-play/SKILL.md", "rules/AGENTS.md", "README.md")
FLAGS = ["-B", "-X", "utf8"]
MARKER = ".managed-by-antigravity-setup"


def interpreter(bridge, explicit):
    candidates = []
    if explicit:
        candidates.append(Path(shutil.which(explicit) or explicit))
    else:
        bases = [bridge]
        if bridge.name == "app":
            bases.insert(0, bridge.parent)
            candidates.append(bridge.parent / "python.exe")
        for base in bases:
            candidates.extend([base / ".venv/Scripts/python.exe", base / ".venv/bin/python"])
        candidates.append(Path(sys.executable))
    for exe in candidates:
        # Resolving a venv symlink would lose its pyvenv.cfg.
        exe = exe.absolute()
        if exe.is_file():
            probe = subprocess.run([exe, *FLAGS, "-c", "import mcp"], capture_output=True, timeout=30)
            if probe.returncode == 0:
                return str(exe)
    raise ValueError("Cannot import mcp. Run Connect Setup.cmd or install requirements-mcp.txt "
                     "with Python 3.11 and pass --python <exe>.")


def is_linked(info):
    return stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT


def check_target(target, uninstall):
    if not target.name or any(part.rstrip(" .").lower() == "config.json" for part in target.parts):
        raise ValueError("Expected a dedicated plugin directory")
    for path in (target, *target.parents):
        try:
            info = path.lstat()
        except FileNotFoundError:
            continue
        if is_linked(info):
            raise ValueError(f"Refusing linked plugin path: {path}")
    if target.exists():
        entries = {item.name.lower() for item in target.iterdir()}
        if "config.json" in entries:
            raise ValueError("Refusing a host configuration directory")
        if not uninstall and not entries:
            return
    elif not uninstall:
        return
    marker = target / MARKER
    manifest = target / "plugin.json"
    if (marker.is_symlink() or not marker.is_file() or marker.read_bytes() != NAME.encode()
            or manifest.is_symlink() or not manifest.is_file()):
        raise ValueError(f"Refusing unmanaged directory: {target}")
    metadata = json.loads(manifest.read_bytes())
    if not isinstance(metadata, dict) or metadata.get("name") != NAME:
        raise ValueError(f"Refusing unmanaged directory: {target}")


def replace_in_place(stage, target):
    files = set()
    directories = set()
    for path in stage.rglob("*"):
        (directories if path.is_dir() else files).add(path.relative_to(stage))

    for relative in sorted(directories, key=lambda path: len(path.parts)):
        dest = target / relative
        dest.mkdir(exist_ok=True)
        if is_linked(dest.lstat()):
            raise ValueError(f"Refusing linked plugin path: {dest}")

    # Publish the configuration only after all supporting files are in place.
    config = Path("mcp_config.json")
    for relative in [*sorted(files - {config}), config]:
        dest = target / relative
        stream = tempfile.NamedTemporaryFile(dir=dest.parent, delete=False)
        tmp = Path(stream.name)
        try:
            with stream, (stage / relative).open("rb") as source:
                shutil.copyfileobj(source, stream)
            os.replace(tmp, dest)
        except OSError:
            tmp.unlink(missing_ok=True)
            raise

    warnings = []

    def remove_stale(directory):
        try:
            entries = list(directory.iterdir())
        except OSError as exc:
            warnings.append(f"{directory}: {exc}")
            return
        for path in entries:
            relative = path.relative_to(target)
            if relative in files:
                continue
            try:
                info = path.lstat()
                if stat.S_ISDIR(info.st_mode):
                    if not is_linked(info):
                        remove_stale(path)
                    if relative not in directories:
                        path.rmdir()
                else:
                    path.unlink()
            except OSError as exc:
                warnings.append(f"{path}: {exc}")

    remove_stale(target)
    return warnings


def setup(args):
    target = Path(os.path.abspath(args.target_dir.expanduser()))
    check_target(target, args.uninstall)
    if args.uninstall:
        shutil.rmtree(target)
        return dict(status="uninstalled", target=str(target))

    bridge = args.bridge_dir.resolve(strict=True)
    if not (bridge / "bridge_mcp.py").is_file() and (bridge / "app/bridge_mcp.py").is_file():
        bridge /= "app"
    script = bridge / "bridge_mcp.py"
    if not script.is_file():
        raise ValueError("Use --bridge-dir pointing to the directory containing bridge_mcp.py")
    python = interpreter(bridge, args.python)
    command = [*FLAGS, str(script), "--port", str(args.port)]
    if args.play_slot:
        command.extend(["--play-slot", args.play_slot])
    config = {"mcpServers": {NAME: {"command": python, "args": command}}}
    target.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=target.parent) as folder:
        stage = Path(folder) / "new"
        for name in FILES:
            dest = stage / name
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(TEMPLATE / name, dest)
        (stage / MARKER).write_bytes(NAME.encode())
        path = stage / "mcp_config.json"
        path.write_text(json.dumps(config, indent=2) + "\n", encoding="utf-8")
        tools = None
        if not args.skip_smoke:
            result = subprocess.run([python, *FLAGS, TEMPLATE / "check.py", "--smoke", path],
                                    capture_output=True, encoding="utf-8", timeout=60)
            if result.returncode:
                raise ValueError("MCP handshake failed: " + result.stderr[-1500:])
            tools = json.loads(result.stdout)
        check_target(target, False)
        # Keep the backup outside automatic cleanup if Windows also blocks rollback.
        old = Path(folder).with_suffix(".previous")
        replacing = target.exists()
        result = dict(status="installed", target=str(target), python=python, port=args.port,
                      playSlot=args.play_slot, tools=tools)
        if replacing:
            try:
                target.rename(old)
            except OSError as exc:
                if not isinstance(exc, PermissionError) and getattr(exc, "winerror", None) not in (5, 32):
                    raise
                warnings = replace_in_place(stage, target)
                if warnings:
                    result["warning"] = "Plugin installed. Stale entry cleanup failed: " + "; ".join(warnings)
                return result
        try:
            stage.rename(target)
        except OSError:
            if replacing:
                old.rename(target)
            raise
        if replacing:
            try:
                shutil.rmtree(old)
            except OSError as exc:
                result.update(warning=f"Plugin installed. Backup cleanup failed: {exc}",
                              backup_dir=str(old))
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--target-dir", type=Path, default=Path.home() / ".gemini/config/plugins" / NAME)
    parser.add_argument("--python", help="Python executable with MCP installed")
    parser.add_argument("--bridge-dir", type=Path, default=ROOT)
    parser.add_argument("--port", default="18765")
    parser.add_argument("--play-slot", help="Enable gameplay in one SaveN, default read-only")
    parser.add_argument("--uninstall", action="store_true")
    parser.add_argument("--skip-smoke", action="store_true")
    parser.add_argument("--json", action="store_true")
    args = parser.parse_args()
    try:
        if args.play_slot is not None and not re.fullmatch("Save[1-9][0-9]*", args.play_slot):
            raise ValueError("Expected SaveN, for example Save3")
        if not re.fullmatch("[0-9]+", args.port) or not 1 <= int(args.port) <= 65535:
            raise ValueError("Expected port 1..65535")
        args.port = int(args.port)
        result = setup(args)
    except (OSError, ValueError, subprocess.SubprocessError) as exc:
        if args.json:
            print(json.dumps({"error": str(exc)}))
            return 1
        parser.error(str(exc))
    if args.json:
        print(json.dumps(result))
    else:
        print(result["status"], result["target"])
        if "warning" in result:
            print(result["warning"])
            if "backup_dir" in result:
                print("Backup directory:", result["backup_dir"])
        if not args.uninstall:
            print(args.play_slot or "read-only", "port", args.port,
                  "MCP tools:", result["tools"] or "handshake skipped")
            print("Antigravity discovers skills/ and rules/ on the next turn.")
            print("In Customizations > MCP Servers, toggle chronoark-gamebridge off and back on "
                  "once to load the new or updated mcp_config.json.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
