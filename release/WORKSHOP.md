# 超时空方舟 GameBridge · 让 AI 陪你打这一局

想自己打、让 AI 在旁边当参谋？还是想考考 DeepSeek、GPT、Gemini 能不能替你打穿专家难度？
装好 GameBridge 后，AI 就能直接看到你这局的队伍、手牌、遗物、技能说明和地图——既可以只给建议不动手，也可以在你亲手授权后帮你出牌、走地图。

## 30 秒选好你要用的 AI 客户端

| 客户端 | 怎么连网 | 桌宠体验 | 最适合谁 |
| --- | --- | --- | --- |
| **DSH NEXT** | 国内直接能用（支持 DeepSeek 等国产模型） | 自带小桥桌宠，可向当前会话提问，授权代玩时可交还并续玩 | 想用中文边玩边聊、随时插嘴指挥的玩家 |
| **Google Antigravity（反重力）** | 需要能正常访问 Google 服务 | 可选独立小桥桌宠（支持桌宠聊天框直聊） | 已有 Google 账号，想让向导全自动装好插件 |
| **OpenAI Codex** | 需要能正常访问 OpenAI 服务 | 可选独立小桥桌宠（支持桌宠聊天框直聊） | 平时就用 Codex，想直接拿专家难度/残局考考模型 |

