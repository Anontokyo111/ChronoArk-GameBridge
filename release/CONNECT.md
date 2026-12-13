# GameBridge Connect · Windows x64

轻量版需要 Windows x64、64 位 Python 3.11 和 py 启动器。请使用已更新的运行时。解压到新的可写目录，双击 Setup.cmd。首次运行会从 PyPI 下载固定版本的依赖，校验 SHA-256 并安装在本目录的 .venv 中。通用 stdio MCP 宿主用户按 Enter 生成只读配置，或输入 Save3 等当前存档名生成可游玩配置。把输出的 chronoark 条目加入宿主现有的 mcpServers，保留原有条目。自检成功后，配置保存在 chronoark-mcp.json。Setup.cmd 不会改动宿主。切换通用宿主的模式时重新运行并替换宿主条目。迁移或升级时解压到新目录并重新配置，勿复制旧 .venv。

请先备份存档。在游戏里手动载入目标档，按 F8 核对存档名，再按 F9 允许本机程序控制。按 F8 撤销。操作可能消耗资源、自动保存。不要同时运行两个写入客户端。无法确定动作结果时查询 bridge_result，禁止自动重发。

遇到问题时，Agent 可以根据工具返回的提示在聊天中说明受阻步骤。需要手动处理时，请先接管，完成后明确告诉 Agent 重新观察。使用配套桌宠时可直接点「交还并继续」。结果未知时请保留当前会话，先核对原命令，避免重复消费。

## Google Antigravity 原生插件

运行 Setup.cmd 后按 Enter。若先前手工注册了 GameBridge MCP，请停用该条目。在解压根目录执行以下命令，安装默认只读的插件。

```powershell
.\.venv\Scripts\python.exe -B -X utf8 app/tools/antigravity_setup.py
```

插件包含 `chronoark-play` 技能和 `rules/AGENTS.md`。默认提供四个只读工具。要启用七工具游玩模式，先撤销游戏授权并对账，再在安装命令后追加 `--play-slot SaveN`，将 `SaveN` 换为目标存档。使用备用端口时追加 `--port` 和实际端口。首次安装或切换模式后，在 **Customizations → MCP Servers** 中将 `chronoark-gamebridge` 关闭再开启一次。详见[源码插件指南](../integrations/antigravity/README.md)或包内 `app/integrations/antigravity/README.md`。

未知动作结果的写锁跨进程保留，约束原游戏会话和存档槽位。重启后仍用原命令 ID 对账。客户端在实际监听端口（`18765..18774`）上通过同一条 HTTP Keep-Alive 连接核对端口、会话、槽位和授权 ID，再发送动作授权凭据。

## Windows x64 quick start

Install a maintained 64-bit Python 3.11 runtime with the Windows py launcher. Extract to a new writable folder and run Setup.cmd. Setup installs hash-pinned wheels from PyPI into a local .venv and runs an offline MCP self-test. Press Enter for read-only tools or type a slot such as Save3. For a generic stdio host, add the generated chronoark entry to the existing mcpServers section. For Antigravity, use the native plugin instructions above. The output is saved in chronoark-mcp.json. Install in a fresh directory when upgrading or moving the client.

Back up your saves. Load the intended slot manually. Press F8 to review the slot and F9 to grant local control. Press F8 to revoke. Actions can spend resources and autosave. Use one controller at a time. Check uncertain commands via bridge_result before continuing.

The local service defaults to 127.0.0.1:18765 and can fall back through port 18774. Configure the client with the port the game is actually using. Other processes under your Windows account can use an active grant. The adapter sends game observations to the host. Check your model provider and host settings before using private data. Remove the host entry and folder to uninstall. For Antigravity, use the plugin installer with `--uninstall`.
