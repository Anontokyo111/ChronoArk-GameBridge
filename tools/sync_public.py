"""Compare tracked release inputs and optionally materialize a separate, reviewable candidate."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
MANIFEST = "ChronoArkMod.json"
VERSIONS = {
    "src/Host/Plugin.cs": ('[PluginConfig("ChronoArkGameBridge", "LocalResearch", "{}")]',),
    "src/Protocol/CommandModels.cs": ('internal const string ModVersion = "{}";',),
    "tools/package_v14.py": ('(MOD, "{}")', '"GameBridge-{}-"'),
}
if __package__:
    from .package_companion import FILES
else:
    from package_companion import FILES

EXTRA = {"bridge_control/pet_chat.py", "tools/companion_pet.py", "tools/package_companion.py", "tools/dsh_next.py", "test_wave2.py",
         *("integrations/dsh/"+name for name in (*FILES, "PreviewCheck.cs", "check.py", "test_loop.py")),
         "tools/resolve_unknown.py", "docs/LIVE_BUG_REGISTRY.md", "test_wave1.py", "tools/package_lite.py","tools/verify.ps1", "tools/verify_python.py", ".github/workflows/verify.yml",
         "tests/fixtures/draw_parity.json", "tools/antigravity_setup.py", "tools/sync_public.py",
         "tools/setup_connect.py", "test_release.py", "release/CONNECT.md", "release/WORKSHOP.md"}
ANTIGRAVITY = "integrations/antigravity"
PRIVATE = re.compile(rb"(?i)[A-Z]:[\\/]+Users[\\/]|(?<![A-Za-z0-9._-])/(?:home|Users)/|\b7656119[0-9]{10}\b|sk-[A-Za-z0-9_-]{24,}|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{22,}|BEGIN [A-Z ]*PRIVATE KEY")


def git(root, *args):
    return subprocess.check_output(["git", "-C", str(root), *args]).decode("utf8").strip()


def tracked(root):
    if Path(git(root, "rev-parse", "--show-toplevel")).resolve() != root:
        raise ValueError("Expected an independent checkout")
    return set(git(root, "ls-files", "-z").rstrip("\0").split("\0"))


def version(root):
    metadata = json.loads((root / MANIFEST).read_bytes())
    value = metadata["Version"]
    if metadata["id"] != "LocalResearch_ChronoArkGameBridge" or not re.fullmatch(r"\d+\.\d+\.\d+", value):
        raise ValueError("Unexpected product or version")
    return value


def inject(name, data, source, target):
    for pattern in VERSIONS.get(name, ()):
        literal = pattern.format(source).encode()
        if data.count(literal) != 1:
            raise ValueError("Unexpected release constant in " + name)
        data = data.replace(literal, pattern.format(target).encode())
    return data


def read(root, name):
    path = root / name
    if path.resolve() != path or not path.is_file():
        raise ValueError("Unsafe or missing input " + name)
    return path.read_bytes()


def digest(data):
    return hashlib.sha256(data).hexdigest() if data is not None else None


def normalized(data):
    if data and data.startswith(b"\0\0\1\0"):
        return data  # ICO resources are byte-exact.
    return None if data is None else data.decode("utf-8-sig").replace("\r\n", "\n")


def compare(public, stage=False):
    if public == ROOT or git(public, "status", "--porcelain"):
        raise ValueError("Choose a separate clean public checkout")
    source, target = version(ROOT), version(public)
    dev, released = tracked(ROOT), tracked(public)
    # Reject untracked runtime additions instead of silently building an incomplete package.
    for root, files in ((ROOT, dev), (public, released)):
        for folder, glob in (("src", "*.cs"), ("bridge_control", "*.py"),
                             ("tests_csharp", "*.cs"), (ANTIGRAVITY, "*")):
            extra = {p.relative_to(root).as_posix() for p in (root/folder).rglob(glob)
                     if p.is_file() or p.is_symlink()} - files
            if extra:
                raise ValueError("Review untracked inputs: " + str(sorted(extra)))
    managed = {n for n in released if Path(n).suffix in {".cs", ".py", ".mjs", ".ps1"}}
    managed |= {n for n in dev if (n.startswith(("src/", "tests_csharp/")) and n.endswith(".cs"))
                or (n.startswith(("bridge_control/", "tests/")) and n.endswith(".py"))
                or n.startswith(ANTIGRAVITY + "/")}
    managed |= EXTRA
    missing = managed - dev
    if missing:
        raise ValueError("Missing development inputs, review removals manually: " + str(sorted(missing)))
    changes = {}
    for name in sorted(managed):
        data = inject(name, read(ROOT, name), source, target)
        original = read(public, name) if name in released else None
        if normalized(data) != normalized(original):
            changes[name] = data
    # Include unchanged public files outside the managed inputs in both modes.
    candidate = {}
    for name in sorted(released | changes.keys()):
        if name.lower().endswith(".dll"):
            raise ValueError("DLL in public candidate: " + name)
        data = changes[name] if name in changes else read(public, name)
        if PRIVATE.search(data):
            raise ValueError("Private content requires review: " + name)
        if stage:
            candidate[name] = data
    folder = ROOT / "dist/public-sync"
    folder.mkdir(parents=True, exist_ok=True)
    out = Path(tempfile.mkdtemp(dir=folder))
    report = dict(dev=git(ROOT, "rev-parse", "HEAD"), public=git(public, "rev-parse", "HEAD"),
                  dirty=bool(git(ROOT, "status", "--porcelain")), devVersion=source, targetVersion=target, inputs=len(managed),
                  productionCs=sum(n.startswith("src/") and n.endswith(".cs") for n in managed),
                  changes={n: {"before": digest(read(public,n)) if n in released else None,
                               "after": digest(b)} for n,b in changes.items()})
    if stage:
        dest = out / "candidate"
        for name, data in candidate.items():
            path = dest / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
        for name in managed:
            if normalized(read(dest, name)) != normalized(inject(name, read(ROOT, name), source, target)):
                raise ValueError("Staged source mismatch: " + name)
        report["candidate"] = str(dest)
    (out/"report.json").write_text(json.dumps(report, indent=2), encoding="utf8")
    print(out/"report.json")
    print(report["productionCs"], "production C# files,", len(changes), "different release inputs")
    return bool(changes)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("public", type=Path)
    parser.add_argument("--stage", action="store_true")
    args = parser.parse_args()
    changed = compare(args.public.resolve(strict=True), args.stage)
    if changed and not args.stage:
        raise SystemExit(1)
