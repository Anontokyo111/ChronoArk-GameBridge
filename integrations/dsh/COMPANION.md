# GameBridge Companion · DSH NEXT 桌面伴侣

这是 GameBridge 的桌面伴侣组件，请与当前正式发布包中的 Connect Lite 配套使用。需要 Windows x64 和支持工具调用与会话控制的 DSH NEXT，无需另开模型账号。小桥会显示 AI 的公开消息和操作提示，游戏决策由 DSH 会话完成。

## 生成并安装 DSH 插件

先把 `GameBridge-Connect` 和 `GameBridge-Companion` 解压到同级目录。退出游戏，双击连接包里的 `Setup.cmd`，选择 DSH NEXT。自检通过后，在伴侣目录双击 `Configure.cmd`，或在该目录打开 PowerShell 运行对应命令。两步选择同一模式，以下用 `Save3` 举例。

| 模式 | 双击后怎么填 | PowerShell 命令 |
| --- | --- | --- |
| 只读参谋 | 直接回车 | `py -3.11 configure.py --read-only` |
| 只读参谋，桌宠绑定指定存档 | 用右侧命令 | `py -3.11 configure.py --read-only --pet-slot Save3` |
| 代玩 | 输入完整存档名 `Save3` | `py -3.11 configure.py --slot Save3` |

如果目录不在一起，在所选命令后加 `--client "连接包完整路径"`，换成实际的 `GameBridge-Connect` 路径。备用端口也要保留模式参数。只读用 `py -3.11 configure.py --read-only --port 18766`，绑定桌宠再加 `--pet-slot Save3`。代玩用 `py -3.11 configure.py --slot Save3 --port 18766`。请换成游戏的实际端口，只传端口会切回只读并清除存档绑定。

在 DSH NEXT 里安装生成的 `DSH-Plugin`，只保留一个 GameBridge 入口，不要再添加 MCP。移动文件或切换模式后需重新生成并更新插件。卸载时先在宿主移除插件，再删除桌宠目录。

进游戏后在 DSH 聊天中输入「调用 `bridge_health` 和完整 `bridge_observe` 读取本局，通过 `bridge_express` 说说当前队伍状态。保留会话供我提问。」代玩还要在游戏里按 F8 核对存档，再按 F9 授权。再次按 F8 可撤销授权，已开始的动作可能会完成。

## DSH 原生插件如何投递消息

鼠标移到角色上会显示控制栏。点「提问」或双击形象申请接管，等当前动作结束后再发送。插件把问题直接投递到绑定的 DSH 会话，模型可用 `bridge_express` 在桌宠上简短回答，完整答复见聊天。请勿填写敏感信息。投递失败时先核对聊天是否收到。

接管不会暂停游戏。关闭提问窗口仍保留接管，请从原会话的桌宠交还后再升级插件。

- **只读参谋**点「结束接管」，不会自动续玩。只读状态下，尚未载入存档的开场、标题或选档界面也可以结束接管。
- **已授权代玩**点「交还并续玩」。插件核对原会话、存档、授权和上次动作结果，通过后才向原会话发送续玩请求。AI 应先重新观察，只继续已授权的未完成目标。若存档不符、结果不明或接管由其他客户端发起，请先核对现场和原回执。

## 启动或退出异常

新版从同目录的 `tools.json` 注册工具，第一次调用工具时才启动 Python，停用时立即终止工作进程。缺少清单的旧安装会在启动时查询 Python，默认最多等 10 秒。请完整解压并重新运行 Configure.cmd，避免混用不同版本的文件。

若出现 `dsh-recovery`，先在游戏中用 F8 撤销授权，保留原命令编号和日志。可进入插件管理时禁用或移除 `@local/chronoark-companion`，完全退出后再重启验证。保留 DSH 配置和游戏存档。恢复后先用 `bridge_result` 核对原回执，结果未知时不要重发动作。

## 独立桌宠

在源码根目录或 Connect 的 app 目录运行以下命令。伴侣包与 Connect 并排解压时也可在伴侣包目录运行。

```powershell
py -3.11 -B -X utf8 tools/companion_pet.py --host codex --model gpt --slot Save3 --port 18765
```

宿主可选 codex、antigravity、mcp、dsh。这里的 `--slot` 只绑定独立桌宠所在的存档，不会配置客户端代玩。

可以直接在独立桌宠聊天框提问。接管后等当前动作结束再发送，问题会进入本局、本档的本地队列。AI 下次调用 `bridge_health` 时读取 `pendingPetMessages`，用 `bridge_pet_reply` 回复，`reply_to` 填对应的消息 ID。发送不会自动唤醒空闲的客户端，久未收到回复时可在客户端请 AI 检查消息。点「结束接管」不会发送续玩请求。想继续代玩时，请在客户端让 AI 重新观察并核对授权。

右键可手动切换形象。`--asset-dir` 指向可信本地目录，可放 rig.json、native/live2d 及 gpt、deepseek 子目录（各一个 *.model3.json 及其资源）。不附带模型。

`--cues` 可指定只追加的 UTF-8 JSONL 文件。启动后追加以下格式的行，用当前 sessionId 和原始命令号替换示例值。

```json
{"source":"AVATAR","session":"本局ID","speech":"请检查背包","motion":"tilt"}
{"source":"NOTE","session":"本局ID","commandId":"cmd-1","note":"请检查技能书是否已消耗。"}
```

结果未知时先核实实际效果。保持暂停只收起卡片，写锁保留，游戏时间仍会推进。可点「查看受阻步骤」重新打开。三种人工决定都要求同局同档、动作结束、原回执匹配。确认后需重新观察，原命令号不可再用。接管和交还不会解除未知锁。

## 需要帮忙时

遇到背包已满、路径受阻或技能说明暂时不可读，桌宠会提示处理方法。相同类别在 15 秒内只提醒一次。点接管，等到显示由你操作，再手动处理。完成后按上面的模式结束接管或交还。游戏不会因为提示而暂停。若显示结果待核实，请先在原会话查明上一条动作，避免重复购买、领奖或升级。

建议同时更新 Connect 和桌宠。只更新桌宠时，旧 Connect 不提供完整的分类提示和执行前拒绝证明，部分交还仍会被拦截。

## 可选 Live2D

默认角色小桥是程序绘制的矢量动画。安装包不包含任何第三方模型、Cubism Core 或运行库。可使用已有的本地 Live2D 运行环境。经本机测试的组合是 Python 3.11 x64、live2d-py 1.1.1 和 glfw 2.11.1。请自行核对模型和运行库的使用条件。可将 GB_CUBISM_LIB 指向含 live2d 和 glfw 的可信目录，启动 DSH 前设置。右键「载入本地模型…」选择可信的 .model3.json。模型引用的文件需位于其目录内。不同绑定的缩放、动作和表情可能不同。失败时自动回退，不影响接管。

自动匹配使用 GB_MODEL_GPT 和 GB_MODEL_DEEPSEEK 环境变量中指定的本机 .model3.json 路径，手动选择持续到本次窗口关闭。仅支持本机可信插件和素材。切换形象不切换模型供应商。显示回执只代表窗口已经处理公开指令。
