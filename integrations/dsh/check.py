"""Run with Python 3.11 and requirements-mcp.txt. No game or DSH credentials required."""
import json
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from tools.dsh_next import native_entry, export_bundle
import tempfile


class NativeTests(unittest.TestCase):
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
                expected = {"bridge_health", "bridge_observe", "bridge_result", "bridge_inspect", "bridge_release"}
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
