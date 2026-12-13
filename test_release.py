"""Release boundary tests. No game, Steam access or network required."""
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from tools.package_v14 import MOD, FILES, ROOT, check_workshop
from tools.package_lite import build
from tools import sync_public


class ReleaseTests(unittest.TestCase):
    def test_public_sync_stages_antigravity_and_checks_private_inputs(self):
        prefix = "integrations/antigravity/"
        assets = {prefix + name for name in ("plugin.json", "README.md", "check.py",
                                              "rules/AGENTS.md", "skills/chronoark-play/SKILL.md")}
        setup = "tools/antigravity_setup.py"
        for name in assets | {setup}:
            with self.subTest(name=name):
                self.assertIsNone(sync_public.PRIVATE.search((ROOT / name).read_bytes()))

        future = prefix + "skills/chronoark-play/reference.txt"
        with tempfile.TemporaryDirectory() as directory:
            dev = Path(directory).resolve() / "dev"
            public = dev.with_name("public")
            public.mkdir()
            inputs = sync_public.EXTRA | assets | {setup, future}
            for name in inputs:
                path = dev / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(b"public fixture\n")

            with patch.object(sync_public, "ROOT", dev), patch.object(sync_public, "git", return_value=""), \
                    patch.object(sync_public, "version", return_value="1.4.1"), \
                    patch.object(sync_public, "tracked", side_effect=lambda root: inputs if root == dev else set()), \
                    patch("builtins.print"):
                self.assertTrue(sync_public.compare(public, stage=True))
                report_path, = (dev / "dist/public-sync").glob("*/report.json")
                report = json.loads(report_path.read_text(encoding="utf-8"))
                for name in assets | {setup, future}:
                    self.assertIn(name, report["changes"])
                    self.assertEqual((Path(report["candidate"]) / name).read_bytes(), b"public fixture\n")

                for root in (dev, public):
                    extra = root / prefix / "notes.txt"
                    extra.parent.mkdir(parents=True, exist_ok=True)
                    extra.touch()
                    with self.assertRaisesRegex(ValueError, "Review untracked inputs.*notes.txt"):
                        sync_public.compare(public, stage=True)
                    extra.unlink()

                for private_data in (b"X:" + b"/Users/fixture", b"sk-" + b"x" * 32):
                    (dev / future).write_bytes(private_data)
                    with self.assertRaisesRegex(ValueError, "Private content requires review.*reference.txt"):
                        sync_public.compare(public, stage=True)

    def test_workshop_metadata(self):
        files = {MOD+"/"+name: b"fixture" for name in (*FILES, "LICENSE.GameBridge.txt")}
        manifest = MOD+"/ChronoArkMod.json"
        files[manifest] = (ROOT/"ChronoArkMod.json").read_bytes()
        files[MOD+"/cover.png"] = (ROOT/"release/cover.png").read_bytes()
        check_workshop(files)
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
                                 "app/tools/check_mcp.py","requirements-connect-win311.txt"} <= files)
                plugin = "app/integrations/antigravity/"
                self.assertIn("app/tools/antigravity_setup.py", files)
                self.assertEqual({n[len(plugin):] for n in files if n.startswith(plugin)},
                                 {"plugin.json", "README.md", "check.py", "rules/AGENTS.md",
                                  "skills/chronoark-play/SKILL.md"})
                self.assertTrue(all(n in {"LICENSE", plugin+"plugin.json"} or
                                    n.endswith((".cmd",".py",".md",".txt")) for n in files))
                modules = {"app/bridge_control/" + p.name for p in (ROOT/"bridge_control").glob("*.py")}
                self.assertLessEqual(modules, files, "Runtime modules missing from Connect Lite")
                pins = z.read("GameBridge-Connect/requirements-connect-win311.txt").decode().splitlines()
                self.assertTrue(pins)
                for line in pins:
                    self.assertRegex(line, r"^[a-zA-Z0-9._-]+==[\w.]+ --hash=sha256:[0-9a-f]{64}$")
