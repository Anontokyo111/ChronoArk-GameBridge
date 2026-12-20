r"""Chrono Ark 离线存档工具（Python 3.11）。

在游戏和云同步均停止时使用。--save-dir 指向游戏存档目录，--backup-dir
指定独立的快照存放目录。每次快照生成单独的目录，保管好整个目录。
仅使用自己信任的快照。SHA-256 用于检测损坏，无法认证快照的来源。
备份目录应专用，禁止链接和嵌套快照。暂存目录 .pending-snapshot-* 不可回滚。

    py -3.11 -X utf8 tools/save_sandbox.py inspect --save-dir GAME_DIR
    py -3.11 -X utf8 tools/save_sandbox.py snapshot --save-dir GAME_DIR --backup-dir BACKUPS
    py -3.11 -X utf8 tools/save_sandbox.py clone --save-dir GAME_DIR --from Save1 --to Save3
    py -3.11 -X utf8 tools/save_sandbox.py rollback --save-dir GAME_DIR --manifest <快照目录>\manifest.json

SaveManager.SaveSlotLoad 按 SaveSlot.sav 中的 SaveSlotNum (0..2) 选主档。
SaveSlot.Init 的界面编号为索引加一。NewSaveData 按路径读写 XML，没有发现
槽号字段。clone 只替换 SaveN.sav，保留各槽 SaveNBackUp 及所有共享文件。
ProgressOneSave 和 TempSaveLoad 通过 DataPath2_Steam 共享 Save0.sav。
SaveLoadUI.ApplySlotLoad 调用 DeleteOneSave 写入 DeletedFile 标记。
局内挑战请按原活动槽整目录回滚，从标题继续，避免重新选槽。

回滚覆盖整个目录，包括设置和备份，移除快照后新增的文件。先在同卷暂存，
再以两次目录重命名切换。每次重命名是原子的，两步间断电时原目录保留在
同级 .save-rollback-*/original 下。操作期间请勿启动游戏或并发改动目录。
"""
import argparse
from contextlib import contextmanager
import hashlib
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tempfile

if os.name == "nt":
    import ctypes
    from ctypes import wintypes

    # lstat on Windows can resolve non-name-surrogate reparse points.
    get_attributes = ctypes.WinDLL("kernel32", use_last_error=True).GetFileAttributesW
    get_attributes.argtypes = [wintypes.LPCWSTR]
    get_attributes.restype = wintypes.DWORD

SLOTS = ("Save1", "Save2", "Save3")
MARKERS = {"manifest.json", "manifest.sha256"}
PENDING = ".pending-snapshot-"
WARNING = (
    "克隆只复制主档，保留备份历史和 SaveSlot.sav 的活动槽及设置。"
    "Save0.sav 是共享局内存档，存在时也可能已标记删除。"
    "游戏内选槽会清除共享局内进度！复现挑战请恢复完整快照后从标题继续，勿重新选槽。"
)


class SandboxError(Exception):
    """无法安全完成操作。"""


def windows_process_names():
    """Read the Tool Help snapshot without opening processes or launching tasklist."""
    import ctypes as ct
    from ctypes import wintypes as win

    class ProcessEntry(ct.Structure):
        _fields_ = [
            ("dwSize", win.DWORD), ("cntUsage", win.DWORD), ("th32ProcessID", win.DWORD),
            ("th32DefaultHeapID", ct.c_size_t), ("th32ModuleID", win.DWORD),
            ("cntThreads", win.DWORD), ("th32ParentProcessID", win.DWORD),
            ("pcPriClassBase", win.LONG), ("dwFlags", win.DWORD),
            ("szExeFile", win.WCHAR * 260),
        ]

    kernel = ct.WinDLL("kernel32", use_last_error=True)
    kernel.CreateToolhelp32Snapshot.argtypes = [win.DWORD, win.DWORD]
    kernel.CreateToolhelp32Snapshot.restype = win.HANDLE
    kernel.CloseHandle.argtypes = [win.HANDLE]
    for func in (kernel.Process32FirstW, kernel.Process32NextW):
        func.argtypes = [win.HANDLE, ct.POINTER(ProcessEntry)]
        func.restype = win.BOOL
    handle = kernel.CreateToolhelp32Snapshot(0x02, 0)  # TH32CS_SNAPPROCESS
    if handle == win.HANDLE(-1).value:
        raise ct.WinError(ct.get_last_error())
    try:
        entry = ProcessEntry(dwSize=ct.sizeof(ProcessEntry))
        if not kernel.Process32FirstW(handle, ct.byref(entry)):
            raise ct.WinError(ct.get_last_error())
        names = [entry.szExeFile]
        while kernel.Process32NextW(handle, ct.byref(entry)):
            names.append(entry.szExeFile)
        error = ct.get_last_error()
        if error != 18:  # ERROR_NO_MORE_FILES
            raise ct.WinError(error)
        return names
    finally:
        kernel.CloseHandle(handle)


