"""Companion contracts against an isolated operator journal and offline WPF."""
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from bridge_control.journal import ActionJournal, RESOLUTIONS
from bridge_control.requests import PendingUnknownCommand
from tools import companion_pet as runner, package_companion

pet = runner.pet


class CompanionTests(unittest.TestCase):
    def test_read_only_chat_tracks_health_slot_without_another_observation(self):
        try:
            import bridge_mcp
        except ModuleNotFoundError as exc:
            if exc.name == "mcp":
                self.skipTest("Optional MCP SDK")
            raise

        tools = {}
        health = dict(ok=True, sessionId="s", schemaVersion=1, protocolVersion=1, humanControl=True,
                      writeSlot=None, activeSaveSlot="Save3")
        snapshot = dict(sessionId="s", sequence=1, stateHash="H", sceneMode="camp",
                        activeSaveSlot=dict(index=2, slotName="Save3"))
        with tempfile.TemporaryDirectory() as temp, patch.dict(os.environ, LOCALAPPDATA=temp), \
                patch.object(bridge_mcp, "MCPServer") as server, \
                patch.object(bridge_mcp.GameBridgeClient, "health", return_value=health), \
                patch.object(bridge_mcp.GameBridgeClient, "world_snapshot", return_value=snapshot) as world:
            server.return_value.tool.return_value = lambda fn: tools.setdefault(fn.__name__, fn)
            bridge_mcp.create_server(18765)
            probe, reply = tools["bridge_health"], tools["bridge_pet_reply"]
            three = runner.PetChat("s", "Save3")
            old = three.ask("three")
            tools["bridge_observe"]("s", "world")
            world.assert_called_once()
            world.reset_mock()
            self.assertEqual(probe()["pendingPetMessages"], [dict(id=old, text="three")])
            health["activeSaveSlot"] = "Save2"
            two = runner.PetChat("s", "Save2")
            new = two.ask("two")
            self.assertEqual(probe()["pendingPetMessages"], [dict(id=new, text="two")])
            self.assertEqual(reply("s", "answer", new)["replyTo"], new)
            self.assertEqual(two.replies(0)[0]["replyTo"], new)
            with self.assertRaises(bridge_mcp.ToolError):
                reply("s", "stale", old)
            two.ask("still pending")
            for active in (None, "Save0", "Save03", "Save2\n", snapshot["activeSaveSlot"]):
                health["activeSaveSlot"] = active
                self.assertNotIn("pendingPetMessages", probe())
                with self.assertRaisesRegex(bridge_mcp.ToolError, "No active chat slot"):
                    reply("s", "no slot")
            world.assert_not_called()
            self.assertEqual(three.pending(), [dict(id=old, text="three")])

            # A save switch need not change the session or the old grant.
            for write in ("Save3", None):
                health.pop("activeSaveSlot", None)
                health["writeSlot"] = write
                snapshot["activeSaveSlot"] = dict(index=2, slotName="Save3")
                tools["bridge_observe"]("s", "world")
                self.assertEqual(probe()["pendingPetMessages"], three.pending())
                snapshot["activeSaveSlot"] = dict(index=1, slotName="Save2")
                data = probe()
                if write:
                    self.assertNotIn("pendingPetMessages", data)
                    with self.assertRaises(bridge_mcp.ToolError):
                        reply("s", "wrong grant")
                else:
                    self.assertEqual(data["pendingPetMessages"], two.pending())
                with self.assertRaises(bridge_mcp.ToolError):
                    reply("s", "stale", old)
                self.assertEqual(three.pending(), [dict(id=old, text="three")])
                for bad in (dict(snapshot, sessionId="other"), dict(snapshot, ok=False), dict(snapshot, activeSaveSlot=None),
                            dict(snapshot, activeSaveSlot=dict(index=True, slotName="Save2"))):
                    world.return_value = bad
                    self.assertNotIn("pendingPetMessages", probe())
                    with self.assertRaises(bridge_mcp.ToolError):
                        reply("s", "unverified")
                world.return_value = snapshot

    def test_health_skips_unknown_slot_and_never_waits_for_chat_writer(self):
        from concurrent.futures import ThreadPoolExecutor
        from threading import Event
        import time
        try:
            import bridge_mcp
        except ModuleNotFoundError as exc:
            if exc.name == "mcp":
                self.skipTest("Optional MCP SDK")
            raise

        tools = {}
        health = dict(ok=True, sessionId="s", schemaVersion=1, protocolVersion=1, humanControl=True)
        with tempfile.TemporaryDirectory() as temp, patch.dict(os.environ, LOCALAPPDATA=temp), \
                patch.object(bridge_mcp, "MCPServer") as server, \
                patch.object(bridge_mcp.GameBridgeClient, "health", return_value=health), \
                patch.object(bridge_mcp.GameBridgeClient, "world_snapshot", side_effect=TimeoutError) as world:
            server.return_value.tool.return_value = lambda fn: tools.setdefault(fn.__name__, fn)
            bridge_mcp.create_server(18765)
            probe = tools["bridge_health"]
            chat = runner.PetChat("s", "Save3")
            mid = chat.ask("question")
            self.assertNotIn("pendingPetMessages", probe())
            world.assert_called_once()
            health["writeSlot"] = "Save3"
            self.assertNotIn("pendingPetMessages", probe())
            entered, release = Event(), Event()

            def stalled_snapshot():
                entered.set()
                release.wait(3)
                raise TimeoutError

            world.side_effect = stalled_snapshot
            with ThreadPoolExecutor(2) as pool:
                legacy = pool.submit(probe)
                try:
                    self.assertTrue(entered.wait(1))
                    health["activeSaveSlot"] = "Save3"
                    self.assertEqual(pool.submit(probe).result(timeout=.5)["pendingPetMessages"], chat.pending())
                finally:
                    release.set()
                self.assertNotIn("pendingPetMessages", legacy.result(timeout=1))
            world.reset_mock()
            self.assertEqual(probe()["pendingPetMessages"][0]["id"], mid)
            with chat.connect() as db:
                db.execute("BEGIN EXCLUSIVE")
                start = time.monotonic()
                data = probe()
                self.assertLess(time.monotonic() - start, .15)
                self.assertTrue(data["ok"])
                self.assertNotIn("pendingPetMessages", data)
                db.rollback()

                # A competing writer can read the schema but cannot BEGIN IMMEDIATE.
                db.execute("BEGIN IMMEDIATE")
                entered = Event()
                reply = runner.PetChat.reply

                def writing(*args):
                    entered.set()
                    return reply(*args)

                with patch.object(runner.PetChat, "reply", writing), ThreadPoolExecutor(2) as pool:
                    writer = pool.submit(tools["bridge_pet_reply"], "s", "answer", mid)
                    try:
                        self.assertTrue(entered.wait(1))
                        self.assertTrue(pool.submit(probe).result(timeout=.5)["ok"])
                        self.assertFalse(writer.done())
                    finally:
                        db.rollback()
                    self.assertEqual(writer.result(timeout=1)["replyTo"], mid)
            self.assertNotIn("pendingPetMessages", probe())
            world.assert_not_called()

    def test_legacy_connect_reservation_keeps_polling_until_idle(self):
        class LegacyJournal(ActionJournal):
            def step_failure(self):
                cid = next(iter(self.pending()))
                return dict(unknown=True, commandId=cid, errorCode="OUTCOME_UNKNOWN")

        with tempfile.TemporaryDirectory() as temp, patch.dict(os.environ, LOCALAPPDATA=temp):
            j = LegacyJournal("s", "Save3")
            self.assertTrue(j.reserve(PendingUnknownCommand("old", None, 1, "OUTCOME_UNKNOWN",
                                                          session_id="s", grant_slot="Save3")))
            idle = dict(ok=True, sessionId="s", writeSlot="Save3", actionInFlight=False, humanControl=False)
            busy = dict(idle, actionInFlight=True)
            self.assertEqual(pet.step_card(j, busy), {"source": "STEP"})
            self.assertFalse(pet.step_card(j, idle)["canResolve"])  # No original fingerprint.
            with patch("bridge_control.journal.ActionJournal", LegacyJournal), patch.object(
                    pet, "request", side_effect=[busy, idle, busy, idle]), patch.object(pet.time, "sleep"):
                stream = pet.agent("s", "Save3", lambda: True)
                self.assertEqual(next(stream)["source"], "PILOT")
                self.assertEqual(next(stream), {"source": "STEP"})
                self.assertIsNone(next(stream))
                card = next(stream)
                self.assertEqual(card["commandId"], "old")
                self.assertTrue(card["unknown"] and card["autoShow"])
                self.assertFalse(card["canResolve"])
                card = next(stream)
                self.assertFalse(card["canResolve"])
                self.assertIn("原操作记录", card["resolutionHint"])
                with patch.object(LegacyJournal, "step_failure", side_effect=TypeError("internal")) as broken:
                    self.assertIsNone(next(stream))
                    self.assertFalse(next(stream)["canResolve"])
                    broken.assert_called_once_with(busy)
                self.assertIsNone(next(stream))
                self.assertEqual(next(stream), card)
            with patch.object(LegacyJournal, "step_failure", lambda self: dict(card, errorMessage="")):
                self.assertFalse(pet.step_card(j, busy)["canResolve"])

    def test_chat_outage_preserves_standalone_takeover_and_unknown(self):
        from contextlib import closing
        from bridge_control import pet_chat
        for fault in ("corrupt", "exclusive", "displayed"):
            with self.subTest(fault=fault), tempfile.TemporaryDirectory() as temp, patch.dict(
                    os.environ, LOCALAPPDATA=temp):
                session = "a"*32
                args = SimpleNamespace(host="codex", model="gpt", slot="Save3", port=18765,
                                       asset_dir=None, cues=None)
                j = ActionJournal(session, args.slot)
                self.assertTrue(j.reserve(PendingUnknownCommand("lost", None, 1, "OUTCOME_UNKNOWN",
                                                              session_id=session, grant_slot=args.slot)))
                j.report_failure("lost", {}, dict(errorCode="OUTCOME_UNKNOWN"))
                h = dict(ok=True, sessionId=session, writeSlot=args.slot, activeSaveSlot=args.slot,
                         actionInFlight=False, humanControl=False)
                db_path = pet_chat.path()
                if fault == "corrupt":
                    db_path.write_bytes(b"damaged chat file")
                else:
                    pet_chat.PetChat(session, args.slot).ask("preserve")
                original = db_path.read_bytes()
                with closing(sqlite3.connect(db_path)) as db, patch.object(pet, "build", return_value=["pet"]), \
                        patch.object(pet, "request", side_effect=[h, h, h, dict(h, sessionId="end")]), \
                        patch.object(pet.time, "sleep"), patch.object(runner.subprocess, "Popen") as start:
                    if fault == "exclusive":
                        db.execute("BEGIN EXCLUSIVE")
                    child = start.return_value.__enter__.return_value
                    child.poll.return_value = None
                    if fault == "displayed":
                        with patch.object(runner.PetChat, "displayed", side_effect=[OSError(), 0]):
                            runner.launch(args)
                    else:
                        runner.launch(args)
                    start.assert_called_once()
                    events = [json.loads(c.args[0]) for c in child.stdin.write.call_args_list]
                self.assertTrue(events[0]["capabilities"]["takeover"])
                self.assertEqual(events[1]["mode"], "agent")
                card = next(e for e in events if e["source"] == "STEP")
                self.assertEqual(card["commandId"], "lost")
                self.assertTrue(card["unknown"] and card["autoShow"])
                self.assertFalse(card["canResolve"])
                notices = [e["speech"] for e in events if e["source"] == "NOTICE"]
                self.assertEqual(notices[0], "已连接 · 端口 18765 · Save3")
                self.assertEqual(len(notices), 3 if fault == "displayed" else 2)
                self.assertEqual(db_path.read_bytes(), original)
                self.assertIn("lost", j.pending())

    def test_mcp_distinguishes_equipment_slots_and_unidentified_stacks(self):
        from bridge_control.mcp_protocol import candidates
        from types import SimpleNamespace
        actions = [dict(commandType="equip_inventory_item", label="Equip ring", enabled=True,
                        payload=dict(itemIndex=5, charIndex=0, equipSlot=i)) for i in (0, 1)]
        actions.extend(dict(commandType="use_inventory_item", label="Use Unidentified Scroll", enabled=True,
                            payload=dict(itemIndex=i, itemKey="hidden")) for i in (2, 4))
        actions.append(dict(commandType="use_inventory_item", label="Use book", enabled=True,
                            payload=dict(itemIndex=6)))
        table, choices = candidates(dict(kind="world", actions=dict(world=actions)),
                                    SimpleNamespace(guard=lambda *_: None))
        self.assertEqual(len({c["label"] for c in choices}), 5)
        self.assertEqual(choices[-1]["label"], "Use book")
        for action, choice in zip(actions, choices):
            command, payload, label = table[choice["id"]]
            self.assertEqual((command, payload, label), (action["commandType"], action["payload"], choice["label"]))
            self.assertNotIn("hidden", label)
        self.assertIn("equipSlot=1", choices[1]["label"])
        self.assertIn("itemIndex=4", choices[3]["label"])

    def test_mcp_same_price_scroll_offers_use_public_option_index(self):
        from bridge_control.mcp_protocol import candidates
        from types import SimpleNamespace
        actions = [dict(commandType="store_buy_item", label="Buy Unidentified Scroll (150G)", enabled=True,
                        payload=dict(optionIndex=i, itemKey="hidden")) for i in (4, 8)]
        _, choices = candidates(dict(kind="world", actions=dict(world=actions)),
                                SimpleNamespace(guard=lambda *_: None))
        self.assertEqual([c["label"] for c in choices],
                         [f"Buy Unidentified Scroll (150G) (optionIndex={i})" for i in (4, 8)])

    def test_standalone_session_end_signals_eof_before_closing_buttons(self):
        # Run outside the test process so a pipe deadlock fails on a deadline.
        script = """
import sys, time
from types import SimpleNamespace
from tools import companion_pet as runner
runner.pet.build = lambda _: [sys.executable, '-c', 'import sys; sys.stdin.read()']
runner.pet.request = lambda *_: dict(ok=True, sessionId='a'*32, activeSaveSlot='Save3')
def stream(*args):
    time.sleep(.3)
    yield None
runner.pet.agent = stream
runner.launch(SimpleNamespace(host='codex', model='gpt', slot='Save3', port=18765,
                              asset_dir=None, cues=None))
"""
        subprocess.run([sys.executable, "-c", script], cwd=Path(__file__).parent, check=True, timeout=8)

    def test_host_model_independence(self):
        for host in pet.HOSTS:
            for family in ("deepseek", "gpt", "gemini"):
                data = pet.declaration(host, family, integrated=True)
                self.assertEqual(data["model"]["family"], family)
                self.assertEqual(data["capabilities"], dict(observe=True, express=True, takeover=True,
                                 ask=host == "dsh", chat=host != "dsh", resume=host == "dsh", resolveUnknown=True))
                if host != "dsh":
                    self.assertNotIn("DSH", json.dumps(data))
                self.assertFalse(pet.declaration(host, family)["capabilities"]["ask"])
        self.assertNotIn("DSH", (pet.HERE/"DesktopPet.cs").read_text("utf8"))

    def test_no_operator_channel_via_cues(self):
        notes = {}
        for source in ("STEP", "HOST", "PILOT", "resolve", "AVATAR", "NOTE"):
            data = dict(source=source, session="s", action="resolve", commandId="original",
                        resolution=RESOLUTIONS[0], speech="hello", note="请检查背包")
            output = runner.cue(json.dumps(data), "s", notes)
            if source == "AVATAR":
                self.assertEqual(set(output), {"source", "expression", "motion", "speech"})
            else:
                self.assertIsNone(output)
        self.assertEqual(notes, {"original": "请检查背包"})
        self.assertIsNone(runner.cue(json.dumps(data), "other", notes))

    def test_takeover_preserves_pending_and_owner(self):
        with tempfile.TemporaryDirectory() as temp, patch.dict(os.environ, LOCALAPPDATA=temp):
            session = "a"*32
            j = ActionJournal(session, "Save3")
            hold = j.path.parent / ("human-" + session + ".hold")
            h = dict(sessionId=session, humanControl=False, actionInFlight=False, ok=True,
                     writeSlot="Save3", activeSaveSlot=dict(slotName="Save3", index=2))
            with patch.object(pet, "request", return_value=h):
                runner.control(18765, session, "Save3", "codex", "take")
                h["humanControl"] = True
                self.assertTrue(j.reserve(PendingUnknownCommand("x", None, 1, "OUTCOME_UNKNOWN",
                                                               session_id=session, grant_slot="Save3")))
                with self.assertRaises(ValueError):
                    runner.control(18765, session, "Save3", "codex", "handback")
                self.assertTrue(hold.exists())
                self.assertIn("x", j.pending())
                j.finish("x")
                with self.assertRaises(ValueError):
                    runner.control(18765, session, "Save3", "mcp", "handback")
                runner.control(18765, session, "Save3", "codex", "handback")
                self.assertFalse(hold.exists())

    def test_reservation_needs_failure_or_idle_orphan(self):
        with tempfile.TemporaryDirectory() as temp, patch.dict(os.environ, LOCALAPPDATA=temp):
            journal = ActionJournal("s", "Save3")
            idle = dict(ok=True, sessionId="s", writeSlot="Save3", actionInFlight=False)
            record = PendingUnknownCommand("slow", None, 1, "OUTCOME_UNKNOWN", "play_card")
            with patch("bridge_control.journal.time.time", return_value=100):
                self.assertTrue(journal.reserve(record, context={}))
                self.assertEqual(pet.step_card(journal, idle), {"source": "STEP"})
            with patch("bridge_control.journal.time.time", return_value=110):
                for health in ({}, dict(idle, actionInFlight=True), dict(idle, activeCommandId="slow"),
                               dict(idle, actionInFlight=None), dict(idle, sessionId="other")):
                    self.assertEqual(pet.step_card(journal, health), {"source": "STEP"})
                orphan = pet.step_card(journal, idle)
                self.assertEqual(orphan["errorCode"], "OUTCOME_UNKNOWN")
                self.assertFalse(orphan["canResolve"])
                self.assertIn("禁止重发", orphan["resolutionHint"])
                journal.report_failure("slow", {}, dict(errorCode="RECONCILIATION_REQUIRED"))
                alert = pet.step_card(journal, dict(idle, actionInFlight=True))
                self.assertEqual(alert["errorCode"], "RECONCILIATION_REQUIRED")
                self.assertFalse(alert["canResolve"])

    def test_pending_and_blocked(self):
        from bridge_control.mcp_protocol import step_context
        with tempfile.TemporaryDirectory() as temp, patch.dict(os.environ, LOCALAPPDATA=temp):
            j = ActionJournal("s", "Save3")
            record = PendingUnknownCommand("original", None, 1, "OUTCOME_UNKNOWN", "use_inventory_item",
                                           session_id="s", grant_slot="Save3", request_fingerprint="a"*64)
            context = dict(sceneLabel="Stage1_1 大地图", actionLabel="使用技能书", summary="Stage1_1 大地图 · 使用技能书")
            payload = {"itemIndex": 2}
            table = {"c0": ("use_inventory_item", payload, "Use 技能书")}
            view = dict(kind="world", world=dict(sceneMode="overworld"), map=dict(stageKey="Stage1_1"))
            self.assertEqual(step_context(view, table, record.command_type, payload),
                             dict(context, commandType=record.command_type))
            self.assertTrue(j.reserve(record, context=context))
            self.assertIsNone(j.step_failure())
            error = dict(errorCode="TIMEOUT", errorMessage="技能窗口未确认")
            j.report_failure("original", context, error)
            health = dict(sessionId="s", ok=True, actionInFlight=False, humanControl=False, writeSlot="Save3",
                          grantId="g", inBattle=False)
            with patch.object(pet, "request", return_value=health), patch("bridge_client.GameBridgeClient") as client:
                client.return_value.get_result.return_value = (200, dict(
                    commandId="original", commandType=record.command_type, requestFingerprint="a"*64,
                    status="OUTCOME_UNKNOWN", ok=False))
                client.return_value.world_snapshot.return_value = dict(
                    sessionId="s", activeSaveSlot=dict(index=2, slotName="Save3"), stateHash="world")
                stream = pet.agent("s", "Save3", lambda: True)
                self.assertEqual(next(stream)["source"], "PILOT")
                self.assertFalse(next(stream)["canResolve"])
                client.return_value.get_result.assert_not_called()
                self.assertEqual(next(stream), dict(context, **error, commandId="original", unknown=True,
                                                      source="STEP", note="", canResolve=True, autoShow=True,
                                                      resolutionHint=""))
            for change in [dict(actionInFlight=True), dict(actionInFlight=None), dict(sessionId="other"),
                           dict(activeCommandId="action"), dict(writeSlot="Save1")]:
                self.assertFalse(pet.step_card(j, dict(health, **change))["canResolve"])
            with self.assertRaises(ValueError):
                pet.resolve_button(None, "s", "Save3", {"action": "handback"})
            self.assertIn("original", j.pending())
            j.finish("original")
            j.report_failure("blocked", context, error)
            self.assertFalse(pet.step_card(j, health)["canResolve"])

    def test_companion_archive(self):
        import importlib.util
        import zipimport
        with tempfile.TemporaryDirectory() as temp:
            target = Path(temp)/"pet.zip"
            package_companion.build(target)
            with ZipFile(target) as z:
                self.assertIn("GameBridge-Companion/tools/companion_pet.py", z.namelist())
                self.assertEqual(z.read("GameBridge-Companion/pet.ico"), (pet.HERE/"pet.ico").read_bytes())
                self.assertFalse(any(n.lower().endswith((".dll", ".model3.json")) for n in z.namelist()))
            # Older Connect installations import the packaged copy as a standalone module.
            loader = zipimport.zipimporter(str(target / "GameBridge-Companion"))
            spec = loader.find_spec("companion_feedback")
            feedback = importlib.util.module_from_spec(spec)
            loader.exec_module(feedback)
            self.assertIn("背包满了", feedback.MESSAGES["partial"][0])

    @unittest.skipIf(os.getenv("GB_HEADLESS") == "1", "Requires a visible WPF window")
    def test_wpf_controls(self):
        if os.name != "nt":
            return  # WPF requires a Windows desktop.
        fw = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"
        refs = ["/r:" + str(fw / "WPF" / (lib + ".dll")) for lib in
                ("PresentationFramework", "PresentationCore", "WindowsBase")]
        with tempfile.TemporaryDirectory() as temp:
            exe = Path(temp)/"Preview.exe"
            sources = [pet.HERE/name for name in (*package_companion.PET, "PreviewCheck.cs") if name.endswith(".cs")]
            subprocess.run([fw/"csc.exe", "/nologo", "/main:Preview", "/win32icon:"+str(pet.HERE/"pet.ico"),
                            "/resource:"+str(pet.HERE/"pet.ico")+",pet.ico", "/define:CHECK_ICON", "/codepage:65001", "/out:"+str(exe),
                            "/r:System.Xaml.dll", "/r:System.Web.Extensions.dll", *refs, *sources], check=True)
            result = subprocess.run([exe], cwd=temp, capture_output=True, timeout=15,
                                    env=dict(os.environ, GB_AVATAR="gemini"))
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn(b"PASS", result.stdout)
            messages = [json.loads(line) for line in result.stdout.splitlines() if line.startswith(b"{")]
            self.assertEqual([m["resolution"] for m in messages if m["action"] == "resolve"], list(RESOLUTIONS))


