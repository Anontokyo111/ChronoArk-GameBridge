import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { readFileSync } from 'node:fs'
import { createInterface } from 'node:readline'
import { fileURLToPath } from 'node:url'

export const name = 'chronoark-gamebridge'
export const inject = ['tools']

function staticTools(config) {
  let manifest
  try {
    manifest = JSON.parse(readFileSync(new URL('./tools.json', import.meta.url), 'utf8'))
  } catch (error) {
    if (error.code === 'ENOENT') return null
    throw error
  }
  return [...manifest.readOnly, ...(config.playSlot ? manifest.playSlot : []),
    ...manifest.session, ...(config.companion ? manifest.companion : [])]
}

// One persistent worker owns command leases, observations and pending receipts.
// A failed connection must never cause an automatic repeat of a gameplay action.
export async function apply(ctx, config) {
  let worker, lines, startup, timer
  let stopped = false
  let serial = 0
  const unavailable = () => new Error('GameBridge worker stopped. Check original receipts before continuing. Do not retry actions.')
  const warn = message => ctx.logger?.warn?.('GameBridge: ' + message)
  const pending = new Map()
  const delivered = new Set()
  const delivery = new AbortController()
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
      if (!ctx.sessionController?.prompt) throw new Error('Session prompt unavailable')
      const result = await ctx.sessionController.prompt({
        sessionId: event.agent, requestId: event.requestId,
        mode: asking ? 'steer' : 'followup',
        content: [{type:'text', text: text + '\n绑定的游戏会话 ' + event.session}]
      }, delivery.signal)
      deliveredOK = result.accepted === true
    } catch (error) {
      warn('Session delivery failed: ' + error.message)
    }
    if (!stopped) worker.stdin.write(JSON.stringify({delivery: deliveredOK, session: event.session, agent: event.agent, kind: event.event, questionId: event.questionId}) + '\n')
  }

  function close() {
    if (stopped) return
    stopped = true
    clearTimeout(timer)
    delivery.abort()
    for (const item of pending.values()) item.reject(unavailable())
    pending.clear()
    lines?.close()
    if (!worker) return
    worker.stdin?.destroy()
    worker.stdout?.destroy()
    worker.stderr?.destroy()
    if (worker.pid && worker.exitCode === null && worker.signalCode === null) {
      try { worker.kill('SIGKILL') } catch (error) { warn(error.message) }
    }
    worker.unref()
  }
  ctx.effect(() => close)

  function onLine(line) {
    if (stopped) return
    let reply
    try { reply = JSON.parse(line) } catch { close(); return }
    if (reply?.event === 'handback' || reply?.event === 'question') {
      void route(reply)
      return
    }
    const call = pending.get(reply?.id)
    if (!call) { close(); return }
    pending.delete(reply.id)
    if (reply.error) call.reject(new Error(reply.error))
    else call.resolve(reply.value)
  }

  async function start() {
    const args = ['-X', 'utf8', '-u', fileURLToPath(new URL('./worker.py', import.meta.url))]
    if (config.port != null) args.push('--port', String(config.port))
    if (config.desktop) args.push('--desktop')
    if (config.playSlot) args.push('--play-slot', config.playSlot)
    if (config.companion) args.push('--companion', config.companion)
    const env = { ...process.env, GB_CONNECT_APP: config.clientApp || '', GB_DSH_HOST: '1' }
    worker = spawn(config.python, args, { env, windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] })
    worker.on('error', close)
    worker.on('exit', close)
    for (const stream of worker.stdio) stream?.on('error', close)
    worker.stderr.resume()
    lines = createInterface({ input: worker.stdout })
    lines.on('error', close)
    lines.on('close', close)
    lines.on('line', onLine)
    await once(worker, 'spawn')
  }

  function request(body) {
    if (stopped) throw unavailable()
    const id = ++serial
    const line = JSON.stringify({ id, ...body }) + '\n'
    return new Promise((resolve, reject) => {
      pending.set(id, { resolve, reject })
      try { worker.stdin.write(line) } catch { close() }
    })
  }

  async function ready() {
    if (stopped) throw unavailable()
    try {
      startup ??= start()
      await startup
    } catch (error) {
      close()
      warn(error.message)
      throw unavailable()
    }
    if (stopped) throw unavailable()
  }

  let definitions
  try {
    definitions = staticTools(config)
    if (definitions === null) {
      // Legacy installations only. Never start Python on the normal boot path.
      const ms = config.startupTimeoutMs
      timer = setTimeout(() => {
        close()
        warn('Worker startup timed out')
      }, Number.isFinite(ms) && ms > 0 ? ms : 10000)
      timer.unref()
      await ready()
      definitions = await request({ list: true })
    }
    if (!Array.isArray(definitions) || definitions.some(t => !t?.name?.startsWith('bridge_') ||
        typeof t.description !== 'string' || t.parameters?.type !== 'object')) {
      throw new Error('Invalid tool definitions')
    }
  } catch (error) {
    close()
    warn('Tool registration failed: ' + error.message)
    return
  } finally {
    clearTimeout(timer)
  }
  for (const tool of definitions) {
    const timeoutMs = tool.name === 'bridge_act_batch' ? 20 * 75000 : 75000
    ctx.tools.register({
      name: tool.name, description: tool.description, parameters: tool.parameters,
      timeoutMs,
      output: { schema: { type: 'object' }, render: (_, value) => [{ type: 'text', text: JSON.stringify(value) }] },
      async execute(args, exec) {
        if (!exec.agent?.id || exec.signal?.aborted) throw new Error('Active DSH session required')
        await ready()
        if (exec.signal?.aborted) throw new Error('DSH request cancelled')
        if (pending.size && ['bridge_act', 'bridge_act_batch'].includes(tool.name)) throw new Error('Bridge busy. Wait and observe again.')
        const model = exec.agent.model?.current?.()?.model
        // A host deadline alone leaves the pipe and pending write lease alive.
        const ms = config.requestTimeoutMs
        const deadline = setTimeout(() => {
          close()
          warn('Worker request timed out: ' + tool.name)
        }, Number.isFinite(ms) && ms > 0 ? ms : timeoutMs)
        try {
          return await request({ agent: exec.agent.id, model, tool: tool.name, args })
        } finally {
          clearTimeout(deadline)
        }
      }
    })
  }
}
