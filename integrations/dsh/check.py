"""Run with Python 3.11 and requirements-mcp.txt. No game or DSH credentials required."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from tools.dsh_next import native_entry, export_bundle

HERE = ROOT / "integrations/dsh"
HOST = """
import assert from 'node:assert/strict'
import cp from 'node:child_process'
import {syncBuiltinESMExports} from 'node:module'
import {readFileSync} from 'node:fs'
const spawn = cp.spawn, children = [], tools = {}, warnings = []
cp.spawn = (...args) => {
    const child = spawn(...args)
    children.push(child)
    return child
}
syncBuiltinESMExports()
const {apply} = await import('./index.mjs')
let close
const ctx = {tools:{register:t=>{assert.ok(!tools[t.name]); tools[t.name]=t}}, effect:f=>{close=f()},
             logger:{warn:s=>warnings.push(s)}}
const config = {python:process.argv[1]}
const call = name => tools[name].execute({}, {agent:{id:'owner'}})
"""


def run_host(folder, script, timeout=30):
    result = subprocess.run(["node", "--input-type=module", "-e", HOST + script, sys.executable],
                            cwd=folder, stdout=subprocess.PIPE, timeout=timeout, check=True)
    return json.loads(result.stdout)


class NativeTests(unittest.TestCase):
    def test_lazy_hung_worker(self):
        self.check_shutdown("input()\ntime.sleep(60)", """
            await apply(ctx, {...config, requestTimeoutMs:350})
            assert.equal(children.length, 0)
            await assert.rejects(call('bridge_health'), /original receipts/)
            const stopped = Date.now()
            assert.ok(warnings.some(s=>s.includes('timed out')))
            await assert.rejects(call('bridge_health'), /original receipts/)
        """, manifest=True)

    def test_missing_python_session_survives(self):
        self.assertTrue(run_host(HERE, """
            ctx.tools.register({name:'echo', execute:(_, exec)=>exec.agent.id})
            await apply(ctx, {python:'./missing-python'})
            await assert.rejects(call('bridge_health'), /original receipts/)
            assert.equal(await call('echo'), 'owner')
            close()
            assert.equal(await tools.echo.execute({}, {agent:{id:'second'}}), 'second')
            console.log(true)
        """))

    def test_cold_restart_hot_reload_and_offline_game(self):
        import socket
        with socket.socket() as offline:
            offline.bind(('127.0.0.1', 0))
            for _ in range(2):
                self.assertEqual(run_host(HERE, """
                    for (let i=0; i<2; i++) {
                        const plugin = await import('./index.mjs?generation='+i)
                        await plugin.apply(ctx, {...config, port:PORT})
                        assert.equal(children.length, i)
                        const health = await call('bridge_health').catch(e=>({error:e.message}))
                        assert.ok(health.ok===false || /connect|refused|10061|unavailable/i.test(health.error),JSON.stringify(health))
                        assert.equal(children.length, i+1)
                        const old = tools.bridge_health
                        const exited = new Promise(resolve=>children[i].once('exit',resolve))
                        close()
                        close()
                        children[i].ref()
                        await exited
                        await assert.rejects(old.execute({}, {agent:{id:'owner'}}), /original receipts/)
                        // Cordis disposes the old context's registrations.
                        for (const key of Object.keys(tools)) delete tools[key]
                    }
                    console.log(children.length)
                """.replace('PORT', str(offline.getsockname()[1])), timeout=50), 2)


    def test_lazy_bundle(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp) / "bundle"
            export_bundle(folder, native_entry("Save3"))
            ms = run_host(folder, """
                const [{insert:[entry]}] = JSON.parse(readFileSync('./cordis.patch.yml'))
                const start = performance.now()
                const boot = apply(ctx, entry.config)
                assert.equal(Object.keys(tools).length, 10)
                await boot
                const elapsed = performance.now() - start
                assert.equal(children.length, 0)
                try {
                    // Both real worker calls must hit the ownership guard without touching a game.
                    await Promise.all(['bridge_choices','bridge_inspect'].map(name =>
                        assert.rejects(call(name), /Observe the current scene first/)))
                    assert.equal(children.length, 1)
                } finally { close() }
                console.log(elapsed)
            """)
            self.assertLess(ms, 500)
            print(f"Lazy bundle apply {ms:.2f} ms, 0 boot / 1 concurrent worker")

    def test_manifest_matches_worker(self):
        with tempfile.TemporaryDirectory() as tmp:
            for slot, desktop in [(None, False), ("Save3", False), (None, True), ("Save3", True)]:
                with self.subTest(slot=slot, desktop=desktop):
                    args = ["--play-slot", slot] if slot else []
                    if desktop:
                        args += ["--desktop", "--companion", str(HERE)]
                    result = subprocess.run([sys.executable, "-B", "-X", "utf8", HERE / "worker.py", *args],
                                            env=dict(os.environ, LOCALAPPDATA=tmp, GB_CONNECT_APP=str(ROOT)),
                                            input=b'{"id":1,"list":true}\n', capture_output=True, timeout=30, check=True)
                    config = dict(playSlot=slot, desktop=desktop, companion=tmp if desktop else None)
                    registered = run_host(HERE, "await apply(ctx," + json.dumps(config) + """)
                        close()
                        assert.equal(children.length, 0)
                        console.log(JSON.stringify(Object.values(tools).map(
                            ({name,description,parameters})=>({name,description,parameters}))))
                    """)
                    self.assertEqual(registered, json.loads(result.stdout)["value"])

    def check_shutdown(self, worker, script, manifest=False):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            (folder / "index.mjs").write_bytes((HERE / "index.mjs").read_bytes())
            if manifest:
                (folder / "tools.json").write_bytes((HERE / "tools.json").read_bytes())
            (folder / "worker.py").write_text("import json, os, sys, time\n" + worker, encoding="utf8")
            # No process.exit() or keepalive timer. Check actual Node exit from outside.
            pid, stopped = run_host(folder, script + """
                close()
                assert.equal(children.length, 1)
                assert.ok(children[0].killed)
                console.log(JSON.stringify([children[0].pid, stopped]))
            """, timeout=5)
            elapsed = time.time_ns() // 1_000_000 - stopped
            self.assertLess(elapsed, 300)
            subprocess.run(["node", "-e", """
                try { process.kill(Number(process.argv[1]), 0) }
                catch (e) { if(e.code==='ESRCH') process.exit(0); throw e }
                throw Error('Worker still running')
            """, str(pid)], check=True, timeout=5)
            print(f"{self._testMethodName} Node exit {elapsed} ms, worker gone")

    def test_legacy_boot_timeout(self):
        self.check_shutdown("time.sleep(60)", """
            const start = performance.now()
            await apply(ctx, {...config, startupTimeoutMs:350})
            const stopped = Date.now()
            assert.ok(performance.now()-start < 1000)
            assert.ok(warnings.some(s=>s.includes('timed out')))
            assert.equal(Object.keys(tools).length, 0)
        """)

    def test_legacy_invalid_worker(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            (folder / "index.mjs").write_bytes((HERE / "index.mjs").read_bytes())
            (folder / "worker.py").write_text("input()\nprint('invalid JSON')\nimport time\ntime.sleep(60)\n")
            self.assertEqual(run_host(folder, """
                await apply(ctx, {python:'./missing-python'})
                assert.ok(warnings.length)
                warnings.length = 0
                await apply(ctx, config)
                assert.ok(warnings.length)
                assert.ok(children[1].killed)
                console.log(Object.keys(tools))
            """, timeout=5), [])

    def test_host_eof_during_import(self):
        with tempfile.TemporaryDirectory() as tmp:
            (Path(tmp) / "bridge_mcp.py").write_text("import time\nprint('loading', flush=True)\ntime.sleep(10)\n")
            with subprocess.Popen([sys.executable, "-B", HERE / "worker.py"],
                                  env=dict(os.environ, GB_CONNECT_APP=tmp, GB_DSH_HOST="1"),
                                  stdin=subprocess.PIPE, stdout=subprocess.PIPE) as worker:
                try:
                    self.assertEqual(worker.stdout.readline().strip(), b"loading")
                    worker.stdin.close()
                    self.assertEqual(worker.wait(timeout=1), 0)
                finally:
                    if worker.poll() is None:
                        worker.kill()

    def test_force_close(self):
        self.check_shutdown("""