def game_running():
    if os.name == "nt":
        names = windows_process_names()
    else:
        names = subprocess.check_output(
            ["ps", "-A", "-o", "comm="], timeout=15, text=True
        ).splitlines()
        if not names:
            raise SandboxError("无法确认游戏进程状态")
    return any(Path(name).name.casefold() in {"chronoark.exe", "chronoark", "chrono ark.exe"}
               for name in names)


def require_closed():
    try:
        running = game_running()
    except (OSError, subprocess.SubprocessError, UnicodeError) as exc:
        raise SandboxError("进程检查失败，拒绝操作") from exc
    if running:
        raise SandboxError("请先关闭 Chrono Ark 并暂停云同步")


def check_name(part):
    if os.name == "nt" and (":" in part or part.endswith((" ", ".")) or Path(part).is_reserved()):
        raise SandboxError(f"拒绝歧义路径 {part}")


def checked_stat(path):
    # Directory enumeration can also return names that Win32 would normalize.
    check_name(path.name)
    if os.name == "nt":
        attributes = get_attributes(str(path))
        if attributes == 0xFFFFFFFF:
            raise ctypes.WinError(ctypes.get_last_error())
        if attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise SandboxError(f"拒绝符号链接或重解析点 {path}")
    info = path.lstat()
    if (stat.S_ISLNK(info.st_mode)
            or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT):
        raise SandboxError(f"拒绝符号链接或重解析点 {path}")
    if stat.S_ISREG(info.st_mode):
        if info.st_nlink != 1:
            raise SandboxError(f"拒绝硬链接 {path}")
    elif not stat.S_ISDIR(info.st_mode):
        raise SandboxError(f"拒绝特殊文件 {path}")
    return info


def present(path):
    try:
        checked_stat(path)
    except FileNotFoundError:
        return False
    return True


def safe_path(value):
    # Check every existing component before resolving aliases (including NTFS short names).
    if not value:
        raise SandboxError("目录或文件路径不能为空")
    path = Path(value).expanduser()
    if ".." in path.parts or (path.anchor and not path.is_absolute()):
        raise SandboxError(f"请使用明确路径，不能包含上级引用 {path}")
    path = path.absolute()
    if os.name == "nt" and path.drive.startswith("\\\\"):
        raise SandboxError("仅支持本地普通路径")
    current = Path(path.anchor)
    missing = False
    for part in path.parts[1:]:
        check_name(part)
        current /= part
        if missing:
            continue
        try:
            checked_stat(current)
        except FileNotFoundError:
            missing = True
    return path.resolve(strict=not missing)


def reject_snapshot_tree(path):
    for parent in (path, *path.parents):
        if (parent.name.casefold().startswith(PENDING)
                or any(present(parent / name) for name in MARKERS)):
            raise SandboxError(f"拒绝写入已有快照或嵌套快照 {parent}")


def require_external(save, external):
    if save.is_relative_to(external) or external.is_relative_to(save):
        raise SandboxError("存档目录和快照目录不能相同或互相嵌套")


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def walk_checked(root):
    """Never follow links or silently skip inaccessible entries."""
    if not stat.S_ISDIR(checked_stat(root).st_mode):
        raise SandboxError(f"需要目录 {root}")
    for path in root.iterdir():
        info = checked_stat(path)
        yield path, info
        if stat.S_ISDIR(info.st_mode):
            yield from walk_checked(path)


def inventory(root):
    entries = {}
    for path, info in walk_checked(root):
        key = path.relative_to(root).as_posix()
        entries[key] = None if stat.S_ISDIR(info.st_mode) else {
            "size": info.st_size, "sha256": digest(path)}
    return entries


def live_inventory(save):
    # A rollback must never delete an entire collection of older snapshots.
    reject_snapshot_tree(save)
    entries = inventory(save)
    if any(Path(key).name.casefold() in MARKERS for key in entries):
        raise SandboxError("存档内嵌套快照清单，拒绝操作")
    return entries


