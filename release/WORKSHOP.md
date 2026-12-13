# Chrono Ark GameBridge 1.4.1 · 创意工坊页面草案

## 把当前局面交给你的 AI 助手

想问队伍里谁最需要治疗，或让 Agent 接手一段探索？GameBridge 把地图、手牌、队伍和当前选择提供给支持的客户端。你可以只让它观察，也可以授权它操作指定存档。

**订阅内容只有游戏内接口。** 连接 Agent 另需 GameBridge Connect 和兼容的 MCP 宿主。Mod 不提供模型、账号、额度或桌宠素材。使用在线模型可能产生费用。

Google Antigravity 原生插件由 Connect 中的 `app/tools/antigravity_setup.py` 安装，包含 `chronoark-play` 技能和 `rules/AGENTS.md`。stdio MCP 默认提供四个只读工具，`--play-slot SaveN` 提供七个工具。Antigravity 实际宿主通过备用端口连接模拟 Bridge，MCP 验证 5/5 步通过，覆盖宿主接入。

动作结果未知时，客户端只暂停原游戏会话和存档槽位的写入，MCP 适配器重启后仍可按原命令 ID 对账。客户端使用实际监听的端口（`18765..18774`），在同一条 HTTP Keep-Alive 连接通过健康检查后才发送授权凭据。

### 第一次使用

1. 备份存档，停用其他版本的 GameBridge。从 Steam 启动游戏并启用本 Mod。
2. 配置 Connect，先用只读模式查看队伍。Antigravity 首次安装插件或切换模式后，在 **Customizations → MCP Servers** 中将 `chronoark-gamebridge` 关闭再开启一次。
3. 需要代玩时手动载入存档，按 F8 核对槽名，按 F9 允许本机程序控制。再次按 F8 可撤销。切换存档或退出后需要重新授权。

**测试版提醒**　操作可能消耗资源、自动保存或解锁成就。撤销不会中断已经开始的动作。请只在可信电脑上使用，不要公开本机端口。同一 Windows 用户下的其他进程也可能使用当前授权。

测试平台为 Windows x64，游戏 v1.2.10。反馈时请附游戏版本、复现步骤与错误码，隐去个人信息。

## English

Connect Chrono Ark to an agent for observation, questions and optional play. This Workshop item contains the in-game bridge only. GameBridge Connect and a compatible MCP host are required separately. No model account, API credits or avatar assets are included.

Connect includes a native Google Antigravity plugin installer, `app/tools/antigravity_setup.py`, with the `chronoark-play` skill and `rules/AGENTS.md`. It exposes four read-only stdio MCP tools by default and seven with `--play-slot SaveN`. After installing or switching modes, toggle `chronoark-gamebridge` off and back on under **Customizations → MCP Servers**. A live Antigravity host passed all five MCP checks against a mock bridge on a fallback port. This check covered host integration.

If an action outcome is unknown, the client keeps the affected game session and save slot locked for writes across adapter restarts. Use the original command ID to reconcile the outcome. On the active loopback port (`18765..18774`), the client sends the grant only on the same HTTP keep-alive connection that passed the health check.

Back up your saves, disable duplicate copies and launch via Steam. Start in read-only mode. Load a save manually, press F8 to check its name and F9 to allow local control. Press F8 again to revoke. Existing actions may finish. Local programs under your Windows account can use an active grant. Do not forward the port. Play can spend items, autosave and unlock achievements. Tested on Windows x64 with Chrono Ark v1.2.10.
