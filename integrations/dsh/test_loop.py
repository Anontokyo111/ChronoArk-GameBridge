"""Offline integration test. Replace only the game transport and the DSH conversation."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent

# Run the real event listener. Drive WPF controls inside this test process only.
DRIVER = """
using System;
using System.Windows;
using System.Windows.Controls;
using System.IO;
class LoopEntry {
 [STAThread] static void Main(){Preview.Loop();}
}
partial class Preview {
 public static void Loop(){
  File.WriteAllText("loop.pid", System.Diagnostics.Process.GetCurrentProcess().Id.ToString());
  var app=new Application();
  w=(DesktopPet)Activator.CreateInstance(typeof(DesktopPet),flags,null,new object[]{""},null);
  w.Show();
  new System.Threading.Thread(()=>typeof(DesktopPet).GetMethod("Listen",flags).Invoke(w,null)){IsBackground=true}.Start();
  var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(80)};
  int phase=0, ticks=0;
  timer.Tick+=(s,e)=>{
   if(++ticks>200)throw new TimeoutException("phase "+phase);
   if(phase==0 && Get<Button>("ask").IsEnabled && Get<TextBlock>("speech").Text=="画面变了，我会先重新查看。"){
    Assert(Get<Border>("bubble").IsVisible);
    Assert(Get<TextBlock>("history").Text.Contains("画面变了"));
    Click("ask");Get<TextBox>("input").Text="HP?";phase++;
   }else if(phase==1 && Get<string>("mode")=="draining"){
    Assert(!Get<Button>("submit").IsEnabled && !Get<Button>("pilot").IsEnabled);
    File.WriteAllText("drained","1");
   }else if(phase==1 && Get<Button>("submit").IsEnabled){
    Click("submit");phase++;
   }else if(phase==2 && Get<TextBox>("input").Text=="" && Get<TextBlock>("speech").Text=="13 HP"){
    Assert(Get<Border>("panel").IsVisible);Click("pilot");phase++;
   }
  };
  timer.Start();app.Run(w);
 }
}
"""

WORKER = """
import asyncio,sys,os
from pathlib import Path
from types import SimpleNamespace
sys.path.insert(0,os.environ["COMPANION_SRC"])
import worker,desktop_pet,bridge_mcp
root=Path.cwd()
game="b"*32
hold=root/"ChronoArkGameBridge"/("human-"+game+".hold")
class Fixture:
    def __init__(self,*args):
        self.governance=SimpleNamespace(state=SimpleNamespace(value="AUTONOMOUS"))
    def health(self):
        return dict(ok=True,protocolVersion=bridge_mcp.PROTOCOL_VERSION,schemaVersion=1,sessionId=game,
                    requiresPlayerGrant=True,writeSlot="Save3",actionInFlight=hold.exists() and not (root/"drained").exists(),humanControl=hold.exists())
    def world_snapshot(self):
        return dict(sessionId=game,sceneMode="field",stateHash="after" if (root/"changed").exists() else "before",
                    activeSaveSlot=dict(slotName="Save3",index=2),economy=dict(gold=13 if (root/"changed").exists() else 25))
bridge_mcp.GameBridgeClient=Fixture
desktop_pet.request=lambda _,route: {"/health":Fixture().health,"/world-snapshot":Fixture().world_snapshot}[route]()
desktop_pet.build=lambda _:[root/"Loop.exe"]
asyncio.run(worker.run(SimpleNamespace(play_slot="Save3",desktop=True,companion=root)))
"""

HOST = r"""
import {apply} from './index.mjs'
import assert from 'node:assert/strict'
import {writeFileSync} from 'node:fs'
const game='b'.repeat(32), tools={}, prompts=[]
let stop
await apply({effect:f=>{stop=f()},tools:{register:t=>tools[t.name]=t},
  sessionController:{prompt:async p=>{prompts.push(p);return {accepted:true}}}},
  {python:process.argv[1],desktop:true,playSlot:'Save3',companion:process.cwd(),clientApp:process.argv[2]})
