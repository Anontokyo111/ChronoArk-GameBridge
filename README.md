# Chrono Ark GameBridge · Public Beta

让 Agent 读取《超时空方舟》中玩家可见的局面，在授权后通过游戏原生流程行动，并用命令回执核对结果。当前版本面向 Windows x64 和游戏 v1.2.10，测试基线为 Steam build 24139319。

[Steam 创意工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3854968042) · [Core 和 Connect Lite 1.4.0-beta.2](https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/tag/v1.4.0-beta.2) · [DSH NEXT 桌宠 0.2.0](https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/tag/companion-v0.2.0)

## 选择接入方式

- **MCP 宿主**　安装 Core 与 Connect Lite，按下方流程配置。
- **DSH NEXT 桌宠**　安装 Core 与 Connect Lite，再按[桌宠说明](integrations/dsh/COMPANION.md)配置原生插件。不要同时注册另一份 GameBridge MCP。默认形象「小桥」无需外部素材。可加载自备的 Live2D 模型和运行库。
- **中途提问**　鼠标悬停后点「提问」，等正在执行的动作结束再发送。接管不会暂停游戏。交还后，Agent 会收到在原会话重新观察并继续未完成目标的请求。实际行为取决于模型和授权状态。

## 从只读开始

1. 备份存档，退出游戏。安装一个来源的 Core，避免本地版和工坊版重复加载。手动安装时将压缩包内的 LocalResearch_ChronoArkGameBridge 目录放在游戏 Mod 目录下。
2. 从 Steam 启动游戏，确认 Mod 已启用。在浏览器打开 http://127.0.0.1:18765/health ，确认 ok 为 true 且 requiresPlayerGrant 为 true。端口冲突时先排除其他实例。
3. 准备 Windows x64 版 Python 3.11 和 py 启动器，按 [Connect 说明](release/CONNECT.md) 配置支持 stdio 的 MCP 宿主。可以先问 Agent「通过 bridge_health 和 bridge_observe 读取当前场景，不要操作游戏」。
4. 要游玩时，手动选择存档，确保宿主配置的槽名与游戏相同。按 F8 检查槽名，按 F9 确认。授权会一直持续到撤销、换档或退出。可随时按 F8 阻止后续新动作，已开始的动作可能完成。接管和撤销都不会暂停游戏时间。
5. 结束时先撤销授权，确认没有动作正在执行，再退出游戏。卸载时移除宿主配置及 Connect 目录，并停用或删除本地 Mod。

## 数据和边界

- 默认仅开放观察与被动查看。主动悬停和行动需要游戏内授权。角色、手牌和当前场景等观察会交给你选择的宿主，云端模型可能收到这些内容。
- 本机回环服务不区分同一 Windows 用户下的客户端。该用户的其他进程也可能使用有效授权。请只运行可信客户端，不要代理或转发端口。
- 游戏会自动保存，可能消耗资源或触发成就。结果不确定时保留原命令 ID，通过 bridge_result 对账，禁止自动重发。
- 部分结局、特殊事件和复杂战斗仍在验证。请记录游戏版本、场景、命令类型和错误码。请勿提交密钥、完整存档、私人聊天或未经脱敏的日志。
- 这是社区项目。游戏本体、模型账号、桌宠美术与第三方模型运行库均需自行准备。核心功能可以独立使用。

## Build and test

On Windows, use Windows PowerShell with .NET Framework 4.x, a local installation of Chrono Ark, and Python 3.11. Set the path to your own game installation.

```powershell
$game = 'E:\SteamLibrary\steamapps\common\Chrono Ark'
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

本仓库包含 Core、MCP 客户端和选装的 DSH 原生桌宠。桌宠包不含第三方模型、Cubism Core 或运行库。游戏与第三方组件权利归各自权利人所有。

## Packaging

From a clean Git checkout, build Core with `py -3.11 tools/package_v14.py`. To build the code-only installer, run `py -3.11 tools/package_lite.py dist/Connect-Lite.zip` after creating the dist directory. The latter command requires a new output filename. The Windows dependency file pins one wheel per package for CPython 3.11 x64. Run the installed setup again to change the slot, then replace the host configuration entry.

The local manifest specifies private visibility for a new Workshop test. Check the visibility in the editor before any submission. This package does not publish anything automatically.

桌宠源码测试请在安装项目 MCP 依赖、Node.js 和 .NET Framework 的 Windows 环境执行 `py -3.11 integrations/dsh/check.py`。使用 `py -3.11 tools/package_companion.py dist/GameBridge-Companion-0.2.0.zip` 生成独立压缩包。
