# 实机缺陷登记

生命周期为 Discovered → Scene Preserved → Root-Caused → Fixed → Offline Regression → Same-Checkpoint Live Re-Verified → Independent Cold-Start Covered。

每次推进记录版本、检查点、观测、回执和反例。离线通过不能代替同场景复验。独立冷启动须从另一局重新触达。

| ID | 反例 | 当前进度 | 待验证 |
|---|---|---|---|
| LB-001 | Stage 1-1 地图使用角色技能书返回 504 | 独立新局实机通过，原档检查点未恢复 | 原副本只还原到方舟，仍需事故当时的局内临时进度。 |
| LB-002 | 开局未发布 Normal / Expert | Same-Checkpoint Live Re-Verified | 未独立触发禁用控件和 Hope 开启状态。 |
| LB-003 | 玩家核实后未知写锁仍阻塞 | Same-Checkpoint Live Re-Verified | 194 原始 504 锁的同会话核实、拒绝旧 revision 与 ID、后续动作均已验。部分交付另见 LB-006。 |
| LB-004 | DesktopPet 固定使用 DSH，宿主未声明能力 | 本局前台点击、人工处置及直接双向聊天实机通过 | 其他宿主的对话回流仍须分别验证。 |
| LB-005 | DSH Desktop 2.0.18 的 `host-boot` 在 120 秒后超时，`stop` 在 3 秒内未确认，进入 `dsh-recovery` | 真实 DSH CLI 隔离 profile 与自动化矩阵通过 | Desktop 2.0.18 原版启动、退出确认及前台会话待验。 |
| LB-006 | 图书馆连续奖励部分交付的 UNKNOWN 经另一 MCP 进程变成 VERIFIED | Fixed / Offline Regression + 真实回执隔离重建 | 新局同类部分交付仍需原生复验。 |
| LB-007 | 无限技能书遇旧布局报 PAD_INPUT_OWNER | Fixed / Offline Regression + 同局重启后实机通过 | 重启后布局已清，仍需 selector 条件下的无限书。 |
| LB-008 | Stage1_2 走向事件途中碰撞却等待事件弹窗，504 | Fixed / Offline Regression，已部署 | 重启位置改变，改道通过。仍需另一次事件前稳定碰撞。 |
| LB-009 | 独立桌宠在观测流结束后阻塞退出 | Fixed / Offline Regression / 同条件 WPF 复验 | 尚未让真实玩家点击人工处置。 |
| LB-010 | 许愿泉水选遗物后，事件遮蔽奖励观测，返回 UNKNOWN | Fixed / Offline Regression，已部署 | 旧 DLL 通过桌面领取恢复。新 DLL 待同类泉水奖励复验。 |
| LB-011 | MCP 同名装备槽、未鉴定物品与同价商品不可区分 | Same-Checkpoint Live Re-Verified | 重启 MCP，原商店卷轴及装备选择已核对。 |
| LB-012 | 雷鸣刀异步装备已换槽，回调完成不可见，锁住装备写入 | Fixed / Offline Regression，仅单个雷鸣刀监听器 | ec27f22 实机换下时命中 LB-014，run2208 恢复时已穿戴，尚未装回空槽。多监听器和其他未知协程保持保护。 |
| LB-013 | 黄金烤箱扣料后仅发布退出事件，漏掉独立奖励 | Fixed / Offline Regression | 旧 DLL 退出事件后领取成功。待新 DLL 直接观测、领取及移动复验。 |
| LB-014 | 用普通装备替换雷鸣刀时，漏绑换下物的唯一监听器，换槽后 UNKNOWN | Fixed / Offline Regression | a74067a 恢复时仍穿雷鸣刀，无替换件，见 run2208。 |
| LB-015 | 炸弹小丑双炸弹换牌已生效但末帧仍在稳定，504 | Fixed / Offline Regression | 待含 a65cfe79 的 DLL 同类换牌复验，见 run2208。 |
| LB-016 | 未领完奖励时关闭只打开确认框，原回执误报 UNKNOWN 且底层仍可选 | Fixed / Offline Regression | 待 7f53a194 同类奖励实机验证打开、返回和明确放弃。 |
| LB-017 | 露西卧室提前选人，组队后滞留方舟 | 独立盲测实机通过 | 2660f9b 专家新局从卧室自主出征至 Stage1_1。 |
| LB-018 | 动作执行中桌宠误报 UNKNOWN | 本局观战未再反馈红框误闪 | 孤立预约及各类长动画仍需专项复验。 |
| LB-019 | 加速与加速+ 缺少手牌目标和出牌选择 | Fixed / Offline Regression | 2660f9b 实机复现，修复克隆牌识别后待复验。 |
| LB-020 | 已到首领出口，移动等待约 19.2 秒后 UNKNOWN | Fixed / Offline Regression | 待复验 Stage1_2、Stage2_2 出口及同格起步。 |

## LB-001 证据边界

本地保全目录为 `dist/live-incidents/2026-12-13-skillbook-504/` 和 `dist/noon/round34/acceptance/030-use_inventory_item-*`。两次均为 Stage1_1、difficulty 0、SkillBookCharacter。索引 3 和 4 分别耗时 4197 和 4182 ms，各自前后哈希相同，阶段为 INVENTORY_USE_UNVERIFIED，证据为 NONE_UNVERIFIED。

本机程序集的 ItemObject.PadUse2 在 IL_010c 调用 GamepadManager.TypeExist。它按 LayoutType 比较所有非空布局，不检查窗口是否仍活动。匹配时 IL_0113–012d 在调用可空 ItemSelectDel 后返回，未抵达 IL_0394 的 Item.Use。离线测试向真实 TypeExist 提供旧 RewardInven 布局。历史快照缺少布局、委托和入口追踪，无法断言当帧命中了哪个布局或是否进入 Use。

角色技能书走鼠标和手柄共有的地图使用分支。活动选物窗口仍阻止执行，原生 Use 成功后才由原生管理器结算。排队或数量变化单独都不能证明绑定的选择窗口已就绪。

