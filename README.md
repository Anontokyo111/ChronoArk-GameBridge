# Chrono Ark GameBridge · Public Beta

让 Agent 读取《超时空方舟》中玩家可见的局面，在授权后通过游戏原生流程行动，并用命令回执核对结果。当前版本面向 Windows x64 和游戏 v1.2.10，测试基线为 Steam build 24139319。

[Steam 创意工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3854968042) · [Core 和 Connect Lite 1.4.1-beta.2](https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/tag/v1.4.1-beta.2) · [DSH NEXT 桌宠 0.2.1](https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/tag/companion-v0.2.1)

## 遇到问题时

Connect Lite 1.4.1-beta.2 和桌宠 0.2.1 新增玩家协助提示。游戏里的 Core 仍为 1.4.1。已有玩家只需在结束接管后更新客户端及可选桌宠，重新配置宿主。

画面过期时 Agent 可重新观察。遇到背包满、弹窗或寻路障碍，可以按提示接管，处理后点「交还并继续」。上一条命令结果不明时请保留原会话，先查回执，避免重复消费。普通 MCP 宿主可通过 `feedback` 和 `GB_HELP` 获取处理建议，是否显示在聊天中取决于宿主与 Agent。详见[桌宠使用说明](integrations/dsh/COMPANION.md)。

## 这一回合，谁来打？

你可以自己打，让 AI 做参谋。比如问它「现在谁的体力最低？手里有什么能救场的牌？」也可以给一个明确的目标，让它操作到指定位置就停。GameBridge 把可见的地图、敌人、技能说明和可用动作交给你选择的 AI，并返回游戏对每次操作的确认结果。

![小桥控制栏，左侧接管，右侧提问](docs/screenshots/pilot.png)

上图为可选的 DSH NEXT 桌宠窗口演示。只装工坊 Core 不会自动出现桌宠，也不包含 AI 服务。

## 选择接入方式

- **Google Antigravity**　安装 Core 与 Connect Lite，按[原生插件指南](integrations/antigravity/README.md)配置。
- **MCP 宿主**　安装 Core 与 Connect Lite，按下方流程配置。
- **DSH NEXT 桌宠**　安装 Core 与 Connect Lite，再按[桌宠说明](integrations/dsh/COMPANION.md)配置原生插件。不要同时注册另一份 GameBridge MCP。默认形象「小桥」无需外部素材。可加载自备的 Live2D 模型和运行库。
- **中途提问**　鼠标悬停后点「提问」，等正在执行的动作结束再发送。接管不会暂停游戏。交还后，Agent 会收到在原会话重新观察并继续未完成目标的请求。实际行为取决于模型和授权状态。

Google Antigravity 原生插件由 `tools/antigravity_setup.py` 安装，包含 `chronoark-play` 技能和 `rules/AGENTS.md`。stdio MCP 默认提供四个只读工具，指定 `--play-slot SaveN` 后提供八个工具（含 choice_id、nextObservation 与 bridge_act_batch）。首次安装或切换模式后，在 **Customizations → MCP Servers** 中将 `chronoark-gamebridge` 关闭再开启一次。

Antigravity 实际宿主经备用端口连接模拟 Bridge，MCP 验证 5/5 步通过。Unity 实机游玩证据来自 Python MCP SDK 和 DSH NEXT。详见 [MCP 文档](docs/MCP.md)。

## 从只读开始

1. 备份存档，退出游戏。安装一个来源的 Core，避免本地版和工坊版重复加载。手动安装时将压缩包内的 LocalResearch_ChronoArkGameBridge 目录放在游戏 Mod 目录下。
2. 从 Steam 启动游戏，确认 Mod 已启用。在浏览器打开 http://127.0.0.1:18765/health ，确认 ok 为 true 且 requiresPlayerGrant 为 true。游戏使用备用端口时，在健康检查和客户端配置中填入实际端口（`18765..18774`）。
3. 准备 Windows x64 版 Python 3.11 和 py 启动器，按 [Connect 说明](release/CONNECT.md) 配置支持 stdio 的 MCP 宿主。可以先问 Agent「通过 bridge_health 和 bridge_observe 读取当前场景，不要操作游戏」。
4. 要游玩时，手动选择存档，确保宿主配置的槽名与游戏相同。按 F8 检查槽名，按 F9 确认。授权会一直持续到撤销、换档或退出。可随时按 F8 阻止后续新动作，已开始的动作可能完成。接管和撤销都不会暂停游戏时间。
5. 结束时先撤销授权，确认没有动作正在执行，再退出游戏。卸载时移除宿主配置及 Connect 目录，并停用或删除本地 Mod。

## 看一次接管过程

**先核对左上角。** 这张游戏实机截图里，Save3 已授权，按 F8 可以撤销。Save3 仅为示例，请以你正在玩的存档为准。

![游戏标题界面左上角的 GameBridge 授权状态](docs/screenshots/control.jpg)

**想问就点提问。** 桌宠会申请接管，等正在执行的动作结束后才允许发送。你可以继续自己操作。点「交还并继续」后，AI 会收到重新读取局面并继续原目标的请求。关闭提问窗口会保留接管。

![小桥提问窗口演示，问题发送到当前 DSH 会话](docs/screenshots/ask.png)

**一次红色荒野实测。** 第一回合出牌前，AI 读到 4 点法力，最左边是「暴风雨」。交还后它打出了「虚弱烟雾」。再次接管时，AI 回答剩 3 点法力、4 张手牌，与游戏快照一致。这一战最终在第二回合败北。

## 换一个形象

