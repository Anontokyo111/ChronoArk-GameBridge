# 在 Antigravity 使用 Chrono Ark GameBridge

先安装并启用游戏 Core。按下表从相应根目录执行一条 PowerShell 命令。首次只读，无需启动游戏即可验证 stdio。

| 来源 | 准备 | 安装 |
| --- | --- | --- |
| 源码 | 用 Python 3.11 执行 `python -m pip install -r requirements-mcp.txt` | `python -B -X utf8 tools/antigravity_setup.py` |
| Connect / Lite 纯代码 ZIP | 解压到新目录，运行 Setup.cmd，按 Enter，无需手动合并生成的 MCP 条目 | `.\.venv\Scripts\python.exe -B -X utf8 app/tools/antigravity_setup.py` |
| 本地嵌入式 Connect | 保留同目录的 python.exe 和 app | `.\python.exe -B -X utf8 app/tools/antigravity_setup.py` |

安装器将插件放入 `~/.gemini/config/plugins/chronoark-gamebridge`，只管理这个目录。配置引用本地 Python 和桥接脚本的绝对路径，请保留原目录，移动后重新安装。不要手改宿主 config.json。可用 `--python` 指定装有 MCP 的解释器，用 `--bridge-dir` 指定包含 bridge_mcp.py 的目录。

在 Antigravity 的 **Customizations → Installed** 中查看、启用或停用插件。点击提示检查连接，核对 `bridge_health` 和四个只读工具。不要同时启用另一份控制客户端。

- 首次安装后，Antigravity 会在下一轮对话自动发现 `skills/` 和 `rules/`。
- 首次安装或切换模式后，在 **Customizations → MCP Servers** 中将 `chronoark-gamebridge` 关闭再开启一次，以加载新增或更新的 `mcp_config.json`。

- 默认端口为 18765。游戏在 18765..18774 之间选用可用端口，按实际监听值追加例如 `--port 18766`。
- 要游玩，先备份存档，停用旧会话，在安装命令后追加例如 `--play-slot Save2 --port 18766`，重新加载后应有八个工具。游戏内载入目标档，按 F8 核对后按 F9 授权。行动可能消费资源并自动保存。
- 按 F8 撤销，核对未决动作后关闭旧会话。保留端口，去掉 `--play-slot Save2` 重跑即可恢复只读。切换会替换整个受管插件目录，请勿在其中存放个人文件。
- 卸载时先撤销授权、停用插件，再给安装命令追加 `--uninstall`。自定义安装须沿用相同的 `--target-dir`。
- 诊断可加 `--json`。仅在明确需要时用 `--skip-smoke` 跳过工具握手。离线完整测试用同一解释器在本文件所在目录执行 `python -B -X utf8 check.py`，请先关闭游戏以释放 18766。

## 低延迟游玩

兼容 Workshop Core 1.4.1。先查 `bridge_health` 并完整调用一次 `bridge_observe`。按最新 choices 选择 `bridge_act(choice_id=...)`，每步传入当前 session_id、revision 和全新 command_id。成功后直接从 nextObservation 决策，详情按需用 `bridge_inspect`。仍可使用 bridge_choices 和完整 payload。

只有纯对白或确定的短序列才用 `bridge_act_batch`。检查逐步回执与停止原因。遇到 HUMAN_CONTROL 等待玩家交还，遇到 OUTCOME_UNKNOWN 用原分步 ID 查回执并对账。切勿重试或重放整批。详见[协议与恢复步骤](../../docs/MCP.md)。
