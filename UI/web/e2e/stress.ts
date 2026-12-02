import type { Page } from '@playwright/test'

/**
 * Owner-scale fixture for the perf spec, WITHOUT touching src/mock.ts: a fake WebView2 bridge is
 * installed before the page boots, so the page runs its real WebViewHost code path against
 * ~1000 Excel tables (500-25,000 rows x 10/50/100 columns), 200 of them with full Excel HTML, plus
 * 1000 photos. Bodies are generated lazily per request (25,000 x 100 cells never exist in memory)
 * and every page reply is a cached JSON string, like the real bridge, so the page pays the parse.
 *
 * Counters land on `window.__stress` so a spec can prove what a row asked the host for.
 */
export interface StressCounters {
  /** getItem on a table the row must never load whole (> 50k chars). */
  bigBodies: number
  /** getItem on a medium Excel table (full HTML, <= 50k chars). */
  mediumBodies: number
  getItemPreview: number
  getThumb: number
  /** Full-resolution image reads: image rows must never ask. */
  getImage: number
}

/** Runs inside the page before any script (`page.addInitScript`): must be self-contained. */
function bridge(): void {
  const TABLES = 1000
  const IMAGES = 1000
  const ROWS = [500, 2000, 8000, 25000]
  const COLS = [10, 50, 100]
  const CELL = 8 // average chars per cell incl. tab
  const NOW = Date.UTC(2026, 11, 2, 12, 0)

  const shapeOf = (i: number) => ({ rows: ROWS[i % ROWS.length], cols: COLS[Math.floor(i / ROWS.length) % COLS.length] })
  /** Every fifth table is a medium Excel copy with full HTML (<= 50k chars, a few thousand cells). */
  const isMedium = (i: number) => i % 5 === 0
  const mediumRows = (i: number) => 120 + (i % 7) * 20
  const cell = (r: number, c: number) => (c === 0 ? `Item ${r}` : c % 3 === 0 ? `${(r * 7919 + c * 104729) % 100000}.${(r + c) % 100}` : `v${r}-${c}`)
  const tsv = (rows: number, cols: number, take: number) => {
    const out: string[] = []
    for (let r = 0; r < Math.min(rows, take); r++) {
      const line: string[] = []
      for (let c = 0; c < cols; c++) line.push(r === 0 ? `Col ${c}` : cell(r, c))
      out.push(line.join('\t'))
    }
    return out.join('\r\n') + '\r\n'
  }
  const excelHtml = (rows: number, cols: number) => {
    const head =
      '<html xmlns:x="urn:schemas-microsoft-com:office:excel"><head><meta name=ProgId content=Excel.Sheet>' +
      '<style><!--table{mso-displayed-decimal-separator:"\\.";}.xl65{padding:0px;mso-ignore:padding;color:black;font-size:11.0pt;font-family:Calibri;border:.5pt solid #BFBFBF;}' +
      '.xl66{background:#DDEBF7;font-weight:700;color:black;font-size:11.0pt;font-family:Calibri;border:.5pt solid #BFBFBF;}' +
      '.xl67{background:#FFF2CC;color:#C00000;font-size:11.0pt;font-family:Calibri;border:.5pt solid #BFBFBF;text-align:right;}--></style></head><body><!--StartFragment--><table border=0 cellpadding=0 cellspacing=0 width=' +
      cols * 64 +
      '>'
    const colTags = Array.from({ length: cols }, (_, c) => `<col width=${64 + (c % 4) * 16} style="width:48pt">`).join('')
    const body: string[] = []
    for (let r = 0; r < rows; r++) {
      const cells: string[] = []
      for (let c = 0; c < cols; c++) {
        const cls = r === 0 ? 'xl66' : c % 3 === 0 ? 'xl67' : 'xl65'
        cells.push(`<td class=${cls} style="border-top:none">${r === 0 ? `Col ${c}` : cell(r, c)}</td>`)
      }
      body.push(`<tr height=20 style="height:15.0pt">${cells.join('')}</tr>`)
    }
    return head + colTags + body.join('') + '</table><!--EndFragment--></body></html>'
  }

  const item = (id: number, kind: 'text' | 'rich' | 'image', tabId: number | null, minutes: number) => {
    const base = {
      id, kind, tabId, pinned: tabId === 1, time: new Date(NOW - minutes * 60000).toISOString(), formats: ['Text'], tags: [] as string[],
      hasImage: false, hasHtml: false, hasRtf: false, truncated: false, remainingChars: 0, sizeBytes: 0, app: 'EXCEL', title: `Book ${id} - Excel`, text: '',
    }
    if (kind === 'image') {
      return { ...base, app: 'SnippingTool', title: `Photo ${id}.png`, hasImage: true, tags: ['image'], text: `Text read from photo ${id}`, sizeBytes: 2_400_000, formats: ['PNG'] }
    }
    const i = id - 1
    const { rows, cols } = isMedium(i) ? { rows: mediumRows(i), cols: 10 } : shapeOf(i)
    const total = rows * cols * CELL
    const text = tsv(rows, cols, 3).slice(0, 1200)
    return {
      ...base, kind: isMedium(i) ? ('rich' as const) : ('text' as const), hasHtml: isMedium(i), tags: ['spreadsheet'], text,
      truncated: total > text.length, remainingChars: Math.max(0, total - text.length), sizeBytes: total * (isMedium(i) ? 6 : 1),
    }
  }

  // ids: 1..1000 Inbox tables (newest), 1001..1200 Work tab, 1201..1250 Pinned tab, 2001..3000 photos (older).
  const all: ReturnType<typeof item>[] = []
  for (let id = 1; id <= TABLES; id++) all.push(item(id, 'text', null, id))
  for (let id = 1001; id <= 1200; id++) all.push(item(id, 'text', 2, id))
  for (let id = 1201; id <= 1250; id++) all.push(item(id, 'text', 1, id))
  for (let id = 2001; id <= 2000 + IMAGES; id++) all.push(item(id, 'image', null, id))
  const byId = new Map(all.map((entry) => [entry.id, entry]))
  const tabs = () => [
    { id: 1, name: 'Pinned', kind: 'builtin', count: 50 },
    { id: 2, name: 'Work', kind: 'custom', count: 200 },
  ]

  const counters: StressCounters = { bigBodies: 0, mediumBodies: 0, getItemPreview: 0, getThumb: 0, getImage: 0 }
  ;(window as unknown as { __stress: StressCounters }).__stress = counters

  const config = { theme: 'light', themeChoice: 'light', timeFormat: '24h', maxItems: 1000, previewLines: 10, showImagesInAll: false, uiZoom: 100, hotkey: 'Alt+V', hotkeyPlain: 'Ctrl+Shift+V' }
  const pageOf = (tabId: number | null, offset: number, limit: number, query: string) => {
    const q = query.trim().toLowerCase()
    const rows = all.filter((entry) => entry.tabId === tabId && (!q || (q === 'tag:image' ? entry.hasImage : entry.title.toLowerCase().includes(q) || entry.text.toLowerCase().includes(q))))
    return { total: rows.length, items: rows.slice(offset, offset + limit), unknownTags: [] as string[] }
  }
  const thumb = (id: number) => {
    const canvas = document.createElement('canvas')
    canvas.width = 96
    canvas.height = 72
    const ctx = canvas.getContext('2d')!
    ctx.fillStyle = `hsl(${(id * 37) % 360} 60% 55%)`
    ctx.fillRect(0, 0, 96, 72)
    ctx.fillStyle = '#fff'
    ctx.fillRect(10 + (id % 40), 14, 30, 30)
    return canvas.toDataURL('image/png').split(',')[1]
  }

  const cache = new Map<string, string>()
  const answer = (method: string, p: Record<string, number | string | null>): unknown => {
    switch (method) {
      case 'init': return { counts: { clips: TABLES, images: IMAGES, all: TABLES + IMAGES }, tabs: tabs(), config, items: pageOf(null, 0, 1000, '').items }
      case 'getItems': return pageOf((p.tabId as number | null) ?? null, Number(p.offset ?? 0), Number(p.limit ?? 1000), String(p.query ?? ''))
      case 'search': return pageOf((p.tabId as number | null) ?? null, Number(p.offset ?? 0), Number(p.limit ?? 500), String(p.query ?? ''))
      case 'listTabs': return { tabs: tabs(), pinnedTabId: 1 }
      case 'counts': return { clips: TABLES, images: IMAGES, all: TABLES + IMAGES }
      case 'getConfig': return config
      case 'getThumb': counters.getThumb++; return thumb(Number(p.id))
      case 'getImage': counters.getImage++; return thumb(Number(p.id))
      case 'getItem': {
        const id = Number(p.id)
        const i = id - 1
        if (!byId.has(id) || !isMedium(i)) { counters.bigBodies++; return { text: tsv(500, 10, 500), html: null, rtf: null, formats: ['Text'] } }
        counters.mediumBodies++
        const rows = mediumRows(i)
        return { text: tsv(rows, 10, rows), html: excelHtml(rows, 10), rtf: null, formats: ['HTML Format', 'Text'] }
      }
      case 'getItemPreview': {
        counters.getItemPreview++
        const id = Number(p.id)
        const { rows, cols } = shapeOf(id - 1)
        const maxRows = Number(p.maxRows ?? 50)
        const text = tsv(rows, cols, maxRows)
        return { text, totalChars: rows * cols * CELL, totalRows: rows, totalCols: cols, previewRows: Math.min(rows, maxRows), truncated: rows > maxRows }
      }
      default: return null
    }
  }

  const listeners = new Set<(event: { data: unknown }) => void>()
  const webview = {
    postMessage(message: { id: number; method: string; params?: Record<string, number | string | null> }) {
      const params = message.params ?? {}
      const cacheable = message.method === 'init' || message.method === 'getItems' || message.method === 'search'
      const key = `${message.method}:${JSON.stringify(params)}`
      window.setTimeout(() => {
        let reply = cacheable ? cache.get(key) : undefined
        if (reply === undefined) {
          reply = JSON.stringify({ result: answer(message.method, params) })
          if (cacheable) cache.set(key, reply)
        }
        // The real bridge posts a JSON string; the page parses it. The id is spliced in so the cached body is reused.
        const text = `{"id":${message.id},"ok":true,${reply.slice(1)}`
        for (const listener of listeners) listener({ data: text })
      }, 3)
    },
    addEventListener(_type: string, handler: (event: { data: unknown }) => void) { listeners.add(handler) },
    removeEventListener(_type: string, handler: (event: { data: unknown }) => void) { listeners.delete(handler) },
  }
  ;(window as unknown as { chrome: unknown }).chrome = { webview }
}

