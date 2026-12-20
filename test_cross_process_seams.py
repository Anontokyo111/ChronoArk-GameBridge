"""Offline process death, shared write exclusion and operator recovery."""
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
from dataclasses import replace
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
from threading import Barrier, Event
import time
import unittest
from unittest.mock import patch

from bridge_client import GameBridgeClient
from bridge_control import transport
from bridge_control.journal import ActionJournal, RESOLUTIONS
from bridge_control.reconciliation import CommandOutcomeEvidence, ReconciliationReport
from bridge_control.requests import PendingUnknownCommand, build_authorized_request
from bridge_control.settlement import _settlement_fingerprint
from tools.resolve_unknown import resolve_unknown


SESSION, SLOT, CID = "offline", "Save3", "original"


def reservation(cid=CID, slot=SLOT, session=SESSION):
    return PendingUnknownCommand(cid, None, 1, "OUTCOME_UNKNOWN", "camp_open",
                                 session_id=session, grant_slot=slot, request_fingerprint="a" * 64)


def world(slot=SLOT):
    return dict(sessionId=SESSION, sequence=2, stateHash="after", sceneMode="camp",
                activeSaveSlot=dict(slotName=slot, index=int(slot[4:]) - 1),
                availableWorldActions=[dict(commandType="camp_open", enabled=True, payload={})])


def receipt(record, success=True):
    return dict(commandId=record.command_id, commandType=record.command_type,
                requestFingerprint=record.request_fingerprint, ok=success,
                status="SUCCEEDED" if success else "OUTCOME_UNKNOWN", worldSnapshot=world())


def client(slot=SLOT):
    bridge = GameBridgeClient("http://127.0.0.1:1")
    bridge.play_slot = slot
    bridge.governance.bind_journal(SESSION, slot)
    return bridge


def mcp_tools(slot):
    # Exercise the registered handlers without starting stdio or a network listener.
    import bridge_mcp
    tools = {}
    with patch.object(bridge_mcp, "MCPServer") as server:
        server.return_value.tool.return_value = lambda fn: tools.setdefault(fn.__name__, fn)
        bridge_mcp.create_server(1, slot)
    return tools


def act(tools, cid):
    view = tools["bridge_observe"](SESSION, "world").structured_content
    return tools["bridge_act"](SESSION, view["revision"], cid, "camp_open", {},
                               include_observe=False).structured_content


@contextmanager
def offline(root, mode=None, slot=SLOT):
    history = root / "history.json"

    def read(_url, _timeout, method, path, *_):
        if method == "GET" and path == "/world-snapshot":
            return 200, world(slot)
        if method == "GET" and path == "/health":
            hold = root / "ChronoArkGameBridge" / f"human-{SESSION}.hold"
            return 200, dict(ok=True, protocolVersion=1, schemaVersion=1, sessionId=SESSION,
                             writeSlot=slot, grantId="offline", actionInFlight=False,
                             inBattle=False, humanControl=hold.exists())
        if method == "GET" and path == f"/result/{CID}":
            return (200, json.loads(history.read_bytes())) if history.exists() else (404, {})
        raise AssertionError((method, path))

    def write(_conn, _path, data, _grant):
        if mode == "before":
            os._exit(71)  # reserve committed, no POST bytes sent
        body = json.loads(data)
        request = build_authorized_request(body["commandType"], body["expectedBattleId"],
                                           body["expectedSequence"], body["expectedStateHash"], body["payload"])
        record = replace(reservation(body["commandId"]), command_type=body["commandType"],
                         request_fingerprint=_settlement_fingerprint(request, journal=True))
        # Exclusive creation makes any duplicate dispatch visible.
        with history.open("x", encoding="utf8") as stream:
            json.dump(receipt(record, success=mode == "after"), stream)

    def response(_conn):
        if mode == "after":
            os._exit(72)  # server committed, client has not received the response
        return 200, json.loads(history.read_bytes())

    with patch("http.client.HTTPConnection"), patch.object(transport, "request_json", read), \
            patch.object(transport, "write_action", side_effect=write) as posts, \
            patch.object(transport, "read_action", response):
        yield posts


