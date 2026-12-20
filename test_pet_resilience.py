"""Offline companion regressions. No child processes, windows or network sockets."""
from concurrent.futures import ThreadPoolExecutor
from contextlib import closing
from http.client import BadStatusLine
import io
import json
import os
import sqlite3
import tempfile
from threading import Barrier, Event
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

from bridge_control import pet_chat
from bridge_control.requests import PendingUnknownCommand
from tools import companion_pet as runner


SESSION = "a" * 32
SLOT = "Save3"


def health(**changes):
    return dict(dict(ok=True, protocolVersion=1, schemaVersion=1, sessionId=SESSION,
                     activeSaveSlot=SLOT, humanControl=False, actionInFlight=False), **changes)


class OfflineCase(unittest.TestCase):
    def setUp(self):
        root = self.enterContext(tempfile.TemporaryDirectory())
        self.enterContext(patch.dict(os.environ, LOCALAPPDATA=root))
        self.enterContext(patch("socket.socket.connect", side_effect=AssertionError("network")))
        self.enterContext(patch.object(runner.pet, "build", return_value=["mock"]))
        self.start = self.enterContext(patch.object(runner.subprocess, "Popen"))
        self.enterContext(patch.object(runner, "report_error", side_effect=AssertionError))


class DiscoveryTests(OfflineCase):
    def test_fixed_port_errors_never_trigger_a_scan_or_process(self):
        for reply in (TimeoutError(), health(httpPort=18774), health(activeSaveSlot=None),
                      health(activeSaveSlot="Save2"), dict(ok=True, writeSlot=SLOT)):
            def respond(port, route):
                if port != 18765:
                    return health()
                if isinstance(reply, Exception):
                    raise reply
                return reply

            with self.subTest(reply=reply), patch.object(runner.pet, "request", side_effect=respond) as request, \
                    patch.object(runner, "report_error") as report, patch.object(runner, "ThreadPoolExecutor") as pool:
                self.assertEqual(runner.main(["--auto", "--port", "18765", "--slot", SLOT]), 1)
                request.assert_called_once_with(18765, "/health")
                self.assertIn("18765", report.call_args.args[0])
                pool.assert_not_called()
                self.start.assert_not_called()

    def test_explicit_port_pin_survives_recheck_and_manual_mode(self):
        for auto in (True, False):
            args = self.args()
            args.auto = auto
            for reply in (health(httpPort=18766), health(activeSaveSlot="Save2")):
                with self.subTest(auto=auto, reply=reply), patch.object(runner.pet, "request", return_value=reply):
                    with self.assertRaisesRegex(ValueError, "18765.*Save3"):
                        runner.launch(args)
                    self.start.assert_not_called()

    def test_manual_explicit_port_reports_failure_without_scanning(self):
        with patch.object(runner.pet, "request", side_effect=ConnectionRefusedError) as request, \
                patch.object(runner, "report_error") as report:
            result = runner.main(["--host", "mcp", "--slot", SLOT, "--model", "gpt", "--port", "19100"])
        self.assertEqual(result, 1)
        request.assert_called_once_with(19100, "/health")
        self.assertRegex(report.call_args.args[0], "19100.*Save3")
        self.start.assert_not_called()

    def test_ambiguous_instances_and_launch_session_pin(self):
        def respond(port, _):
            if port in (18765, 18774):
                return health(sessionId=str(port))
            raise ConnectionRefusedError

        with patch.object(runner.pet, "request", side_effect=respond):
            with self.assertRaisesRegex(ValueError, "18765.*18774"):
                runner.discover(None, SLOT)
            self.assertEqual(runner.discover(18774, SLOT, identity=True), (18774, SLOT, "18774"))
        with patch.object(runner.pet, "request", side_effect=[health(), health(sessionId="restarted")]), \
                patch.object(runner, "report_error") as report:
            self.assertEqual(runner.main(["--auto", "--port", "18765"]), 1)
            report.assert_called_once()
            self.start.assert_not_called()

    def test_manual_slot_drift_freezes_then_recovers(self):
        child = self.fake_child()
        args = self.args()
        args.auto = False
        state = health()
        buttons = runner.queue.Queue()
        changes = iter([dict(activeSaveSlot="Save1"), dict(activeSaveSlot=SLOT), dict(sessionId="end")])

        def tick(_):
            if state["activeSaveSlot"] != SLOT:
                buttons.put(dict(action="take"))
            state.update(next(changes))

        with patch.object(runner.pet, "request", side_effect=lambda *_: state.copy()), \
                patch.object(runner.pet.time, "sleep", side_effect=tick), \
                patch.object(runner.queue, "Queue", return_value=buttons), patch.object(runner, "control") as control:
            runner.launch(args)
        sent = [json.loads(c.args[0]) for c in child.stdin.write.call_args_list]
        self.assertIn("18765 · Save3", sent[0]["host"]["displayName"])
        self.assertEqual(sum("已连接 · 端口 18765 · Save3" == x.get("speech") for x in sent), 2)
        self.assertEqual([x["mode"] for x in sent if x["source"] == "PILOT"], ["agent","offline","agent"])
        self.assertTrue(any("冻结" in x.get("speech","") for x in sent))
        control.assert_not_called()

    def test_graceful_exit_and_stuck_tree_always_close_job(self):
        for stuck in (False, True):
            job, child = Mock(), Mock()
            if stuck:
                child.wait.side_effect = [runner.subprocess.TimeoutExpired("mock", 1), 0]
            runner.shutdown(child, job)
            child.stdin.close.assert_called_once()
            self.assertEqual(child.kill.called, stuck)
            self.assertTrue(all(c.kwargs["timeout"] <= 1.5 for c in child.wait.call_args_list))
            job.close.assert_called_once()

    @unittest.skipUnless(os.name == "nt", "Windows ABI")
    def test_job_limits_before_resume_and_assignment_failure(self):
        import ctypes
        for assigned in (False, True):
            kernel, nt = Mock(), Mock()
            kernel.CreateJobObjectW.return_value = 999
            kernel.AssignProcessToJobObject.return_value = assigned
            nt.NtResumeProcess.return_value = 0
            with patch.object(ctypes, "WinDLL", side_effect=[kernel, nt]):
                child = SimpleNamespace(_handle=42)
                if assigned:
                    job = runner.ChildJob(child)
                    job.close()
                else:
                    with self.assertRaises(OSError):
                        runner.ChildJob(child)
            self.assertEqual(kernel.SetInformationJobObject.call_args.args[2]._obj.flags, 0x2000)
            self.assertEqual(nt.NtResumeProcess.called, assigned)
            kernel.CloseHandle.assert_called_once()

    def test_mixed_http_services_using_real_response_parser(self):
        replies = [b"<html>", (404, b"{}"), b"", ConnectionResetError(), TimeoutError(),
                   BadStatusLine("invalid"), b"[]", b"\xff", b'{"ok":1}', json.dumps(health()).encode()]
        closed = []

        def connect(host, port, timeout):
            self.assertEqual(host, "127.0.0.1")
            self.assertGreater(timeout, 0)
            conn = Mock()
            data = replies[port - 18765]
            if isinstance(data, Exception):
                conn.getresponse.side_effect = data
            else:
                status, body = data if isinstance(data, tuple) else (200, data)
                response = io.BytesIO(body)
                response.status = status
                conn.getresponse.return_value = response
            conn.close.side_effect = lambda: closed.append(port)
            return conn

        with patch.object(runner.pet, "HTTPConnection", side_effect=connect):
            self.assertEqual(runner.discover(None, None), (18774, SLOT))
        self.assertCountEqual(closed, range(18765, 18775))

    def test_fast_match_does_not_wait_for_stalled_probe(self):
        for slow in (18765, 18766):
            with self.subTest(slow=slow):
                started, release, finished = Event(), Event(), Event()

                def respond(port, route):
                    if port == slow:
                        started.set()
                        release.wait(3)
                        finished.set()
                        raise TimeoutError
                    if port == 18774:
                        self.assertTrue(started.wait(1))
                        return health()
                    raise ConnectionRefusedError

                with patch.object(runner.pet, "request", side_effect=respond), ThreadPoolExecutor(1) as pool:
                    scan = pool.submit(runner.discover, None, None)
                    try:
                        self.assertTrue(started.wait(1))
                        self.assertEqual(scan.result(timeout=1), (18774, SLOT))
                    finally:
                        release.set()
                        self.assertTrue(finished.wait(1))

    def test_invalid_identity_protocol_or_slot_cannot_shadow_bridge(self):
        missing = health()
        del missing["sessionId"]
        invalid = [missing, health(sessionId=[]), health(sessionId=" "), health(protocolVersion=0),
                   health(schemaVersion=True), health(writeSlot=SLOT, activeSaveSlot="Save1"),
                   health(activeSaveSlot=None), health(activeSaveSlot="Save03"),
                   dict(ok=True, activeSaveSlot=SLOT)]
        for value in invalid[:-1] + [health(httpPort=18900), health(protocolVersion="1")]:
            with self.subTest(value=value), patch.object(runner.pet, "request", return_value=value):
                self.assertIsNone(runner.detect_slot(18765)[1])
        with patch.object(runner.pet, "request", side_effect=lambda p, r: (invalid + [health()])[p - 18765]):
            self.assertEqual(runner.discover(None, None), (18774, SLOT))

    def test_legacy_snapshot_requires_matching_session_and_index(self):
        for write in (SLOT, None):
            legacy = dict(ok=True, sessionId=SESSION, writeSlot=write, humanControl=True, actionInFlight=False)
            world = dict(sessionId=SESSION, activeSaveSlot=dict(slotName=SLOT, index=2))
            switched = dict(world, activeSaveSlot=dict(slotName="Save2", index=1))
            for snapshot in (world, switched, dict(world, sessionId="other"), dict(world, ok=False), TimeoutError(),
                             dict(world, activeSaveSlot=dict(slotName=SLOT)),
                             dict(world, activeSaveSlot=dict(slotName=SLOT, index=True)),
                             dict(world, activeSaveSlot=dict(slotName=SLOT, index=1))):
                expected = SLOT if snapshot == world else "Save2" if snapshot == switched and not write else None
                with self.subTest(write=write, snapshot=snapshot), patch.object(
                        runner.pet, "request", side_effect=[legacy, snapshot]) as request:
                    self.assertEqual(runner.detect_slot(39001), (True, expected))
                    self.assertEqual(request.call_args.args, (39001, "/world-snapshot"))
            for action in ("take", "question"):
                with patch.object(runner.pet, "request", side_effect=[
                        dict(legacy, humanControl=action == "question"), switched]), self.assertRaises(ValueError):
                    runner.control(39001, SESSION, SLOT, "mcp", action)
        with patch.object(runner.pet, "request", return_value=health(activeSaveSlot=None)) as request:
            self.assertEqual(runner.detect_slot(18765), (True, None))
            request.assert_called_once_with(18765, "/health")

    def test_recheck_before_launch(self):
        for value in ([], health(sessionId=None), health(activeSaveSlot="Save2"), health(protocolVersion=0)):
            with self.subTest(value=value), patch.object(runner.pet, "request", return_value=value):
                with self.assertRaises(ValueError):
                    runner.launch(self.args())
                self.start.assert_not_called()

    @staticmethod
    def args():
        return SimpleNamespace(auto=True, host="mcp", model="auto", slot=SLOT, port=18765,
                               asset_dir=None, cues=None)

    def fake_child(self):
        child = self.start.return_value.__enter__.return_value
        child.poll.return_value = None
        child.stdout = ()
        return child

    def test_non_object_during_poll_ends_stream_safely(self):
        child = self.fake_child()
        with patch.object(runner.pet, "request", side_effect=[health(), []]):
            runner.launch(self.args())
        child.stdin.close.assert_called_once()
        self.assertEqual(child.stdin.write.call_count, 1)  # Declaration only.

    def test_offline_pauses_replies_then_same_scope_delivers_once(self):
        child = self.fake_child()
        chat = pet_chat.PetChat(SESSION, SLOT)
        buttons = runner.queue.Queue()
        state = health()
        ticks = iter(["lost", "resume", "idle", "stop"])

        def tick(_):
            phase = next(ticks)
            if phase == "lost":
                del state["humanControl"]
                chat.reply("waiting")
                buttons.put(dict(action="take"))
                buttons.put(dict(action="question", questionId="lost", question="stale"))
            elif phase == "resume":
                buttons.put(dict(action="resolve", commandId="offline"))
                state.update(humanControl=False)
            elif phase == "stop":
                state.update(sessionId="new")

        with patch.object(runner.queue, "Queue", return_value=buttons), patch.object(runner, "control") as control, \
                patch.object(runner.pet, "handle_resolution") as resolve, \
                patch.object(runner.pet, "request", side_effect=lambda *_: state.copy()), \
                patch.object(runner.pet.time, "sleep", side_effect=tick):
            runner.launch(self.args())
        sent = [json.loads(c.args[0]) for c in child.stdin.write.call_args_list]
        control.assert_not_called()
        resolve.assert_not_called()
        self.assertIn(dict(source="RESOLUTION_FAILED", commandId="offline"), sent)
        self.assertIn(dict(source="DELIVERY", questionId="lost", mode="failed"), sent)
        self.assertEqual([e.get("mode") or e.get("speech") for e in sent if e["source"] in ("PILOT", "AVATAR")],
                         ["agent", "offline", "agent", "waiting"])

    def test_rebind_replays_empty_step_after_unknown_cleared_while_on_other_save(self):
        for write in (SLOT, None):
            with self.subTest(write=write):
                args, child = self.args(), self.fake_child()
                child.stdin.write.reset_mock()
                journal = runner.ActionJournal(SESSION, SLOT)
                chat = pet_chat.PetChat(SESSION, SLOT)
                cid = "lost-" + str(write)
                self.assertTrue(journal.reserve(PendingUnknownCommand(cid, None, 1, "OUTCOME_UNKNOWN")))
                journal.report_failure(cid, {}, dict(errorCode="OUTCOME_UNKNOWN"), feedback_kind="unknown")
                state = health(humanControl=True, writeSlot=write)
                del state["activeSaveSlot"]
                world = dict(sessionId=SESSION, activeSaveSlot=dict(slotName=SLOT, index=2))
                phases = iter(("switch", "clear", "restore", "stop"))

                def tick(_):
                    phase = next(phases)
                    if phase == "switch":
                        world.update(activeSaveSlot=dict(slotName="Save2", index=1))
                        chat.reply("仅限原档")
                    elif phase == "clear":
                        self.assertTrue(journal.finish(cid))
                    elif phase == "restore":
                        world.update(activeSaveSlot=dict(slotName=SLOT, index=2))
                    else:
                        state.update(sessionId="end")

                def request(port, route):
                    return {"/health": state, "/world-snapshot": world}[route].copy()

                with patch.object(runner.pet, "request", side_effect=request), \
                        patch.object(runner.pet.time, "sleep", side_effect=tick):
                    runner.launch(args)
                sent = [json.loads(c.args[0]) for c in child.stdin.write.call_args_list]
                pilots = [i for i, e in enumerate(sent) if e["source"] == "PILOT"]
                self.assertEqual([sent[i]["mode"] for i in pilots], ["human", "offline", "human"])
                first, offline, back = pilots
                self.assertTrue(any(e.get("unknown") for e in sent[first:offline] if e["source"] == "STEP"))
                self.assertFalse(any(e["source"] == "STEP" for e in sent[offline:back]))
                self.assertEqual([e for e in sent[back:] if e["source"] == "STEP"], [{"source": "STEP"}])
                self.assertFalse(any(e["source"] == "AVATAR" for e in sent[:back]))
                reply, = [e for e in sent[back:] if e["source"] == "AVATAR"]
                self.assertEqual(reply["speech"], "仅限原档")
                chat.mark_displayed(chat.latest())

    def test_running_companion_stops_delivering_after_scope_change(self):
        for change in (dict(sessionId="b"*32), dict(activeSaveSlot="Save2"), dict(protocolVersion=0), dict(httpPort=18766)):
            # Each prior case intentionally leaves unread replies. A fresh launch
            # in the same scope would now correctly replay those before the switch.
            root = self.enterContext(tempfile.TemporaryDirectory())
            self.enterContext(patch.dict(os.environ, LOCALAPPDATA=root))
            state, sent = health(), []
            child = self.fake_child()
            chat = pet_chat.PetChat(SESSION, SLOT)
            cursor = chat.latest()

            def send(line):
                sent.append(json.loads(line))
                if sent[-1]["source"] == "STEP":
                    state.update(change)

            def tick(_):
                chat.reply("old scope")
                if len(chat.replies(cursor)) > 1:
                    state.update(sessionId="end")

            child.stdin.write.side_effect = send
            with self.subTest(change=change), patch.object(runner.pet, "request", side_effect=lambda *_: state.copy()), \
                    patch.object(runner.pet.time, "sleep", side_effect=tick):
                runner.launch(self.args())
                self.assertIn("STEP", [e["source"] for e in sent])
                self.assertNotIn("AVATAR", [e["source"] for e in sent])
                child.stdin.close.assert_called()

    def test_question_rechecks_active_slot_before_writing(self):
        for changed in (health(activeSaveSlot="Save2"), health(sessionId="b"*32), health(protocolVersion=0),
                        health(httpPort=18766)):
            with patch.object(runner.pet, "request", return_value=dict(changed, humanControl=True)):
                with self.assertRaises(ValueError):
                    runner.control(18765, SESSION, SLOT, "mcp", "question")

    def test_takeover_rechecks_slot_if_change_races_button(self):
        with patch.object(runner.pet, "request", return_value=health(activeSaveSlot="Save2")):
            with self.assertRaises(ValueError):
                runner.control(18765, SESSION, SLOT, "mcp", "take")
        self.assertFalse(list(pet_chat.path().parent.glob("*.hold")))


