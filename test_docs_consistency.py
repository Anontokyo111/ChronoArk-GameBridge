"""Public guide checks run unchanged in the source ZIP and the public checkout."""
import json
import unittest

from bridge_control.journal import RESOLUTIONS
from integrations.dsh.configure import COMPANION_VERSION
from tools.package_v14 import FILES, MOD, ROOT, check_workshop
from tools.sync_public import CORE_RELEASE, CORE_VERSION, PRIVATE, version


# The ZIP promotes release/README.md to the root. The development README stays private.
RELEASE_README = "release/README.md" if (ROOT / "release/README.md").is_file() else "README.md"
GUIDES = tuple(dict.fromkeys(("release/CONNECT.md", "release/WORKSHOP.md", RELEASE_README, "README.md")))
PLUGIN = "integrations/antigravity/README.md"
COMPANION = "integrations/dsh/COMPANION.md"


def assert_guide(case, name):
    data = (ROOT / name).read_bytes()
    case.assertIsNone(PRIVATE.search(data), name)
    doc = data.decode("utf-8")
    case.assertTrue(doc.strip())
    case.assertNotRegex(doc, r"(?i)\b[a-z]:[\\/]|0\.2\.0\s*公开测试版")
    case.assertNotRegex(doc, r"(?<!\d)(?:4\s*[/／]\s*8|[48四八])\s*个?\s*(?:MCP\s*)?工具")
    case.assertNotRegex(doc, r"一路回车|立刻(?:停掉|收回)|快速连通检查")


def assert_public_homepage(case, doc, target):
    tag = CORE_RELEASE if target == CORE_VERSION else target
    for term in (f"Core & Connect Lite {tag}]", f"/releases/tag/v{tag})",
                 f"Companion 桌宠 {COMPANION_VERSION}]", f"/releases/tag/companion-v{COMPANION_VERSION})",
                 f"## {tag} / Companion {COMPANION_VERSION} 更新亮点",
                 f"GameBridge-Companion-{COMPANION_VERSION}.zip", "27371340", "bridge_pet_reply",
                 "pendingPetMessages", "只读时点「结束接管」，不会自动续玩", "交还并续玩"):
        case.assertIn(term, doc)
    case.assertNotIn("答完一键「交还并继续」", doc)


class DocsConsistencyTest(unittest.TestCase):
    def test_public_docs(self):
        for name in (*GUIDES, PLUGIN, COMPANION, "integrations/dsh/README.md"):
            if name == "README.md" and (ROOT / "tools/export_public.py").is_file():
                continue  # Never treat the research README as a publication input.
            with self.subTest(name=name):
                assert_guide(self, name)

    def test_player_guides(self):
        for name in GUIDES:
            with self.subTest(name=name):
                doc = (ROOT / name).read_text(encoding="utf-8")
                for term in ("5 个工具", "4 个只读工具", "桌宠回复", "bridge_pet_reply", "9 个工具", "F8", "F9",
                             "24139319", "27371340", "技能提示预览", "模板", "复杂机制"):
                    self.assertIn(term, doc)
                self.assertNotRegex(doc, r"四个只读工具|八个工具|[48] 个工具")
        if RELEASE_README != "README.md" and not (ROOT / "tools/export_public.py").is_file():
            assert_public_homepage(self, (ROOT / "README.md").read_text("utf8"), version(ROOT))

    def test_dsh_modes_and_chat(self):
        for name in ("release/CONNECT.md", "release/WORKSHOP.md", COMPANION):
            with self.subTest(name=name):
                doc = (ROOT / name).read_text("utf8")
                for term in ("直接回车", "configure.py --read-only`", "configure.py --read-only --pet-slot Save3",
                             "configure.py --slot Save3`", "configure.py --read-only --port 18766",
                             "configure.py --slot Save3 --port 18766", "F8", "F9", "独立桌宠", "本地队列",
                             "bridge_health", "pendingPetMessages", "bridge_pet_reply", "DSH 原生插件",
                             "DSH 会话", "结束接管", "不会自动续玩", "交还并续玩", "重新观察"):
                    self.assertIn(term, doc)
                self.assertNotRegex(doc, r"只当参谋也要填|独立启动均需回到原会话|configure\.py --port 18766`")

    def test_native_plugin_tools(self):
        tools = json.loads((ROOT / "integrations/dsh/tools.json").read_bytes())
        doc = (ROOT / "integrations/dsh/README.md").read_text("utf8")
        default, = (line for line in doc.splitlines() if line.startswith("- 默认只读包提供"))
        for tool in tools["readOnly"] + tools["session"]:
            self.assertIn(tool["name"], default)

    def test_lite_setup_and_recovery(self):
        doc = (ROOT / "release/CONNECT.md").read_text(encoding="utf-8")
        for term in ("客户端数字", "当前动作可能会先结束", "MCP 启动自检", "bridge_health",
                     "MCP Servers", "codex-mcp-config.toml", "重启 Codex", "重新运行", "Configure.cmd",
                     "pip download --only-binary=:all: --require-hashes", "requirements-connect-win311.txt",
                     r".\Setup.cmd --wheelhouse .\wheelhouse", "离线安装",
                     "先退出游戏", "Steam 云同步", "当前存档", "副本", "SaveBackup",
                     r".\.venv\Scripts\python.exe", r".\app\tools\resolve_unknown.py",
                     "--session", "--slot", "--command-id", "--resolution", *RESOLUTIONS):
            self.assertIn(term, doc)

    def test_grant_deadline_and_safe_uninstall(self):
        for name in (RELEASE_README, "release/CONNECT.md"):
            with self.subTest(name=name):
                doc = (ROOT / name).read_text("utf8")
                self.assertRegex(doc, r"F8.*12 秒内按 F9.*超时.*重按 F8")
                self.assertRegex(doc, r"卸载.*SaveBackup.*复制到安装目录之外.*再删除")

    def test_skill_uses_the_visible_item_list(self):
        skill = (ROOT / "integrations/antigravity/skills/chronoark-play/SKILL.md").read_text("utf8")
        self.assertRegex(skill, r'`inventory`.*battle\.battleItems\.inventory.*item_source="inventory"')
        self.assertIn('itemType="active"', skill)
        self.assertIn("露西的项链", skill)
        self.assertRegex(skill, r'只有.*world\.activeItems.*battle\.battleItems\.active.*item_source="active"')

    def test_lite_installs_plugin_once(self):
        doc = (ROOT / PLUGIN).read_text(encoding="utf-8")
        for term in ("Connect Lite", "Setup.cmd", "不要再运行", "只读", "MCP Servers"):
            self.assertIn(term, doc)
        self.assertNotIn(r".\.venv\Scripts\python.exe -B -X utf8 app/tools/antigravity_setup.py", doc)
        self.assertNotIn("../../docs/MCP.md", doc)
        self.assertIn("https://github.com/Anontokyo111/ChronoArk-GameBridge/blob/main/docs/MCP.md", doc)

    def test_workshop(self):
        # check_workshop validates the package only. Check the listing separately.
        doc = (ROOT / "release/WORKSHOP.md").read_text(encoding="utf-8")
        for item in ("3854968042", "3855069228", "3855069642"):
            self.assertIn("https://steamcommunity.com/sharedfiles/filedetails/?id=" + item, doc)
        files = {MOD + "/" + name: b"fixture" for name in (*FILES, "LICENSE.GameBridge.txt")}
        files[MOD + "/ChronoArkMod.json"] = (ROOT / "ChronoArkMod.json").read_bytes()
        files[MOD + "/cover.png"] = (ROOT / "release/cover.png").read_bytes()
        check_workshop(files)