def worker(mode):
    root = Path.cwd()
    if root != Path(os.environ["LOCALAPPDATA"]) or not root.name.startswith("seams-"):
        raise RuntimeError("Missing isolated journal root")
    with offline(root, mode):
        if mode == "interrupt-resolution":
            journal = ActionJournal(SESSION, SLOT)
            connect = journal.connection

            @contextmanager
            def crash_between_statements():
                with connect() as db:
                    db.create_function("crash", 0, lambda: os._exit(73))
                    db.execute("""CREATE TEMP TRIGGER crash_after_insert AFTER INSERT ON human_resolutions
                                  BEGIN SELECT crash(); END""")
                    yield db

            journal.connection = crash_between_statements
            journal.record_human_resolution(reservation(), RESOLUTIONS[0], "observed")
        elif mode == "resolve":
            resolve_unknown(client(), SESSION, SLOT, CID, RESOLUTIONS[2])
        elif mode == "mcp":
            result = act(mcp_tools(SLOT), CID)
            if result["result"]["status"] != "OUTCOME_UNKNOWN":
                raise AssertionError(result)
            (root / "ready").touch()
            sys.stdin.readline()  # keep the first adapter alive while its peer attempts writes
        else:
            result = client().submit_world_action("camp_open", expected_sequence=1,
                                                  expected_state_hash="before", command_id=CID,
                                                  expected_session_id=SESSION)
            raise AssertionError(result)


