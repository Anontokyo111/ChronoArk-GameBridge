# GameBridge Connect · 快速上手说明

这个文件夹就是把《超时空方舟》和你的 AI 客户端连起来的桥梁。不需要懂编程，双击 **`Setup.cmd`** 跟着中文提示一路回车就能配好。

## 三步连上游戏

1. **先退出游戏，双击 `Setup.cmd`。**
   - 没装 64 位 Python 3.11 时，窗口会直接给出一条 `winget` 一键安装命令，复制到 PowerShell 回车装好再重新双击即可。
   - 向导会先问要不要**一键备份你的方舟存档**（强烈建议直接回车备份，只复制不改原档）。
2. **选你用的 AI 客户端和模式：**
   - **1. Google Antigravity（反重力）**：向导会自动装好原生插件。装完打开 Antigravity 的 **Customizations → MCP Servers**，把 `chronoark-gamebridge` 关掉再开一次。
   - **2. OpenAI Codex（桌面版 / 命令行）**：把向导最后给出的命令粘进 PowerShell 运行（或把同目录 `codex-mcp-config.toml` 粘进 Codex 的 `config.toml`），然后重启 Codex。
   - **3. DSH NEXT（带小桥桌宠）**：接着双击隔壁 `GameBridge-Companion\Configure.cmd`，填上你的存档名（如 `Save3`），把生成的 `DSH-Plugin` 装进 DSH NEXT，小桥会自动出来（不要重复加 MCP）。
   - **只读参谋 vs 代玩**：存档号直接按回车 = 只读参谋（AI 只能看局面给建议）；输入 `1`、`2`、`3` 或 `Save1~Save3` = 代玩指定存档。
3. **启动游戏，开始对话！**
   - 从 Steam 启动《超时空方舟》，只启用一份 GameBridge，手动载入存档。
   - 想用独立桌宠（Antigravity / Codex）：进档后双击桌面上刚建好的 **「GameBridge 桌宠」** 图标即可（无黑框，自带图标）。
   - 想让 AI 实际操作时，在游戏里按 **F8** 核对左上角存档名，再按 **F9** 放行；随时再按 **F8** 可立刻停掉 AI 写入。

## 常用小技巧

- **换存档 / 切只读或代玩**：再次双击 `Setup.cmd` 即可，已有环境会跳过下载，几秒钟就能切完。
- **备份在哪里**：在 `GameBridge-Connect\SaveBackup\日期-时间` 下面，向导只做只读复制，绝不会删除或覆盖原存档。
- **完整离线自检 / 备用端口**：平时双击会自动跑快速连通检查；如果要跑完整模拟测试可运行 `Setup.cmd --full-check`；游戏端口顺延到备用端口时可加 `--port 18766`。
- **遇到动作结果不明**：先别让 AI 重复出牌。使用桌宠的可以直接在求助卡上核对并点确认；没开桌宠的可以按提示运行 `app\tools\resolve_unknown.py`。
- **卸载**：先在游戏里按 F8 撤销授权，移除客户端里的插件或配置，把需要留着的 `SaveBackup` 移走后，直接删掉解压目录和桌面快捷方式即可。

## 注意事项

- 首次安装需要联网从 PyPI 下载固定版本组件（带 SHA-256 校验），全部装在本目录 `.venv` 里，不会弄脏系统环境。移动目录后请重新安装，不要直接复制旧 `.venv`。
- 一次只让一个 AI 客户端操作游戏；不要把本机端口（`18765..18774`）转发到公网。
- 详细图文说明、三客户端对比与四句开场白模板见仓库 [README.md](https://github.com/Anontokyo111/ChronoArk-GameBridge)。
