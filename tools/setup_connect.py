"""Windows onboarding for the source-only Connect distribution."""
import argparse
from datetime import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import tomllib
import venv

ROOT = Path(__file__).resolve().parent
HOSTS = ("antigravity", "codex", "dsh", "mcp")
FLAGS = ["-I", "-B", "-X", "utf8"]


def normalize_slot(value):
    if value == "":
        return ""
    match = re.fullmatch(r"(?:Save)?([1-9][0-9]?)", value)
    if not match:
        raise ValueError("存档号没认出来。只读参谋请直接回车，代玩请输 1~99 或 Save1~Save99，不要加前导零。")
    return "Save" + match[1]


def prompt_slot():
    while True:
        try:
            return normalize_slot(input("只读参谋请直接回车。代玩请输入游戏中已有的存档号（1~99 或 Save1~Save99）：").strip())
        except ValueError as exc:
            print(exc, "请重新输入。")


def steam_path():
    import winreg
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam") as key:
            value, _ = winreg.QueryValueEx(key, "SteamPath")
            if isinstance(value, str) and Path(value).is_absolute():
                return Path(value)
    except FileNotFoundError:
        return None


def linked(path):
    return path.is_symlink() or getattr(path.lstat(), "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT


def _sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def _source_directory(path):
    # Check each component before descending, including Steam account junctions.
    for part in (*reversed(path.parents), path):
        try:
            if linked(part):
                return "skipped", f"链接或重解析点 {part.name}"
            if not stat.S_ISDIR(part.lstat().st_mode):
                return "skipped", f"不是目录 {part.name}"
        except FileNotFoundError:
            return "missing", "目录不存在"
    return None, None


def _copy_source(folder, prefix, stage, local, skipped):
    def walk(directory):
        for source in sorted(directory.iterdir()):
            if local and directory == folder and not any(
                    source.match(pattern) for pattern in ("*.sav", "Save*.xml", "Save*BackUp")):
                continue
            relative = prefix / source.relative_to(folder)
            if linked(source):
                skipped.append(f"链接或重解析点 {relative.as_posix()}")
            elif source.is_dir() and (not local or directory != folder or source.match("Save*BackUp")):
                yield from walk(source)
            elif source.is_file():
                target = stage / relative
                target.parent.mkdir(parents=True, exist_ok=True)
                digest = _sha256(source)
                shutil.copy2(source, target)
                if _sha256(target) != digest or _sha256(source) != digest:
                    raise OSError(f"SHA-256 校验失败，文件已变化或复制损坏：{relative}")
                yield dict(path=relative.as_posix(), bytes=target.stat().st_size, sha256=digest)
            else:
                skipped.append(f"不支持的文件类型 {relative.as_posix()}")
    return list(walk(folder))


def _publish_backup(stage, dest, sources, files):
    # Keep the restore tree save-only. Pair it with a same-batch sibling directory.
    metadata = dest.with_suffix(".manifest")
    manifest = dict(backup=dest.name, sources=sources, files=files,
                    steamAccounts=[s["account"] for s in sources if s["account"] and s["fileCount"]])
    info = stage / "metadata"
    info.mkdir()
    data = (json.dumps(manifest, ensure_ascii=False, indent=2) + "\n").encode("utf8")
    (info / "manifest.json").write_bytes(data)
    digest = hashlib.sha256(data).hexdigest()
    checksum = f"{digest}  manifest.json\n".encode("ascii")
    (info / "manifest.sha256").write_bytes(checksum)
    if _sha256(info / "manifest.json") != digest or (info / "manifest.sha256").read_bytes() != checksum:
        raise OSError("备份清单 SHA-256 校验失败")
    dest.parent.mkdir(exist_ok=True)
    if linked(dest.parent) or dest.exists() or metadata.exists():
        raise ValueError("备份目录是链接或批次已存在，未覆盖。")
    info.rename(metadata)
    try:
        (stage / "saves").rename(dest)
    except OSError:
        metadata.rename(info)
        raise
    print(f"已复制并通过 SHA-256 校验的文件共 {len(files)} 个，位置：{dest}")
    print(f"本批次校验清单：{metadata / 'manifest.json'} 和 manifest.sha256")


def backup_saves():
    local = Path.home() / "AppData/LocalLow/AlFine/ChronoArk"
    dest = ROOT / "SaveBackup" / datetime.now().strftime("%Y%m%d-%H%M%S-%f")
    sources, files, failures = [], [], []

    def report(name, status, account=None, count=0, details=()):
        sources.append(dict(source=name, account=account, status=status, fileCount=count, details=list(details)))
        label = {"copied": "已复制", "missing": "未找到", "skipped": "有跳过项", "failed": "失败"}[status]
        print(f"{name}：{label} ({status})，{count} 个文件", *details)

    def save(stage, folder, prefix, account=None):
        name = f"Steam 账号 {account}" if account else "本地存档"
        skipped = []
        try:
            status, reason = _source_directory(folder)
            if status:
                report(name, status, account, details=[reason])
                return
            if ROOT.is_relative_to(folder.resolve(strict=True)):
                raise ValueError("请将 Connect 解压到存档目录以外，再运行备份。")
            # Only verified sources enter the restore tree. Failed copies stay in
            # the temporary directory, even if the originals were read-only.
            pending = stage / "pending"
            copied = _copy_source(folder, prefix, pending, account is None, skipped)
            if copied:
                target = stage / "saves" / prefix
                target.parent.mkdir(parents=True, exist_ok=True)
                (pending / prefix).rename(target)
        except OSError as exc:
            # Never include an unverified partial source, even if other accounts succeeded.
            report(name, "failed", account, details=[*skipped, str(exc)])
            failures.append(exc)
            return
        files.extend(copied)
        if not copied and not skipped:
            report(name, "missing", account, details=["无匹配存档"])
        else:
            report(name, "skipped" if skipped else "copied", account, len(copied), skipped)

    steam = None
    accounts = []
    try:
        steam = steam_path()
        if steam is None:
            report("Steam", "missing", details=["未找到 Steam 安装路径"])
        else:
            userdata = steam / "userdata"
            status, reason = _source_directory(userdata)
            if status:
                report("Steam", status, details=[reason])
            else:
                accounts = sorted(userdata.iterdir())
                if not accounts:
                    report("Steam", "missing", details=["未找到 Steam 账号"])
    except OSError as exc:
        report("Steam", "failed", details=[str(exc)])
        failures.append(exc)

    # Keep even temporary output outside the source trees.
    if ROOT.is_relative_to(local) or (steam and ROOT.is_relative_to(Path(os.path.abspath(steam / "userdata")))):
        raise ValueError("请将 Connect 解压到存档目录以外，再运行备份。")
    with tempfile.TemporaryDirectory(dir=ROOT, prefix=".save-") as temp:
        stage = Path(temp)
        save(stage, local, Path("ChronoArk"))
        for account in accounts:
            remote = account / "1188930/remote"
            save(stage, remote, remote.relative_to(steam), account.name)
        if files:
            _publish_backup(stage, dest, sources, files)
        else:
            print("本次没有可校验的存档，未生成备份。")
    if any(s["status"] != "copied" for s in sources):
        print("备份范围有限，请核对上方未找到、跳过或失败的来源。")
    if failures:
        raise failures[0]
    return dest if files else None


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


VENV_FILES = {"Include", "Lib", "Scripts", "pyvenv.cfg"}


def ensure_environment(env, python):
    """Return True if dependencies must be installed in a freshly created venv."""
    if os.path.lexists(env):
        cfg = env / "pyvenv.cfg"
        if (linked(env) or not env.is_dir() or not cfg.is_file() or linked(cfg)
                or any(os.path.lexists(p) and linked(p) for p in (python.parent, python, env / "Lib"))):
            raise ValueError("已有的 .venv 目录异常或含链接，未修改。请解压到新的空目录。")
        if python.is_file():
            try:
                probe = subprocess.run([python, *FLAGS, "-m", "pip", "--version"],
                                       capture_output=True, timeout=30)
                if probe.returncode == 0:
                    return False
            except (OSError, subprocess.TimeoutExpired):
                pass
        if any(p.name not in VENV_FILES for p in env.iterdir()):
            raise ValueError(".venv 不完整且含其他文件，未修改。请解压到新的空目录。")
        backup = env.with_name(datetime.now().strftime(".venv-incomplete-%Y%m%d-%H%M%S-%f"))
        print("检测到 .venv 中的 Python 或 pip 不可用，将保留原目录并重建独立环境。")
        env.rename(backup)
        print(f"原环境已保留在 {backup}")
    else:
        print("首次安装，正在准备独立环境……")
    # Claim an empty directory before enabling failed-creation cleanup.
    env.mkdir()
    try:
        venv.create(env, with_pip=True)
    except (OSError, subprocess.SubprocessError, ValueError):
        # Only clean a newly started Windows venv, never a link or unrelated files.
        if env.is_dir() and not linked(env) and all(
                p.name in VENV_FILES and not linked(p) for p in env.iterdir()):
            shutil.rmtree(env)
        raise
    return True


def prepare(slot, wheels, port, full_check):
    if sys.platform != "win32" or sys.version_info[:2] != (3, 11) or sys.maxsize <= 2**32:
        raise ValueError("请使用 Windows 64 位 Python 3.11。")
    if wheels and not wheels.is_dir():
        raise ValueError(f"找不到 --wheelhouse 指定的离线组件目录，请检查路径：{wheels}")
    env = ROOT / ".venv"
    python = env / "Scripts/python.exe"
    new = ensure_environment(env, python)
    pins = ROOT / "requirements-connect-win311.txt"
    if new or subprocess.run([python, *FLAGS, "-c", CHECK_PINS, pins]).returncode:
        print("正在安装并校验所需组件，请稍候……")
        pip = [python, "-I", "-m", "pip", "--isolated", "--disable-pip-version-check"]
        source = ["--no-index", "--find-links", wheels.resolve(strict=True)] if wheels else [
            "--index-url", "https://pypi.org/simple"]
        try:
            subprocess.run([*pip, "install", "--only-binary=:all:", "--require-hashes", *source,
                            "-r", pins], check=True)
        except subprocess.CalledProcessError as exc:
            if wheels:
                raise ValueError(f"离线安装失败。请按 README.md 用本版 {pins.name} 重新下载完整的 "
                                 f"Windows x64 Python 3.11 组件，核对 --wheelhouse 目录：{wheels}") from exc
            raise ValueError("从 PyPI 下载或安装组件失败。请检查网络和上方 pip 提示后重试。"
                             r"无法联网时，按 README.md 的离线安装步骤准备组件，再运行 "
                             r".\Setup.cmd --wheelhouse .\wheelhouse") from exc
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


def unique_keys(pairs):
    data = dict(pairs)
    if len(data) != len(pairs):
        raise ValueError("JSON 配置存在重复键")
    return data


def check_export(path):
    """Only replace our standalone snippets. Never merge a host config into a snippet."""
    if path.is_symlink() or (path.exists() and linked(path)):
        raise ValueError(f"拒绝覆盖链接文件：{path}")
    try:
        raw = path.read_bytes()
    except FileNotFoundError:
        return None
    try:
        text = raw.decode("utf-8-sig").strip()
        if text:
            if path.suffix == ".toml":
                data, key = tomllib.loads(text), "mcp_servers"
            else:
                data, key = json.loads(text, object_pairs_hook=unique_keys), "mcpServers"
            servers = data.get(key, {}) if isinstance(data, dict) else None
            if (not isinstance(servers, dict) or data.keys() - {key}
                    or servers.keys() - {"chronoark", "chronoark-gamebridge"}
                    or not all(isinstance(entry, dict) for entry in servers.values())):
                raise ValueError("不是独立的 GameBridge 配置片段")
    except ValueError as exc:
        with tempfile.NamedTemporaryFile(dir=path.parent, prefix=path.name + ".", suffix=".bak",
                                         delete=False) as backup:
            backup.write(raw)
        raise ValueError(f"{path} 格式损坏或含其他配置，未覆盖。原文件备份：{backup.name}") from exc
    return raw


def write_exports(outputs):
    originals = {path: check_export(path) for path in outputs}
    with tempfile.TemporaryDirectory(dir=ROOT) as folder:
        for path, text in outputs.items():
            (Path(folder) / path.name).write_text(text, encoding="utf-8")
        published = []
        try:
            for path in outputs:
                os.replace(Path(folder) / path.name, path)
                published.append(path)
        except OSError:
            for path in published:
                if originals[path] is None:
                    path.unlink()
                else:
                    with tempfile.NamedTemporaryFile(dir=ROOT, prefix=path.name + ".", suffix=".bak",
                                                     delete=False) as backup:
                        backup.write(originals[path])
                    os.replace(backup.name, path)
            raise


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
        mode = f"--slot {slot}" if slot else "--read-only"
        print(f"已选择代玩 {slot}。" if slot else "已选择只读参谋，无需填写存档号。")
        print("1. 在隔壁的 GameBridge-Companion 文件夹打开 PowerShell，运行以下命令。\n"
              f"py -3.11 -I -B -X utf8 configure.py --port {port} {mode}\n"
              "2. 在 DSH NEXT 里安装生成的 DSH-Plugin 文件夹（不要重复添加 MCP 配置）。")
        return

    entry = {"command": str(python), "args": ["-E", "-s", "-B", "-X", "utf8",
                                             str(ROOT / "app/bridge_mcp.py"), *options]}
    path = ROOT / "chronoark-mcp.json"
    body = json.dumps({"mcpServers": {"chronoark": entry}}, indent=2, ensure_ascii=False)
    outputs = {path: body + "\n"}
    if host == "codex":
        snippet = "[mcp_servers.chronoark]\n" + "".join(
            f"{key} = {json.dumps(value, ensure_ascii=False)}\n" for key, value in entry.items())
        outputs[ROOT / "codex-mcp-config.toml"] = snippet
    write_exports(outputs)
    print("已生成", path)
    if host == "codex":
        print("配置已生成，未修改 Codex 的 config.toml。已有 chronoark 或 chronoark-gamebridge 时，请先备份并替换旧段，避免重复启用。\n"
              "下面两种接法任选其一，完成后重启 Codex 就能用：\n"
              "  · 方法 1（手动贴配置）：打开 Codex 的 config.toml，把本目录 codex-mcp-config.toml 里的内容粘进去（已有同名段就替换）。\n"
              "  · 方法 2（最省事）：打开 PowerShell，直接复制粘贴下面这整行回车运行：")
        print(codex_command(entry))
    else:
        print("将以下 chronoark 条目加入客户端，保留已有配置。")
        print(body)


SHORTCUT = r"""
$ErrorActionPreference = 'Stop'
$shell = New-Object -ComObject WScript.Shell
$path = Join-Path ($shell.SpecialFolders.Item('Desktop')) 'GameBridge 桌宠.lnk'
if (Test-Path -LiteralPath $path -PathType Leaf) {
    Write-Host $env:GB_UPDATE_NOTICE
}
$link = $shell.CreateShortcut($path)
$link.TargetPath = $env:GB_PYTHONW
$link.Arguments = $env:GB_ARGS
$link.WorkingDirectory = $env:GB_ROOT
$link.IconLocation = $env:GB_ICON + ',0'
$link.Save()
"""


def create_shortcut(host, port, slot=""):
    slot = normalize_slot(slot)
    args = [str(ROOT / "app/tools/companion_pet.py"), "--auto", "--host", host, "--port", str(port)]
    if slot:
        args.extend(["--slot", slot])
    env = dict(os.environ, GB_ROOT=str(ROOT), GB_PYTHONW=str(ROOT / ".venv/Scripts/pythonw.exe"),
               GB_UPDATE_NOTICE=f"将更新已有的「GameBridge 桌宠」快捷方式，宿主 {host}，端口 {port}，"
                                f"存档绑定 {slot or '将清除（只读参谋）'}。",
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
          "· 代玩模式：把指定存档交给 AI 打（进游戏后按 F8 核对，12 秒内按 F9 放行，超时重按 F8）。\n")
    if not skip_backup and confirm("动手前先帮你一键备份《超时空方舟》存档到本目录 SaveBackup 吗？（强烈建议，直接回车=备份）[Y/n] "):
        backup_saves()
    print(r"""
你打算用哪款 AI 软件来玩？
  1. Google Antigravity（反重力 · 向导全自动装好插件）
  2. OpenAI Codex（桌面版 / 命令行 · 自动生成配置和一键命令）
  3. DSH NEXT（自带小桥桌宠 · 下一步在伴侣目录生成插件）
  4. 其他支持 MCP 的客户端（仅导出 chronoark-mcp.json）""")
    while (choice := input("请输入数字 1~4 并回车：").strip()) not in ("1", "2", "3", "4"):
        print("请只输入 1、2、3 或 4。")
    return HOSTS[int(choice) - 1], prompt_slot()


def main(argv=None):
    parser = argparse.ArgumentParser(allow_abbrev=False)
    parser.add_argument("--wheelhouse", type=Path, help="离线安装所用的 .whl 文件目录，准备方法见 README.md")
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
            "是否创建或更新桌面的「GameBridge 桌宠」快捷方式？已有快捷方式将改用本次的宿主、端口和存档绑定。[Y/n] "):
        try:
            create_shortcut(host, args.port, slot)
        except (OSError, subprocess.SubprocessError):
            print("接入配置已完成，但桌宠快捷方式创建失败，请检查桌面写入权限。")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, subprocess.SubprocessError, EOFError) as exc:
        sys.exit(f"设置未完成。请根据提示处理后重新运行向导。\n{exc}")
