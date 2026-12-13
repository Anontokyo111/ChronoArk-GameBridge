# GameBridge Companion · DSH NEXT 0.2.1 公开测试版

本机 WPF 桌宠。需要 Windows x64、已配置的 Connect Lite 和支持 tools、sessionController 的 DSH NEXT。无需另开模型账号。桌宠显示当前 Agent 的公开消息和本地操作提示，游戏决策由 DSH 会话完成。

1. 先运行 GameBridge-Connect 里的 Setup.cmd，自检通过后，解压 GameBridge-Companion 到与 GameBridge-Connect 同级的位置。在 DSH NEXT 中只启用一个 GameBridge 入口，避免与其他原生插件或 MCP 重复。
2. 双击 Configure.cmd，输入打算使用的槽名，例如 Save3。脚本只生成本地 DSH-Plugin 目录。目录不在一起时可运行 `py -3.11 configure.py --client "<GameBridge-Connect>" --slot Save3`，将占位符替换为实际目录。
3. 在支持本地插件安装的 DSH NEXT 中选择生成的 DSH-Plugin。生成的配置引用绝对路径，移动文件后需重新生成。卸载时先在宿主移除插件，再删除桌宠目录。
4. 在聊天中输入「调用 bridge_health 和完整 bridge_observe 读取本局，通过 bridge_express 说说当前队伍状态。保留会话供我提问。」确认有明确的游玩目标后，在游戏里核对存档，按 F8 和 F9 放行。F8 撤销。
5. 鼠标移到角色上会显示控制栏，右键可选「始终显示控制栏」。接管期间控制栏会保持可见。点提问或双击形象进入接管，待当前动作结束后发送。游戏不会暂停。桌宠只保留本窗口最近五条问答及提示，完整聊天由 DSH 保存。提问会发送给当前模型，请勿填写敏感信息。投递失败先核对聊天是否收到。交还后仅继续未完成目标。若显示只读，结束接管不会自动续玩。

接管后请在原 DSH 会话交还。只读状态下，如果仍在开场、标题或选档界面且没有加载存档，可以结束本次接管，不会自动续玩。遇到已切换存档、上次命令结果不明或由其他客户端发起的接管，桌宠会保留接管状态。请在交还后再升级插件。

## 启动或退出异常

新版从同目录的 `tools.json` 注册工具，第一次调用工具时才启动 Python，停用时立即终止工作进程。缺少清单的旧安装会在启动时查询 Python，默认最多等 10 秒。请完整解压并重新运行 Configure.cmd，避免混用不同版本的文件。

若出现 `dsh-recovery`，先在游戏中用 F8 撤销授权，保留原命令编号和日志。可进入插件管理时禁用或移除 `@local/chronoark-companion`，完全退出后再重启验证。不要删除整个 DSH 配置或游戏存档。恢复后先用 `bridge_result` 核对原回执，结果未知时不要重发动作。

## 需要帮忙时

遇到背包已满、路径受阻或技能说明暂时不可读，桌宠会提示处理方法。相同类别在 15 秒内只提醒一次。点接管，等到显示由你操作，再手动处理。完成后点「交还并继续」，Agent 会先重新观察。游戏不会因为提示而暂停。若显示结果待核实，请先在原会话查明上一条动作，避免重复购买、领奖或升级。

建议同时更新 Connect 和桌宠。只更新桌宠时，旧 Connect 不提供完整的分类提示和执行前拒绝证明，部分交还仍会被拦截。

## 可选 Live2D

默认角色小桥是程序绘制的矢量动画。安装包不包含任何第三方模型、Cubism Core 或运行库。可使用已有的本地 Live2D 运行环境。经本机测试的组合是 Python 3.11 x64、live2d-py 1.1.1 和 glfw 2.11.1。请自行核对模型和运行库的使用条件。可将 GB_CUBISM_LIB 指向含 live2d 和 glfw 的可信目录，启动 DSH 前设置。右键「载入本地模型…」选择可信的 .model3.json。模型引用的文件需位于其目录内。不同绑定的缩放、动作和表情可能不同。失败时自动回退，不影响接管。

自动匹配使用 GB_MODEL_GPT 和 GB_MODEL_DEEPSEEK 环境变量中指定的本机 .model3.json 路径，手动选择持续到本次窗口关闭。仅支持本机可信插件和素材。切换形象不切换模型供应商。显示回执只代表窗口已经处理公开指令。

### 两套已测试的本地形象

1. 先准备上述运行环境。选择 [DS 鲸鱼娘独立包](https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/download/companion-v0.2.0/DS-Whale-Girl-CC-BY-NC-SA-4.0.zip) 时请先阅读[非商业许可和署名](../../docs/screenshots/NOTICE.md)。解压完整目录，右键桌宠选择「载入本地模型…」，打开 `c_0120.model3.json`。如需自动切换，把 `GB_MODEL_DEEPSEEK` 设为此文件绝对路径。
2. 如已获准使用 [GPT 龙娘](https://github.com/ycwycw2020/GPT_Dragon_girl_transformation#素材与授权)，可从本地原项目选择 `outputs/live2d-model-v4/dragon-working.model3.json`，或把 `GB_MODEL_GPT` 设为该文件绝对路径。请保留原文件夹结构，无需启动其他桌宠程序。
3. 设置环境变量后完全退出并重启 DSH NEXT，右键选「跟随 Agent」。自动匹配取决于宿主报告的模型名。未识别或加载失败时仍可使用内置形象。切换形象不会更改会话使用的 AI 服务。

### Gemini 双子星

[双子星离线演示](https://github.com/Anontokyo111/ChronoArk-GameBridge/releases/tag/companion-v0.2.0)可以独立体验。0.2.1 公开插件还不能加载该分层立绘。请勿把预览网页当成 `.model3.json` 文件导入。
