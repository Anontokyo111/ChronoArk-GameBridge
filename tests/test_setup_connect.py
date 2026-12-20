"""Exercise Lite recovery with temporary files and no real installer processes."""
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from tools import setup_connect as setup


class EnvironmentTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.env = self.root / ".venv"
        self.python = self.env / "Scripts/python.exe"
        self.enterContext(patch.object(setup, "ROOT", self.root))
        self.enterContext(patch.object(setup.sys, "platform", "win32"))
        self.enterContext(patch.object(setup.sys, "version_info", (3, 11)))
        self.create = self.enterContext(patch.object(setup.venv, "create"))
        self.run = self.enterContext(patch.object(subprocess, "run"))
        self.run.return_value.returncode = 0
        self.output = self.enterContext(patch("builtins.print"))

    def incomplete(self):
        self.python.parent.mkdir(parents=True)
        (self.env / "pyvenv.cfg").write_bytes(b"original")

    def check_rebuilt(self):
        self.assertEqual(setup.prepare("", None, 19102, False), self.python)
        self.create.assert_called_once_with(self.env, with_pip=True)
        backup, = self.root.glob(".venv-incomplete-*")
        self.assertEqual((backup / "pyvenv.cfg").read_bytes(), b"original")
        self.assertIn("重建", str(self.output.call_args_list))
        self.output.assert_any_call(f"原环境已保留在 {backup}")
        calls = [c.args[0] for c in self.run.call_args_list]
        self.assertIn("install", calls[-3])
        self.assertIn("check", calls[-2])
        self.assertIn(setup.SMOKE, calls[-1])

    def test_cfg_without_interpreter_is_preserved_and_rebuilt(self):
        self.incomplete()
        self.check_rebuilt()
        self.assertEqual(self.run.call_count, 3)

    def test_missing_pip_rebuilds_even_if_dependency_pins_might_match(self):
        self.incomplete()
        self.python.touch()
        self.run.side_effect = lambda cmd, **kw: subprocess.CompletedProcess(cmd, int("--version" in cmd))
        self.check_rebuilt()
        self.assertEqual(self.run.call_args_list[0].args[0], [self.python, *setup.FLAGS, "-m", "pip", "--version"])

    def test_unlaunchable_interpreter_is_rebuilt(self):
        self.incomplete()
        self.python.touch()
        self.run.side_effect = [OSError("bad executable"), None, None, None]
        self.check_rebuilt()

    def test_failed_rebuild_keeps_old_files(self):
        self.incomplete()
        self.create.side_effect = PermissionError("busy")
        with self.assertRaisesRegex(PermissionError, "busy"):
            setup.prepare("", None, 19102, False)
        backup, = self.root.glob(".venv-incomplete-*")
        self.assertEqual((backup / "pyvenv.cfg").read_bytes(), b"original")
        self.run.assert_not_called()

    def test_concurrent_environment_is_not_cleaned_up(self):
        self.incomplete()
        rename = Path.rename

        def competing_install(path, backup):
            rename(path, backup)
            path.mkdir()
            (path / "pyvenv.cfg").write_bytes(b"another installer")

        with patch.object(Path, "rename", competing_install), self.assertRaises(FileExistsError):
            setup.prepare("", None, 19102, False)
        self.assertEqual((self.env / "pyvenv.cfg").read_bytes(), b"another installer")
        self.create.assert_not_called()

    def test_no_rebuild_or_probe_of_linked_or_unrelated_directories(self):
        self.incomplete()
        for path in (self.env, self.python.parent, self.env / "pyvenv.cfg"):
            with self.subTest(path=path), patch.object(setup, "linked", side_effect=lambda p: p == path):
                with self.assertRaisesRegex(ValueError, "链接"):
                    setup.prepare("", None, 19102, False)
        (self.env / "keep").touch()
        with self.assertRaisesRegex(ValueError, "其他文件"):
            setup.prepare("", None, 19102, False)
        self.assertTrue((self.env / "keep").exists())
        self.create.assert_not_called()
        self.run.assert_not_called()

    def test_download_failure_explains_offline_retry(self):
        self.run.side_effect = subprocess.CalledProcessError(1, "pip")
        with self.assertRaisesRegex(ValueError, r"PyPI.*网络.*离线.*Setup.cmd --wheelhouse"):
            setup.prepare("", None, 19102, False)
        self.run.assert_called_once()

    def test_offline_errors_never_fall_back_to_pypi(self):
        wheels = self.root / "离线 组件"
        with self.assertRaisesRegex(ValueError, "--wheelhouse.*离线 组件"):
            setup.prepare("", wheels, 19102, False)
        self.run.assert_not_called()
        self.create.assert_not_called()
        wheels.mkdir()
        self.run.side_effect = subprocess.CalledProcessError(1, "pip")
        with self.assertRaisesRegex(ValueError, "离线安装失败.*requirements-connect-win311.txt"):
            setup.prepare("", wheels, 19102, False)
        self.run.assert_called_once()
        cmd = self.run.call_args.args[0]
        self.assertNotIn("--index-url", cmd)
        self.assertIn("--no-index", cmd)
        self.assertIn("--require-hashes", cmd)
        self.assertEqual(cmd[cmd.index("--find-links") + 1], wheels)
