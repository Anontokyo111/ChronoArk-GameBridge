"""Offline contract tests. All I/O uses synthetic files in a temporary directory."""
from contextlib import redirect_stderr, redirect_stdout
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from tools import save_sandbox as tool


def hashes(root):
    return {
        file.relative_to(root).as_posix():
            None if file.is_dir() else hashlib.sha256(file.read_bytes()).hexdigest()
        for file in root.rglob("*")
    }


def link_directory(link, target):
    if os.name == "nt":
        import _winapi
        _winapi.CreateJunction(str(target), str(link))
    else:
        link.symlink_to(target, target_is_directory=True)


class SaveSandboxTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.base = Path(tmp.name)
        self.save = self.base / "模拟 存档"
        self.backups = self.base / "外部备份"
        self.save.mkdir()
        self.src = self.save / "Save1.sav"
        self.dst = self.save / "Save3.sav"
        self.src.write_bytes(b"<NewSaveData>synthetic</NewSaveData>")
        (self.save / "Save2.sav").write_bytes(b"second")
        (self.save / "Save0.sav").write_bytes(b"\xff\x01run")
        (self.save / "SaveSlot.sav").write_bytes(b"<SaveSlotNum>0</SaveSlotNum>")
        (self.save / "Save1BackUp").mkdir()
        (self.save / "Save1BackUp/Save1BackUp2026-01-01-01.sav").write_bytes(b"history")
        (self.save / "空目录").mkdir()
        self.running = self.enterContext(patch.object(tool, "game_running", return_value=False))

    def cli(self, *args, success=True, save=None):
        out = io.StringIO()
        with redirect_stdout(out), redirect_stderr(out):
            result = tool.main(["--save-dir", str(save or self.save), *map(str, args)])
        self.assertEqual(result, 0 if success else 1, out.getvalue())
        return out.getvalue()

    def clone(self, *flags, src="Save1", dst="Save3", success=True):
        return self.cli("clone", "--from", src, "--to", dst,
                        "--backup-dir", self.backups, *flags, success=success)

    def snapshot(self):
        msg = self.cli("snapshot", "--backup-dir", self.backups)
        manifest, = self.backups.glob("*/manifest.json")
        self.assertIn(str(manifest), msg)
        return manifest

    def rollback(self, manifest, success=True):
        return self.cli("rollback", "--manifest", manifest, success=success)

    def test_inspect_is_read_only(self):
        before = hashes(self.base)
        msg = self.cli("inspect")
        self.assertIn("Save1.sav", msg)
        self.assertIn(before["模拟 存档/Save1.sav"], msg)
        self.assertIn(f"{self.src.stat().st_size} 字节", msg)
        self.assertIn("共享", msg)
        self.assertEqual(before, hashes(self.base))
        self.running.assert_not_called()

    def test_snapshot_clone_and_exact_rollback(self):
        original = hashes(self.save)
        manifest = self.snapshot()
        doc = json.loads(manifest.read_text(encoding="utf-8"))
        self.assertEqual(original, hashes(manifest.parent / "data"))
        self.assertEqual(original, {key: info and info["sha256"]
                                    for key, info in doc["entries"].items()})
        msg = self.clone()
        self.assertIn("Save0.sav", msg)
        self.assertEqual(len(list(self.backups.glob("*/manifest.json"))), 2)
        self.assertEqual(hashes(self.save), {**original, "Save3.sav": original["Save1.sav"]})
        self.src.unlink()
        (self.save / "空目录").rmdir()
        (self.save / "new").mkdir()
        (self.save / "new/extra").write_bytes(b"new")
        (self.save / "Save0.sav").write_bytes(b"deleted")
        (self.save / "SaveSlot.sav").write_bytes(b"changed")
        self.rollback(manifest)
        self.assertEqual(original, hashes(self.save))
        self.assertEqual(original, hashes(manifest.parent / "data"))

    def test_force_requires_fresh_snapshot_and_preserves_target_history(self):
        self.snapshot()
        self.dst.write_bytes(b"valuable")
        (self.save / "Save3BackUp").mkdir()
        (self.save / "Save3BackUp/prior.sav").write_bytes(b"prior")
        before = hashes(self.save)
        self.assertIn("--force-overwrite-target", self.clone(success=False))
        self.assertEqual(before, hashes(self.save))
        old = set(self.backups.iterdir())
        self.clone("--force-overwrite-target")
        fresh, = set(self.backups.iterdir()) - old
        self.assertEqual(before, hashes(fresh / "data"))
        self.assertEqual({**before, "Save3.sav": before["Save1.sav"]}, hashes(self.save))
        self.rollback(fresh / "manifest.json")
        self.assertEqual(before, hashes(self.save))

    def test_target_history_alone_requires_force(self):
        (self.save / "Save3BackUp").mkdir()
        (self.save / "Save3BackUp/old.sav").write_bytes(b"old")
        self.clone(success=False)
        self.assertFalse(self.dst.exists())

    def test_empty_target_and_post_command_save_dir(self):
        self.dst.touch()
        with redirect_stdout(io.StringIO()):
            rc = tool.main(["clone", "--save-dir", str(self.save), "--from", "Save1", "--to", "Save3"])
        self.assertEqual(rc, 0)
        self.assertEqual(self.src.read_bytes(), self.dst.read_bytes())
        self.assertEqual(len(list(self.base.glob("*-snapshots/*/manifest.json"))), 1)

    def test_invalid_and_same_slots_even_with_force(self):
        before = hashes(self.base)
        for bad in ("Save0", "Save4", "Save100", "Save01", "save1", "Save1.sav", "../Save2", "SaveSlot"):
            with self.subTest(name=bad):
                self.clone("--force-overwrite-target", src=bad, success=False)
                self.clone("--force-overwrite-target", dst=bad, success=False)
        self.clone("--force-overwrite-target", dst="Save1", success=False)
        self.assertEqual(before, hashes(self.base))

    def test_absent_and_empty_source(self):
        self.src.unlink()
        self.clone(success=False)
        self.src.touch()
        self.clone(success=False)
        self.assertFalse(self.backups.exists())
        self.assertFalse(self.dst.exists())

    def test_running_and_process_failure_fail_closed(self):
        manifest = self.snapshot()
        self.src.write_bytes(b"latest")
        before = hashes(self.base)
        for outcome in (True, OSError("no process list"), subprocess.TimeoutExpired("ps", 1)):
            with self.subTest(outcome=outcome):
                self.running.side_effect = [outcome] * 3
                self.cli("snapshot", "--backup-dir", self.backups, success=False)
                self.clone(success=False)
                self.rollback(manifest, success=False)
                self.assertEqual(before, hashes(self.base))

    def test_game_starts_during_staging(self):
        manifest = self.snapshot()
        self.dst.write_bytes(b"latest")
        before = hashes(self.save)
        self.running.side_effect = [False, True]
        self.cli("snapshot", "--backup-dir", self.backups, success=False)
        self.assertEqual([manifest.parent], list(self.backups.iterdir()))
        self.running.side_effect = [False, False, True, False, True]
        self.clone("--force-overwrite-target", success=False)
        self.rollback(manifest, success=False)
        self.assertEqual(before, hashes(self.save))

    def test_corrupted_backup_refused_before_directory_switch(self):
        manifest = self.snapshot()
        data = manifest.parent / "data"
        self.dst.write_bytes(b"latest")
        before = hashes(self.save)
        with patch.object(Path, "rename", side_effect=AssertionError("unexpected switch")):
            (data / "extra").touch()
            self.rollback(manifest, success=False)
            (data / "extra").unlink()
            (data / "Save2.sav").write_bytes(b"SECOND")
            self.rollback(manifest, success=False)
            (data / "Save2.sav").unlink()
            self.rollback(manifest, success=False)
        self.assertEqual(before, hashes(self.save))

    def test_manifest_corruption_and_hostile_keys(self):
        manifest = self.snapshot()
        self.dst.write_bytes(b"latest")
        before = hashes(self.save)
        doc = json.loads(manifest.read_text(encoding="utf-8"))
        manifest.write_bytes(b"{}")
        self.rollback(manifest, success=False)
        doc["entries"]["../escape"] = doc["entries"].pop("Save1.sav")
        manifest.write_text(json.dumps(doc), encoding="utf-8")
        (manifest.parent / "manifest.sha256").write_text(
            hashlib.sha256(manifest.read_bytes()).hexdigest(), encoding="ascii")
        self.rollback(manifest, success=False)
        self.assertFalse((self.base / "escape").exists())
        self.assertEqual(before, hashes(self.save))

    def test_wrong_destination(self):
        manifest = self.snapshot()
        other = self.base / "other"
        other.mkdir()
        self.cli("rollback", "--manifest", manifest, save=other, success=False)
        self.assertEqual(hashes(other), {})

    def test_snapshot_data_cannot_be_used_as_live_destination(self):
        manifest = self.snapshot()
        before = hashes(self.base)
        self.cli("clone", "--from", "Save1", "--to", "Save3",
                 save=manifest.parent / "data", success=False)
        self.assertEqual(before, hashes(self.base))

    def test_nested_paths(self):
        before = hashes(self.save)
        for folder in (self.save, self.save / "deep/new", self.base):
            self.cli("snapshot", "--backup-dir", folder, success=False)
            self.cli("clone", "--from", "Save1", "--to", "Save3",
                     "--backup-dir", folder, success=False)
        manifest = self.snapshot()
        self.cli("snapshot", "--backup-dir", manifest.parent / "data/inside", success=False)
        self.assertEqual(before, hashes(self.save))
        nested = self.save / "manifest.json"
        nested.write_bytes(manifest.read_bytes())
        self.assertIn("嵌套", self.rollback(nested, success=False))
        self.assertEqual(nested.read_bytes(), manifest.read_bytes())

    def test_snapshot_failure_prevents_forced_overwrite(self):
        self.dst.write_bytes(b"valuable")
        before = hashes(self.save)
        with patch.object(tool, "read_snapshot", side_effect=tool.SandboxError("校验失败")):
            self.clone("--force-overwrite-target", success=False)
        self.assertEqual(before, hashes(self.save))
        self.assertEqual(list(self.backups.iterdir()), [])

    def test_existing_snapshot_root_descendants_and_collection_are_protected(self):
        manifest = self.snapshot()
        before = hashes(self.base)
        for path in (manifest.parent, manifest.parent / "new/sub", manifest.parent / "data"):
            with self.subTest(path=path):
                self.cli("snapshot", "--backup-dir", path, success=False)
        for path in (manifest.parent, self.backups):
            with self.subTest(save=path):
                self.cli("snapshot", "--backup-dir", self.base / "other", save=path, success=False)
        self.assertEqual(before, hashes(self.base))

    def test_invalid_manifest_even_with_matching_checksum(self):
        manifest = self.snapshot()
        checksum = manifest.with_suffix(".sha256")
        original = manifest.read_bytes()
        doc = json.loads(original)
        record = doc["entries"]["Save1.sav"]
        self.src.write_bytes(b"latest")
        before = hashes(self.save)
        checksum.unlink()
        self.rollback(manifest, success=False)
        checksum.write_bytes(b"")
        self.rollback(manifest, success=False)
        bad = [b"{", b"\xff", b"null", original.replace(b'"version": 1', b'"version": true'),
               b'{"version": 0,' + original[1:]]
        for replacement in ({"size": record["size"]}, {**record, "sha256": "0" * 64},
                            {**record, "size": float(record["size"])}):
            doc["entries"]["Save1.sav"] = replacement
            bad.append(json.dumps(doc).encode())
        with patch.object(Path, "rename", side_effect=AssertionError("unexpected switch")):
            for i, content in enumerate(bad):
                with self.subTest(case=i):
                    manifest.write_bytes(content)
                    checksum.write_text(hashlib.sha256(content).hexdigest(), encoding="ascii")
                    self.rollback(manifest, success=False)
        self.assertEqual(before, hashes(self.save))

    def test_readonly_chinese_files_round_trip_and_cleanup(self):
        path = self.save / "空目录/中文 只读.sav"
        path.write_bytes(b"history")
        path.chmod(stat.S_IREAD)
        manifest = self.snapshot()
        self.dst.write_bytes(b"new")
        self.rollback(manifest)
        self.assertFalse(path.stat().st_mode & stat.S_IWRITE)
        self.assertEqual(path.read_bytes(), b"history")
        self.assertEqual(hashes(self.save), hashes(manifest.parent / "data"))
        self.assertFalse(list(self.base.glob(".save-rollback-*")))

    def test_partial_copy_errors_keep_live_tree_and_prior_snapshot(self):
        manifest = self.snapshot()
        self.dst.write_bytes(b"unpublished")
        before = hashes(self.base)
        copy = shutil.copyfileobj
        for op in ("snapshot", "clone", "rollback"):
            with self.subTest(op=op):
                calls = 0

                def fail_second(src, dst, *args, **kwargs):
                    nonlocal calls
                    calls += 1
                    if calls == 2:
                        dst.write(src.read(1))
                        raise OSError("disk full")
                    return copy(src, dst, *args, **kwargs)

                with patch.object(shutil, "copyfileobj", fail_second):
                    if op == "snapshot":
                        msg = self.cli(op, "--backup-dir", self.backups, success=False)
                    elif op == "clone":
                        msg = self.clone("--force-overwrite-target", success=False)
                    else:
                        msg = self.rollback(manifest, success=False)
                self.assertEqual(calls, 2)
                self.assertIn("disk full", msg)
                self.assertNotIn("回滚完成", msg)
                self.assertNotIn("完整快照已校验", msg)
                self.assertEqual(before, hashes(self.base))

    def test_failed_automatic_restore_retains_original_and_reports_location(self):
        manifest = self.snapshot()
        self.dst.write_bytes(b"latest")
        before = hashes(self.save)
        rename = Path.rename

        def fail_both(path, target):
            if path.name in ("stage", "original"):
                raise PermissionError("locked")
            return rename(path, target)

        with patch.object(Path, "rename", fail_both):
            msg = self.rollback(manifest, success=False)
        work, = self.base.glob(".save-rollback-*")
        self.assertIn(str(work), msg)
        self.assertIn("自动恢复失败", msg)
        self.assertEqual(before, hashes(work / "original"))
        self.assertNotIn("回滚完成", msg)

    def test_failed_rename_restores_original(self):
        manifest = self.snapshot()
        self.dst.write_bytes(b"valuable")
        before = hashes(self.base)
        rename = Path.rename

        def fail_stage(path, target):
            if path.name == "stage":
                raise OSError("rename failed")
            return rename(path, target)

        with patch.object(Path, "rename", fail_stage):
            self.rollback(manifest, success=False)
        self.assertEqual(before, hashes(self.base))

    def test_locked_live_directory_does_not_leave_staged_data(self):
        manifest = self.snapshot()
        self.dst.write_bytes(b"valuable")
        before = hashes(self.base)
        with patch.object(Path, "rename", side_effect=PermissionError("locked")):
            self.rollback(manifest, success=False)
        self.assertEqual(before, hashes(self.base))

    def test_error_reported_after_either_rename_restores_latest_live_tree(self):
        manifest = self.snapshot()
        self.dst.write_bytes(b"latest")
        before = hashes(self.base)
        rename = Path.rename
        for source in (self.save.name, "stage"):
            def late_error(path, target):
                result = rename(path, target)
                if path.name == source:
                    raise OSError("late rename error")
                return result

            with self.subTest(source=source), patch.object(Path, "rename", late_error):
                msg = self.rollback(manifest, success=False)
                self.assertIn("late rename error", msg)
                self.assertEqual(before, hashes(self.base))

    def test_new_live_directory_during_switch_is_not_overwritten(self):
        manifest = self.snapshot()
        self.dst.write_bytes(b"latest")
        before = hashes(self.save)
        rename = Path.rename

        def insert_directory(path, target):
            result = rename(path, target)
            if path == self.save:
                self.save.mkdir()
                self.src.write_bytes(b"another writer")
            return result

        with patch.object(Path, "rename", insert_directory):
            msg = self.rollback(manifest, success=False)
        work, = self.base.glob(".save-rollback-*")
        self.assertIn(str(work), msg)
        self.assertEqual(before, hashes(work / "original"))
        self.assertEqual(self.src.read_bytes(), b"another writer")

    def test_replaced_installation_is_never_removed_as_failed_stage(self):
        manifest = self.snapshot()
        self.dst.write_bytes(b"latest")
        before = hashes(self.save)
        rename = Path.rename

        def replace_installation(path, target):
            result = rename(path, target)
            if path.name == "stage":
                rename(self.save, self.base / "moved")
                self.save.mkdir()
                self.src.write_bytes(b"unrelated")
            return result

        with patch.object(Path, "rename", replace_installation):
            msg = self.rollback(manifest, success=False)
        work, = self.base.glob(".save-rollback-*")
        self.assertIn(str(work), msg)
        self.assertEqual(before, hashes(work / "original"))
        self.assertEqual(self.src.read_bytes(), b"unrelated")
        self.assertEqual(hashes(self.base / "moved"), hashes(manifest.parent / "data"))

    def test_no_abbreviated_force_flag(self):
        self.dst.write_bytes(b"valuable")
        before = hashes(self.base)
        with self.assertRaises(SystemExit) as error:
            self.clone("--force")
        self.assertEqual(error.exception.code, 2)
        self.assertEqual(before, hashes(self.base))

    def test_failed_post_verification_restores_original(self):
        manifest = self.snapshot()
        self.dst.write_bytes(b"valuable")
        before = hashes(self.base)
        verify = tool.verify

        def corrupt_installed(root, entries):
            if root == self.save and not self.dst.exists():
                self.src.write_bytes(b"wrong")
            verify(root, entries)

        with patch.object(tool, "verify", corrupt_installed):
            self.assertIn("校验失败", self.rollback(manifest, success=False))
        self.assertEqual(before, hashes(self.base))

    def test_directory_link_in_live_backup_and_ancestor(self):
        manifest = self.snapshot()
        link = self.save / "link"
        link_directory(link, self.save / "空目录")
        self.assertIn("重解析点", self.clone(success=False))
        self.cli("inspect", success=False)
        self.rollback(manifest, success=False)
        if link.is_symlink():
            link.unlink()
        else:
            link.rmdir()
        alias = self.base / "alias"
        link_directory(alias, self.backups)
        self.cli("snapshot", "--backup-dir", alias / "nested", success=False)
        self.rollback(alias / manifest.parent.name / manifest.name, success=False)
        backed = manifest.parent / "data/空目录"
        backed.rmdir()
        link_directory(backed, self.save / "空目录")
        self.assertIn("重解析点", self.rollback(manifest, success=False))
        self.assertFalse(self.dst.exists())

    def test_reject_linked_roots_and_junction_inside_output(self):
        alias = self.base / "alias"
        link_directory(alias, self.save)
        before = hashes(self.save)
        self.cli("snapshot", "--backup-dir", self.backups, save=alias, success=False)
        self.cli("snapshot", "--backup-dir", alias, success=False)
        self.backups.mkdir()
        link_directory(self.backups / "link", self.save)
        self.cli("snapshot", "--backup-dir", self.backups, success=False)
        self.assertEqual([p.name for p in self.backups.iterdir()], ["link"])
        self.assertEqual(before, hashes(self.save))

    def test_manifest_checksum_data_and_save_link_metadata(self):
        manifest = self.snapshot()
        self.src.write_bytes(b"latest")
        before = hashes(self.base)
        lstat = Path.lstat
        for suspect in (manifest, manifest.with_suffix(".sha256"), manifest.parent,
                        manifest.parent / "data", manifest.parent / "data/Save1.sav",
                        self.save, self.src):
            for mode, attrs in ((stat.S_IFLNK, 0), (stat.S_IFREG, stat.FILE_ATTRIBUTE_REPARSE_POINT)):
                def altered(path):
                    if path == suspect:
                        return type("Info", (), {"st_mode": mode, "st_file_attributes": attrs})()
                    return lstat(path)

                with self.subTest(path=suspect, mode=mode), patch.object(Path, "lstat", altered):
                    self.assertIn("重解析点", self.rollback(manifest, success=False))
        self.assertEqual(before, hashes(self.base))

    def test_file_links_to_external_files(self):
        manifest = self.snapshot()
        self.src.write_bytes(b"newer")
        outside = self.base / "outside"
        outside.mkdir()
        for path in (manifest, manifest.with_suffix(".sha256"),
                     manifest.parent / "data/Save1.sav", self.src):
            target = outside / path.name
            content = path.read_bytes()
            path.rename(target)
            try:
                try:
                    path.symlink_to(target)
                except OSError as exc:
                    if getattr(exc, "winerror", None) != 1314:
                        raise
                    # No symlink privilege: exercise a real hardlink as well as lstat mocks.
                    os.link(target, path)
                self.rollback(manifest, success=False)
                self.assertEqual(target.read_bytes(), content)
                self.assertEqual(self.src.read_bytes(), b"newer")
            finally:
                path.unlink(missing_ok=True)
                target.rename(path)

    def test_cleanup_never_traverses_injected_junction(self):
        outside = self.base / "outside"
        outside.mkdir()
        sentinel = outside / "valuable"
        sentinel.write_bytes(b"untouched")
        sentinel.chmod(stat.S_IREAD)
        before = hashes(self.save)

        def inject(source, dest, expected):
            link_directory(dest / "malicious", outside)
            raise OSError("copy failed")

        with patch.object(tool, "copy_tree", inject):
            msg = self.cli("snapshot", "--backup-dir", self.backups, success=False)
        self.assertIn("copy failed", msg)
        self.assertIn("重解析点", msg)
        self.assertFalse(sentinel.stat().st_mode & stat.S_IWRITE)
        self.assertEqual(sentinel.read_bytes(), b"untouched")
        self.assertEqual(before, hashes(self.save))

    def test_unpublished_snapshot_after_cleanup_error_is_unusable(self):
        self.running.side_effect = [False, True]
        with patch.object(tool, "remove_tree", side_effect=PermissionError("locked")):
            msg = self.cli("snapshot", "--backup-dir", self.backups, success=False)
        self.assertIn("locked", msg)
        self.assertFalse(list(self.backups.glob("snapshot-*")))
        pending, = self.backups.iterdir()
        self.assertIn(str(pending), msg)
        self.running.side_effect = None
        self.src.write_bytes(b"latest")
        self.assertIn("未发布", self.rollback(pending / "manifest.json", success=False))
        self.assertEqual(self.src.read_bytes(), b"latest")

    def test_publication_collision_never_changes_previous_snapshot(self):
        manifest = self.snapshot()
        self.dst.write_bytes(b"latest")
        before = hashes(self.base)
        suffix = manifest.parent.name.removeprefix("snapshot-")

        def collision(prefix, dir):
            stage = dir / (prefix + suffix)
            stage.mkdir()
            return str(stage)

        with patch.object(tempfile, "mkdtemp", collision):
            msg = self.cli("snapshot", "--backup-dir", self.backups, success=False)
        self.assertIn("拒绝覆盖", msg)
        self.assertEqual(before, hashes(self.base))

    def test_reparse_and_symlink_metadata(self):
        lstat = Path.lstat
        for mode, attrs in ((stat.S_IFLNK, 0), (stat.S_IFREG, stat.FILE_ATTRIBUTE_REPARSE_POINT)):
            def altered(path):
                if path == self.src:
                    return type("Info", (), {"st_mode": mode, "st_file_attributes": attrs})()
                return lstat(path)

            with patch.object(Path, "lstat", altered):
                self.assertIn("重解析点", self.clone(success=False))
        self.assertFalse(self.dst.exists())

    def test_hardlink_refused(self):
        os.link(self.src, self.dst)
        self.clone("--force-overwrite-target", success=False)
        self.assertFalse(self.backups.exists())


if __name__ == "__main__":
    unittest.main()
