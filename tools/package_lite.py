"""Produce a code-only Windows installer. Do not redistribute the development runtime."""
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED
import sys

ROOT = Path(__file__).resolve().parents[1]
APP = ("bridge_mcp","agent_view","agent_observation","bridge_client","governance","draw_results",
       "playagent_eval","playagent_policy","playagent_runner","playagent_telemetry")


def build(path):
    files = {f"app/{name}.py": ROOT/(name+".py") for name in APP}
    for module in ("__init__", "feedback", "outcomes", "reconciliation", "requests", "results", "settlement", "transport"):
        name = "bridge_control/"+module+".py"
        files["app/"+name] = ROOT/name
    files.update({"app/tools/check_mcp.py": ROOT/"tools/check_mcp.py",
                  "setup_connect.py": ROOT/"tools/setup_connect.py",
                  "requirements-connect-win311.txt": ROOT/"requirements-connect-win311.txt",
                  "README.md": ROOT/"release/CONNECT.md", "LICENSE": ROOT/"LICENSE"})
    with ZipFile(path, "x", ZIP_DEFLATED) as z:
        for name, file in files.items():
            z.write(file, "GameBridge-Connect/"+name)
        z.writestr("GameBridge-Connect/Setup.cmd",
                   b'@echo off\r\npy -3.11 -I -X utf8 "%~dp0setup_connect.py"\r\nif errorlevel 1 echo Setup failed. Check Python 3.11 x64 and network access.\r\npause\r\n')


if __name__ == "__main__":
    build(Path(sys.argv[1]))
