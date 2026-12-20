# GameBridge Connect Lite · 快速上手说明

双击 **`Setup.cmd`**，按提示输入客户端数字，其他步骤可用推荐默认值。第一次建议只让 AI 当参谋，先确认它能看懂你这一局。

## 第一步　退出游戏，运行向导

1. **先退出游戏**，打开 `GameBridge-Connect` 文件夹，双击 `Setup.cmd`。如果提示缺少 64 位 Python 3.11，把窗口里的 `winget` 命令复制到 PowerShell 运行，装好后重新双击。
2. 询问是否备份时，直接回车。向导只复制存档。请看清窗口显示的备份位置，提示「没找到」时就没有生成备份。
3. 输入客户端数字并回车。问到存档号时，**直接回车当参谋**，想代玩就填对应存档号，例如 `3` 或 `Save3`。DSH NEXT 还要在下一步为插件选择同一模式。

### 无法从 PyPI 下载时，怎样离线安装？

1. 准备一台能联网、装有 64 位 Python 3.11 和 `py` 启动器的 Windows 电脑。解压同一版 Connect，在 `GameBridge-Connect` 文件夹打开 PowerShell，运行下面的命令，等所有 `.whl` 文件下载完成。

   ```powershell
   py -3.11 -m pip download --only-binary=:all: --require-hashes -r .\requirements-connect-win311.txt -d .\wheelhouse
   ```

2. 将整个 `wheelhouse` 文件夹复制到离线电脑的 `GameBridge-Connect` 目录，与 `Setup.cmd` 放在一起。离线电脑也需要 64 位 Python 3.11 和 `py` 启动器。
3. 在离线电脑的 `GameBridge-Connect` 目录打开 PowerShell，运行 `.\Setup.cmd --wheelhouse .\wheelhouse`，照常选择客户端和存档。`--wheelhouse` 指向存放 `.whl` 文件的目录。向导只从该目录安装并校验文件，缺包或校验失败时请用同一版清单重新下载。

## 第二步　按客户端完成配置

| 向导选项 | 向导结束后要做什么 |
| --- | --- |
| 1 · Google Antigravity | 向导已安装插件。打开 **Customizations → MCP Servers**，把 `chronoark-gamebridge` 关掉再打开。不要再手动安装一次。 |
| 2 · OpenAI Codex | 首次使用可把向导给出的整行命令粘进 PowerShell 运行。已有配置时，先备份 Codex 的 `config.toml`，用新生成的 `codex-mcp-config.toml` 内容替换原来的 GameBridge 配置段，保留其他设置。完成后重启 Codex。 |
| 3 · DSH NEXT | 按下表生成插件，再在 DSH NEXT 里安装生成的 `DSH-Plugin`，不要重复添加 MCP。 |
| 4 · 其他 MCP 客户端 | 将 `chronoark-mcp.json` 中的 `chronoark` 条目加入客户端，已有同名条目就替换，再重新加载配置。 |

**DSH NEXT 生成插件**时，在同级的 `GameBridge-Companion` 文件夹双击 `Configure.cmd`，或打开 PowerShell 运行对应命令。下表用 `Save3` 举例，请换成你的存档名。

| 想怎么用 | 双击后怎么填 | PowerShell 命令 |
| --- | --- | --- |
| 只读参谋 | 直接回车 | `py -3.11 configure.py --read-only` |
| 只读参谋，桌宠绑定指定存档 | 用右侧命令 | `py -3.11 configure.py --read-only --pet-slot Save3` |
| 代玩 | 输入 `Save3` | `py -3.11 configure.py --slot Save3` |

**换存档或切换模式**时，先按 F8 撤销已有授权，等当前动作结束并核对结果，再关闭旧会话、退出游戏。重新运行 `Setup.cmd` 选择模式，按上表完成最后一步。Antigravity 要开关一次插件服务，Codex 要更新配置并重启，DSH NEXT 要按所选模式重新生成并更新插件。选择更新桌面快捷方式会替换原有的宿主、端口和存档绑定，选只读会清除原存档绑定。

如果你改过 Antigravity 受管插件里的 `chronoark` 或 `chronoark-gamebridge` 条目，向导会在更新前备份原条目，并显示 `.bak` 文件的位置。备份可能包含私人配置，请妥善保管。

## 第三步　进游戏确认连通

向导里的 **MCP 启动自检**只验证连接工具能否启动。即使游戏没开，自检也可以通过。

从 Steam 启动《超时空方舟》，只启用一份 GameBridge，手动载入存档。可以直接把下面这句话发给 AI。

> 请调用 `bridge_health` 检查游戏连接，告诉我 `ok`、当前存档和配置的代玩存档。再用 `bridge_observe` 看看当前场景，先不要操作。

确认 `ok` 为 `true`，再核对场景和存档。准备代玩时，检查 `mcpPlaySlot` 是否和载入的存档一致。Antigravity 或 Codex 用户如果创建了独立桌宠快捷方式，进档后可双击桌面的「GameBridge 桌宠」。