## LB-002 与 LB-003

旧路由只有切换实现，发布器没有难度目标。新目标由可用控件和 SelectNum 决定，通过真实发布器、协议指纹和 MCP 连续观察测试。

旧日志只有未决和已用 ID，无法表示人工接受。VERIFIED 需要原生证据，UNKNOWN 维持写锁，HUMAN_RESOLVED 另存处置记录，保留原始回执与已用 ID。人工入口只读取本机服务，必须在受信任终端由玩家确认。普通交还控制权不改变未知状态。

## LB-005

公开仓库 `ebf355e` 与 Companion `0.2.3` 已热修发布。当前开发分支移植了静态工具注册、worker 懒启动、旧安装启动超时降级和停机强制清理，并保留 Wave 2 的宿主、模型和形象解耦及人工恢复流程。

离线回归覆盖静态注册与并发首调、旧安装的超时和异常降级、宿主断线及进程退出，以及 Windows 桌宠子进程回收。待用 DSH Desktop 2.0.18 复验冷启、首次调用和停机，分别核对工具注册、停机确认及进程退出。


## 2026-12-13 Save3 长程复验

基线 5f7880d，游戏 24139319，服务 127.0.0.1:18765。以下相对证据均在本地忽略目录 `dist/live-incidents/run1934/`。序号指 `NNN.rpc`，包含真实 stdio 请求、回执及可用的 nextObservation。单条命令另保存 `lr*.raw`，批次见 receipts，额外原始世界观测为 `*.world`。未提交私有日志、存档和宿主运行时。

- LB-001。切档前 Save3.sav 与事故副本 SHA-256 均为 `6B7C66E2F62D0CAA4B2D79E08794833CE8C3E6B7BC54F15EC038DF978A268E5D`。用户确认游戏切档清除共享临时进度后，001 为方舟 StoryMode、gameStarted=false。原事故快照为 FreeMode、Stage1_1。未重放历史命令。独立普通局图书馆 087–091，原始世界 1797163385163042300、1797163398412454300、1797163406595093300。索引 5 的 SkillBookCharacter 从 1 到 0，无限书保留。089 记录 selector、ITEM_USE_ENTERED、SKILL_SELECTION_QUEUED、INVENTORY_SKILL_CHOOSER_OPENED，modal_3。090 BOOK_SKILL_LEARNED，阿扎尔第二张生成幻影剑。091 从 (11,3) 到 (11,4)。新 DLL 在 Stage1_2 商店 176–185 另购 300 金技能书，学习扎心后开箱。
- LB-002。003–005 和 expert.json、normal.json。普通 0 → 专家 2 → 普通 0，两个目标分别通过 bridge_client 补测已满足，前后状态哈希相同，Hope 始终 false。MCP 只发布另一档。
- LB-003 / LB-006。082–083、unknown.log、card.log、peer.jsonl。图书馆先给无限书，接着出现角色书。RewardActions.cs 对新面板保守返回 REWARD_CLAIM_PARTIAL。首次进程 B 对账将 FACTORED_PARTIAL_EFFECT 判为本地 SAFE_STOP，却清掉共享预约并报告 VERIFIED，进程 A 重新变为 AUTONOMOUS。3271326 在 RecoveryWorkflow 对共享预约保留 UNKNOWN，未放宽原生奖励判据。reconstruct.py 只用原始参数及匹配的请求指纹在独立 LOCALAPPDATA 重建预约，未发 POST。peer2.jsonl、humancheck.jsonl 对真实历史复验，玩家输入原 ID 后交互 CLI 写入 HUMAN_RESOLVED，旧 revision、原 ID 被拒。实际日志中原预约已被旧代码清除，处置记录仅在隔离库。用户确认后 087 单领新角色书。
- LB-004。pet.log 记录三种 standalone 声明和真实 take/handback，每次复查 humanControl，独立入口 ask/resume 均 false，仅集成 dsh 声明为 true。card.log、eventcard.log 含真实失败步骤和 canResolve。WPF 测试独立于实机，不据此宣称玩家已看见。
- LB-007。092、infinity.log 记录实机执行前拒绝。ItemObject-PadUse2.il 的 IL_010c 与 ItemObject-Use.il 的 IL_04ef–050d、六份 SkillBook*-Use.il 说明旧布局可能截走输入，六种消耗书均通过 DelayInput 排队。3271326 复用同一白名单，保留活动窗口、槽位、回调及消耗校验。击败呼吸的铠甲后进入营地，招募特丽莎，正常关闭游戏重新部署，140 恢复同局。144–146 无限书学习幻影一闪，147–152 黄金书学习幻象，均为 inventory。170 临时脚本索引 -1 误开蓄势待发，172 原生取消确认退书，已改用 ID 匹配。175 进入 Stage1_2。
- LB-008。193–194、event.log、eventcard.log、1797164132459778800.world。由 (4,12) 前往 (7,11)，绕行三次碰撞停于 (3,9)。PathWalking 只在 ARRIVED 后分派，WorldFrameExecution 却交给未触发的事件探针。af4abae 仅在原地图稳定、无战斗或过场、未分派且目标明确的短停路径给出 409、LOCOMOTION_STOPPED_SHORT 与 target_interaction_not_invoked。未证实的结果仍保留 UNKNOWN。

### LB-005 九项矩阵

真实宿主使用本机 DSH NEXT 自带 @deepseek-ai/dsh 0.2.2-rc.1 CLI，隔离 USERPROFILE、DSH_HOME 和 gbtest profile，加载 system-prompt、dsh-tools、本仓库插件和探针。未加载个人 profile，未调用模型。普通工具为同宿主注册的 echo。测试文件为 integrations/dsh/check.py，原始输出见 red.log、dsh2.log、boots.txt。

