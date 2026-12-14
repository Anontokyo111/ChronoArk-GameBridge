"""Release boundary tests. No game, Steam access or network required."""
import json
from pathlib import Path
import tempfile
import tomllib
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from tools.package_v14 import MOD, FILES, ROOT, check_workshop
from tools.package_lite import build
from tools import package_companion, setup_connect as installer, sync_public


class ReleaseTests(unittest.TestCase):
    def test_public_sync_stages_antigravity_and_checks_private_inputs(self):
        prefix = "integrations/antigravity/"
        assets = {prefix + name for name in ("plugin.json", "README.md", "check.py",
                                              "rules/AGENTS.md", "skills/chronoark-play/SKILL.md")}
        setup = "tools/antigravity_setup.py"
        manifest = "integrations/dsh/tools.json"
        self.assertIn(manifest, sync_public.EXTRA)
        for name in assets | {setup, manifest}:
            with self.subTest(name=name):
                self.assertIsNone(sync_public.PRIVATE.search((ROOT / name).read_bytes()))

        future = prefix + "skills/chronoark-play/reference.txt"
        with tempfile.TemporaryDirectory() as directory:
            dev = Path(directory).resolve() / "dev"
            public = dev.with_name("public")
            public.mkdir()
            released = set()
            inputs = sync_public.EXTRA | assets | {setup, future}
            for name in inputs:
                path = dev / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(b"public fixture\n")

            with patch.object(sync_public, "ROOT", dev), patch.object(sync_public, "git", return_value=""), \
                    patch.object(sync_public, "version", return_value="1.4.1"), \
                    patch.object(sync_public, "tracked", side_effect=lambda root: inputs if root == dev else released), \
                    patch("builtins.print"):
                self.assertTrue(sync_public.compare(public, stage=True))
                report_path, = (dev / "dist/public-sync").glob("*/report.json")
                report = json.loads(report_path.read_text(encoding="utf-8"))
                for name in assets | {setup, future, manifest}:
                    self.assertIn(name, report["changes"])
                    self.assertEqual((Path(report["candidate"]) / name).read_bytes(), b"public fixture\n")

                for name, data in (("old.DLL", b"binary"), ("old.md", b"/".join((b"X:", b"Users", b"fixture")))):
                    released.add(name)
                    (public / name).write_bytes(data)
                    for stage in (False, True):
                        with self.assertRaisesRegex(ValueError, name):
                            sync_public.compare(public, stage=stage)
                    released.remove(name)

                for root in (dev, public):
                    extra = root / prefix / "notes.txt"
                    extra.parent.mkdir(parents=True, exist_ok=True)
                    extra.touch()
                    with self.assertRaisesRegex(ValueError, "Review untracked inputs.*notes.txt"):
                        sync_public.compare(public, stage=True)
                    extra.unlink()

                for private_data in (b"/".join((b"X:", b"Users", b"fixture")), b"sk-" + b"x" * 32):
                    (dev / future).write_bytes(private_data)
                    with self.assertRaisesRegex(ValueError, "Private content requires review.*reference.txt"):
                        sync_public.compare(public, stage=True)

    def test_companion_archive_includes_static_manifest(self):
        with tempfile.TemporaryDirectory() as directory:
            target = Path(directory) / "companion.zip"
            package_companion.build(target)
            with ZipFile(target) as archive:
                name = "GameBridge-Companion/tools.json"
                self.assertEqual(archive.read(name), (ROOT / "integrations/dsh/tools.json").read_bytes())
                self.assertIn("GameBridge-Companion/tools/companion_pet.py", archive.namelist())

    def test_workshop_metadata(self):
        files = {MOD+"/"+name: b"fixture" for name in (*FILES, "LICENSE.GameBridge.txt")}
        manifest = MOD+"/ChronoArkMod.json"
        files[manifest] = (ROOT/"ChronoArkMod.json").read_bytes()
        files[MOD+"/cover.png"] = (ROOT/"release/cover.png").read_bytes()
        check_workshop(files)
        for dll in (k for k in files if k.endswith(".dll")):
            with self.assertRaisesRegex(ValueError, "Dev-QA"):
                check_workshop({**files, dll: b"MZ...DEV_QA_AUTO_GRANT"})
        original = json.loads(files[manifest])
        for invalid in ({"Visibility": "Public"}, {"Visibility": "private"}, {"Visibility": None},
                        {"Cover": "../cover.png"}, {"WorkShopId": "123"}, {"OnlyUploadFiles": True}):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                check_workshop({**files,manifest:json.dumps({**original,**invalid}).encode()})
        for invalid in ({**files,MOD+"/cover.png":b""}, {**files,MOD+"/Save3.sav":b"private"},
                        {k:v for k,v in files.items() if not k.endswith(".png")}):
            with self.assertRaises(ValueError):
                check_workshop(invalid)

    def test_code_only_client(self):
        with tempfile.TemporaryDirectory() as d:
            target = Path(d)/"lite.zip"
            build(target)
            with ZipFile(target) as z:
                self.assertIsNone(z.testzip())
                cmd = z.read("GameBridge-Connect/Setup.cmd").decode("utf-8")
                self.assertLess(cmd.index("chcp 65001 >nul"), cmd.index("py -3.11 --version"))
                self.assertLess(cmd.index("sys.maxsize"), cmd.index("setup_connect.py"))
                self.assertIn("winget install -e --id Python.Python.3.11 --architecture x64", cmd)
                self.assertIn("python.org", cmd)
                self.assertIn("未找到", cmd)
                for name in z.namelist():
                    self.assertIsNone(sync_public.PRIVATE.search(z.read(name)), name)
                files = {n.split("/",1)[1] for n in z.namelist()}
                self.assertTrue({"LICENSE","Setup.cmd","setup_connect.py","app/bridge_mcp.py",
                                 "app/tools/check_mcp.py","app/tools/resolve_unknown.py","app/docs/LIVE_BUG_REGISTRY.md",
                                 "requirements-connect-win311.txt"} <= files)
                plugin = "app/integrations/antigravity/"
                self.assertIn("app/tools/antigravity_setup.py", files)
                self.assertEqual({n[len(plugin):] for n in files if n.startswith(plugin)},
                                 {"plugin.json", "README.md", "check.py", "rules/AGENTS.md",
                                  "skills/chronoark-play/SKILL.md"})
                self.assertIn("app/tools/companion_pet.py", files)
                sources = {"app/integrations/dsh/"+n for n in package_companion.PET if n.endswith((".cs", ".ico"))}
                self.assertLessEqual(sources, files)
                self.assertTrue(all(n in {"LICENSE", plugin+"plugin.json"} | sources or
                                    n.endswith((".cmd",".py",".md",".txt")) for n in files))
                modules = {"app/bridge_control/" + p.name for p in (ROOT/"bridge_control").glob("*.py")}
                self.assertLessEqual(modules, files, "Runtime modules missing from Connect Lite")
                pins = z.read("GameBridge-Connect/requirements-connect-win311.txt").decode().splitlines()
                self.assertTrue(pins)
                for line in pins:
                    self.assertRegex(line, r"^[a-zA-Z0-9._-]+==[\w.]+ --hash=sha256:[0-9a-f]{64}$")


