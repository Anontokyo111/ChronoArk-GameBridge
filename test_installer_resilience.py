"""Offline installer tests. Never run a host, venv, Steam probe or shortcut command."""
import codecs
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import tomllib
import unittest
from unittest.mock import patch

from tools import antigravity_setup as ag, dsh_next as dsh, setup_connect as connect


def snapshot(root):
    return {p.relative_to(root): p.read_bytes() if p.is_file() else None for p in root.rglob("*")}


class Isolated(unittest.TestCase):
    def setUp(self):
        self.home = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.root = self.home / "中文 安装 & Jack's $game"
        self.root.mkdir()
        self.enterContext(patch.dict(os.environ, HOME=str(self.home), USERPROFILE=str(self.home),
                                     LOCALAPPDATA=str(self.home), CODEX_HOME=str(self.home / ".codex")))
        self.enterContext(patch.object(Path, "home", return_value=self.home))
        self.enterContext(patch.object(tempfile, "tempdir", str(self.home)))
        self.enterContext(patch.object(connect, "ROOT", self.root))
        self.enterContext(patch.object(dsh, "ROOT", self.root))
        self.steam = self.enterContext(patch.object(connect, "steam_path", return_value=None))
        self.enterContext(patch.object(connect.venv, "create", side_effect=AssertionError("venv")))
        self.enterContext(patch.object(subprocess, "Popen", side_effect=AssertionError("process")))
        self.output = self.enterContext(patch.object(sys, "stdout", io.StringIO()))
        self.errors = self.enterContext(patch.object(sys, "stderr", io.StringIO()))
        self.python = self.root / "环境/python.exe"


