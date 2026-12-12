"""Local setup for the source-only Connect distribution. No game, host or account edits."""
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys
import venv

ROOT = Path(__file__).resolve().parent


def setup(slot, wheels=None):
    if slot and not re.fullmatch("Save[1-9][0-9]*", slot):
        raise ValueError("Use a slot name such as Save3 or leave empty for read-only tools.")
    if sys.platform != "win32" or sys.version_info[:2] != (3, 11) or sys.maxsize <= 2**32:
        raise SystemExit("Requires 64-bit Python 3.11 for Windows.")
    env = ROOT / ".venv"
    if env.exists() and not (env / "pyvenv.cfg").is_file():
        raise SystemExit("Unexpected .venv folder. Extract into an empty directory.")
    if not env.exists():
        venv.create(env, with_pip=True)
    python = env / "Scripts/python.exe"
    pip = [python, "-I", "-m", "pip", "--isolated", "--disable-pip-version-check"]
    source = ["--no-index", "--find-links", wheels.resolve(strict=True)] if wheels else [
        "--index-url", "https://pypi.org/simple"]
    subprocess.run([*pip, "install", "--only-binary=:all:", "--require-hashes", *source,
                    "-r", ROOT/"requirements-connect-win311.txt"],check=True)
    subprocess.run([*pip, "check"],check=True)
    subprocess.run([python, "-I", "-X", "utf8", ROOT/"app/tools/check_mcp.py"],check=True,timeout=180)
    entry = {"command": str(python), "args": ["-E", "-s", "-B", "-X", "utf8", str(ROOT/"app/bridge_mcp.py")]}
    if slot:
        entry["args"].extend(["--play-slot", slot])
    path = ROOT / "chronoark-mcp.json"
    body = json.dumps({"mcpServers": {"chronoark": entry}}, indent=2)
    path.write_text(body+"\n", encoding="utf-8")
    print("Add this entry to your MCP host. Configuration saved to",path)
    print(body)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--wheelhouse", type=Path)
    parser.add_argument("--slot")
    options = parser.parse_args()
    slot = options.slot if options.slot is not None else input("Enter for read only or type Save3 etc: ").strip()
    setup(slot, options.wheelhouse)