| 场景 | 证据与边界 |
|---|---|
| 完整冷启动 | run1.log、run2.log 均通过真实 CLI 读取实机 health。仅最小 profile 全流程。 |
| 正常退出 | appExit(0)、PROBE DISPOSE、进程退出码 0。未测 Desktop stop 三秒确认。 |
| 重复启停 | 两个独立 CLI 进程总时长分别约 11.02、10.97 秒，含首调与退出。 |
| 热重载 | Node 模拟宿主每次两代模块，close 两次，旧工具失效，等待子进程退出。 |
| Python 不存在 | noPython.log 和 test_missing_python_session_survives。 |
| worker 永不响应 | test_legacy_boot_timeout、test_lazy_hung_worker。修复前首次调用外部超时，修复后请求超时关闭通道、拒绝所有未决请求，不重发。 |
| 游戏未启动 | test_cold_restart_hot_reload_and_offline_game 独占未监听端口，真实 worker。offline.log 另以真实 CLI 对未监听端口确认连接失败后普通工具可用。 |
| 桌宠异常退出 | test_pet_crash_replaced_on_health 两次真实子进程退出 17，下次 health 重建。模拟桌宠程序和游戏响应。 |
| 故障隔离 | noPython.log 真实宿主失败后普通工具仍返回 probe 并正常退出，legacycheck.log 另以真实 CLI 加载缺清单的旧插件，worker.started 确认卡死进程已启动，超时后无 Bridge 工具，普通工具仍成功，退出码 0。第二会话由模拟测试覆盖。 |


### 000–194 阶段小计与历史门禁

- 000–194 共 195 次主线 MCP 调用（129 act、5 batch、37 observe、14 inspect、10 health）。批次 1+2+3+4+3 共 13 步，均 COMPLETED。六次写请求在 MCP 入口因旧状态或 revision 拒绝，四次 inspect 参数错误。015 为首次入口拒绝，之前完成 10 条 MCP 命令和两次直接难度验证。非预期 UNKNOWN 前已完成 64 条游戏命令。
- 加上两次直接难度写，138 条游戏命令中 125 SUCCEEDED、10 SUCCEEDED_AWAITING_MODAL_CHOICE、1 REJECTED、2 OUTCOME_UNKNOWN（083、194），主线工具调用均值 197/138 = 1.428。统计见 stats.json。辅助 GET、原始回执抓取、诊断进程、人工接管、桌面输入及宿主探针不计作游玩工具调用。
- 3271326 和 af4abae。run_csharp_tests.ps1 513/513，tools/check_mcp.py 21/21，integrations/dsh/check.py 20/20，py -3.11 -m unittest discover 260/260。详见 csharp3.log、mcp.log、dsh2.log、unit2.log。首次通用 Python 回归继承运行中授权目录，报 17 errors、2 failures，切到隔离 LOCALAPPDATA 后通过。首次桌宠崩溃测试缺 list_tools，补齐测试替身后通过。未将失败尝试从记录删除。
- 194 后原始锁在真实会话 c375a6a4371049519ecd0c14f6b69830，命令 lr1797164120217161600。eventpeer.jsonl、eventhuman.jsonl 显示跨进程 RECONCILIATION_REQUIRED、cleared=false、空 choices。当时保留原会话，使用 3271326 对应的 Save3 专用 Dev-QA DLL，SHA-256 5530928813ADA478AB80227A40DAE7DB21CE75EE70AB19DF025784351684A1E4。后续处置和最终部署见下。
- 正式 build.ps1 与 tools/package_v14.py 在 af4abae2 上通过。见 formal.log、package.log、gate.log。正式归档 GameBridge-1.4.0-af4abae2.zip 的两个 DLL 均未发现 DEV_QA_AUTO_GRANT、QaBinding 或 immediateConfirm: true，未上传。

### 桌宠退出补验

在 194 的真实待核实现场分别启动 codex、antigravity、dsh 的 tools/companion_pet.py 入口。ui.log、三个 *-uia.txt 显示独立 WPF 窗口及含步骤、命令号、禁止重试和三种人工选择的帮助卡，独立入口显示“对话”。未点击人工处置，未验证玩家实际看见或对话消息送达。

LB-009 通过测试驱动结束观测迭代，三个进程均未正常关闭，逐一回收本次测试子进程。DesktopPet.Listen 收到 stdin EOF 才安排关闭，Python Popen 上下文先关 stdout，与按钮读取线程争用管道锁。修复为先关闭 stdin。test_wave2.py 增加子进程超时反例，最终隔离回归 unit3.log 为 261/261。ui3.log 同条件三次传入真实 STEP，退出码 0，无残留 BridgePet。

### 195–568 复验与续局

以下序号仍相对 `dist/live-incidents/run1934/`。195 以后继续同一局 Save3，难度 0，Hope 关闭。用户逐条提供 083、194 的 ID。其后用户给予两小时代办授权，273、544 由代理在期限内核对现场并操作交互 CLI。后两条记录中的 human 为工具固有字段，不能据此声称玩家亲自输入或确认了回调完成。未重放四条原命令。

