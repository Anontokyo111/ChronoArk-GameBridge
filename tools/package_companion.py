"""Prepare the optional DSH UI without packaging model files or running an installer."""
from pathlib import Path
import sys
from zipfile import ZipFile, ZIP_DEFLATED

ROOT=Path(__file__).resolve().parents[1]
BASE=ROOT/"integrations/dsh"
FILES=("Actor.cs","Beacon.cs","AvatarLayer.cs","DesktopPet.cs","cubism_worker.py","desktop_pet.py",
       "worker.py","index.mjs","tools.json","configure.py","COMPANION.md")


def build(path):
    prefix="GameBridge-Companion/"
    with ZipFile(path,"x",ZIP_DEFLATED) as z:
        for name in FILES:
            z.write(BASE/name,prefix+name)
        z.write(ROOT/"bridge_control/feedback.py", prefix+"companion_feedback.py")
        z.write(ROOT/"LICENSE",prefix+"LICENSE")
        z.writestr(prefix+"Configure.cmd",b'@echo off\r\npy -3.11 -I -X utf8 "%~dp0configure.py"\r\npause\r\n')


if __name__=="__main__":
    build(Path(sys.argv[1]))