def verify(root, expected):
    if inventory(root) != expected:
        raise SandboxError(f"文件清单或 SHA-256 校验失败 {root}")


def copy_new(src, dst):
    safe_path(src)
    safe_path(dst.parent)
    with src.open("rb") as reader, dst.open("xb") as writer:
        shutil.copyfileobj(reader, writer)
    checked_stat(src)
    checked_stat(dst)
    shutil.copystat(src, dst, follow_symlinks=False)


def copy_tree(source, dest, expected):
    # Use only paths enumerated locally, never paths supplied by a manifest.
    for key, record in expected.items():
        src = source / key
        if record is None:
            safe_path((dest / key).parent)
            (dest / key).mkdir()
        else:
            copy_new(src, dest / key)
    verify(dest, expected)


def unique_object(pairs):
    obj = {}
    for key, value in pairs:
        if key in obj:
            raise SandboxError(f"清单包含重复字段 {key!r}")
        obj[key] = value
    return obj


def read_snapshot(save, manifest, *, staging=False):
    manifest = safe_path(manifest)
    folder = manifest.parent
    require_external(save, folder)
    reject_snapshot_tree(folder.parent)
    if not staging and folder.name.casefold().startswith(PENDING):
        raise SandboxError("拒绝未发布的暂存快照")
    if manifest.name != "manifest.json":
        raise SandboxError("请选择快照根目录的 manifest.json")
    if {p.name for p in folder.iterdir()} != MARKERS | {"data"}:
        raise SandboxError("快照根目录文件缺失或多余")
    data = folder / "data"
    checksum = folder / "manifest.sha256"
    for path in (manifest, checksum):
        if not stat.S_ISREG(checked_stat(path).st_mode):
            raise SandboxError(f"快照清单和 SHA-256 必须是普通文件 {path}")
    raw = manifest.read_bytes()
    if hashlib.sha256(raw).hexdigest() != checksum.read_text(encoding="ascii").strip():
        raise SandboxError("快照清单 SHA-256 校验失败")
    document = json.loads(raw.decode("utf-8"), object_pairs_hook=unique_object)
    if (not isinstance(document, dict) or set(document) != {"version", "save_dir", "entries"}
            or type(document["version"]) is not int or document["version"] != 1
            or document.get("save_dir") != str(save)):
        raise SandboxError("快照版本或原存档目录不匹配")
    # Python equality alone would accept true == 1 and 2.0 == 2.
    records = document["entries"]
    if not isinstance(records, dict) or any(
            record is not None and (not isinstance(record, dict)
                                    or type(record.get("size")) is not int
                                    or not isinstance(record.get("sha256"), str))
            for record in records.values()):
        raise SandboxError("快照文件大小或 SHA-256 字段无效")
    entries = inventory(data)
    if entries != records:
        raise SandboxError("备份内容与清单不符，拒绝回滚")
    return data, entries


def require_same_directory(path, identity):
    safe_path(path)
    current = checked_stat(path)
    if not stat.S_ISDIR(current.st_mode) or not os.path.samestat(current, identity):
        raise SandboxError(f"目录已被替换，拒绝继续 {path}")


def remove_tree(root, identity):
    # Preflight even failed staging trees. Never chmod a link or traverse a junction
    # during cleanup. Only clear Windows read-only bits on files being discarded.
    require_same_directory(root, identity)
    paths = list(walk_checked(root))
    for path, previous in reversed(paths):
        info = checked_stat(path)
        if not os.path.samestat(info, previous):
            raise SandboxError(f"清理时文件已被替换 {path}")
        if stat.S_ISDIR(info.st_mode):
            path.rmdir()
        else:
            if os.name == "nt" and not info.st_mode & stat.S_IWRITE:
                path.chmod(stat.S_IWRITE)
            path.unlink()
    root.rmdir()


@contextmanager
def staging_directory(parent, prefix):
    """On success the caller publishes or removes the workspace."""
    work = Path(tempfile.mkdtemp(prefix=prefix, dir=parent))
    identity = checked_stat(work)
    try:
        yield work, identity
    except BaseException as error:
        try:
            remove_tree(work, identity)
        except (SandboxError, OSError) as cleanup:
            raise SandboxError(f"{error}；暂存清理失败，请检查 {work}：{cleanup}") from error
        raise


