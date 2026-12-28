import { makeClips, MOCK_TABS, mockThumb } from './data'
import { tableShape, takeTopTableRows } from './tsvTable'
import { REAL_CLIPS } from './realClips'
import { EXCEL_CLIPS } from './excelClips'
import { LINK_CLIPS, mockLinksOf } from './linkClips'
import { toSettings, type ClipBody, type ClipItem, type Host, type HostEvent, type HostTab, type ItemsQuery, type SearchResult, type SettingsPatch } from './host'
import { LANGUAGES } from './TagPicker'

/**
 * Mock-only tag ids. The real host classifies in Core\ClipTags.cs; the page never
 * derives a tag from text, so the fixture states them explicitly.
 */
const MOCK_TAGS: Record<number, string[]> = {
  0: ['link'],
  2: ['spreadsheet'],
  3: ['files'],
  4: ['image', 'spreadsheet'],
  9: ['image', 'files', 'spreadsheet'], // exercises the 2 + "+N" fold
}

/** The vocabulary a `tag:` query may name; anything else is searched as text. Mirrors Core\ClipSearch.TryCanonical. */
const KNOWN_TAGS = new Set([
  'image', 'files', 'spreadsheet', 'link', 'email', 'path', 'color', 'number',
  'json', 'html', 'sql', 'xml', 'javascript', 'typescript', 'python', 'csharp',
  'rust', 'php', 'go', 'java', 'shell',
])

/**
 * A ChatGPT/Edge dark-mode capture, exactly the shape the owner reported: the block carries
 * `color` + `background-color` on the block element (not a span). A row renders FOREGROUND only
 * (S0-HANDOFF §3), so no row may paint that near-black band. Served at `?mock=darkband`.
 */
const DARK_BAND_HTML =
  '<h2 style="color: rgb(253, 251, 247); background-color: rgb(3, 6, 7)">Hour formats</h2>' +
  '<ul style="color: rgb(236, 236, 241); background-color: rgb(0, 0, 0)">' +
  '<li style="color: rgb(236, 236, 241); background-color: rgb(0, 0, 0)">H — 24-hour format without leading zero</li>' +
  '<li style="color: rgb(236, 236, 241); background-color: rgb(0, 0, 0)">HH — 24-hour format with leading zero</li>' +
  '</ul>'

const PICTURE_PNG = 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=='

/** Text with a picture in the middle, the way a Word email copy reaches the editor. `?mock=picture`. */
const PICTURE_CLIP: ClipItem = {
  id: 1,
  kind: 'rich',
  app: 'WINWORD',
  title: 'Email with a picture',
  time: '2026-12-08T12:00:00.000',
  pinned: false,
  tabId: null,
  text: 'Hello before the picture.\nHello after the picture.',
  hasImage: false,
  hasHtml: true,
  hasRtf: false,
  formats: ['HTML Format', 'Text'],
  tags: [],
  truncated: false,
  remainingChars: 0,
  sizeBytes: 400,
}
const PICTURE_HTML =
  '<p>Hello before the picture.</p><img src="' + PICTURE_PNG + '" alt="red pixel"><p>Hello after the picture.</p>'

const DARK_BAND_CLIP: ClipItem = {
  id: 1,
  kind: 'rich',
  app: 'msedge',
  title: 'ChatGPT: Chat, Work, Create & Code with AI - Personal - Microsoft Edge',
  time: new Date(Date.UTC(2026, 10, 28, 10, 36)).toISOString(),
  pinned: false,
  tabId: null,
  text: 'Hour formats\nH — 24-hour format without leading zero\nHH — 24-hour format with leading zero',
  hasImage: false,
  hasHtml: true,
  hasRtf: false,
  formats: ['HTML Format', 'Text'],
  tags: [],
  truncated: false,
  remainingChars: 0,
  sizeBytes: 2476,
}

