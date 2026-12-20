"""LB-005. Run explicitly with python -m unittest integrations.dsh.test_host_lifecycle.

Exercise the shipped Node entry and Python worker in a temporary plugin directory.
The only desktop adapter on the worker's import path builds a console Python stub.
"""
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
import os
from pathlib import Path
import shutil
import socket
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch

from bridge_control.journal import ActionJournal
from bridge_control.requests import PendingUnknownCommand
from test_playagent_runner import battle


HERE = Path(__file__).resolve().parent
NODE = shutil.which("node")
GAME = "b" * 32


class Game(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path != "/health":
            self.send_error(404)
            return
        self.reply(dict(ok=True, sessionId=GAME, protocolVersion=1, schemaVersion=1,
                        humanControl=False, actionInFlight=False))

    def reply(self, data, status=200):
        body = json.dumps(data).encode()
        self.send_response(status)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):
        pass


class ControlGame(Game):
    """The host, worker, MCP and journal are real. Only game HTTP is simulated."""
    def do_GET(self):
        s = self.server
        if self.path == "/health":
            hold = s.journal.path.parent / f"human-{GAME}.hold"
            grant = s.root / "grant-slot"
            slot = grant.read_text() if grant.exists() else None
            menu = (s.root / "menu").exists()
            return self.reply(dict(ok=True, sessionId=GAME, protocolVersion=1, schemaVersion=1,
                                   humanControl=hold.exists(), actionInFlight=(s.root / "busy").exists(),
                                   inBattle=s.in_battle,
                                   requiresPlayerGrant=menu or bool(slot), writeSlot=None if menu else slot or "Save3",
                                   grantId=None if menu else "grant"))
        if self.path == "/world-snapshot":
            if (s.root / "menu").exists():
                return self.reply(dict(sessionId=GAME, sequence=1, stateHash="title", sceneMode="title",
                                       activeSaveSlot=None, availableWorldActions=[]))
            # A different process reserves between observation and submit.
            if (s.root / "reserve").exists() and not s.journal.used("peer"):
                s.journal.reserve(PendingUnknownCommand("peer", None, 1, "OUTCOME_UNKNOWN", "camp_open",
                                                        request_fingerprint="f"*64))
                s.history["peer"] = dict(commandId="peer", commandType="camp_open", ok=True,
                                         status="SUCCEEDED", requestFingerprint="f"*64)
            index = 1 if (s.root / "changed-slot").exists() else 2
            return self.reply(dict(sessionId=GAME, sequence=1, stateHash="world", sceneMode="overworld",
                                   activeSaveSlot=dict(index=index, slotName=f"Save{index+1}"),
                                   availableWorldActions=[dict(commandType="camp_open", enabled=True, payload={}),
                                                          dict(commandType="overworld_move_tile", enabled=True,
                                                               payload=dict(x=5, y=8))]))
        if self.path == "/decision-snapshot":
            snapshot = battle(2 if s.posts else 1)
            snapshot["state"].update(sessionId=GAME, inBattle=True)
            return self.reply(snapshot)
        if self.path.startswith("/result/"):
            cid = self.path.split("/")[-1]
            s.lookups.append(cid)
            if cid in s.history:
                receipt = dict(s.history[cid])
                if (s.root / "mismatch").exists():
                    receipt["requestFingerprint"] = "0"*64
                change = s.root / "history-change.json"
                if change.exists():
                    receipt.update(json.loads(change.read_text()))
                return self.reply(receipt)
        self.reply({}, 404)

    def do_POST(self):
        if self.path != "/action":
            return self.reply({}, 404)
        request = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        cid = request["commandId"]
        self.server.posts.append(cid)
        pending = self.server.journal.pending()[cid]
        receipt = dict(commandId=cid, commandType=request["commandType"], ok=False,
                       requestFingerprint=pending.request_fingerprint, status="REJECTED",
                       errorCode="HUMAN_CONTROL", executionStage="NOT_STARTED")
        if request["commandType"] == "overworld_move_tile":
            receipt.update(errorCode="PATH_BLOCKED_BY_COLLISION", executionStage="COMPLETED",
                           worldSnapshot=dict(sessionId=GAME, activeSaveSlot=dict(index=2, slotName="Save3")))
        elif self.server.in_battle:
            receipt.update(status="FAILED", errorCode="PHOENIX_DONT_ACT", executionStage="COMPLETED",
                           retryable=False, retryRequiresNewCommandId=False,
                           verification=dict(evidenceType="PHOENIX_DONT_ACT", accepted=True, executed=True,
                                             effectObserved=False, beforeSequence=1, afterSequence=2,
                                             beforeStateHash="battle-1", afterStateHash="battle-2"),
                           snapshot=dict(state=dict(sessionId=GAME, battleId="battle-1", inBattle=True,
                                                    sequence=2, stateHash="battle-2")))
        self.server.history[cid] = receipt
        self.reply(receipt, 409)


ADAPTER = """
import sys
from integrations.dsh.desktop_pet import CACHE, agent, declaration, public_cue, request, role_for

def build(directory):
    return [sys.executable, "-B", "-u", str(directory / "mock_pet.py")]
"""

