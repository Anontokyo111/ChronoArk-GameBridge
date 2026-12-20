# 在 Antigravity 使用 Chrono Ark GameBridge

先安装游戏 Core。按你下载的版本选择一种接入方式。

## Connect Lite 用户

1. 解压到新目录，双击 `Setup.cmd`，输入 `1` 选择 Google Antigravity。存档号留空只当参谋，代玩就填对应存档号，例如 `2` 或 `Save2`。
2. 向导已经装好插件。**不要再运行手动安装命令**，也不用另加 MCP 条目。手动安装时省略 `--play-slot` 会把刚选的代玩存档重置为只读。
3. 打开 **Customizations → MCP Servers**，将 `chronoark-gamebridge` 关掉再开启。进游戏载入存档后，请 AI 调用 `bridge_health` 检查连接和配置的存档。

换存档或切回只读时，先按 F8 撤销已有授权，等当前动作结束并核对结果，退出游戏后重新运行向导，再执行第 3 步。使用备用端口时，在连接包目录打开 PowerShell，运行 `.\Setup.cmd --port 18766`，按实际端口替换数字。

## 源码或内置 Python 的便携版用户

要手动安装原生插件，请在对应根目录打开 PowerShell。已按便携版说明手动添加 MCP 的用户，应先停用旧条目，避免重复连接。

| 来源 | 准备 | 只读安装命令 |
| --- | --- | --- |
| 源码 | 用 Python 3.11 执行 `python -m pip install -r requirements-mcp.txt` | `python -B -X utf8 tools/antigravity_setup.py` |
| 便携版 | 保留同目录的 `python.exe` 和 `app` | `.\python.exe -B -X utf8 app/tools/antigravity_setup.py` |

手动安装时，按实际端口在命令后追加例如 `--port 18766`。代玩再加 `--play-slot Save2`，换成你的存档名。切换前撤销授权、核对未决动作并关闭旧会话。切回只读时保留端口，去掉 `--play-slot Save2` 重跑。每次安装或更新后，都要在 **Customizations → MCP Servers** 中将 `chronoark-gamebridge` 关闭再开启一次。

安装器将插件放入 `~/.gemini/config/plugins/chronoark-gamebridge`，只管理这个目录。配置引用本地 Python 和桥接脚本的绝对路径，请保留原目录，移动后重新安装。不要手改宿主 config.json。可用 `--python` 指定装有 MCP 的解释器，用 `--bridge-dir` 指定包含 bridge_mcp.py 的目录。

手动卸载时先撤销授权、停用插件，再给安装命令追加 `--uninstall`。自定义安装须沿用相同的 `--target-dir`。切换会替换受管插件目录，请勿在其中存放个人文件。

## 检查插件和游戏授权

在 **Customizations → Installed** 中查看、启用或停用插件。首次安装后，Antigravity 会在下一轮对话自动发现 `skills/` 和 `rules/`。安装自检只检查工具握手，实际游戏连接请用 `bridge_health` 确认。默认端口为 `18765`，备用端口为 `18766..18774`。

默认提供 5 个工具。`bridge_health`、`bridge_observe`、`bridge_result`、`bridge_inspect` 是 4 个只读工具。`bridge_pet_reply` 仅向本地桌宠回复消息，不能操作游戏或改变授权。指定代玩存档后增加候选查询、单步行动、批量行动和对账，共 9 个工具。

代玩前先备份存档，只启用一份控制客户端。游戏内载入目标档，按 F8 核对后按 F9 授权。行动可能消耗资源并自动保存。再次按 F8 阻止后续动作，已开始的动作可能会完成。

## 低延迟游玩

兼容 Workshop Core 1.4.1。先查 `bridge_health` 并完整调用一次 `bridge_observe`。按最新 choices 选择 `bridge_act(choice_id=...)`，每步传入当前 session_id、revision 和全新 command_id。成功后直接从 nextObservation 决策，详情按需用 `bridge_inspect`。仍可使用 bridge_choices 和完整 payload。

只有纯对白或确定的短序列才用 `bridge_act_batch`。检查逐步回执与停止原因。遇到 HUMAN_CONTROL 等待玩家交还，遇到 OUTCOME_UNKNOWN 用原分步 ID 查回执并对账。切勿重试或重放整批。详见[协议与恢复步骤](https://github.com/Anontokyo111/ChronoArk-GameBridge/blob/main/docs/MCP.md)。离线时可在连接包中打开 `app/docs/MCP.md`。
