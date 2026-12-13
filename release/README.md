# Chrono Ark GameBridge · Public Beta candidate

让 Agent 读取《超时空方舟》中玩家可见的局面，在授权后通过游戏原生流程行动，并用命令回执核对结果。当前候选面向 Windows x64 和游戏 v1.2.10，测试基线为 Steam build 24139319。

## 从只读开始

1. 备份存档，退出游戏。安装一个来源的 Core，避免本地版和工坊版重复加载。手动安装时将压缩包内的 LocalResearch_ChronoArkGameBridge 目录放在游戏 Mod 目录下。
2. 从 Steam 启动游戏，确认 Mod 已启用。在浏览器打开 http://127.0.0.1:18765/health ，确认 ok 为 true 且 requiresPlayerGrant 为 true。游戏选用备用端口时，请在健康检查和客户端配置中使用实际端口。
3. 准备 Windows x64 版 Python 3.11 和 py 启动器，按 [Connect 说明](release/CONNECT.md) 配置支持 stdio 的 MCP 宿主。可以先问 Agent「通过 bridge_health 和 bridge_observe 读取当前场景，不要操作游戏」。
4. 要游玩时，手动选择存档，确保宿主配置的槽名与游戏相同。按 F8 检查槽名，按 F9 确认。授权会一直持续到撤销、换档或退出。可随时按 F8 阻止后续新动作，已开始的动作可能完成。接管和撤销都不会暂停游戏时间。
5. 结束时先撤销授权，确认没有动作正在执行，再退出游戏。卸载时移除宿主配置及 Connect 目录，并停用或删除本地 Mod。

Google Antigravity 原生插件由 `tools/antigravity_setup.py` 安装，包含 `chronoark-play` 技能和 `rules/AGENTS.md`。stdio MCP 默认开放四个只读工具，`--play-slot SaveN` 开放八个工具。首次安装或切换模式后，在 **Customizations → MCP Servers** 中将 `chronoark-gamebridge` 关闭再开启一次。[插件指南](integrations/antigravity/README.md)

Antigravity 实际宿主通过备用端口连接模拟 Bridge，MCP 验证 5/5 步通过。Python MCP SDK 与 DSH NEXT 的 Unity 实机记录见 [MCP 文档](docs/MCP.md)。

## 数据和边界

- 默认仅开放观察与被动查看。主动悬停和行动需要游戏内授权。角色、手牌和当前场景等观察会交给你选择的宿主，云端模型可能收到这些内容。
- 本机回环服务不区分同一 Windows 用户下的客户端。该用户的其他进程也可能使用有效授权。请只运行可信客户端，不要代理或转发端口。
- 游戏会自动保存，可能消耗资源或触发成就。结果不确定时保留原命令 ID，通过 bridge_result 对账，禁止自动重发。
- 结果未知的写锁跨进程保留，MCP 适配器重启后仍约束原游戏会话和存档槽位。新会话和其他槽位可使用新命令 ID。客户端在实际监听端口（`18765..18774`）上通过同一条 HTTP Keep-Alive 连接核对 `/health` 中的端口、会话、槽位和授权 ID，再随请求发送凭据。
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

Report issues with a redacted scene description, game build, action type and error code. Do not post credentials or save files.

## License

Original GameBridge code is provided under the [MIT License](LICENSE). Harmony, Python and bundled dependencies retain their respective licenses. The source distribution does not contain the game, decompiled game code, save files, research archives or avatar assets. Build against your own copy of Chrono Ark.

本仓库包含 Core 和 MCP 客户端。DSH 原生插件及 Live2D 桌宠暂不随此测试版分发。游戏与第三方组件权利归各自权利人所有。

## Packaging

From a clean Git checkout, build Core with `py -3.11 tools/package_v14.py`. To build the code-only installer, run `py -3.11 tools/package_lite.py dist/Connect-Lite.zip` after creating the dist directory. The latter command requires a new output filename. The Windows dependency file pins one wheel per package for CPython 3.11 x64. Run the installed setup again to change the slot, then replace the host configuration entry.

The local manifest specifies private visibility for a new Workshop test. Check the visibility in the editor before any submission. This package does not publish anything automatically.
