# GameBridge Connect · Windows x64

轻量版需要 Windows x64、64 位 Python 3.11 和 py 启动器。请使用已更新的运行时。解压到新的可写目录，双击 Setup.cmd。首次运行会从 PyPI 下载固定版本的依赖，校验 SHA-256 并安装在本目录的 .venv 中。按 Enter 生成只读 MCP 配置，或输入 Save3 等当前存档名生成可游玩配置。把输出的 chronoark 条目加入宿主现有的 mcpServers，保留原有条目。自检成功后，配置保存在 chronoark-mcp.json。脚本不会改动宿主。切换模式时重新运行并替换宿主条目。迁移或升级时解压到新目录并重新配置，勿复制旧 .venv。

请先备份存档。在游戏里手动载入目标档，按 F8 核对存档名，再按 F9 允许本机程序控制。按 F8 撤销。操作可能消耗资源、自动保存。不要同时运行两个写入客户端。无法确定动作结果时查询 bridge_result，禁止自动重发。

遇到问题时，Agent 可以根据工具返回的提示在聊天中说明受阻步骤。需要手动处理时，请先接管，完成后明确告诉 Agent 重新观察。使用配套桌宠时可直接点「交还并继续」。结果未知时请保留当前会话，先核对原命令，避免重复消费。

## Windows x64 quick start

Install a maintained 64-bit Python 3.11 runtime with the Windows py launcher. Extract to a new writable folder and run Setup.cmd. Setup installs hash-pinned wheels from PyPI into a local .venv and runs an offline MCP self-test. Press Enter for read-only tools or type a slot such as Save3. Add the generated chronoark entry to the existing mcpServers section in your host. The output is saved in chronoark-mcp.json. Install in a fresh directory when upgrading or moving the client.

Back up your saves. Load the intended slot manually. Press F8 to review the slot and F9 to grant local control. Press F8 to revoke. Actions can spend resources and autosave. Use one controller at a time. Check uncertain commands via bridge_result before continuing.

The local service uses 127.0.0.1:18765. Other processes under your Windows account can use an active grant. The adapter sends game observations to the host. Check your model provider and host settings before using private data. Remove the host entry and folder to uninstall.