req = json.loads(input())
sys.stderr.write('x' * 1000000)
print(json.dumps(dict(id=req['id'], value=os.getpid())), flush=True)
sys.stdin.read()
time.sleep(60)
""", """
            await apply(ctx, config)
            assert.equal(await call('bridge_health'), children[0].pid)
            const pending = assert.rejects(call('bridge_health'), /original receipts/)
            await new Promise(resolve=>setImmediate(resolve))
            const stopped = Date.now()
            close()
            await pending
            await assert.rejects(call('bridge_health'), /original receipts/)
        """, manifest=True)

    def test_disconnect_never_replays(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            for name in ("index.mjs", "tools.json"):
                (folder / name).write_bytes((HERE / name).read_bytes())
            (folder / "worker.py").write_text("input()\n", encoding="utf8")
            self.assertEqual(run_host(folder, """
                await apply(ctx, {...config, playSlot:'Save3'})
                await assert.rejects(call('bridge_act'), /original receipts/)
                await assert.rejects(call('bridge_act_batch'), /original receipts/)
                close()
                console.log(children.length)
            """), 1)

    def test_missing_session_controller(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            for name in ("index.mjs", "tools.json"):
                (folder / name).write_bytes((HERE / name).read_bytes())
            (folder / "worker.py").write_text("""