PET = """
import json, os, sys, time
from pathlib import Path

for line in sys.stdin:
    msg = json.loads(line)
    if msg["source"] == "HOST":
        Path("declaration.json").write_text(json.dumps(msg))
        Path("pet.pid").write_text(str(os.getpid()))
    if msg["source"] == "PILOT":
        pilot = msg
        Path((msg.get("requestId") or "pilot") + "." + msg["mode"]).touch()
    if msg["source"] == "STEP" and msg.get("commandId"):
        Path("step-" + msg["commandId"] + ".json").write_text(json.dumps(msg))
    if msg["source"] == "DELIVERY":
        Path(msg["questionId"] + "." + msg["mode"]).touch()
    if "cueId" in msg:
        if msg["speech"] == "crash":
            os._exit(17)
        if msg["speech"].startswith("button-"):
            key = msg["speech"]
            action = key.split("-")[1]
            print(json.dumps(dict(action=action if action in ("take","question","recover") else "handback",
                                  requestId=key, questionId=key, question="?", confirmed=key!="button-recover-denied",
                                  generation=pilot["generation"], expiresAt=int(time.time()*1000)+4500,
                                  resumeRequested=action == "resume" or key=="button-recover-resume",
                                  slot=pilot["slot"], grantId=pilot["grantId"])),
                  flush=True)
        print(json.dumps(dict(ack=msg["cueId"], displayed=msg["speech"])), flush=True)
"""

HOST = r"""
import assert from 'node:assert/strict'
import cp from 'node:child_process'
import {existsSync, readFileSync, writeFileSync, unlinkSync} from 'node:fs'
import {syncBuiltinESMExports} from 'node:module'
import {setTimeout as delay} from 'node:timers/promises'

const [python, clientApp, port, game] = process.argv.slice(1)
const spawn = cp.spawn, children = [], warnings = []
cp.spawn = (exe, args, options) => {
  assert.equal(options.windowsHide, true)
  assert.equal(options.env.GB_DSH_HOST, '1')
  assert.deepEqual(args.slice(0,5), ['-I','-B','-X','utf8','-u'])
  const child = spawn(exe, args, options)
  children.push(child)
  child.once('close', () => { child.didClose = true })
  child.stderr.on('data', data => process.stderr.write(data))
  return child
}
syncBuiltinESMExports()
const plugin = await import('./index.mjs')
const config = {python, clientApp, port}
const desktop = {desktop: true, companion: process.cwd()}
const tools = new Map()
let dispose
const ctx = {
  effect: factory => { dispose = factory() },
  tools: {register(t) {
    assert.ok(!tools.has(t.name), t.name)
    tools.set(t.name, t)
  }},
  logger: {warn: message => warnings.push(message)}
}
ctx.tools.register({name: 'echo', execute: async (args, exec) => exec.agent.id + '/' + args.text})
const call = (name, args={}, id='owner') => tools.get(name).execute(args, {agent:{id}})
const health = () => call('bridge_health')
const express = speech => call('bridge_express', {session_id: game, speech})
const ordinary = async id => assert.equal(await call('echo', {text:'probe'}, id), id + '/probe')
const stopped = /original receipts.*Do not retry/
const petPid = () => Number(readFileSync('pet.pid', 'utf8'))
async function until(check) {
  const deadline = performance.now() + 2500
  while (!check()) {
    assert.ok(performance.now() < deadline, 'Timed out waiting for ' + check)
    await delay(15)
  }
}
async function gone(pid) {
  assert.ok(Number.isInteger(pid) && pid > 0)
  await until(() => {
    try { process.kill(pid, 0); return false }
    catch (e) { if (e.code === 'ESRCH') return true; throw e }
  })
}
async function unload() {
  const child = children.at(-1)
  dispose()
  dispose()
  // The host owns the context's tool registrations.
  for (const name of tools.keys()) if (name.startsWith('bridge_')) tools.delete(name)
  if (child?.pid) {
    await gone(child.pid)
    await until(() => child.didClose)
    assert.ok(child.stdio.every(pipe => pipe.destroyed))
  }
}
try {
"""

CONTROL = """
  const prompts = []
  ctx.sessionController = {prompt: event => { prompts.push(event); return {accepted:true} }}
  await plugin.apply(ctx, {...config, ...desktop, playSlot:'Save3'})
  const session = {session_id:game}
  const scene = (await health()).inBattle ? 'battle' : 'world'
  const observe = () => call('bridge_observe', {...session, scene})
  await observe()
  await until(() => existsSync('pilot.agent'))
  const {revision} = await observe()
  const press = async (name, mode) => {
    const key = 'button-' + name
    assert.equal((await express(key)).windowHandled, true)
    await until(() => existsSync(key + '.' + mode))
    assert.equal((await health()).humanControl, mode === 'human')
  }
"""

END = """
  console.log('PASS')
} finally {
  if (warnings.length) console.error(warnings)
  dispose?.()
  for (const child of children) {
    if (child.pid && child.exitCode === null && child.signalCode === null) child.kill('SIGKILL')
  }
}
"""

