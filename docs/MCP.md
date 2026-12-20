# GameBridge MCP 接入

Windows，Python 3.11，MCP SDK 2.3.0。宿主通过标准输入输出启动一个独立适配器。只连接本机 IPv4 回环端口。核心 Mod 和普通 CLI 无需安装 MCP。

已验证的宿主与客户端包括 Google Antigravity、DSH NEXT 和 Python MCP SDK。Antigravity 使用 `flash_lite` 在实际宿主上经备用端口连接模拟 Bridge，MCP 验证 5/5 步通过，覆盖宿主接入。Unity 实机游玩证据来自下文单独记录的 Python MCP SDK 和 DSH NEXT 测试。

## 玩家协助与错误恢复

工具正常返回时，若有 `feedback`，请在会话中说明哪一步受阻、已知结果、玩家可以怎样处理。保留原始 `httpStatus` 和 `result`。工具调用失败时，错误文本中的 `GB_HELP[类别]` 也有同样的建议。提示只能协助解释，不能充当操作已执行、已获授权或允许重试的证据。

- `refresh` 或 `connection`　保留进程。先检查 `bridge_health`，再按当前场景调用不带 `since` 的 `bridge_observe`。不要沿用旧候选或自动重发。
- `inspect`、`path`、`modal`、`inventory` 或 `manual`　若无法仅靠当前可见信息继续，请玩家主动接管。等确认交还后复核会话、存档、授权、原命令及新局面。只继续仍获授权的目标。
- `partial`　部分奖励已到账。核对剩余物品和背包，不要重复全领。
- `unknown`、`blocked` 或 `session`　暂停写入，保留读权限。用原始命令 ID 在同一游戏会话查 `bridge_result`，确有待对账动作才用 `bridge_reconcile`。缺历史不能推出失败。切档或结果仍不明时不要继续。

DSH 桌宠通过本地固定文案提示。已确认执行前拒绝的命令须由本次提交与历史回执交叉验证，核对会话、命令类型、ID、指纹和错误码。仅当治理状态允许时，`verifiedNotStarted` 才能用于交还。它不会把拒绝改成成功，也不会清除待对账命令。

## 安装与自检

在仓库根目录执行以下命令。已有兼容环境时也可直接使用它的 Python。

```powershell
py -3.11 -m venv dist/mcp-env
& .\dist\mcp-env\Scripts\python.exe -m pip install -r requirements-mcp.txt
& .\dist\mcp-env\Scripts\python.exe tools/check_mcp.py
```

自检使用模拟 HTTP 服务与独立 MCP 子进程，不需要打开游戏。预期日志包含主动拒绝，最终应显示 OK。

## Antigravity 插件

在源码根目录用已安装 MCP 的 Python 运行。以下命令分别用于只读、切换到指定存档和卸载。

```powershell
& .\dist\mcp-env\Scripts\python.exe -B -X utf8 tools/antigravity_setup.py
& .\dist\mcp-env\Scripts\python.exe -B -X utf8 tools/antigravity_setup.py --play-slot Save2 --port 18766
& .\dist\mcp-env\Scripts\python.exe -B -X utf8 tools/antigravity_setup.py --uninstall
```

默认安装到 `~/.gemini/config/plugins/chronoark-gamebridge`，包含 `chronoark-play` 技能和 `rules/AGENTS.md`，由 **Customizations → Installed** 管理。技能和规则在下一轮对话自动发现。首次安装或切换模式后，在 **Customizations → MCP Servers** 中将 `chronoark-gamebridge` 关闭再开启一次，加载 `mcp_config.json`。

stdio MCP 默认提供 5 个工具，加 `--play-slot SaveN` 后共 9 个工具。默认端口为 `18765`，游戏改用备用端口时请指定实际值。切换前先撤销授权、完成对账并关闭旧会话。安装器检查工具集合，游戏连接请在宿主中调用 `bridge_health` 验证。

