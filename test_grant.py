"""Offline contract tests using the same two HTTP paths as the shipped adapter."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import tempfile
from threading import Thread
import unittest
from unittest.mock import patch
import uuid

from bridge_client import GameBridgeClient
from bridge_control import transport


class Listener(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *args):
        pass

    def reply(self, status, body):
        data = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Length", str(len(data)))
        if self.server.close_health and self.path == "/health":
            self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        s = self.server
        if self.path == "/health":
            s.health_peers.append(self.client_address)
            return self.reply(200, s.health)
        if self.path == "/decision-snapshot":
            return self.reply(200, dict(state=dict(sessionId=s.health["sessionId"], sequence=2,
                                                   stateHash="H2", battleId="battle")))
        if self.path == "/world-snapshot":
            slot = s.health["writeSlot"]
            return self.reply(200, dict(sessionId=s.health["sessionId"], sequence=2, stateHash="H2",
                                        activeSaveSlot=dict(slotName=slot, index=int(slot[4:])-1)))
        result = s.history.get(self.path)
        self.reply(200 if result else 404, result or {})

    def do_POST(self):
        s = self.server
        key = self.headers.get("X-GameBridge-Control")
        s.keys.append(key)
        s.post_peers.append(self.client_address)
        raw = self.rfile.read(int(self.headers.get("Content-Length", 0)))
        if not key or key != s.token:
            return self.reply(403, dict(errorCode="PLAYER_GRANT_REQUIRED"))
        if self.path.startswith("/inspect-tooltip"):
            return self.reply(200, dict(ok=True))
        request = json.loads(raw)
        cid = request["commandId"]
        result = dict(commandId=cid, commandType=request["commandType"], protocolVersion=1,
                      ok=not s.unknown, status="OUTCOME_UNKNOWN" if s.unknown else "SUCCEEDED")
        from bridge_control.requests import build_authorized_request
        from bridge_control.settlement import _settlement_fingerprint
        req = build_authorized_request(request["commandType"], request["expectedBattleId"],
                                       request["expectedSequence"], request["expectedStateHash"], request["payload"])
        result["requestFingerprint"] = _settlement_fingerprint(req, journal=True)
        s.history["/result/" + cid] = result
        self.reply(200, result)


class GrantTransportTest(unittest.TestCase):
    def setUp(self):
        root = tempfile.TemporaryDirectory()
        self.addCleanup(root.cleanup)
        env = patch.dict(os.environ, LOCALAPPDATA=root.name)
        env.start()
        self.addCleanup(env.stop)
        self.folder = Path(root.name) / "ChronoArkGameBridge"
        self.folder.mkdir()

    def listen(self, port):
        try:
            server = ThreadingHTTPServer(("127.0.0.1", port), Listener)
        except OSError as exc:
            if port != 18765 or getattr(exc, "winerror", None) not in (10013, 10048):
                raise
            # Exercise the same grant protocol on a spare supported port while Unity owns the default.
            server = ThreadingHTTPServer(("127.0.0.1", 18774), Listener)
        if port == 18765:
            self.default_url = f"http://127.0.0.1:{server.server_port}"
        self.addCleanup(server.server_close)
        server.history, server.keys, server.unknown = {}, [], False
        server.health_peers, server.post_peers, server.close_health = [], [], False
        self.grant(server)
        Thread(target=server.serve_forever, args=(0.02,), daemon=True).start()
        self.addCleanup(server.shutdown)
        return server

    def grant(self, server, session=None, slot="Save3"):
        server.health = dict(ok=True, sessionId=session or uuid.uuid4().hex, writeSlot=slot,
                             grantId=uuid.uuid4().hex, httpPort=server.server_port, requiresPlayerGrant=True)
        server.token = uuid.uuid4().hex
        server.file = self.folder / f"control-{server.server_port}.key"
        server.file.write_text(json.dumps(dict(server.health, token=server.token)), encoding="ascii")

    def act(self, client, cid):
        return client.submit_world_action("camp_open", expected_sequence=1, expected_state_hash="H", command_id=cid)

    def test_connect_failure_has_no_reservation_but_read_timeout_locks(self):
        s = self.listen(18765)
        a, b = GameBridgeClient(self.default_url), GameBridgeClient(self.default_url)
        self.assertTrue(a.health()["ok"])
        with patch.object(transport.http.client.HTTPConnection, "connect", side_effect=ConnectionRefusedError):
            self.assertEqual(self.act(a, "offline")[1]["errorCode"], "TRANSPORT_NOT_SENT")
        self.assertFalse(a.governance.journal.used("offline"))
        self.assertFalse(a.governance.pending_unknown_command_ids)
        self.assertEqual(s.keys, [])
        self.assertTrue(self.act(b, "next")[1]["ok"])
        def timeout_after_dispatch(conn):
            self.assertEqual(conn.getresponse().status, 200)
            raise TimeoutError("timed out reading the response body")

        with patch.object(transport, "read_action", side_effect=timeout_after_dispatch):
            self.assertEqual(self.act(a, "timeout")[1]["status"], "OUTCOME_UNKNOWN")
        self.assertIn("/result/timeout", s.history)
        self.assertEqual(self.act(b, "blocked")[0], 403)
        self.assertEqual(b.governance.pending_unknown_command_ids, {"timeout"})

    def test_closed_health_socket_never_reconnects_with_credentials(self):
        s = self.listen(18765)
        s.close_health = True
        client = GameBridgeClient(self.default_url)
        self.assertEqual(self.act(client, "closed")[0], 403)
        self.assertEqual(client.inspect_tooltip(view="native")[0], 403)
        self.assertEqual(s.post_peers, [])
        s.close_health = False
        self.assertTrue(self.act(client, "closed")[1]["ok"])

    def test_history_ids_are_session_wide_but_locks_are_slot_local(self):
        s = self.listen(18765)
        a, b = GameBridgeClient(self.default_url), GameBridgeClient(self.default_url)
        self.assertTrue(self.act(a, "shared")[1]["ok"])
        self.grant(s, s.health["sessionId"], "Save2")
        self.assertEqual(self.act(b, "shared")[1]["errorCode"], "COMMAND_ID_ALREADY_USED")
        self.assertTrue(b.governance.journal.used("shared"))
        self.assertFalse(b.reconcile_world_pending("shared")[0])
        self.assertEqual(len(s.keys), 1)
        self.assertTrue(self.act(b, "fresh")[1]["ok"])
        s.unknown = True
        self.act(b, "pending")
        self.grant(s, s.health["sessionId"], "Save3")
        s.unknown = False
        self.assertEqual(self.act(a, "pending")[0], 403)
        self.assertTrue(self.act(a, "other")[1]["ok"])
        self.grant(s)
        self.assertTrue(self.act(b, "shared")[1]["ok"])

    def test_legacy_collision_cannot_clear_with_another_slots_receipt(self):
        s = self.listen(18765)
        a = GameBridgeClient(self.default_url)
        self.assertTrue(self.act(a, "same")[1]["ok"])
        self.grant(s, s.health["sessionId"], "Save2")
        s.unknown = True
        self.act(a, "pending")
        journal = a.governance.journal
        with journal.connection() as db:
            db.execute("UPDATE actions SET id=?, pending=replace(pending, ?, ?) WHERE id=?",
                       ("same", "pending", "same", "pending"))
        self.assertFalse(GameBridgeClient(self.default_url).reconcile_world_pending("same")[0])
        self.assertEqual(self.act(a, "blocked")[0], 403)

    def test_default_fallback_and_switch(self):
        default = self.listen(18765)
        fallback = self.listen(18766)
        for s in (default, fallback):
            client = GameBridgeClient(f"http://localhost:{s.server_port}")
            self.assertTrue(self.act(client, "first")[1]["ok"])
            self.assertTrue(self.act(client, "next")[1]["ok"])
            self.assertEqual(client.inspect_tooltip(view="native")[0], 200)
            self.assertEqual(s.keys, [s.token]*3)
            self.assertEqual(s.post_peers, s.health_peers)
        wrong = default.file.read_text()
        fallback.file.write_text(wrong)
        self.assertEqual(client.inspect_tooltip(view="native")[0], 403)
        self.assertIsNone(fallback.keys[-1])
        self.grant(fallback)
        self.assertEqual(self.act(client, "rotated")[0], 200)
        self.assertEqual(fallback.keys[-1], fallback.token)
        fallback.token = None
        self.assertEqual(self.act(client, "revoked")[0], 403)
        fallback.file.unlink()
        self.assertEqual(client.inspect_tooltip(view="native")[0], 403)
        self.assertIsNone(fallback.keys[-1])

    def test_unrelated_port_host_and_stale_instance(self):
        s = self.listen(18767)
        s.file.unlink()
        for port in (18765, 18766):
            (self.folder / f"control-{port}.key").write_text(json.dumps(dict(s.health, httpPort=port, token=s.token)))
        client = GameBridgeClient("http://127.0.0.1:18767")
        self.assertEqual(self.act(client, "denied")[0], 403)
        self.assertEqual(s.keys, [None])
        self.grant(s)
        for host in ("example.org", "127.0.0.1.example.org", "localhost@remote", "127.0.0.2"):
            self.assertIsNone(transport.grant_for(f"http://{host}:18767"))
        for field in ("sessionId", "writeSlot", "grantId", "httpPort"):
            with patch.dict(s.health, {field: "other"}):
                self.assertEqual(client.inspect_tooltip(view="native")[0], 403)
                self.assertIsNone(s.keys[-1])
                self.assertEqual(self.act(client, "blocked")[0], 403)
        s.file.write_text("a"*32)
        self.assertIsNone(transport.local_grant("localhost", 18767))

    def test_second_client_reconciles_original_then_both_can_write(self):
        s = self.listen(18765)
        a = GameBridgeClient(self.default_url)
        s.unknown = True
        self.assertEqual(self.act(a, "original")[1]["status"], "OUTCOME_UNKNOWN")
        b = GameBridgeClient(self.default_url)
        for client in (a, b):
            self.assertEqual(self.act(client, "blocked")[0], 403)
            self.assertEqual(client.governance.pending_unknown_command_ids, {"original"})
            self.assertEqual(client.get_result("original")[0], 200)
            self.assertEqual(client.world_snapshot_checked()[0], 200)
        self.assertEqual(len(s.keys), 1)
        self.assertFalse(b.reconcile_world_pending("original")[0])
        rec = s.history["/result/original"]
        rec.update(ok=True, status="SUCCEEDED", commandId="wrong")
        self.assertFalse(b.reconcile_world_pending("original")[0])
        rec.update(commandId="original", commandType="another_action")
        self.assertFalse(b.reconcile_world_pending("original")[0])
        rec.update(commandType="camp_open", worldSnapshot={"sessionId": "wrong"})
        self.assertFalse(b.reconcile_world_pending("original")[0])
        rec.update(worldSnapshot=dict(sessionId=s.health["sessionId"], activeSaveSlot=dict(slotName="Save1", index=0)))
        self.assertFalse(b.reconcile_world_pending("original")[0])
        rec.pop("worldSnapshot")
        self.assertTrue(GameBridgeClient(self.default_url).reconcile_world_pending("original")[0])
        s.unknown = False
        self.assertTrue(self.act(b, "next")[1]["ok"])
        self.assertTrue(self.act(a, "again")[1]["ok"])
        self.assertEqual(self.act(a, "original")[0], 403)

    def test_session_and_slot_scope_survive_regrant(self):
        s = self.listen(18765)
        session = s.health["sessionId"]
        a = GameBridgeClient(self.default_url)
        s.unknown = True
        self.act(a, "unknown")
        s.unknown = False
        self.grant(s, session, "Save2")
        self.assertTrue(self.act(a, "other-slot")[1]["ok"])
        self.grant(s)
        self.assertTrue(self.act(a, "other-session")[1]["ok"])
        self.grant(s, session)
        self.assertEqual(self.act(a, "still-blocked")[0], 403)
        self.assertEqual(a.governance.pending_unknown_command_ids, {"unknown"})

    def test_battle_recovery_requires_original_battle(self):
        s = self.listen(18766)
        url = "http://127.0.0.1:18766"
        s.unknown = True
        GameBridgeClient(url).submit_action("end_turn", "battle", 1, "H", command_id="turn")
        b = GameBridgeClient(url)
        b.health()
        self.assertEqual(b.governance.get_pending_unknown("turn").expected_battle_id, "battle")
        rec = s.history["/result/turn"]
        rec.update(ok=False, status="REJECTED", errorCode="NOT_READY", requestFingerprint="wrong")
        self.assertFalse(b.reconcile_pending("turn")[0])
        rec["requestFingerprint"] = b.governance.get_pending_unknown("turn").request_fingerprint
        other = dict(battleId="other", sequence=2, stateHash="H2", sessionId=s.health["sessionId"])
        with patch.object(b, "decision_snapshot_checked", return_value=(200, dict(state=other))):
            self.assertFalse(b.reconcile_pending("turn")[0])
        self.assertTrue(b.reconcile_pending("turn")[0])
        s.unknown = False
        self.assertTrue(self.act(b, "next")[1]["ok"])

    def test_second_writer_wins_between_evaluation_and_send(self):
        s = self.listen(18765)
        s.unknown = True
        a = GameBridgeClient(self.default_url)
        b = GameBridgeClient(self.default_url)
        a._before_send_hook = lambda: self.act(b, "winner")
        self.assertEqual(self.act(a, "loser")[0], 403)
        self.assertEqual(a.governance.pending_unknown_command_ids, {"winner"})
        self.assertEqual(list(s.history), ["/result/winner"])

    def test_process_loss_after_send_before_classification(self):
        s = self.listen(18765)
        a = GameBridgeClient(self.default_url)
        a._before_complete_hook = lambda: self.fail("crash")
        with self.assertRaisesRegex(AssertionError, "crash"):
            self.act(a, "interrupted")
        b = GameBridgeClient(self.default_url)
        self.assertEqual(self.act(b, "blocked")[0], 403)
        self.assertTrue(b.reconcile_world_pending("interrupted")[0])
        self.assertTrue(self.act(b, "next")[1]["ok"])
        self.assertEqual(len(s.keys), 2)