- **LB-003 / LB-008**。eventhuman.jsonl 中进程 B 不能清锁，原始命令与指纹匹配，actionInFlight=false。玩家确认后，tools/resolve_unknown.py 在原会话写入 HUMAN_ACCEPTED_CURRENT_STATE，epoch 1，哈希 ad17ef651dc61918。旧 revision、旧 ID 都在发送前被拒。196–202 恢复 AUTONOMOUS，198 另走 (4,8) 收到 PATH_BLOCKED_BY_COLLISION，201–202 打开及关闭角色页成功。随后部署 15bde1f 并重启，208 续局回到 (3,5)，改走 (7,6) 黄金雕像，随后正常移动和战斗。此处未复现旧事件碰撞。
- **LB-010**。272–273、lr1797165985275104700.raw、1797165992626756200.world、relic.log、relicpeer.jsonl、relic-resolution.json。许愿泉水失去加速，选治愈沙漏后 ITEM_CHOICE_REWARD_UNVERIFIED。fountain.il、RandomItemBtn.il、reward.il 证明空委托选物会调用 InventoryManager.Reward 并销毁选择窗。实机可见独立奖励，旧 EventCoveredByResult 却优先返回无按钮的事件。CLI 核实后，在用户限定后台截图之前，通过桌面单击一次全部获取，1797166202911412100.world 确认唯一沙漏，278 退出，284 重启后保留，随后在营地安装。8170db9 让非空泉水奖励优先，保留选择物引用、奖励窗及原会话校验。待另一次泉水四选一直接返回 ITEM_CHOICE_REWARD_OPENED。
- **LB-011**。305 的刺客戒指空槽和替换同名，306 通过原始快照核对空槽。367 用项链复活特丽莎。369–371 重新观察带索引的天空守望者，装备后特丽莎槽 0 破灭之石、槽 1 天空守望者。455–457 在同一商店复验两个同价未鉴定卷轴分别为 optionIndex 4、8。7c54ba8、12f52d0 仅在同一命令标签冲突时追加公开整数位置，不显示隐藏道具键。
- **后续战斗**。Stage1_2 魔女战 313–365，375–376 开门离开。Stage2_1 勇气试炼 452 原生 DEFEAT_NO_GAME_OVER，453–455 回到事件、退出并进入商店。没有计作胜利或桥接故障。461–464 角色技能书、学习、使用面包、前往自动售货机。游行坦克战 499–530，518 选技成功但刷新返回 OBSERVATION_UNAVAILABLE。bridge_mcp.refresh 捕获读异常后保留成功回执，519 重读确认新手牌。没有底层异常类型证据，未归因为特定超时。529 两步后切奖励，530 领取。532–535 无限技能书 15 选一、学习影袭、移动进入 Stage2_Camp。538–543 招募莉安、确认解锁、学习眩晕重击及保护友军。
- **LB-012**。543–545、lr1797167876501560300.raw、1797167879872782700.world、1797167930380586900.world、equippeer.jsonl、equip.log、equip-resolution.json。莉安槽 0 唯一雷鸣刀，背包已移出，装备写保护生效。equip.il IL_00a9–00ae 原生丢弃协程句柄，换装后重算还会把新装物计两次。ilya.il 先等待 FixedUpdate 再改属性。af5311b 仅在已知单个雷鸣刀监听器时绑定本次调用、脚本、角色、物品和迭代器，核实首次让出和状态 1 的正常结束。未绑定、其他监听器、异常状态继续保护。hook/Probe.cs 与 hook/probe.log 用游戏程序集和 Harmony 离线验证让出、Pending、恢复、Completed、多监听器降级，未验证实机人物属性变化。首次探针引用了重复的离线候选 DLL，限定到游戏依赖后通过。待新进程在无其他监听器的空槽装入雷鸣刀，核对 EQUIP_ASYNC_CONFIRMED、属性、单件守恒、锁与后续换装。
- **LB-013**。555–565、lr1797168398822860400.raw、1797168416603087600.world、oven.il、ovenclose.il。561 消耗三面包只因事件变化便报告 EVENT_OPTION_APPLIED。快照仍仅提供退出，事件展示品不可取。原生 UseButton2 调用 Reward，564 通过公开 event_close 退出后才出现独立黄金面包，565 领取，1797168534123256100.world 确认入包。指定游戏窗口的后台截图未取得有效游戏画面，未留作证据，未操作前台。f7a4fc3 将烤箱奖励提到事件前，并绑定同一来源、背包、奖励窗和数量。待验证普通烤制不扣料、奖励两面包，以及四面包变一面包、奖励一黄金面包，两者均应直接发布 reward 并能领取后移动。

### 本轮最终分母和发布检查

- 000–568 共 569 次主线 MCP 调用，384 act、25 act_batch、90 observe、40 inspect、30 health。10 个 act 在入口因状态或 revision 过期被拒，6 个 inspect 参数或场景不符。25 批合计 63 个命令回执，21 批 COMPLETED，234、529 在战斗转奖励时 SCENE_CHANGED，465、468 在打字及选项刷新时 STALE_STATE，分别执行 0、1 步。无重发。首次入口拒绝前 12 条游戏命令，首次非预期 UNKNOWN 前 64 条成功。
- 计入两次直接难度验证，共 384 − 10 + 63 + 2 = **439 条游戏命令**，401 SUCCEEDED、32 SUCCEEDED_AWAITING_MODAL_CHOICE、2 REJECTED、4 OUTCOME_UNKNOWN。首次命中 083 部分交付、194 事件碰撞、273 泉水、544 装备均计入，含设计上保守阻断的装备回执。平均每条命令 (569 + 2) / 439 = **1.301 次调用**。主线外的 GET、人工处置、诊断和宿主测试仍按阶段小计的口径排除。详见 stats.json、end.log。单条动作原始 GET 保存在 .raw，批次逐步回执在 .rpc。
- 553 进入 Stage2_2。567 从 (2,13) 成功移动，568 与 1797168662352998300.world 确认会话 0179a98916a6429a8a3cb7c37eeb3e25、位置 (3,10)、四人 HP 25/24/25/32、无在途写入、全局 AUTONOMOUS。服务端独立 equipWriteBlocked=true 仍有效。crimsonOpen 与 goRedWild 为 false，未取得红色荒野通行物，未覆盖终局。未执行存档回滚。
- run_csharp_tests.ps1 **516/516**，隔离 LOCALAPPDATA 下 py -3.11 -m unittest discover **263/263**、tools/check_mcp.py **21/21**、integrations/dsh/check.py **20/20**。分别见 csharp6.log、unit5.log、mcp5.log、dsh5.log。Python、DSH 在最后两次仅 C# 变更前完成，C# 后续另跑全套。
- 未重启受限桌面。最后实际部署为 **8170db9 Save3 专用 Dev-QA**，见 deploy3.log、deployed3.log。游戏目录 `E:\SteamLibrary\steamapps\common\Chrono Ark\Mod\LocalResearch_ChronoArkGameBridge\Assemblies\ChronoArkGameBridge.dll` SHA-256 `28905988C8529EA78B47FAC2C8D6899B42F4F5000D6F72D479758732188EB7F8`。不含 LB-012、LB-013，待允许重启后部署到 Save3 验证。
- 正式 build.ps1 和 tools/package_v14.py 通过，formal5.log、package5.log、gate5.log 对应代码 f7a4fc3d。正式 DLL SHA-256 `281ffde206332c1b574bdb9a1ab22b97400053bc02d2b11e5b920246cddc90b0`，GameBridge-1.4.0-f7a4fc3d.zip SHA-256 `08044fb6c7f8e5ed6d1abbb2546d7c9c4a6f61fa133701d207329c5fd4a37505`。两份 DLL 均通过 check_shipping，DEV_QA_AUTO_GRANT、QaBinding 和 immediateConfirm: true 计数均为 0。仅本地验证。