class InstallerTests(unittest.TestCase):
    def setUp(self):
        temp = self.enterContext(tempfile.TemporaryDirectory())
        self.root = Path(temp) / "小桥 & Jack's $game"
        self.root.mkdir()
        self.python = self.root / ".venv/Scripts/python.exe"
        self.enterContext(patch.object(installer, "ROOT", self.root))
        self.output = self.enterContext(patch("builtins.print"))
        self.run_process = self.enterContext(patch.object(installer.subprocess, "run"))
        self.run_process.return_value.returncode = 0

    def test_normalize_slot(self):
        for value, expected in (("", ""), ("2", "Save2"), ("Save3", "Save3"), ("1", "Save1"),
                                ("99", "Save99"), ("Save99", "Save99")):
            self.assertEqual(installer.normalize_slot(value), expected)
        for bad in ("0", "01", "100", "save1", "Save0", "Save01", "Save100", "Save2\n", "-2", "二"):
            with self.subTest(bad=bad), self.assertRaisesRegex(ValueError, "存档"):
                installer.normalize_slot(bad)

    def test_codex_powershell_and_toml(self):
        with patch.object(installer, "prepare", return_value=self.python), \
                patch("builtins.input", side_effect=AssertionError):
            installer.main(["--host", "codex", "--port", "18769", "--slot", "2"])
        entry = json.loads((self.root / "chronoark-mcp.json").read_bytes())["mcpServers"]["chronoark"]
        self.assertEqual(tomllib.loads((self.root / "codex-mcp-config.toml").read_text("utf8")),
                         {"mcp_servers": {"chronoark": entry}})
        self.assertEqual(entry["command"], str(self.python))
        self.assertEqual(entry["args"][-4:], ["--port", "18769", "--play-slot", "Save2"])
        command = self.output.call_args.args[0]
        self.assertTrue(command.startswith("codex mcp add chronoark -- '"))
        self.assertIn("小桥 & Jack''s $game", command)
        self.assertTrue(command.endswith("'--play-slot' 'Save2'"))
        self.assertEqual(len(list(self.root.iterdir())), 2)

    def test_antigravity_read_and_play(self):
        with patch.object(installer, "prepare", return_value=self.python):
            for slot in ("", "Save3"):
                installer.setup(slot, host="antigravity", port=18767)
                command = self.run_process.call_args.args[0]
                self.assertEqual(command[0], self.python)
                self.assertIn(self.root / "app/tools/antigravity_setup.py", command)
                self.assertEqual(command[command.index("--port"):],
                                 ["--port", "18767"] + (["--play-slot", slot] if slot else []))
                self.assertIn("Customizations -> MCP Servers 开关一次 chronoark-gamebridge",
                              self.output.call_args.args[0])

    def test_wizard_retries_and_dsh_skips_shortcut(self):
        with patch.object(installer, "prepare", return_value=self.python) as prepare, \
                patch.object(installer, "backup_saves", return_value=None) as backup, \
                patch("builtins.input", side_effect=["", "0", "3", "x", "2"]):
            installer.main([])
        backup.assert_called_once()
        prepare.assert_called_once_with("Save2", None, 18765, False)
        self.run_process.assert_not_called()
        self.assertIn("不要重复添加 MCP", str(self.output.call_args_list))

    def test_legacy_cli_and_skips(self):
        with patch.object(installer, "prepare", return_value=self.python) as prepare, \
                patch.object(installer, "backup_saves") as backup, \
                patch("builtins.input", side_effect=["4", ""]):
            installer.main(["--slot", "Save3", "--wheelhouse", "wheels", "--full-check"])
            prepare.assert_called_once_with("Save3", Path("wheels"), 18765, True)
            installer.main(["--skip-shortcut", "--skip-backup"])
            entry = json.loads((self.root / "chronoark-mcp.json").read_bytes())["mcpServers"]["chronoark"]
            self.assertNotIn("--play-slot", entry["args"])
            backup.assert_not_called()
            self.run_process.assert_not_called()

    def test_backup_filters_and_preserves_both_sources(self):
        home = self.root.parent / "home"
        local = home / "AppData/LocalLow/AlFine/ChronoArk"
        steam = self.root.parent / "Steam"
        paths = ("Save1.sav", "Save3.xml", "Save2BackUp/a/b.bin", "Player.log", "Unity/cache.dat")
        files = [local / name for name in paths]
        files.extend(steam / f"userdata/{user}/1188930/remote/sub/file" for user in ("11", "22"))
        with patch.object(Path, "home", return_value=home), patch.object(installer, "steam_path", return_value=steam):
            self.assertIsNone(installer.backup_saves())
            for src in files:
                src.parent.mkdir(parents=True, exist_ok=True)
                src.write_bytes(src.name.encode())
            dest = installer.backup_saves()
            self.assertEqual(dest.parent, self.root / "SaveBackup")
            expected = {Path("ChronoArk") / name for name in paths[:3]} | {p.relative_to(steam) for p in files[-2:]}
            self.assertEqual({p.relative_to(dest) for p in dest.rglob("*") if p.is_file()}, expected)
            for src in files:
                self.assertEqual(src.read_bytes(), src.name.encode())
            for path in expected:
                self.assertEqual((dest / path).read_bytes(), path.name.encode())

    def test_shortcut_paths_are_data(self):
        installer.create_shortcut("codex", 18769)
        cmd = self.run_process.call_args.args[0]
        env = self.run_process.call_args.kwargs["env"]
        self.assertIn("WScript.Shell", cmd[-1])
        self.assertNotIn(str(self.root), " ".join(cmd))
        self.assertEqual(env["GB_PYTHONW"], str(self.python.with_name("pythonw.exe")))
        self.assertEqual(env["GB_ICON"], str(self.root / "app/integrations/dsh/pet.ico"))
        self.assertEqual(env["GB_ARGS"], f'"{self.root / "app/tools/companion_pet.py"}" --auto --host codex --port 18769')

    def test_new_missing_and_current_wheels(self):
        with patch.object(installer.venv, "create") as create, patch.object(installer.sys, "platform", "win32"):
            for case in ("new", "missing", "current"):
                self.run_process.reset_mock()
                self.run_process.return_value.returncode = int(case == "missing")
                if case == "missing":
                    (self.root / ".venv").mkdir()
                    (self.root / ".venv/pyvenv.cfg").touch()
                installer.prepare("", self.root, 18765, case == "current")
                commands = [c.args[0] for c in self.run_process.call_args_list]
                self.assertEqual(sum(installer.SMOKE in c for c in commands), 1)
                self.assertEqual(sum(self.root / "app/tools/check_mcp.py" in c for c in commands),
                                 int(case == "current"))
                if case != "current":
                    install, check = commands[-3:-1]
                    for flag in ("--only-binary=:all:", "--require-hashes", "--no-index"):
                        self.assertIn(flag, install)
                    self.assertEqual(check[-1], "check")
                else:
                    self.assertFalse(any("pip" in c for c in commands))
            create.assert_called_once()