class ConnectTests(Isolated):
    def setUp(self):
        super().setUp()
        self.real_prepare = connect.prepare
        self.prepare = self.enterContext(patch.object(connect, "prepare", return_value=self.python))
        self.toml = self.root / "codex-mcp-config.toml"
        self.json = self.root / "chronoark-mcp.json"

    def test_host_toml_untouched_and_exports_switch_together(self):
        host = self.home / ".codex/config.toml"
        host.parent.mkdir()
        for data in (b"", b"[broken", codecs.BOM_UTF8 + b"[mcp_servers.other]\ncommand='old'\n"
                     b"[mcp_servers.chronoark-gamebridge]\ncommand='old'"):
            host.write_bytes(data)
            self.toml.write_bytes(codecs.BOM_UTF8 + b"[mcp_servers.chronoark-gamebridge]\ncommand='old'")
            self.json.write_bytes(b"")
            for slot in ("", "Save1", "Save3", ""):
                connect.setup(slot, host="codex")
                first = snapshot(self.root)
                connect.setup(slot, host="codex")
                self.assertEqual(snapshot(self.root), first)
                self.assertEqual(host.read_bytes(), data)
                servers = tomllib.loads(self.toml.read_text("utf8"))["mcp_servers"]
                self.assertEqual(servers, json.loads(self.json.read_bytes())["mcpServers"])
                self.assertEqual(list(servers), ["chronoark"])
                self.assertEqual(servers["chronoark"]["command"], str(self.python))
                self.assertEqual(servers["chronoark"]["args"], ["-E", "-s", "-B", "-X", "utf8",
                                 str(self.root / "app/bridge_mcp.py"), "--port", "18765"] +
                                 (["--play-slot", slot] if slot else []))

    def test_damaged_or_shared_exports_are_not_overwritten(self):
        for path, data in ((self.toml, b"[broken"), (self.json, b"{"),
                           (self.toml, b"[mcp_servers.other]\ncommand='other'"),
                           (self.json, b'{"mcpServers":{"other":{}}}'),
                           (self.json, b'{"mcpServers":{"other":{}},"mcpServers":{}}')):
            with self.subTest(path=path, data=data):
                self.toml.write_bytes(b"")
                self.json.write_bytes(b"")
                path.write_bytes(data)
                with self.assertRaisesRegex(ValueError, path.name):
                    connect.setup("1", host="codex")
                self.assertEqual(path.read_bytes(), data)
                self.assertEqual((self.toml if path == self.json else self.json).read_bytes(), b"")
                self.assertIn(data, [p.read_bytes() for p in self.root.glob("*.bak")])

    def test_locked_second_export_restores_pair(self):
        connect.setup("1", host="codex")
        if os.name != "nt":
            replace = os.replace

            def locked(src, dest):
                if dest == self.toml:
                    raise PermissionError(str(dest))
                return replace(src, dest)

            self.enterContext(patch.object(os, "replace", locked))
        self.toml.chmod(0o444)
        try:
            before = snapshot(self.root)
            with self.assertRaises(OSError):
                connect.setup("3", host="codex")
            self.assertEqual(snapshot(self.root), before)
        finally:
            self.toml.chmod(0o666)

    def test_no_partial_exports_on_denied_directory(self):
        with patch.object(tempfile, "mkdtemp", side_effect=PermissionError(str(self.root))), \
                self.assertRaises(PermissionError) as error:
            connect.setup("", host="codex")
        self.assertIn(str(self.root), str(error.exception))
        self.assertEqual(snapshot(self.root), {})

    def test_invalid_cli_before_prepare(self):
        for args in (["--slot", "Save0"], ["--host", "dsh", "--port", "65536"],
                     ["--host", "codex", "--sl", "1"]):
            with self.subTest(args=args), self.assertRaises((ValueError, SystemExit)):
                connect.main(args)
        self.prepare.assert_not_called()

    def test_new_environment_failure_does_not_block_retry(self):
        def interrupted(path, **kwargs):
            path.mkdir(exist_ok=True)
            (path / "Scripts").mkdir()
            (path / "Scripts/python.exe").touch()
            raise PermissionError("venv locked")

        self.enterContext(patch.object(sys, "platform", "win32"))
        with patch.object(connect.venv, "create", interrupted), self.assertRaisesRegex(PermissionError, "venv locked"):
            self.real_prepare("", None, 18765, False)
        env = self.root / ".venv"
        self.assertFalse(env.exists())
        env.mkdir()
        (env / "keep").touch()
        with self.assertRaisesRegex(ValueError, ".venv"):
            self.real_prepare("", None, 18765, False)
        self.assertTrue((env / "keep").exists())

    def test_dsh_wizard_exports_the_exact_mode_and_port(self):
        for value, flags in (("", "--read-only"), ("3", "--slot Save3")):
            with patch("builtins.input", side_effect=["3", value]), patch.object(subprocess, "run") as run:
                connect.main(["--skip-backup", "--port", "19102"])
            output = self.output.getvalue()
            self.assertIn(f"configure.py --port 19102 {flags}", output)
            self.assertNotIn("进游戏别按 F9", output)
            if not value:
                self.assertNotIn("--slot", output)
            run.assert_not_called()
            self.output.seek(0)
            self.output.truncate()

    def test_shortcuts_pin_the_host_port_and_only_the_selected_slot(self):
        for port, slot in ((18765, "2"), (19101, "Save99"), (18765, "")):
            with patch("builtins.input", side_effect=["2", slot, "y"]) as inputs, \
                    patch.object(subprocess, "run") as run:
                connect.main(["--skip-backup", "--port", str(port)])
            self.assertIn("1~99", inputs.call_args_list[1].args[0])
            entry = json.loads(self.json.read_bytes())["mcpServers"]["chronoark"]
            args = entry["args"][entry["args"].index("--port"):]
            self.assertEqual(args[:2], ["--port", str(port)])
            if slot:
                self.assertEqual(args[2:], ["--play-slot", connect.normalize_slot(slot)])
            pet_args = run.call_args.kwargs["env"]["GB_ARGS"]
            self.assertTrue(pet_args.endswith("--host codex " + " ".join(args).replace("--play-slot", "--slot")))

    def manifest(self, dest):
        info = dest.with_suffix(".manifest")
        raw = (info / "manifest.json").read_bytes()
        self.assertEqual((info / "manifest.sha256").read_text("ascii"),
                         hashlib.sha256(raw).hexdigest() + "  manifest.json\n")
        data = json.loads(raw)
        self.assertEqual(data["backup"], dest.name)
        paths = {f.relative_to(dest).as_posix() for f in dest.rglob("*") if f.is_file()}
        self.assertEqual(paths, {f["path"] for f in data["files"]})
        for item in data["files"]:
            content = (dest / item["path"]).read_bytes()
            self.assertEqual((item["bytes"], item["sha256"]), (len(content), hashlib.sha256(content).hexdigest()))
        return data

    def test_partial_backup_reports_missing_linked_and_verified_accounts(self):
        self.steam.return_value = self.home / "Steam"
        users = self.steam.return_value / "userdata"
        for user in ("11", "22", "33", "44"):
            (users / user).mkdir(parents=True)
        first = users / "11/1188930/remote"
        second = users / "22/1188930/remote"
        for root in (first, second):
            (root / "sub").mkdir(parents=True)
            (root / "sub/中文.sav").write_bytes(b"verified")
        (second / "unsafe.sav").write_bytes(b"skip")
        linked = connect.linked
        links = {second / "unsafe.sav", users / "33"}
        with patch.object(connect, "linked", side_effect=lambda p: p in links or linked(p)), \
                patch("builtins.input", side_effect=["", "4", ""]):
            connect.main(["--skip-shortcut"])
        dest, = [f for f in (self.root / "SaveBackup").iterdir() if not f.suffix]
        data = self.manifest(dest)
        self.assertEqual(data["steamAccounts"], ["11", "22"])
        self.assertEqual({s["account"]: (s["status"], s["fileCount"]) for s in data["sources"]},
                         {None: ("missing", 0), "11": ("copied", 1), "22": ("skipped", 1),
                          "33": ("skipped", 0), "44": ("missing", 0)})
        output = self.output.getvalue()
        for term in ("本地存档", "Steam 账号 11", "Steam 账号 44", "unsafe.sav", "备份范围有限", "manifest.sha256"):
            self.assertIn(term, output)
        self.assertNotIn("已安全备份", output)

    def test_failed_digest_excludes_entire_source_and_keeps_verified_source(self):
        local = self.home / "AppData/LocalLow/AlFine/ChronoArk"
        local.mkdir(parents=True)
        (local / "Save1.sav").write_bytes(b"before")
        (local / "Save2.xml").write_bytes(b"original")
        self.steam.return_value = self.home / "Steam"
        remote = self.steam.return_value / "userdata/11/1188930/remote"
        remote.mkdir(parents=True)
        (remote / "Save1.sav").write_bytes(b"steam")
        copy = shutil.copy2

        def corrupt(src, dst):
            copy(src, dst)
            if src.suffix == ".xml":
                dst.write_bytes(b"damaged!")

        with patch.object(shutil, "copy2", corrupt), self.assertRaisesRegex(OSError, "SHA-256"):
            connect.backup_saves()
        dest, = [f for f in (self.root / "SaveBackup").iterdir() if not f.suffix]
        data = self.manifest(dest)
        self.assertEqual([(s["status"], s["fileCount"]) for s in data["sources"]], [("failed", 0), ("copied", 1)])
        self.assertFalse((dest / "ChronoArk").exists())
        self.assertEqual((local / "Save2.xml").read_bytes(), b"original")
        self.assertIn("备份范围有限", self.output.getvalue())
        self.assertIn("failed", self.output.getvalue())

    def test_local_history_keeps_verified_files_but_never_follows_junction(self):
        history = self.home / "AppData/LocalLow/AlFine/ChronoArk/Save1BackUp"
        history.mkdir(parents=True)
        (history / "one.bin").write_bytes(b"backup")
        external = self.home / "outside"
        external.mkdir()
        (external / "other.sav").write_bytes(b"private")
        link = history / "linked"
        if os.name == "nt":
            import _winapi
            _winapi.CreateJunction(str(external), str(link))
        else:
            link.symlink_to(external, target_is_directory=True)
        data = self.manifest(connect.backup_saves())
        self.assertEqual([f["path"] for f in data["files"]], ["ChronoArk/Save1BackUp/one.bin"])
        local, = [s for s in data["sources"] if s["source"] == "本地存档"]
        self.assertEqual((local["status"], local["fileCount"]), ("skipped", 1))
        self.assertIn("linked", local["details"][0])
        self.assertEqual(data["steamAccounts"], [])

    def test_manifest_publish_error_leaves_no_success_or_unpaired_batch(self):
        local = self.home / "AppData/LocalLow/AlFine/ChronoArk"
        local.mkdir(parents=True)
        (local / "Save1.sav").write_bytes(b"unchanged")
        rename = Path.rename

        def locked(path, target):
            if path.name == "saves":
                raise PermissionError("cannot publish")
            return rename(path, target)

        with patch.object(Path, "rename", locked), self.assertRaisesRegex(PermissionError, "cannot publish"):
            connect.backup_saves()
        self.assertFalse(list((self.root / "SaveBackup").iterdir()))
        self.assertNotIn("已复制并通过", self.output.getvalue())
        self.assertEqual((local / "Save1.sav").read_bytes(), b"unchanged")

    def test_no_save_directories_then_steam_only(self):
        self.assertIsNone(connect.backup_saves())
        self.steam.return_value = self.home / "Steam 临时"
        self.assertIsNone(connect.backup_saves())
        self.assertFalse((self.root / "SaveBackup").exists())
        self.assertIn("未生成备份", self.output.getvalue())
        relative = Path("userdata/123/1188930/remote/中文 1.sav")
        source = self.steam.return_value / relative
        source.parent.mkdir(parents=True)
        source.write_bytes(b"save")
        dest = connect.backup_saves()
        self.assertEqual((dest / relative).read_bytes(), b"save")
        self.assertEqual(self.manifest(dest)["steamAccounts"], ["123"])

    def test_save_copy_failure_removes_only_new_backup(self):
        local = self.home / "AppData/LocalLow/AlFine/ChronoArk"
        local.mkdir(parents=True)
        (local / "Save1.sav").write_bytes(b"save")
        (local / "Save3.xml").write_bytes(b"xml")
        connect.backup_saves()
        before = snapshot(self.home)
        copy = shutil.copy2

        def locked(src, dest):
            if src.suffix == ".xml":
                raise PermissionError(str(src))
            return copy(src, dest)

        with patch.object(shutil, "copy2", locked), self.assertRaisesRegex(PermissionError, "Save3.xml"):
            connect.backup_saves()
        self.assertEqual(snapshot(self.home), before)


