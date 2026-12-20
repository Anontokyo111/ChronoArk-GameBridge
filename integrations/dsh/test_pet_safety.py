"""Offline pipe, operator and publication checks. Never launch the companion."""
from contextlib import ExitStack
import asyncio
import queue
import stat
import threading
import time
from types import SimpleNamespace
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch
from uuid import uuid4

from bridge_control.journal import ActionJournal, RESOLUTIONS
from bridge_control.requests import PendingUnknownCommand
from integrations.dsh import configure, desktop_pet as pet
from tools import resolve_unknown as operator

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
HIDDEN = getattr(subprocess, "CREATE_NO_WINDOW", 0)

HOST = r"""
import assert from 'node:assert/strict'
import cp from 'node:child_process'
import {syncBuiltinESMExports} from 'node:module'
const children = [], warnings = [], tools = new Map()
const spawn = cp.spawn
cp.spawn = (...args) => {
    assert.equal(args[2].windowsHide, true)
    const child = spawn(...args)
    children.push(child)
    return child
}
syncBuiltinESMExports()
const {apply} = await import('./index.mjs')
let stop
const ctx = {
    effect(fn) {stop = fn()},
    logger: {warn: message => warnings.push(message)},
    tools: {register(tool) {
        assert.ok(!tools.has(tool.name))
        tools.set(tool.name, tool)
        return () => tools.delete(tool.name)
    }}
}
const config = {python:process.argv[1], requestTimeoutMs:8000}
const call = () => tools.get('bridge_health').execute({}, {agent:{id:'owner'}})
"""

REJECT = """
await apply(ctx, config)
try {
    await Promise.all([call(), call()].map(p => assert.rejects(p, /original receipts/)))
    await assert.rejects(call(), /original receipts/)
    assert.equal(children.length, 1)
    assert.equal(children[0].killed, true)
    assert.deepEqual(warnings, [])  // Must not depend on the request timeout.
} finally {stop()}
"""


