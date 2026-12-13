import { spawn } from 'node:child_process'
import { createInterface } from 'node:readline'
import { fileURLToPath } from 'node:url'

export const name = 'chronoark-gamebridge'
export const inject = ['tools']

// One persistent worker owns command leases, observations and pending receipts.
// A failed connection must never cause an automatic repeat of a gameplay action.
export async function apply(ctx, config) {
  const args = ['-X', 'utf8', '-u', fileURLToPath(new URL('./worker.py', import.meta.url))]
  if (config.port != null) args.push('--port', String(config.port))
  if (config.desktop) args.push('--desktop')
  if (config.playSlot) args.push('--play-slot', config.playSlot)
  if (config.companion) args.push('--companion', config.companion)
  const env = { ...process.env, GB_CONNECT_APP: config.clientApp || '' }
  const worker = spawn(config.python, args, { env, windowsHide: true, stdio: ['pipe', 'pipe', 'inherit'] })
  const lines = createInterface({ input: worker.stdout })
  const pending = new Map()
  const delivered = new Set()
  async function route(event) {
    if (!config.desktop || stopped || delivered.has(event.requestId)) return
    delivered.add(event.requestId)
    if (delivered.size > 200) delivered.delete(delivered.values().next().value)
    const asking = event.event === 'question'
    const text = asking
      ? '【桌宠提问，玩家已接管】只用 bridge_health 和 bridge_observe 读取当前游戏，禁止提交任何游戏动作，不要释放当前会话。使用 bridge_express 简短回答并在聊天里答疑，答完等待交还。玩家问：' + event.question
      : '【桌宠交还并继续】玩家已点击交还。仅使用 bridge_ 工具，先检查 bridge_health，再完整 bridge_observe。必须丢弃旧计划和旧 revision，核对玩家操作后的变化。如果已接管、会话改变、结果未知或此前已要求停止则停止。仅继续原来明确授权的未完成游玩目标，不要重新开局或重复已完成操作；若没有未完成目标则报告当前局面。上一条已核对的命令（含执行前拒绝，核对原回执后再决定） ' + (event.last || '无')
    let deliveredOK = false
    try {
      const result = await ctx.sessionController.prompt({
        sessionId: event.agent, requestId: event.requestId,
        mode: asking ? 'steer' : 'followup',
        content: [{type:'text', text: text + '\n绑定的游戏会话 ' + event.session}]
      }, new AbortController().signal)
      deliveredOK = result.accepted === true
    } catch (error) {
      ctx.logger.warn('GameBridge session delivery failed: ' + error.message)
    }
    if (!stopped) worker.stdin.write(JSON.stringify({delivery: deliveredOK, session: event.session, agent: event.agent, kind: event.event, questionId: event.questionId}) + '\n')
  }
  let stopped = false
  let serial = 0
  function close() {
    if (stopped) return
    stopped = true
    worker.stdin.end()
    for (const item of pending.values()) item.reject(new Error('Bridge worker unavailable. Check command history before continuing.'))
    pending.clear()
  }
  ctx.effect(() => close)
  worker.on('error', close)
  worker.stdin.on('error', close)
  lines.on('close', close)
  lines.on('line', line => {
    let reply
    try { reply = JSON.parse(line) } catch { close(); return }
    if (reply.event === 'handback' || reply.event === 'question') {
      void route(reply)
      return
    }
    const call = pending.get(reply.id)
    if (!call) return
    pending.delete(reply.id)
    if (reply.error) call.reject(new Error(reply.error))
    else call.resolve(reply.value)
  })
  function request(body) {
    if (stopped) throw new Error('GameBridge worker stopped. Check original receipts.')
    const id = ++serial
    return new Promise((resolve, reject) => {
      pending.set(id, { resolve, reject })
      worker.stdin.write(JSON.stringify({ id, ...body }) + '\n')
    })
  }
  const definitions = await request({ list: true })
  for (const tool of definitions) {
    ctx.tools.register({
      name: tool.name, description: tool.description, parameters: tool.parameters,
      timeoutMs: tool.name === 'bridge_act_batch' ? 20 * 75000 : 75000,
      output: { schema: { type: 'object' }, render: (_, value) => [{ type: 'text', text: JSON.stringify(value) }] },
      async execute(args, exec) {
        if (!exec.agent?.id || exec.signal?.aborted) throw new Error('Active DSH session required')
        if (pending.size && ['bridge_act', 'bridge_act_batch'].includes(tool.name)) throw new Error('Bridge busy. Wait and observe again.')
        const model = exec.agent.model?.current?.()?.model
        return request({ agent: exec.agent.id, model, tool: tool.name, args })
      }
    })
  }
}