import json
req = json.loads(input())
print(json.dumps(dict(event='question', requestId='q', question='HP?')))
print(json.dumps(dict(id=req['id'], value=json.loads(input())['delivery'])))
""", encoding="utf8")
            self.assertIs(run_host(folder, """
                await apply(ctx, {...config, desktop:true})
                try { console.log(await call('bridge_health')) } finally { close() }
            """, timeout=5), False)

    def test_bundle_registration(self):
        for slot in (None, "Save3"):
            with self.subTest(slot=slot), tempfile.TemporaryDirectory() as tmp:
                folder = Path(tmp) / "gamebridge"
                export_bundle(folder, native_entry(slot))
                script = """
                    import {apply} from './index.mjs'
                    import {readFileSync} from 'node:fs'
                    const [{insert:[{config}]}] = JSON.parse(readFileSync('./cordis.patch.yml'))
                    let close
                    const names = []
                    await apply({tools:{register:t=>names.push(t.name)}, effect:f=>{close=f()}},config)
                    close()
                    console.log(JSON.stringify(names))
                """
                result = subprocess.run(["node", "--input-type=module", "-e", script], cwd=folder,
                                        text=True, capture_output=True, timeout=30, check=True)
                names = json.loads(result.stdout)
                expected = {"bridge_pet_reply", "bridge_health", "bridge_observe", "bridge_result", "bridge_inspect", "bridge_release"}
                if slot:
                    expected.update({"bridge_choices", "bridge_act", "bridge_act_batch", "bridge_reconcile"})
                self.assertEqual(set(names), expected)

    def test_write_needs_owner(self):
        req = dict(id=1, agent="new", tool="bridge_act", args={})
        result = subprocess.run([sys.executable, str(ROOT / "integrations/dsh/worker.py"), "--play-slot", "Save3"],
                                input=json.dumps(req) + "\n", text=True, capture_output=True,
                                timeout=30, check=True)
        self.assertIn("Observe", json.loads(result.stdout)["error"])


    def test_desktop_config(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp)
            (path / "companion.py").touch()
            item = native_entry("Save3", path, desktop=True, port=18766)["insert"][0]
            self.assertEqual(item["config"]["port"], 18766)
            self.assertTrue(item["config"]["desktop"])
            self.assertIn("sessionController", item["inject"])
            self.assertNotIn("desktop", native_entry(None, path, desktop=True)["insert"][0]["config"])
            self.assertNotIn("desktop", native_entry("Save3", path)["insert"][0]["config"])

    def test_pet_crash_replaced_on_health(self):
        import asyncio
        import io
        from types import SimpleNamespace as NS
        from unittest.mock import patch
        import desktop_pet
        import worker

        children = []
        spawn = subprocess.Popen

        def start(*args, **kwargs):
            child = spawn(*args, **kwargs)
            children.append(child)
            return child

        class Inbox:
            def get(self):
                if children:
                    self_test.assertEqual(children[-1].wait(timeout=5), 17)
                if len(children) < 2:
                    return dict(id=len(children), tool="bridge_health", agent="owner", args={})
                return None

        class Server:
            def tool(self):
                return lambda func: func

            async def list_tools(self):
                return []

            async def call_tool(self, name, params):
                health = dict(ok=True, sessionId="a"*32, humanControl=False, actionInFlight=False,
                              governanceState="AUTONOMOUS", writeSlot="Save3")
                return NS(is_error=False, content=[NS(text=json.dumps(health))])

        self_test = self
        out = io.StringIO()
        command = [sys.executable, "-c", "import sys; sys.stdin.readline(); sys.exit(17)"]
        with tempfile.TemporaryDirectory() as tmp, patch.dict(os.environ, GB_DSH_HOST="0"), \
                patch.object(worker, "host_inbox", Inbox()), patch.object(worker, "create_server", return_value=Server()), \
                patch.object(desktop_pet, "CACHE", Path(tmp)), patch.object(desktop_pet, "build", return_value=command), \
                patch.object(worker.Pet, "follow", return_value=None), patch.object(sys, "stdout", out), \
                patch.object(subprocess, "Popen", side_effect=start):
            asyncio.run(worker.run(NS(play_slot="Save3", desktop=True, companion=Path(tmp))))
        self.assertEqual(len(children), 2)
        for child in children:
            child.stdout.close()
            child.stdin.close()
        rows = [json.loads(line) for line in out.getvalue().splitlines()]
        self.assertEqual([row["value"]["ok"] for row in rows], [True, True])


    def test_desktop_lifecycle(self):
        import asyncio
        import io
        import os
        from types import SimpleNamespace as NS
        from unittest.mock import patch
        import worker

        game = "a" * 32
        args = dict(session_id=game)
        def tool(name, **params):
            return dict(id=name, tool=name, agent="player", args={**args, **params})

        def button(action):
            return dict(button=dict(action=action, question="HP?" if action=="question" else ""), session=game)

        class Server:
            def tool(self):
                return lambda func: func

            async def list_tools(self):
                return []

            async def call_tool(self, name, params):
                result = {"bridge_health": dict(sessionId=game, ok=True, humanControl=hold.exists(),
                                                requiresPlayerGrant=True, writeSlot=grant, actionInFlight=False, governanceState="AUTONOMOUS"),
                          "bridge_result": dict(httpStatus=200, verifiedNotStarted=status=="REJECTED",
                              result=dict(ok=status=="SUCCEEDED", commandId="old",
                                          status="REJECTED" if status=="UNBOUND" else status)),
                          "bridge_act": dict(httpStatus=200),
                          "bridge_inspect": dict(feedback=dict(kind="inspect", playerMessage="untrusted"))
                          }.get(name, {})
                return NS(is_error=False, content=[NS(text=json.dumps(result))])

        for slot, status, grant, resume in (("Save3", "SUCCEEDED", "Save3", True),
                                            ("Save3", "REJECTED", "Save3", True),
                                            ("Save3", "UNBOUND", "Save3", False),
                                            ("Save2", "SUCCEEDED", "Save3", False),
                                            ("Save3", "OUTCOME_UNKNOWN", "Save3", False),
                                            ("Save3", "SUCCEEDED", None, False),
                                            ("Save3", "SUCCEEDED", "Save1", False),
                                            ("title", "SUCCEEDED", None, False),
                                            ("intro", "SUCCEEDED", None, False),
                                            ("save_select", "SUCCEEDED", None, False),
                                            ("title", "SUCCEEDED", "Save3", False),
                                            ("field", "SUCCEEDED", None, False),
                                            ("external", "SUCCEEDED", "Save3", False)):
            with self.subTest(slot=slot,status=status), tempfile.TemporaryDirectory() as tmp:
                hold = Path(tmp)/"ChronoArkGameBridge"/("human-"+game+".hold")
                hold.parent.mkdir()
                world = dict(sessionId=game, activeSaveSlot=dict(slotName=slot, index=2))
                if slot == "external":
                    hold.write_text("human")
                    world["activeSaveSlot"]["slotName"] = "Save3"
                elif not slot.startswith("Save"):
                    world.update(sceneMode=slot, activeSaveSlot=None)
                notices = []
                pet = NS(api=NS(request=lambda *_:world), epoch=0, session=game, role="test",
                         send=notices.append, process=None, close=lambda:None, temp=NS(cleanup=lambda:None))
                steps = [tool("bridge_observe"), tool("bridge_inspect"), tool("bridge_inspect"),
                         tool("bridge_act", command_id="old"),
                         tool("bridge_act", command_id="no-refresh"), button("take"),
                         button("question"), button("handback"), tool("bridge_act", command_id="stale")]
                inp = io.StringIO("".join(json.dumps(s)+"\n" for s in steps))
                out = io.StringIO()
                with patch.object(worker,"create_server",return_value=Server()), patch.object(worker,"Pet",return_value=pet), \
                        patch.dict(os.environ, LOCALAPPDATA=tmp), patch.object(sys,"stdin",inp), patch.object(sys,"stdout",out):
                    asyncio.run(worker.run(NS(play_slot="Save3", desktop=True, companion=Path(tmp))))
                rows = [json.loads(s) for s in out.getvalue().splitlines()]
                events = [s for s in rows if "event" in s]
                self.assertEqual([s["event"] for s in events], ["question","handback"] if resume else ["question"])
                self.assertTrue(all(s["agent"]=="player" and s["last"]=="old" for s in events))
                released = status in ("SUCCEEDED", "REJECTED") and (slot=="Save3" or
                           (slot in ("intro","title","save_select") and not grant))
                self.assertEqual(hold.exists(), not released)
                if slot == "external":
                    self.assertEqual(hold.read_text(), "human")
                spoken = [n["speech"] for n in notices if n.get("source") == "NOTICE"]
                self.assertEqual(sum("说明暂时看不到" in line for line in spoken), 1)
                self.assertNotIn("untrusted", str(spoken))
                self.assertIn("Previous action invalidated", rows[4]["error"])
                self.assertIn("Control changed", rows[-1]["error"])


    @unittest.skipUnless(sys.platform=="win32", "WPF requires Windows")
    def test_window_interaction(self):
        import os
        fw=Path(os.environ["WINDIR"])/"Microsoft.NET/Framework64/v4.0.30319"
        refs=["/r:"+str(fw/"WPF"/(name+".dll")) for name in
              ("PresentationFramework", "PresentationCore", "WindowsBase")]
        with tempfile.TemporaryDirectory() as tmp:
            exe=Path(tmp)/"Preview.exe"
            subprocess.run([fw/"csc.exe","/nologo","/platform:x64","/main:Preview","/codepage:65001",
                            "/out:"+str(exe),"/r:System.Xaml.dll","/r:System.Web.Extensions.dll",
                            *refs,*sorted((ROOT/"integrations/dsh").glob("*.cs"))],check=True)
            result=subprocess.run([exe],cwd=tmp,capture_output=True,timeout=20,check=True,
                                  env=dict(os.environ,GB_AVATAR="gemini"))
            self.assertIn(b"PASS",result.stdout)
            self.assertTrue((Path(tmp)/"human.png").stat().st_size>1024)

    @unittest.skipUnless(sys.platform=="win32", "WPF requires Windows")
    def test_question_loop(self):
        from test_loop import run
        run()

    def test_face_interpolation(self):
        from cubism_worker import mix_pose
        pose={}
        for frame in range(30):
            mix_pose(pose,dict(expression="happy",lips=[80]*6),frame/30,frame/30,1/30)
        self.assertGreater(pose["smile"], .99)
        self.assertLess(pose["mouth"],.001)
        mix_pose(pose,dict(expression="worried"),1,0,1/30)
        self.assertGreater(pose["smile"],0)
        for frame in range(30):
            mix_pose(pose,dict(expression="worried"),1+frame/30,frame/30,1/30)
        self.assertLess(pose["smile"],-.79)
        self.assertLess(pose["up"],0)
        for fps in (15,30,60):
            pose={}
            for i in range(fps):
                mix_pose(pose,dict(expression="thinking"),i/fps,i/fps,1/fps)
            self.assertAlmostEqual(pose["lean"],-3.99635,places=4)

    def test_desktop_delivery(self):
        # Run the actual JS router against a fake worker and a fake DSH host.
        # Neither component connects to a game or model.
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            (base/"index.mjs").write_bytes((ROOT/"integrations/dsh/index.mjs").read_bytes())
            (base/"worker.py").write_text("""
