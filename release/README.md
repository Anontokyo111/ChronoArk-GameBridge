# Chrono Ark GameBridge · 1.4.1

Core 面向 Windows x64 和《超时空方舟》v1.2.10，测试基线为 Steam build 24139319。

- 安装一个来源的 Core，从 Steam 启动游戏并启用 Mod。按 [Connect 安装说明](CONNECT.md)配置客户端，先使用只读工具。
- Google Antigravity 原生插件包含 `chronoark-play` 技能和 `rules/AGENTS.md`。默认提供四个只读工具，指定 `--play-slot SaveN` 后提供七个工具。首次安装或切换模式后，在 **Customizations → MCP Servers** 中将 `chronoark-gamebridge` 关闭再开启一次。见[插件指南](../integrations/antigravity/README.md)。
- Antigravity 实际宿主经备用端口连接模拟 Bridge，MCP 验证 5/5 步通过。Unity 实机游玩证据来自 Python MCP SDK 和 DSH NEXT。见 [MCP 验收记录](../docs/MCP.md)。
- 未知动作的写锁跨进程保留，约束原游戏会话和存档槽位。保留原命令 ID 对账。客户端在实际监听端口（`18765..18774`）上通过同一条 HTTP Keep-Alive 连接验证端口、会话、槽位和授权 ID，再发送动作授权凭据。
- 手动载入目标存档，按 F8 核对槽名，按 F9 授权。按 F8 撤销。切换存档或退出后需重新授权。
- 可选的 DSH NEXT 桌宠为独立的 [Companion 0.2.1](https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/tag/companion-v0.2.1)。使用与接管说明见[桌宠文档](../integrations/dsh/COMPANION.md)。

源码构建和打包见[项目首页](../README.md#packaging)。[创意工坊说明](WORKSHOP.md)提供中英文介绍。
