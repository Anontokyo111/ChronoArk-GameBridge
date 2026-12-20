import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { TextDecoder } from 'node:util'

export const name = 'chronoark-gamebridge'
export const inject = ['tools']

// Count bytes before decoding. Even a stream of single bytes without LF is bounded.
const MAX_FRAME_BYTES = 4 * 1024 * 1024
const playTools = new Set(['bridge_act', 'bridge_act_batch', 'bridge_choices', 'bridge_reconcile'])

function frames(onLine, close) {
  const decoder = new TextDecoder('utf-8', { fatal: true })
  let frame = Buffer.allocUnsafe(8192)
  let length = 0
  return chunk => {
    try {
      for (let offset = 0; offset < chunk.length;) {
        const lf = chunk.indexOf(10, offset)
        const end = lf < 0 ? chunk.length : lf
        const size = length + end - offset
        if (size > MAX_FRAME_BYTES) return close()
        if (size > frame.length) {
          const larger = Buffer.allocUnsafe(Math.min(MAX_FRAME_BYTES, Math.max(frame.length * 2, size)))
          frame.copy(larger, 0, 0, length)
          frame = larger
        }
        chunk.copy(frame, length, offset, end)
        length = size
        if (lf < 0) return
        onLine(decoder.decode(frame.subarray(0, length)))
        length = 0
        offset = lf + 1
      }
    } catch {
      close()
    }
  }
}

function messageOf(error) {
  return typeof error?.message === 'string' ? error.message : 'Unexpected error'
}

function staticTools(config, playSlot) {
  let manifest
  try {
    manifest = JSON.parse(readFileSync(new URL('./tools.json', import.meta.url), 'utf8'))
  } catch (error) {
    if (error.code === 'ENOENT') return null
    throw error
  }
  return [...manifest.readOnly, ...(playSlot ? manifest.playSlot : []),
    ...manifest.session, ...(config.companion ? manifest.companion : [])]
}

