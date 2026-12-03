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

/** performance.now() of the last hidden->visible change: rAF never runs while hidden. */
let shownAt = 0

/**
 * Time from this call to just after the next paint (rAF, then a task after it), as "12ms". When the
 * window was hidden in between, the wait is hidden time, not paint time: it reports "12ms after show".
 */
export function afterPaint(cb: (painted: string) => void) {
  if (!enabled) return
  try {
    const t0 = performance.now()
    requestAnimationFrame(() => {
      const channel = new MessageChannel()
      channel.port1.onmessage = () => {
        channel.port1.close()
        cb(shownAt > t0 ? `${elapsed(shownAt)}ms after show` : `${elapsed(t0)}ms`)
      }
      channel.port2.postMessage(0)
    })
  } catch {
    // No rAF/MessageChannel: the painted line is simply not logged.
  }
}

/** One line per visibility change; focus/blur, which flap 3-5 times per show, as one counted line per burst. */
function watchWindow() {
  let visibility = document.visibilityState
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === visibility) return
    visibility = document.visibilityState
    if (visibility === 'visible') shownAt = performance.now()
    diag('visibility', visibility)
  })
  let burst: { n: number; t0: number; t1: number; last: string; timer: number } | null = null
  const note = (event: Event) => {
    if (!enabled) return
    const now = performance.now()
    burst ??= { n: 0, t0: now, t1: now, last: '', timer: 0 }
    const b = burst
    b.n++
    b.t1 = now
    b.last = event.type
    window.clearTimeout(b.timer)
    b.timer = window.setTimeout(() => {
      burst = null
      diag('window', `focus/blur x${b.n} in ${Math.round(b.t1 - b.t0)}ms last=${b.last}`)
    }, 300)
  }
  window.addEventListener('focus', note)
  window.addEventListener('blur', note)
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
watchWindow()
