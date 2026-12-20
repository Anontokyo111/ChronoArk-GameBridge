"""Release boundary tests. No game, Steam access or network required."""
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import tomllib
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from tools.package_v14 import MOD, FILES, ROOT, check_workshop
from tools.package_lite import build
from tools import package_companion, setup_connect as installer, sync_public

SOURCE_ONLY = {"tools/save_sandbox.py", "test_save_sandbox.py", "test_verify_python.py"}
PUBLIC_TESTS = {
    "test_batch_selector_and_e2e.py", "test_settlement_contract.py",
    "test_cross_process_seams.py", "test_docs_consistency.py", "test_installer_resilience.py",
    "test_mcp_reliability.py", "test_observation_fuzz.py", "test_pet_resilience.py",
    "test_playagent_resilience.py", "test_settlement_fuzz.py",
    "integrations/dsh/test_host_lifecycle.py", "integrations/dsh/test_pet_safety.py",
}
PUBLIC_INPUTS = SOURCE_ONLY | PUBLIC_TESTS | {
    "tools/sync_public.py", "tools/verify_python.py", "test_release.py", "docs/MCP.md",
    "release/CONNECT.md", "release/WORKSHOP.md", "integrations/dsh/COMPANION.md", "integrations/dsh/README.md",
}
INTERNAL = {"tools/export_public.py", "tools/sync_public.ps1", "tools/package_connect.py", "tools/mcp_config.py",
            "release/CONNECT_PORTABLE.md"}
SCRIPTS = {"build.ps1", "run_csharp_tests.ps1", "tools/verify.ps1"}
RELEASE_README = "release/README.md" if (ROOT / "release/README.md").exists() else "README.md"
LEAKS = (b"/".join((b"X:", b"Users", b"fixture")), b"Z:" + b"\\SteamLibrary\\game",
         b"/" + b"home/fixture", b"sk-" + b"x" * 32, b"ghp_" + b"x" * 36,
         b"github_pat_" + b"x" * 82, b"7656119" + b"0" * 10, b"BEGIN RSA " + b"PRIVATE KEY")