- **让 AI 代玩**时，按 **F8** 看左上角存档名，确认和配置一致后在 **12 秒内按 F9** 授权。超时请重按 F8。代玩可能消耗道具、触发自动保存或解锁成就。
- **想自己接手**时，再按 **F8** 阻止后续动作。已在执行中的当前动作可能会先结束，请稍等结果稳定。游戏不会暂停。
- **端口变了**时，在 `GameBridge-Connect` 文件夹打开 PowerShell，运行 `.\Setup.cmd --port 18766`，按实际端口替换数字，重新选择原客户端和模式。DSH NEXT 还要在伴侣目录保留模式参数重新生成插件。只读用 `py -3.11 configure.py --read-only --port 18766`，绑定桌宠再加 `--pet-slot Save3`，代玩用 `py -3.11 configure.py --slot Save3 --port 18766`。只传端口会切回只读并清除存档绑定。
- **想做完整模拟测试**时，运行 `.\Setup.cmd --full-check`。测试使用模拟服务，实际连通仍需进游戏查 `bridge_health`。

## 桌宠提问后，AI 什么时候会继续？

接管不会暂停游戏。等当前动作结束后再发问题，关掉提问窗口仍会保留接管。

- **独立桌宠**把问题放进本地队列。AI 下次调用 `bridge_health` 才能读到 `pendingPetMessages`，用 `bridge_pet_reply` 回复到桌宠。它不会自动唤醒客户端。点「结束接管」不会请求续玩，需要继续时请在客户端让 AI 重新观察并确认授权。
- **DSH 原生插件**把提问直接发到绑定的 DSH 会话。只读时点「结束接管」，不会自动续玩。代玩时点「交还并续玩」，插件核对原会话、存档、授权和上次动作结果后，才会请 AI 重新观察并继续已授权的未完成目标。

## AI 不确定刚才那一步有没有成功，怎么办？

先停下，**不要让 AI 重做**。留在原游戏会话和原存档，让 AI 用原命令编号查 `bridge_result`，必要时用 `bridge_reconcile` 核对。等动作结束，对照画面检查手牌、背包或奖励有没有变化。仍拿不准就保持暂停。

如果原回执仍是 `OUTCOME_UNKNOWN`，你已核实现场并决定如何处理，可以在桌宠求助卡上确认。没有桌宠时，在 **`GameBridge-Connect` 文件夹**（能看到 `Setup.cmd`）打开 PowerShell，用向导安装的 Python 执行下面这条命令。先把引号里的四项换成你的实际值。

```powershell
.\.venv\Scripts\python.exe -B -X utf8 .\app\tools\resolve_unknown.py --session "原会话编号" --slot "Save2" --command-id "原命令编号" --resolution "你的决定"
```

| 必填参数 | 怎么填 |
| --- | --- |
| `--session` | 原游戏会话的 `sessionId`，可让 AI 从 `bridge_health` 查出。 |
| `--slot` | 原授权存档的完整名称，例如 `Save2`。 |
| `--command-id` | 原回执的 `commandId`。批量操作要用出问题的那一步的编号，可核对 `bridge_health` 中的 `feedback.commandId`。 |
| `--resolution` | 确认已生效填 `HUMAN_CONFIRMED_APPLIED`，确认没生效填 `HUMAN_CONFIRMED_NOT_APPLIED`，决定接受眼前局面填 `HUMAN_ACCEPTED_CURRENT_STATE`。 |

备用端口还要在末尾加 `--port 18766`（按实际端口替换）。核对终端显示的决定，按提示亲自再输入一次原命令编号确认。脚本只记录你的判断，不会重做动作或恢复存档。提示会话、存档、授权或回执不匹配时请停下。确认完成后让 AI 重新观察，再决定下一步。

## 安全恢复存档

1. **先退出游戏**，留意 **Steam 云同步**，等同步结束再动文件。先把当前存档另存一份，保留这份副本和原备份。
2. 在 `GameBridge-Connect\SaveBackup\日期-时间` 中找到要恢复的那次备份。核对账号、存档号和时间，只将需要的文件复制回对应的原位置。不要把不同账号的文件混在一起。
3. 遇到云端与本地冲突，先比对时间和进度，拿不准就取消，避免覆盖想保留的版本。进游戏核对进度后再授权代玩。

## 工具、版本与卸载

- 标准 MCP 默认提供 5 个工具。其中 4 个只读工具用于检查连接、查看局面、核对结果和查看提示。`bridge_pet_reply` 只给本地桌宠回复消息。指定代玩存档后共有 9 个工具，实际操作仍需游戏内授权。
- 已核对 Steam Build `24139319` 和 `27371340` 两版的技能提示预览和说明模板。复杂机制仍在逐项验证，请以游戏内显示为准。
- 首次安装默认从 PyPI 下载并校验固定版本组件，装在本目录 `.venv` 里。安装中断后可重新运行向导。如果 Python 或 pip 缺失，向导会保留残缺的环境并显示位置，再重建 `.venv`。移动目录后请重新安装。
- 一次只让一个客户端操作游戏，不要把本机端口（`18765..18774`）转发到公网。
- 卸载前按 F8 撤销已有授权，等动作结束后退出游戏。移除客户端里的插件或配置。**先把 `SaveBackup` 整个文件夹复制到安装目录之外，确认副本完整后再删除 Connect 目录和桌面快捷方式。**
- 更多说明见 [GameBridge 项目主页](https://github.com/Anontokyo111/ChronoArk-GameBridge)。