/**
 * Cell text with no HTML beside it: what a TSV copy from a terminal or editor looks like, and what a
 * spreadsheet copy becomes when its HTML blob was over the clip budget. Served at `?mock=tsv`.
 * The second clip is ragged on purpose (tab-indented code), so the shape rule can be seen to say no.
 */
const TSV_ONLY_CLIPS: ClipItem[] = [
  {
    id: 401,
    kind: 'text',
    app: 'EXCEL',
    title: 'TSV only — rectangular',
    time: '2026-11-28T12:00:00.000',
    pinned: false,
    tabId: null,
    text: 'Month\tAmount\tRemarks\r\nJan\t1,200\tPaid\r\nFeb\t\tUnpaid\r\n',
    hasImage: false,
    hasHtml: false,
    hasRtf: false,
    formats: ['UnicodeText', 'Text'],
    tags: [],
    truncated: false,
    remainingChars: 0,
    sizeBytes: 60,
  },
  {
    id: 402,
    kind: 'text',
    app: 'WindowsTerminal',
    title: 'Indented code, not a grid',
    time: '2026-11-28T11:59:00.000',
    pinned: false,
    tabId: null,
    text: '\tif (ready) {\r\n\t\trun()\r\n\t}\r\n',
    hasImage: false,
    hasHtml: false,
    hasRtf: false,
    formats: ['UnicodeText'],
    tags: [],
    truncated: false,
    remainingChars: 0,
    sizeBytes: 32,
  },
]