class PluginTests(Isolated):
    def setUp(self):
        super().setUp()
        (self.root / "bridge_mcp.py").touch()
        self.target = self.home / ".gemini/config/plugins" / ag.NAME
        self.config = self.target / "mcp_config.json"
        self.enterContext(patch.object(ag, "interpreter", return_value=str(self.python)))

    def cli(self, *args, reject=False):
        argv = ["setup", "--bridge-dir", str(self.root), "--skip-smoke", "--json", *args]
        with patch.object(sys, "argv", argv), patch.object(sys, "stdout", io.StringIO()) as output:
            code = ag.main()
            self.assertEqual(code, int(reject), output.getvalue())
            return json.loads(output.getvalue())

    def test_alias_bom_and_other_services_survive_switch(self):
        host = self.target.parents[1] / "config.json"
        host.parent.mkdir(parents=True)
        host.write_bytes(b"{broken")
        self.cli()
        other = {"command": str(self.python), "args": ["中文 参数"]}
        original = {"mcpServers": {"other": other, "chronoark": {}, ag.NAME: {}}, "extra": 1}
        self.config.write_text(json.dumps(original), encoding="utf-8-sig")
        for slot in ("Save1", "Save3", None):
            flags = ["--play-slot", slot] if slot else []
            self.cli(*flags)
            first = snapshot(self.target)
            self.cli(*flags)
            self.assertEqual(first, snapshot(self.target))
            cfg = json.loads(self.config.read_bytes())
            self.assertEqual(set(cfg["mcpServers"]), {"other", ag.NAME})
            self.assertEqual(cfg["mcpServers"]["other"], other)
            self.assertEqual(cfg["extra"], 1)
            self.assertEqual(cfg["mcpServers"][ag.NAME]["args"],
                             [*ag.FLAGS, str(self.root / "bridge_mcp.py"), "--port", "18765", *flags])
            self.assertEqual(host.read_bytes(), b"{broken")
        self.cli("--uninstall", reject=True)
        self.assertEqual(snapshot(self.target), first)

    def test_damaged_manifest_preserved_and_backed_up(self):
        self.cli()
        path = self.target / "plugin.json"
        path.write_bytes(b"{broken")
        before = snapshot(self.target)
        self.assertIn(path.name, self.cli("--uninstall", reject=True)["error"])
        self.assertEqual(snapshot(self.target), before)
        self.assertIn(path.read_bytes(), [p.read_bytes() for p in self.target.parent.glob("*.bak")])

    def test_damaged_config_preserved_and_backed_up(self):
        self.cli()
        for data in (b"{", b"\xff", b'{"mcpServers":[]}', b'{"mcpServers":{"a":{},"a":{}}}'):
            with self.subTest(data=data):
                self.config.write_bytes(data)
                before = snapshot(self.target)
                error = self.cli("--play-slot", "Save3", reject=True)["error"]
                self.assertIn(self.config.name, error)
                self.assertEqual(snapshot(self.target), before)
                self.assertIn(data, [p.read_bytes() for p in self.target.parent.glob("*.bak")])

    def test_empty_config_then_uninstall_only_managed(self):
        self.cli()
        self.config.write_bytes(codecs.BOM_UTF8)
        self.cli("--play-slot", "Save1")
        self.assertEqual(list(json.loads(self.config.read_bytes())["mcpServers"]), [ag.NAME])
        sibling = self.target.parent / "other"
        sibling.mkdir()
        self.cli("--target-dir", str(sibling), "--uninstall", reject=True)
        self.cli("--uninstall")
        self.assertTrue(sibling.exists())
        self.assertFalse(self.target.exists())

    def test_invalid_arguments_and_foreign_directories(self):
        (self.root / "plugin.json").write_text(json.dumps({"name": ag.NAME}))
        before = snapshot(self.home)
        for flags in (["--target-dir", str(self.root)], ["--target-dir", str(self.home / "config.json")],
                      ["--port", "0"], ["--port", "65536"], ["--play-slot", "../Save1"],
                      ["--bridge-dir", str(self.home / "missing")]):
            with self.subTest(flags=flags):
                self.cli(*flags, reject=True)
        self.assertEqual(snapshot(self.home), before)

    def test_do_not_delete_bridge_inside_managed_target(self):
        self.cli()
        script = self.target / "bridge_mcp.py"
        script.write_bytes(b"local install")
        self.cli("--bridge-dir", str(self.target), reject=True)
        self.assertEqual(script.read_bytes(), b"local install")

    def test_concurrent_edit_not_discarded_during_staging(self):
        self.cli()
        updated = b'{"mcpServers":{"other":{"command":"user"}}}'
        copy = shutil.copyfile

        def editing(src, dest):
            self.config.write_bytes(updated)
            return copy(src, dest)

        with patch.object(shutil, "copyfile", editing):
            self.assertIn("changed", self.cli("--play-slot", "Save1", reject=True)["error"])
        self.assertEqual(self.config.read_bytes(), updated)

    def test_failed_publish_restores_directory(self):
        self.cli()
        before = snapshot(self.home)
        rename = Path.rename

        def fail_stage(path, dest):
            if path.name == "new" and dest == self.target:
                raise PermissionError("locked publish")
            return rename(path, dest)

        with patch.object(Path, "rename", fail_stage):
            self.assertIn("locked publish", self.cli("--play-slot", "Save3", reject=True)["error"])
        self.assertEqual(snapshot(self.home), before)

    def test_directory_locked_success_publishes_config_last(self):
        self.cli()
        stale = self.target / "old.txt"
        stale.touch()
        with patch.object(Path, "rename", side_effect=PermissionError("busy")), \
                patch.object(os, "replace", wraps=os.replace) as replace:
            self.cli("--play-slot", "Save3")
        self.assertEqual(replace.call_args.args[1], self.config)
        for call in replace.call_args_list:
            src, dest = call.args
            self.assertEqual(src.parent, dest.parent)
        self.assertFalse(stale.exists())
        self.assertIn(b"Save3", self.config.read_bytes())
        self.assertEqual(list(self.target.parent.iterdir()), [self.target])

    def test_directory_and_config_locked_rolls_back_supporting_files(self):
        self.cli()
        (self.target / "README.md").write_bytes(b"old version")
        (self.target / "rules/AGENTS.md").unlink()
        (self.target / "rules").rmdir()
        before = snapshot(self.home)
        replace = os.replace

        def locked(src, dest):
            if dest == self.config:
                raise PermissionError("locked config")
            return replace(src, dest)

        with patch.object(Path, "rename", side_effect=PermissionError("busy")), patch.object(os, "replace", locked):
            self.assertIn("locked config", self.cli("--play-slot", "Save1", reject=True)["error"])
        self.assertEqual(snapshot(self.home), before)


    def test_double_lock_keeps_original_files_for_recovery(self):
        self.cli()
        readme = self.target / "README.md"
        readme.write_bytes(b"previous version")
        replace = os.replace

        def locked(src, dest):
            if dest == self.config or (dest == readme and Path(src).name == readme.name):
                raise PermissionError("locked")
            return replace(src, dest)

        with patch.object(Path, "rename", side_effect=PermissionError("busy")), patch.object(os, "replace", locked):
            error = self.cli("--play-slot", "Save3", reject=True)["error"]
        backup, = self.target.parent.glob("*.previous")
        self.assertIn(str(backup), error)
        self.assertEqual((backup / "originals" / readme.name).read_bytes(), b"previous version")
        self.assertNotIn(b"--play-slot", self.config.read_bytes())

    def test_uninstall_reports_locked_cleanup_location(self):
        self.cli()
        remove = shutil.rmtree

        def locked(folder, *args, **kwargs):
            if Path(folder).suffix == ".previous":
                raise PermissionError("cleanup locked")
            return remove(folder, *args, **kwargs)

        with patch.object(shutil, "rmtree", locked):
            result = self.cli("--uninstall")
        self.assertFalse(self.target.exists())
        self.assertIn("cleanup locked", result["warning"])
        self.assertTrue((Path(result["backup_dir"]) / ag.NAME / ag.MARKER).is_file())

    def test_uninstall_does_not_partially_delete_on_lock(self):
        self.cli()
        before = snapshot(self.target)
        remove = shutil.rmtree

        def locked(folder, *args, **kwargs):
            if Path(folder) == self.target:
                (self.target / ag.MARKER).unlink()
                raise PermissionError("locked")
            return remove(folder, *args, **kwargs)

        with patch.object(shutil, "rmtree", locked), patch.object(Path, "rename", side_effect=PermissionError("locked")):
            self.cli("--uninstall", reject=True)
        self.assertEqual(snapshot(self.target), before)


