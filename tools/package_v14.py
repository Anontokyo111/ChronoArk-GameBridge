"""Package the runtime files and license notices after a clean, tested v1.4 build."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import zipfile

ROOT = Path(__file__).resolve().parents[1]
MOD = "LocalResearch_ChronoArkGameBridge"
FILES = ("ChronoArkMod.json", "cover.png", "LICENSE.Harmony.txt", "Assemblies/0Harmony.dll",
         "Assemblies/ChronoArkGameBridge.dll")


def digest(data):
    return hashlib.sha256(data).hexdigest()


def check_shipping(data):
    # AssemblyDescription is serialized as UTF-8 in the CLR custom attribute blob.
    if b"DEV_QA_AUTO_GRANT" in data or b"QaBinding" in data:
        raise ValueError("Dev-QA DLL cannot ship. Rebuild with default build.ps1 first.")


def check_workshop(files):
    expected = {MOD + "/" + path for path in (*FILES, "LICENSE.GameBridge.txt")}
    if set(files) != expected:
        raise ValueError("Unexpected or missing workshop files")
    for name, data in files.items():
        if name.endswith(".dll"):
            check_shipping(data)
    meta = json.loads(files[MOD + "/ChronoArkMod.json"])
    if (meta.get("id") != MOD or meta.get("Visibility") != "Private"
            or meta.get("OnlyUploadFiles", False) is not False
            or meta.get("Cover") != "cover.png" or any("workshopid" in k.lower() for k in meta)):
        raise ValueError("Only a new private item with a relative cover can be staged")
    png = files[MOD + "/cover.png"]
    if not png.startswith(b"\x89PNG\r\n\x1a\n") or len(png) >= 1024 * 1024 or png != (ROOT/"release/cover.png").read_bytes():
        raise ValueError("Missing, modified or oversized preview")


def package():
    def git(*args):
        return subprocess.check_output(["git", *args], cwd=ROOT, text=True).strip()

    existing = ROOT / "dist" / MOD / "Assemblies/ChronoArkGameBridge.dll"
    if existing.exists():
        check_shipping(existing.read_bytes())
    if git("status", "--porcelain", "--", "src", "*.ps1", "ChronoArkMod.json", "release/cover.png", "LICENSE", "tools/package_v14.py"):
        raise SystemExit("Uncommitted build inputs")
    parser = argparse.ArgumentParser()
    parser.add_argument("--game-directory")
    options = parser.parse_args()
    build = ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "build.ps1"]
    if options.game_directory:
        build.extend(["-GameDirectory", options.game_directory])
    # Avoid inheriting incompatible PowerShell Core modules in Windows PowerShell.
    env = os.environ.copy()
    env.pop("PSMODULEPATH", None)
    subprocess.run(build, cwd=ROOT, env=env, check=True)
    source = ROOT / "dist" / MOD
    files = {MOD + "/" + name: (source / name).read_bytes() for name in FILES}
    files[MOD + "/LICENSE.GameBridge.txt"] = (ROOT / "LICENSE").read_bytes()
    check_workshop(files)
    manifest = (ROOT / FILES[0]).read_bytes()
    meta = json.loads(manifest)
    if (meta["id"], meta["Version"]) != (MOD, "1.4.2") or files[MOD + "/" + FILES[0]] != manifest:
        raise SystemExit("Unexpected manifest. Rebuild first.")
    if any(not data or (path.endswith(".dll") and not data.startswith(b"MZ"))
           for path, data in files.items()):
        raise SystemExit("Invalid build output")
    commit = git("rev-parse", "HEAD")
    target = ROOT / "dist" / ("GameBridge-1.4.2-" + commit[:8] + ".zip")
    with zipfile.ZipFile(target, "w") as archive:
        for path, data in files.items():
            archive.writestr(zipfile.ZipInfo(path), data, compress_type=zipfile.ZIP_DEFLATED)
    with zipfile.ZipFile(target) as archive:
        if archive.namelist() != list(files) or any(archive.read(k) != v for k, v in files.items()):
            raise SystemExit("Archive verification failed")
    report = {"checkout": commit, "archive": target.name, "sha256": digest(target.read_bytes()),
              "files": {k: digest(v) for k, v in files.items()}}
    target.with_suffix(".json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(target, report["sha256"])


if __name__ == "__main__":
    package()
