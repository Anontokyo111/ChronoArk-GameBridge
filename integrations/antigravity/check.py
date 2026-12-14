"""Offline plugin contracts and the installer's stdio-only smoke check."""
import asyncio
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from threading import Thread
import unittest
import uuid

from mcp import ClientSession
from mcp.client.stdio import StdioServerParameters, stdio_client

ROOT = Path(__file__).resolve().parents[2]
SETUP = ROOT / "tools/antigravity_setup.py"
NAME = "chronoark-gamebridge"
READ = {"bridge_pet_reply", "bridge_health", "bridge_observe", "bridge_inspect", "bridge_result"}
PLAY = READ | {"bridge_act", "bridge_act_batch", "bridge_choices", "bridge_reconcile"}


async def handshake(path, exercise=None, env=None):
    entry = json.loads(path.read_bytes())["mcpServers"][NAME]
    expected = PLAY if "--play-slot" in entry["args"] else READ
    params = StdioServerParameters(**entry, env=env)
    async with stdio_client(params) as streams, ClientSession(*streams) as client:
        await client.initialize()
        names = sorted(tool.name for tool in (await client.list_tools()).tools)
        if names != sorted(expected):
            raise ValueError(f"Unexpected MCP tools: {names}")
        if exercise:
            await exercise(client)
        return names


class MockBridge(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *args):
        pass

    def reply(self, body, status=200):
        data = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        if self.path == "/health":
            self.server.peer = self.client_address
            self.reply(self.server.health)
        elif self.path == "/world-snapshot":
            n = len(self.server.posts)
            actions = [dict(enabled=True, commandType="camp_open", payload={})]
            if n:
                actions = [dict(enabled=True, commandType="overworld_move_tile", payload=dict(x=x, y=4))
                           for x in ([1, 2] if n % 2 else [2, 1])]
            self.reply(dict(sessionId=self.server.health["sessionId"], sceneMode="overworld" if n else "camp",
                            stateHash=f"H{n}", sequence=1+n, activeSaveSlot=dict(index=1, slotName="Save2"),
                            availableWorldActions=actions))
        else:
            self.reply({}, 404)

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        self.server.posts.append(self.path)
        if (self.path != "/action" or self.client_address != self.server.peer
                or self.headers.get("X-GameBridge-Control") != self.server.token):
            return self.reply({}, 403)
        self.server.bound.append((body["expectedSequence"], body["payload"]))
        if body["commandId"] == "revoke-1":
            self.server.health.update(writeSlot=None, grantId=None)
        self.reply(dict(ok=True, protocolVersion=1, commandId=body["commandId"],
                        commandType=body["commandType"], status="SUCCEEDED"))


class PluginTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="gamebridge plugin ")
        self.addCleanup(tmp.cleanup)
        self.home = Path(tmp.name)
        self.config = self.home / ".gemini/config"
        self.target = self.config / "plugins" / NAME
        self.entry = self.target / "mcp_config.json"
        self.env = dict(os.environ, HOME=tmp.name, USERPROFILE=tmp.name, LOCALAPPDATA=tmp.name)

    def cli(self, *args, reject=False):
        result = subprocess.run([sys.executable, "-B", "-X", "utf8", SETUP, "--json",
                                 "--target-dir", self.target, *args], cwd=self.home, env=self.env,
                                capture_output=True, encoding="utf-8", timeout=100)
        self.assertEqual(result.returncode, int(reject), result.stdout + result.stderr)
        return json.loads(result.stdout)

    def verify(self, port, slot=None):
        plugin = json.loads((self.target / "plugin.json").read_bytes())
        self.assertEqual(set(plugin), {"name", "displayName", "description", "version", "suggestedPrompts"})
        self.assertEqual(plugin["name"], NAME)
        self.assertEqual(plugin["displayName"], "Chrono Ark GameBridge")
        self.assertEqual(len(plugin["suggestedPrompts"]), 3)
        self.assertTrue(all(isinstance(p, str) and p.strip() for p in plugin["suggestedPrompts"]))
        skill = (self.target / "skills/chronoark-play/SKILL.md").read_text("utf8")
        self.assertRegex(skill, r"^---\nname: chronoark-play\ndescription: [^:\n]+\n---\n")
        rules = (self.target / "rules/AGENTS.md").read_text("utf8")
        self.assertFalse(rules.lstrip().startswith("---"))
        self.assertLessEqual(len(rules.splitlines()), 15)
        for word in (*PLAY, "requiresPlayerGrant", "OUTCOME_UNKNOWN", "HUMAN_CONTROL"):
            self.assertIn(word, skill)
        self.assertIn("chronoark-play", rules)
        args = ["-B", "-X", "utf8", str(ROOT / "bridge_mcp.py"), "--port", str(port)]
        if slot:
            args.extend(["--play-slot", slot])
        entry = json.loads(self.entry.read_bytes())
        python = entry["mcpServers"][NAME]["command"]
        self.assertTrue(Path(python).is_absolute())
        self.assertEqual(entry, {"mcpServers": {NAME: dict(command=python, args=args)}})

    def exercise(self, play):
        with ThreadingHTTPServer(("127.0.0.1", 18766 if play else 0), MockBridge) as server:
            port = server.server_port
            slot = "Save2" if play else None
            session = uuid.uuid4().hex
            server.posts, server.bound = [], []
            server.health = dict(ok=True, sessionId=session, protocolVersion=1, schemaVersion=1,
                                 humanControl=False, inBattle=False, requiresPlayerGrant=True, httpPort=port,
                                 writeSlot=slot, grantId=uuid.uuid4().hex)
            flags = ["--port", str(port)]
            if play:
                flags.extend(["--play-slot", slot])
                server.token = uuid.uuid4().hex
                key = self.home / "ChronoArkGameBridge/control-18766.key"
                key.parent.mkdir()
                key.write_text(json.dumps(dict(server.health, token=server.token)), encoding="ascii")
            result = self.cli(*flags)
            self.assertEqual(result["tools"], sorted(PLAY if play else READ))
            self.verify(port, slot)
            self.assertFalse((self.config / "config.json").exists())

            async def exercise(client):
                async def call(name, **args):
                    response = await client.call_tool(name, args)
                    self.assertFalse(response.is_error, response.content)
                    return json.loads(response.content[0].text)

                health = await call("bridge_health")
                self.assertEqual(health["sessionId"], session)
                self.assertEqual(health["mcpPlaySlot"], slot)
                view = await call("bridge_observe", session_id=session, scene="world")
                self.assertEqual(view["view"]["world"]["sceneMode"], "camp")
                if play:
                    args = dict(session_id=session, revision=view["revision"], command_type="camp_open")
                    options = await call("bridge_choices", **args)
                    self.assertEqual(options["payloads"], [{}])
                    receipt = await call("bridge_act", **args, command_id="test", payload=options["payloads"][0])
                    self.assertEqual(receipt["result"]["status"], "SUCCEEDED")
                    batch = await call("bridge_act_batch", session_id=session, mode="steps",
                                       command_id_prefix="fallback", revision=receipt["nextObservation"]["revision"],
                                       steps=[dict(command_type="overworld_move_tile", match=dict(x=x, y=4))
                                              for x in (1, 2)])
                    self.assertEqual(batch["completedSteps"], 2, batch)
                    self.assertEqual(batch["stoppedReason"], "COMPLETED")
                    self.assertEqual([r["result"]["commandId"] for r in batch["receipts"]],
                                     ["fallback-1", "fallback-2"])
                    self.assertEqual(server.bound, [(1, {}), (2, {"x": 1, "y": 4}), (3, {"x": 2, "y": 4})])
                    revoked = await call("bridge_act_batch", session_id=session, mode="steps",
                                         command_id_prefix="revoke", revision=batch["nextObservation"]["revision"],
                                         steps=[dict(command_type="overworld_move_tile", match=dict(x=1))] * 2)
                    self.assertEqual(revoked["stoppedReason"], "PLAYER_GRANT_REQUIRED")
                    self.assertEqual(revoked["completedSteps"], 1)
                    self.assertNotIn("nextObservation", revoked)

            Thread(target=server.serve_forever, daemon=True).start()
            try:
                asyncio.run(asyncio.wait_for(handshake(self.entry, exercise, {"LOCALAPPDATA": str(self.home)}), 30))
            finally:
                server.shutdown()
            self.assertEqual(server.posts, ["/action"] * 4 if play else [])

    def test_read_only(self):
        self.exercise(False)

    def test_authorized_fallback(self):
        self.exercise(True)

    def test_rejections(self):
        for slot in ("Save0", "../Save1", "Save2;calc", ""):
            self.assertIn("SaveN", self.cli("--play-slot", slot, reject=True)["error"])
        for port in ("0", "70000", "invalid"):
            self.assertIn("port", self.cli("--port", port, reject=True)["error"])
        empty = self.home / "empty"
        runtime = Path(sys.executable).parent
        if (runtime / "python311._pth").exists():
            # Embedded Connect has no venv launchers. Expose only its standard library.
            empty.mkdir()
            exe = empty / "python.exe"
            for file in [Path(sys.executable), *runtime.glob("*.dll")]:
                shutil.copyfile(file, empty / file.name)
            (empty / "python311._pth").write_text(str(runtime / "python311.zip") + "\n", encoding="utf8")
        else:
            subprocess.run([sys.executable, "-B", "-m", "venv", "--without-pip", empty], check=True)
            exe = empty / ("Scripts/python.exe" if os.name == "nt" else "bin/python")
        subprocess.run([exe, "-B", "-c", "import sys"], check=True)
        self.assertIn("import mcp", self.cli("--python", exe, "--skip-smoke", reject=True)["error"])
        self.assertFalse(self.config.exists())

    def test_foreign_directory(self):
        self.target.mkdir(parents=True)
        manifest = self.target / "plugin.json"
        manifest.write_text(json.dumps(dict(name=NAME)))
        self.cli("--uninstall", reject=True)
        self.cli("--skip-smoke", reject=True)
        self.assertTrue(manifest.exists())

    def test_backup_cleanup_failure_after_commit(self):
        import io
        import runpy
        from unittest.mock import patch

        self.cli("--skip-smoke")
        original = self.entry.read_bytes()
        remove = shutil.rmtree

        def locked_backup(path, *args, **kwargs):
            if Path(path).suffix == ".previous":
                raise PermissionError("backup locked")
            return remove(path, *args, **kwargs)

        argv = [str(SETUP), "--target-dir", str(self.target), "--json", "--skip-smoke",
                "--play-slot", "Save3", "--port", "18766"]
        with patch.object(shutil, "rmtree", locked_backup), patch.object(sys, "argv", argv), \
                patch.object(sys, "stdout", io.StringIO()) as output, self.assertRaises(SystemExit) as exit_info:
            runpy.run_path(str(SETUP), run_name="__main__")
        self.assertEqual(exit_info.exception.code, 0)
        result = json.loads(output.getvalue())
        self.assertEqual(result["status"], "installed")
        self.assertIn("backup locked", result["warning"])
        backup = Path(result["backup_dir"])
        self.assertEqual(backup.parent, self.target.parent)
        self.assertEqual((backup / "mcp_config.json").read_bytes(), original)
        self.verify(18766, "Save3")

    def test_switch_with_locked_plugin_directory(self):
        import io
        import runpy
        from unittest.mock import patch

        self.assertEqual(self.cli()["tools"], sorted(READ))
        config = self.config / "config.json"
        config.write_bytes(b"host-owned")
        stamp = config.stat().st_mtime_ns
        installed = set(self.target.rglob("*"))
        stale = self.target / "old/nested/obsolete.txt"
        stale.parent.mkdir(parents=True)
        stale.touch()
        rename = Path.rename

        def locked_rename(path, dest):
            if path == self.target and dest.parent == self.target.parent and dest.suffix == ".previous":
                exc = PermissionError(13, "locked")
                exc.winerror = 32
                raise exc
            return rename(path, dest)

        argv = [str(SETUP), "--target-dir", str(self.target), "--json",
                "--play-slot", "Save3", "--port", "18767"]
        with patch.object(Path, "rename", locked_rename), patch.object(sys, "argv", argv), \
                patch.object(os, "replace", wraps=os.replace) as replace, \
                patch.object(sys, "stdout", io.StringIO()) as output, self.assertRaises(SystemExit) as exit_info:
            runpy.run_path(str(SETUP), run_name="__main__")
        self.assertEqual(exit_info.exception.code, 0, output.getvalue())
        result = json.loads(output.getvalue())
        self.assertEqual(result["status"], "installed")
        self.assertEqual(result["tools"], sorted(PLAY))
        self.assertNotIn("warning", result)
        self.verify(18767, "Save3")
        self.assertEqual(set(self.target.rglob("*")), installed)
        self.assertEqual(config.read_bytes(), b"host-owned")
        self.assertEqual(config.stat().st_mtime_ns, stamp)

        destinations = []
        for call in replace.call_args_list:
            tmp, dest = call.args
            self.assertEqual(tmp.parent, dest.parent)
            destinations.append(dest)
        self.assertCountEqual(destinations, [path for path in installed if path.is_file()])
        self.assertEqual(destinations[-1], self.entry)
        names = asyncio.run(asyncio.wait_for(handshake(self.entry), 30))
        self.assertEqual(names, sorted(PLAY))

    def test_switch_and_uninstall(self):
        self.target.parent.mkdir(parents=True)
        sibling = self.target.parent / "untouched.txt"
        sibling.write_text("other")
        config = self.config / "config.json"
        config.write_bytes(b"host-owned")
        stamp = config.stat().st_mtime_ns
        self.assertEqual(self.cli()["tools"], sorted(READ))
        self.verify(18765)
        files = set(self.target.rglob("*"))
        (self.target / "obsolete").touch()
        bad = self.home / "bad"
        bad.mkdir()
        (bad / "bridge_mcp.py").write_text("raise SystemExit(1)")
        self.cli("--bridge-dir", bad, reject=True)
        self.verify(18765)
        self.assertEqual(self.cli("--play-slot", "Save3", "--port", "18766")["tools"], sorted(PLAY))
        self.verify(18766, "Save3")
        self.assertEqual(files, set(self.target.rglob("*")))
        self.assertEqual(self.cli("--skip-smoke", "--python", sys.executable)["tools"], None)
        self.verify(18765)
        self.cli("--uninstall")
        self.assertFalse(self.target.exists())
        self.assertEqual(sibling.read_text(), "other")
        self.assertEqual(config.read_bytes(), b"host-owned")
        self.assertEqual(config.stat().st_mtime_ns, stamp)
        self.assertFalse((self.target.parent / "config.json").exists())


if __name__ == "__main__":
    if sys.argv[1:2] == ["--smoke"]:
        print(json.dumps(asyncio.run(asyncio.wait_for(handshake(Path(sys.argv[2])), 40))))
    else:
        unittest.main()