import json, sys
def send(**fields):
    print(json.dumps(fields),flush=True)
req=json.loads(input())
send(id=req["id"],value=[])
event=dict(event="question",agent="owner",session="game",question="HP?",questionId="draft",requestId="one")
send(**event)
send(**event)
event.update(event="handback",requestId="two",last="original-action",questionId=None)
send(**event)
with open("proof.jsonl","w") as f:
    for line in sys.stdin:
        f.write(line)
        f.flush()
""", encoding="utf-8")
            script = """
import { apply } from './index.mjs'
import { readFileSync } from 'node:fs'
import assert from 'node:assert/strict'
let stop
const prompts=[]
const ctx={effect:f=>{stop=f()},sessionController:{prompt: async req=>{
    prompts.push(req)
    return {accepted:req.mode==='followup'}
}}}
await apply(ctx,{python:process.argv[1],desktop:true})
let proof=[]
for(let i=0;i<150;i++){
    try{proof=readFileSync('proof.jsonl','utf8').trim().split('\\n').map(JSON.parse)}catch{}
    if(proof.length>=2)break
    await new Promise(resolve=>setTimeout(resolve,20))
}
stop()
assert.deepEqual(prompts.map(p=>p.mode),['steer','followup'])
assert.ok(prompts.every(p=>p.sessionId==='owner'))
assert.match(prompts[0].content[0].text,/HP\\?/)
assert.match(prompts[1].content[0].text,/original-action/)
assert.deepEqual(proof.map(p=>[p.kind,p.delivery,p.questionId]),[['question',false,'draft'],['handback',true,null]])
"""
            subprocess.run(["node","--input-type=module","-e",script,sys.executable],cwd=base,check=True,timeout=15)


if __name__ == "__main__":
    unittest.main()
