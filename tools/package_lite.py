"""Produce a code-only Windows installer. Do not redistribute the development runtime."""
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED
import sys

if __package__:
    from .package_companion import PET
    from .sync_public import PRIVATE, REGISTRY, public_data
else:
    from package_companion import PET
    from sync_public import PRIVATE, REGISTRY, public_data

ROOT = Path(__file__).resolve().parents[1]
ANTIGRAVITY = ("tools/antigravity_setup.py", "integrations/antigravity/plugin.json",
               "integrations/antigravity/README.md", "integrations/antigravity/check.py",
               "integrations/antigravity/skills/chronoark-play/SKILL.md",
               "integrations/antigravity/rules/AGENTS.md")
APP = ("bridge_mcp","agent_view","agent_observation","bridge_client","governance","draw_results",
       "playagent_eval","playagent_policy","playagent_recovery","playagent_runner","playagent_telemetry")
SETUP_CMD = """@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul
py -3.11 --version >nul 2>&1
if errorlevel 1 goto missing
py -3.11 -I -c "import sys; sys.exit(sys.version_info[:2] != (3, 11) or sys.maxsize <= 2**32)"
if errorlevel 1 goto missing
py -3.11 -I -X utf8 "%~dp0setup_connect.py" %*
set "result=%errorlevel%"
pause
exit /b %result%
:missing
echo 未找到 64 位 Python 3.11。请打开 PowerShell，复制以下一行并按回车：
echo winget install -e --id Python.Python.3.11 --architecture x64
echo 也可从 https://www.python.org/downloads/windows/ 下载 Python 3.11 的 Windows installer 64-bit，安装时勾选 py 启动器。
echo 安装完成后，请关闭此窗口，再双击 Setup.cmd。
pause
exit /b 1
"""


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
                  "app/tools/check_mcp.py": ROOT/"tools/check_mcp.py",
                  "setup_connect.py": ROOT/"tools/setup_connect.py",
                  "requirements-connect-win311.txt": ROOT/"requirements-connect-win311.txt",
                  "README.md": ROOT/"release/CONNECT.md", "LICENSE": ROOT/"LICENSE"})
    contents = {name: file.read_bytes() for name, file in files.items()}
    for name in ("docs/MCP.md", REGISTRY):
        contents["app/"+name] = public_data(name, (ROOT/name).read_bytes())
    for name, data in contents.items():
        if name.lower().endswith(".dll") or PRIVATE.search(data):
            raise ValueError("Review Connect input before publication: "+name)
    with ZipFile(path, "x", ZIP_DEFLATED) as z:
        for name, data in contents.items():
            z.writestr("GameBridge-Connect/"+name, data)
        z.writestr("GameBridge-Connect/Setup.cmd", SETUP_CMD.replace("\n", "\r\n").encode("utf-8"))


if __name__ == "__main__":
    build(Path(sys.argv[1]))