// One persistent worker owns command leases, observations and pending receipts.
// A failed connection must never cause an automatic repeat of a gameplay action.
export async function apply(ctx, config) {
  // Pin authorization across lazy startup, even if the host mutates its config.
  const playSlot = config.playSlot || null
  const petSlot = config.petSlot || playSlot
  let worker, startup, timer
  let stopped = false
  let serial = 0
  const unavailable = () => new Error('GameBridge worker stopped. Check original receipts before continuing. Do not retry actions.')
  const warn = message => {
    try { ctx.logger?.warn?.('GameBridge: ' + message) } catch { /* Host teardown. */ }
  }
  const pending = new Map()
  const delivered = new Set()
  let generation
  const deliveries = new Set()
  function invalidate(next) {
    generation = next
    for (const delivery of deliveries) delivery.abort()
  }
  async function route(event) {
    const asking = event.event === 'question'
    const key = JSON.stringify([event.session, event.agent, asking ? event.questionId : event.requestId])
    if (!config.desktop || stopped || delivered.has(key) || !event.generation ||
        event.generation !== generation || !Number.isSafeInteger(event.expiresAt) || event.expiresAt <= Date.now() ||
        (asking ? !event.questionId : !playSlot || event.resumeRequested !== true)) return
    delivered.add(key)
    if (delivered.size > 200) delivered.delete(delivered.values().next().value)
    const delivery = new AbortController()
    deliveries.add(delivery)
    const timeout = setTimeout(() => delivery.abort(), Math.min(20000, event.expiresAt - Date.now()))
    const aborted = new Promise(resolve => delivery.signal.addEventListener('abort',
      () => resolve({accepted:false}), {once:true}))
    const text = asking
      ? '【桌宠提问，玩家已接管】只用 bridge_health 和 bridge_observe 读取当前游戏，禁止提交任何游戏动作，不要释放当前会话。使用 bridge_express 简短回答并在聊天里答疑，答完等待交还。玩家问：' + event.question
      : '【桌宠交还并继续】玩家已点击交还。仅使用 bridge_ 工具，先检查 bridge_health，再完整 bridge_observe。必须丢弃旧计划和旧 revision，核对玩家操作后的变化。如果已接管、会话改变、结果未知或此前已要求停止则停止。仅继续原来明确授权的未完成游玩目标，不要重新开局或重复已完成操作；若没有未完成目标则报告当前局面。上一条已核对的命令（含执行前拒绝，核对原回执后再决定） ' + (event.last || '无')
    let deliveredOK = false
    try {
      if (!ctx.sessionController?.prompt) throw new Error('Session prompt unavailable')
      const result = await Promise.race([aborted, ctx.sessionController.prompt({
        sessionId: event.agent, requestId: event.requestId,
        mode: asking ? 'steer' : 'followup',
        content: [{type:'text', text: text + '\n绑定的游戏会话 ' + event.session}]
      }, delivery.signal)])
      deliveredOK = !delivery.signal.aborted && result.accepted === true
    } catch (error) {
      warn('Session delivery failed: ' + messageOf(error))
    } finally {
      clearTimeout(timeout)
      deliveries.delete(delivery)
    }
    if (!stopped && generation === event.generation) {
      worker.stdin.write(JSON.stringify({
        generation, requestId: event.requestId, delivery: deliveredOK, session: event.session,
        agent: event.agent, kind: event.event, questionId: event.questionId
      }) + '\n')
    }
  }

  function close() {
    if (stopped) return
    stopped = true
    clearTimeout(timer)
    invalidate(null)
    for (const item of pending.values()) item.reject(unavailable())
    pending.clear()
    if (!worker) return
    worker.stdout?.removeAllListeners('data')
    worker.stdin?.destroy()
    worker.stdout?.removeAllListeners('data')
    worker.stdout?.destroy()
    worker.stderr?.destroy()
    if (worker.pid && worker.exitCode === null && worker.signalCode === null) {
      try { worker.kill('SIGKILL') } catch (error) { warn(messageOf(error)) }
    }
    worker.unref()
  }
  ctx.effect(() => close)

  function onLine(line) {
    if (stopped) return
    const reply = JSON.parse(line)
    if (!reply || typeof reply !== 'object' || Array.isArray(reply)) return close()
    if (reply.event === 'generation' && typeof reply.generation === 'string' && !('id' in reply)) {
      invalidate(reply.generation)
      return
    }
    if (Object.hasOwn(reply, 'event')) {
      if (!['handback', 'question'].includes(reply.event) || 'id' in reply ||
          typeof reply.requestId !== 'string' || !reply.requestId ||
          (reply.event === 'question' && typeof reply.question !== 'string') ||
          [reply.agent, reply.session, reply.last, reply.questionId].some(v => v != null && typeof v !== 'string')) {
        return close()
      }
      void route(reply).catch(close)
      return
    }
    const call = Number.isSafeInteger(reply.id) && pending.get(reply.id)
    const failed = Object.hasOwn(reply, 'error')
    if (!call || failed === Object.hasOwn(reply, 'value')) return close()
    // Never coerce an untrusted object to a string. Keep the call pending until
    // validation and Error construction succeed so close() can always reject it.
    if (failed) {
      if (typeof reply.error !== 'string') return close()
      call.reject(new Error(reply.error || 'GameBridge worker error'))
    } else {
      if (reply.value == null || call.list !== Array.isArray(reply.value) ||
          (typeof reply.value === 'number' && !Number.isFinite(reply.value))) return close()
      call.resolve(reply.value)
    }
    pending.delete(reply.id)
  }

  async function start() {
    const args = ['-I', '-B', '-X', 'utf8', '-u', fileURLToPath(new URL('./worker.py', import.meta.url))]
    if (config.port != null) args.push('--port', String(config.port))
    if (config.desktop) args.push('--desktop')
    if (playSlot) args.push('--play-slot', playSlot)
    if (petSlot) args.push('--pet-slot', petSlot)
    if (config.companion) args.push('--companion', config.companion)
    const env = { ...process.env, GB_CONNECT_APP: config.clientApp || '', GB_DSH_HOST: '1' }
    for (const key of Object.keys(env)) {
      if (key.toUpperCase() === 'PYTHONIOENCODING') delete env[key]
    }
    worker = spawn(config.python, args, { env, windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] })
    worker.on('error', close)
    worker.on('exit', close)
    for (const stream of worker.stdio) stream?.on('error', close)
    worker.stderr.resume()
    worker.stdout.on('data', frames(onLine, close))
    worker.stdout.on('end', close)
    worker.stdout.on('close', close)
    await once(worker, 'spawn')
  }

  async function request(body, signal) {
    if (stopped) throw unavailable()
    const id = ++serial
    const line = JSON.stringify({ id, ...body }) + '\n'
    const cancel = () => {
      // The worker stdin reader handles this frame directly, outside the tool queue.
      if (pending.has(id)) {
        try { worker.stdin.write(JSON.stringify({cancel:id}) + '\n') } catch { close() }
      }
    }
    try {
      signal?.addEventListener('abort', cancel, {once:true})
      if (signal?.aborted) throw new Error('DSH request cancelled before dispatch')
      return await new Promise((resolve, reject) => {
        pending.set(id, { resolve, reject, list: body.list === true })
        try { worker.stdin.write(line) } catch { close() }
      })
    } finally {
      signal?.removeEventListener('abort', cancel)
    }
  }

  async function ready() {
    if (stopped) throw unavailable()
    try {
      startup ??= start()
      await startup
    } catch (error) {
      close()
      warn(messageOf(error))
      throw unavailable()
    }
    if (stopped) throw unavailable()
  }

  const undo = []
  try {
    if ([playSlot, petSlot].some(s => s !== null && (typeof s !== 'string' || !/^Save[1-9][0-9]*$/.test(s))) ||
        (playSlot && playSlot !== petSlot)) throw new Error('Invalid companion or play slot')
    let definitions = staticTools(config, playSlot)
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
    if (!Array.isArray(definitions) || definitions.some(t => typeof t?.name !== 'string' ||
        !t.name.startsWith('bridge_') || typeof t.description !== 'string' || t.parameters?.type !== 'object') ||
        new Set(definitions.map(t => t.name)).size !== definitions.length) {
      throw new Error('Invalid tool definitions')
    }
    for (const tool of definitions) {
      if (!playSlot && playTools.has(tool.name)) continue
      let handle = register(tool)
      // Keep the usual static registration synchronous, but surface async
      // registration failures through the same rollback path.
      if (typeof handle?.then === 'function') handle = await handle
      if (handle === false) throw new Error('Registration refused: ' + tool.name)
      if (typeof handle === 'function') undo.push(handle)
      else if (typeof handle?.dispose === 'function') undo.push(() => handle.dispose())
      else if (typeof handle?.unregister === 'function') undo.push(() => handle.unregister())
      else if (typeof ctx.tools.unregister === 'function') undo.push(() => ctx.tools.unregister(tool.name))
      if (stopped) throw unavailable()
    }
  } catch (error) {
    close()
    for (const dispose of undo.reverse()) {
      try { await dispose() } catch (failure) { warn('Tool cleanup failed: ' + messageOf(failure)) }
    }
    warn('Tool registration failed: ' + messageOf(error))
  } finally {
    clearTimeout(timer)
  }

  function register(tool) {
    const timeoutMs = tool.name === 'bridge_act_batch' ? 20 * 75000 : 75000
    return ctx.tools.register({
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
          return await request({ agent: exec.agent.id, model, tool: tool.name, args }, exec.signal)
        } finally {
          clearTimeout(deadline)
        }
      }
    })
  }
}