class ReleaseTests(unittest.TestCase):
    def assert_core_version(self, root, target):
        self.assertEqual(json.loads((root / "ChronoArkMod.json").read_bytes())["Version"], target)
        plugin = (root / "src/Host/Plugin.cs").read_text("utf8")
        protocol = (root / "src/Protocol/CommandModels.cs").read_text("utf8")
        packager = (root / "tools/package_v14.py").read_text("utf8")
        self.assertIn(f'[PluginConfig("ChronoArkGameBridge", "LocalResearch", "{target}")]', plugin)
        self.assertIn(f'internal const string ModVersion = "{target}";', protocol)
        self.assertIn(f'(meta["id"], meta["Version"]) != (MOD, "{target}")', packager)
        self.assertIn(f'("GameBridge-{target}-" + commit[:8] + ".zip")', packager)

    def assert_public_inputs(self, names):
        self.assertLessEqual(PUBLIC_INPUTS, names)
        self.assertFalse(INTERNAL & names)
        self.assertFalse(any(name.lower().startswith("docs/audit/") for name in names))

    def assert_public_mcp(self, root):
        data = (root / "docs/MCP.md").read_bytes()
        self.assertIn(b"bridge_reconcile", data)
        self.assertNotRegex(data, rb"(?i)dist[/\\](?:noon|dsh)[/\\]|docs[/\\]audit[/\\]|audit\.json")
        self.assertIsNone(sync_public.PRIVATE.search(data))

    def assert_local_links(self, root):
        for doc in root.rglob("*.md"):
            for link in re.findall(r"\]\(([^)#]+)", doc.read_text("utf8")):
                if "://" not in link:
                    self.assertTrue((doc.parent / link).is_file(), (doc, link))

    def assert_public_registry(self, root):
        data = (root / sync_public.REGISTRY).read_bytes()
        source = (ROOT / sync_public.REGISTRY).read_bytes()
        ids = re.findall(rb"(?m)^\| LB-\d+", source)
        self.assertTrue(ids)
        self.assertEqual(re.findall(rb"(?m)^\| LB-\d+", data), ids)
        self.assertNotRegex(data, rb"(?i)\]\(|incidents/|[a-z]:[\\/]|[a-f0-9]{8}(?:-?[a-f0-9]{4}){3}-?[a-f0-9]{12}")
        self.assertIsNone(sync_public.PRIVATE.search(data))
        self.assertFalse((root / "docs/incidents").exists())

    def assert_public_scripts(self, root):
        for name in SCRIPTS:
            data = (root / name).read_bytes()
            self.assertIn(b"$GameDirectory = $env:CHRONOARK_GAME_DIRECTORY", data)
            self.assertIn(rb"Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\Chrono Ark'", data)
            self.assertNotRegex(data, rb"(?i)DevQaSlot|DEV_QA_AUTO_GRANT|QaBinding|SteamLibrary")
            self.assertIsNone(sync_public.PRIVATE.search(data))
            self.assertEqual(sync_public.public_data(name, data), data)
        build = (root / "build.ps1").read_text("utf8")
        self.assertIn("[switch]$Deploy\n)", build)
        self.assertEqual(build.count("& $csc @arguments @sources"), 1)
        self.assertIn("if ($LASTEXITCODE -ne 0)", build)

    def test_workflow_installs_mcp_before_headless_verification(self):
        path = ROOT / ".github/workflows/verify.yml"
        if path.is_file():
            workflow = path.read_text("utf8")
            verify = workflow.index("run: ./tools/verify.ps1 -PythonOnly -Python python")
            self.assertIn("run: python -m pip install -r requirements-mcp.txt", workflow[:verify])
            self.assertIn("GB_HEADLESS: '1'", workflow[:verify].rsplit("- name:", 1)[1])
        self.assertRegex((ROOT / "requirements-mcp.txt").read_text(), r"(?m)^mcp==\d+\.\d+\.\d+$")

    def test_public_registry_rejects_sensitive_status(self):
        for text in ("0" * 32, "12345678-abcd-1234-abcd-123456789012", "D:" + r"\private", "[link](missing.md)"):
            with self.assertRaises(ValueError):
                sync_public.public_registry(f"| LB-001 | module | issue | {text} |".encode())

    def test_mcp_documentation(self):
        for name in {RELEASE_README, "README.md", "docs/MCP.md", "integrations/antigravity/README.md"}:
            doc = (ROOT / name).read_text("utf8")
            for term in ("5 个工具", "9 个工具", "bridge_pet_reply", "--play-slot"):
                self.assertIn(term, doc, name)
            if name in (RELEASE_README, "README.md"):
                for build_id in ("24139319", "27371340"):
                    self.assertIn(build_id, doc)

    # Only the development tree ships the exporter. The extracted suite runs independently.
    if (ROOT / "tools/export_public.py").is_file():
        def test_export_rejects_invalid_versions(self):
            from tools import export_public
            for version in ("", "v1.4.2", "1.4.2-beta.5", "1.4.2/other", "1.4.2\n"):
                with self.subTest(version=version), self.assertRaises(ValueError):
                    export_public.export(version=version)

        def test_portable_plugin_links_and_readme(self):
            from test_docs_consistency import assert_guide
            from tools import package_connect

            guide = "release/CONNECT_PORTABLE.md"
            assert_guide(self, guide)
            with tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                package_connect.stage_plugin_and_guides(root)
                doc = (root / "README.md").read_text("utf8")
                self.assertEqual(doc, (ROOT / guide).read_text("utf8"))
                for term in ("内置 Python", "Setup.cmd", "MCP 配置", "不会自动写入客户端",
                             "DSH NEXT", "Google Antigravity", "OpenAI Codex", "Connect Lite"):
                    self.assertIn(term, doc)
                example, = re.findall(r"```json\n(.*?)\n```", doc, re.DOTALL)
                args = json.loads(example)["args"]
                self.assertEqual(args[-4:], ["--play-slot", "Save3", "--port", "18766"])
                self.assertTrue(args[-5].endswith("bridge_mcp.py"))
                self.assertTrue((root / "app/integrations/antigravity/README.md").is_file())
                self.assert_public_mcp(root / "app")
                self.assert_local_links(root)

        def test_portable_setup_retries_and_uses_lite_slots(self):
            from tools import mcp_config, package_connect

            self.assertIs(mcp_config.normalize_slot, installer.normalize_slot)
            self.assertEqual(mcp_config.config("3"), mcp_config.config("Save3"))
            with tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                package_connect.stage_setup(root)
                self.assertIn(b"app\\mcp_config.py", (root / "Setup.cmd").read_bytes())
                script = root / "app/mcp_config.py"
                for answers, expected in (("0\nSave03\n100\n3\n", ["--play-slot", "Save3"]), ("\n", [])):
                    run = subprocess.run([sys.executable, "-B", "-X", "utf8", script], cwd=root,
                                         input=answers, capture_output=True, encoding="utf8", timeout=15)
                    self.assertEqual(run.returncode, 0, run.stderr)
                    prompts, body = run.stdout.split("{", 1)
                    self.assertEqual(prompts.count("请重新输入"), answers.count("\n") - 1)
                    args = json.loads("{" + body)["mcpServers"]["chronoark"]["args"]
                    self.assertEqual(args[3:], [str(script.with_name("bridge_mcp.py").resolve()), *expected])

        def test_exported_sources_run_release_suite(self):
            from tools import export_public

            # Exercise the current tracked edits before commit without exporting the private tree.
            names = subprocess.check_output(["git", "ls-files", "-z"], cwd=ROOT)
            names += b"docs/audit/private.md\0test_private.py\0tools/private.py\0"

            def source(*args):
                if args == ("rev-parse", "HEAD"):
                    return b"12345678"
                if args == ("ls-tree", "-rz", "--name-only", "12345678"):
                    return names
                self.assertEqual(args[0], "show")
                return (ROOT / args[1].split(":", 1)[1]).read_bytes()

            with tempfile.TemporaryDirectory() as tmp, patch.object(export_public, "ROOT", Path(tmp)), \
                    patch.object(export_public, "git", side_effect=source), patch("builtins.print"):
                export_public.export(version="1.4.2")
                root = Path(tmp) / "extracted"
                with ZipFile(Path(tmp) / "dist/GameBridge-source-12345678.zip") as archive:
                    self.assertIsNone(archive.testzip())
                    published = set(archive.namelist())
                    self.assert_public_inputs(published)
                    self.assertLessEqual({"README.md", "release/cover.png", "ChronoArkMod.json",
                                          "integrations/antigravity/README.md", "tools/package_v14.py",
                                          "tests/fixtures/draw_parity.json", "tests/fixtures/camp2_stale_state.json"},
                                         published)
                    self.assertFalse({"test_private.py", "tools/private.py"} & published)
                    archive.extractall(root)
                self.assert_core_version(root, "1.4.2")
                for fixture in ("tests/fixtures/draw_parity.json", "tests/fixtures/camp2_stale_state.json"):
                    self.assertEqual((root / fixture).read_bytes(), (ROOT / fixture).read_bytes())
                    self.assertIn(b'"modVersion": "1.4.0"', (root / fixture).read_bytes())
                self.assert_public_scripts(root)
                self.assert_public_registry(root)
                self.assert_public_mcp(root)
                self.assert_local_links(root)
                run = subprocess.run([sys.executable, "-I", "-B", "-X", "utf8", "-c",
                                      "import sys, unittest; sys.path.insert(0, '.'); unittest.main(module=None)",
                                      "-v", "test_docs_consistency", "test_release"],
                                     cwd=root, capture_output=True, encoding="utf8", timeout=90)
                self.assertEqual(run.returncode, 0, run.stderr)
                self.assertRegex(run.stderr, r"test_player_guides .* \.\.\. ok")
                self.assertNotIn("skipped", run.stderr)
                export_public.export(Path(tmp) / "custom", version="9.8.7")
                with ZipFile(Path(tmp) / "custom/GameBridge-source-12345678.zip") as archive:
                    for name in (sync_public.MANIFEST, *sync_public.VERSIONS):
                        archive.extract(name, root)
                self.assert_core_version(root, "9.8.7")
                for leak in LEAKS:
                    responses = [b"12345678", (ROOT / sync_public.MANIFEST).read_bytes(), b"test_release.py\0", leak]
                    with patch.object(export_public, "git", side_effect=responses):
                        with self.assertRaisesRegex(ValueError, "Review source before publication: test_release.py"):
                            export_public.export()

    def test_public_sync_stages_antigravity_and_checks_private_inputs(self):
        from test_docs_consistency import assert_public_homepage

        prefix = "integrations/antigravity/"
        assets = {prefix + name for name in ("plugin.json", "README.md", "check.py",
                                              "rules/AGENTS.md", "skills/chronoark-play/SKILL.md")}
        setup = "tools/antigravity_setup.py"
        manifest = "integrations/dsh/tools.json"
        self.assertIn(manifest, sync_public.EXTRA)
        self.assertLessEqual({name for name in PUBLIC_TESTS if "/" not in name}, sync_public.ROOT_TESTS)
        self.assert_public_inputs(sync_public.EXTRA)
        self.assertLessEqual({"playagent_recovery.py", "test_playagent_recovery.py"}, sync_public.EXTRA)
        for name in assets | {setup, manifest}:
            with self.subTest(name=name):
                self.assertIsNone(sync_public.PRIVATE.search((ROOT / name).read_bytes()))

        future = prefix + "skills/chronoark-play/reference.txt"
        with tempfile.TemporaryDirectory() as directory:
            dev = Path(directory).resolve() / "dev"
            public = dev.with_name("public")
            public.mkdir()
            released = {"LICENSE", "README.md", "docs/screenshots/NOTICE.md", "docs/screenshots/pilot.png"}
            (public / "LICENSE").touch()
            (public / "docs/screenshots").mkdir(parents=True)
            (public / "docs/screenshots/NOTICE.md").write_bytes(b"https://example.org/users/123")
            (public / "docs/screenshots/pilot.png").write_bytes(b"public screenshot")
            tags = "https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/tag/"
            preserved = ('![小桥](docs/screenshots/pilot.png)\r\n<img align="right" src="docs/screenshots/pilot.png">\r\n'
                         '[历史素材](https://example.org/releases/download/companion-v0.2.0/model.zip)')
            old_page = "\r\n".join((
                "# Public Beta", "让 Agent 读取《超时空方舟》旧版", "",
                f"[Core & Connect Lite 1.4.2-beta.4]({tags}v1.4.2-beta.4) · [Companion 桌宠 0.2.6]({tags}companion-v0.2.6)",
                "| **DSH NEXT** | 答完一键「交还并继续」 |", "## 1.4.2-beta.4 / Companion 0.2.6 更新亮点",
                preserved, "- **DSH NEXT 桌宠**　旧版", "- **中途提问**　旧版", "**想问就点提问。** 旧版",
                "- 默认仅开放观察与被动查看。", "py -3.11 tools/package_companion.py dist/GameBridge-Companion-0.2.1.zip",
            )).encode()
            (public / "README.md").write_bytes(old_page)
            inputs = sync_public.EXTRA | assets | SCRIPTS | {setup, future}
            real = SCRIPTS | SOURCE_ONLY | PUBLIC_TESTS | {sync_public.REGISTRY, "tools/sync_public.py", "docs/MCP.md",
                                            "integrations/antigravity/README.md"}
            for name in inputs:
                path = dev / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes((ROOT / name).read_bytes() if name in real else b"public fixture\n")
            guide = (ROOT / RELEASE_README).read_bytes().replace(b"](../", b"](")
            (dev / "release/README.md").write_bytes(guide)
            (dev / "README.md").write_bytes(b"private research")

            with patch.object(sync_public, "ROOT", dev), patch.object(sync_public, "git", return_value=""), \
                    patch.object(sync_public, "version", return_value=sync_public.CORE_VERSION), \
                    patch.object(sync_public, "tracked", side_effect=lambda root: inputs if root == dev else released), \
                    patch("builtins.print"):
                self.assertTrue(sync_public.compare(public, stage=True))
                report_path, = (dev / "dist/public-sync").glob("*/report.json")
                report = json.loads(report_path.read_text(encoding="utf-8"))
                candidate = Path(report["candidate"])
                self.assertIn("README.md", report["changes"])
                page = (candidate / "README.md").read_bytes()
                assert_public_homepage(self, page.decode(), sync_public.CORE_VERSION)
                self.assertIn(preserved.encode(), page)
                self.assertEqual((candidate / "docs/screenshots/pilot.png").read_bytes(), b"public screenshot")
                self.assertNotRegex(page, rb"private research|1\.4\.2-beta\.4|0\.2\.6|0\.2\.1")
                self.assertEqual((public / "README.md").read_bytes(), old_page)
                self.assertEqual(sync_public.public_readme(page, guide, sync_public.CORE_VERSION), page)
                for changed in (page + page, page.replace(b"Core & Connect Lite", b"custom link")):
                    with self.assertRaisesRegex(ValueError, "README.md anchor"):
                        sync_public.public_readme(changed, guide, sync_public.CORE_VERSION)
                self.assert_public_inputs(set(report["changes"]))
                self.assert_public_scripts(candidate)
                self.assert_public_registry(candidate)
                self.assert_public_mcp(candidate)
                self.assert_local_links(candidate)
                for name in (real - SCRIPTS - {sync_public.REGISTRY}):
                    self.assertEqual((candidate / name).read_bytes(), sync_public.public_data(name, (ROOT / name).read_bytes()))
                for name in (assets | {setup, future, manifest}) - real:
                    self.assertIn(name, report["changes"])
                    self.assertEqual((Path(report["candidate"]) / name).read_bytes(), b"public fixture\n")

                for name in INTERNAL | {"docs/audit/private.md"}:
                    released.add(name)
                    with self.assertRaisesRegex(ValueError, "Private file in public checkout"):
                        sync_public.compare(public, stage=True)
                    released.remove(name)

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

                for private_data in LEAKS:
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
                archive.extractall(directory)
            companion = Path(directory) / "GameBridge-Companion"
            probe = """
import pathlib, sys
sys.path.insert(0, str(pathlib.Path.cwd()))
import companion_feedback as feedback
assert pathlib.Path(feedback.__file__).resolve().parent == pathlib.Path.cwd()
assert feedback.tool_help("HUMAN_CONTROL") == "human"
assert feedback.MESSAGES["human"][0] in feedback.explain("HUMAN_CONTROL")
assert not any(name.startswith("bridge_control") for name in sys.modules)
"""
            run = subprocess.run([sys.executable, "-I", "-S", "-B", "-X", "utf8", "-c", probe],
                                 cwd=companion, capture_output=True, encoding="utf8", timeout=30)
            self.assertEqual(run.returncode, 0, run.stderr)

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

    def test_extracted_lite_imports_without_checkout(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            self.assertFalse(root.is_relative_to(ROOT))
            target = root / "lite.zip"
            build(target)
            with ZipFile(target) as archive:
                archive.extractall(root)
            app = root / "GameBridge-Connect/app"
            self.assert_public_registry(app)
            self.assert_public_mcp(app)
            self.assert_local_links(app.parent)
            probe = """
import importlib, pathlib, sys
app = pathlib.Path.cwd()
checkout = pathlib.Path(sys.argv[1])
sys.path[:] = [str(app)] + [p for p in sys.path if not pathlib.Path(p).resolve().is_relative_to(checkout)]
for name in ("bridge_mcp", "playagent_runner", "playagent_eval", "playagent_policy", "playagent_recovery"):
    module = importlib.import_module(name)
    assert pathlib.Path(module.__file__).resolve().parent == app, module.__file__
"""
            result = subprocess.run([sys.executable, "-I", "-B", "-X", "utf8", "-c", probe, str(ROOT)],
                                    cwd=app, capture_output=True, encoding="utf8", timeout=60)
            self.assertEqual(result.returncode, 0, result.stderr)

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
                self.assertFalse({Path(n).name for n in SOURCE_ONLY} & {Path(n).name for n in files})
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

    def test_existing_shortcut_notice_precedes_save(self):
        for slot, binding in (("3", "Save3"), ("", "清除")):
            installer.create_shortcut("codex", 19103, slot)
            call = self.run_process.call_args
            script = call.args[0][-1]
            self.assertLess(script.index("Test-Path -LiteralPath $path"), script.index("Write-Host $env:GB_UPDATE_NOTICE"))
            self.assertLess(script.index("Write-Host $env:GB_UPDATE_NOTICE"), script.index("$link.Save()"))
            for text in ("将更新", "宿主 codex", "端口 19103", "存档绑定", binding):
                self.assertIn(text, call.kwargs["env"]["GB_UPDATE_NOTICE"])

    def test_new_missing_and_current_wheels(self):
        with patch.object(installer.venv, "create") as create, patch.object(installer.sys, "platform", "win32"):
            for case in ("new", "missing", "current"):
                self.run_process.reset_mock()
                self.run_process.side_effect = lambda cmd, **kw: subprocess.CompletedProcess(
                    cmd, int(case == "missing" and installer.CHECK_PINS in cmd))
                if case == "missing":
                    self.python.parent.mkdir(parents=True)
                    self.python.touch()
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
                    self.assertEqual([c[-1] for c in commands if "pip" in c], ["--version"])
            create.assert_called_once()
