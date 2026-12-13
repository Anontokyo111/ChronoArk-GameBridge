"""Offline live-incident counterexamples. Never open the player's journal."""
from concurrent.futures import ThreadPoolExecutor
import os
from threading import Barrier
from pathlib import Path
import re
import tempfile
import unittest
from unittest.mock import Mock, patch

from bridge_control.journal import ActionJournal, RESOLUTIONS
from bridge_control.policy import AUTO_ACTION_TYPES, BATTLE_ACTION_TYPES
from bridge_control.requests import PendingUnknownCommand
from tools.resolve_unknown import resolve_unknown


class WorldPublication(unittest.TestCase):
    def test_every_auto_action_has_a_producer(self):
        # Legacy aliases are internal to old direct clients. They are never MCP choices.
        internal = {
            "overworld_move": "legacy policy name, use overworld_move_direction",
            "camp_heal": "legacy alias of camp_use_item",
            "pre_run_toggle_difficulty": "legacy alias of pre_run_set_difficulty",
            "pre_run_toggle_mode": "internal navigation back to mode_select",
            "close_char_stat": "battle modal handoff",
            "equip_reconcile_verify": "operator reconciliation only",
        }
        root = Path(__file__).parent / "src/World"
        sources = {p.name: re.sub(r"//[^\n]*|/\*.*?\*/", "", p.read_text("utf-8-sig"), flags=re.S)
                   for p in root.rglob("*.cs")}
        code = "\n".join(sources.values())
        added = r'availableWorldActions\.Add\(\s*(?:WorldStateReader\.)?MakeAction\(\s*'
        published = set(re.findall(added + r'"(\w+)"', code))
        for source in sources.values():
            for symbol in re.findall(added + r'(\w+(?:\.\w+)?)\s*,', source):
                owner, _, field = symbol.rpartition(".")
                published.update(re.findall(r'const string ' + field + r'\s*=\s*"(\w+)"',
                                            code if owner else source))
        if "availableWorldActions.Add(MakeFieldObjectAction(" in code:
            published.update(re.findall(r'return MakeAction\("(field_interact_object)"', code))
        if re.search(r'var action = MakeNearbyInteractionAction\([^;]+;[^;]*availableWorldActions.Add\(action\)', code):
            published.update(re.findall(r'return MakeAction\("(overworld_interact_nearby)"', code))
        if re.search(r'command = EndgameFieldCommand\(route\);[^{}]*' + added + 'command,', code):
            for field in re.findall(r'return EndgameTrueEndingActions\.(\w+);', sources["EndgameFieldActions.cs"]):
                published.update(re.findall(r'const string ' + field + r' = "(\w+)"', code))
        self.assertEqual(AUTO_ACTION_TYPES - BATTLE_ACTION_TYPES - published, set(internal))


