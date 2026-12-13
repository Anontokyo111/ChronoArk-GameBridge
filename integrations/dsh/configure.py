"""Generate a local Cordis bundle without changing the desktop profile."""
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys

HERE = Path(__file__).resolve().parent


def configure(client, slot, port=18765):
    if not re.fullmatch(r"Save[1-9][0-9]*",slot):
        raise ValueError("Expected a save slot such as Save3.")
    root = client.resolve(strict=True)
    python = root/".venv/Scripts/python.exe"
    app = root/"app"
    if not python.is_file() or not (app/"bridge_mcp.py").is_file():
        raise RuntimeError("Run Setup.cmd in GameBridge-Connect first.")
    subprocess.run([python, "-I", "-X", "utf8", "-c",
                    "import sys;sys.path.insert(0,sys.argv[1]);import bridge_mcp;"
                    "sys.path.insert(0,sys.argv[2]);import desktop_pet as d;d.build(d.HERE)",
                    str(app),str(HERE)],check=True)
    target=HERE/"DSH-Plugin"
    target.mkdir(exist_ok=True)
    name="@local/chronoark-companion"
    plugin={"name":name, "type":"module","private":True,"version":"0.2.0","exports":{".":"./index.mjs"},
            "dsh":{"bundle":{"patch":"./cordis.patch.yml"}}}
    cfg={"port":port,"python":str(python),"clientApp":str(app),"playSlot":slot,"companion":str(HERE),"desktop":True}
    patch=[{"insert":[{"id":"chronoark-companion","name":name,"inject":["tools","sessionController"],"config":cfg}]}]
    (target/"index.mjs").write_text("export * from "+json.dumps((HERE/"index.mjs").as_uri())+"\n",encoding="utf8")
    for file, data in [("package.json",plugin),("cordis.patch.yml",patch)]:
        (target/file).write_text(json.dumps(data,indent=2),encoding="utf8")
    print("DSH NEXT local bundle:",target)


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("--client",type=Path,default=HERE.parent/"GameBridge-Connect")
    parser.add_argument("--slot")
    parser.add_argument("--port",type=int,default=18765)
    args=parser.parse_args()
    configure(args.client,args.slot or input("Slot such as Save3: ").strip(),args.port)