## 2026-12-13 Save3 第二段 run2150

本地证据在 `dist/live-incidents/run2150/`，未提交私有日志。游戏 24139319，ec27f22 Dev-QA，游戏目录 DLL SHA-256 `ED93848BE1B6A209655681AED7D4C6B3AC61C5BFF05E2BC2B0EC86D348B89704`，会话 `5401a32975094f53b3556d0557b7551f`。000–004 通过标题继续 Save3。实际恢复到 Stage2_Camp (1,3)，普通难度、Hope 关闭，莉安槽 0 雷鸣刀，四面包。009 将莉安固定技能改为还击。016–017 进入 Stage2_2 (3,11)，商店位于 (7,10)，上一段商店为 (9,7)。没有恢复原 (3,10) 现场，未操作备份。

### LB-014 换下雷鸣刀

- 角色页无独立卸装，背包无备用装备。018–022 商店无装备，019 入口 STALE_STATE 后重读再离店。023–025 从 (6,7) ItemEvent 选狂战士的戒指并领取。此处 ITEM_CHOICE_REWARD_OPENED 不是许愿泉水。未触发 LB-008、LB-010、LB-013，也未进首领战。
- 026、`lr1797170245126510100.raw`，HTTP 500 OUTCOME_UNKNOWN / EQUIP_EFFECT_PENDING，listeners=1。对照 `1797170242458253400.world` 与 `1797170250483240700.world`，Stage2_2 (7,7)，莉安槽 0 雷鸣刀与背包 14 狂战士的戒指交换，双方在全队装备和背包各一件。HP 32/32，攻击 17 → 18.4，命中 104 → 94，暴击 35 → 17。属性变化和单件守恒不证明迭代器完成。027–028 与 peer.jsonl 确认 equipWriteBlocked=true，RECONCILIATION_REQUIRED，跨进程 result 和 reconcile 仍 UNKNOWN、cleared=false、choices=[]。未重发、未清锁、未代替玩家确认。
- 本机程序集 `equip.il` 中 CharEquipInven.AddNewItem 在 IL_0006–0058 收集旧槽监听器，006a–007b 追加新物脚本，009c–00ae 以新物为参数启动协程并丢弃句柄，00ed 才换槽。`ilya.il` 的 MoveNext 在 FixedUpdate 后设置暴击。ec27f22 的 Begin 只检查新物脚本，即使唯一监听器来自旧槽也不绑定。修复 67017713 由 NativeEquipment 和 EquipIteratorObservation 共用换槽前的监听器枚举，只接受唯一的已知雷鸣刀脚本。角色、新物、回调对象、首次让出和同一迭代器正常恢复均需匹配。重复引用按多次调用处理。
- 反例 Equip_PreSwapListeners 和 Equip_IteratorBoundCompletion 覆盖换出、换入、重复监听、无监听、错误绑定和异常恢复。hook/Probe.cs、hook/probe2.log 使用游戏程序集和 Harmony，离线手动推进迭代器，10 项通过，未模拟 Unity 对属性的实际结算。
- 宿主先保留当前未决记录，加载本地修复版 Save3 专用 DLL 后按新观测确认落点。若仍穿雷鸣刀，先获取无监听器的替换件，换出时验 EQUIP_ASYNC_CONFIRMED、物品互换和无锁。若雷鸣刀已在背包，先验 LB-012，再用另一件普通装备另测换出。LB-012 要求装入无其他监听器的空槽，核对 EQUIP_ASYNC_CONFIRMED、暴击和其他属性、全队单件守恒、equipWriteBlocked=false，再正常换装或移动。不得复用旧命令。两项均待实机，黄金烤箱仍按上一段两种配方验收。

### 本段分母

000–028 共 29 次主线 MCP 调用，18 act、7 observe、3 health、1 inspect，使用 choice_id 和 nextObservation，未用批次。扣除 019 入口拒绝后共 17 条游戏命令，16 SUCCEEDED、0 SUCCEEDED_AWAITING_MODAL_CHOICE、0 REJECTED、1 OUTCOME_UNKNOWN。均值 29/17 = 1.706 次调用。见 stats.json，沿用上一段口径排除辅助 GET 和独立对账进程。

### 回归与最终现场

