"""Prepare the optional DSH UI without packaging model files or running an installer."""
import ast
from pathlib import Path
import re
import sys
from zipfile import ZipFile, ZIP_DEFLATED

ROOT=Path(__file__).resolve().parents[1]
BASE=ROOT/"integrations/dsh"
PET=("pet.ico","Actor.cs","Beacon.cs","AvatarLayer.cs","DesktopPet.cs","cubism_worker.py","desktop_pet.py")
FILES=(*PET, "worker.py","index.mjs","tools.json","configure.py","COMPANION.md")


def standalone_feedback(data):
    """Old Connect only needs worker.py's three presentation symbols, never receipt logic."""
    source = data.decode("utf-8-sig")
    parts = []
    for node in ast.parse(source).body:
        if (isinstance(node, ast.Assign) and len(node.targets) == 1
                and isinstance(node.targets[0], ast.Name) and node.targets[0].id == "MESSAGES"
                or isinstance(node, ast.FunctionDef) and node.name in ("tool_help", "explain")):
            parts.append(ast.get_source_segment(source, node))
    if len(parts) != 3:
        raise ValueError("Review standalone Companion feedback definitions")
    return ("\n\n\n".join(parts) + "\n").encode("utf-8")


def build(path):
    prefix="GameBridge-Companion/"
    with ZipFile(path,"x",ZIP_DEFLATED) as z:
        files = {name: BASE/name for name in FILES}
        files.update({"tools/companion_pet.py": ROOT/"tools/companion_pet.py",
                      "pet_chat.py": ROOT/"bridge_control/pet_chat.py",
                      "companion_feedback.py": ROOT/"bridge_control/feedback.py", "LICENSE": ROOT/"LICENSE"})
        for name, source in files.items():
            data = source.read_bytes()
            if name == "companion_feedback.py":
                data = standalone_feedback(data)
            if name.lower().endswith(".dll") or re.search(rb"(?i)[A-Z]:[\\/]+Users[\\/]|/(home|Users)/", data):
                raise ValueError("Review Companion input before publication: "+name)
            z.writestr(prefix+name, data)
        z.writestr(prefix+"Configure.cmd",b'@echo off\r\npy -3.11 -I -X utf8 "%~dp0configure.py"\r\npause\r\n')


if __name__=="__main__":
    build(Path(sys.argv[1]))