PID_WORKER = """
for line in sys.stdin:
    print(json.dumps(dict(id=json.loads(line)["id"], value=os.getpid())))
"""

HUNG_WORKER = """
from pathlib import Path
Path("received").write_text(input())
time.sleep(120)
"""


class HandbackEvidenceTests(unittest.TestCase):
    def test_batch_binds_only_the_last_sent_step(self):
        from integrations.dsh import worker

        args = dict(session_id=GAME, command_id_prefix="path", mode="steps",
                    steps=[dict(command_type="camp_open"), dict(command_type="overworld_move_direction")])
        first = dict(httpStatus=200, result=dict(commandId="path-1", commandType="camp_open",
                                                requestFingerprint="a"*64, ok=True, status="SUCCEEDED"))
        hit = dict(commandId="path-2", commandType="overworld_move_direction", requestFingerprint="b"*64,
                   ok=False, status="REJECTED", executionStage="COMPLETED", errorCode="BLOCKED_BY_WALL")
        history = dict(httpStatus=200, result=hit)

        def track(result):
            batch = dict(receipts=[first, dict(httpStatus=409, result=result)])
            return worker.track_action(None, "bridge_act_batch", args, batch, "Save3")

        action = track(hit)
        self.assertTrue(worker.verified_handback(history, action))
        self.assertFalse(worker.verified_handback(dict(history, httpStatus=409), action))
        self.assertFalse(worker.verified_handback(history, track(dict(hit, requestFingerprint="a"*64))))
        self.assertFalse(worker.verified_handback(history, track(dict(hit, verification=dict(executed=True)))))
        other = dict(hit, commandType="field_interact_object")
        self.assertFalse(worker.verified_handback(dict(history, result=other), track(other)))
        denied = dict(httpStatus=403, result=dict(executionStage="NOT_STARTED"), feedback=dict(commandId="peer"))
        peer = worker.track_action(action, "bridge_act", dict(session_id=GAME, command_id="next"), denied, "Save3")
        self.assertFalse(worker.verified_handback(dict(history, result=dict(hit, commandId="peer")), peer))

    def test_choice_collision_requires_a_native_movement_type(self):
        from integrations.dsh import worker

        args = dict(session_id=GAME, command_id="choice", choice_id="c1")
        for command in ("overworld_move_tile", "overworld_interact_tile", "field_interact_object",
                        "camp_open", "overworld_teleport_tile", None):
            with self.subTest(command=command):
                result = dict(commandId="choice", commandType=command, status="REJECTED", ok=False,
                              executionStage="COMPLETED", errorCode="LOCOMOTION_BLOCKED")
                action = worker.track_action(None, "bridge_act", args, dict(httpStatus=409, result=result), "Save3")
                self.assertEqual(worker.verified_handback(dict(httpStatus=200, result=result), action),
                                 command in ("overworld_move_tile", "overworld_interact_tile", "field_interact_object"))


