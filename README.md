# Chrono Ark GameBridge · Public Beta

让 AI 读取《超时空方舟》中玩家可见的局面，在授权后通过游戏原生流程行动，并用命令回执核对结果。适用于 Windows x64 和游戏 v1.2.10。已核对 Steam Build `24139319` 和 `27371340` 两版的技能提示预览和说明模板。复杂机制仍在逐项验证，其他构建需另行核对。

[Steam 创意工坊 Core](https://steamcommunity.com/sharedfiles/filedetails/?id=3854968042) · [Steam 桌宠与连接包（免 GitHub）](https://steamcommunity.com/sharedfiles/filedetails/?id=3855069228) · [二合一合集](https://steamcommunity.com/sharedfiles/filedetails/?id=3855069642) · [Core & Connect Lite 1.4.2-beta.5](https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/tag/v1.4.2-beta.5) · [Companion 桌宠 0.2.7](https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/tag/companion-v0.2.7)

## 30 秒选好你要用的 AI 客户端

| 客户端 | 怎么连网 | 桌宠体验 | 最适合谁 |
| --- | --- | --- | --- |
| **DSH NEXT** | 国内直接能用（支持 DeepSeek 等国产模型） | **最完整**：自带小桥桌宠，随时点「提问」打断、接管，只读可结束接管，授权代玩可交还并续玩 | 想用中文边玩边聊、随时插嘴指挥的玩家 |
| **Google Antigravity（反重力）** | 需要能正常访问 Google 服务 | 可选独立小桥桌宠（支持桌宠聊天框直聊） | 已有 Google 账号，想让向导全自动装好插件 |
| **OpenAI Codex** | 需要能正常访问 OpenAI 服务 | 可选独立小桥桌宠（支持桌宠聊天框直聊） | 平时就用 Codex，想直接拿专家难度/残局考考模型 |

> **国内打不开 GitHub？** 直接在 Steam 订阅 [二合一合集（3855069642）](https://steamcommunity.com/sharedfiles/filedetails/?id=3855069642) 或 [桌宠与连接包（3855069228）](https://steamcommunity.com/sharedfiles/filedetails/?id=3855069228)，Steam 会自动把 `Connect-Lite` 连接包下到本机，解压后双击 **`Setup.cmd`** 跟着中文向导即可完成**一键备份存档、选客户端、选只读/代玩、一键生成桌面「GameBridge 桌宠」快捷方式**。

## 1.4.2-beta.5 / Companion 0.2.7 更新亮点

- **非程序员一键中文安装向导**：`Setup.cmd` 自动检测 64 位 Python 3.11（缺失时直接给出 `winget` 一键命令），支持一键备份存档、按 DSH NEXT / Antigravity / Codex 引导配置、几秒快速切换存档，并一键创建无黑框二次元图标的桌面「GameBridge 桌宠」快捷方式。
- **跨平台桌宠直聊与自动发现**：`companion_pet.py --auto` 自动探测本机端口（`18765..18774`）与当前存档，游戏未开时弹窗友好提醒；支持在桌宠聊天框直接对话、求助卡人工确认解冻与防误闪。
- **实机验证稳定性**：累计 1,000+ 条真机普通/专家难度命令实机验证，包含只读换档实时同步（`/health.activeSaveSlot`）、露西克隆牌「加速」、地图技能书、开局普通/熟练难度选择与 DSH 防挂死 9 项回归。

## 这一回合，谁来打？

你可以自己打，让 AI 做参谋。比如问它「现在谁的体力最低？手里有什么能救场的牌？」也可以给一个明确的目标，让它操作到指定位置就停。GameBridge 把可见的地图、敌人、技能说明和可用动作交给你选择的 AI，并返回游戏对每次操作的确认结果。

![小桥控制栏，左侧接管，右侧提问](docs/screenshots/pilot.png)

上图为可选的 DSH NEXT 桌宠窗口演示。只装工坊 Core 不会自动出现桌宠，也不包含 AI 服务。

## 选择接入方式

- **DSH NEXT 桌宠**　先运行 `GameBridge-Connect\Setup.cmd` 选择 DSH NEXT，再双击 `GameBridge-Companion\Configure.cmd`。只读参谋直接回车，代玩才填完整存档名。把生成的 `DSH-Plugin` 装入 DSH NEXT，避免重复注册 MCP。详见[桌宠说明](integrations/dsh/COMPANION.md)。
- **Google Antigravity（反重力）**　双击 `GameBridge-Connect\Setup.cmd` 选 `1. Google Antigravity`，向导会自动安装原生插件（含 `chronoark-play` 技能与规则）并可一键创建桌面桌宠快捷方式；首次安装或切换模式后，在 **Customizations → MCP Servers** 中将 `chronoark-gamebridge` 开关一次即可。详见[原生插件指南](integrations/antigravity/README.md)。
- **OpenAI Codex**　双击 `GameBridge-Connect\Setup.cmd` 选 `2. OpenAI Codex`，向导会同时生成 `codex-mcp-config.toml` 与一行 PowerShell 接入命令，任选其一配置后重启 Codex，并可一键创建桌面桌宠快捷方式。
- **中途提问**　等当前动作结束再发送。DSH 原生插件把问题发到绑定的 DSH 会话。独立桌宠把问题放入本地队列，AI 下次调用 `bridge_health` 时读取 `pendingPetMessages`，用 `bridge_pet_reply` 回复。独立桌宠不会自动唤醒客户端或请求续玩。

### 四句开场白，复制就能用

- **新手参谋问诊（只读）**：`帮我看看现在的局面：队里谁最危险？这回合怎么打最稳，顺便用大白话告诉我原因。先只给建议，别动手操作。`
- **专家难度盲打挑战（代玩）**：`我开好了专家难度。请你只看当前能读到的游戏信息，自己选人、配卡、打完全局，别查攻略。每到营地用几句话说说你的构筑思路；遇到要我帮忙或者结果没确认的时候停下来告诉我，千万别重复乱点。`
- **领队 + 副驾驶模式（逐步代玩）**：`先看看当前局面，给我两个方案并说清各自的代价。等我挑好并回复「执行」后，只帮我做这一步，报一下结果再等我下指令。`
- **残局考题（只读）**：`这回合我想保住全队。结合手牌、费用和敌人下一步行动，帮我排一下出牌顺序和目标，再给一套备选方案。看不清的信息直接说，别瞎猜，也别替我出牌。`

## 从只读开始

1. 备份存档，退出游戏。安装一个来源的 Core，避免本地版和工坊版重复加载。手动安装时将压缩包内的 LocalResearch_ChronoArkGameBridge 目录放在游戏 Mod 目录下。
2. 从 Steam 启动游戏，确认 Mod 已启用。在浏览器打开 http://127.0.0.1:18765/health ，确认 ok 为 true 且 requiresPlayerGrant 为 true。游戏使用备用端口时，在健康检查和客户端配置中填入实际端口（`18765..18774`）。
3. 准备 Windows x64 版 Python 3.11 和 py 启动器，按 [Connect 说明](release/CONNECT.md) 配置支持 stdio 的 MCP 宿主。可以先问 Agent「通过 bridge_health 和 bridge_observe 读取当前场景，不要操作游戏」。
4. 要游玩时，手动选择存档，确保宿主配置的槽名与游戏相同。按 F8 检查槽名，按 F9 确认。授权会一直持续到撤销、换档或退出。可随时按 F8 阻止后续新动作，已开始的动作可能完成。接管和撤销都不会暂停游戏时间。
5. 结束时先撤销授权，确认没有动作正在执行，再退出游戏。卸载时移除宿主配置及 Connect 目录，并停用或删除本地 Mod。

## 看一次接管过程

**先核对左上角。** 这张游戏实机截图里，Save3 已授权，按 F8 可以撤销。Save3 仅为示例，请以你正在玩的存档为准。

![游戏标题界面左上角的 GameBridge 授权状态](docs/screenshots/control.jpg)

**想问就点提问。** 接管不会暂停游戏，关闭提问窗口仍保留接管。只读时点「结束接管」，不会自动续玩。只有 DSH 代玩模式下，原会话、存档、授权和上次动作结果都核对通过，点「交还并续玩」才会请求 AI 重新观察，继续已授权的未完成目标。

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

- stdio MCP 默认提供 5 个工具。4 个只读工具用于检查连接、观察局面、查询回执和查看提示。`bridge_pet_reply` 仅向本地桌宠回复消息，不能操作游戏或改变授权。
- 加上 `--play-slot SaveN` 后增加候选查询、单步行动、批量行动和对账，共 9 个工具。执行游戏动作仍需在游戏内授权。角色、手牌和当前场景等观察会交给你选择的宿主，云端模型可能收到这些内容。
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

桌宠源码测试请在安装项目 MCP 依赖、Node.js 和 .NET Framework 的 Windows 环境执行 `py -3.11 integrations/dsh/check.py`。使用 `py -3.11 tools/package_companion.py dist/GameBridge-Companion-0.2.7.zip` 生成独立压缩包。