/** Key / tab latency probes: input timestamp -> the paint that follows the page's response to it. */
function probes(): void {
  const w = window as unknown as { __keyMs: number[]; __tabMs: number | null; __tabFirst: string | null }
  w.__keyMs = []
  w.__tabMs = null
  w.__tabFirst = null
  const afterPaint = (done: () => void) =>
    requestAnimationFrame(() => {
      const channel = new MessageChannel()
      channel.port1.onmessage = done
      channel.port2.postMessage(0)
    })
  document.addEventListener(
    'keydown',
    (event) => {
      if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return
      const t0 = event.timeStamp
      // React 19 flushes a discrete event's updates before the next frame; the post-rAF message runs after that frame's paint.
      afterPaint(() => w.__keyMs.push(performance.now() - t0))
    },
    true,
  )
  document.addEventListener(
    'pointerdown',
    (event) => {
      if (!(event.target as HTMLElement).closest?.('[role="tab"]')) return
      const t0 = event.timeStamp
      const first = () => document.querySelector('.list [role="option"]')?.getAttribute('data-id') ?? null
      const before = first()
      w.__tabMs = null
      const observer = new MutationObserver(() => {
        const now = first()
        if (!now || now === before) return
        observer.disconnect()
        afterPaint(() => { w.__tabMs = performance.now() - t0 })
      })
      observer.observe(document.body, { childList: true, subtree: true })
      window.setTimeout(() => observer.disconnect(), 5000)
    },
    true,
  )
}

export async function installStress(page: Page): Promise<void> {
  await page.addInitScript(bridge)
}

/** Install the latency probes once the page is up (they hook document-level listeners). */
export async function installProbes(page: Page): Promise<void> {
  await page.evaluate(probes)
}

export const percentile = (values: number[], p: number): number => {
  const sorted = [...values].sort((a, b) => a - b)
  return sorted[Math.min(sorted.length - 1, Math.ceil((p / 100) * sorted.length) - 1)] ?? 0
}
