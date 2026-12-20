# Chrono Ark GameBridge · Public Beta candidate

让 AI 读取《超时空方舟》中玩家可见的局面，在授权后通过游戏原生流程行动，并用命令回执核对结果。适用于 Windows x64 和游戏 v1.2.10。已核对 Steam Build `24139319` 和 `27371340` 两版的技能提示预览和说明模板。复杂机制仍在逐项验证，其他构建需另行核对。

## 从只读开始

1. 先退出游戏，备份存档。只安装一份 Core，避免本地版和工坊版重复加载。手动安装时将压缩包内的 LocalResearch_ChronoArkGameBridge 目录放在游戏 Mod 目录下。
2. 准备 Windows x64 版 Python 3.11 和 py 启动器，按 [Connect 说明](../release/CONNECT.md) 运行向导并完成客户端配置。MCP 启动自检通过后，还要在游戏中确认连接。
3. 从 Steam 启动游戏，确认 Mod 已启用。请 AI「调用 `bridge_health` 检查连接，再用 `bridge_observe` 读取当前场景，不要操作游戏」。确认 `ok` 和 `requiresPlayerGrant` 都是 `true`。游戏选用备用端口时，客户端也要使用实际端口。
4. 要代玩时，手动载入存档。按 F8 核对存档名与宿主配置是否一致，确认无误后在 **12 秒内按 F9** 授权。超时请重按 F8。授权会一直持续到撤销、换档或退出。可随时按 F8 阻止后续新动作，已开始的动作可能完成。接管和撤销都不会暂停游戏时间。
5. 卸载前按 F8 撤销已有授权，等动作结束后退出游戏。移除客户端里的插件或配置。**先把 `SaveBackup` 整个文件夹复制到安装目录之外，确认副本完整后再删除 Connect 目录和桌面快捷方式。** 最后停用或删除本地 Mod。

Google Antigravity 原生插件由 `tools/antigravity_setup.py` 安装，包含 `chronoark-play` 技能和 `rules/AGENTS.md`。首次安装或切换模式后，在 **Customizations → MCP Servers** 中将 `chronoark-gamebridge` 关闭再开启一次。[插件指南](../integrations/antigravity/README.md)

Antigravity 已通过备用端口连接模拟 Bridge，完成 5 步接入验证。Python MCP SDK 与 DSH NEXT 的 Unity 实机记录见 [MCP 文档](../docs/MCP.md)。

## 桌宠提问与交还

- **DSH NEXT 桌宠**　先运行 `GameBridge-Connect\Setup.cmd` 选择 DSH NEXT，再双击 `GameBridge-Companion\Configure.cmd`。只读参谋直接回车，代玩才填完整存档名。把生成的 `DSH-Plugin` 装入 DSH NEXT，避免重复注册 MCP。详见[桌宠说明](../integrations/dsh/COMPANION.md)。
- **中途提问**　等当前动作结束再发送。DSH 原生插件把问题发到绑定的 DSH 会话。独立桌宠把问题放入本地队列，AI 下次调用 `bridge_health` 时读取 `pendingPetMessages`，用 `bridge_pet_reply` 回复。独立桌宠不会自动唤醒客户端或请求续玩。

**想问就点提问。** 接管不会暂停游戏，关闭提问窗口仍保留接管。只读时点「结束接管」，不会自动续玩。只有 DSH 代玩模式下，原会话、存档、授权和上次动作结果都核对通过，点「交还并续玩」才会请求 AI 重新观察，继续已授权的未完成目标。

## 数据和边界

- stdio MCP 默认提供 5 个工具。4 个只读工具用于检查连接、观察局面、查询回执和查看提示。`bridge_pet_reply` 仅向本地桌宠回复消息，不能操作游戏或改变授权。
- 加上 `--play-slot SaveN` 后增加候选查询、单步行动、批量行动和对账，共 9 个工具。执行游戏动作仍需在游戏内授权。角色、手牌和当前场景等观察会交给你选择的宿主，云端模型可能收到这些内容。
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
py -3.11 -m pip install -r requirements-mcp.txt
py -3.11 -B -X utf8 tools/verify_python.py dist/python.json --headless
py -3.11 -X utf8 tools/check_mcp.py
```

## English quick start

GameBridge exposes player-visible state and verified actions to a local agent. Back up your saves before testing. Enable one copy of Core, launch the game from Steam and follow [Connect setup](../release/CONNECT.md). Begin with read-only tools. To play, load your save manually, verify the slot with F8, then press F9 within 12 seconds to grant local control. If the prompt expires, press F8 again. Press F8 after granting control to revoke it. An action already in progress can finish. Grants expire on slot change or exit. Other processes under your account may use an active grant. Never forward the port. The game can autosave and unlock achievements. Review unknown results by command ID before continuing. Before deleting Connect, copy `SaveBackup` outside the installation directory and verify the copy.

Report issues with a redacted scene description, game build, action type and error code. Do not post credentials or save files.

## License

Original GameBridge code is provided under the [MIT License](../LICENSE). Harmony, Python and bundled dependencies retain their respective licenses. The source distribution does not contain the game, decompiled game code, save files, research archives or avatar assets. Build against your own copy of Chrono Ark.

本仓库包含 Core、MCP 客户端、DSH 集成和可选桌宠代码。游戏与第三方组件权利归各自权利人所有。

## Packaging

From a clean Git checkout, build Core with `py -3.11 tools/package_v14.py`. To build the code-only installer, run `py -3.11 tools/package_lite.py dist/Connect-Lite.zip` after creating the dist directory. The latter command requires a new output filename. The Windows dependency file pins one wheel per package for CPython 3.11 x64. Run the installed setup again to change the slot, then replace the host configuration entry.

The local manifest specifies private visibility for a new Workshop test. Check the visibility in the editor before any submission. This package does not publish anything automatically.