- run_csharp_tests.ps1 第三次 **517/517**（csharp3.log，测试宿主进程优先级 AboveNormal）。csharp.log 和 csharp2.log 各 516/517，分别在 E005_DialogueAdvance_NoProgressWithUnrelatedHashDrift 和 E006_PreRunToggleChar 的反例收到 SETTLE_POLL_EXCEPTION。两项均未修改，异常原因未确认，保留时序风险。装备新增反例每轮通过。
- 隔离 LOCALAPPDATA，py -3.11 -m unittest discover **263/263**，tools/check_mcp.py **21/21**，integrations/dsh/check.py **20/20**。见 unit.log、mcp.log、dsh.log。Python 及 DSH 套件在 C# 测试和绑定工厂最终拆分前启动，未改 Python 或 DSH 代码。
- 67017713 正式 build.ps1、tools/package_v14.py 和 check_shipping 通过。formal.log、package.log、gate.log 记录 GameBridge-1.4.0-67017713.zip SHA-256 `414b5228c6e8dc42e8e2f03f49a69e47ede936715065ca23553bf41ffad535b6`，包内两个 DLL 的 DEV_QA_AUTO_GRANT、QaBinding、immediateConfirm: true 均为 0。未部署或上传，游戏目录 DLL 哈希不变。
- 末次公开 GET 见 1797170715059443400.world 与 end.json。Save3 仍在 Stage2_2 (7,7)，HP 25/24/25/32，戒指在莉安槽 0，雷鸣刀在背包，actionInFlight=false，equipWriteBlocked=true。此为运行中现场，不保证重启恢复到相同坐标。未重启游戏，未操作桌面。

## 2026-12-13 第三段 run2208

证据目录 `dist/live-incidents/run2208/`，仅本机保留。实机 a74067a，Save3 专用 Dev-QA，sessionId `3a9c439404bb46c089acd5d77d2a7588`。游戏 DLL SHA-256 `AA10032BB1CBF7836CA8F198AAF78B17961C42392989AE5A2DE2DB5AAA36C0C7`，正式构建后复核未变（installed.log）。

### 恢复与装备复验边界

- 000–004、1797171000654465700.world。标题显示血色公园 2，TEMP_SAVE_RESUMED 实际回到 Stage2_Camp (1,3)。莉安槽 0 仍为唯一雷鸣刀，攻击 17、暴击 35，背包无装备。阿扎尔穿愤怒符咒和刺客的戒指，乔伊穿无限魔法羊皮纸，特丽莎穿破灭之石和天空守望者。未操作外部快照。
- 011–028。从营地进入 Stage2_2 (4,5)。这次 (7,7) ItemEvent 仅有戏水游泳圈和彩虹画笔，领取画笔。商店无装备，(10,4) 奖励为灵魂石、急救措施和面包，(15,3) 选择力量试炼后退出。没有备用装备，未发换装命令。LB-012、LB-014 仍待实机，初始无锁不能证明换装后无锁。未遇 LB-008 的稳定短停、LB-010 的泉水或 LB-013 的烤箱。
- 028 进入 (13,9) 首领炸弹小丑战。030 读到定时炸弹位于手牌最上方时引爆。041 的第 3 回合手牌以 #4 基础治疗、#7 和 #17 定时炸弹开头。换掉 #4 会让两颗炸弹依次到顶，这次战术选择导致队伍掉血。换牌超时另行分析。

### LB-015 双炸弹换牌超过默认结算期限

- 042、lr1797171331197763100.raw。原命令 `lr1797171331197763100`，HTTP 504 OUTCOME_UNKNOWN / SETTLE_TIMEOUT，耗时 8088 ms。末帧序列 1619，#4 消失，弃牌次数 1→0，discardOnly=True，replacementObserved=True。EXCHANGE_CARD_VERIFIED 只说明效果探针命中，effectObserved=false。队伍 HP 25/24/10/16 → 13/6/10/16，新炸弹 #26、#28。actionReadiness 为 STATE_STABILIZING，3 帧 86 ms，未达到 180 ms。044 同哈希 `3e1a131f0919d961` 已 READY，稳定 3854 ms。
- clown.il。原生 S_BombClown_B_0.TickUpdate 在 IL_004c–0072 检查首张并经 DelayInputAfter 排 Del。Del.MoveNext 用 ForceAction 启动 B_1 并 Except，B_1.SkillUseSingle 再排 Draw，Draw.MoveNext 等 0.2 秒后 Draw 和 BombAdd。该链可反复改变手牌。未逐帧测量各段耗时。CommandDispatch 原先给换牌 8000 ms，CommandSettlement 需要效果和就绪同时成立。原回执最后一帧已到期限，仍欠稳定时间。
- 修复 a65cfe79 只将换牌默认预算调到 15000 ms，bridge_client 同步 HTTP 等待上界。显式超时和原有证据、稳定性、未知保护不变。BattleSwap_DelayedBombChain 以未就绪 86 ms 模拟末帧，显式 200 ms 仍 UNKNOWN，默认等待至 8.5 秒后 READY 才成功。离线不能保证任意长度的原生连锁。待新 DLL 在独立新命令下复验相同双炸弹链、弃牌次数、稳定手牌与后续动作。

### 本段分母和重启交接

- 000–045 共 46 次主线 MCP 调用，28 act、4 act_batch（12 条命令）、7 observe、5 health、2 inspect。016 与 024 为发送前 STALE_STATE，重读后继续。38 条唯一游戏命令，35 SUCCEEDED、2 SUCCEEDED_AWAITING_MODAL_CHOICE、0 REJECTED、1 OUTCOME_UNKNOWN，46/38 = 1.211 次调用。stats.py 逐条核对 .raw。辅助 GET 和 peer.jsonl 的独立进程 4 次调用另计。
- peer.jsonl 的 bridge_result、bridge_reconcile 仍为 UNKNOWN，cleared=false。未重放，未人工清锁。end.health、end.battle 记录 battleId `638fca9f25d14f42bf0709d91adac953`，第 3 回合我方 5 费，首领 138 HP、吹气球的小丑 38 HP，actionInFlight=false、equipWriteBlocked=false。未击败首领，未进入 Stage 3。
- 主控保留未决记录。若重启加载修复，请使用含 a65cfe79 的 Save3 专用构建。运行中战斗不保证持久化。续局后按新会话重新观察装备与坐标，不复用旧命令。若仍穿雷鸣刀，先取普通替换件验换出，再向无监听器空槽装入雷鸣刀并换出，逐次核对 EQUIP_ASYNC_CONFIRMED、属性、全队及背包各一件、无写锁及连续操作。

### 离线回归与正式包

