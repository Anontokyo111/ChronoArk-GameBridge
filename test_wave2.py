"""Companion contracts against an isolated operator journal and offline WPF."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from bridge_control.journal import ActionJournal, RESOLUTIONS
from bridge_control.requests import PendingUnknownCommand
from tools import companion_pet as runner, package_companion

pet = runner.pet


class CompanionTests(unittest.TestCase):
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
runner.pet.request = lambda *_: dict(ok=True, sessionId='a'*32)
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
                                 ask=host == "dsh", resume=host == "dsh", resolveUnknown=True))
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
            health = dict(sessionId="s", ok=True, actionInFlight=False, humanControl=False, writeSlot="Save3")
            with patch.object(pet, "request", return_value=health):
                stream = pet.agent("s", "Save3", lambda: True)
                self.assertEqual(next(stream)["source"], "PILOT")
                self.assertEqual(next(stream), dict(context, **error, commandId="original", unknown=True,
                                                      source="STEP", note="", canResolve=True))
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
        with tempfile.TemporaryDirectory() as temp:
            target = Path(temp)/"pet.zip"
            package_companion.build(target)
            with ZipFile(target) as z:
                self.assertIn("GameBridge-Companion/tools/companion_pet.py", z.namelist())
                self.assertFalse(any(n.lower().endswith((".dll", ".model3.json")) for n in z.namelist()))

    def test_wpf_controls(self):
        if os.name != "nt":
            return  # WPF requires a Windows desktop.
        fw = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"
        refs = ["/r:" + str(fw / "WPF" / (lib + ".dll")) for lib in
                ("PresentationFramework", "PresentationCore", "WindowsBase")]
        with tempfile.TemporaryDirectory() as temp:
            exe = Path(temp)/"Preview.exe"
            sources = [pet.HERE/name for name in (*package_companion.PET, "PreviewCheck.cs") if name.endswith(".cs")]
            subprocess.run([fw/"csc.exe", "/nologo", "/main:Preview", "/codepage:65001", "/out:"+str(exe),
                            "/r:System.Xaml.dll", "/r:System.Web.Extensions.dll", *refs, *sources], check=True)
            result = subprocess.run([exe], cwd=temp, capture_output=True, timeout=15,
                                    env=dict(os.environ, GB_AVATAR="gemini"))
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn(b"PASS", result.stdout)
            messages = [json.loads(line) for line in result.stdout.splitlines() if line.startswith(b"{")]
            self.assertEqual([m["resolution"] for m in messages if m["action"] == "resolve"], list(RESOLUTIONS))
