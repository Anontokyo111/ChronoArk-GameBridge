"""Generate a local Cordis bundle without changing the desktop profile."""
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

HERE = Path(__file__).resolve().parent
NAME = "@local/chronoark-companion"
COMPANION_VERSION = "0.2.7"


def _check_path(path, *, directory=False):
    try:
        info = path.lstat()
    except FileNotFoundError:
        return False
    valid = stat.S_ISDIR if directory else stat.S_ISREG
    if (not valid(info.st_mode) or stat.S_ISLNK(info.st_mode)
            or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT):
        raise ValueError(f"拒绝写入链接、重解析点或异常路径：{path}")
    return True


def _originals(target, names):
    if not _check_path(target, directory=True) or not any(target.iterdir()):
        return {}
    originals = {name: (target / name).read_bytes() for name in names if _check_path(target / name)}
    try:
        package = json.loads(originals["package.json"])
        entry, = json.loads(originals["cordis.patch.yml"])
        item, = entry["insert"]
        if (package["name"] == item["name"] == NAME and item["id"] == "chronoark-companion"
                and package["exports"]["."] == "./index.mjs"
                and package["dsh"]["bundle"]["patch"] == "./cordis.patch.yml"
                and re.fullmatch(rb'export \* from "file:/[^"\r\n]+/index\.mjs"\r?\n?', originals["index.mjs"])):
            return originals
    except (KeyError, ValueError, TypeError):
        pass
    raise ValueError(f"无法确认是受管的 GameBridge 伴侣插件，未覆盖：{target}")


def _rollback(target, stage, backup, originals, published):
    errors = []
    for name in reversed(published):
        path = target / name
        try:
            if not _check_path(target, directory=True):
                raise FileNotFoundError(target)
            _check_path(path)
            if name in originals:
                # Never consume the only recovery copy during a partial rollback.
                shutil.copy2(backup / name, stage / name)
                os.replace(stage / name, path)
                if path.read_bytes() != originals[name]:
                    raise OSError("恢复后内容不一致")
            else:
                path.unlink(missing_ok=True)
                if _check_path(path):
                    raise OSError("新增文件仍存在")
        except Exception as exc:
            errors.append(f"{name}: {exc}")
    return errors


def _publish(target, shim, plugin, patch):
    # Stage on the same volume. Activate the patch last, without replacing
    # the directory or touching files owned by the user.
    with tempfile.TemporaryDirectory(dir=target.parent, prefix=".dsh-") as tmp:
        stage = Path(tmp)
        files = {"index.mjs": shim, "package.json": plugin, "cordis.patch.yml": patch}
        for name, data in files.items():
            text = data if name == "index.mjs" else json.dumps(data, indent=2)
            (stage / name).write_text(text, encoding="utf8")
        for name, data in files.items():
            text = (stage / name).read_text(encoding="utf8")
            if (text if name == "index.mjs" else json.loads(text)) != data:
                raise ValueError(f"Invalid staged bundle file: {name}")
        originals = _originals(target, files)
        target.mkdir(exist_ok=True)
        backup = Path(tempfile.mkdtemp(dir=target.parent, prefix=".dsh-", suffix=".previous"))
        published = []
        try:
            for name, original in originals.items():
                shutil.copy2(target / name, backup / name)
                if (backup / name).read_bytes() != original:
                    raise OSError(f"恢复副本校验失败：{name}")
            if _originals(target, files) != originals:
                raise OSError("插件在发布前已被修改")
            for name in files:
                os.replace(stage / name, target / name)
                published.append(name)
        except BaseException as exc:
            errors = _rollback(target, stage, backup, originals, published)
            if published and not errors:
                try:
                    if _originals(target, files) != originals:
                        errors.append("恢复后文件与原件不一致")
                except (OSError, ValueError) as check:
                    errors.append(str(check))
            if errors:
                raise RuntimeError(f"发布失败（{exc}），回滚不完整：{'；'.join(errors)}。"
                                   f"请从恢复目录核对并还原：{backup}") from exc
            shutil.rmtree(backup)
            raise
        shutil.rmtree(backup)


def configure(client, slot=None, port=18765, *, read_only=False, pet_slot=None):
    if type(port) is not int or not 1 <= port <= 65535:
        raise ValueError("Expected a port in 1..65535.")
    for value in (slot, pet_slot):
        if value not in (None, "") and (not isinstance(value, str) or not re.fullmatch(r"Save[1-9][0-9]*", value)):
            raise ValueError("Expected a save slot such as Save3.")
    if slot and pet_slot and slot != pet_slot:
        raise ValueError("桌宠与代玩必须绑定同一存档。")
    pet_slot = pet_slot or slot or None
    play_slot = None if read_only else slot or None
    root = client.resolve(strict=True)
    python = root/".venv/Scripts/python.exe"
    app = root/"app"
    if not python.is_file() or not (app/"bridge_mcp.py").is_file():
        raise RuntimeError("Run Setup.cmd in GameBridge-Connect first.")
    args = ["--port", str(port), "--desktop"]
    if play_slot:
        args.extend(["--play-slot", play_slot])
    if pet_slot:
        args.extend(["--pet-slot", pet_slot])
    subprocess.run([python, "-I", "-B", "-X", "utf8", "-u", HERE/"worker.py",
                    *args, "--companion", HERE, "--preflight"],
                   env=dict(os.environ, GB_CONNECT_APP=str(app), GB_DSH_HOST="0"), check=True)
    target=HERE/"DSH-Plugin"
    plugin={"name":NAME, "type":"module","private":True,"version":COMPANION_VERSION,"exports":{".":"./index.mjs"},
            "dsh":{"bundle":{"patch":"./cordis.patch.yml"}}}
    cfg={"port":port,"python":str(python),"clientApp":str(app),"playSlot":play_slot,
         "petSlot":pet_slot,"companion":str(HERE),"desktop":True}
    patch=[{"insert":[{"id":"chronoark-companion","name":NAME,"inject":["tools","sessionController"],"config":cfg}]}]
    _publish(target, "export * from "+json.dumps((HERE/"index.mjs").as_uri())+"\n", plugin, patch)
    print("DSH NEXT local bundle:",target)
    print(f"代玩存档：{play_slot}" if play_slot else "只读参谋，未授权代玩。")


def main(argv=None):
    parser=argparse.ArgumentParser(allow_abbrev=False)
    parser.add_argument("--client",type=Path,default=HERE.parent/"GameBridge-Connect")
    parser.add_argument("--slot", help="授权代玩的存档，例如 Save3。省略即只读。")
    parser.add_argument("--read-only", action="store_true", help="只读参谋，--slot 仅用于桌宠绑定")
    parser.add_argument("--pet-slot", help="仅绑定桌宠，不授予代玩权限")
    parser.add_argument("--port",type=int,default=18765)
    args=parser.parse_args(argv)
    # Keep the interactive Configure.cmd entry. Omission in a scripted call is read-only.
    if not (sys.argv[1:] if argv is None else argv) and sys.stdin.isatty():
        args.slot = input("只读参谋请直接回车。授权代玩请输入存档名（如 Save3）：").strip()
    configure(args.client, args.slot, args.port, read_only=args.read_only, pet_slot=args.pet_slot)


if __name__ == "__main__":
    main()