- run_csharp_tests.ps1 518/518，py -3.11 -m unittest discover 263/263，tools/check_mcp.py 21/21，integrations/dsh/check.py 20/20。见 csharp.log、unit.log、mcp.log、dsh.log。Python 测试隔离 LOCALAPPDATA 和 DSH_HOME。MCP 测试中人工处理示例属于离线夹具。
- 修复提交 a65cfe792a2b5c0355dafb9ca1d475d09ea78712 的正式 build.ps1、tools/package_v14.py 和 check_shipping 均通过。见 formal.log、package.log、gate.log。GameBridge-1.4.0-a65cfe79.zip SHA-256 `160206194ef8024dd54792d964e9cf404c3388086d73c1f62006473f4290729e`。两个 DLL 的 DEV_QA_AUTO_GRANT、QaBinding、immediateConfirm: true 均为 0。未部署、重启或上传。

## 2026-12-13 run2208 续推，首领已击败

### 人工核实与实机经过

- 玩家明确接受 lr1797171331197763100 的 Save3 战斗现场。tools/resolve_unknown.py 在原会话核实原指纹并登记 HUMAN_ACCEPTED_CURRENT_STATE，epoch 4、哈希 3e1a131f0919d961，见 resolution.json。046–047 恢复 AUTONOMOUS，旧换牌未重放，原始 UNKNOWN 仍计入分母。运行中的 DLL 仍为 a74067a，未实测 LB-015 修复。
- 第 5 回合 063 击倒炸弹小丑，第 9 回合 085 清场并收到 SCENE_CHANGED，086 发布首领奖励。087 在 MODAL 停止，零命令。088–092 分别领取 4 灵魂石、168 金币、信用点、钥匙、技能书。没有备用装备，莉安槽 0 仍为雷鸣刀。LB-012、LB-014 不升格，未遇 LB-008、LB-010、LB-013 的指定条件。

### LB-016 奖励关闭与放弃确认

- 背包 17/18，余未鉴定卷轴、技能「接炸弹吧！」、羁绊箱。093 reward_close（live1797173975145.raw）返回 HTTP 500 OUTCOME_UNKNOWN / REWARD_CLOSE_UNVERIFIED。前后世界哈希 307a91ba97359b4b → 559e78dea67fec10，仍在 reward，cancelConfirmOpen 从 false 变 true，旧版仍发布下层领取、关闭。094–095、1797173982909385300.world、rewardpeer.jsonl 记录原回执和独立对账 cleared=false。未复用上一次授权，未再次关闭或操作底层控件。
- reward.il 证明 RewardInven.Delete 在确认框未打开时调用 CancelButton，有余物则激活 CancelWindow，空奖励才 SelfDestroy。已打开时 Delete 恢复原布局。sharedassets3.assets 的 UI2_RewardInven 预制体见 binding.py、binding.log。RewardCancel 下按钮组件 3157 依次绑定 SelfDestroy 和 LayoutUpdate_void，3402 绑定 Delete，目标均为 3446。旧 ExecRewardClose 仅等待窗口消失，PopulateRewardActions 未区分确认框。
- 7f53a194 将窗口实例纳入状态哈希，确认层只发布绑定可验证的选项。非空 reward_close 应返回 REWARD_CONFIRM_OPENED。world_cancel_ui 返回领取页，应为 REWARD_CONFIRM_DISMISSED。两者均要求同一会话、面板、库存引用和物品槽位数量。确认放弃必须重新观察，使用当前哈希和 reward_close 的 mode=abandon_remaining，关闭后验证 REWARD_ABANDONED。禁止以原空载荷重放。空奖励仍验 REWARD_CLOSED。需同场景实测返回后物品未变、明确放弃后可移动，以及过期哈希、重复关闭、遮蔽领取均不可写。未绑定或多义按钮不发布。

### 统计、回归及宿主重启点

- stats16.json 的 046–095 共 50 次主线调用（31 batch、6 act、7 inspect、4 observe、2 health），42 条命令，41 成功、0 弹窗、0 拒绝、1 UNKNOWN，均耗 1.190。累计 stats.json 为 96 次调用、80 条命令，76 成功、2 弹窗、0 拒绝、2 UNKNOWN，均耗 1.200。另有 2 次发送前拒绝已计调用数。独立对账进程、人工登记和辅助读取另计。
- csharp16.log 520/520，含 Reward_CancelDecisionOwnsInput、Reward_CancelTransitionRequiresSamePanelAndLoot。隔离测试环境下 unit16.log 263/263、mcp16.log 21/21、dsh16.log 20/20。正式 build.ps1、tools/package_v14.py、check_shipping 通过。formal16.log、package16.log、gate16.log 记录 GameBridge-1.4.0-7f53a194.zip，SHA-256 为 4fe03762c7e59f9369c34be1aef43b209b724e54f47d7ff0c99c33561c3dabb1，两个 DLL 三项 QA 标记均为 0。installed16.log 核对部署哈希未变。
- 当前准据为 reward-end.health、reward-end.world。Save3 普通难度 Stage2_2 首领奖励放弃确认窗，队伍 HP 25/24/16/32，1191 金币、11 灵魂石，actionInFlight=false、equipWriteBlocked=false。未进 Stage 3。主控保留未决记录和现有存档快照，加载含 7f53a194 的 Save3 专用构建后，重新观察实际恢复点。重启可能回到营地，不能假定已保存胜利或奖励。禁止复用旧 ID、旧选择和旧确认意图。

### LB-017 至 LB-019 · 1.4.2 专家观战反馈

以下是首轮修复与验收条件。2660f9b 的实机结果及后续修复见下节。