const call=(n,args={})=>tools['bridge_'+n].execute(args,{agent:{id:'owner'}})
const observe=()=>call('observe',{session_id:game,scene:'world'})
async function expectPrompt(mode) {
  for(let i=0;i<200&&!prompts.length;i++)await new Promise(r=>setTimeout(r,60))
  const p=prompts.shift()
  assert.equal(p?.mode,mode)
  assert.equal(p.sessionId,'owner')
  return p.content[0].text
}
try{
  assert.equal((await call('health')).humanControl,false)
  const before=await observe()
  await assert.rejects(call('choices',{session_id:game,revision:'obsolete',command_type:'camp_open'}),/GB_HELP\[refresh\]/)
  assert.match(await expectPrompt('steer'),/HP\?/)
  assert.equal((await call('health')).humanControl,true)
  writeFileSync('changed','1')
  await observe()
  assert.equal((await call('express',{session_id:game,speech:'13 HP'})).windowHandled,true)
  await expectPrompt('followup')
  assert.equal((await call('health')).humanControl,false)
  const after=await observe()
  assert.ok(after.revision && after.revision!==before.revision)
  assert.equal(before.view.economy.gold,25)
  assert.equal(after.view.economy.gold,13)
  assert.equal(prompts.length,0)
  console.log('PASS WPF question -> steer -> visible answer -> handback -> full refresh')
} finally {stop()}
"""

def run():
    import _winapi
    fw=Path(os.environ["WINDIR"])/"Microsoft.NET/Framework64/v4.0.30319"
    refs=["/r:"+str(fw/"WPF"/(n+".dll")) for n in ("PresentationFramework","PresentationCore","WindowsBase")]
    with tempfile.TemporaryDirectory() as tmp:
        base=Path(tmp)
        (base/"Loop.cs").write_text(DRIVER,encoding="utf8")
        (base/"worker.py").write_text(WORKER,encoding="utf8")
        for name in ("index.mjs", "tools.json"):
            (base/name).write_bytes((HERE/name).read_bytes())
        subprocess.run([fw/"csc.exe","/nologo","/platform:x64","/main:LoopEntry","/codepage:65001",
                        "/out:Loop.exe","/r:System.Xaml.dll","/r:System.Web.Extensions.dll",*refs,
                        *(HERE/n for n in ("DesktopPet.cs","Actor.cs","AvatarLayer.cs","Beacon.cs","PreviewCheck.cs")),"Loop.cs"],
                       cwd=tmp,check=True)
        subprocess.run(["node","--input-type=module","-e",HOST,sys.executable,HERE.parents[1]],cwd=tmp,
                       env=dict(os.environ,LOCALAPPDATA=tmp,COMPANION_SRC=str(HERE),GB_AVATAR="gemini"),
                       timeout=40,check=True)
        if list((base / "ChronoArkGameBridge" / "companion").glob("cues-*")):
            raise AssertionError("Desktop worker left temporary cue directories")
        # Check process termination separately from Windows releasing its image.
        pid = int((base / "loop.pid").read_text())
        try:
            handle = _winapi.OpenProcess(0x00100000, False, pid)  # SYNCHRONIZE
        except OSError as exc:
            if exc.winerror != 87:  # ERROR_INVALID_PARAMETER for a departed PID
                raise
        else:
            try:
                if _winapi.WaitForSingleObject(handle, 300) != _winapi.WAIT_OBJECT_0:
                    raise AssertionError("WPF still running after worker shutdown")
            finally:
                _winapi.CloseHandle(handle)
        deadline = time.monotonic() + 3
        while True:
            try:
                (base / "Loop.exe").unlink()
                break
            except PermissionError:
                if time.monotonic() >= deadline:
                    raise
                time.sleep(0.01)

if __name__=="__main__":
    run()