def snapshot(save, backup, entries):
    backup = safe_path(backup)
    require_external(save, backup)
    reject_snapshot_tree(backup)
    backup.mkdir(parents=True, exist_ok=True)
    for _ in walk_checked(backup):
        pass
    with staging_directory(backup, PENDING) as (folder, identity):
        published = backup / ("snapshot-" + folder.name.removeprefix(PENDING))
        data = folder / "data"
        data.mkdir()
        copy_tree(save, data, entries)
        require_same_directory(folder, identity)
        manifest = folder / "manifest.json"
        document = {"version": 1, "save_dir": str(save), "entries": entries}
        with manifest.open("x", encoding="utf-8") as stream:
            json.dump(document, stream, ensure_ascii=False, indent=2)
        with (folder / "manifest.sha256").open("x", encoding="ascii") as stream:
            stream.write(digest(manifest))
        _, stored = read_snapshot(save, manifest, staging=True)
        if stored != entries:
            raise SandboxError("快照与原始存档不一致")
        require_closed()
        verify(save, entries)
        require_same_directory(folder, identity)
        if present(published):
            raise SandboxError(f"拒绝覆盖已有快照 {published}")
        folder.rename(published)
    manifest = published / "manifest.json"
    print(f"完整快照已校验，回滚参数 --manifest \"{manifest}\"", flush=True)
    return published / "data"


def clone(save, backup, source, target, force):
    if source not in SLOTS or target not in SLOTS or source == target:
        raise SandboxError("请选择两个不同的槽位，仅支持 Save1、Save2、Save3")
    entries = live_inventory(save)
    src, dst = source + ".sav", target + ".sav"
    for name in (src, dst, target + "BackUp"):
        if present(save / name) and name not in entries:
            raise SandboxError(f"槽位路径大小写或别名不明确 {name}")
    if not entries.get(src) or not entries[src]["size"]:
        raise SandboxError(f"源主档缺失或为空 {src}")
    if dst in entries and entries[dst] is None:
        raise SandboxError(f"目标主档是目录 {dst}")
    history = target + "BackUp"
    occupied = (entries.get(dst) and entries[dst]["size"]) or entries.get(history) or any(
        name.startswith(history + "/") for name in entries)
    if occupied and not force:
        raise SandboxError("目标已有主档或备份，确认覆盖请加 --force-overwrite-target")
    data = snapshot(save, backup, entries)
    with staging_directory(save.parent, ".save-clone-") as (tmp, identity):
        stage = tmp / dst
        copy_new(data / src, stage)
        if digest(stage) != entries[src]["sha256"]:
            raise SandboxError("暂存主档校验失败")
        require_closed()
        safe_path(save)
        require_same_directory(tmp, identity)
        checked_stat(stage)
        verify(save, entries)
        os.replace(stage, save / dst)
        verify(save, {**entries, dst: entries[src]})
        tmp.rmdir()
    print(f"已复制并校验 {src} → {dst}")


def rollback(save, manifest):
    data, entries = read_snapshot(save, manifest)
    live_id = checked_stat(save)
    before = live_inventory(save)
    work = Path(tempfile.mkdtemp(prefix=".save-rollback-", dir=save.parent))
    work_id = checked_stat(work)
    stage, original = work / "stage", work / "original"
    # Never recursively clean work: original may be the only surviving live copy.
    preserve = False
    stage_id = None
    try:
        stage.mkdir()
        stage_id = checked_stat(stage)
        copy_tree(data, stage, entries)
        require_closed()
        require_same_directory(save, live_id)
        require_same_directory(work, work_id)
        require_same_directory(stage, stage_id)
        verify(stage, entries)
        verify(save, before)
        if present(original):
            raise SandboxError(f"恢复目录已存在 {original}")
        preserve = True
        try:
            save.rename(original)
            require_same_directory(original, live_id)
            if present(save):
                raise SandboxError(f"存档路径已被重新创建 {save}")
            stage.rename(save)
            require_same_directory(save, stage_id)
            verify(save, entries)
            verify(original, before)
        except BaseException:
            try:
                # Check the actual names even if a rename raised after taking effect.
                require_same_directory(work, work_id)
                if present(original):
                    require_same_directory(original, live_id)
                    if present(save):
                        if present(stage):
                            raise SandboxError(f"拒绝覆盖新出现的目录 {save}")
                        require_same_directory(save, stage_id)
                        save.rename(stage)
                    original.rename(save)
                require_same_directory(save, live_id)
                verify(save, before)
                preserve = False
            except BaseException as exc:
                raise SandboxError(f"自动恢复失败，请保留恢复目录 {work}") from exc
            raise
        try:
            require_same_directory(save, stage_id)
            remove_tree(original, live_id)
        except (OSError, SandboxError) as exc:
            raise SandboxError(f"回滚已校验，但旧目录未清理完毕 {original}") from exc
        preserve = False
    finally:
        if not preserve:
            require_same_directory(work, work_id)
            if stage_id is not None and present(stage):
                remove_tree(stage, stage_id)
            work.rmdir()
    print("整目录回滚完成，文件列表和 SHA-256 校验通过")