class ProcessSeams(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory(prefix="seams-"))).resolve()
        self.enterContext(patch.dict(os.environ, LOCALAPPDATA=str(self.root)))
        self.history = self.root / "history.json"
        self.posts = self.enterContext(offline(self.root))
        self.addCleanup(self.posts.assert_not_called)

    def child(self, mode, code=0):
        args = [sys.executable, "-B", "-X", "utf8", str(Path(__file__).resolve()), mode]
        proc = subprocess.Popen(args, cwd=self.root, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))

        def collect():
            try:
                output, _ = proc.communicate(timeout=20)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.communicate()
                raise
            self.assertEqual(proc.returncode, code, output.decode("utf8", "replace"))

        if mode != "mcp":
            collect()
            return
        self.addCleanup(collect)
        deadline = time.monotonic() + 20
        while not (self.root / "ready").exists():
            self.assertIsNone(proc.poll(), "MCP worker exited early")
            self.assertLess(time.monotonic(), deadline)
            time.sleep(0.02)

    def test_crash_before_post_requires_idle_orphan_check(self):
        self.child("before", 71)
        self.assertFalse(self.history.exists())
        other = client()
        journal = other.governance.journal
        original = journal.pending()[CID]
        with journal.connection() as db:
            updated, = db.execute("SELECT updated FROM action_steps").fetchone()
        idle = dict(ok=True, sessionId=SESSION, actionInFlight=False)
        with patch("bridge_control.journal.time.time", return_value=updated + 1):
            self.assertIsNone(journal.step_failure(idle))
        with patch("bridge_control.journal.time.time", return_value=updated + 4):
            self.assertIsNone(journal.step_failure(dict(idle, actionInFlight=True)))
            self.assertIsNone(journal.step_failure(dict(idle, activeCommandId=CID)))
            orphan = journal.step_failure(idle)
            self.assertEqual((orphan["commandId"], orphan["errorCode"], orphan["unknown"]),
                             (CID, "OUTCOME_UNKNOWN", True))
        self.assertFalse(other.reconcile_world_pending(CID)[0])
        self.assertFalse(journal.reserve(reservation("next")))
        self.assertEqual(journal.pending(), {CID: original})

    def test_crash_after_post_recovers_once_from_bound_history(self):
        self.child("after", 72)
        other = client()
        journal = other.governance.journal
        original = journal.pending()[CID]
        saved = json.loads(self.history.read_bytes())
        self.assertRegex(original.request_fingerprint, "^[a-f0-9]{64}$")
        self.assertEqual(saved, receipt(original))
        for change in (dict(commandId="wrong"), dict(requestFingerprint="b" * 64),
                       dict(requestFingerprint=None), dict(commandType="camp_close"),
                       dict(worldSnapshot=world("Save2")), dict(worldSnapshot=dict(world(), sessionId="other"))):
            with self.subTest(change=change), patch.object(other, "get_result", return_value=(200, dict(saved, **change))):
                self.assertFalse(other.reconcile_world_pending(CID)[0])
                self.assertEqual(journal.pending(), {CID: original})
        ok, report, _ = other.reconcile_world_pending(CID)
        self.assertTrue(ok)
        self.assertEqual(report.recorded_result, saved)
        self.assertFalse(client().reconcile_world_pending(CID)[0])
        self.assertEqual(journal.pending(), {})
        self.assertFalse(journal.reserve(original))
        self.assertTrue(journal.reserve(reservation("next")))

    def test_two_mcp_adapters_cannot_bypass_unknown(self):
        try:
            import bridge_mcp
        except ModuleNotFoundError as exc:
            if exc.name == "mcp":
                self.skipTest("Optional MCP SDK")
            raise
        self.child("mcp")
        tools = mcp_tools(SLOT)
        self.assertFalse(tools["bridge_reconcile"](SESSION, CID)["cleared"])
        with self.assertRaises(bridge_mcp.ToolError):
            tools["bridge_reconcile"](SESSION, "fake")
        self.assertEqual(act(tools, "second")["result"]["errorCode"], "GOVERNANCE_RECONCILIATION_REQUIRED")
        with offline(self.root, slot="Save2") as posts:
            switched = mcp_tools("Save2")
            with self.assertRaises(bridge_mcp.ToolError):
                switched["bridge_reconcile"](SESSION, CID)
            self.assertEqual(act(switched, "third")["httpStatus"], 403)
            posts.assert_not_called()
        journal = ActionJournal(SESSION, SLOT)
        self.assertEqual(list(journal.pending()), [CID])
        self.assertFalse(journal.used("second"))
        self.assertFalse(journal.used("third"))

    def test_slot_switch_cannot_reuse_mcp_epoch_under_same_session(self):
        self.child("before", 71)
        other = client("Save2")
        code, _ = other.submit_action("camp_open", None, 2, "after", command_id="switched",
                                      expected_session_id=SESSION, expected_resolution_epoch=0)
        self.assertEqual(code, 403)
        self.assertFalse(other.governance.journal.used("switched"))
        self.assertEqual(list(ActionJournal(SESSION, SLOT).pending()), [CID])
        independent = ActionJournal("independent", SLOT)
        self.assertTrue(independent.reserve(reservation(session="independent"), expected_epoch=0))

    def test_local_report_cannot_pose_as_history(self):
        self.child("before", 71)
        gate = client().governance
        record = gate.journal.pending()[CID]
        report = ReconciliationReport(record.reconciliation_epoch, CID, "bridge_readonly_reconcile",
                                      True, "world:2:after", True, True,
                                      recorded_result=receipt(record), recorded_http_status=200)
        self.assertFalse(gate.reconcile(report))
        self.assertEqual(gate.journal.pending(), {CID: record})

    def test_caller_supplied_evidence_cannot_release_shared_unknown(self):
        journal = ActionJournal(SESSION, SLOT)
        record = replace(reservation(), command_type="store_buy_item")
        self.assertTrue(journal.reserve(record))
        self.history.write_text(json.dumps(receipt(record, False)), encoding="utf8")
        claim = CommandOutcomeEvidence(CID, record.command_type, "CONFIRMED_APPLIED",
                                       dict(itemDelivered=True, goldDelta=10, expectedCost=10), "claimed")
        self.assertTrue(claim.is_valid())
        self.assertFalse(client().reconcile_world_pending(CID, outcome_evidence=claim)[0])
        self.assertEqual(journal.pending(), {CID: record})

    def test_contradictory_history_scope_and_missing_binding(self):
        for change in (dict(sessionId="foreign"), dict(writeSlot="Save2"), dict(requestFingerprint=None)):
            with self.subTest(change=change):
                journal = ActionJournal(SESSION, SLOT)
                record = reservation(next(iter(change)))
                if "requestFingerprint" in change:
                    record = replace(record, request_fingerprint=None)
                self.assertTrue(journal.reserve(record))
                peer = client()
                with patch.object(peer, "get_result", return_value=(200, dict(receipt(record), **change))):
                    cleared = peer.reconcile_world_pending(record.command_id)[0]
                self.assertFalse(cleared)
                self.assertEqual(journal.pending(), {record.command_id: record})
                journal.finish(record.command_id)

    def test_reserve_rejects_inconsistent_record_scope(self):
        journal = ActionJournal(SESSION, SLOT)
        for record in (reservation(slot="Save2"), reservation(session="other")):
            with self.subTest(record=record):
                self.assertFalse(journal.reserve(record))
                self.assertFalse(journal.used(CID))
                self.assertEqual(journal.pending(), {})

    def test_stale_history_reader_cannot_claim_second_recovery(self):
        self.child("after", 72)
        first, stale = client(), client()
        self.assertTrue(first.reconcile_world_pending(CID)[0])
        journal = first.governance.journal
        new = reservation("later")
        self.assertTrue(journal.reserve(new))
        self.assertFalse(stale.reconcile_world_pending(CID)[0])
        self.assertEqual(journal.pending(), {new.command_id: new})

    def test_operator_commit_and_stale_unlock_attempts(self):
        journal = ActionJournal(SESSION, SLOT)
        record = reservation()
        self.assertTrue(journal.reserve(record))
        original = json.dumps(receipt(record, False)).encode()
        self.history.write_bytes(original)
        self.child("resolve")
        resolved = journal.resolution(CID)
        self.assertEqual((resolved["status"], resolved["operator"], resolved["requestFingerprint"],
                          resolved["resolution"], resolved["observedStateHash"]),
                         ("HUMAN_RESOLVED", "human", record.request_fingerprint, RESOLUTIONS[2], "after"))
        self.assertEqual(self.history.read_bytes(), original)
        self.assertEqual(journal.pending(), {})
        self.assertTrue(journal.used(CID))
        self.assertFalse(journal.reserve(record))
        self.assertFalse(ActionJournal(SESSION, "Save2").reserve(reservation(slot="Save2")))
        new = replace(record, command_id="later", reconciliation_epoch=2)
        self.assertFalse(journal.reserve(new, expected_epoch=0))
        self.assertTrue(journal.reserve(new, expected_epoch=resolved["epoch"]))
        peer = ActionJournal(SESSION, SLOT)
        for forged in (record, replace(new, reconciliation_epoch=1), replace(new, session_id="other"),
                       replace(new, grant_slot="Save2"), replace(new, command_id="wrong"),
                       replace(new, request_fingerprint="b" * 64)):
            with self.subTest(forged=forged):
                with self.assertRaises(ValueError):
                    peer.record_human_resolution(forged, RESOLUTIONS[0], "other-hash")
                self.assertEqual(journal.pending(), {"later": new})
                self.assertEqual(journal.resolution(), resolved)
        # The operator API hardcodes 'human'. Exercise the independent SQLite CHECK too.
        with peer.connection() as db:
            with self.assertRaisesRegex(sqlite3.IntegrityError, "CHECK"):
                db.execute("""INSERT INTO human_resolutions
                    (sessionId,slot,commandId,requestFingerprint,resolution,observedStateHash,operator,resolvedAt)
                    VALUES (?,?,?,?,?,?,?,?)""", (SESSION, SLOT, "later", new.request_fingerprint,
                    RESOLUTIONS[0], "other-hash", "agent", resolved["resolvedAt"]))
        peer.finish(CID)
        peer.report_failure(CID, {}, {"errorCode": "late"})
        self.assertEqual(journal.pending(), {"later": new})
        self.assertIsNone(journal.step_failure())
        self.assertEqual(journal.resolution(), resolved)

    def test_two_operators_have_one_atomic_winner(self):
        record = reservation()
        journal = ActionJournal(SESSION, SLOT)
        self.assertTrue(journal.reserve(record))
        start = Barrier(2, timeout=10)

        def resolve(disposition):
            peer = ActionJournal(SESSION, SLOT)
            snapshot = peer.pending()[CID]
            start.wait()
            try:
                return peer.record_human_resolution(snapshot, disposition, "observed")
            except ValueError:
                return None

        with ThreadPoolExecutor(2) as pool:
            results = list(pool.map(resolve, RESOLUTIONS[:2]))
        self.assertEqual([r for r in results if r], [journal.resolution(CID)])
        self.assertEqual(journal.pending(), {})
        self.assertFalse(journal.reserve(record))

    def test_crash_mid_resolution_rolls_back_both_tables(self):
        journal = ActionJournal(SESSION, SLOT)
        self.assertTrue(journal.reserve(reservation()))
        self.child("interrupt-resolution", 73)
        peer = ActionJournal(SESSION, SLOT)
        self.assertIsNone(peer.resolution())
        self.assertEqual(peer.pending(), {CID: reservation()})
        self.assertFalse(peer.reserve(reservation("next")))
        self.assertEqual(peer.record_human_resolution(reservation(), RESOLUTIONS[0], "observed")["epoch"], 1)

    def test_wal_short_writer_contention_and_snapshot_isolation(self):
        journal = ActionJournal(SESSION, SLOT)
        peer = ActionJournal(SESSION, SLOT)
        with journal.connection() as db:
            self.assertEqual(db.execute("PRAGMA journal_mode=WAL").fetchone(), ("wal",))
        entered = Event()
        connect = peer.connection

        @contextmanager
        def traced():
            with connect() as db:
                self.assertEqual(db.execute("PRAGMA journal_mode").fetchone(), ("wal",))
                self.assertGreater(db.execute("PRAGMA busy_timeout").fetchone()[0], 0)
                db.set_trace_callback(lambda sql: entered.set() if sql == "BEGIN IMMEDIATE" else None)
                yield db

        peer.connection = traced
        self.assertTrue(journal.reserve(reservation()))
        with ThreadPoolExecutor(1) as pool:
            with journal.connection() as writer:
                writer.execute("BEGIN IMMEDIATE")
                writer.execute("UPDATE actions SET pending=NULL")
                attempt = pool.submit(peer.reserve, reservation("waiting"))
                self.assertTrue(entered.wait(5))
                self.assertEqual(journal.pending(), {CID: reservation()})
                with self.assertRaises(TimeoutError):
                    attempt.result(timeout=0.05)
                writer.rollback()
            self.assertFalse(attempt.result(timeout=10))
        self.assertEqual(journal.pending(), {CID: reservation()})
        self.assertFalse(journal.used("waiting"))

    def test_wal_racing_writers_preserve_every_winner(self):
        journal = ActionJournal(SESSION, SLOT)
        with journal.connection() as db:
            self.assertEqual(db.execute("PRAGMA journal_mode=WAL").fetchone(), ("wal",))
        writers, rounds = 4, 12
        start = Barrier(writers, timeout=10)

        def compete(index, turn):
            slot = ("Save2", SLOT)[index % 2]
            peer = ActionJournal(SESSION, slot)
            record = reservation(f"r{turn}-{index}", slot)
            start.wait()
            won = peer.reserve(record, expected_epoch=0)
            if won:
                peer.report_failure(record.command_id, {}, {"errorCode": "OUTCOME_UNKNOWN"})
            return record, won, peer.pending()

        winners = set()
        with ThreadPoolExecutor(writers) as pool:
            for turn in range(rounds):
                attempts = list(pool.map(compete, range(writers), [turn] * writers))
                accepted = [r for r, won, _ in attempts if won]
                self.assertEqual(len(accepted), 1, attempts)
                winner = accepted[0]
                winners.add(winner.command_id)
                for record, won, observed in attempts:
                    self.assertEqual(journal.used(record.command_id), won)
                    expected = {winner.command_id: winner} if record.grant_slot == winner.grant_slot else {}
                    self.assertEqual(observed, expected)
                owner = ActionJournal(SESSION, winner.grant_slot)
                self.assertEqual(owner.step_failure()["commandId"], winner.command_id)
                owner.finish(winner.command_id)
                self.assertFalse(owner.reserve(winner))
        with journal.connection() as db:
            self.assertEqual(db.execute("PRAGMA integrity_check").fetchall(), [("ok",)])
            self.assertCountEqual(db.execute("SELECT id,pending FROM actions"), [(cid, None) for cid in winners])
            self.assertEqual(db.execute("SELECT count(*) FROM action_steps").fetchone(), (0,))


if __name__ == "__main__":
    worker(sys.argv[1])
