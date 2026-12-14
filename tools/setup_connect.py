"""Windows onboarding for the source-only Connect distribution."""
import argparse
from datetime import datetime
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import venv

ROOT = Path(__file__).resolve().parent
HOSTS = ("antigravity", "codex", "dsh", "mcp")
FLAGS = ["-I", "-B", "-X", "utf8"]


def normalize_slot(value):
    if value == "":
        return ""
    match = re.fullmatch(r"(?:Save)?([1-9][0-9]?)", value)
    if not match:
        raise ValueError("存档号没认出来：想只做参谋就直接按回车；代玩请输 1~3 或 Save1~Save3。")
    return "Save" + match[1]


def steam_path():
    import winreg
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam") as key:
            value, _ = winreg.QueryValueEx(key, "SteamPath")
            if isinstance(value, str) and Path(value).is_absolute():
                return Path(value)
    except OSError:
        return None


def linked(path):
    return path.is_symlink() or getattr(path.lstat(), "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT


def backup_saves():
    local = Path.home() / "AppData/LocalLow/AlFine/ChronoArk"
    steam = steam_path()
    sources = [(local, Path("ChronoArk"), ("*.sav", "Save*.xml", "Save*BackUp"))]
    if steam:
        for remote in (steam / "userdata").glob("*/1188930/remote"):
            sources.append((remote, remote.relative_to(steam), ("*",)))

    dest = ROOT / "SaveBackup" / datetime.now().strftime("%Y%m%d-%H%M%S-%f")
    if any(dest.resolve().is_relative_to(folder.resolve()) for folder, _, _ in sources):
        raise ValueError("请将 Connect 解压到存档目录以外，再运行备份。")
    created = False
    for folder, prefix, patterns in sources:
        if not folder.is_dir() or linked(folder):
            continue
        for pattern in patterns:
            for source in folder.glob(pattern):
                if linked(source):
                    continue
                directory = source.is_dir() and pattern in ("Save*BackUp", "*")
                if not directory and not source.is_file():
                    continue
                if not created:
                    dest.mkdir(parents=True, exist_ok=False)
                    created = True
                target = dest / prefix / source.name
                if directory:
                    shutil.copytree(source, target,
                                    ignore=lambda root, names: [n for n in names if linked(Path(root) / n)])
                else:
                    target.parent.mkdir(parents=True, exist_ok=True)
                    shutil.copy2(source, target)
    return dest if created else None


# Check the pinned distributions in the isolated interpreter, not the launcher's environment.
CHECK_PINS = """
from importlib.metadata import version, PackageNotFoundError
import sys
with open(sys.argv[1], encoding="utf8") as pins:
    for line in pins:
        name, expected = line.split()[0].split("==")
        try:
            if version(name) != expected:
                sys.exit(1)
        except PackageNotFoundError:
            sys.exit(1)
"""
SMOKE = """
import sys
sys.path.insert(0, sys.argv[1])
import mcp, bridge_mcp
bridge_mcp.create_server(int(sys.argv[2]), sys.argv[3] or None)
"""


def prepare(slot, wheels, port, full_check):
    if sys.platform != "win32" or sys.version_info[:2] != (3, 11) or sys.maxsize <= 2**32:
        raise ValueError("请使用 Windows 64 位 Python 3.11。")
    env = ROOT / ".venv"
    new = not env.exists()
    if not new and not (env / "pyvenv.cfg").is_file():
        raise ValueError("已有的 .venv 目录异常，请解压到新的空目录。")
    if new:
        print("首次安装，正在准备独立环境……")
        venv.create(env, with_pip=True)
    python = env / "Scripts/python.exe"
    pins = ROOT / "requirements-connect-win311.txt"
    if new or subprocess.run([python, *FLAGS, "-c", CHECK_PINS, pins]).returncode:
        print("正在安装并校验所需组件，请稍候……")
        pip = [python, "-I", "-m", "pip", "--isolated", "--disable-pip-version-check"]
        source = ["--no-index", "--find-links", wheels.resolve(strict=True)] if wheels else [
            "--index-url", "https://pypi.org/simple"]
        subprocess.run([*pip, "install", "--only-binary=:all:", "--require-hashes", *source,
                        "-r", pins], check=True)
        subprocess.run([*pip, "check"], check=True)
    print("正在检查连接工具……")
    subprocess.run([python, *FLAGS, "-c", SMOKE, ROOT / "app", str(port), slot], check=True, timeout=60)
    if full_check:
        print("正在运行完整模拟测试，可能需要几分钟……")
        subprocess.run([python, *FLAGS, ROOT / "app/tools/check_mcp.py"], check=True, timeout=300)
    return python


def codex_command(entry):
    # Literal PowerShell arguments, including paths containing apostrophes or dollar signs.
    return "codex mcp add chronoark -- " + " ".join(
        "'" + arg.replace("'", "''") + "'" for arg in [entry["command"], *entry["args"]])


def setup(slot, wheels=None, *, host="mcp", port=18765, full_check=False):
    slot = normalize_slot(slot)
    if not 1 <= port <= 65535:
        raise ValueError("端口必须在 1 到 65535 之间。")
    python = prepare(slot, wheels, port, full_check)
    options = ["--port", str(port)]
    if slot:
        options.extend(["--play-slot", slot])
    if host == "antigravity":
        subprocess.run([python, *FLAGS, ROOT / "app/tools/antigravity_setup.py",
                        "--python", python, *options], check=True)
        print("装好了！最后一步：打开 Antigravity 的 Customizations -> MCP Servers 开关一次 chronoark-gamebridge 就生效了。")
        return
    if host == "dsh":
        print("环境已经准备好了！接下来只需两步：\n"
              r"1. 打开隔壁的 GameBridge-Companion 文件夹，双击运行 Configure.cmd。" "\n"
              "2. 在 DSH NEXT 里安装它生成的 DSH-Plugin 文件夹即可（不要重复添加 MCP 配置）。")
        print("提示：Configure.cmd 里请填 " + slot if slot else
              "提示：就算只想让 AI 当参谋，Configure.cmd 里也要填你正在玩的存档名（如 Save3），进游戏别按 F9 就行。")
        if port != 18765:
            print(f"自定义端口请在伴侣目录改用 py -3.11 configure.py --port {port}")
        return

    entry = {"command": str(python), "args": ["-E", "-s", "-B", "-X", "utf8",
                                             str(ROOT / "app/bridge_mcp.py"), *options]}
    path = ROOT / "chronoark-mcp.json"
    body = json.dumps({"mcpServers": {"chronoark": entry}}, indent=2, ensure_ascii=False)
    path.write_text(body + "\n", encoding="utf-8")
    print("已生成", path)
    if host == "codex":
        snippet = "[mcp_servers.chronoark]\n" + "".join(
            f"{key} = {json.dumps(value, ensure_ascii=False)}\n" for key, value in entry.items())
        (ROOT / "codex-mcp-config.toml").write_text(snippet, encoding="utf-8")
        print("配置已生成！下面两种接法任选其一，完成后重启 Codex 就能用：\n"
              "  · 方法 1（手动贴配置）：打开 Codex 的 config.toml，把本目录 codex-mcp-config.toml 里的内容粘进去（已有同名段就替换）。\n"
              "  · 方法 2（最省事）：打开 PowerShell，直接复制粘贴下面这整行回车运行：")
        print(codex_command(entry))
    else:
        print("将以下 chronoark 条目加入客户端，保留已有配置。")
        print(body)


SHORTCUT = r"""
$ErrorActionPreference = 'Stop'
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut((Join-Path ($shell.SpecialFolders.Item('Desktop')) 'GameBridge 桌宠.lnk'))
$link.TargetPath = $env:GB_PYTHONW
$link.Arguments = $env:GB_ARGS
$link.WorkingDirectory = $env:GB_ROOT
$link.IconLocation = $env:GB_ICON + ',0'
$link.Save()
"""


def create_shortcut(host, port):
    args = [str(ROOT / "app/tools/companion_pet.py"), "--auto", "--host", host]
    if port != 18765:
        args.extend(["--port", str(port)])
    env = dict(os.environ, GB_ROOT=str(ROOT), GB_PYTHONW=str(ROOT / ".venv/Scripts/pythonw.exe"),
               GB_ARGS=subprocess.list2cmdline(args), GB_ICON=str(ROOT / "app/integrations/dsh/pet.ico"))
    subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", SHORTCUT],
                   env=env, check=True)
    print("已把「GameBridge 桌宠」放到桌面了！以后先开游戏、进存档，再双击它就能边玩边聊。")


