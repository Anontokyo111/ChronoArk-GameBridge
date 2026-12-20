# DSH NEXT 原生工具插件

适用于本机 DSH NEXT 2.0.22-next。Cordis 直接通过 ctx.tools.register 向当前 DSH Agent 注册 bridge_* 工具。桌面会话沿用自己的模型与账号。插件通过私有标准输入输出调用长驻 Python 工作进程，复用 bridge_mcp.py 内的工具定义、参数检查、命令保护与对账。运行时仍需安装 requirements-mcp.txt，无需配置 MCP 客户端或另开网络服务。

## 本机桌面接入

请保持 `tools.json`、`index.mjs` 和 `worker.py` 版本一致。启动时直接注册静态清单，首次工具调用才启动 Python，停用时强制结束 worker。仅缺少清单时回退到动态查询，配置项 `startupTimeoutMs` 默认 10000 毫秒。超时或解析失败会记录警告并跳过注册。修改工具后运行 `py -3.11 -B -X utf8 integrations/dsh/check.py` 核对各模式的完整定义。

若遇到 `host-boot` 或 `stop` 超时，先撤销游戏授权并保留日志和命令编号。在插件管理中移除下述本地包，直连安装按本文的补丁卸载方法处理，重启验证。桌宠包另见[排查说明](COMPANION.md#启动或退出异常)。断线后先查原回执，禁止自动重发。

在仓库根目录用已有依赖的 Python 3.11 创建一个本机插件文件夹。桌宠可选，路径指向可信的 companion.py 所在目录。

```powershell
py -3.11 tools/dsh_next.py --bundle dist/dsh/GameBridge-Desktop --companion ../ChronoArkGameBridge/presentation/desktop
py -3.11 tools/dsh_next.py --bundle dist/dsh/GameBridge-Save3 --companion ../ChronoArkGameBridge/presentation/desktop --play-slot Save3
```

在 DSH NEXT 桌面端通过本地插件管理选择其中一个目录。两者共用包名 @local/chronoark-gamebridge，切换前先移除旧包。若桌面端提供 plugin_manager，可使用 install_bundle 和目录绝对路径，卸载使用 remove_bundle 和包名。当前版本的 desktop profile 由 Electron 管理，CLI 不能直接改写。R59 在运行中的桌面 profile 通过本地 Cordis 补丁加载插件，未验证图形化安装器。

- 默认只读包提供 bridge_health、bridge_observe、bridge_result、bridge_inspect、bridge_pet_reply 和 bridge_release。bridge_pet_reply 只向独立桌宠的本地聊天队列回复消息，不能操作游戏。带原生桌宠时还有 bridge_express。
- 指定 --play-slot Save3 时额外提供 bridge_choices、bridge_act、bridge_act_batch、bridge_reconcile。仅在已备份并核实存档时启用。安装后同一宿主的其他会话也可能发现工具。会话锁不等同于服务端配对。勿同时运行多个写入客户端。
- 本机包引用生成时的绝对路径，移动仓库或更换 Python 后请重新生成。桌宠素材与运行库仍由独立工作区维护。原生模式默认使用 18765。若游戏改用备用端口，在 `configure.py` 或 `tools/dsh_next.py` 后追加实际端口参数，例如 `--port 18766`，再生成本机包。
- 停止使用前先核对最后一条命令的结果。若进程重启，原命令未知时不可重发。命令协议见 [接入说明](../../docs/MCP.md)。

## 建议在 DSH 当前对话输入

> 仅用 bridge_ 工具，先 bridge_health，再观察当前场景。玩家接管时只读。请通过桌宠告诉我谁最需要治疗，表情动作由你决定，不操作游戏。最后调用 bridge_release。

第一次成功观察后该 DSH 会话占用操作权。bridge_release 释放插件内的会话锁，不会解除玩家接管。切换对话前请显式释放。如果原聊天已不可用，先停止操作、复核所有未决回执后再重新加载插件。桌面交互模式下，新游戏启动后先调用 bridge_health。若上局仍待对账，先复核原回执。桌宠按当前会话报告的模型选择形象，手动选择优先。bridge_express 只发送公开台词、表情和动作，windowHandled 表示窗口已通过 UI 线程处理对应指令，不能证明用户看到了全部动画。

## 独立验证

```powershell
py -3.11 integrations/dsh/check.py
py -3.11 -X utf8 tools/dsh_next.py --native --companion ../ChronoArkGameBridge/presentation/desktop "用 bridge_health 和 bridge_observe 查看队伍，用桌宠回答谁最需要治疗，然后 bridge_release"
```

第二条通过 DSH 自带 CLI 和登录账号运行，可能使用模型额度。默认不启用游戏写入。--native 省略时仍可走原 MCP 适配。

2026-12-12 R58 在独立 headless 配置中通过 deepseek-flash 完成 title_start_game、keep_playing_continue，进入红色荒野并释放会话。首轮两次表达只确认发送。第一次答疑发现回执文件未写入，改在桌宠的缓存目录创建临时回执后重新验证。只读会话根据队伍数据选中了 13/27 的莉安，发送 worried 和 tilt，收到 windowHandled=true。还原 49 份存档并核实 SHA-256。原生包的配置组合与工具注册另行离线验证。R58 未修改桌面配置。

## 桌宠提问与交还

使用同时指定 --play-slot Save3 和 --companion 的桌面包。在同一段 DSH 对话里给出任务，例如「用 bridge_health 和 bridge_observe 接手 Save3，探索到下一场战斗开始就停下。保留会话供我提问。」首个成功观察的会话接收桌宠消息。桌宠台词限 32 字，完整答复见聊天。

- 点「提问」会申请接管。等待游戏确认且上一动作结束后发送问题。也可单独点「我要接管」。接管期间游戏时间仍会流逝，已经提交的动作可能完成。关掉输入框仍保持接管。
- 只读时点「结束接管」，不会自动续玩。代玩时点「交还并续玩」，插件检查游戏会话、存档、授权和上一条动作回执。通过后向原会话发送一次 followup。Agent 应重新观察，只继续已授权且未完成的目标。已完成的任务需要新的指示。若桌宠报告投递失败，请回到原聊天核对状态。
- 未确认结果时保留接管，查询 bridge_result，必要时对账。不要重新发送原动作。交还并结束任务后才调用 bridge_release。卸载直连配置时仅移除 desktop/cordis.patch.yml 中 BEGIN gamebridge-native 至 END gamebridge-native 的块。

### 2026-12-12 R59

在 DSH NEXT 2.0.22-next 独立桌面聊天、GameBridge 1.4.0、Steam build 24139319、隔离 Save3 红色荒野入口实测。通过 WPF 自动化触发真实按钮。首次提问确认莉安 13/27，第二次在回合内插话确认约翰 27/27、乔伊 21/21。两段答疑均无游戏写入，窗口回执均为真。两次交还各自触发重新观察和打开、切换、关闭角色页，六个动作全部成功，最终回到地图。一次额外播报超长被拒。测试后恢复并校验 49 份存档，移除验收插件。

最终版将回执核验移到解除接管之前，补充新游戏重连和台词长度约束。变更后已重新加载并通过离线回归，未重跑完整实机流程。尚未实测真人改变局面、战斗中接管、跨局重连和切换模型。直连配置依赖本机工作树及桌宠目录。
