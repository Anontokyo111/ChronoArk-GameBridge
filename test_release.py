"""Release boundary tests. No game, Steam access or network required."""
import json
from pathlib import Path
import tempfile
import unittest
from zipfile import ZipFile

from tools.package_v14 import MOD, FILES, ROOT, check_workshop
from tools.package_lite import build


class ReleaseTests(unittest.TestCase):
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
                self.assertTrue(all(n=="LICENSE" or n.endswith((".cmd",".py",".md",".txt")) for n in files))
                pins = z.read("GameBridge-Connect/requirements-connect-win311.txt").decode().splitlines()
                self.assertTrue(pins)
                for line in pins:
                    self.assertRegex(line, r"^[a-zA-Z0-9._-]+==[\w.]+ --hash=sha256:[0-9a-f]{64}$")
