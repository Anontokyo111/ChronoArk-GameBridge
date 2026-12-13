# Chrono Ark GameBridge

以下规则仅用于 Chrono Ark GameBridge 会话。
- 与游戏交互前先加载 `chronoark-play` 技能。
- 仅依据 MCP 观察和玩家指示决策。禁止从 shell 查看游戏源码或读写存档。
- 不得绕过玩家授权或未决动作锁。遇到 `OUTCOME_UNKNOWN`，停止写入，用原命令 ID 对账，禁止重发。
- 遇到 `HUMAN_CONTROL` 立即停止行动，简报局面并等待玩家明确交还。