class Isolated(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.enterContext(patch.dict(os.environ, LOCALAPPDATA=str(self.root), PYTHONDONTWRITEBYTECODE="1"))


class WorkerPipe(Isolated):
    def host(self, worker, script, *, legacy=False):
        (self.root / "index.mjs").write_bytes((HERE / "index.mjs").read_bytes())
        if not legacy:
            (self.root / "tools.json").write_bytes((HERE / "tools.json").read_bytes())
        (self.root / "worker.py").write_text(
            "import json, os, sys, time\nreq = json.loads(input())\n" + worker + "\nsys.stdin.read()\n",
            encoding="utf8")
        result = subprocess.run(["node", "--input-type=module", "-e", HOST + script, sys.executable],
                                cwd=self.root, env=dict(os.environ, PYTHONIOENCODING="ascii"),
                                capture_output=True, timeout=15, creationflags=HIDDEN)
        self.assertEqual(result.returncode, 0, result.stderr.decode("utf8", "replace"))

    def test_host_survives_malformed_error_and_rejects_all_pending(self):
        self.host("""input()
print(json.dumps({"id":req["id"], "error":{"toString":None}}))""", REJECT)

    def test_no_newline_byte_limit(self):
        # Fewer than 4M characters, more than 4 MiB. Keep stdout open.
        self.host("""input()
sys.stdout.buffer.write("界".encode() * 1600000)""", REJECT)

    def test_bad_frame_shape_or_encoding(self):
        for reply in [dict(id="1", value={}), dict(id=1), dict(id=1, value=None),
                      dict(id=1, value={}, error="both"), dict(id=1, value=[]), dict(id=99, value={})]:
            with self.subTest(reply=reply):
                self.host(f"input()\nprint(json.dumps({reply!r}))", REJECT)
        self.host(r"""input()
sys.stdout.buffer.write(b'{"id":1,"value":{"bad":"\xff"}}\n')""", REJECT)

    def test_utf8_environment_fragmentation_and_valid_error(self):
        self.host(r"""
assert "PYTHONIOENCODING" not in os.environ
assert sys.flags.utf8_mode and sys.stdout.encoding.lower() == "utf-8"
second=json.loads(input())
text = "测" * 20000
first = json.dumps(dict(id=req["id"], value={"text":text}),ensure_ascii=False).encode()
split = first.index("测".encode())+1
sys.stdout.buffer.write(first[:split])
time.sleep(.03)
sys.stdout.buffer.write(first[split:] + b"\r\n" + json.dumps(dict(id=second["id"],error="expected")).encode() + b"\n")
third=json.loads(input())
print(json.dumps(dict(id=third["id"],value={"ok":True})))
""", """
await apply(ctx, config)
try {
    assert.equal(children.length, 0)
    const [first] = await Promise.all([call(), assert.rejects(call(), /expected/)])
    assert.equal(first.text, '测'.repeat(20000))
    assert.deepEqual(await call(), {ok:true})
    assert.equal(process.env.PYTHONIOENCODING, 'ascii')
    assert.equal(children.length, 1)
} finally {stop()}
""")

    def test_registration_rollback_and_legacy_worker_shutdown(self):
        self.host("""
definitions = [dict(name="bridge_"+n, description=n, parameters={"type":"object"})
               for n in ("one","two","taken")]
print(json.dumps(dict(id=req["id"],value=definitions)))
""", """
const removed = []
tools.set('bridge_taken','old')
const register = ctx.tools.register
ctx.tools.register = t => {
    const undo = register(t)
    return () => {removed.push(t.name); undo()}
}
await apply(ctx, config)
assert.deepEqual(removed,['bridge_two','bridge_one'])
assert.deepEqual([...tools], [['bridge_taken','old']])
assert.equal(children.length, 1)
assert.ok(children[0].killed)
assert.ok(warnings.some(w=>w.includes('registration failed')))
stop()
""", legacy=True)

    def test_static_registration_rollback_via_unregister(self):
        self.host("", """
ctx.tools.register = t => {
    if (tools.size) throw Error('duplicate')
    tools.set(t.name,t)
}
ctx.tools.unregister = name => tools.delete(name)
await apply(ctx, config)
assert.equal(tools.size, 0)
assert.equal(children.length, 0)
assert.ok(warnings.some(w=>w.includes('duplicate')))
stop()
""")

    def test_async_registration_rejection_disposes_handles(self):
        self.host("", """
ctx.tools.register = async t => {
    if (tools.size) throw Error('duplicate')
    tools.set(t.name,t)
    return {dispose:()=>tools.delete(t.name)}
}
await apply(ctx, config)
assert.equal(tools.size, 0)
assert.ok(warnings.some(w=>w.includes('duplicate')))
stop()
""")

    def test_async_event_write_exception_closes_channel(self):
        self.host("""
import time
print(json.dumps(dict(event="generation",generation="g")))
print(json.dumps(dict(event="question",requestId="q",question="?",agent="owner",session="s",
                      generation="g",questionId="q",expiresAt=int(time.time()*1000)+5000)))
""", """
ctx.sessionController = {prompt:async () => {
    children[0].stdin.write = () => {throw Error('closed')}
    return {accepted:true}
}}
await apply(ctx, {...config,desktop:true})
try {
    await assert.rejects(call(), /original receipts/)
    assert.equal(children[0].killed,true)
    assert.deepEqual(warnings,[])
} finally {stop()}
""")


class OperatorHolds(Isolated):
    def setUp(self):
        super().setUp()
        self.journal = ActionJournal("s", "Save3")
        self.path = self.journal.path.parent / "human-s.hold"

    def test_recovery_archives_only_and_requires_fresh_confirmation(self):
        dead = subprocess.run([sys.executable, "-B", "-c", "import os;print(os.getpid())"],
                              capture_output=True, check=True, timeout=10, creationflags=HIDDEN)
        token = f"operator:{int(dead.stdout)}:{uuid4().hex}".encode()
        self.path.write_bytes(token)
        record = PendingUnknownCommand("cmd", None, 1, "OUTCOME_UNKNOWN", "play_card",
                                       session_id="s", grant_slot="Save3", request_fingerprint="a"*64)
        self.assertTrue(self.journal.reserve(record))
        client = Mock()
        client.health.side_effect = lambda: dict(ok=True, actionInFlight=False, sessionId="s", writeSlot="Save3",
                                                 inBattle=False, grantId="g", humanControl=self.path.exists())
        client.get_result.return_value = 200, dict(ok=False, commandId="cmd", commandType="play_card",
                                                   requestFingerprint="a"*64, status="OUTCOME_UNKNOWN")
        client.world_snapshot.return_value = dict(sessionId="s", stateHash="verified",
                                                  activeSaveSlot=dict(slotName="Save3", index=2))
        args = client, "s", "Save3", "cmd", RESOLUTIONS[0]
        with self.assertRaisesRegex(ValueError, "archived"):
            operator.resolve_unknown(*args)
        self.assertFalse(self.path.exists())
        self.assertEqual([p.read_bytes() for p in self.path.parent.glob("*.hold.orphan-*")], [token])
        client.world_snapshot.assert_not_called()
        self.assertEqual(self.journal.pending(), {"cmd": record})
        self.assertIsNone(self.journal.resolution())
        self.assertEqual(operator.resolve_unknown(*args)["status"], "HUMAN_RESOLVED")
        self.assertFalse(self.path.exists())

    def test_post_commit_orphan_needs_no_pending_row_and_cannot_change_resolution(self):
        record = PendingUnknownCommand("cmd", None, 1, "OUTCOME_UNKNOWN", "play_card",
                                       session_id="s", grant_slot="Save3", request_fingerprint="b"*64)
        self.assertTrue(self.journal.reserve(record))
        decision = self.journal.record_human_resolution(record, RESOLUTIONS[0], "observed")
        self.path.write_bytes(f"operator:12345:{uuid4().hex}".encode())
        client = Mock()
        client.health.return_value = dict(ok=True, actionInFlight=False, sessionId="s", writeSlot="Save3",
                                          inBattle=False, grantId="g", humanControl=True)
        with patch.object(operator, "_pid_gone", return_value=True), self.assertRaisesRegex(ValueError, "archived"):
            operator.resolve_unknown(client, "s", "Save3", "cmd", RESOLUTIONS[1])
        self.assertFalse(self.path.exists())
        self.assertEqual(self.journal.resolution(), decision)
        client.get_result.assert_not_called()

    def test_failed_audit_keeps_hold(self):
        token = f"operator:12345:{uuid4().hex}".encode()
        self.path.write_bytes(token)
        with patch.object(operator, "_pid_gone", return_value=True), patch.object(os, "fsync", side_effect=OSError), \
                self.assertRaises(OSError), operator._operator_hold(self.path):
            self.fail("no audit copy")
        self.assertEqual(self.path.read_bytes(), token)

    def test_live_legacy_and_invalid_owners_fail_closed(self):
        with operator._operator_hold(self.path) as temporary:
            self.assertTrue(temporary)
            token = self.path.read_bytes()
            self.assertRegex(token, rb"^operator:%d:[0-9a-f]{32}$" % os.getpid())
            self.assertFalse(operator._pid_gone(os.getpid()))
        for marker in [token, b"operator:"+uuid4().hex.encode(), b"operator:99999999:invalid",
                       b"operator:0:"+uuid4().hex.encode()]:
            with self.subTest(marker=marker):
                self.path.write_bytes(marker)
                os.utime(self.path, (1, 1))
                with self.assertRaises(ValueError), operator._operator_hold(self.path):
                    self.fail("operator collision")
                self.assertEqual(self.path.read_bytes(), marker)

    def test_old_player_holds_survive(self):
        for token in (b"player", b"dsh:owner", b"companion:codex:18765:Save3"):
            self.path.write_bytes(token)
            os.utime(self.path, (1, 1))
            with operator._operator_hold(self.path) as temporary:
                self.assertFalse(temporary)
            self.assertEqual(self.path.read_bytes(), token)

    def test_marker_changed_after_pid_check(self):
        self.path.write_bytes(f"operator:9876543:{uuid4().hex}".encode())

        def replace(_):
            self.path.write_bytes(b"player")
            return True

        with patch.object(operator, "_pid_gone", replace), self.assertRaises(ValueError), \
                operator._operator_hold(self.path):
            self.fail("ownership changed")
        self.assertEqual(self.path.read_bytes(), b"player")
        self.assertFalse(list(self.path.parent.glob("*.orphan-*")))


class Bundle(Isolated):
    def setUp(self):
        super().setUp()
        self.client = self.root / "connect"
        for name in (".venv/Scripts/python.exe", "app/bridge_mcp.py"):
            path = self.client / name
            path.parent.mkdir(parents=True)
            path.touch()
        self.target = self.root / "DSH-Plugin"
        self.enterContext(patch.object(configure, "HERE", self.root))
        self.preflight = self.enterContext(patch.object(configure.subprocess, "run"))
        self.enterContext(patch("builtins.print"))
        configure.configure(self.client, "Save1")
        self.preflight.reset_mock()
        (self.target / "personal.txt").write_bytes(b"keep")
        (self.target / "index.mjs").write_bytes(b'export * from "file:///previous/index.mjs"\n')
        package = self.target / "package.json"
        package.write_text(json.dumps(dict(json.loads(package.read_bytes()), version="0.1.0")), encoding="utf8")

    def contents(self):
        return {p.name: p.read_bytes() for p in self.target.iterdir()}

    def test_read_only_default_explicit_and_pet_only_never_grant_play(self):
        def config():
            return json.loads(self.contents()["cordis.patch.yml"])[0]["insert"][0]["config"]

        with patch("builtins.input", side_effect=AssertionError("unexpected play prompt")):
            configure.configure(self.client)
            self.assertIsNone(config()["playSlot"])
            self.assertIsNone(config()["petSlot"])
            for flags, expected in (([], None), (["--read-only"], None), (["--read-only", "--slot", "Save2"], "Save2"),
                                    (["--pet-slot", "Save3"], "Save3"), (["--read-only", "--pet-slot", "Save2"], "Save2")):
                configure.main(["--client", str(self.client), "--port", "19101", *flags])
                self.assertIsNone(config()["playSlot"])
                self.assertEqual(config()["petSlot"], expected)
                cmd = self.preflight.call_args.args[0]
                self.assertEqual(cmd[1:7], ["-I", "-B", "-X", "utf8", "-u", self.root / "worker.py"])
                self.assertNotIn("--play-slot", cmd)
                self.assertEqual(cmd[-1], "--preflight")
                self.assertEqual(self.preflight.call_args.kwargs["env"]["GB_CONNECT_APP"], config()["clientApp"])
                self.assertEqual(cmd[cmd.index("--port")+1], "19101")
                if expected:
                    self.assertEqual(cmd[cmd.index("--pet-slot")+1], expected)
        configure.configure(self.client, "Save3")
        self.assertEqual((config()["playSlot"], config()["petSlot"]), ("Save3", "Save3"))
        self.assertIn("--play-slot", self.preflight.call_args.args[0])
        with self.assertRaises(ValueError):
            configure.configure(self.client, "Save3", pet_slot="Save1")

    def test_junction_target_never_replaces_a_real_managed_bundle(self):
        before = self.contents()
        external = self.root / "unrelated"
        self.target.rename(external)
        if os.name == "nt":
            import _winapi
            _winapi.CreateJunction(str(external), str(self.target))
        else:
            self.target.symlink_to(external, target_is_directory=True)
        with self.assertRaisesRegex(ValueError, "重解析"):
            configure.configure(self.client, "Save2")
        self.assertEqual({p.name: p.read_bytes() for p in external.iterdir()}, before)

    def test_foreign_identity_and_reparse_points_are_never_overwritten(self):
        original = Path.lstat
        before = self.contents()
        for path in (self.target, *(self.target / name for name in before if name != "personal.txt")):
            def reparse(p):
                info = original(p)
                if p == path:
                    return SimpleNamespace(st_mode=info.st_mode, st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT)
                return info
            with self.subTest(path=path), patch.object(Path, "lstat", reparse), self.assertRaisesRegex(ValueError, "重解析"):
                configure.configure(self.client)
            self.assertEqual(self.contents(), before)
        for name, content in (("package.json", b'{"name":"another"}'), ("index.mjs", b"// custom"),
                              ("cordis.patch.yml", b'[{"insert":[{"id":"other"}]}]')):
            (self.target / name).write_bytes(content)
            changed = self.contents()
            with self.assertRaisesRegex(ValueError, "受管"):
                configure.configure(self.client)
            self.assertEqual(self.contents(), changed)
            (self.target / name).write_bytes(before[name])

    def test_double_lock_keeps_entire_previous_and_restores_other_files(self):
        before, replace, calls = self.contents(), os.replace, []

        def locked(src, dest):
            calls.append(dest.name)
            if len(calls) in (3, 4):
                raise PermissionError(f"locked {dest.name}")
            replace(src, dest)

        with patch.object(os, "replace", locked), self.assertRaisesRegex(RuntimeError, "回滚不完整") as error:
            configure.configure(self.client, "Save3")
        previous, = self.root.glob("*.previous")
        self.assertIn(str(previous), str(error.exception))
        self.assertIn("package.json", str(error.exception))
        self.assertEqual(calls, ["index.mjs", "package.json", "cordis.patch.yml", "package.json", "index.mjs"])
        self.assertEqual({p.name: p.read_bytes() for p in previous.iterdir()},
                         {n: data for n, data in before.items() if n != "personal.txt"})
        self.assertNotEqual(self.contents()["package.json"], before["package.json"])
        for name in ("index.mjs", "cordis.patch.yml", "personal.txt"):
            self.assertEqual(self.contents()[name], before[name])
        configure.configure(self.client)
        self.assertEqual((previous / "package.json").read_bytes(), before["package.json"])

    def test_port_validation_and_managed_publication(self):
        before = self.contents()
        for port in (-1, 0, 65536, True, "123", 1.5, None):
            with self.subTest(port=port), self.assertRaises(ValueError):
                configure.configure(self.client, "Save3", port)
        self.preflight.assert_not_called()
        self.assertEqual(self.contents(), before)
        for port in (1, 65535):
            configure.configure(self.client, "Save3", port)
            files = self.contents()
            self.assertEqual(files.keys(), before.keys())
            self.assertEqual(files["personal.txt"], before["personal.txt"])
            self.assertTrue(files["index.mjs"].startswith(b"export * from "))
            patch_data = json.loads(files["cordis.patch.yml"])[0]["insert"][0]
            self.assertEqual(json.loads(files["package.json"])["name"], patch_data["name"])
            self.assertEqual(json.loads(files["package.json"])["version"], configure.COMPANION_VERSION)
            self.assertEqual(patch_data["config"]["port"], port)

    def test_corrupt_stage_is_never_published(self):
        original = Path.write_text
        before = self.contents()

        def corrupt(path, text, **kwargs):
            return original(path, "{}" if path.name == "cordis.patch.yml" else text, **kwargs)

        with patch.object(Path, "write_text", corrupt), patch.object(os, "replace") as publish, \
                self.assertRaises(ValueError):
            configure.configure(self.client, "Save3")
        publish.assert_not_called()
        self.assertEqual(self.contents(), before)
        self.assertFalse(list(self.root.glob(".dsh-*")))

    def test_replace_failure_rolls_back_earlier_files(self):
        before = self.contents()
        original = os.replace

        def replace(source, target):
            self.assertNotEqual(source.parent, self.target)
            if target.name == "cordis.patch.yml":
                raise PermissionError("locked")
            original(source, target)

        with patch.object(os, "replace", replace), self.assertRaises(PermissionError):
            configure.configure(self.client, "Save3")
        self.assertEqual(self.contents(), before)
        self.assertFalse(list(self.root.glob(".dsh-*")))


class DesktopAdapter(Isolated):
    @unittest.skipUnless(os.name == "nt", "Requires Framework csc and WPF assemblies")
    def test_python_step_cards_parse_in_desktop_pet_without_window(self):
        from bridge_control.feedback import receipt_help
        from tools.package_companion import PET

        journal = ActionJournal("s", "Save3")
        cards = []
        partial = "REWARD_PARTIAL_INVENTORY_FULL"
        context = dict(summary="奖励 · 一键领取", commandType="reward_claim_all")
        for code, result in (
            (partial, dict(ok=True, status="SUCCEEDED", verification=dict(evidenceType=partial, effectObserved=True))),
            ("HUMAN_CONTROL", dict(ok=False, status="REJECTED", errorCode="HUMAN_CONTROL")),
            ("CANCELLED_BEFORE_SEND", dict(ok=False, status="REJECTED", errorCode="CANCELLED_BEFORE_SEND")),
            ("OUTCOME_UNKNOWN", dict(ok=False, status="OUTCOME_UNKNOWN")),
        ):
            cid = "cmd-" + str(len(cards))
            feedback = receipt_help(result, "AUTONOMOUS", cid, context["commandType"],
                                    verified_rejection=code == "HUMAN_CONTROL")
            journal.report_failure(cid, context, result, feedback_kind=feedback["kind"])
            card = pet.step_card(journal, dict(ok=True, sessionId="s"))
            self.assertEqual(card["errorCode"], code)
            self.assertEqual(card["autoShow"], code == "OUTCOME_UNKNOWN")
            self.assertEqual(card["unknown"], code == "OUTCOME_UNKNOWN")
            cards.append(card)

        # Use the shipping parser and presentation policy, without running DesktopPet.Main.
        probe = self.root / "StepProbe.cs"
        probe.write_text(r"""
using System;
using System.IO;
using System.Web.Script.Serialization;
class StepProbe {
    static int Main(){
        Console.OutputEncoding=new System.Text.UTF8Encoding(false);
        var json=new JavaScriptSerializer{MaxJsonLength=65536,RecursionLimit=8};
        string line;
        while((line=Console.ReadLine())!=null){
            try{
                var step=(DesktopPet.StepCue)DesktopPet.ParseCue(json,line);
                Console.WriteLine(json.Serialize(new {
                    step.playerMessage,step.nextStep,display=DesktopPet.DisplayFor(step).ToString(),
                    details=DesktopPet.StepDetails(step,false)
                }));
            }catch(InvalidDataException){Console.WriteLine("null");}
        }
        return 0;
    }
}
""", encoding="utf8")
        fw = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"
        refs = ["/r:" + str(fw / "WPF" / (lib + ".dll")) for lib in
                ("PresentationFramework", "PresentationCore", "WindowsBase")]
        exe = self.root / "StepProbe.exe"
        sources = [HERE / name for name in PET if name.endswith(".cs")]
        subprocess.run([fw / "csc.exe", "/nologo", "/main:StepProbe", "/codepage:65001", "/out:" + str(exe),
                        "/r:System.Xaml.dll", "/r:System.Web.Extensions.dll", *refs, *sources, probe],
                       check=True, cwd=self.root, creationflags=HIDDEN)
        invalid = [dict(cards[0], extra=True), dict(cards[0], nextStep={}), dict(cards[0], playerMessage=1),
                   dict(source="AVATAR", playerMessage="wrong channel")]
        frames = cards + [dict(cards[0], unknown=True), dict(cards[0], autoShow=True), dict(source="STEP")] + invalid
        result = subprocess.run([exe], cwd=self.root, capture_output=True, timeout=10, creationflags=HIDDEN,
                                input="".join(json.dumps(c) + "\n" for c in frames).encode())
        self.assertEqual(result.returncode, 0, result.stderr)
        parsed = [json.loads(line) for line in result.stdout.splitlines()]
        self.assertEqual(len(parsed), len(frames))
        for card, row, display in zip(cards, parsed, ("Notice", "Silent", "Silent", "Help")):
            self.assertEqual(row["display"], display)
            self.assertTrue(row["details"].startswith(card["playerMessage"]))
            for field in ("playerMessage", "nextStep"):
                self.assertEqual(row[field], card[field])
                self.assertIn(card[field], row["details"])
            self.assertIn(card["commandId"], row["details"])
        self.assertEqual((parsed[4]["display"], parsed[5]["display"]), ("Help", "Notice"))
        self.assertIsNotNone(parsed[6])
        self.assertEqual(parsed[7:], [None] * len(invalid))

    def test_takeover_is_silent_but_pending_and_reconciliation_always_alert(self):
        j = ActionJournal("s", "Save3")
        for code in ("HUMAN_CONTROL", "CANCELLED_BEFORE_SEND", "INVENTORY_FULL",
                     "OUTCOME_UNKNOWN", "RECONCILIATION_REQUIRED"):
            j.report_failure("id", {}, dict(errorCode=code))
            card = pet.step_card(j, dict(humanControl=True))
            self.assertEqual(card["autoShow"], code not in ("HUMAN_CONTROL", "CANCELLED_BEFORE_SEND"))
            self.assertEqual(card["unknown"], code in ("OUTCOME_UNKNOWN", "RECONCILIATION_REQUIRED"))
        self.assertTrue(j.reserve(PendingUnknownCommand("pending", None, 1, "OUTCOME_UNKNOWN", "camp_open")))
        j.report_failure("pending", {}, dict(errorCode="HUMAN_CONTROL"))
        card = pet.step_card(j, dict(humanControl=True))
        self.assertTrue(card["unknown"] and card["autoShow"])

    def test_original_receipt_required_before_enabling_decisions(self):
        j = ActionJournal("s", "Save3")
        with patch("bridge_control.journal.time.time", return_value=100):
            j.reserve(PendingUnknownCommand("lost", None, 1, "OUTCOME_UNKNOWN", "camp_open",
                                            request_fingerprint="a"*64))
        h = dict(ok=True, sessionId="s", writeSlot="Save3", grantId="g", actionInFlight=False,
                 inBattle=False, humanControl=True)
        client = Mock()
        client.get_result.return_value = 404, {}
        card = pet.step_card(j, h, client=client)
        self.assertTrue(card["unknown"] and card["autoShow"])
        self.assertFalse(card["canResolve"])
        for text in ("查不到", "禁止重发", "对账"):
            self.assertIn(text, card["resolutionHint"])
        client.world_snapshot.assert_not_called()
        receipt = dict(ok=False, commandId="lost", commandType="camp_open", status="OUTCOME_UNKNOWN",
                       requestFingerprint="a"*64)
        client.world_snapshot.return_value = dict(sessionId="s", activeSaveSlot=dict(slotName="Save3", index=2),
                                                  stateHash="visible")
        for code, changes in [(409, {}), (200, dict(ok=True)), (200, dict(commandType="other")),
                              (200, dict(commandId="other")), (200, dict(requestFingerprint="b"*64)),
                              (200, dict(writeSlot="Save2")), (200, dict(sessionId="other")),
                              (200, dict(status="REJECTED")), (200, dict(worldSnapshot=dict(sessionId="s")))]:
            client.get_result.return_value = code, dict(receipt, **changes)
            self.assertFalse(pet.step_card(j, h, client=client)["canResolve"])
        for code in (200, 504):
            client.get_result.return_value = code, receipt
            self.assertTrue(pet.step_card(j, h, client=client)["canResolve"])
        client.world_snapshot.return_value["activeSaveSlot"]["index"] = 1
        self.assertFalse(pet.step_card(j, h, client=client)["canResolve"])
        self.assertIn("lost", j.pending())
        self.assertIsNone(j.resolution("lost"))

    def test_missing_or_ambiguous_grant_is_read_only(self):
        for health in ({}, dict(writeSlot="Save3"), dict(requiresPlayerGrant=None, writeSlot="Save3"),
                       dict(requiresPlayerGrant=0), dict(requiresPlayerGrant="false", writeSlot="Save3"),
                       dict(requiresPlayerGrant=True, writeSlot="Save1")):
            with self.subTest(health=health):
                self.assertFalse(pet.granted(health, "Save3"))
        self.assertTrue(pet.granted(dict(requiresPlayerGrant=False), "Save3"))
        self.assertTrue(pet.granted(dict(requiresPlayerGrant=True, writeSlot="Save3"), "Save3"))
        self.assertFalse(pet.granted(dict(requiresPlayerGrant=False), None))
        health = dict(ok=True, sessionId="s", humanControl=False, writeSlot="Save3")
        with patch.object(pet, "request", return_value=health):
            self.assertEqual(next(pet.agent("s", "Save3", lambda: True))["slot"], "")

    def test_failed_compiler_cannot_publish_partial_output(self):
        def fail(args, **kwargs):
            output = Path(next(arg[5:] for arg in args if str(arg).startswith("/out:")))
            output.write_bytes(b"incomplete")
            raise subprocess.CalledProcessError(1, args)

        with patch.object(pet, "CACHE", self.root), patch.dict(os.environ, WINDIR=str(self.root)), \
                patch.object(pet.subprocess, "run", fail), self.assertRaises(subprocess.CalledProcessError):
            pet.build(pet.HERE)
        self.assertFalse(list(self.root.rglob("*.exe")))

    def test_two_first_builds_compile_once_without_running_any_binary(self):
        # Both processes see a cache miss before either may enter the real lock.
        script = """
import os, sys, time
from pathlib import Path
from integrations.dsh import desktop_pet as pet
pet.CACHE = root = Path(sys.argv[1])
compile_once = pet._compile
def barrier(exe, resources, sources):
    (root / ("ready-"+str(os.getpid()))).touch()
    deadline = time.monotonic()+5
    while len(list(root.glob("ready-*"))) < 2:
        if time.monotonic()>deadline: raise TimeoutError()
        time.sleep(.01)
    compile_once(exe, resources, sources)
def compiler(args, **kwargs):
    output = Path(next(arg[5:] for arg in args if str(arg).startswith("/out:")))
    assert output.parent != root
    with (root/"calls").open("ab") as f: f.write(b"x")
    output.write_bytes(b"partial")
    time.sleep(.2)
    assert not (root/output.name).exists()
    output.write_bytes(b"complete")
pet._compile = barrier
pet.subprocess.run = compiler
exe, = pet.build(pet.HERE)
assert exe.read_bytes() == b"complete"
"""
        with ExitStack() as stack:
            children = [stack.enter_context(subprocess.Popen(
                [sys.executable, "-B", "-X", "utf8", "-c", script, self.root], cwd=ROOT,
                env=dict(os.environ, WINDIR=str(self.root)), creationflags=HIDDEN,
                stderr=subprocess.PIPE)) for _ in range(2)]
            for child in children:
                _, err = child.communicate(timeout=15)
                self.assertEqual(child.returncode, 0, err.decode("utf8", "replace"))
        self.assertEqual((self.root / "calls").read_bytes(), b"x")
        self.assertEqual([p.read_bytes() for p in self.root.rglob("*.exe")], [b"complete"])


class StandaloneChat(Isolated):
    def test_queued_question_does_not_claim_to_wake_idle_host(self):
        from tools import companion_pet as runner
        session = "b"*32
        events = queue.Queue()
        events.put(dict(action="question", question="现在怎么办？", questionId="q"))
        h = dict(ok=True, sessionId=session, humanControl=True, actionInFlight=False, activeSaveSlot="Save3")
        args = SimpleNamespace(host="codex", model="gpt", slot="Save3", port=39001, asset_dir=None, cues=None)
        pilot = dict(source="PILOT", slot="Save3", mode="human", session=session)
        sent = []
        with patch.object(runner.pet, "request", return_value=h), patch.object(runner.pet, "build"), \
                patch.object(runner, "child_tree") as child, patch.object(runner, "pipe_sender") as pipe, \
                patch.object(runner.queue, "Queue", return_value=events), \
                patch.object(runner, "_agent_events", return_value=[pilot]):
            child.return_value.__enter__.return_value.poll.return_value = None
            pipe.return_value.__enter__.return_value = sent.append
            runner.launch(args)
        self.assertIn(dict(source="DELIVERY", mode="queued", questionId="q"), sent)
        self.assertEqual(runner.PetChat(session, "Save3").pending()[0]["text"], "现在怎么办？")
        self.assertIn("已进入待回复队列（请在 AI 会话中继续）", (HERE / "DesktopPet.cs").read_text("utf8"))

    def test_reopen_replays_only_unacknowledged_replies_in_the_same_scope(self):
        from tools import companion_pet as runner
        chat = runner.PetChat("s", "Save3")
        other = runner.PetChat("s", "Save2")
        first = chat.reply("first")
        foreign = other.reply("foreign")
        sent = []
        display = runner.ReplyDisplay(chat)
        display.poll(sent.append)
        display.acknowledge("stale")
        display.poll(sent.append)
        self.assertEqual(len(sent), 1)
        self.assertEqual(chat.displayed(), 0)
        display = runner.ReplyDisplay(runner.PetChat("s", "Save3"))
        display.poll(sent.append)
        display.acknowledge(sent[-1]["cueId"])
        display.flush()
        self.assertEqual(chat.displayed(), first)
        chat.mark_displayed(foreign)
        self.assertEqual(chat.displayed(), first)
        last = chat.reply("while closed")
        display = runner.ReplyDisplay(runner.PetChat("s", "Save3"))
        display.poll(sent.append)
        display.acknowledge(sent[-1]["cueId"])
        display.poll(sent.append)
        chat.mark_displayed(first)
        self.assertEqual(chat.displayed(), last)
        runner.ReplyDisplay(runner.PetChat("s", "Save3")).poll(sent.append)
        self.assertEqual([c["speech"] for c in sent], ["first", "first", "while closed"])
        self.assertEqual(other.displayed(), 0)

    def test_journal_init_error_reaches_player_without_deleting_database(self):
        from tools import companion_pet as runner
        path = self.root / "ChronoArkGameBridge" / "actions.sqlite3"
        path.parent.mkdir()
        path.write_bytes(b"unreadable journal")
        h = dict(ok=True, sessionId="a"*32, activeSaveSlot="Save3")
        with patch.object(runner.pet, "request", return_value=h), patch.object(runner.pet, "build"), \
                patch.object(runner, "child_tree"), patch.object(runner, "pipe_sender"), \
                patch.object(runner, "report_error") as error:
            self.assertEqual(runner.main(["--auto", "--port", "39001"]), 1)
        self.assertIn("无法读取上次操作记录，已停止连接，请勿重复执行", error.call_args.args[0])
        self.assertEqual(path.read_bytes(), b"unreadable journal")


class ControlSafety(Isolated):
    def setUp(self):
        super().setUp()
        from integrations.dsh import worker
        self.worker = worker
        self.enterContext(patch.dict(sys.modules, desktop_pet=pet))
        self.enterContext(patch.object(pet, "CACHE", self.root))
        self.window = worker.Pet(self.root, queue.Queue())
        self.window.process = Mock()
        self.window.process.poll.return_value = None
        self.addCleanup(self.window.close)

    def test_cancel_during_first_submit_keeps_unknown_and_is_call_scoped(self):
        started = threading.Event()
        frames, submitted = [], []
        server = Mock()
        server.tool.return_value = lambda fn: fn

        async def definitions():
            return []

        async def call(name, args):
            value = {}
            if name == "bridge_act_batch":
                for n in range(1, 4):
                    if factory.call_args.kwargs["interrupted"]():
                        break
                    submitted.append("original-" + str(n))
                    started.set()
                    self.assertTrue(self.worker.calls[2].wait(2))
                value = dict(stoppedReason="OUTCOME_UNKNOWN", offendingCommandId=submitted[-1])
            elif name == "bridge_health":
                self.assertFalse(factory.call_args.kwargs["interrupted"]())
            return SimpleNamespace(is_error=False, content=[SimpleNamespace(text=json.dumps(value))])

        def requests():
            for i, name in enumerate(("bridge_observe", "bridge_act_batch", "bridge_health"), 1):
                yield json.dumps(dict(id=i, tool=name, agent="owner", args=dict(session_id="s")))
                if i == 2 and started.wait(2):
                    yield json.dumps(dict(cancel=2))

        server.list_tools, server.call_tool = definitions, call
        options = SimpleNamespace(desktop=False, companion=None, play_slot="Save3")
        with patch.object(self.worker, "create_server", return_value=server) as factory, \
                patch.object(sys, "stdin", requests()), patch.object(self.worker, "publish", frames.append):
            asyncio.run(self.worker.run(options))
        self.assertEqual(submitted, ["original-1"])
        self.assertEqual(frames[1]["value"]["offendingCommandId"], "original-1")
        self.assertEqual(frames[1]["value"]["stoppedReason"], "OUTCOME_UNKNOWN")
        self.assertIn("Do not retry", frames[1]["value"]["recovery"])
        self.assertEqual(frames[-1]["value"], {})

    def test_take_runs_during_slow_tool_and_expired_take_never_writes(self):
        w = self.window
        w.session = "b" * 32
        directory = self.root / "ChronoArkGameBridge"
        directory.mkdir()
        hold = directory / ("human-" + w.session + ".hold")
        server = Mock()
        server.tool.return_value = lambda fn: fn
        inbox = queue.Queue()
        completed = threading.Event()
        w.refresh = completed

        def create_pet(directory, events, *args):
            w.events = events
            return w

        async def definitions():
            return []

        async def call(name, args):
            if name == "slow":
                for i, lifetime in enumerate((-1, 4000)):
                    button = dict(action="take", requestId=str(i), generation=w.generation,
                                  expiresAt=int(time.time()*1000)+lifetime)
                    w.events.put(dict(pet=w, session=w.session, button=button))
                self.assertTrue(completed.wait(2))
                self.assertTrue(hold.read_text().startswith("dsh:"))
            return SimpleNamespace(is_error=False, content=[SimpleNamespace(text="{}")])

        server.list_tools, server.call_tool = definitions, call
        options = SimpleNamespace(desktop=True, companion=self.root, play_slot="Save3")
        for i, name in enumerate(("bridge_observe", "slow")):
            self.worker.calls[i] = threading.Event()
            inbox.put(dict(id=i, tool=name, agent="owner", args=dict(session_id=w.session)))
        inbox.put(None)
        with patch.object(self.worker, "host_inbox", inbox), patch.object(self.worker, "Pet", create_pet), \
                patch.object(self.worker, "create_server", return_value=server), patch.object(self.worker, "publish"), \
                patch.object(pet, "request", return_value=dict(ok=True, sessionId=w.session, humanControl=False,
                             activeSaveSlot=dict(index=2, slotName="Save3"))) as get:
            asyncio.run(self.worker.run(options))
        self.assertEqual([c.args for c in get.call_args_list], [(w.port, "/health"), (w.port, "/world-snapshot")])

    def test_read_only_handback_checks_owner_and_slot_without_auto_resume(self):
        self.check_read_only_control("Save2")

    def test_default_read_only_handback_needs_no_configured_slot(self):
        self.check_read_only_control(None)

    def check_read_only_control(self, pet_slot):
        w, game = self.window, "c" * 32
        w.session = game
        directory = self.root / "ChronoArkGameBridge"
        directory.mkdir()
        hold = directory / ("human-" + game + ".hold")
        active = dict(index=1, slotName="Save2")
        frames, notices = [], []
        w.send = notices.append
        server = Mock()
        server.tool.return_value = lambda fn: fn

        def create_pet(directory, events, slot, port, play_slot):
            w.events, w.slot, w.play_slot = events, slot, play_slot
            return w

        async def definitions():
            return []

        async def call(name, args):
            value = dict(ok=True, sessionId=game, humanControl=hold.exists(), actionInFlight=False,
                         governanceState="AUTONOMOUS", requiresPlayerGrant=True, writeSlot="Save2", grantId="live")
            return SimpleNamespace(is_error=False, content=[SimpleNamespace(text=json.dumps(value))])

        def request(port, route):
            if route == "/health":
                return dict(ok=True, sessionId=game, humanControl=hold.exists())
            self.assertEqual(route, "/world-snapshot")
            return dict(sessionId=game, activeSaveSlot=active)

        def press(action):
            w.refresh.clear()
            b = dict(action=action, requestId=uuid4().hex, generation=w.generation,
                     expiresAt=int(time.time()*1000)+4000, resumeRequested=True, slot="Save2", grantId="live")
            w.events.put(dict(button=b, session=game, pet=w))
            self.assertTrue(w.refresh.wait(2))

        def messages():
            self.worker.calls[1] = threading.Event()
            yield dict(id=1, tool="bridge_observe", agent="owner", args=dict(session_id=game))
            press("take")
            marker = hold.read_bytes()
            hold.write_bytes(b"foreign")
            press("handback")
            self.assertEqual(hold.read_bytes(), b"foreign")
            hold.write_bytes(marker)
            active.update(index=0 if pet_slot else True, slotName="Save1")
            press("handback")
            self.assertEqual(hold.read_bytes(), marker)
            active.update(index=1, slotName="Save2")
            press("handback")
            self.assertFalse(hold.exists())
            yield None

        server.list_tools, server.call_tool = definitions, call
        options = SimpleNamespace(desktop=True, companion=self.root, play_slot=None, pet_slot=pet_slot)
        with patch.object(self.worker, "host_inbox", SimpleNamespace(get=messages().__next__)), \
                patch.object(self.worker, "Pet", create_pet), patch.object(self.worker, "create_server", return_value=server), \
                patch.object(self.worker, "publish", frames.append), patch.object(pet, "request", side_effect=request):
            asyncio.run(self.worker.run(options))
        self.assertEqual(w.slot, pet_slot)
        self.assertIsNone(w.play_slot)
        self.assertFalse(any(f.get("event") == "handback" for f in frames))
        self.assertTrue(any("未自动续玩" in n.get("speech", "") for n in notices))

    def test_only_explicit_same_grant_can_resume(self):
        h = dict(requiresPlayerGrant=True, writeSlot="Save3", grantId="g")
        b = dict(resumeRequested=True, slot="Save3", grantId="g")
        self.assertTrue(self.worker.may_resume(b, h, "Save3"))
        self.assertFalse(self.worker.may_resume(b, h, None))
        for changes in (dict(resumeRequested=False), dict(resumeRequested=1), dict(grantId="old"),
                        dict(slot="Save2"), dict(grantId=None)):
            self.assertFalse(self.worker.may_resume(dict(b, **changes), h, "Save3"))

    def test_orphan_is_bound_to_game_slot_dead_worker_and_clear_journal(self):
        worker, game = self.worker, "a"*32
        j = ActionJournal(game, "Save3")
        path = worker.hold_path(game)
        legacy = worker.owner_token(game, "old")
        for marker in (b"player", b"operator:1", b"companion:codex", b"dsh:old", worker.owner_token(game, "new"),
                       worker.hold_token(game, "old", "Save3")):
            path.write_bytes(marker)
            self.assertIsNone(worker.orphan_token(path, game, "new", "Save3"))
        path.write_bytes(legacy)
        self.assertEqual(worker.orphan_token(path, game, "new", "Save3"), legacy)
        with self.assertRaises(ValueError):
            worker.recover_hold(j, path, b"replaced", "new")
        other = ActionJournal(game, "Save2")
        other.reserve(PendingUnknownCommand("pending", None, 1, "OUTCOME_UNKNOWN", "camp_open"))
        with self.assertRaises(ValueError):
            worker.recover_hold(j, path, legacy, "new")
        self.assertEqual(path.read_bytes(), legacy)
        other.finish("pending")
        worker.recover_hold(j, path, legacy, "new")
        self.assertFalse(path.exists())
        self.assertEqual(next(path.parent.glob("*.hold.orphan-*")).read_bytes(), legacy)

    def test_not_sent_transport_and_only_completed_collision_history(self):
        track, verify = self.worker.last_command, self.worker.verified_handback
        failed = dict(commandId="own", errorCode="TRANSPORT_NOT_SENT", status="REJECTED",
                      executionStage="NOT_STARTED", ok=False)
        denied = dict(httpStatus=503, result=failed)
        self.assertEqual(track("prior", "bridge_act", dict(command_id="own"), denied), "prior")
        batch = dict(receipts=[denied], stoppedReason="OUTCOME_UNKNOWN", offendingCommandId="own")
        self.assertEqual(track("prior", "bridge_act_batch", {}, batch), "prior")
        for change in [dict(status="OUTCOME_UNKNOWN"), dict(errorCode="OTHER"), dict(executionStage="COMPLETED")]:
            self.assertEqual(track("prior", "bridge_act", dict(command_id="own"),
                                   dict(denied, result=dict(failed, **change))), "own")
        action = self.worker.LastAction("own", "s1", "Save3", "overworld_move_tile", "fp-move", True)
        for code in ("LOCOMOTION_BLOCKED", "PATH_BLOCKED_BY_COLLISION", "BLOCKED_BY_WALL", "BLOCKED_BY_COLLISION"):
            hit = dict(failed, commandType="overworld_move_tile", requestFingerprint="fp-move",
                       errorCode=code, executionStage="COMPLETED")
            self.assertTrue(verify(dict(httpStatus=200, result=hit), action))
            self.assertFalse(verify(dict(httpStatus=200, result=hit), "own"))
            self.assertFalse(verify(dict(httpStatus=409, result=hit), action))
            for change in (dict(commandId="other"), dict(status="OUTCOME_UNKNOWN"), dict(status="FAILED"),
                           dict(errorCode="OTHER"), dict(executionStage="NOT_STARTED"), dict(ok=0)):
                self.assertFalse(verify(dict(httpStatus=200, result=dict(hit, **change)), action))

    def test_unsent_denial_never_replaces_a_sent_step_with_its_own_id(self):
        track = self.worker.last_command
        denied = dict(httpStatus=403, result=dict(commandId="own-2", status="REJECTED",
                                                 executionStage="NOT_STARTED", ok=False))
        args = dict(command_id="own-2")
        self.assertEqual(track("prior", "bridge_act", args, denied), "prior")
        peer = dict(denied, feedback=dict(commandId="peer"))
        self.assertEqual(track("prior", "bridge_act", args, peer), "peer")
        sent = dict(httpStatus=200, result=dict(commandId="own-1", status="SUCCEEDED", ok=True))
        batch = dict(stoppedReason="OUTCOME_UNKNOWN", offendingCommandId="own-2", receipts=[sent, denied])
        self.assertEqual(track("prior", "bridge_act_batch", {}, batch), "own-1")
        self.assertEqual(track("prior", "bridge_act_batch", {}, dict(batch, receipts=[sent, peer])), "peer")
        self.assertEqual(track("prior", "bridge_act_batch", {}, dict(batch, offendingCommandId="peer")), "peer")
        # An actual failure after transmission may have no receipt at all.
        self.assertEqual(track("prior", "bridge_act_batch", {}, dict(batch, receipts=[sent])), "own-2")

    def test_native_409_handback_only_with_verified_pre_execution_rejection(self):
        w = self.window
        w.session = "d" * 32
        journal = ActionJournal(w.session, "Save3")
        hold = journal.path.parent / f"human-{w.session}.hold"
        frames, lookups = [], []
        receipt = dict(commandId="crossing", status="REJECTED", ok=False, executionStage="NOT_STARTED",
                       errorCode="HUMAN_CONTROL")
        history = dict(httpStatus=409, result=receipt)
        server = Mock()
        server.tool.return_value = lambda fn: fn
        server.list_tools = unittest.mock.AsyncMock(return_value=[])

        def create_pet(directory, events, slot, port, play_slot):
            w.events, w.slot, w.play_slot = events, slot, play_slot
            return w

        def health():
            return dict(ok=True, sessionId=w.session, humanControl=hold.exists(), actionInFlight=False,
                        governanceState="AUTONOMOUS", requiresPlayerGrant=True, grantId="g", writeSlot="Save3")

        async def call(name, args):
            if name == "bridge_result":
                lookups.append(args["command_id"])
                value = history
            elif name == "bridge_act":
                value = dict(httpStatus=409, result=receipt)
            else:
                value = health()
            return SimpleNamespace(is_error=False, content=[SimpleNamespace(text=json.dumps(value))])

        def press(action):
            w.refresh.clear()
            w.process.stdout = [json.dumps(dict(action=action, requestId=uuid4().hex, generation=w.generation,
                                                expiresAt=int(time.time()*1000)+4000, resumeRequested=True,
                                                slot="Save3", grantId="g"))]
            w.read_buttons()
            self.assertTrue(w.refresh.wait(2))

        def messages():
            for i, name in enumerate(("bridge_observe", "bridge_act")):
                self.worker.calls[i] = threading.Event()
                yield dict(id=i, tool=name, agent="owner", args=dict(session_id=w.session, command_id="crossing"))
            press("take")
            marker = hold.read_bytes()
            w.pilot_state(dict(source="PILOT", mode="human", slot="Save3", grantId="g"))
            for verified, changes in ((None, {}), (False, {}), (1, {}), (True, dict(errorCode="OTHER")),
                                      (True, dict(executionStage="COMPLETED")), (True, dict(commandId="other"))):
                history.update(verifiedNotStarted=verified, result=dict(receipt, **changes))
                press("handback")
                self.assertEqual(hold.read_bytes(), marker)
            history.update(verifiedNotStarted=True, result=receipt)
            press("handback")
            self.assertFalse(hold.exists())
            yield None

        server.call_tool = call
        options = SimpleNamespace(desktop=True, companion=self.root, play_slot="Save3", port=39001)
        world = dict(sessionId=w.session, activeSaveSlot=dict(index=2, slotName="Save3"))
        with patch.object(self.worker, "host_inbox", SimpleNamespace(get=messages().__next__)), \
                patch.object(self.worker, "Pet", create_pet), patch.object(self.worker, "create_server", return_value=server), \
                patch.object(self.worker, "publish", frames.append), \
                patch.object(pet, "request", side_effect=lambda _, route: health() if route == "/health" else world):
            asyncio.run(self.worker.run(options))
        self.assertEqual(lookups, ["crossing"] * 7)
        self.assertEqual([f["last"] for f in frames if f.get("event") == "handback"], ["crossing"])

    def test_phoenix_exception_requires_explicit_end_and_matching_live_protection(self):
        guard = self.worker.handback_guard
        journal = ActionJournal("game", "Save3")
        feedback = dict(commandId="refusal", kind="phoenix", code="PHOENIX_DONT_ACT")
        health = dict(governanceState="SAFE_STOP", feedback=feedback)
        end = dict(resumeRequested=False)
        record = PendingUnknownCommand("refusal", "b", 1, "FAILED:PHOENIX_DONT_ACT", "play_card",
                                       request_fingerprint="f"*64)
        self.assertTrue(journal.reserve(record))
        pending = journal.pending()
        self.assertEqual(guard(end, health, journal), pending["refusal"])
        for button in ({}, dict(resumeRequested=0), dict(resumeRequested=True)):
            with self.assertRaises(ValueError):
                guard(button, health, journal)
        for change in (dict(governanceState="RECONCILIATION_REQUIRED"), dict(governanceState="AUTONOMOUS"),
                       dict(feedback=dict(feedback, commandId="other")), dict(feedback=dict(kind="blocked"))):
            with self.assertRaises(ValueError):
                guard(end, dict(health, **change), journal)
        with self.assertRaises(ValueError):
            guard(end, health, ActionJournal("game", "Save2"))
        self.assertEqual(journal.pending(), pending)
        self.assertIsNone(journal.resolution("refusal"))

    def test_stale_and_duplicate_buttons_do_not_enter_control_queue(self):
        w = self.window
        now = int(time.time()*1000)
        b = dict(action="take", generation=w.generation, requestId="a", expiresAt=now+5000)
        w.process.stdout = map(json.dumps, [dict(b, expiresAt=now-1), dict(b, generation="old"), b, b])
        with patch.object(self.worker, "publish") as publish:
            w.read_buttons()
        self.assertEqual(w.events.qsize(), 1)
        self.assertEqual(w.events.get()["button"]["requestId"], "a")
        self.assertNotEqual(b["generation"], w.generation)
        publish.assert_called_once()

    def test_blocked_pipe_and_queued_expiry_do_not_block_close(self):
        w = self.window
        entered, release = threading.Event(), threading.Event()
        pipe = w.process.stdin = unittest.mock.MagicMock()
        pipe.__enter__.return_value = pipe
        pipe.write.side_effect = lambda _: (entered.set(), release.wait(2))
        w.timeout = .06
        writer = threading.Thread(target=w.write_pipe, daemon=True)
        writer.start()
        try:
            w.send(dict(source="HOST"))
            self.assertTrue(entered.wait(1))
            start = time.monotonic()
            self.assertFalse(w.express(dict(speech="expired")))
            w.close()
            self.assertLess(time.monotonic()-start, .5)
        finally:
            release.set()
            writer.join(1)
        self.assertFalse(writer.is_alive())
        pipe.write.assert_called_once()