插件服务可能显示为 `chronoark-gamebridge_chronoark-gamebridge`。使用发现的工具和 `chronoark-play` 技能。详见[插件与 Connect 安装说明](../integrations/antigravity/README.md)和 [Antigravity 插件文档](https://antigravity.google/docs/plugins/)。

## 选择权限

宿主选择 stdio。程序填入环境中 python.exe 的绝对路径。第一个参数填入仓库根目录下 bridge_mcp.py 的绝对路径。游戏若使用备用端口，追加两个参数 `--port` 和实际端口。不要把程序和参数拼成一个路径。

- 默认的 4 个游戏只读工具是 `bridge_health`（检查连接）、`bridge_observe`（观察局面）、`bridge_result`（查回执）和 `bridge_inspect`（查看提示）。原生提示可能短暂调用游戏 UI 预览。
- 第 5 个工具 `bridge_pet_reply` 只写入本地桌宠聊天。回复 `pendingPetMessages` 时用 `reply_to` 指定消息 ID。回复不会操作游戏、授权或交还控制权。
- 允许游玩时在宿主启动参数追加 `--play-slot` 和 `Save3`，替换为玩家授权的槽名。此时增加 `bridge_choices`、`bridge_act`、`bridge_act_batch`、`bridge_reconcile`。执行游戏动作可能消费道具、改变进度并触发自动保存。测试请先备份并核对云同步状态。
- 适配器只发布自动许可范围内的动作。需要人工确认的流程交给玩家。加载目标存档后按 F8，再按 F9 授权。按 F8 撤销，切档或退出也会撤销。在实际监听的本机端口（`18765..18774`），客户端先通过 `/health` 核对端口、会话、槽位和授权 ID，再在同一条 HTTP Keep-Alive 连接上提交携带凭据的 POST。本次加速只改客户端，兼容 Workshop Core 1.4.1。
- 同一 Windows 用户的新版客户端共享 `%LOCALAPPDATA%\ChronoArkGameBridge\actions.sqlite3`。连接成功后、发送动作前登记会话、授权槽位、命令 ID 和对账所需信息。确定结果后只保留已用 ID。**同一游戏会话内，即使切档也不能复用命令 ID。** 挂起记录跨进程保留，MCP 适配器重启后仍锁定原会话与原槽位。新会话或其他槽位可使用新 ID。旧记录若存在跨槽位重号，不能仅凭该 ID 的历史回执解除保护。共享锁只约束使用该客户端的程序，建议每局只运行一个写入客户端。

## 给 Agent 的操作说明

1. 调用 `bridge_health`。确认 ok 为真，protocolVersion 和 schemaVersion 均为 1，记住 sessionId，检查 mcpPlaySlot、humanControl、governanceState。玩家接管时只做普通观察。交还后重新完整观察。
2. 调用 `bridge_observe`，将 sessionId 原样传入 session_id。战斗使用 scene=battle，其他场景使用 scene=world。首次省略 since。只有保留了完整基线时才传其 revision。收到 view 时全量替换，收到差量时先核对 base，再按顶层字段合入 changed 并删除 removed 中的键。切场景时等待可操作窗口。
3. 查看详情调用 `bridge_inspect`，传 session_id、最新 revision、scope 和表中目标。原生预览加 native=true。结合 source、text、lines 和 partial 阅读。若原生提示明确要求普通查询，适配器会保留 nativeAttempt 并对同一目标做一次普通读取。若有选技弹窗，先查看弹窗候选。

| scope | 目标 |
|---|---|
| option | option_id |
| character_skill | slot_index，固定能力为 -1 |
| hand | instance_id |
| fixed | actor_id |
| buff | actor_id 和从零开始的 buff_index |
| inventory | slot_index 填当前世界物品 index 或战斗物品 itemIndex，存在 instanceId 时必须传 instance_id。item_source 默认 inventory，主动栏填 active。只读当前 revision 的缓存，省略 native。未鉴定时 text 为空。 |

4. 游玩模式下直接读取同级 `choices`。每次全量替换候选，即使 view 采用差量也一样。短号只绑定当前 session_id 与 revision。每次用全新 command_id 调用 `bridge_act(session_id, revision, command_id, choice_id="c0")`，按实际候选替换 c0。需要核对完整参数时仍可调用 `bridge_choices(session_id, revision, command_type)`，原样复制一项给旧接口 `bridge_act(session_id, revision, command_id, command_type, payload)`。两种传法互斥。
5. 默认 `include_observe=true`。核对 httpStatus、result、governanceState 后，直接使用成功回执中的 `nextObservation` 完整替换观察与候选，稳态每步一次工具调用。指定 false 可省去回读。回读失败时 OBSERVATION_UNAVAILABLE 保留已确认的回执，禁止重发。SUCCEEDED_AWAITING_MODAL_CHOICE 计入已完成步数并立即结束批次，直接使用 nextObservation 的 revision 和 choices 处理弹窗。没有新观察或出现 observationError 时，保留原回执，重查健康和完整观察。SUCCEEDED 只证明本步动作成功，胜负另查 verification.battleTerminal 与后续结算页。
6. 遇到超时或 OUTCOME_UNKNOWN，停止写入。适配器重启后，在原游戏会话和原授权槽位调用 `bridge_health`，从 `feedback.commandId` 找回原命令 ID。仍可观察并通过 `bridge_result(session_id, command_id)` 核对原回执。使用原 ID 调用 `bridge_reconcile(session_id, command_id)` 只读对账。HTTP 404 不能证明动作失败。证据不足时保留挂起记录，禁止换 ID 重试。确认已解除保护后重新观察，再决定下一步。

### 观察大小和短批次

紧凑视图按 columns 与 rows 对齐读取。候选中的 #101 → enemy0 表示手牌 instanceId 为 101、目标为 enemy0，对应参数 cardInstanceId 和 targetActorId。伤、疗为公开预览，inspect 表示缺少简述。敌人只显示公开倒计时，9+ 不能用于推断隐藏顺序。省略的描述和未知值不得臆测。8,192 字节是常见场景的 UTF-8 文本目标，大型地图和大量候选可能超出，不截断合法候选。

`bridge_act_batch(session_id, revision, command_id_prefix, mode, ...)` 只用于获准且无需临场判断的动作。前缀使用 1–77 位英文字母、数字、下划线或连字符，预留全新命令 ID，如 `trip-1`、`trip-2`。每一步独立授权、登记和核对回执，成功后重新观察。不要并发写入。

- `mode="dialogue_advance"` 默认 max_steps=12，范围 1–20。允许唯一的 dialogue_advance 与可选的 dialogue_skip 并存，只提交 dialogue_advance。跳过已开启、分支、不可读选择、弹窗或场景变化立即停止。
- `mode="steps"` 传入 1–6 项，例如 `[{"choice_id":"c0"},{"command_type":"play_card","match":{"cardInstanceId":101,"targetActorId":"enemy0"}}]`。仅第一项可用短号。match 按当前候选的载荷字段或 label 严格匹配，必须唯一。无参数动作可传空对象。禁止位置索引复用。后续物品步骤还必须在 match 中指定可见的 instanceId，例如 `{"itemSource":"inventory","itemIndex":0,"instanceId":101}`。每步按新观察核对实例，实例 ID 只用于匹配，不加入 Core 载荷。世界背包没有实例 ID 时按单步操作。每步都要满足同一会话、场景与操作权限。
- 返回 completedSteps、totalPlanned、stoppedReason、receipts，视情况附 offendingCommandId 和 nextObservation。核对每一项，停止后不自动续跑。未知结果用确切的分步 ID 对账。宿主超时应覆盖整批等待时间，超时后先查原命令和治理状态。

## 2026-12-12 隔离档实机记录

Windows / Steam build 24139319 / Bridge 1.4.0 / 已安装核心 SHA-256 `44800922E6DBF6B99C10A4DA06AFDBAD4D4F35BE4699A9408E5745FFC39AAAD3`。核心源码与 6c5c61e 相同。未替换 Mod。两轮均由 Agent 使用 Python MCP SDK 经独立 stdio 进程操作，未使用键鼠或屏幕。已有路线知识，使用 red-entry 的 Save3 副本，非盲玩、非从新开局连续通关。

| 轮次 | 证据 | 结论 |
|---|---|---|
| R55 | 41 次提交，41 次历史匹配，100 次观察 | 36 次 SUCCEEDED，5 次待选。红色荒野第三回合战败，确认结果后返回方舟 |
| R55 提示 | 33 次，30 次 HTTP 200，3 次 409 | 1 次原生渲染保护，2 次选技弹窗期间手牌不可查。三次均保留证据并回放 |
| R56 | 20abb03，11 次提交均取自 bridge_choices，11 次历史匹配 | 第二次独立启动至首回合，群攻、指定目标和修正后的提示行为验证完毕后主动退出，无胜负 |

R55 的参数由 SDK 调用方从 MCP 观察表展开。R56 将这一步转到适配器。每次动作均对照请求的观察版本、候选、命令 ID、服务端指纹、历史状态和下一帧。R55 的 303-act 记录战败，306-observe 尚在过渡，308-observe 才出现 game_over，311-act 确认后 316-observe 为 ark。战斗结束时应核对终局证据与后续窗口。

R56 的 049-inspect 在弹窗期间拒绝手牌并返回下一步说明，066-inspect 在完成选择后读到同实例正文。065-inspect 保留约翰固定能力的原生拒绝并返回 partial=true 的普通说明。普通说明未认定为完整原生正文。

两轮均校验 Steam Cloud 已关、游戏已退出、检查点文件及备份，退出后各自逐文件核对 49 份存档和原 Mod。离线 Python 231 项与 MCP 专项 5 项通过。未知回执保护与错槽拒绝使用模拟服务验证。

## DSH NEXT 命令行

已验证 Windows DSH NEXT 2.0.22-next 内置 @deepseek-ai/dsh 0.2.2-rc.1，使用已登录的 DeepSeek 账号和 deepseek-flash。先按本文安装 MCP，再用同一 Python 环境执行。启动器依赖桌面包内的 CLI 路径，应用升级可能需要重新核对。

```powershell
# 默认只读，检查连接
py -3.11 -X utf8 tools/dsh_next.py "检查游戏连接并报告当前场景"

# 会写入游戏，先隔离并备份指定存档。日志路径须是新文件
py -3.11 -X utf8 tools/dsh_next.py --play-slot Save3 --log dist/dsh-run.jsonl "继续现有 Save3，在地图打开角色页，查看两张技能后关闭，核对回执并停止。不要新开，不要消费。"
```

工具以临时工作目录和 --patch 启动独立 headless 会话，使用官方账号服务，不修改桌面配置。未指定 --play-slot 时仍会请求模型。调用使用现有账号额度，游戏观察进入该模型的上下文。启动器不负责备份存档。限制使用 GameBridge 工具的提示属于任务指令，不能替代宿主工具隔离。进程成功完成还需查任务报告、动作状态和后续快照。可选日志保存工具事件、用量及最终回答，不记录思考事件。headless 的 JSON 事件有长度上限，truncated=true 时不能直接解析为完整结果。用原始会话对应的工具结果或独立回执补证。

### R57 实机验收

2026-12-12，在同一 red-entry 隔离副本上使用两个独立 DSH 会话。游戏核心和检查点同 R55。第一段用临时启动脚本，第二段使用 tools/dsh_next.py。两段任务均未提供路线坐标、技能选择或目标，第二段提示未见格子时可用方向行走。全部 46 次工具调用均属于 GameBridge 命名空间。

| 会话 | 工具调用 | 成功动作 | inputTokens | cacheReadTokens | outputTokens |
|---|---:|---:|---:|---:|---:|
| 启动、继续、查看约翰两张技能、返回地图 | 19 | 7 | 43,364 | 313,856 | 3,888 |
| 地图寻路、开场两次选技、打一张牌 | 27 | 6 | 68,244 | 1,056,640 | 7,959 |

用量按 DSH status.usage 分步累加，不推算金额。两个会话都完成退出。选技窗口挡住手牌时收到一次 409，随后改查选项并在窗口关闭后成功查看手牌。虚弱烟雾使法力 4→3、手牌 5→4，四敌均出现虚弱和中毒。模型战报把扣血概括为全部 4 点，实际神枪手从 44 到 39，其余三名从 71 到 67。按目标在首张牌后停止，未评估完整战斗胜率。

用独立只读 MCP 查询 13 条历史并与命令指纹核对。通过两份 DSH 会话中的工具输出补齐 16 条截短记录后，复核 13 份请求均在对应观察的候选范围内。游戏正常退出，49 份存档和原 Mod 校验一致。