class ChatTests(OfflineCase):
    def test_text_limits_unicode_and_invalid_reply_rollback(self):
        chat = pet_chat.PetChat(SESSION, SLOT)
        text = "中文🐋\t\n" * 63 + "好" * 5
        mid = chat.ask("  " + text + " ")
        for invalid in ("", " \n\t　", "长"*321, "a"*100000, b"\xff", "\ud800", "\udfff",
                        "a\0b", "a\x1bb", "a\x07b", "a\x7fb", "a\x80b"):
            with self.subTest(invalid=repr(invalid)[:20]):
                with self.assertRaises(ValueError):
                    chat.ask(invalid)
                with self.assertRaises(ValueError):
                    chat.reply(invalid, mid)
                self.assertEqual(chat.pending(), [dict(id=mid, text=text)])
                self.assertEqual(chat.latest(), 0)
        chat.reply(text, mid)
        self.assertEqual(chat.replies(0)[0]["text"], text)

    def test_duplicate_and_foreign_pending_ids(self):
        chat = pet_chat.PetChat(SESSION, SLOT)
        mid = chat.ask("original")
        for other in (pet_chat.PetChat(SESSION, "Save2"), pet_chat.PetChat("b"*32, SLOT)):
            with self.assertRaises(ValueError):
                other.reply("wrong", mid)
            self.assertEqual(other.replies(0), [])
        self.assertEqual(chat.pending(), [dict(id=mid, text="original")])
        rid = chat.reply("first", mid, "wave", "happy")
        with self.assertRaises(ValueError):
            chat.reply("second", mid)
        self.assertEqual(chat.replies(0), [dict(id=rid, replyTo=mid, text="first",
                                                motion="wave", expression="happy")])

    def test_racing_replies_have_one_winner(self):
        chat = pet_chat.PetChat(SESSION, SLOT)
        mid = chat.ask("race")
        ready = Barrier(6, timeout=5)

        def answer(i):
            peer = pet_chat.PetChat(SESSION, SLOT)
            ready.wait()
            try:
                return peer.reply(str(i), mid)
            except ValueError as exc:
                self.assertIn("No matching pending", str(exc))

        with ThreadPoolExecutor(6) as pool:
            results = list(pool.map(answer, range(6)))
        self.assertEqual([r for r in results if r is not None], [chat.latest()])
        self.assertEqual(chat.pending(), [])
        self.assertEqual(len(chat.replies(0)), 1)

    def test_concurrent_writers_and_polling_across_pages(self):
        reader = pet_chat.PetChat(SESSION, SLOT)
        ready = Barrier(5, timeout=5)

        def write(i):
            chat = pet_chat.PetChat(SESSION, SLOT)
            ready.wait()
            for j in range(8):
                msg = f"{i}-{j}"
                chat.reply(msg, chat.ask(msg))

        rows = []
        with ThreadPoolExecutor(4) as pool:
            writers = [pool.submit(write, i) for i in range(4)]
            ready.wait()
            while True:
                done = all(f.done() for f in writers)
                page = reader.replies(rows[-1]["id"] if rows else 0)
                self.assertLessEqual(len(page), 16)
                if done and not page:
                    break
                rows.extend(page)
            for writer in writers:
                writer.result()
        self.assertEqual([r["id"] for r in rows], sorted({r["id"] for r in rows}))
        self.assertEqual(len({r["replyTo"] for r in rows}), 32)
        self.assertCountEqual([r["text"] for r in rows], [f"{i}-{j}" for i in range(4) for j in range(8)])
        self.assertEqual(reader.pending(), [])

    def test_missing_directory_read_only_failure_and_recovery(self):
        path = pet_chat.path()
        self.assertEqual(pet_chat.pending(SESSION, SLOT), [])
        self.assertFalse(path.parent.exists())
        with patch.object(type(path), "mkdir", side_effect=PermissionError):
            with self.assertRaises(PermissionError):
                pet_chat.PetChat(SESSION, SLOT)
        chat = pet_chat.PetChat(SESSION, SLOT)
        mid = chat.ask("keep")
        with patch.object(chat, "connect", side_effect=lambda: closing(
                sqlite3.connect(path.as_uri() + "?mode=ro", uri=True))):
            with self.assertRaisesRegex(sqlite3.OperationalError, "readonly"):
                chat.reply("fail", mid)
        self.assertEqual(chat.pending(), [dict(id=mid, text="keep")])
        chat.reply("retry", mid)

    def test_transient_lock_does_not_consume_question(self):
        chat = pet_chat.PetChat(SESSION, SLOT, timeout=0)
        mid = chat.ask("keep")
        with chat.connect() as lock:
            lock.execute("BEGIN EXCLUSIVE")
            for op in (chat.pending, chat.latest, lambda: chat.reply("busy", mid),
                       lambda: pet_chat.PetChat(SESSION, SLOT, timeout=0)):
                with self.assertRaisesRegex(sqlite3.OperationalError, "locked"):
                    op()
            lock.rollback()
        self.assertEqual(chat.pending(), [dict(id=mid, text="keep")])
        chat.reply("recovered", mid)
        self.assertEqual(len(chat.replies(0)), 1)

    def test_empty_legacy_questions_table_without_indexes_or_replies(self):
        path = pet_chat.path()
        path.parent.mkdir()
        with closing(sqlite3.connect(path)) as db:
            db.execute("CREATE TABLE questions(id TEXT PRIMARY KEY, sessionId TEXT, slot TEXT,"
                       "text TEXT, status TEXT DEFAULT 'pending', createdAt REAL)")
        chat = pet_chat.PetChat(SESSION, SLOT)
        ids = [chat.ask(str(i)) for i in range(5)]
        self.assertEqual([r["id"] for r in chat.pending()], ids[:4])
        chat.reply("answer", ids[0])
        self.assertEqual([r["id"] for r in chat.pending()], ids[1:])


if __name__ == "__main__":
    unittest.main()