class DshTests(Isolated):
    def setUp(self):
        super().setUp()
        self.patch = self.root / "桌面 配置.yml"
        self.bundle = self.root / "本地 插件"
        self.module = self.root / "integrations/dsh/index.mjs"
        self.module.parent.mkdir(parents=True)
        self.module.touch()
        self.module.with_name("worker.py").touch()

    def cli(self, *args):
        with patch.object(sys, "argv", ["dsh_next", *map(str, args)]):
            return dsh.main()

    def test_patch_mode_switch_in_fresh_exports(self):
        for i, slot in enumerate(("Save1", "Save3", None)):
            path = self.root / f"patch {i}.yml"
            flags = ["--play-slot", slot] if slot else []
            self.assertEqual(self.cli("--export-native", path, *flags), 0)
            layer, = json.loads(path.read_bytes())
            item, = layer["insert"]
            self.assertEqual(item["id"], ag.NAME)
            self.assertEqual(item["config"].get("playSlot"), slot)
            self.assertEqual(dsh.overlay(slot, 18765, "model")[-1]["insert"][0]["config"]["args"],
                             [str(self.root / "bridge_mcp.py"), "--port", "18765", *flags])

    def test_exclusive_exports_preserve_existing_configs(self):
        for data in (b"", codecs.BOM_UTF8 + b"[]", b"{broken",
                     b'[{"insert":[{"id":"chronoark"},{"id":"other"}]}]'):
            self.patch.write_bytes(data)
            with self.assertRaises((SystemExit, FileExistsError)):
                self.cli("--export-native", self.patch)
            self.assertEqual(self.patch.read_bytes(), data)

    def test_one_native_entry_per_bundle_and_no_duplicate_enable(self):
        companion = self.root / "桌宠 目录"
        companion.mkdir()
        (companion / "companion.py").touch()
        for slot in (None, "Save1", "Save3", None):
            folder = self.root / f"bundle {slot}"
            flags = ["--play-slot", slot] if slot else []
            args = ["--bundle", folder, "--companion", companion, "--port", 18766, *flags]
            if not folder.exists():
                self.assertEqual(self.cli(*args), 0)
            before = snapshot(folder)
            with self.assertRaises((SystemExit, FileExistsError)):
                self.cli(*args)
            self.assertEqual(snapshot(folder), before)
            layer, = json.loads((folder / "cordis.patch.yml").read_bytes())
            entry, = layer["insert"]
            self.assertEqual(entry["id"], ag.NAME)
            self.assertEqual(entry["config"].get("playSlot"), slot)
            self.assertEqual(entry["config"]["port"], 18766)
            self.assertEqual(entry["config"]["companion"], str(companion))
            self.assertEqual("inject" in entry, bool(slot))
            self.assertEqual("desktop" in entry["config"], bool(slot))
            self.assertIn(self.module.as_uri(), (folder / "index.mjs").read_text("utf8"))

    def test_reject_ambiguous_flags_and_invalid_paths(self):
        for flags in (["--play", "Save3"], ["--play-slot", "Save0"], ["--port", "65536"],
                      ["--export-native", self.patch], ["--companion", self.root], ["--companion", self.patch]):
            with self.subTest(flags=flags), self.assertRaises(SystemExit):
                self.cli("--bundle", self.bundle, *flags)
            self.assertFalse(self.bundle.exists())
        with self.assertRaises(SystemExit):
            self.cli("--install", self.root, "test")
        self.assertIn("DSH NEXT.exe", self.errors.getvalue())

    def test_missing_module_does_not_export_broken_bundle(self):
        self.module.unlink()
        with self.assertRaises(SystemExit):
            self.cli("--bundle", self.bundle)
        self.assertFalse(self.bundle.exists())

    def test_failed_bundle_write_allows_retry(self):
        write = Path.write_text

        def locked(path, *args, **kwargs):
            if path.name == "cordis.patch.yml":
                raise PermissionError("locked patch")
            return write(path, *args, **kwargs)

        with patch.object(Path, "write_text", locked), self.assertRaisesRegex(PermissionError, "locked patch"):
            dsh.export_bundle(self.bundle, dsh.native_entry("Save3"))
        self.assertFalse(self.bundle.exists())
        self.assertEqual(self.cli("--bundle", self.bundle), 0)

    def test_patch_write_failure_leaves_no_file(self):
        def failed(data, out, **kwargs):
            out.write("[")
            raise OSError("disk full")

        with patch.object(json, "dump", failed), self.assertRaises((OSError, SystemExit)):
            self.cli("--export-native", self.patch)
        self.assertFalse(self.patch.exists())