def inspect_save(save):
    entries = inventory(save)
    for key in sorted(entries):
        info = entries[key]
        if info is not None:
            print(f"{key}  {info['size']} 字节  SHA-256 {info['sha256']}")
    for slot in SLOTS:
        if slot + ".sav" not in entries:
            print(f"{slot} 未检测到主档")


class ChineseParser(argparse.ArgumentParser):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs, add_help=False, allow_abbrev=False)
        self._optionals.title = "选项"
        self.add_argument("-h", "--help", action="help", help="显示使用说明并退出")

    def format_usage(self):
        return super().format_usage().replace("usage: ", "用法 ", 1)

    def format_help(self):
        return super().format_help().replace("usage: ", "用法 ", 1)

    def error(self, message):
        self.print_usage(sys.stderr)
        self.exit(2, "命令或参数有误，请按上方用法填写，使用 --help 查看详情。\n")


def parse_args(argv):
    parser = ChineseParser(
        description="Chrono Ark 离线存档工具。写入前请退出游戏并暂停云同步。",
        epilog=WARNING,
    )
    common = argparse.ArgumentParser(add_help=False)
    common.add_argument("--save-dir", metavar="目录", default=argparse.SUPPRESS,
                        help="存档目录（Windows 默认使用当前用户的游戏目录）")
    parser.add_argument("--save-dir", metavar="目录", help="指定存档目录，也可放在子命令后")
    commands = parser.add_subparsers(dest="command", required=True, title="操作")
    for name, help_text in (
        ("inspect", "只读列出文件大小及 SHA-256"),
        ("snapshot", "创建独立的整目录快照"),
        ("clone", "备份整个目录后只复制主档"),
        ("rollback", "用快照替换整个目录，移除快照后新增的文件"),
    ):
        cmd = commands.add_parser(name, parents=[common], help=help_text,
                                  description=help_text, epilog=WARNING)
        if name in ("snapshot", "clone"):
            cmd.add_argument("--backup-dir", metavar="目录", help="默认在存档同级建立独立备份目录")
        if name == "clone":
            cmd.add_argument("--from", dest="source", required=True, metavar="源槽")
            cmd.add_argument("--to", dest="target", required=True, metavar="目标槽")
            cmd.add_argument("--force-overwrite-target", action="store_true",
                             help="允许在新快照校验通过后覆盖已有目标")
        if name == "rollback":
            cmd.add_argument("--manifest", required=True, metavar="清单路径")
    return parser.parse_args(argv)


def main(argv=None):
    args = parse_args(argv)
    try:
        if args.save_dir is None:
            if os.name != "nt":
                raise SandboxError("请用 --save-dir 指定存档目录")
            args.save_dir = Path.home() / "AppData" / "LocalLow" / "AlFine" / "ChronoArk"
        save = safe_path(args.save_dir)
        if save == save.parent or not save.is_dir():
            raise SandboxError("请指定已存在的存档目录，不能使用磁盘根目录")
        print(WARNING)
        if args.command == "inspect":
            inspect_save(save)
            return 0
        require_closed()
        if args.command == "rollback":
            rollback(save, args.manifest)
        else:
            backup = (args.backup_dir if args.backup_dir is not None
                      else save.with_name(save.name + "-snapshots"))
            if args.command == "snapshot":
                snapshot(save, backup, live_inventory(save))
            else:
                clone(save, backup, args.source, args.target, args.force_overwrite_target)
        return 0
    except (SandboxError, OSError, ValueError, RuntimeError) as exc:
        print(f"操作失败，{exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    for stream in (sys.stdout, sys.stderr):
        stream.reconfigure(encoding="utf-8", errors="backslashreplace")
    sys.exit(main())