- **LB-017** 原观测把 FieldSystem 存在当作选人条件，且外庭入口反要求已组队。按 ArkCode.LucyRoom、MainArk、NowMap 与 StageStartMap.TargetPos 绑定区分区域。通过可见门调用 GoMapBlack，抵达大厅、出征门激活后才允许 GoArk。复验从露西卧室开始，卧室及外庭无 ark_start_run，沿可见出口进入大厅后可选人、切普通及专家、pre_run_start、确认起始技，最终使用传送门到 Stage1_1。已组队不得重新选人。
- **LB-018** 空上下文与固定五秒阈值会误报。明确错误立即显示，否则只在同会话健康、明确空闲、命令不匹配且预约至少三秒时提示。复验持续十秒以上的正常动作不闪卡，真实错误仍提示，孤立预约可人工核对，聊天及恢复连接均不得解除锁。
- **LB-019** LangDataDB.csv 与 gdata.json 对应 S_Lucy_0、S_Lucy_0_Plus。两者的原生目标均为 skill。SkillButton.Click 经 SkillTargetReturn 检查后进入 SkillTargetAdd(Skill)，BattleAlly.UseSkill 调用 SkillTargetSingle。复验公开选项只给合法其他手牌，选定后源牌离手、目标牌迅速及减费生效，加速+ 另抽两张。核对同一场战斗的绑定回执，遮蔽、自指、失效目标和其他特殊选牌不可放行。

### 2026-12-14 · 2660f9b 正式版专家独立盲测

`gpt-6.2-sol`，`sol62-v142-live-verify-01`，Save3，`devQaBuild=false`。击败前四层首领进入 Stage 3，最后一条 `save3-expert-accept-533` 为 `BATTLE_DEFEAT_SETTLED`。全局 533 次 `bridge_act`，526 次成功，3 次移动受阻，2 次 UNKNOWN，另有 003、123 在提交前遇到 STALE_STATE，因此命令文件有 531 条本局回执。下文编号均省略 `save3-expert-accept-`。

- **LB-017** 独立盲测实机通过。卧室未暴露选人。001 离开卧室，005 进入出征大厅，008 切回专家，选人后 012 确认起始技，013 自主抵达 Stage1_1。
- **LB-004 / LB-018** 玩家在前台点击桌宠求助卡，两次均有 `HUMAN_RESOLVED`、`cleared=true` 并恢复自主观察。玩家直接发来的 5 条消息均获直接回复（5/5）。本局观战未再反馈红框误闪，未逐帧检查全部动画。

#### LB-019 · 战斗克隆牌丢失手牌目标

2660f9b 在石像、刻耳柏洛斯、魔女、游行坦克战分别见到加速 #2、#6、#9、#18，均没有对应的出牌目标。石像战 #2 已显示 `targetMode=unsupported`，只有交换动作。012 及 135/136 确认起始牌为 `S_Lucy_0`，后续购买的 `S_LucyD_*` 是不同技能。未见本局升级为加速+ 的证据。

`GDESkillData.ShallowClone` 为副本生成 GUID，`Skill.CloneSkill` 在空 `KeyID` 上填入原定义键。旧版发布和点击复核均拿副本 `Key` 匹配定义白名单，导致原生 `skill` 落入不支持分支。此前离线用例直接传入定义键，漏掉了克隆步骤。

**Fixed / Offline Regression，待实机复验。** 两处统一使用定义身份，仅支持 `S_Lucy_0` 与 `S_Lucy_0_Plus`，仍核对实际目标类型、露西、按钮、手牌及原生排除条件。C# 检验克隆 GUID、`single_hand_card`、`candidateCardInstanceIds`、派发复核及正确／错误目标的结算见证。Python 经公开视图、`bridge_choices` 和按 `choice_id` 出牌核对源牌与目标牌分离。实机仍须验证目标牌迅速、减费和加速+ 的两张抽牌。

#### LB-020 · 首领出口处移动结算超时

原回执与时间线保全于 `dist/live-incidents/2026-12-14-sol-expert/` 的 `lb020-commands.jsonl`、`key-logs.txt`。坐标与动作来自同局会话观测，按下表 payload、请求序号及前态哈希复算的请求指纹均与回执一致。

| 命令 / 场景 | payload / 请求序号 | 观测格坐标 | 回执序号 / 前后哈希 | 帧数 / 采样数 / 总毫秒 |
|---|---|---|---|---|
| 218 / Stage1_2 | `{"x":12,"y":7}` / 17513 | (11,6) → (12,7) | 17520 → 17616 / `0ed4fa5919f95cac` → `b1346a5205c0bc5b` | 1204 / 4 / 19322 |
| 473 / Stage2_2 | `{"x":13,"y":8}` / 30881 | (13,8) → (13,8) | 30888 → 30985 / `c56c61a47b535f17` → `5cf8b36b3139ba38` | 1974 / 4 / 19211 |

两次 `overworld_move_tile` 均为 overworld → overworld，`SIDE_EFFECT_POSSIBLE`，`FRAME_SETTLEMENT_DEADLINE`，状态及错误码均为 `OUTCOME_UNKNOWN`，`NONE_UNVERIFIED`。重观测分别见 S1_BossDoor、S2_BossDoor。人工核实后未重发移动，219、474 独立开门成功，222、475 再过层。

`StageSystem.PlayerCollider` 用 `PosEnter.OverlapPoint` 更新格坐标，开门另看原生碰撞对象。短停后旧版要求世界位置始终距协程结束点不超过 0.005，碰撞后稍有偏移就拿不到稳定格，帧引擎跳过出口判定。原信号还缺少开门可用性，信号相同时仅在截止时再抓快照。离线可复现该漏判，原回执未保存逐帧物理位置或停止原因，不能断言具体碰撞轨迹。

**Fixed / Offline Regression，待实机复验。** 原场景、同一局存档、玩家和首领格绑定仍有效且目标格原生门可用时，位移后重新开始完整的 250 ms 稳定观察。出口变化也会触发采样。持续移动、仅同格、锁定、地图遮挡、陈旧或跨层快照不能凭此成功。复验应先收到移动回执，再独立开门及过层。

本次隔离离线回归通过。正式构建编译 96 个源文件，C# 528/528（测试监听 28765、28766），Python unittest 269/269，MCP 23/23，DSH 20/20，Antigravity 7/7。未部署游戏 DLL，未操作存档。
