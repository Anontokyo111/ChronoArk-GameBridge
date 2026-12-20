"""Compare tracked release inputs and optionally materialize a separate, reviewable candidate."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
MANIFEST = "ChronoArkMod.json"
CORE_RELEASE = "1.4.2-beta.5"
CORE_VERSION = CORE_RELEASE.split("-", 1)[0]
VERSIONS = {
    "src/Host/Plugin.cs": ('[PluginConfig("ChronoArkGameBridge", "LocalResearch", "{}")]',),
    "src/Protocol/CommandModels.cs": ('internal const string ModVersion = "{}";',),
    "tools/package_v14.py": ('(MOD, "{}")', '"GameBridge-{}-"'),
}
if not __package__:
    sys.path.insert(0, str(ROOT))
from integrations.dsh.configure import COMPANION_VERSION
from tools.package_companion import FILES

SCRIPTS = {"build.ps1", "run_csharp_tests.ps1", "tools/verify.ps1"}
REGISTRY = "docs/LIVE_BUG_REGISTRY.md"
# Shared with the source ZIP. New tests need review even when not yet tracked upstream.
ROOT_TESTS = {
    "test_agent_observation.py", "test_agent_view.py", "test_arch_e002.py", "test_battle_snapshot_readonly.py",
    "test_batch_selector_and_e2e.py", "test_settlement_contract.py",
    "test_cross_process_seams.py", "test_docs_consistency.py", "test_draw_lifecycle.py", "test_e2e_camp_agent.py",
    "test_grant.py", "test_installer_resilience.py", "test_mcp_reliability.py", "test_observation_fuzz.py",
    "test_offline.py", "test_pet_resilience.py", "test_playagent_harness.py", "test_playagent_recovery.py",
    "test_playagent_resilience.py", "test_playagent_runner.py", "test_release.py", "test_save_sandbox.py",
    "test_settlement_fuzz.py", "test_task005_offline.py", "test_task006_governance.py", "test_tooltip_audit.py",
    "test_tooltip_readonly.py", "test_verify_python.py", "test_wave1.py", "test_wave2.py",
}
DESKTOP = {"integrations/dsh/" + name for name in (
    *FILES, "README.md", "PreviewCheck.cs", "check.py", "test_loop.py", "test_host_lifecycle.py", "test_pet_safety.py")}
EXTRA = {
    *ROOT_TESTS, *DESKTOP, *SCRIPTS, REGISTRY, "docs/MCP.md", "release/README.md", "release/CONNECT.md",
    "release/WORKSHOP.md", "bridge_control/pet_chat.py", "playagent_recovery.py", "tools/companion_pet.py",
    "tools/package_companion.py", "tools/dsh_next.py", "tools/save_sandbox.py", "tools/resolve_unknown.py",
    "tools/package_lite.py", "tools/verify_python.py", ".github/workflows/verify.yml", "tests/fixtures/draw_parity.json",
    "tools/antigravity_setup.py", "tools/sync_public.py", "tools/setup_connect.py",
}
INTERNAL_ONLY = {"tools/export_public.py", "tools/sync_public.ps1", "tools/package_connect.py",
                 "tools/mcp_config.py", "release/connect_portable.md"}
ANTIGRAVITY = "integrations/antigravity"
PRIVATE = re.compile(rb"(?i)[A-Z]:[\\/]+(?:Users[\\/]|SteamLibrary\b)|(?<![A-Za-z0-9._-])/(?:home|Users)/|"
                     rb"\b7656119[0-9]{10}\b|sk-[A-Za-z0-9_-]{24,}|gh[pousr]_[A-Za-z0-9]{30,}|"
                     rb"github_pat_[A-Za-z0-9_]{22,}|BEGIN [A-Z ]*PRIVATE KEY")


def public_registry(data):
    # Publish status columns only. Never read the linked incident volumes.
    rows = []
    for line in data.decode("utf-8-sig").splitlines():
        if not line.startswith("| LB-"):
            continue
        cells = line.strip("|").split("|")
        if len(cells) < 4 or not re.fullmatch(r"LB-\d+", cells[0].strip()):
            raise ValueError("Unexpected incident row")
        row = "|" + "|".join(cells[:4]) + "|"
        if re.search(r"(?i)\[|<|incidents/|[a-z]:[\\/]|[0-9a-f]{8}-?(?:[0-9a-f]{4}-?){3}[0-9a-f]{12}", row):
            raise ValueError("Review public incident " + cells[0].strip())
        rows.append(row)
    if not rows:
        raise ValueError("Missing incident index")
    return ("\n".join(["# 实机缺陷登记（公开摘要）", "", "| ID | 模块 | 反例 | 当前进度 |",
                      "|---|---|---|---|", *rows]) + "\n").encode()


GAME_DEFAULT = "$GameDirectory = $env:CHRONOARK_GAME_DIRECTORY"
FALLBACK = r"""if (-not $GameDirectory) {
    $GameDirectory = Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\Chrono Ark'
}"""


def public_script(name, data):
    script = normalized(data)
    if name == "build.ps1" and "$DevQaSlot" in script:
        script = script.replace("[switch]$Deploy,\n    [string]$DevQaSlot = ''", "[switch]$Deploy")
        script = re.sub(r"(?m)^if \(\$PSBoundParameters\.ContainsKey\('DevQaSlot'\).*\n"
                        r"    throw 'DevQaSlot .*\n}\n", "", script)
        # Replace only the local QA compiler wrapper, retaining normal compilation and deployment.
        script, count = re.subn(
            r"(?m)^\$generated = \$null\ntry \{\n    if \(\$DevQaSlot\) \{\n(?:        .*\n)+    }\n"
            r"    (& \$csc @arguments @sources\n    if \(\$LASTEXITCODE -ne 0\) \{\n        throw .*\n    })\n"
            r"} finally \{\n    if \(\$generated\) .*\n}",
            lambda m: m[1].replace("\n    ", "\n"), script)
        if count != 1:
            raise ValueError("Unexpected QA wrapper in " + name)
    if GAME_DEFAULT not in script:
        script = re.sub(r"\$GameDirectory = '[A-Za-z]:\\SteamLibrary\\steamapps\\common\\Chrono Ark'",
                        GAME_DEFAULT, script)
        stop = "$ErrorActionPreference = 'Stop'"
        script = script.replace(stop, stop + "\n\n" + FALLBACK)
    if (script.count(GAME_DEFAULT) != 1 or script.count(FALLBACK) != 1 or
            re.search(r"(?i)DevQaSlot|DEV_QA_AUTO_GRANT|QaBinding|\$generated", script)):
        raise ValueError("Unexpected public script " + name)
    return script.encode()


def public_data(name, data):
    if name in SCRIPTS:
        return public_script(name, data)
    if name == REGISTRY:
        return public_registry(data)
    if name == "docs/MCP.md":
        # Keep the public results and usage examples, not local evidence locations.
        doc = re.sub(r"(?:本机记录位于|证据在本机)[^。\r\n]*。", "", data.decode("utf-8"))
        if re.search(r"(?i)\b(?:dist[/\\](?:noon|dsh)|docs[/\\]audit)[/\\]|\baudit\.json\b", doc):
            raise ValueError("Review local evidence paths in " + name)
        return doc.encode("utf-8")
    return data


def git(root, *args):
    return subprocess.check_output(["git", "-C", str(root), *args]).decode("utf8").strip()


def tracked(root):
    if Path(git(root, "rev-parse", "--show-toplevel")).resolve() != root:
        raise ValueError("Expected an independent checkout")
    return set(git(root, "ls-files", "-z").rstrip("\0").split("\0"))


def core_version(value):
    if not isinstance(value, str) or not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", value):
        raise ValueError("Expected a numeric Core version (X.Y.Z)")
    return value


def manifest_version(data):
    metadata = json.loads(data)
    if metadata["id"] != "LocalResearch_ChronoArkGameBridge":
        raise ValueError("Unexpected product")
    return core_version(metadata["Version"])


def version(root):
    return manifest_version(read(root, MANIFEST))


def inject(name, data, source, target, *, source_zip=False):
    if name == MANIFEST:
        if manifest_version(data) != source:
            raise ValueError("Unexpected source manifest version")
        metadata = json.loads(data)
        metadata["Version"] = core_version(target)
        data = (json.dumps(metadata, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    if name == "release/README.md" and not source_zip:
        # The source ZIP moves this file to the root. The public checkout keeps it in release/.
        data = re.sub(rb"\]\((?=release/|integrations/|docs/|LICENSE\))", b"](../", data)
    for pattern in VERSIONS.get(name, ()):
        literal = pattern.format(source).encode()
        if data.count(literal) != 1:
            raise ValueError("Unexpected release constant in " + name)
        data = data.replace(literal, pattern.format(target).encode())
    return public_data(name, data)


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


def public_readme(data, guide, target):
    """Refresh the public landing page in place, never publish the development README."""
    if PRIVATE.search(data):
        raise ValueError("Private content requires review: README.md")
    page = data.decode("utf-8")
    lines = normalized(guide).splitlines()
    newline = "\r\n" if "\r\n" in page else "\n"

    def paragraph(prefix):
        line, = (line for line in lines if line.startswith(prefix))
        return line

    def replace(pattern, value):
        nonlocal page
        page, count = re.subn(pattern, lambda _: value, page, flags=re.MULTILINE)
        if count != 1:
            raise ValueError("Review public README.md anchor: " + pattern)

    # The Mod manifest is numeric. The GitHub tag also identifies the beta.
    core = CORE_RELEASE if target == CORE_VERSION else core_version(target)
    tags = "https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/tag/"
    replace(r"\[Core & Connect Lite [\d.beta-]+\]\(" + re.escape(tags) + r"v[\d.beta-]+\)",
            f"[Core & Connect Lite {core}]({tags}v{core})")
    replace(r"\[Companion 桌宠 [\d.]+\]\(" + re.escape(tags) + r"companion-v[\d.]+\)",
            f"[Companion 桌宠 {COMPANION_VERSION}]({tags}companion-v{COMPANION_VERSION})")
    replace(r"^## [\d.beta-]+ / Companion [\d.]+ 更新亮点",
            f"## {core} / Companion {COMPANION_VERSION} 更新亮点")
    replace(r"GameBridge-Companion-[\d.]+\.zip", f"GameBridge-Companion-{COMPANION_VERSION}.zip")
    replace(r"^让 (?:Agent|AI) 读取《超时空方舟》[^\r\n]*", paragraph("让 AI 读取"))
    for prefix in ("- **DSH NEXT 桌宠**", "- **中途提问**", "**想问就点提问。**"):
        replace("^" + re.escape(prefix) + r"[^\r\n]*", paragraph(prefix))
    replace(r"^- (?:默认仅开放观察与被动查看|stdio MCP 默认提供)[^\r\n]*"
            r"(?:\r?\n- 加上 `--play-slot[^\r\n]*)?",
            paragraph("- stdio MCP 默认提供") + newline + paragraph("- 加上 `--play-slot"))
    page = page.replace("答完一键「交还并继续」", "只读可结束接管，授权代玩可交还并续玩")
    return page.encode("utf-8")


def compare(public, stage=False):
    if public == ROOT or git(public, "status", "--porcelain"):
        raise ValueError("Choose a separate clean public checkout")
    source, target = version(ROOT), version(public)
    dev, released = tracked(ROOT), tracked(public)
    for name in released:
        if name.lower().startswith("docs/audit/") or name.lower() in INTERNAL_ONLY:
            raise ValueError("Private file in public checkout: " + name)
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
    if "README.md" not in released:
        raise ValueError("Missing tracked public README.md")
    original_page = read(public, "README.md")
    page = public_readme(original_page, read(ROOT, "release/README.md"), target)
    changes = {}
    if page != original_page:
        changes["README.md"] = page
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
                  dirty=bool(git(ROOT, "status", "--porcelain")), devVersion=source, targetVersion=target, inputs=len(managed)+1,
                  productionCs=sum(n.startswith("src/") and n.endswith(".cs") for n in managed),
                  changes={n: {"before": digest(read(public,n)) if n in released else None,
                               "after": digest(b)} for n,b in changes.items()})
    if stage:
        dest = out / "candidate"
        for name, data in candidate.items():
            path = dest / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
        if read(dest, "README.md") != page:
            raise ValueError("Staged public README.md mismatch")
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