/** Deterministic 1,000-clip fixture for `npm run dev` and screenshots. Never used in WebView2. */
export function createMockHost(): Host {
  // `?mock=real` serves the owner's six real captures (rich HTML, RTF-only, files, image);
  // `?mock=darkband` serves one dark-source ChatGPT capture (row must drop its background);
  // `?mock=excel` serves two real Excel captures (class-based fills, borders, ######## in a narrow cell);
  // `?mock=tsv` serves cell text with NO HTML (a grid and a tab-indented code block);
  // `?mock=links` serves rich clips with hyperlinks (one, five with a repeat, none);
  // `?mock=1` is the 1,000-row fixture the virtualiser and keyboard checks use;
  // `?mock=1000` keeps every row in the All tab, for the 1,000-row render measurement.
  const params = new URLSearchParams(window.location.search)
  const real = params.get('mock') === 'real'
  const darkBand = params.get('mock') === 'darkband'
  const excel = params.get('mock') === 'excel'
  const tsv = params.get('mock') === 'tsv'
  const links = params.get('mock') === 'links'
  const picture = params.get('mock') === 'picture'
  const flat = params.get('mock') === '1000'
  // `?rich=1` makes every row of the 1,000-row fixture rich: the 10-mounted-rich-row measurement.
  const richAll = params.get('rich') === '1'
  const realBodies = new Map<number, ClipBody>(
    REAL_CLIPS.map((clip) => [
      clip.item.id,
      { text: clip.text, html: clip.html, rtf: clip.rtf, formats: clip.item.formats },
    ]),
  )
  if (excel) {
    for (const clip of EXCEL_CLIPS) {
      realBodies.set(clip.item.id, { text: clip.text, html: clip.html, rtf: null, formats: clip.item.formats })
    }
  }
  if (links) for (const clip of LINK_CLIPS) realBodies.set(clip.item.id, clip.body)
  if (picture) {
    realBodies.set(PICTURE_CLIP.id, {
      text: PICTURE_CLIP.text,
      html: PICTURE_HTML,
      rtf: null,
      formats: PICTURE_CLIP.formats,
    })
  }
  if (darkBand) {
    realBodies.set(DARK_BAND_CLIP.id, {
      text: DARK_BAND_CLIP.text,
      html: DARK_BAND_HTML,
      rtf: null,
      formats: DARK_BAND_CLIP.formats,
    })
  }
  const realThumbs = new Map<number, string>(
    REAL_CLIPS.filter((clip) => clip.thumb).map((clip) => [clip.item.id, clip.thumb as string]),
  )
  let clips: ClipItem[] = links
    ? LINK_CLIPS.map((clip) => clip.item)
    : picture
    ? [PICTURE_CLIP]
    : darkBand
    ? [DARK_BAND_CLIP]
    : tsv
      ? TSV_ONLY_CLIPS
      : excel
        ? EXCEL_CLIPS.map((clip) => clip.item)
        : real
          ? REAL_CLIPS.map((clip) => clip.item)
          : makeClips(1000).map((clip, index) => ({
              ...clip,
              tags: MOCK_TAGS[index] ?? [],
              tabId: flat ? null : clip.tabId,
              hasHtml: richAll ? true : clip.hasHtml,
            }))
  // The bridge has no cancel path; counting calls here proves only mounted rows ask for a body.
  const counter = window as unknown as {
    __mockGetItemCalls?: number
    __mockGetItemIds?: number[]
    __mockGetThumbCalls?: number
    __mockGetThumbIds?: number[]
    __mockHideCalls?: number
    __mockPasteIds?: number[]
    __mockCopiedText?: string
    __mockCopiedImage?: string
    __mockOpenedLinks?: string[]
    /** e2e: how many times the page asked the host to exit. */
    __mockExits?: number
    __mockCopyIds?: number[]
    __mockListTabsCalls?: number
    /** e2e: hold every paste reply this long, like Word keeping the clipboard. */
    __mockPasteDelayMs?: number
    /** e2e: answer paste with this reply instead of the default refusal. */
    __mockPasteReply?: { pasted: boolean; code?: string; onClipboard?: boolean; error?: string }
    /** e2e: hold getItems / search replies this long to observe the loading cues. */
    __mockItemsDelayMs?: number
    __mockSearchDelayMs?: number
    /** e2e: make the next restore of this clip id throw once. */
    __mockRestoreFailOnce?: number
  }
  counter.__mockGetItemCalls = 0
  counter.__mockGetItemIds = []
  counter.__mockGetThumbCalls = 0
  counter.__mockGetThumbIds = []
  counter.__mockHideCalls = 0
  counter.__mockPasteIds = []
  counter.__mockOpenedLinks = []
  counter.__mockExits = 0
  counter.__mockCopyIds = []
  counter.__mockListTabsCalls = 0
  const deleted: { clip: ClipItem; index: number }[] = []
  const listeners = new Set<(event: HostEvent) => void>()
  let tabs: HostTab[] = MOCK_TABS.map((tab) => ({ ...tab }))
  const withCounts = () =>
    tabs.map((tab) => ({ ...tab, count: clips.filter((clip) => clip.tabId === tab.id).length }))
  const mainHistory = () => clips.filter((clip) => clip.tabId === null)

  /** The store's own messages, so the page validates the same fixture names it will see in WebView2. */
  const cleanName = (name: string, exceptId = 0) => {
    const clean = (name ?? '').trim()
    if (clean.length === 0) throw new Error('Enter a tab name.')
    if (clean.length > 24) throw new Error('Tab names are 24 characters at most.')
    if ([...clean].some((char) => char.charCodeAt(0) < 32)) throw new Error('Tab names cannot contain line breaks or other special characters.')
    if (tabs.some((tab) => tab.id !== exceptId && tab.name.toLowerCase() === clean.toLowerCase())) {
      throw new Error('A tab with that name already exists.')
    }
    return clean
  }
  const emit = (event: HostEvent) => {
    for (const listener of listeners) listener(event)
  }

  // Preview-only: `window.dispatchEvent(new Event('clip:mock-captured'))` pushes a capture
  // through the same page path as the real host, so live-capture layout can be checked.
  window.addEventListener('clip:mock-captured', () => {
    const newest = clips.reduce((max, clip) => Math.max(max, clip.id), 0)
    const source = clips.find((clip) => clip.id === 1) ?? clips[0]
    if (!source) return
    const item: ClipItem = {
      ...source,
      id: newest + 1,
      title: 'Mock capture',
      text: 'A fresh capture for the preview.',
      time: new Date().toISOString(),
      tabId: null,
      pinned: false,
    }
    clips = [item, ...clips]
    emit({ event: 'captured', data: item })
  })

  // Preview-only recopy of an existing id (the host's dedupe bump, seen as `captured`).
  window.addEventListener('clip:mock-recapture', (event) => {
    const id = (event as CustomEvent<{ id?: number }>).detail?.id
    const source = clips.find((clip) => clip.id === id)
    if (!source) return
    const item: ClipItem = { ...source, title: `Recaptured · ${source.title}`, time: new Date().toISOString() }
    clips = [item, ...clips.filter((clip) => clip.id !== id)]
    emit({ event: 'captured', data: item })
  })

  // Preview-only event injector, for the skipped / hotkeyFailed toasts.
  window.addEventListener('clip:mock-event', (event) => {
    const detail = (event as CustomEvent<{ event?: string; data?: unknown }>).detail
    if (detail?.event) emit({ event: detail.event, data: detail.data })
  })

  const waitFor = <T,>(value: T, ms = 25) => new Promise<T>((resolve) => window.setTimeout(() => resolve(value), ms))
  const wait = <T,>(value: T) => waitFor(value)
  const theme = new URLSearchParams(window.location.search).get('theme') === 'dark' ? 'dark' : 'light'
  // The mock keeps one settings object so the dialog behaves in a browser exactly as it does in WebView2.
  let settings = toSettings({ theme, themeChoice: theme, timeFormat: '24h', maxItems: 1000, hotkey: 'Alt+V' })
  const mergeSettings = (patch: SettingsPatch): typeof settings => ({
    ...settings,
    ...patch,
    notification: { ...settings.notification, ...(patch.notification ?? {}) },
    theme: patch.theme === 'dark' ? 'dark' : patch.theme === 'light' ? 'light' : settings.theme,
    themeChoice: patch.theme ?? settings.themeChoice,
    timeFormat: patch.timeFormat ?? settings.timeFormat,
  })
  // Preview-only: a tray toggle while Settings is closed (`clip:mock-config`).
  window.addEventListener('clip:mock-config', (event) => {
    const patch = (event as CustomEvent<Partial<SettingsPatch>>).detail
    if (patch) settings = mergeSettings(patch)
  })

  const match = (query: string, tabId: number | null): SearchResult => {
    const tags: string[] = []
    const excludeTags: string[] = []
    const terms: { text: string; negated: boolean }[] = []
    const unknownTags: string[] = []
    const addTag = (name: string, negated: boolean): boolean => {
      // Mirrors Core\ClipSearch.TryCanonical (colour/powershell/bash/sh aliases included).
      const alias =
        name === 'excel' || name === 'sheet' || name === 'xls' || name === 'csv'
          ? 'spreadsheet'
          : name === 'img' || name === 'pic' || name === 'photo' || name === 'screenshot'
            ? 'image'
            : name === 'file' || name === 'attachment'
              ? 'files'
              : name === 'url' || name === 'website'
                ? 'link'
                : name === 'colour'
                  ? 'color'
                  : name === 'powershell' || name === 'bash' || name === 'sh'
                    ? 'shell'
                    : name
      if (!KNOWN_TAGS.has(alias) && alias !== 'code') return false
      ;(negated ? excludeTags : tags).push(alias)
      return true
    }
    for (const token of query.trim().toLowerCase().split(/\s+/)) {
      if (!token) continue
      // A leading '-' negates unless an amount follows ("-1", "-.5"), mirroring Core\ClipSearch.Parse.
      const negated = token.startsWith('-') && token.length > 1 && !/^-\.?\d/.test(token)
      const raw = negated ? token.slice(1) : token
      // The bare prefix is an empty filter (shows all), not a tag named "tag".
      if (raw === 'tag:') {
        continue
      }
      // `tag:image` is the only filter syntax; a bare `image:` is plain text.
      const explicit = /^tag:([a-z0-9-]+)$/.exec(raw)
      if (explicit) {
        if (!addTag(explicit[1], negated)) {
          if (!unknownTags.includes(explicit[1])) unknownTags.push(explicit[1])
          terms.push({ text: raw, negated })
        }
        continue
      }
      terms.push({ text: raw, negated })
    }
    const hasTag = (clip: ClipItem, tag: string) =>
      tag === 'code'
        ? clip.tags.some((t) => LANGUAGES.includes(t))
        : clip.tags.includes(tag)
    const rows = clips.filter((clip) => {
      if (clip.tabId !== tabId) return false
      if (tags.some((tag) => !hasTag(clip, tag))) return false
      if (excludeTags.some((tag) => hasTag(clip, tag))) return false
      return terms.every(({ text, negated }) => {
        const found =
          clip.title.toLowerCase().includes(text) ||
          clip.text.toLowerCase().includes(text) ||
          clip.app.toLowerCase().includes(text) ||
          clip.formats.some((format) => format.toLowerCase().includes(text))
        return found !== negated
      })
    })
    return { total: rows.length, items: rows.slice(0, 500), unknownTags }
  }

  return {
    mode: 'mock',
    init: async () => ({
      counts: {
        clips: mainHistory().filter((clip) => clip.kind !== 'image').length,
        images: mainHistory().filter((clip) => clip.kind === 'image').length,
      },
      tabs: withCounts(),
      config: settings,
      items: mainHistory().slice(0, settings.maxItems),
      name: 'Clip',
      version: '1.0.0',
    }),
    getItems: async ({ tabId = null, offset = 0, limit = 1000, query = '' }: ItemsQuery = {}) => {
      const needle = query.trim().toLowerCase()
      const rows = clips.filter((clip) => {
        if (clip.tabId !== tabId) return false
        if (!needle) return true
        return (
          clip.title.toLowerCase().includes(needle) ||
          clip.text.toLowerCase().includes(needle) ||
          clip.app.toLowerCase().includes(needle)
        )
      })
      return waitFor(rows.slice(offset, offset + Math.min(limit, tabId === null ? settings.maxItems : limit)), counter.__mockItemsDelayMs ?? 25)
    },
    search: async ({ query, tabId = null, limit = 500 }: ItemsQuery & { query: string }) => {
      const result = match(query, tabId)
      return waitFor({ ...result, items: result.items.slice(0, limit) }, counter.__mockSearchDelayMs ?? 25)
    },
    tagCounts: async () => {
      const counts: Record<string, number> = {}
      for (const name of [...KNOWN_TAGS, 'code']) counts[name] = match(`tag:${name}`, null).total
      return waitFor(counts)
    },
    getItem: async (id: number) => {
      counter.__mockGetItemCalls = (counter.__mockGetItemCalls ?? 0) + 1
      counter.__mockGetItemIds?.push(id)
      const body = ((): ClipBody | null => {
        if (real && realBodies.has(id)) return realBodies.get(id) ?? null
        if (darkBand && realBodies.has(id)) return realBodies.get(id) ?? null
        // Saved edits persist HTML like the host store (SaveEditor writes Html):
        // prefer it over the rebuilt preview so markup round-trips through getItem.
        const stored = realBodies.get(id)
        if (stored?.html) return { ...stored }
        const clip = clips.find((entry) => entry.id === id)
        return clip
          ? { text: clip.text, html: clip.hasHtml ? '<p>' + clip.text + '</p>' : null, rtf: null, formats: clip.formats }
          : null
      })()
      // The host adds the addresses from Core\ClipLinks.cs to every body it returns.
      return wait(body && { ...body, links: mockLinksOf(body.html) })
    },
    getItemPreview: async (id: number, maxRows = 500) => {
      const body = realBodies.get(id)
      const clip = clips.find((entry) => entry.id === id)
      const full = body?.text ?? clip?.text ?? ''
      const { rows, cols } = tableShape(full)
      let preview = takeTopTableRows(full, maxRows)
      // mirrors LargeClipPolicy.PreviewChars: 200k-char cap, never splitting a surrogate pair
      if (preview.length > 200_000) {
        const cut = preview.charCodeAt(199_999) >= 0xd800 && preview.charCodeAt(199_999) <= 0xdbff ? 199_999 : 200_000
        preview = preview.slice(0, cut)
      }
      const { rows: previewRows } = tableShape(preview)
      return wait({
        text: preview,
        totalChars: full.length,
        totalRows: rows,
        totalCols: cols,
        previewRows,
        truncated: previewRows < rows || preview.length < full.length,
      })
    },
    getThumb: async (id: number) => {
      counter.__mockGetThumbCalls = (counter.__mockGetThumbCalls ?? 0) + 1
      counter.__mockGetThumbIds?.push(id)
      return wait<string | null>(real ? realThumbs.get(id) ?? null : mockThumb(id))
    },
    // The host writes the stored clip (and its text plane) to the OS clipboard; the preview does the
    // same with the text so copy is real and e2e can read back exactly what a plain paste would get.
    copy: async ({ id }: { id: number }) => {
      counter.__mockCopyIds?.push(id)
      const body = realBodies.get(id)
      const clip = clips.find((entry) => entry.id === id)
      const text = body?.text ?? clip?.text ?? ''
      try {
        await navigator.clipboard.writeText(text)
      } catch {
        // No clipboard permission in this browser: the copy still succeeds, as the host's does.
      }
      return wait(undefined)
    },
    copyImage: async (pngBase64: string) => {
      counter.__mockCopiedImage = pngBase64
      return wait(undefined)
    },
    copyText: async (text: string) => {
      counter.__mockCopiedText = text // e2e reads exactly what was copied
      try {
        await navigator.clipboard.writeText(text)
      } catch {
        // No clipboard permission in this browser: the copy still succeeds, as the host's does.
      }
      return wait(undefined)
    },
    openLink: async (href: string) => {
      counter.__mockOpenedLinks?.push(href)
      return wait(undefined)
    },
    paste: async ({ id }: { id: number }) => {
      counter.__mockPasteIds?.push(id) // e2e reads which clip a paste asked for
      const reply = counter.__mockPasteReply ?? { pasted: false, error: 'Paste is not wired yet' }
      if (counter.__mockPasteDelayMs) await new Promise((resolve) => window.setTimeout(resolve, counter.__mockPasteDelayMs))
      return wait(reply)
    },
    delete: async ({ id, ids }: { id?: number; ids?: number[] }) => {
      const wanted = Array.isArray(ids) && ids.length > 0 ? ids : typeof id === 'number' ? [id] : []
      if (wanted.length === 0) throw new Error('That clip no longer exists.')
      const gone: number[] = []
      for (const target of wanted) {
        const index = clips.findIndex((clip) => clip.id === target)
        if (index < 0) continue
        deleted.push({ clip: clips[index], index })
        clips = clips.filter((clip) => clip.id !== target)
        emit({ event: 'deleted', data: { id: target } })
        gone.push(target)
      }
      if (gone.length === 0) throw new Error('That clip no longer exists.')
      return wait({ deleted: true, deletedIds: gone })
    },
    restore: async ({ id }) => {
      if (counter.__mockRestoreFailOnce === id) {
        counter.__mockRestoreFailOnce = undefined
        throw new Error('The clip could not be restored.')
      }
      const index = deleted.findIndex((entry) => entry.clip.id === id)
      if (index < 0) throw new Error('Nothing to restore')
      const [{ clip, index: at }] = deleted.splice(index, 1)
      clips = [...clips.slice(0, at), clip, ...clips.slice(at)]
      return wait(undefined)
    },
    togglePin: async ({ id }) => {
      const clip = clips.find((entry) => entry.id === id)
      if (!clip) throw new Error('That clip no longer exists.')
      clips = clips.map((entry) => (entry.id === id ? { ...entry, pinned: !entry.pinned } : entry))
      return wait(undefined)
    },
    moveToTab: async ({ id, tabId }) => {
      clips = clips.map((entry) => (entry.id === id ? { ...entry, tabId } : entry))
      return wait(undefined)
    },
    listTabs: async () => {
      counter.__mockListTabsCalls = (counter.__mockListTabsCalls ?? 0) + 1
      return wait({ tabs: withCounts(), pinnedTabId: tabs.find((tab) => tab.kind === 'pinned')?.id ?? 0 })
    },
    createTab: async ({ name }) => {
      const clean = cleanName(name)
      const tab: HostTab = { id: Math.max(0, ...tabs.map((entry) => entry.id)) + 1, name: clean, kind: 'custom', count: 0 }
      tabs = [...tabs, tab]
      return wait(tab)
    },
    renameTab: async ({ id, name }) => {
      const tab = tabs.find((entry) => entry.id === id)
      if (!tab) throw new Error('That tab no longer exists.')
      if (tab.kind === 'pinned') throw new Error('The Pinned tab cannot be renamed.')
      const clean = cleanName(name, id)
      tabs = tabs.map((entry) => (entry.id === id ? { ...entry, name: clean } : entry))
      return wait(undefined)
    },
    deleteTab: async ({ id }) => {
      const tab = tabs.find((entry) => entry.id === id)
      if (!tab) throw new Error('That tab no longer exists.')
      if (tab.kind === 'pinned') throw new Error('The Pinned tab cannot be deleted.')
      const purged = clips.filter((clip) => clip.tabId === id).length
      clips = clips.filter((clip) => clip.tabId !== id)
      tabs = tabs.filter((entry) => entry.id !== id)
      return wait({ deleted: true, deletedClips: purged, movedToHistory: 0 })
    },
    reorderTabs: async ({ order }: { order: number[] }) => {
      const customs = tabs.filter((tab) => tab.kind === 'custom')
      const byId = new Map(customs.map((tab) => [tab.id, tab]))
      const next = order.filter((id) => byId.has(id)).map((id) => byId.get(id)!)
      for (const tab of customs) if (!next.includes(tab)) next.push(tab)
      tabs = [...tabs.filter((tab) => tab.kind !== 'custom'), ...next]
      return wait(undefined)
    },
    hide: async () => {
      counter.__mockHideCalls = (counter.__mockHideCalls ?? 0) + 1
      await wait(undefined)
    },

    // The mock has no native toast: it only has to answer the shape the page expects.
    previewNotification: async () => {
      await wait(undefined)
      return { shown: true }
    },
    // Preview-only: the fixture writes nothing. It answers the same shape as the host so the
    // toast path can be seen in a browser; the real file is only ever written by Clip.Host.
    exportClip: async ({ id, format }) => {
      const clip = clips.find((entry) => entry.id === id)
      if (!clip) throw new Error('That clip no longer exists.')
      if (clip.kind === 'files') throw new Error('A list of files cannot be exported.')
      const ext =
        format !== 'auto'
          ? format
          : clip.hasImage
            ? 'png'
            : clip.tags.includes('spreadsheet')
              ? 'csv'
              : 'txt'
      const name = clip.title.replace(/[\\/:*?"<>|]/g, ' ').trim() || 'Clip'
      return wait({ saved: true, path: `C:\\Users\\Owner\\Documents\\${name}.${ext}` })
    },
    openInApp: async ({ id }) => {
      const clip = clips.find((entry) => entry.id === id)
      if (!clip) throw new Error('That clip no longer exists.')
      // Preview-only: a blob in a new tab stands in for the OS default app.
      const thumb = real ? realThumbs.get(id) ?? null : mockThumb(id)
      const url =
        clip.hasImage && thumb
          ? thumb
          : URL.createObjectURL(new Blob([clip.text], { type: 'text/plain;charset=utf-8' }))
      window.open(url, '_blank', 'noopener')
      return wait({ launched: true })
    },
    saveConfig: async (patch: SettingsPatch) => {
      const next = mergeSettings(patch)
      // Either global chord can conflict, like the host: the losing chord keeps its working binding.
      const nextPlain = patch.hotkeyPlain ?? settings.hotkeyPlain
      if (patch.hotkey && patch.hotkey.toUpperCase() === nextPlain.toUpperCase()) {
        return wait({ config: settings, hotkeyError: `${patch.hotkey} is already used by another app, so Clip kept ${settings.hotkey}. Choose a different shortcut.` })
      }
      if (patch.hotkeyPlain && patch.hotkeyPlain.toUpperCase() === (patch.hotkey ?? settings.hotkey).toUpperCase()) {
        return wait({ config: settings, hotkeyError: `${patch.hotkeyPlain} is already used by another app, so Clip kept ${settings.hotkeyPlain}. Choose a different shortcut.` })
      }
      settings = next
      return wait({ config: settings, hotkeyError: null })
    },
    // The mock has no Startup folder: it reports the value it was given, nothing live to re-read.
    getConfig: async () => wait(settings),
    saveEditor: async ({ id, html, text }) => {
      const clip = clips.find((entry) => entry.id === id)
      if (!clip) return wait({ saved: false, error: 'That clip no longer exists.' })
      if (!html.trim()) return wait({ saved: false, error: 'The editor is empty, so nothing was saved.' })
      if (/<script/i.test(html)) return wait({ saved: false, error: 'Clip cannot save content that contains a script.' })
      // Mirror the host store: every save persists the full HTML body (RTF is
      // dropped on edit), so reopen loads what was saved, not a rebuilt preview.
      realBodies.set(id, { text, html, rtf: null, formats: [] })
      // Same rule as the host's SaveEditor: a saved grid keeps spreadsheet-ness via the kind.
      // An image save stores the words only and stays an image, even when the read looks like a table.
      const isGrid = clip.kind !== 'image' && text.includes('\t') && /<table/i.test(html)
      const kind = isGrid ? 'sheet' : clip.kind === 'files' ? 'text' : clip.kind
      clips = clips.map((entry) =>
        entry.id === id
          ? {
              ...entry,
              kind,
              text: text.slice(0, 1200),
              hasHtml: kind !== 'image',
              hasRtf: false,
              formats: [],
              tags: kind === 'image' ? ['image'] : isGrid ? ['spreadsheet'] : [],
            }
          : entry,
      )
      const dto = clips.find((entry) => entry.id === id)!
      emit({ event: 'edited', data: dto })
      return wait({ saved: true, htmlLength: html.length + 200 })
    },
    reOcr: async ({ id }) => {
      const clip = clips.find((entry) => entry.id === id)
      if (!clip || (clip.kind !== 'image' && !clip.hasImage)) throw new Error('Only image clips have text to read.')
      // The mock has no Windows OCR. A fixed read stands in, and it is NOT written:
      // Save clip is what stores the words. An empty stored body still re-reads.
      const text = 'OCR-RESCAN'
      return wait({ text, words: 1 })
    },
    clearHistory: async () => {
      clips = clips.filter((clip) => clip.tabId !== null)
      emit({ event: 'cleared', data: {} })
      return wait(undefined)
    },
    // Same numbers as init's counts, without scanning the history.
    counts: async () => wait({
      clips: mainHistory().filter((clip) => clip.kind !== 'image').length,
      images: mainHistory().filter((clip) => clip.kind === 'image').length,
    }),
    // The mock has no files: a fixed plausible readout for the Settings preview.
    storageUsage: async () => wait({ bytes: 12582912, limit: 1073741824 }),
    openDataFolder: async () => wait(undefined),
    exitApp: async () => {
      counter.__mockExits = (counter.__mockExits ?? 0) + 1
      return wait(undefined)
    },
    log: async () => {},
    onEvent: (listener) => {
      listeners.add(listener)
      return () => {
        listeners.delete(listener)
      }
    },
  }
}
