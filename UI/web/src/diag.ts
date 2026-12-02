/**
 * Always-on (owner can switch off) page diagnostics: lines go to an in-memory ring and are flushed
 * to the host's logs\diag.log once a second in ONE fire-and-forget call. Ids, kinds, counts, lengths
 * and timings only; never clip text. Nothing here may throw or block the page.
 */
const CAP = 2000
const buffer: string[] = []
let dropped = 0
let enabled = true
let sender: ((lines: string[]) => Promise<unknown>) | null = null
let timer: number | undefined
let observer: PerformanceObserver | null = null

const pad = (n: number, width = 2) => String(n).padStart(width, '0')

/** Whole milliseconds since a performance.now() reading. */
export const elapsed = (t0: number) => Math.round(performance.now() - t0)

export function diag(area: string, msg: string) {
  if (!enabled) return
  try {
    const d = new Date()
    buffer.push(`${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}.${pad(d.getMilliseconds(), 3)} ${area} ${msg}`)
    if (buffer.length > CAP) {
      buffer.shift()
      dropped++
    }
  } catch {
    // Diagnostics must never break the page.
  }
}

/** Milliseconds from this call to just after the next paint (rAF, then a task after it). */
export function afterPaint(cb: (ms: number) => void) {
  if (!enabled) return
  try {
    const t0 = performance.now()
    requestAnimationFrame(() => {
      const channel = new MessageChannel()
      channel.port1.onmessage = () => {
        channel.port1.close()
        cb(elapsed(t0))
      }
      channel.port2.postMessage(0)
    })
  } catch {
    // No rAF/MessageChannel: the painted line is simply not logged.
  }
}

function flush() {
  if (!sender || (buffer.length === 0 && dropped === 0)) return
  const lines = buffer.splice(0)
  if (dropped > 0) lines.unshift(`${new Date().toISOString()} diag dropped ${dropped} lines`)
  dropped = 0
  try {
    // Fire and forget: a failed log write must not surface anywhere, and losing a batch is acceptable.
    void sender(lines).catch(() => undefined)
  } catch {
    // send threw synchronously (bridge gone): same as a failed write.
  }
}

function observeLongTasks() {
  try {
    observer = new PerformanceObserver((list) => {
      for (const entry of list.getEntries()) if (entry.duration >= 50) diag('longtask', `${Math.round(entry.duration)}ms`)
    })
    observer.observe({ entryTypes: ['longtask'] })
  } catch {
    // Browser without longtask support: the other diagnostics still work.
    observer = null
  }
}

function startTimer() {
  if (sender && timer === undefined) timer = window.setInterval(flush, 1000)
}

/** Starts the once-a-second flush (and one on pagehide). Safe to call more than once. */
export function startDiag(send: (lines: string[]) => Promise<unknown>) {
  if (sender) return
  sender = send
  if (enabled) startTimer()
  window.addEventListener('pagehide', () => {
    if (enabled) flush()
  })
}

/** Owner switch: off = no lines, no timer, no observer, empty buffer; on = everything restarts. */
export function setDiagEnabled(on: boolean) {
  if (on === enabled) return
  enabled = on
  if (on) {
    startTimer()
    observeLongTasks()
    return
  }
  buffer.length = 0
  dropped = 0
  if (timer !== undefined) window.clearInterval(timer)
  timer = undefined
  observer?.disconnect()
  observer = null
}

try {
  // Test hook: a read-only copy of what is buffered (the mock host never flushes).
  Object.defineProperty(window, '__clipDiag', { get: () => buffer.slice() })
} catch {
  // Already defined (HMR reload): the existing hook is fine.
}
observeLongTasks()
