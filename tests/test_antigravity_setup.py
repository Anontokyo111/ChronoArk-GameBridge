"""Managed plugin updates only, with a temporary target and a fake interpreter."""
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

from tools import antigravity_setup as setup


class PluginBackupTests(unittest.TestCase):
    def setUp(self):
        root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.target = root / "plugins" / setup.NAME
        self.config = self.target / "mcp_config.json"
        self.enterContext(patch.object(setup, "interpreter", return_value=str(root / "python.exe")))
        self.enterContext(patch.object(setup.subprocess, "run", side_effect=AssertionError("unexpected process")))
        self.assertNotIn("config_backup", self.install())

    def install(self, *options, as_json=True, status=0):
        argv = ["setup", "--target-dir", str(self.target), "--port", "19102", "--skip-smoke", *options]
        if as_json:
            argv.append("--json")
        with patch.object(sys, "argv", argv), patch.object(sys, "stdout", io.StringIO()) as output:
            self.assertEqual(setup.main(), status, output.getvalue())
        return json.loads(output.getvalue()) if as_json else output.getvalue()

    def test_both_names_backed_up_without_unrelated_settings_before_publish(self):
        previous = {"chronoark": {"command": "旧命令"}, setup.NAME: {"env": {"setting": "custom"}}}
        other = {"command": "unrelated"}
        data = {"extra": 2, "mcpServers": {**previous, "other": other}}
        self.config.write_text(json.dumps(data), encoding="utf-8-sig")
        rename = Path.rename

        def check_backup(path, dest):
            if path == self.target:
                backup, = self.target.parent.glob("*.bak")
                self.assertEqual(json.loads(backup.read_bytes()), {"mcpServers": previous})
            return rename(path, dest)

        with patch.object(Path, "rename", check_backup):
            result = self.install("--play-slot", "Save3")
        backup = Path(result["config_backup"])
        self.assertEqual(backup.parent, self.target.parent)
        updated = json.loads(self.config.read_bytes())
        self.assertEqual(updated["extra"], 2)
        self.assertEqual(updated["mcpServers"]["other"], other)
        self.assertNotIn("chronoark", updated["mcpServers"])
        self.assertEqual(updated["mcpServers"][setup.NAME]["args"][-2:], ["--play-slot", "Save3"])
        self.assertNotIn("config_backup", self.install())
        self.assertEqual(list(self.target.parent.glob("*.bak")), [backup])
        self.assertEqual(json.loads(backup.read_bytes()), {"mcpServers": previous})

    def test_locked_directory_preserves_manual_port_edit_and_prints_path(self):
        data = json.loads(self.config.read_bytes())
        data["mcpServers"][setup.NAME]["args"][-1] = "19103"
        self.config.write_text(json.dumps(data), encoding="utf8")
        with patch.object(Path, "rename", side_effect=PermissionError("busy")):
            message = self.install(as_json=False)
        backup, = self.target.parent.glob("*.bak")
        self.assertIn("备份", message)
        self.assertIn(str(backup), message)
        self.assertEqual(json.loads(backup.read_bytes()), data)
        self.assertIn(b"19102", self.config.read_bytes())
        self.install("--uninstall")
        self.assertTrue(backup.is_file())

    def test_legacy_plugin_without_digest_keeps_custom_entry(self):
        (self.target / setup.ENTRY_HASH).unlink()
        original = {"mcpServers": {setup.NAME: {"command": "custom"}}}
        self.config.write_text(json.dumps(original), encoding="utf8")
        backup = Path(self.install()["config_backup"])
        self.assertEqual(json.loads(backup.read_bytes()), original)

    def test_backup_failure_stops_update(self):
        original = b'{"mcpServers":{"chronoark":{"command":"custom"}}}'
        self.config.write_bytes(original)
        with patch.object(tempfile, "NamedTemporaryFile", side_effect=PermissionError("denied")):
            self.assertIn("denied", self.install(status=1)["error"])
        self.assertEqual(self.config.read_bytes(), original)