@unittest.skipUnless(NODE, "Node.js required for the DSH plugin")
class HostLifecycleTests(unittest.TestCase):
    def setUp(self):
        self.base = Path(self.enterContext(tempfile.TemporaryDirectory()))
        for name in ("index.mjs", "tools.json", "worker.py"):
            shutil.copyfile(HERE / name, self.base / name)
        (self.base / "desktop_pet.py").write_text(ADAPTER, encoding="utf8")
        (self.base / "mock_pet.py").write_text(PET, encoding="utf8")

    def host(self, script, *, worker=None, offline=False, legacy=False, control=False, in_battle=False,
             cold_starts=1):
        if worker is not None:
            (self.base / "worker.py").write_text("import json, os, sys, time\n" + worker, encoding="utf8")
        if legacy:
            (self.base / "tools.json").unlink()
        if offline:
            sock = self.enterContext(socket.socket())
            sock.bind(("127.0.0.1", 0))  # Reserved, never listening.
            port = sock.getsockname()[1]
        else:
            server = self.enterContext(HTTPServer(("127.0.0.1", 0), ControlGame if control else Game))
            if control:
                with patch.dict(os.environ, LOCALAPPDATA=str(self.base)):
                    self.journal = server.journal = ActionJournal(GAME, "Save3")
                server.root, server.history, server.in_battle = self.base, {}, in_battle
                self.posts = server.posts = []
                self.lookups = server.lookups = []
            port = server.server_port
            thread = threading.Thread(target=server.serve_forever, args=(0.05,), daemon=True)
            thread.start()
            self.addCleanup(thread.join)
            self.addCleanup(server.shutdown)
        env = dict(os.environ, LOCALAPPDATA=str(self.base), DSH_HOME=str(self.base),
                   PYTHONDONTWRITEBYTECODE="1", PYTHONPATH="", PYTHONSAFEPATH="1", NODE_OPTIONS="")
        result = subprocess.run(
            [NODE, "--input-type=module", "-e", HOST + script + END, sys.executable,
            HERE.parents[1], str(port), GAME], cwd=self.base, env=env, timeout=25 * cold_starts,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            capture_output=True, encoding="utf8", errors="replace")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.strip(), "PASS", result.stderr)

    def test_peer_blocks_unsent_single_and_batch_then_handback(self):
        self.host(CONTROL + """
          writeFileSync('reserve', '')
          const blocked = await call('bridge_act_batch', {...session, revision, command_id_prefix:'own',
            mode:'steps', steps:[{command_type:'camp_open',match:{}}]})
          assert.equal(blocked.offendingCommandId, 'peer')
          const single = await call('bridge_act', {...session, revision:(await observe()).revision,
            command_id:'single', command_type:'camp_open', payload:{}})
          for (const receipt of [blocked.receipts[0], single]) {
            assert.equal(receipt.httpStatus, 403)
            assert.equal(receipt.result.executionStage, 'NOT_STARTED')
            assert.equal(receipt.feedback.commandId, 'peer')
          }
          await press('take','human')
          await press('end','human')
          assert.equal((await call('bridge_reconcile',{...session,command_id:'peer'})).cleared,true)
          await press('resume','agent')
          assert.equal(prompts.length,1)
          assert.match(prompts[0].content[0].text,/peer/)
          await unload()
        """, control=True)
        self.assertEqual(self.posts, [])
        self.assertGreaterEqual(len(self.lookups), 2)  # Card preflight can also read history.
        self.assertEqual(set(self.lookups), {"peer"})
        self.assertFalse(self.journal.used("own-1") or self.journal.used("single"))

    def test_collision_handback_requires_matching_movement_and_clean_evidence(self):
        self.host(CONTROL + """
          const move = await call('bridge_act', {...session, revision, command_id:'walk',
            command_type:'overworld_move_tile', payload:{x:5,y:8}})
          assert.equal(move.result.errorCode,'PATH_BLOCKED_BY_COLLISION')
          await press('take','human')
          const slot = {index:2,slotName:'Save3'}
          const changes = [
            {commandType:'overworld_move_direction'}, {commandType:'camp_open'},
            {requestFingerprint:'0'.repeat(64)}, {requestFingerprint:null},
            {sessionId:'other'}, {worldSnapshot:{sessionId:'other',activeSaveSlot:slot}},
            {worldSnapshot:{sessionId:game,activeSaveSlot:{index:1,slotName:'Save2'}}},
            {worldSnapshot:{sessionId:game,activeSaveSlot:{index:1,slotName:'Save3'}}},
            {snapshot:{state:{sessionId:'other',activeSaveSlot:slot}}},
            {verification:{accepted:false,executed:true,effectObserved:false}},
            {verification:{accepted:false,executed:false,effectObserved:true}},
            {ok:true,status:'SUCCEEDED'}
          ]
          for (const [i,change] of changes.entries()) {
            writeFileSync('history-change.json',JSON.stringify(change))
            await press('resume-bad-'+i,'human')
            assert.equal(prompts.length,0)
          }
          unlinkSync('history-change.json')
          await press('resume','agent')
          assert.equal(prompts.length,1)
          assert.match(prompts[0].content[0].text,/walk/)
          await unload()
        """, control=True)
        self.assertEqual(self.posts, ["walk"])
        self.assertEqual(set(self.lookups), {"walk"})

    def test_human_control_handback_requires_verified_history(self):
        self.host(CONTROL + """
          const result = await call('bridge_act', {...session, revision, command_id:'crossing',
            command_type:'camp_open', payload:{}})
          assert.equal(result.httpStatus,409)
          assert.equal(result.result.errorCode,'HUMAN_CONTROL')
          await press('take','human')
          writeFileSync('mismatch','')
          await press('resume-bad','human')
          assert.equal(prompts.length,0)
          unlinkSync('mismatch')
          await press('end','agent')
          assert.equal(prompts.length,0)
          await press('take-again','human')
          await press('resume','agent')
          assert.equal(prompts.length,1)
          assert.match(prompts[0].content[0].text,/crossing/)
          await unload()
        """, control=True)
        self.assertEqual(self.posts, ["crossing"])
        self.assertEqual(self.lookups, ["crossing"] * 3)

    def test_phoenix_end_only_then_external_resolution_and_resume(self):
        self.host(CONTROL + """
          const result = await call('bridge_act', {...session, revision, command_id:'refusal',
            command_type:'play_card', payload:{cardInstanceId:7,targetActorId:'敌人'}})
          assert.equal(result.feedback.kind,'phoenix')
          await press('take','human')
          await press('resume-blocked','human')
          await press('end','agent')
          assert.equal(prompts.length,0)
          assert.equal((await health()).governanceState,'SAFE_STOP')
          await assert.rejects(call('bridge_release',session), /unresolved/)
          const command = {...session,command_id:'refusal'}
          assert.equal((await call('bridge_reconcile',command)).status,'HUMAN_CONFIRMATION_REQUIRED')
          await press('take-again','human')
          cp.execFileSync(python, ['-B','-c',[
            'import sys',
            'sys.path.insert(0,sys.argv[1])',
            'from tools.resolve_unknown import resolve_unknown, GameBridgeClient',
            'client = GameBridgeClient("http://127.0.0.1:" + sys.argv[2])',
            'resolve_unknown(client,sys.argv[3],"Save3","refusal","HUMAN_ACCEPTED_CURRENT_STATE")'
          ].join('\\n'), clientApp, port, game], {windowsHide:true})
          assert.equal((await health()).humanResolution.commandId,'refusal')
          await press('resume','agent')
          assert.equal(prompts.length,1)
          assert.match(prompts[0].content[0].text,/refusal/)
          assert.equal((await call('bridge_release',session)).released,true)
          await unload()
        """, control=True, in_battle=True)
        self.assertEqual(self.posts, ["refusal"])
        self.assertTrue(self.lookups)
        self.assertEqual(set(self.lookups), {"refusal"})  # Card preflight and operator only.
        self.assertFalse(self.journal.pending())
        self.assertEqual(self.journal.resolution("refusal")["observedStateHash"], "battle-2")

    def test_phoenix_survives_grant_switch_and_read_only_worker_restart(self):
        self.host(CONTROL + """
          const result = await call('bridge_act', {...session, revision, command_id:'refusal',
            command_type:'play_card', payload:{cardInstanceId:7,targetActorId:'敌人'}})
          assert.equal(result.governanceState,'SAFE_STOP')
          writeFileSync('grant-slot','Save2')
          assert.equal((await health()).governanceState,'AUTONOMOUS')
          await assert.rejects(call('bridge_release', session), /unresolved/)
          await unload()

          writeFileSync('grant-slot','Save3')
          unlinkSync('pilot.agent')
          await plugin.apply(ctx, {...config, ...desktop, petSlot:'Save3', playSlot:null})
          assert.equal((await health()).feedback.commandId,'refusal')
          await observe()
          await until(() => existsSync('pilot.agent'))
          await press('take','human')
          await press('end','agent')
          assert.equal(prompts.length,0)
          await assert.rejects(call('bridge_release', session), /unresolved/)
          await unload()
        """, control=True, in_battle=True, cold_starts=2)
        self.assertEqual(self.posts, ["refusal"])
        self.assertEqual(self.journal.pending()["refusal"].reason, "FAILED:PHOENIX_DONT_ACT")
        self.assertIsNone(self.journal.resolution("refusal"))

    def test_play_slot_drift_blocks_take_question_and_handback(self):
        self.host(CONTROL + """
          const hold = 'ChronoArkGameBridge/human-' + game + '.hold'
          writeFileSync('changed-slot','')
          await until(() => existsSync('pilot.mismatch'))
          await press('take-wrong','mismatch')
          assert.ok(!existsSync(hold))
          unlinkSync('pilot.agent')
          unlinkSync('changed-slot')
          await until(() => existsSync('pilot.agent'))
          await press('take','human')
          unlinkSync('pilot.mismatch')
          writeFileSync('changed-slot','')
          await until(() => existsSync('pilot.mismatch'))
          await express('button-question')
          await until(() => existsSync('button-question.failed'))
          await express('button-resume')
          await until(() => existsSync('button-resume.mismatch'))
          assert.ok(existsSync(hold))
          assert.equal(prompts.length,0)
          await unload()
        """, control=True)
        self.assertEqual(self.posts, [])

    def test_orphan_needs_explicit_player_confirmation_then_stays_read_only(self):
        self.host(CONTROL + """
          const hold = 'ChronoArkGameBridge/human-' + game + '.hold'
          await press('take','human')
          await unload()
          await plugin.apply(ctx, {...config, ...desktop, playSlot:'Save3'})
          await call('bridge_health', {}, 'new')
          await call('bridge_observe', {...session, scene}, 'new')
          await until(() => existsSync('pilot.orphan'))
          const click = name => call('bridge_express',{...session,speech:'button-'+name},'new')
          await click('recover-denied')
          await until(() => existsSync('button-recover-denied.orphan'))
          assert.ok(existsSync(hold))
          writeFileSync('busy','')
          await until(() => existsSync('pilot.draining'))
          await click('recover-busy')
          await until(() => existsSync('button-recover-busy.draining'))
          assert.ok(existsSync(hold))
          unlinkSync('pilot.orphan')
          unlinkSync('busy')
          await until(() => existsSync('pilot.orphan'))
          await click('recover')
          await until(() => existsSync('button-recover.readonly'))
          assert.ok(!existsSync(hold))
          await call('bridge_health', {}, 'new')
          await call('bridge_observe', {...session, scene}, 'new')
          await assert.rejects(call('bridge_act',session,'new'),/Read-only/)
          assert.equal(prompts.length,0)
          await unload()
        """, control=True, cold_starts=2)
        self.assertEqual(self.posts, [])
        self.assertEqual(len(list(self.journal.path.parent.glob("*.hold.orphan-*"))), 1)

    def test_default_read_only_recovers_active_slot(self):
        self.check_read_only_recovery("Save3")

    def test_default_read_only_recovers_menu(self):
        (self.base / "menu").touch()
        self.check_read_only_recovery("menu")

    def check_read_only_recovery(self, scope):
        self.host("""
          const prompts = []
          ctx.sessionController = {prompt: event => { prompts.push(event); return {accepted:true} }}
          const hold = 'ChronoArkGameBridge/human-' + game + '.hold'
          const bind = async () => {
            await plugin.apply(ctx, {...config, ...desktop})
            assert.ok(!tools.has('bridge_act'))
            await health()
            await call('bridge_observe', {session_id:game,scene:'world'})
          }
          await bind()
          await until(() => existsSync('pilot.agent'))
          await express('button-take')
          await until(() => existsSync('button-take.human'))
          const marker = readFileSync(hold,'utf8')
          await unload()
          await bind()
          await until(() => existsSync('pilot.orphan'))
          for (const key of ['button-recover-denied','button-recover-resume']) {
            await express(key)
            await until(() => existsSync(key+'.orphan'))
            assert.equal(readFileSync(hold,'utf8'),marker)
          }
          await express('button-recover')
          await until(() => existsSync('button-recover.readonly'))
          assert.ok(!existsSync(hold))
          assert.equal((await health()).humanControl,false)
          assert.equal(prompts.length,0)
          await unload()
        """, control=True, cold_starts=2)
        self.assertEqual(self.posts, [])
        audit, = self.journal.path.parent.glob("*.hold.orphan-*")
        self.assertTrue(audit.read_bytes().endswith(b":" + scope.encode("ascii")))

    def test_crash_rebuild_keeps_safe_stop_read_only(self):
        self.check_stopped_rebuild("SAFE_STOP", "refusal", """
          await call('bridge_act', {...session, revision, command_id:'refusal',
            command_type:'play_card', payload:{cardInstanceId:7,targetActorId:'敌人'}})
        """, True)

    def test_crash_rebuild_keeps_reconciliation_read_only(self):
        self.check_stopped_rebuild("RECONCILIATION_REQUIRED", "peer", """
          writeFileSync('reserve','')
          await call('bridge_act', {...session, revision, command_id:'test',
            command_type:'camp_open', payload:{}})
          await delay(3100)
        """, False)

    def check_stopped_rebuild(self, state, cid, fixture, battle_mode):
        self.host(CONTROL + fixture + """
          const first = petPid()
          assert.equal((await express('crash')).windowHandled,false)
          await gone(first)
          const file = 'step-""" + cid + """.json'
          if(existsSync(file)) unlinkSync(file)
          assert.equal((await health()).governanceState,'""" + state + """')
          await until(() => existsSync('pilot.readonly') && existsSync(file))
          assert.notEqual(petPid(),first)
          const caps = JSON.parse(readFileSync('declaration.json')).capabilities
          assert.ok(!caps.resume && !caps.takeover && !caps.resolveUnknown)
          const step = JSON.parse(readFileSync(file))
          assert.ok(step.unknown && step.autoShow && !step.canResolve)
          assert.equal(prompts.length,0)
          await unload()
        """, control=True, in_battle=battle_mode)
        self.assertIn(cid, self.journal.pending())

    def test_safe_path_preflight_and_direct_read_only_worker(self):
        env = dict(os.environ, LOCALAPPDATA=str(self.base), GB_DSH_HOST="0", GB_CONNECT_APP=str(HERE.parents[1]),
                   PYTHONSAFEPATH="1", PYTHONPATH="")
        args = [self.base / "worker.py", "--desktop", "--pet-slot", "Save2", "--companion", self.base,
                "--port", "19101"]
        play = ["bridge_act", "bridge_act_batch", "bridge_choices", "bridge_reconcile"]
        requests = [dict(id=1, list=True)] + [
            dict(id=i, agent="owner", tool=name, args={}) for i, name in enumerate(play, 2)]
        for flags, preflight in [(["-I", "-B", "-X", "utf8", "-u"], ["--preflight"]), (["-B"], [])]:
            result = subprocess.run([sys.executable, *flags, *args, *preflight], cwd=self.base.parent, env=env,
                                    input=b"".join((json.dumps(r)+"\n").encode() for r in requests),
                                    capture_output=True, timeout=20, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertFalse((self.base / "pet.pid").exists())
            if preflight:
                self.assertFalse(result.stdout)
        replies = [json.loads(row) for row in result.stdout.splitlines()]
        self.assertEqual(len(replies), 5)
        names = {tool["name"] for tool in replies[0]["value"]}
        self.assertTrue({"bridge_observe", "bridge_express", "bridge_release"} <= names)
        self.assertTrue(names.isdisjoint(play))
        self.assertTrue(all("Read-only" in reply["error"] for reply in replies[1:]))

    def test_read_only_never_registers_actions_or_routes_resume(self):
        self.host("""
          const prompts = []
          ctx.sessionController = {prompt: event => { prompts.push(event); return {accepted:true} }}
          const cfg = {...config, ...desktop, petSlot:'Save3', playSlot:null}
          await plugin.apply(ctx, cfg)
          assert.ok(tools.has('bridge_observe'))
          for (const name of ['bridge_act','bridge_act_batch','bridge_choices','bridge_reconcile'])
            assert.ok(!tools.has(name))
          cfg.playSlot = 'Save3'
          const args = await health()
          assert.equal(args.hasPlay, false)
          assert.equal(args.pet, 'Save3')
          assert.equal(prompts.length, 0)
          await unload()
        """, worker="""
req = json.loads(input())
print(json.dumps(dict(event="generation", generation="g")))
print(json.dumps(dict(event="handback", generation="g", agent="owner", session="s", requestId="test",
                      resumeRequested=True, expiresAt=int(time.time()*1000)+5000)))
print(json.dumps(dict(id=req['id'],value=dict(hasPlay='--play-slot' in sys.argv,
                                              pet=sys.argv[sys.argv.index('--pet-slot')+1]))))
sys.stdin.read()
""")

    def test_abort_bypasses_busy_request_and_keeps_receipt(self):
        self.host("""
          await plugin.apply(ctx, {...config,playSlot:'Save3'})
          const controller = new AbortController()
          const {getEventListeners} = await import('node:events')
          const request = tools.get('bridge_act_batch').execute({command_id_prefix:'original'},
            {agent:{id:'owner'},signal:controller.signal})
          await until(() => existsSync('started'))
          controller.abort()
          await assert.rejects(call('bridge_act'), /busy/)
          assert.equal((await request).offendingCommandId,'original-1')
          assert.equal(getEventListeners(controller.signal,'abort').length,0)
          assert.equal(await health(),true)
          await unload()
        """, worker="""
from pathlib import Path
req = json.loads(input())
assert sys.argv[sys.argv.index('--play-slot')+1] == 'Save3'
Path('started').touch()
assert json.loads(input()) == {'cancel':req['id']}
print(json.dumps(dict(id=req['id'],value=dict(offendingCommandId='original-1'))))
print(json.dumps(dict(id=json.loads(input())['id'],value=True)))
sys.stdin.read()
""")

    def test_prompt_timeout_dedup_and_handback_invalidation(self):
        self.host("""
          const signals = []
          ctx.sessionController = {prompt: (event, signal) => {
            signals.push(signal)
            return new Promise(()=>{})
          }}
          await plugin.apply(ctx, {...config,...desktop})
          assert.equal(await health(),true)
          await until(()=>signals.length===2 && signals.every(s=>s.aborted))
          await unload()
        """, worker="""
req = json.loads(input())
def emit(**data):
    print(json.dumps(data))
emit(event='generation',generation='a')
def question(q,r,ms=5000):
    emit(event='question',agent='owner',session='s',generation='a',question='?',
         questionId=q,requestId=r,expiresAt=int(time.time()*1000)+ms)
question('first','one',300)
question('first','two')
ack=json.loads(input())
assert ack['delivery'] is False and ack['questionId']=='first'
question('second','three')
emit(event='generation',generation='b')
question('stale','four')
emit(event='handback',generation='b',requestId='five',resumeRequested=False,expiresAt=int(time.time()*1000)+5000)
emit(id=req['id'],value=True)
sys.stdin.read()
""")

    def test_cold_start(self):
        self.host("""
          const boot = plugin.apply(ctx, {...config, ...desktop})
          const manifest = JSON.parse(readFileSync('tools.json', 'utf8'))
          const expected = [...manifest.readOnly, ...manifest.session, ...manifest.companion]
          assert.deepEqual([...tools.keys()], ['echo', ...expected.map(t => t.name)])
          await boot
          assert.equal(children.length, 0)
          const replies = await Promise.all([health(), health()])
          assert.equal(children.length, 1)
          for (const h of replies) {
            assert.equal(h.ok, true)
            assert.equal(h.sessionId, game)
            assert.equal(h.avatarRole, 'gemini')
          }
          assert.equal((await express('ready')).displayed, 'ready')
          const caps = JSON.parse(readFileSync('declaration.json')).capabilities
          assert.equal(caps.resume, false)
          assert.equal(caps.resolveUnknown, false)
          assert.equal(caps.ask, true)
          const pid = petPid()
          await unload()
          await gone(pid)
        """)

    def test_normal_exit_with_pet(self):
        self.host("""
          await plugin.apply(ctx, {...config, ...desktop})
          await health()
          assert.equal((await express('ready')).windowHandled, true)
          const pid = petPid()
          process.kill(pid, 0)
          const start = performance.now()
          await unload()
          await gone(pid)
          assert.ok(performance.now() - start < 3000)
        """)

    def test_repeated_start_stop(self):
        self.host("""
          const listeners = () => ['exit', 'beforeExit', 'SIGINT', 'SIGTERM']
            .map(event => process.listenerCount(event))
          const initial = listeners()
          for (let i = 0; i < 4; i++) {
            await plugin.apply(ctx, config)
            assert.equal(children.length, i)
            const pid = await health()
            assert.equal(pid, children[i].pid)
            assert.equal(children.length, i+1)
            await unload()
            assert.deepEqual(listeners(), initial)
            assert.equal(children[i].stdout.listenerCount('data'), 0)
          }
        """, worker=PID_WORKER)

    def test_hot_reload_with_pending_request(self):
        self.host("""
          let signal
          ctx.sessionController = {prompt: (_, s) => {
            signal = s
            return new Promise(resolve => s.addEventListener('abort', () => resolve({accepted:false})))
          }}
          await plugin.apply(ctx, {...config, ...desktop})
          const old = tools.get('bridge_health')
          const rejected = assert.rejects(health(), stopped)
          await until(() => signal)
          await unload()
          await rejected
          assert.equal(signal.aborted, true)
          const replacement = await import('./index.mjs?generation=2')
          await replacement.apply(ctx, {...config, ...desktop})
          await assert.rejects(old.execute({}, {agent:{id:'owner'}}), stopped)
          assert.equal(children.length, 1)
          assert.equal(await health(), children[1].pid)
          assert.equal(children.length, 2)
          await unload()
        """, worker="""
from pathlib import Path
req = json.loads(input())
if not Path("loaded").exists():
    Path("loaded").touch()
    print(json.dumps(dict(event="generation", generation="g")))
    print(json.dumps(dict(event="question", requestId="q", agent=req["agent"], question="probe",
                          questionId="q", generation="g", expiresAt=int(time.time()*1000)+5000)))
    time.sleep(120)
else:
    print(json.dumps(dict(id=req["id"], value=os.getpid())))
    sys.stdin.read()
""")

    def test_missing_python(self):
        self.host("""
          await plugin.apply(ctx, {...config, python:'./nonexistent-python'})
          assert.equal(children.length, 0)
          await assert.rejects(health(), stopped)
          assert.ok(warnings.some(w => w.includes('ENOENT')))
          await assert.rejects(health(), stopped)
          assert.equal(children.length, 1)
          assert.equal(children[0].pid, undefined)
          await ordinary('owner')
          await unload()
          await ordinary('second')
        """)

    def test_hung_worker_rejects_all_pending(self):
        self.host("""
          await plugin.apply(ctx, {...config, requestTimeoutMs:1200})
          const pending = Promise.all([assert.rejects(health(), stopped), assert.rejects(health(), stopped)])
          await until(() => existsSync('received'))
          await ordinary('second')
          await pending
          assert.equal(JSON.parse(readFileSync('received', 'utf8')).tool, 'bridge_health')
          assert.equal(warnings.filter(w => w.includes('request timed out')).length, 1)
          await gone(children[0].pid)
          await assert.rejects(health(), stopped)
          assert.equal(children.length, 1)
          await ordinary('owner')
          await unload()
        """, worker=HUNG_WORKER)

    def test_game_offline(self):
        self.host("""
          await plugin.apply(ctx, {...config, ...desktop})
          for (let i=0; i<2; i++) {
            await assert.rejects(health(), /GB_HELP\\[connection\\]/)
            await ordinary('owner')
          }
          assert.equal(children.length, 1)
          assert.equal(children[0].exitCode, null)
          assert.ok(!existsSync('pet.pid'))
          await unload()
        """, offline=True)

    def test_pet_crash_during_cue(self):
        self.host("""
          await plugin.apply(ctx, {...config, ...desktop})
          assert.equal((await health()).sessionId, game)
          assert.equal((await express('ready')).windowHandled, true)
          const first = petPid()
          const start = performance.now()
          const result = await express('crash')
          assert.equal(result.windowHandled, false)
          assert.equal(result.displayed, null)
          const elapsed = performance.now() - start
          assert.ok(elapsed < 2000, 'Waited for dead pet: ' + elapsed + ' ms')
          await gone(first)
          await ordinary('second')
          assert.equal((await health()).sessionId, game)
          assert.equal((await express('back')).displayed, 'back')
          const second = petPid()
          assert.notEqual(second, first)
          assert.equal(children.length, 1)
          await unload()
          await gone(second)
        """)

    def test_legacy_startup_timeout_isolated(self):
        self.host("""
          const boot = plugin.apply(ctx, {...config, startupTimeoutMs:1200})
          await until(() => existsSync('received'))
          await ordinary('owner')
          await boot
          assert.equal(JSON.parse(readFileSync('received', 'utf8')).list, true)
          assert.ok(warnings.some(w => w.includes('startup timed out')))
          assert.deepEqual([...tools.keys()], ['echo'])
          await gone(children[0].pid)
          await ordinary('owner')
          await unload()
          await ordinary('second')
        """, worker=HUNG_WORKER, legacy=True)

    def test_legacy_worker_dies_during_registration(self):
        self.host("""
          await plugin.apply(ctx, config)
          assert.ok(warnings.some(w => w.includes('registration failed')))
          assert.deepEqual([...tools.keys()], ['echo'])
          await gone(children[0].pid)
          await ordinary('owner')
          await unload()
          await ordinary('second')
        """, worker="input()\nsys.exit(17)\n", legacy=True)


if __name__ == "__main__":
    unittest.main()