class HumanResolution(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        env = patch.dict(os.environ, LOCALAPPDATA=tmp.name)
        env.start()
        self.addCleanup(env.stop)
        self.j = ActionJournal("s", "Save3")
        self.record = PendingUnknownCommand("original", None, 1, "OUTCOME_UNKNOWN", "use_inventory_item",
                                            session_id="s", grant_slot="Save3", request_fingerprint="a"*64)
        self.assertTrue(self.j.reserve(self.record))
        self.client = Mock()
        self.health = dict(ok=True, actionInFlight=False, sessionId="s", writeSlot="Save3", inBattle=False)
        self.hold = self.j.path.parent / "human-s.hold"
        self.health.update(grantId="grant", activeCommandId=None)
        self.client.health.side_effect = lambda: dict(self.health, humanControl=self.hold.exists())
        self.receipt = dict(commandId="original", commandType="use_inventory_item", requestFingerprint="a"*64,
                            status="OUTCOME_UNKNOWN", ok=False)
        self.client.get_result.return_value = 200, self.receipt
        self.world = dict(sessionId="s", activeSaveSlot=dict(slotName="Save3", index=2), stateHash="observed")
        self.client.world_snapshot.return_value = self.world

    def resolve(self, resolution=RESOLUTIONS[2]):
        return resolve_unknown(self.client, "s", "Save3", "original", resolution)

    def test_refuse_busy_mismatch_or_forgery(self):
        for obj, change in [(self.health, dict(actionInFlight=True)), (self.health, dict(sessionId="t")),
                            (self.health, dict(writeSlot="Save1")), (self.receipt, dict(requestFingerprint="b"*64)),
                            (self.receipt, dict(status="HUMAN_RESOLVED")), (self.receipt, dict(commandId="other")),
                            (self.world, dict(sessionId="t")), (self.world, dict(stateHash="hash_err")),
                            (self.world["activeSaveSlot"], dict(index=1))]:
            with self.subTest(change=change), patch.dict(obj, change), self.assertRaises(ValueError):
                self.resolve()
        with self.assertRaises(ValueError):
            self.resolve("VERIFIED")
        idle = dict(self.health, humanControl=True)
        for change in (dict(actionInFlight=True), dict(activeCommandId=""), dict(grantId="new"),
                       dict(humanControl=False)):
            self.client.health.side_effect = [dict(idle, humanControl=False), idle, dict(idle, **change)]
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.resolve()
            self.assertFalse(self.hold.exists())
            self.assertIsNone(self.j.resolution())
        self.assertEqual(self.j.pending()["original"], self.record)

    def test_unacknowledged_temporary_hold_times_out_without_resolution(self):
        self.client.health.side_effect = lambda: dict(self.health, humanControl=False)
        with patch("tools.resolve_unknown.time.monotonic", side_effect=[0, 3]), self.assertRaises(ValueError):
            self.resolve()
        self.client.world_snapshot.assert_not_called()
        self.assertFalse(self.hold.exists())
        self.assertEqual(self.j.pending()["original"], self.record)
        self.assertIsNone(self.j.resolution())

    def test_takeover_spans_final_check_and_sqlite_commit(self):
        barrier = Barrier(2, timeout=5)
        record = ActionJournal.record_human_resolution
        acknowledged = False

        def health():
            nonlocal acknowledged
            if self.hold.exists() and not acknowledged:
                barrier.wait()
                barrier.wait()
                self.assertIsNone(self.j.resolution())
                acknowledged = True
                return dict(self.health, humanControl=False)
            return dict(self.health, humanControl=self.hold.exists())

        def commit(journal, *args):
            barrier.wait()
            barrier.wait()
            self.assertTrue(acknowledged)
            self.assertFalse(self.health["actionInFlight"])
            result = record(journal, *args)
            self.assertTrue(self.hold.exists())
            self.assertEqual(self.j.resolution(), result)
            return result

        self.client.health.side_effect = health
        with patch.object(ActionJournal, "record_human_resolution", commit), ThreadPoolExecutor(1) as pool:
            future = pool.submit(self.resolve)
            barrier.wait()
            self.assertFalse(self.client.world_snapshot.called)
            self.assertIsNone(self.j.resolution())
            barrier.wait()
            barrier.wait()
            # A direct writer bypasses SQLite. Only the server's hold can reject it.
            self.health["actionInFlight"] = not self.hold.exists()
            barrier.wait()
            self.assertEqual(future.result()["status"], "HUMAN_RESOLVED")
        self.assertFalse(self.hold.exists())

    def test_desktop_requires_acknowledged_idle_player_hold_and_preserves_it(self):
        from tools.companion_pet import pet
        button = dict(action="resolve", commandId="original", resolution=RESOLUTIONS[0])
        self.hold.write_bytes(b"player")
        for change in (dict(humanControl=False), dict(actionInFlight=True), dict(activeCommandId="busy")):
            h = dict(self.health, humanControl=True)
            h.update(change)
            self.client.health.side_effect = lambda: h
            with self.assertRaises(ValueError):
                pet.resolve_button(self.client, "s", "Save3", button)
            self.assertIsNone(self.j.resolution())
            self.assertEqual(self.hold.read_bytes(), b"player")
        self.client.health.side_effect = lambda: dict(self.health, humanControl=True)
        pet.resolve_button(self.client, "s", "Save3", button)
        self.assertEqual(self.hold.read_bytes(), b"player")
        self.assertEqual(self.j.resolution()["status"], "HUMAN_RESOLVED")

    def test_epoch_compare_and_spent_id(self):
        from dataclasses import replace
        result = self.resolve()
        self.assertEqual(result["observedStateHash"], "observed")
        self.assertEqual(result["operator"], "human")
        self.assertEqual(self.receipt["status"], "OUTCOME_UNKNOWN")
        self.assertFalse(self.j.reserve(self.record))
        with self.assertRaises(ValueError):
            self.resolve()
        new = replace(self.record, command_id="new")
        self.assertFalse(self.j.reserve(new, 0))
        self.assertTrue(self.j.reserve(new, result["epoch"]))
        self.assertEqual(self.j.resolution("original"), result)

    def test_fresh_battle_hash(self):
        self.health["inBattle"] = True
        self.client.decision_snapshot.return_value = dict(state=dict(sessionId="s", inBattle=True, stateHash="battle"))
        self.assertEqual(self.resolve(RESOLUTIONS[0])["observedStateHash"], "battle")