> **国内打不开 GitHub？不用折腾！** 直接订阅 [二合一合集（3855069642）](https://steamcommunity.com/sharedfiles/filedetails/?id=3855069642)（或单独订阅 [桌宠与连接包 3855069228](https://steamcommunity.com/sharedfiles/filedetails/?id=3855069228)），Steam 会自动把 `Connect-Lite` 连接包下到你电脑本地，三款客户端都通用。

## 三步就能开玩

1. **订阅并解压。** 在 Steam 订阅 [游戏本体插件 Core](https://steamcommunity.com/sharedfiles/filedetails/?id=3854968042) 和 [桌宠与连接包](https://steamcommunity.com/sharedfiles/filedetails/?id=3855069228)。下完后打开 Steam 游戏库所在盘的 `steamapps\workshop\content\1188930\3855069228`，把里面的压缩包解压到工坊目录外的一个新文件夹里（你会看到并排的 `GameBridge-Connect` 和 `GameBridge-Companion`）。
2. **先退出游戏，双击 `GameBridge-Connect\Setup.cmd`。** 建议回车备份存档。按提示输入客户端数字，存档号留空当参谋，代玩就填对应存档号。按下方「向导跑完后的最后一步」完成客户端配置。
3. **进游戏，确认连上再开聊。** 从 Steam 启动《超时空方舟》，在 Mod 管理器里只启用一份 GameBridge，载入存档。向导的 MCP 启动自检通过后，还要请 AI 调用 `bridge_health`，确认 `ok` 为 `true`。如果选了独立桌宠，进档后再双击桌面的「GameBridge 桌宠」。

> **代玩要你亲手放行。** 进到对应存档，按 **F8** 核对左上角存档名，再按 **F9** 授权。再次按 **F8** 会阻止后续动作。已在执行中的当前动作可能会先结束，请稍等结果稳定。

## 四句开场白，复制就能用

### 1. 新手参谋问诊（只读，AI 绝对不动手）

> 帮我看看现在的局面：队里谁最危险？这回合怎么打最稳，顺便用大白话告诉我原因。先只给建议，别动手操作。

### 2. 专家难度盲打挑战（代玩）

> 我开好了专家难度。请你只看当前能读到的游戏信息，自己选人、配卡、打完全局，别查攻略。每到营地用几句话说说你的构筑思路；遇到要我帮忙或者结果没确认的时候停下来告诉我，千万别重复乱点。

### 3. 领队 + 副驾驶模式（你拍板，它执行）

> 先看看当前局面，给我两个方案并说清各自的代价。等我挑好并回复「执行」后，只帮我做这一步，报一下结果再等我下指令。

### 4. 残局考题（只读，考考模型思路）

> 这回合我想保住全队。结合手牌、费用和敌人下一步行动，帮我排一下出牌顺序和目标，再给一套备选方案。看不清的信息直接说，别瞎猜，也别替我出牌。

## 向导跑完后的最后一步（按你选的软件看）

- **DSH NEXT**　双击隔壁的 `GameBridge-Companion\Configure.cmd`，只读参谋直接回车，代玩才输入完整存档名。按下方说明生成并安装插件，不要再手动加 MCP。
- **Google Antigravity**：向导已经自动把插件装好了。打开 Antigravity 的 **Customizations → MCP Servers**，把 `chronoark-gamebridge` 关掉再打开一次就生效。
- **OpenAI Codex**：首次配置可把向导给出的整行命令粘进 PowerShell 运行。已有配置时，先备份 Codex 的 `config.toml`，用新生成的 `codex-mcp-config.toml` 内容替换旧的 GameBridge 配置段，保留其他设置。完成后重启 Codex。

### DSH NEXT 如何选模式？

也可以在 `GameBridge-Companion` 文件夹打开 PowerShell，按需要运行一条命令。把 `Save3` 换成你的存档名。

- 只读参谋用 `py -3.11 configure.py --read-only`。
- 只读参谋加桌宠绑定用 `py -3.11 configure.py --read-only --pet-slot Save3`。
- 代玩用 `py -3.11 configure.py --slot Save3`，进游戏后仍需按 F8 核对存档，再按 F9 授权。

如果游戏改用备用端口，在原命令末尾追加实际端口。例如只读用 `py -3.11 configure.py --read-only --port 18766`，绑定桌宠时保留 `--pet-slot Save3`。代玩用 `py -3.11 configure.py --slot Save3 --port 18766`。只传端口会切回只读。生成后在 DSH NEXT 安装或更新 `DSH-Plugin`。

### 桌宠提问发到哪里？

点提问会申请接管。等当前动作结束后再发送，游戏不会暂停。

- **独立桌宠**把问题放进本地队列。AI 下次调用 `bridge_health` 时读取 `pendingPetMessages`，用 `bridge_pet_reply` 回复到桌宠。客户端不会被自动唤醒，点「结束接管」也不会发出续玩请求。
- **DSH 原生插件**直接把问题发给绑定的 DSH 会话。只读时点「结束接管」，不会自动续玩。代玩时点「交还并续玩」，插件会核对原会话、存档、授权和上次动作结果。通过后才会请 AI 重新观察，继续已授权的未完成目标。

## 常见问题

- **双击 `Setup.cmd` 提示缺 Python 3.11**：按黑框里提示的那一行 `winget` 命令粘进 PowerShell 回车就能自动装好 64 位 Python 3.11，装完重新双击 `Setup.cmd`。
- **AI 说连不上游戏**：确认《超时空方舟》已经打开、Mod 管理器里只启用了一份 GameBridge（别把工坊版和本地版同时勾上），并且代理软件没有拦截 `127.0.0.1`。
- **想换存档或切回参谋**　先按 F8 撤销已有授权，等当前动作结束后关闭旧会话、退出游戏。重新运行 `Setup.cmd`，再按上面对应客户端的步骤刷新配置。DSH NEXT 要按所选模式重新生成并更新插件。
- **中途卡住或想接管**：随时按 **F8** 收回控制权；如果 AI 提示某步动作结果没确认，先别让它重做，按桌宠求助卡或提示核对现场即可。

## 提醒与版本信息

- **AI 能做什么**：标准 MCP 默认提供 5 个工具，其中 4 个只读工具用于检查连接、查看局面、核对操作结果和查看提示。`bridge_pet_reply` 只给本地桌宠回复消息。指定代玩存档后共有 9 个工具，实际操作游戏仍需按 F9 授权。
- **技能说明**：已核对 Steam Build `24139319` 和 `27371340` 两版的技能提示预览和说明模板。复杂机制仍在逐项验证，遇到疑问请以游戏内显示为准。
- **安全与费用**：游戏本体与 AI 账号/额度需自备；代玩可能消耗道具、触发自动保存或解锁成就，请善用向导的一键备份。不要同时开两个写入客户端，也不要把本机端口转发到公网。
- **测试基线**为 Windows x64、《超时空方舟》v1.2.10。Core、Connect Lite 和 Companion 的配套版本及更新日志见 [GitHub 发布页](https://github.com/Anontokyo111/ChronoArk-GameBridge/releases)。
