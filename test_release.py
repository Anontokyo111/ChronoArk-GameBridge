"""Release boundary tests. No game, Steam access or network required."""
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from tools.package_v14 import MOD, FILES, ROOT, check_workshop
from tools.package_lite import build
from tools import package_companion, sync_public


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
