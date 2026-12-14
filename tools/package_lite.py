"""Produce a code-only Windows installer. Do not redistribute the development runtime."""
from pathlib import Path
import re
from zipfile import ZipFile, ZIP_DEFLATED
import sys

if __package__:
    from .package_companion import PET
else:
    from package_companion import PET

ROOT = Path(__file__).resolve().parents[1]
ANTIGRAVITY = ("tools/antigravity_setup.py", "integrations/antigravity/plugin.json",
               "integrations/antigravity/README.md", "integrations/antigravity/check.py",
               "integrations/antigravity/skills/chronoark-play/SKILL.md",
               "integrations/antigravity/rules/AGENTS.md")
APP = ("bridge_mcp","agent_view","agent_observation","bridge_client","governance","draw_results",
       "playagent_eval","playagent_policy","playagent_runner","playagent_telemetry")


def build(path):
    files = {f"app/{name}.py": ROOT/(name+".py") for name in APP}
    files.update({"app/"+name: ROOT/name for name in ANTIGRAVITY})
    for name in PET:
        files["app/integrations/dsh/"+name] = ROOT/"integrations/dsh"/name
    files["app/tools/companion_pet.py"] = ROOT/"tools/companion_pet.py"
    for module in ("__init__", "approvals", "feedback", "journal", "pet_chat", "mcp_protocol", "policy", "recovery", "outcomes", "reconciliation", "requests", "results", "settlement", "transport"):
        name = "bridge_control/"+module+".py"
        files["app/"+name] = ROOT/name
    files.update({"app/tools/resolve_unknown.py": ROOT/"tools/resolve_unknown.py",
                  "app/docs/LIVE_BUG_REGISTRY.md": ROOT/"docs/LIVE_BUG_REGISTRY.md",
                  "app/tools/check_mcp.py": ROOT/"tools/check_mcp.py",
                  "setup_connect.py": ROOT/"tools/setup_connect.py",
                  "requirements-connect-win311.txt": ROOT/"requirements-connect-win311.txt",
                  "README.md": ROOT/"release/CONNECT.md", "LICENSE": ROOT/"LICENSE"})
    contents = {name: file.read_bytes() for name, file in files.items()}
    for name, data in contents.items():
        if name.lower().endswith(".dll") or re.search(rb"(?i)[A-Z]:[\\/]+Users[\\/]|/(home|Users)/", data):
            raise ValueError("Review Connect input before publication: "+name)
    with ZipFile(path, "x", ZIP_DEFLATED) as z:
        for name, data in contents.items():
            z.writestr("GameBridge-Connect/"+name, data)
        z.writestr("GameBridge-Connect/Setup.cmd",
                   b'@echo off\r\npy -3.11 -I -X utf8 "%~dp0setup_connect.py"\r\nif errorlevel 1 echo Setup failed. Check Python 3.11 x64 and network access.\r\npause\r\n')


if __name__ == "__main__":
    build(Path(sys.argv[1]))