class AutoPetTests(unittest.TestCase):
    def setUp(self):
        self.request = self.enterContext(patch.object(pet, "request"))
        self.launch = self.enterContext(patch.object(runner, "launch"))

    def test_auto_full_range_and_defaults(self):
        def response(port, path):
            if port == 18765:
                raise ConnectionRefusedError
            if port == 18774:
                return dict(ok=True, sessionId="s", writeSlot="Save3", activeSaveSlot="Save3")
            return dict(ok=1, writeSlot="Save1")

        self.request.side_effect = response
        runner.main(["--auto"])
        args = self.launch.call_args.args[0]
        self.assertEqual((args.port, args.slot, args.host, args.model), (18774, "Save3", "mcp", "auto"))
        self.assertCountEqual([call.args for call in self.request.call_args_list],
                              [(port, "/health") for port in range(18765, 18775)])

    def test_auto_explicit_port_and_health_read_only(self):
        self.request.return_value = dict(ok=True, sessionId="read", writeSlot=None, activeSaveSlot="Save1")
        runner.main(["--auto", "--host", "codex", "--model", "gpt", "--port", "18900"])
        self.request.assert_called_once_with(18900, "/health")
        args = self.launch.call_args.args[0]
        self.assertEqual((args.port, args.slot, args.host, args.model), (18900, "Save1", "codex", "gpt"))

    def test_auto_legacy_snapshot_only_for_missing_field(self):
        self.request.side_effect = [dict(ok=True, sessionId="s"),
                                    dict(sessionId="s", activeSaveSlot=dict(index=1, slotName="Save2"))]
        runner.main(["--auto", "--host", "antigravity"])
        self.assertEqual(self.launch.call_args.args[0].slot, "Save2")
        self.assertEqual(self.request.call_args.args, (18765, "/world-snapshot"))
        self.request.side_effect = [dict(ok=True, sessionId="s"),
                                    dict(sessionId="other", activeSaveSlot=dict(index=1, slotName="Save2"))]
        self.assertEqual(runner.detect_slot(18765), (True, None))

    def test_auto_no_slot_or_mismatch(self):
        for slot in (None, "Save03", "Save2"):
            self.request.reset_mock()
            self.request.return_value = dict(ok=True, activeSaveSlot=slot)
            with patch.object(runner, "report_error") as report:
                self.assertEqual(runner.main(["--auto", "--slot", "Save1"]), 1)
                self.assertIn("载入存档", report.call_args.args[0])
            self.assertTrue(all(c.args[1] == "/health" for c in self.request.call_args_list))
            self.launch.assert_not_called()

    def test_auto_game_offline_dialog(self):
        import ctypes
        self.request.side_effect = ConnectionRefusedError
        with patch.object(sys, "platform", "win32"), patch.object(sys, "stderr", None), \
                patch.object(ctypes, "windll", create=True) as api:
            self.assertEqual(runner.main(["--auto", "--port", "18770"]), 1)
            self.assertIn("先启动《超时空方舟》", api.user32.MessageBoxW.call_args.args[1])
        self.request.assert_called_once_with(18770, "/health")
        self.launch.assert_not_called()

    def test_explicit_slot_mismatch_does_not_use_other_matching_instance(self):
        self.request.side_effect = lambda p, _: dict(ok=True, sessionId=str(p),
                                                   activeSaveSlot="Save1" if p == 18770 else "Save3")
        with patch.object(runner, "report_error") as report:
            self.assertEqual(runner.main(["--auto", "--port", "18770", "--slot", "Save3"]), 1)
        self.request.assert_called_once_with(18770, "/health")
        self.assertRegex(report.call_args.args[0], "18770.*Save1.*Save3")
        self.launch.assert_not_called()

    def test_manual_cli_does_not_scan(self):
        runner.main(["--host", "dsh", "--slot", "Save3", "--model", "deepseek"])
        self.request.assert_not_called()
        self.assertEqual(self.launch.call_args.args[0].port, 18765)
        with patch.object(sys, "stderr"), self.assertRaises(SystemExit):
            runner.main(["--host", "mcp"])