def confirm(prompt):
    while True:
        choice = input(prompt).strip().lower()
        if choice in ("", "y", "yes", "是"):
            return True
        if choice in ("n", "no", "否"):
            return False
        print("请按回车确认，或输入 n 跳过。")


def wizard(skip_backup):
    print("========================================\n"
          "  《超时空方舟》GameBridge 安装向导\n"
          "========================================\n"
          "· 只读参谋：你自己打，AI 看画面出主意，不会乱动存档。\n"
          "· 代玩模式：把指定存档交给 AI 打（进游戏后仍需你亲手按 F8 核对、F9 放行）。\n")
    if not skip_backup and confirm("动手前先帮你一键备份《超时空方舟》存档到本目录 SaveBackup 吗？（强烈建议，直接回车=备份）[Y/n] "):
        dest = backup_saves()
        print(f"已安全备份到：{dest}" if dest else "没找到本地存档文件（可能还没进过游戏），已跳过。")
    print(r"""
你打算用哪款 AI 软件来玩？
  1. Google Antigravity（反重力 · 向导全自动装好插件）
  2. OpenAI Codex（桌面版 / 命令行 · 自动生成配置和一键命令）
  3. DSH NEXT（国内友好 + 自带小桥桌宠 · 下一步运行 Companion\Configure.cmd）
  4. 其他支持 MCP 的客户端（仅导出 chronoark-mcp.json）""")
    while (choice := input("请输入数字 1~4 并回车：").strip()) not in ("1", "2", "3", "4"):
        print("请只输入 1、2、3 或 4。")
    while True:
        try:
            slot = normalize_slot(input("想让 AI 只当参谋请直接按回车；想让它代玩请输入存档号（例如 2 或 Save2）：").strip())
            return HOSTS[int(choice) - 1], slot
        except ValueError as exc:
            print(exc)


def main(argv=None):
    parser = argparse.ArgumentParser()
    parser.add_argument("--wheelhouse", type=Path)
    parser.add_argument("--slot")
    parser.add_argument("--host", choices=HOSTS)
    parser.add_argument("--port", type=int, default=18765)
    parser.add_argument("--full-check", action="store_true")
    parser.add_argument("--skip-backup", action="store_true")
    parser.add_argument("--skip-shortcut", action="store_true")
    args = parser.parse_args(argv)
    interactive = args.slot is None and args.host is None
    host, slot = wizard(args.skip_backup) if interactive else (args.host or "mcp", args.slot or "")
    setup(slot, args.wheelhouse, host=host, port=args.port, full_check=args.full_check)
    if interactive and host != "dsh" and not args.skip_shortcut and confirm(
            "是否在桌面创建『GameBridge 桌宠』快捷方式（无黑框 + 二次元图标）？[Y/n]"):
        try:
            create_shortcut(host, args.port)
        except (OSError, subprocess.SubprocessError):
            print("接入配置已完成，但桌宠快捷方式创建失败，请检查桌面写入权限。")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, subprocess.SubprocessError, EOFError) as exc:
        sys.exit(f"设置未完成，请检查上方提示、网络和目录权限后重试。\n{exc}")