<img align="right" src="docs/screenshots/deepseek-answer.png" width="185" alt="鲸鱼娘重放实测答复，显示交还并继续按钮">

内置「小桥」不需要 Live2D。喜欢其他形象，可以右键选择「载入本地模型…」，或[让形象跟随当前模型](integrations/dsh/COMPANION.md#可选-live2d)。

- [下载鲸鱼娘独立模型包](https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/download/companion-v0.2.0/DS-Whale-Girl-CC-BY-NC-SA-4.0.zip) · 仅供非商业用途，须另备 Live2D 运行环境。
- [GPT 龙娘原作](https://github.com/ycwycw2020/GPT_Dragon_girl_transformation#素材与授权) · 支持导入你获准使用的本地模型，未随本项目分发。

右图由桌宠窗口重放实测答复生成。[鲸鱼娘模型与此预览图的署名及许可](docs/screenshots/NOTICE.md)独立于代码。角色「溟月」原作上善无形，二次设计 ZipZipPipe，Live2D 制作氵六青。模型文件未修改，预览增加了桌宠界面和对话。两者均按 [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/) 分享。

<br clear="right">

### 双子星 · Gemini 离线预览

[下载离线演示](https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/download/companion-v0.2.0/GameBridge-Gemini-Offline-Preview.zip)，解压后用浏览器打开 `Gemini.html`。点角色打招呼，试试庆祝、失落、惊讶和鞠躬，或者切到面部特写看六种表情。

![双子星的庆祝动作与预览控制面板](docs/screenshots/gemini-preview.png)

这是分层立绘预览。「跟随事件」仅回放内置示例，不连接游戏或 DSH NEXT。桌宠适配尚未发布，不能通过 Live2D 模型入口加载。角色美术仅供本演示预览，未按代码的 MIT 许可授权。非 Google 官方产品。

## 数据和边界

- 默认仅开放观察与被动查看。主动悬停和行动需要游戏内授权。角色、手牌和当前场景等观察会交给你选择的宿主，云端模型可能收到这些内容。
- 本机回环服务不区分同一 Windows 用户下的客户端。该用户的其他进程也可能使用有效授权。请只运行可信客户端，不要代理或转发端口。
- 游戏会自动保存，可能消耗资源或触发成就。结果不确定时保留原命令 ID，通过 bridge_result 对账，禁止自动重发。
- 未知结果的写锁跨进程保留，MCP 适配器重启后仍约束原游戏会话和存档槽位。客户端在实际监听端口上通过同一条 HTTP Keep-Alive 连接核对 `/health` 中的端口、会话、槽位和授权 ID，再发送动作授权凭据。
- 部分结局、特殊事件和复杂战斗仍在验证。请记录游戏版本、场景、命令类型和错误码。请勿提交密钥、完整存档、私人聊天或未经脱敏的日志。
- 这是社区项目。游戏本体、模型账号、桌宠美术与第三方模型运行库均需自行准备。核心功能可以独立使用。

## Build and test

On Windows, use Windows PowerShell with .NET Framework 4.x, a local installation of Chrono Ark, and Python 3.11. Set the path to your own game installation.

```powershell
$game = '<Chrono Ark Install Dir>'
.\build.ps1 -GameDirectory $game
$env:CHRONOARK_DRAW_PARITY_PATH = Join-Path $PWD 'dist\parity.json'
.\run_csharp_tests.ps1 -GameDirectory $game
py -3.11 -X utf8 -m unittest discover
py -3.11 -m pip install -r requirements-mcp.txt
py -3.11 -X utf8 tools/check_mcp.py
```

## English quick start

GameBridge exposes player-visible state and verified actions to a local agent. Back up your saves before testing. Enable one copy of Core, launch the game from Steam and follow [Connect setup](release/CONNECT.md). Begin with read-only tools. To play, load your save manually, verify the slot with F8, then press F9 to grant local control. Press F8 again to revoke. An action already in progress can finish. Grants expire on slot change or exit. Other processes under your account may use an active grant. Never forward the port. The game can autosave and unlock achievements. Review unknown results by command ID before continuing.

Google Antigravity users can follow the [native plugin guide](integrations/antigravity/README.md). Reload the MCP server after initial install or switching modes.

Report issues with a redacted scene description, game build, action type and error code. Do not post credentials or save files.

## License

Original GameBridge code is provided under the [MIT License](LICENSE). Harmony, Python and bundled dependencies retain their respective licenses. The source distribution does not contain the game, decompiled game code, save files, research archives or avatar assets. Build against your own copy of Chrono Ark.

本仓库包含 Core、MCP 客户端和选装的 DSH 原生桌宠。桌宠包不含第三方模型、Cubism Core 或运行库。游戏与第三方组件权利归各自权利人所有。

## Packaging

From a clean Git checkout, build Core with `py -3.11 tools/package_v14.py`. To build the code-only installer, run `py -3.11 tools/package_lite.py dist/Connect-Lite.zip` after creating the dist directory. The latter command requires a new output filename. The Windows dependency file pins one wheel per package for CPython 3.11 x64. Run the installed setup again to change the slot, then replace the host configuration entry.

The local manifest specifies private visibility for a new Workshop test. Check the visibility in the editor before any submission. This package does not publish anything automatically.

桌宠源码测试请在安装项目 MCP 依赖、Node.js 和 .NET Framework 的 Windows 环境执行 `py -3.11 integrations/dsh/check.py`。使用 `py -3.11 tools/package_companion.py dist/GameBridge-Companion-0.2.1.zip` 生成独立压缩包。
