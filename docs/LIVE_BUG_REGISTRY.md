# 实机缺陷登记（公开摘要）

| ID | 模块 | 反例 | 当前进度 |
|---|---|---|---|
| LB-001 | 背包/技能书 | Stage 1-1 使用角色技能书返回 504 | 独立新局实机通过 |
| LB-002 | 开局难度 | 开局未发布 Normal / Expert | Same-Checkpoint Live Re-Verified |
| LB-003 | 未知锁恢复 | 玩家核实后未知写锁仍阻塞 | Same-Checkpoint Live Re-Verified |
| LB-004 | 桌宠多宿主 | DesktopPet 写死 DSH，未声明宿主能力 | 实机通过（含直聊与求助卡） |
| LB-005 | DSH 宿主 | DSH Desktop 2.0.18 启动超时 / 停机卡死 | 9 项矩阵 + 真实 DSH CLI 通过 |
| LB-006 | 跨进程锁 | 图书馆部分交付 UNKNOWN 被另一进程清为 VERIFIED | Fixed / Offline + 隔离重建 |
| LB-007 | 背包/技能书 | 无限技能书遇旧布局报 PAD_INPUT_OWNER | 重启及旧布局定向实机通过 |
| LB-008 | 大地图寻路 | 走向事件途中碰撞却等待事件弹窗，504 | Fixed / Offline Regression |
| LB-009 | 独立桌宠 | 独立桌宠在观测流结束后阻塞退出 | Fixed / Offline + WPF 复验 |
| LB-010 | 事件/奖励 | 许愿泉水选遗物后事件遮蔽奖励，UNKNOWN | Fixed / Offline Regression |
| LB-011 | 装备/商店 | 同名装备槽、未鉴定物品与同价商品不可区分 | Same-Checkpoint Live Re-Verified |
| LB-012 | 异步装备 | 雷鸣刀异步装备回调不可见，锁住装备写入 | Fixed / Offline Regression |
| LB-013 | 事件/奖励 | 黄金烤箱扣料后漏掉独立奖励 | Fixed / Offline Regression |
| LB-014 | 异步装备 | 普通装备替换雷鸣刀漏绑换下物监听器 | Fixed / Offline Regression |
| LB-015 | 战斗换牌 | 炸弹小丑双炸弹换牌超时 504 | Fixed / Offline Regression |
| LB-016 | 奖励关闭 | 未领完奖励关闭弹出放弃确认框误报 UNKNOWN | Fixed / Offline Regression |
| LB-017 | 开局路径 | 露西卧室提前暴露选人导致滞留方舟 | Independent Cold-Start Covered |
| LB-018 | 桌宠状态 | 正常长动画执行中桌宠误闪红框 | 专家盲测观战未复现误闪 |
| LB-019 | 战斗出牌 | 克隆牌 `Key` 变 GUID 导致露西加速丢失手牌目标 | 定向实机复验通过 |
| LB-020 | 寻路结算 | 首领出口处微位移漂移导致 ~19.2s 后 UNKNOWN | 定向实机复验通过 |
| LB-021 | MCP/桌宠聊天 | 只读模式换档后 `bridge_health` 残留旧槽消息 | Same-Checkpoint Live Re-Verified |
| LB-022 | 地图背包 | 可选面包被 PAD_INPUT_OWNER 拒绝 | 已修复，离线及定向实机通过 |
