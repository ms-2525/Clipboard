import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import clsx from 'clsx'
import * as Tooltip from '@radix-ui/react-tooltip'
import { ClipList, type ClipListHandle } from './ClipList'
import { DeleteConfirm } from './DeleteConfirm'
import { EditorOverlay } from './EditorOverlay'
import { MovePicker, moveTargets } from './MoveToTab'
import { RowMenu } from './RowMenu'
import { ClipInfo, StorageNotice } from './ClipInfo'
import { SettingsDialog } from './SettingsDialog'
import { TagPicker, canonicalTag, clearTagTokens, tagToken, TAG_ALIASES, TAG_VOCAB } from './TagPicker'
import { TabStrip, type StripTab } from './TabStrip'
import { createHost, messageOf, toSettings, type ClipItem, type HostSettings, type HostTab, type InitResult, type SaveConfigResult, type SearchResult, type SettingsPatch } from './host'
import { useClipboardKeys } from './useClipboardKeys'
import { Keycaps, SHORTCUTS } from './shortcuts'
import { afterPaint, diag, elapsed, setDiagEnabled } from './diag'
import { stopDialogEscape } from './useDialogBehaviour'
import { forgetBody, noteSearchTyping, peekLinks } from './rich'
import { isTableText } from './tsvTable'
import type { TimeFormat } from './format'
import {
  IconCheck,
  IconClose,
  IconEmptyStack,
  IconMoon,
  IconSearch,
  IconSettings,
  IconSun,
  IconWarning,
  LogoGlyph,
} from './icons'

const params = new URLSearchParams(window.location.search)

/** The first paint's theme: the mock's query wins, then the last resolved theme, then Windows. */
function bootTheme(preview: boolean): 'light' | 'dark' {
  if (preview && params.get('theme') === 'dark') return 'dark'
  if (preview && params.get('theme') === 'light') return 'light'
  try {
    const saved = window.localStorage.getItem('clip-theme')
    if (saved === 'dark' || saved === 'light') return saved
  } catch {
    // Storage can be disabled; Windows' preference is still a good first guess.
  }
  return window.matchMedia?.('(prefers-color-scheme: dark)')?.matches ? 'dark' : 'light'
}

interface Toast {
  id: number
  title: string
  sub: string
  error: boolean
  /** Full text for the native tooltip (an export's absolute path does not fit the toast). */
  hint?: string
}

const TOAST_MS = 2600

/** One toast: auto-dismisses after TOAST_MS, pausing while hovered or holding keyboard focus. */
function ToastView({ toast, onDismiss }: { toast: Toast; onDismiss: (id: number) => void }) {
  const [hovered, setHovered] = useState(false)
  const [focused, setFocused] = useState(false)
  const remaining = useRef(TOAST_MS)
  useEffect(() => {
    if (hovered || focused) return
    const started = performance.now()
    const timer = window.setTimeout(() => onDismiss(toast.id), remaining.current)
    return () => {
      window.clearTimeout(timer)
      remaining.current = Math.max(0, remaining.current - (performance.now() - started))
    }
  }, [focused, hovered, onDismiss, toast.id])
  return (
    <div
      className={clsx('toast', toast.error && 'error')}
      role={toast.error ? 'alert' : undefined}
      title={toast.hint || undefined}
      onMouseEnter={() => setHovered(true)}
      onMouseLeave={() => setHovered(false)}
      onFocus={() => setFocused(true)}
      onBlur={(event) => {
        if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setFocused(false)
      }}
    >
      <span className="ok">{toast.error ? <IconWarning /> : <IconCheck />}</span>
      <div className="grow">
        <div className="toast-title">{toast.title}</div>
        <div className="toast-sub">{toast.sub}</div>
      </div>
      <button
        className="icon-btn ghost"
        // 20 px: WCAG 2.5.8 passes via the spacing exception (toast padding
        // clears the 24 px circle). Enlarge if the toast layout densifies.
        style={{ width: 20, height: 20 }}
        onClick={() => onDismiss(toast.id)}
        aria-label="Dismiss notification"
      >
        <IconClose />
      </button>
    </div>
  )
}

/** Formats the host accepts for this clip; a file list has none, because the host refuses it. */
function exportOptions(clip: ClipItem | null): { format: string; label: string }[] {
  if (!clip || clip.kind === 'files') return []
  if (clip.hasImage) return [{ format: 'png', label: 'PNG (.png)' }]
  if (clip.tags.includes('spreadsheet')) return [{ format: 'csv', label: 'CSV (.csv)' }]
  const options = [
    { format: 'txt', label: 'Text (.txt)' },
    { format: 'md', label: 'Markdown (.md)' },
  ]
  // A Google Sheets copy (or an Excel range too large for its formats) is kind "text"; its
  // tabular body can still save as CSV, so offer it explicitly. The preview is enough to tell.
  if (isTableText(clip.text)) options.push({ format: 'csv', label: 'CSV (.csv)' })
  return options
}

/** The one Export action's format: a tabular clip's grid saves as CSV, else the host's auto. */
function exportFormat(clip: ClipItem): string {
  return exportOptions(clip).some((option) => option.format === 'csv') ? 'csv' : 'auto'
}

/** The last search answer, kept while the next one is pending so the rows never flash blank. */
interface SearchView extends SearchResult {
  query: string
}

/** How many clips the Inbox tab can show; the host's richer `all` wins over the raw clips/images pair. */
function allCountOf(init: InitResult): number {
  const counts = init.counts
  if (typeof counts.all === 'number') return counts.all
  if (typeof counts.clips === 'number' || typeof counts.images === 'number') return (counts.clips ?? 0) + (counts.images ?? 0)
  return init.items?.length ?? 0
}

/** The host's "a paste is already running" refusal (Host\ClipHost.Actions.cs replies pasted=false, code="busy"). */
const isPasteBusy = (code: string | undefined) => code === 'busy'
/** The virtual Images tab's id; never a DB tab id (the store starts at 1). */
const IMAGES_TAB = -1

/** Cache slot for a tab's last-known unfiltered rows: Inbox is `all`, customs/pinned by id. */
const cacheKeyOf = (tabId: number | null) => (tabId == null ? 'all' : `tab:${tabId}`)

/** Local calendar day of a row's time: the boundary Ctrl+Up/Down walks. */
const dayKey = (time: string) => {
  const date = new Date(time)
  return Number.isNaN(date.getTime()) ? '' : `${date.getFullYear()}-${date.getMonth()}-${date.getDate()}`
}

/** Indices where a new day starts; the rows are newest first. */
function sectionStarts(rows: ClipItem[]): number[] {
  const starts: number[] = []
  let previous = ''
  rows.forEach((row, index) => {
    const key = dayKey(row.time)
    if (index === 0 || key !== previous) starts.push(index)
    previous = key
  })
  return starts
}

/** A re-copied clip keeps its id; the store moves it to the top, so the row must move too. */
function moveToTop(rows: ClipItem[], item: ClipItem): ClipItem[] {
  const at = rows.findIndex((row) => row.id === item.id)
  // A reorder notification may carry only the id; a full row carries a time and every field.
  const merged = at >= 0 ? (item.time ? { ...rows[at], ...item } : rows[at]) : item.time ? item : null
  if (!merged) return rows
  if (at < 0) return [merged, ...rows]
  if (at === 0) return [merged, ...rows.slice(1)]
  return [merged, ...rows.slice(0, at), ...rows.slice(at + 1)]
}

export default function App() {
  const [host] = useState(createHost)
  const previewUi = host.mode === 'mock'

  const [theme, setTheme] = useState<'light' | 'dark'>(() => bootTheme(previewUi))
  const [settings, setSettings] = useState<HostSettings>(() =>
    toSettings({ theme: bootTheme(previewUi) }),
  )
  const [tab, setTab] = useState<number | null>(null)
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [searchOpen, setSearchOpen] = useState(true)
  const [selectedId, setSelectedId] = useState<number | null>(null)
  /** Shift+Up/Down range: the anchor row plus every id between anchor and cursor. Empty = single cursor. */
  const [anchorId, setAnchorId] = useState<number | null>(null)
  const [selectedIds, setSelectedIds] = useState<number[]>([])
  const [settingsOpen, setSettingsOpen] = useState(previewUi && params.get('surface') === 'settings')
  const [editorOpen, setEditorOpen] = useState(previewUi && params.get('surface') === 'editor')
  const [confirm, setConfirm] = useState<ClipItem[] | null>(null)
  const [toasts, setToasts] = useState<Toast[]>([])
  const [init, setInit] = useState<InitResult | null>(null)
  const [tabRows, setTabRows] = useState<HostTab[]>([])
  const [allCount, setAllCount] = useState(0)
  /** The virtual Images tab: it shows `tag:image` over Inbox and is never stored as a DB tab. */
  const [images, setImages] = useState(false)
  const [imageCount, setImageCount] = useState(0)
  const [tabOverlay, setTabOverlay] = useState(false)
  /** A keyboard tab switch (Left/Right, Ctrl+Tab) re-hands the keyboard to the new view's row. */
  const [handoff, setHandoff] = useState(0)
  const [rowMenu, setRowMenu] = useState<{ clip: ClipItem; x: number; y: number } | null>(null)
  const [countMenu, setCountMenu] = useState<{ x: number; y: number } | null>(null)
  const [moveClip, setMoveClip] = useState<ClipItem | null>(null)
  const [tagClip, setTagClip] = useState<ClipItem | null>(null)
  const [infoClip, setInfoClip] = useState<ClipItem | null>(null)
  /** Host "storage" event payload; shown once per run, then muted until the page reloads. */
  const [storageNotice, setStorageNotice] = useState<{ bytes: number; limit: number } | null>(null)
  const [items, setItems] = useState<ClipItem[]>([])
  const [found, setFound] = useState<SearchView | null>(null)
  const [searching, setSearching] = useState(false)
  /** Delayed "Searching…" cue so a fast search never flashes a label (stale rows stay visible meanwhile). */
  const [searchBusyVisible, setSearchBusyVisible] = useState(false)
  /** A cold tab with nothing cached yet: show Loading instead of a false "Nothing here" empty state. */
  const [loadingTab, setLoadingTab] = useState(false)
  /** Delayed "Loading history…" cue so a fast warm init never flashes a label. */
  const [loadBusyVisible, setLoadBusyVisible] = useState(false)
  const [status, setStatus] = useState<'loading' | 'ready' | 'error'>('loading')
  const [loadError, setLoadError] = useState('')
  /** `tag:` dropdown: highlighted row plus whole-library counts, snapshotted when it opens. */
  const [suggestIndex, setSuggestIndex] = useState(0)
  const [tagCounts, setTagCounts] = useState<Record<string, number> | null>(null)
  /** The dropdown only lives while the caret is in the box: a tab click must never pop it. */
  const [searchFocused, setSearchFocused] = useState(false)

  const toastId = useRef(0)
  const tabSeq = useRef(0)
  const searchSeq = useRef(0)
  const lastQuery = useRef('')
  const lastDeleted = useRef<{ clip: ClipItem; index: number }[] | null>(null)
  const undoInFlight = useRef(false)
  const searchRef = useRef<HTMLInputElement>(null)
  const searchTyped = useRef(false)
  const listRef = useRef<ClipListHandle>(null)
  const settingsReturn = useRef<HTMLElement | null>(null)
  const confirmReturn = useRef<HTMLElement | null>(null)
  const moveReturn = useRef<HTMLElement | null>(null)
  const tagReturn = useRef<HTMLElement | null>(null)
  const infoReturn = useRef<HTMLElement | null>(null)
  const storageShown = useRef(false)
  /** Per-tab last-known unfiltered rows: a switch shows these at once, then refreshes underneath. */
  const itemsCache = useRef(new Map<string, ClipItem[]>())
  /** The Images tab's last `tag:image` answer, for the same instant switch. */
  const imagesFound = useRef<SearchView | null>(null)
  /** Per-window cursor memory: view key -> last selected id. Cleared on reopen. */
  const selByTab = useRef(new Map<string, number>())
  /** Switch-time Images memory: `undefined` = no pending switch search, `null` = first visit (must land on the fresh 1st row), id = revisit memory. The cursor writer saves the stale instant pick while the search is in flight, so the reply must use this snapshot, not the map. */
  const imagesPending = useRef<number | null | undefined>(undefined)
  /** A tab switch/reset already fetched this tab: the query effect must not fetch it twice. */
  const servedTab = useRef<{ tab: number | null; seq: number } | null>(null)
  /** Whole-library tag totals are re-read at most this often; opening the tag menu must not scan 22 times. */
  const TAG_COUNTS_TTL_MS = 30_000
  const tagCountsCache = useRef<{ counts: Record<string, number>; at: number } | null>(null)

  useEffect(() => {
    document.documentElement.dataset.theme = theme
    // The next cold start paints from this before the host config arrives (index.html bootstrap).
    try {
      window.localStorage.setItem('clip-theme', theme)
    } catch {
      // Private/disabled storage: the in-page theme still applies for this run.
    }
  }, [theme])

  const showToast = useCallback((title: string, sub: string, error = false, hint?: string) => {
    const id = ++toastId.current
    setToasts((current) => [...current.slice(-1), { id, title, sub, error, hint }])
  }, [])
  const dismissToast = useCallback((id: number) => {
    setToasts((current) => current.filter((toast) => toast.id !== id))
  }, [])

  /** One place where a host config becomes live page state: theme, time format, list cap, zoom. */
  const applySettings = useCallback((next: HostSettings) => {
    setSettings(next)
    setTheme(next.theme)
    setDiagEnabled(next.diagnosticLogs !== false)
  }, [])

  const fetchTabsOnce = useCallback(async () => {
    try {
      const result = await host.listTabs()
      setTabRows(result.tabs)
    } catch (error) {
      showToast('Could not refresh tabs', messageOf(error), true)
    }
    // Counts are live, not seeded once: the page mounts before the first capture, so a seeded All
    // count would read 0 on a non-empty history forever. `counts` is index-only on the host; a
    // search here would scan the whole history just to return two numbers.
    try {
      const result = await host.counts()
      const clips = result.clips ?? 0
      const images = result.images ?? 0
      const all = typeof result.all === 'number' ? result.all : clips + images
      setAllCount(all)
      setImageCount(images)
    } catch {
      // A count is a hint; the list itself still works if this call fails.
    }
  }, [host, showToast])

  /**
   * listTabs is the only live tab source: the host emits no tabs event. One refresh in flight at a
   * time: focus flaps 3-5 times per show, and each used to queue its own listTabs+counts behind a busy host.
   * A show (`reuse`) shares the running refresh; a mutation marks it stale so it reruns once when done.
   */
  const tabsRefresh = useRef<{ run: Promise<void>; again: boolean } | null>(null)
  const refreshTabs = useCallback((reuse = false): Promise<void> => {
    const running = tabsRefresh.current
    if (running) {
      if (!reuse) running.again = true
      return running.run
    }
    const state = { run: Promise.resolve(), again: false }
    tabsRefresh.current = state
    state.run = (async () => {
      try {
        do {
          state.again = false
          await fetchTabsOnce()
        } while (state.again)
      } finally {
        tabsRefresh.current = null // a throw must not leave every later refresh waiting on a dead run
      }
    })()
    return state.run
  }, [fetchTabsOnce])

  const load = useCallback(() => {
    const seq = ++tabSeq.current
    // A cleared history wipes every row: cached pages from before it are lies.
    itemsCache.current.clear()
    imagesFound.current = null
    tagCountsCache.current = null
    setLoadingTab(false)
    setStatus('loading')
    setLoadError('')
    const t0 = performance.now()
    host
      .init()
      .then((result) => {
        const rows = result.items ?? []
        diag('load', `init rows=${rows.length} tabs=${(result.tabs ?? []).length} ${elapsed(t0)}ms`)
        afterPaint((p) => diag('load', `init painted ${p}`))
        setInit(result)
        setTabRows(result.tabs ?? [])
        setAllCount(allCountOf(result))
        setItems(rows)
        setSelectedId((current) => (current != null && rows.some((row) => row.id === current) ? current : rows[0]?.id ?? null))
        applySettings(result.config)
        setStatus('ready')
        void refreshTabs()

        // init carries the newest page (the host caps it); deepen the All list to 1,000.
        if (seq !== tabSeq.current) return
        host
          .getItems({ tabId: null, offset: 0, limit: 1000 })
          .then((all) => {
            diag('load', `deepen rows=${all.length} ${elapsed(t0)}ms`)
            if (seq !== tabSeq.current || all.length === 0) return
            setItems(all)
            setSelectedId((current) => (current != null && all.some((row) => row.id === current) ? current : all[0]?.id ?? null))
          })
          .catch(() => {
            // init's first page is already on screen; the deeper read only extends history.
          })

        // Warm the other tabs so the first switch shows cached rows at once instead of
        // flashing. First-screen depth only (200): the switch itself deepens to the full page.
        // No Images prefetch: that search scans the whole history for rows the user may never open.
        window.setTimeout(() => {
          void (async () => {
            try {
              for (const entry of result.tabs ?? []) {
                const key = cacheKeyOf(entry.id)
                if (itemsCache.current.has(key)) continue
                const rows = await host.getItems({ tabId: entry.id, offset: 0, limit: 200 })
                if (rows.length > 0) itemsCache.current.set(key, rows)
              }
              // First visit to Images otherwise waits for a whole-history search; warm its answer in the
              // background (image-only filter, no tag scan) so the first tab switch paints from cache.
              if (!imagesFound.current) {
                const images = await host.search({ query: 'tag:image', tabId: null, limit: 500 })
                if (!imagesFound.current) imagesFound.current = { query: 'tag:image', ...images }
              }
            } catch {
              // Warming fails silently: the switch just fetches as before.
            }
          })()
        }, 600)
      })
      .catch((error) => {
        diag('load', `init failed ${elapsed(t0)}ms`)
        setLoadError(messageOf(error))
        setStatus('error')
      })
  }, [applySettings, host, refreshTabs])

  useEffect(() => {
    load()
  }, [load])

  useEffect(() => {
    if (status !== 'loading') {
      setLoadBusyVisible(false)
      return
    }
    // Only reveal the cue after 120 ms, so a fast warm init never flashes a label.
    const timer = window.setTimeout(() => setLoadBusyVisible(true), 120)
    return () => window.clearTimeout(timer)
  }, [status])

  const focusSearch = useCallback(() => {
    setSearchOpen(true)
    window.setTimeout(() => {
      const input = searchRef.current
      input?.focus()
      input?.setSelectionRange(input.value.length, input.value.length)
    }, 0)
  }, [])

  /** Only text the owner typed rides along to the next tab; tag chips and clears do not. */
  const setSearchText = useCallback((value: string) => {
    searchTyped.current = value.trim().length > 0
    noteSearchTyping()
    setSearch(value)
    // Typing or clearing in the search box leaves the virtual Images tab; it becomes a normal search.
    setImages(false)
  }, [])
  const setSearchProgrammatic = useCallback((value: string) => {
    searchTyped.current = false
    setSearch(value)
  }, [])

  const lastSearchEdit = useRef(0)
  useEffect(() => {
    const next = search.trim()
    const now = performance.now()
    const gap = now - lastSearchEdit.current
    lastSearchEdit.current = now
    // Slow typing searches at once so the answer is ready by the next key; a fast burst waits for
    // its pause so one search runs instead of seven.
    // While `tag:image` is being typed, a bare "tag" would run a slow literal scan of every body:
    // give the colon time to arrive; a user who really searches the word "tag" still gets it after the pause.
    const delay = next.toLowerCase() === 'tag' ? 350 : gap < 100 || next.length <= 1 ? 70 : 25
    const timer = window.setTimeout(() => setQuery(next), delay)
    return () => window.clearTimeout(timer)
  }, [search])

  // A trailing `tag:` fragment that is still a prefix of a known tag is being typed in the dropdown:
  // searching the literal partial text scans every body on the way to `tag:image` (and the page
  // already shows the suggestion menu), so wait for a complete tag or unknown name.
  const isPartialTagQuery = (q: string): boolean => {
    const at = q.toLowerCase().lastIndexOf('tag:')
    if (at < 0) return false
    const after = q.slice(at)
    if (/\s/.test(after)) return false
    const frag = after.slice(4).toLowerCase()
    if (canonicalTag(frag) != null) return false
    return frag === '' || TAG_VOCAB.some((name) => name.startsWith(frag)) || Object.keys(TAG_ALIASES).some((alias) => alias.startsWith(frag))
  }

  // Search is a query over the whole history, not a filter of the loaded page.
  useEffect(() => {
    if (query && isPartialTagQuery(query)) {
      searchSeq.current++
      setSearching(false)
      return
    }
    if (!query) {
      // Clearing the query (or leaving Images mid-search) ends the busy state even when the tab fetch below owns the rows.
      setSearching(false)
      // A tab switch/reset already fetched this tab: its reply sets the rows, so skip the duplicate.
      if (servedTab.current != null && servedTab.current.tab === tab) {
        servedTab.current = null
        return
      }
      searchSeq.current++
      if (!lastQuery.current) return
      lastQuery.current = ''
      setFound(null)
      // The tab's unfiltered page is still in memory: clearing the search restores it at once instead of
      // asking the host for 1,000 rows again (a big reply that hitched typing and the next open).
      const rows = itemsRef.current
      if (rows.length > 0 && itemsCache.current.get(cacheKeyOf(tab)) === rows) {
        setSelectedId((current) => (current != null && rows.some((row) => row.id === current) ? current : rows[0]?.id ?? null))
        return
      }
      const seq = ++tabSeq.current
      host
        .getItems({ tabId: tab, offset: 0, limit: 1000 })
        .then((rows) => {
          if (seq !== tabSeq.current) return
          setItems(rows)
          setSelectedId((current) => (current != null && rows.some((row) => row.id === current) ? current : rows[0]?.id ?? null))
        })
        .catch((error) => {
          if (seq === tabSeq.current) showToast('Could not reload history', messageOf(error), true)
        })
      return
    }

    lastQuery.current = query
    const seq = ++searchSeq.current
    // Switch-time snapshot wins over the map: by the time this debounced query runs, the cursor
    // writer has already saved the stale instant pick, so re-reading the map would keep an id
    // that is no longer 1st after captures made while hidden. First visit (null) always takes fresh[0].
    const isImagesQuery = query.trim().toLowerCase() === 'tag:image'
    const rememberedAtRequest = isImagesQuery ? (imagesPending.current !== undefined ? imagesPending.current : selByTab.current.get('images')) : undefined
    setSearching(true)
    const t0 = performance.now()
    host
      .search({ query, tabId: tab, limit: 500 })
      .then((result) => {
        const reply = elapsed(t0)
        if (seq !== searchSeq.current) {
          diag('search', `len=${query.length} stale reply ${reply}ms`)
          return
        }
        setFound({ query, ...result })
        afterPaint((p) => diag('search', `len=${query.length} hits=${result.total} rows=${result.items.length} reply ${reply}ms painted ${p}`))
        // Focus is selection: a hit list with no selected row cannot be pasted or edited by keyboard.
        // The Images view has per-tab memory like every tab: restore it, never the Inbox cursor.
        if (query.trim().toLowerCase() === 'tag:image') {
          const pick = rememberedAtRequest != null && result.items.some((row) => row.id === rememberedAtRequest) ? rememberedAtRequest : (result.items[0]?.id ?? null)
          imagesPending.current = undefined
          setSelectedId(pick)
        } else {
          imagesPending.current = undefined
          setSelectedId((current) =>
            current != null && result.items.some((row) => row.id === current) ? current : (result.items[0]?.id ?? null),
          )
        }
        setSearching(false)
      })
      .catch((error) => {
        diag('search', `len=${query.length} failed ${elapsed(t0)}ms`)
        if (seq !== searchSeq.current) return
        setSearching(false)
        setFound({ query, items: [], total: 0, unknownTags: [] })
        showToast('Could not search', messageOf(error), true)
      })
  }, [query, tab, host, showToast])

  useEffect(() => {
    if (!searching) {
      setSearchBusyVisible(false)
      return
    }
    // Only reveal the cue after 150 ms, so ordinary local searches stay silent.
    const timer = window.setTimeout(() => setSearchBusyVisible(true), 150)
    return () => window.clearTimeout(timer)
  }, [searching, query])

  const selectTab = useCallback(
    (next: number | null) => {
      const previous = tab
      const t0 = performance.now()
      // Remember where the cursor was in the view being left; the next visit restores it.
      const fromKey = images ? 'images' : cacheKeyOf(tab)
      if (selectedId != null) selByTab.current.set(fromKey, selectedId)
      const targetKey = cacheKeyOf(next)
      const remembered = selByTab.current.get(targetKey)
      imagesPending.current = undefined
      setImages(false)
      // A typed query survives a tab change; a programmatic one (a tag chip) does not.
      const keepQuery = searchTyped.current && (search.trim() !== '' || query !== '')
      if (!searchTyped.current && (search || query)) {
        lastQuery.current = ''
        setSearch('')
        setQuery('')
      }
      setTab(next)
      setFound(null)
      searchSeq.current++
      // A surviving typed query owns the list: the query effect searches the new tab,
      // so an unfiltered fetch here would flash the wrong rows first.
      if (keepQuery) {
        // No cache for an arbitrary query+tab: clear so the old tab never shows as the new one.
        setLoadingTab(false)
        setItems([])
        setSearching(true)
        void refreshTabs()
        return
      }
      // Seamless switch: the tab's last-known rows appear at once (no blank flash),
      // then the fetch below refreshes them underneath.
      // First visit in this window picks the 1st row; later visits restore the remembered cursor.
      const cached = itemsCache.current.get(cacheKeyOf(next))
      diag('tab', `${images ? 'images' : cacheKeyOf(previous)} -> ${cacheKeyOf(next)} cached=${cached?.length ?? 0}`)
      if (cached) afterPaint((p) => diag('tab', `${cacheKeyOf(next)} cached rows painted ${p}`))
      if (cached) {
        setLoadingTab(false)
        const pick = remembered != null && cached.some((row) => row.id === remembered) ? remembered : (cached[0]?.id ?? null)
        setItems(cached)
        setSelectedId(pick)
      } else {
        // First visit: nothing to show yet, so the old tab's rows must go now rather
        // than flash inside the new one. Clear the cursor too so the old tab's id
        // (which may also exist here, e.g. an image in Inbox) cannot survive.
        setLoadingTab(true)
        setItems([])
        setSelectedId(null)
      }
      const seq = ++tabSeq.current
      servedTab.current = { tab: next, seq }
      host
        .getItems({ tabId: next, offset: 0, limit: 1000 })
        .then((rows) => {
          if (servedTab.current?.seq === seq) servedTab.current = null
          if (seq !== tabSeq.current) return
          setLoadingTab(false)
          const fetched = elapsed(t0)
          afterPaint((p) => diag('tab', `${cacheKeyOf(next)} fetch ${fetched}ms rows=${rows.length} painted ${p}`))
          setItems(rows)
          const pick = remembered != null && rows.some((row) => row.id === remembered) ? remembered : (rows[0]?.id ?? null)
          // A cached tab is already on screen while this refresh runs: keep whatever row the user picked
          // meanwhile instead of snapping the cursor back to the remembered/first row.
          setSelectedId((current) =>
            current != null && rows.some((row) => row.id === current) ? current : pick,
          )
        })
        .catch((error) => {
          if (servedTab.current?.seq === seq) servedTab.current = null
          diag('tab', `${cacheKeyOf(next)} fetch failed ${elapsed(t0)}ms`)
          if (seq !== tabSeq.current) return
          setLoadingTab(false)
          setTab(previous)
          const back = itemsCache.current.get(cacheKeyOf(previous))
          if (back) {
            setItems(back)
            setSelectedId((current) =>
              current != null && back.some((row) => row.id === current) ? current : (back[0]?.id ?? null),
            )
          }
          showToast('Could not switch tab', messageOf(error), true)
        })
      void refreshTabs()
    },
    [host, images, query, refreshTabs, search, selectedId, showToast, tab],
  )

  const showImagesInAll = settings.showImagesInAll !== false

  const tabs = useMemo(() => {
    // Hidden images still belong to the Images tab; the Inbox count drops them so the strip says what it shows.
    const all = showImagesInAll ? allCount : Math.max(0, allCount - imageCount)
    const imagesTab: StripTab = { id: IMAGES_TAB, label: 'Images', count: imageCount, kind: 'images' }
    // Fixed heads: Inbox, then the Images view, then Pinned, then the custom tabs in host order.
    const rows: StripTab[] = [
      { id: null, label: 'Inbox', count: all, kind: 'all' },
      imagesTab,
    ]
    for (const hostTab of tabRows) {
      rows.push({ id: hostTab.id, label: hostTab.kind === 'pinned' ? 'Pinned' : hostTab.name, count: hostTab.count, kind: hostTab.kind })
    }
    return rows
  }, [tabRows, allCount, imageCount, showImagesInAll])

  /** The Images tab is the saved `tag:image` view over All; it never becomes a DB tab. */
  const selectImages = useCallback(() => {
    const fromKey = images ? 'images' : cacheKeyOf(tab)
    if (selectedId != null) selByTab.current.set(fromKey, selectedId)
    const remembered = selByTab.current.get('images')
    diag('tab', `${images ? 'images' : cacheKeyOf(tab)} -> images cached=${imagesFound.current?.items.length ?? 0}`)
    // Snapshot for the pending debounced search: first visit (null) must land on the fresh 1st row.
    imagesPending.current = remembered ?? null
    setImages(true)
    setTab(null)
    // Same instant switch as a tab: the last answer shows at once, then the search refreshes it.
    // First visit picks the 1st row; later visits restore the remembered cursor.
    const cached = imagesFound.current
    setLoadingTab(false)
    if (!cached) {
      // Same stale-row flash as a tab switch: the Inbox rows (with their images) must go
      // now, not when the `tag:image` search answers. Clear the cursor too so an Inbox
      // image id cannot survive into Images.
      setItems([])
      setFound(null)
      setSearching(true)
      setSelectedId(remembered ?? null)
    } else {
      setFound(cached)
      const pick = remembered != null && cached.items.some((row) => row.id === remembered) ? remembered : (cached.items[0]?.id ?? null)
      setSelectedId(pick)
    }
    searchSeq.current++
    lastQuery.current = ''
    // Trailing space: the tag is done, so the `tag:` list stays closed.
    setSearchProgrammatic('tag:image ')
    // First visit has nothing cached to show: skip the typing debounce so the search starts now, not 80 ms later.
    if (!cached) setQuery('tag:image')
  }, [images, selectedId, setSearchProgrammatic, tab])

  const chooseTab = useCallback(
    (id: number | null) => {
      if (id === IMAGES_TAB) selectImages()
      else selectTab(id)
    },
    [selectImages, selectTab],
  )

  /** Left/Right: Inbox, Images, Pinned, then the custom tabs; wraps so the strip is one cycle. */
  const cycleTab = useCallback(
    (direction: 1 | -1) => {
      if (tabs.length < 2) return
      const activeId = images ? IMAGES_TAB : tab
      const at = tabs.findIndex((entry) => entry.id === activeId)
      const next = tabs[(Math.max(0, at) + direction + tabs.length) % tabs.length]
      diag('tab', `cycle ${direction > 0 ? 'right' : 'left'}`)
      if (next) chooseTab(next.id)
      setHandoff((count) => count + 1)
    },
    [chooseTab, images, tab, tabs],
  )
  const moveDestinations = useMemo(() => moveTargets(tabRows), [tabRows])

  // The Inbox list hides image clips when the setting is off (the Images tab keeps them);
  // shortcut: hidden images still occupy the loaded page, so a full page can show fewer rows.
  // Filter only unfiltered items: tag:text search results already answered the user's query.
  const shownItems = useMemo(
    () =>
      !showImagesInAll && tab === null && !images
        ? items.filter((clip) => clip.kind !== 'image' && !clip.hasImage)
        : items,
    [items, showImagesInAll, tab, images],
  )
  // Memoised base: a fresh array every render re-ran the list's effects and bucketing on every arrow press.
  const visible = found?.items ?? shownItems
  const visibleRef = useRef(visible)
  visibleRef.current = visible
  const itemsRef = useRef(items)
  itemsRef.current = items

  /** A keyboard tab switch lands on the new view's selected row once its rows have arrived. */
  useEffect(() => {
    if (!handoff) return
    const timer = window.setTimeout(() => {
      listRef.current?.focusSelected()
      setHandoff(0)
    }, 80)
    return () => window.clearTimeout(timer)
  }, [handoff, selectedId, images, tab])

  // Write-through caches: every rows update refreshes the current view's last-known page,
  // so capture / delete / move / reload all stay seamless without touching each path.
  // Empty pages never overwrite: a genuinely empty tab just fetches again next visit.
  useEffect(() => {
    if (images || items.length === 0) return
    itemsCache.current.set(cacheKeyOf(tab), items)
  }, [items, images, tab])
  useEffect(() => {
    if (found?.query === 'tag:image' && tab === null) imagesFound.current = found
  }, [found, tab])
  // Per-window cursor memory: every arrow/click lands here, so leaving and returning restores it.
  useEffect(() => {
    if (selectedId == null) return
    if (!visible.some((clip) => clip.id === selectedId)) return
    selByTab.current.set(images ? 'images' : cacheKeyOf(tab), selectedId)
  }, [images, selectedId, tab, visible])

  useEffect(() => {
    if (selectedId != null && visible.some((clip) => clip.id === selectedId)) return
    setAnchorId(null)
    setSelectedIds([])
    setSelectedId(visible[0]?.id ?? null)
  }, [visible, selectedId])

  // A filter or tab switch drops rows the range named; keep only what is still on screen.
  useEffect(() => {
    if (selectedIds.length === 0 && anchorId == null) return
    const keep = new Set(visible.map((clip) => clip.id))
    if (selectedIds.length > 0 && !selectedIds.every((id) => keep.has(id))) {
      setSelectedIds((current) => current.filter((id) => keep.has(id)))
    }
    if (anchorId != null && !keep.has(anchorId)) setAnchorId(null)
  }, [visible, selectedIds, anchorId])

  const selected = visible.find((clip) => clip.id === selectedId) ?? null
  // The editor stays on the clip it was opened on: a capture while hidden or a search reload after a save
  // moves the selection, and the editor (and its Save) must not follow it to another clip.
  const [editorPin, setEditorPin] = useState<ClipItem | null>(null)
  useEffect(() => {
    setEditorPin((pinned) => (editorOpen ? pinned ?? selected ?? null : null))
  }, [editorOpen, selected]) // `pinned ??` keeps the first clip: later selection changes never retarget it
  const editorClip = editorPin && ((found?.items ?? items).find((clip) => clip.id === editorPin.id) ?? items.find((clip) => clip.id === editorPin.id) ?? editorPin)
  const activeTab = tabs.find((entry) => entry.id === tab)
  const tabLabel = images ? 'Images' : (activeTab?.label ?? 'Inbox')
  const tabCount = images ? (found?.query === 'tag:image' ? found.total : imageCount) : (activeTab?.count ?? visible.length)
  // Every row in the Pinned tab is pinned; repeating the glyph there is noise.
  const pinnedTab = tab != null && tabs.some((entry) => entry.id === tab && entry.kind === 'pinned')
  const today = init?.counts?.today
  const timeFormat: TimeFormat = settings.timeFormat === '12h' ? '12h' : '24h'
  // The Images tab's own `tag:image` query is the tab, not a filter the owner applied.
  const searchActive = query !== '' && !images
  const activeSearch = !images && found?.query === query ? found : null
  const emptyTitle =
    searching && visible.length === 0
      ? 'Searching…'
      : loadingTab && visible.length === 0
        ? 'Loading clips…'
        : images
          ? 'No images yet'
          : searchActive
            ? `Nothing matches “${query}”`
            : tab == null
              ? 'No clips yet'
              : activeTab?.kind === 'pinned'
                ? 'Nothing pinned'
                : `Nothing in “${tabLabel}”`
  const emptySub: ReactNode =
    searching && visible.length === 0
      ? 'Searching your history.'
      : loadingTab && visible.length === 0
        ? 'Reading this tab’s clips.'
        : images
          ? 'Copy a screenshot or a picture and it will show up here.'
          : searchActive
            ? <>Try a different search, or clear it with <Keycaps combo={SHORTCUTS.close} />.</>
            : tab == null
              ? 'Copy something and it will appear here.'
              : activeTab?.kind === 'pinned'
                ? <>Press <Keycaps combo={SHORTCUTS.pin} /> on a clip to keep it here.</>
                : <>Right-click a clip and move it here, or press <Keycaps combo={SHORTCUTS.moveTab} />.</>

  /** The `tag:` fragment being typed, or null when no dropdown may show (Q9 one-tag lock). */
  const tagFrag = useMemo(() => {
    const at = search.search(/tag:/i)
    if (at < 0) return null
    const after = search.slice(at)
    if (/tag:/i.test(after.slice(4))) return null // a second `tag:` never opens (Q9)
    const match = /^tag:([A-Za-z0-9_-]*)(.*)$/i.exec(after)
    if (!match) return null
    const frag = match[1]
    const rest = match[2]
    // A complete `tag:image` (or an alias like `tag:excel`) followed by space/text is done: closed.
    if (rest.length > 0 && canonicalTag(frag) != null) return null
    return frag
  }, [search])
  const suggestOpen = tagFrag != null && searchFocused
  /** Snapshot whole-library counts once per open; names filter live as the fragment grows. */
  useEffect(() => {
    if (!suggestOpen) {
      setSuggestIndex(0)
      return
    }
    let alive = true
    setSuggestIndex(0)
    const cached = tagCountsCache.current
    if (cached) setTagCounts(cached.counts) // instant reopen: no menu shift while totals refresh
    if (cached && Date.now() - cached.at < TAG_COUNTS_TTL_MS) return
    if (!cached) setTagCounts(null)
    // One host scan for every tag (an older host without tagCounts falls back to per-tag searches).
    const request: Promise<Record<string, number>> = host.tagCounts
      ? host.tagCounts()
      : Promise.all(
          TAG_VOCAB.map((name) =>
            host
              .search({ query: `tag:${name}`, tabId: null, offset: 0, limit: 1 })
              .then((result) => ({ name, total: result.total }))
              .catch(() => ({ name, total: 0 })),
          ),
        ).then((rows) => Object.fromEntries(rows.map((row) => [row.name, row.total])))
    void request
      .then((counts) => {
        tagCountsCache.current = { counts, at: Date.now() }
        if (alive) setTagCounts(counts)
      })
      .catch(() => {}) // advisory: the menu keeps showing names without totals
    return () => {
      alive = false
    }
  }, [suggestOpen, host])
  const suggestItems = useMemo(() => {
    if (!suggestOpen || tagFrag == null) return []
    const needle = tagFrag.toLowerCase()
    // An alias fragment surfaces its canonical tag: `tag:exc` shows `spreadsheet`.
    return TAG_VOCAB.filter(
      (name) =>
        name.startsWith(needle) ||
        Object.keys(TAG_ALIASES).some((alias) => TAG_ALIASES[alias] === name && alias.startsWith(needle)),
    ).filter((name) => (tagCounts ? (tagCounts[name] ?? 0) > 0 : true))
  }, [suggestOpen, tagFrag, tagCounts])
  useEffect(() => {
    setSuggestIndex((current) => Math.min(current, Math.max(0, suggestItems.length - 1)))
  }, [suggestItems.length])
  /** Plain words of the shown query (no `tag:` filter, negated or not): what the rows highlight. */
  const highlight = useMemo(() => {
    // While a new query is still debouncing/searching, the rows on screen still belong to the last
    // answered query; highlight those words, not the half-typed next one.
    const shown = found?.query ?? query
    return shown
      .split(/\s+/)
      .map((word) => word.replace(/^-/, ''))
      .filter((word) => word && !/^tag:[A-Za-z0-9_-]*$/i.test(word) && word.toLowerCase() !== 'tag:')
      .filter((word) => word.length > 0)
  }, [found, query])
  const chooseTag = useCallback(
    (name: string) => {
      const at = search.search(/tag:/i)
      if (at < 0) return
      const after = search.slice(at)
      const end = after.search(/\s/)
      const before = search.slice(0, at)
      const tail = end < 0 ? '' : after.slice(end)
      const spacer = before.length > 0 && !/\s$/.test(before) ? ' ' : ''
      // One tag only: replace the fragment, keep every other word, end with a space (Q3).
      setSearchText(`${before}${spacer}tag:${name} ${tail.replace(/^\s+/, '')}`.replace(/\s+/g, ' '))
      window.setTimeout(() => searchRef.current?.focus(), 0)
    },
    [search, setSearchText],
  )

  const copyItem = useCallback(
    async (clip: ClipItem) => {
      const t0 = performance.now()
      try {
        await host.copy({ id: clip.id, plain: false })
        diag('copy', `id=${clip.id} ok ${elapsed(t0)}ms`)
        showToast('Copied to clipboard', `${clip.app} · ${clip.title}`)
      } catch (error) {
        diag('copy', `id=${clip.id} failed ${elapsed(t0)}ms`)
        showToast('Could not copy', messageOf(error), true)
      }
    },
    [host, showToast],
  )

  /** The clip whose paste is still waiting on the host (a slow target app can hold the clipboard for seconds). */
  const pasteInFlight = useRef<number | null>(null)
  const busyShown = useRef(false)
  const pasteItem = useCallback(
    async (clip: ClipItem, plain: boolean) => {
      // A second Enter is not a new paste: sending it only earned a host refusal, and the copy fallback
      // then overwrote the clipboard right after the real paste landed.
      if (pasteInFlight.current != null) {
        // Held Enter auto-repeats: one toast and one diag line per in-flight paste, not one per keydown.
        if (!busyShown.current) {
          busyShown.current = true
          diag('paste', `id=${clip.id} ignored: paste id=${pasteInFlight.current} still running`)
          showToast('Paste in progress…', 'The previous paste is still finishing.')
        }
        return
      }
      busyShown.current = false
      pasteInFlight.current = clip.id
      const t0 = performance.now()
      diag('paste', `id=${clip.id} pos=${visibleRef.current.findIndex((row) => row.id === clip.id)} kind=${clip.kind} plain=${plain}`)
      try {
        const result = await host.paste({ id: clip.id, plain })
        diag('paste', `id=${clip.id} reply pasted=${result?.pasted !== false} ${elapsed(t0)}ms${result?.error ? ` error=${result.error.slice(0, 80)}` : ''}`)
        if (result && result.pasted === false && isPasteBusy(result.code)) {
          // Another paste (the hotkey path, or a page reload mid-paste) owns the clipboard: not this clip's failure.
          showToast('Paste in progress…', 'The previous paste is still finishing.')
          return
        }
        if (result && result.pasted === false && result.code === 'timeout') {
          // The host may still be pasting after the page stopped waiting; never overwrite the clipboard here.
          showToast('Paste timed out', result.error || 'Clip did not respond in time. The clip may still be on the clipboard.', true)
          return
        }
        if (result && result.pasted === false && result.onClipboard) {
          // The clip is already on the clipboard; copying it again could only overwrite a newer copy.
          showToast('Clip is on the clipboard: press Ctrl+V', result.error || 'The app could not be pasted into automatically.', true)
          return
        }
        if (result && result.pasted === false) throw new Error(result.error || 'Nothing was pasted. Try again.')
        showToast(plain ? 'Pasted as plain text' : 'Pasted', `${clip.app} · ${clip.title}`)
      } catch (error) {
        // The host puts the clip on the clipboard before it hides, and re-shows the shell with the reason when
        // the chord could not run: this copy is the safety net. The window stays open so the toast is seen.
        try {
          await host.copy({ id: clip.id, plain })
          diag('paste', `id=${clip.id} copied instead ${elapsed(t0)}ms: ${messageOf(error).slice(0, 80)}`)
          showToast(
            'Copied instead: press Ctrl+V to paste',
            messageOf(error),
            true,
          )
        } catch (copyError) {
          diag('paste', `id=${clip.id} failed ${elapsed(t0)}ms: ${messageOf(copyError).slice(0, 80)}`)
          showToast('Could not paste', messageOf(copyError), true)
        }
      } finally {
        pasteInFlight.current = null
      }
    },
    [host, showToast],
  )

  // Read at call time, not closed over: an action that awaits the host before reloading (restore, pin)
  // may finish after a tab switch, and must reload the view on screen then, not the one it started in.
  const viewRef = useRef({ tab, query })
  viewRef.current = { tab, query }
  const reload = useCallback(async (): Promise<ClipItem[]> => {
    tagCountsCache.current = null
    const { tab, query } = viewRef.current
    // A tab switch or new search while this is in flight owns the view: a late reply must not paint
    // (or cache) this tab's rows under the next one. No sequence bump: that would cancel the switch's own load.
    const stillShown = () => viewRef.current.tab === tab && viewRef.current.query === query
    if (query) {
      const result = await host.search({ query, tabId: tab, limit: 500 })
      if (stillShown()) setFound({ query, ...result })
      return result.items
    }
    const rows = await host.getItems({ tabId: tab, offset: 0, limit: 1000 })
    if (stillShown()) setItems(rows)
    return rows
  }, [host])

  const createTab = useCallback(
    async (name: string) => {
      const created = await host.createTab({ name })
      await refreshTabs()
      selectTab(created.id)
    },
    [host, refreshTabs, selectTab],
  )

  const renameTab = useCallback(
    async (id: number, name: string) => {
      await host.renameTab({ id, name })
      await refreshTabs()
    },
    [host, refreshTabs],
  )

  const deleteTab = useCallback(
    async (entry: StripTab) => {
      if (entry.id == null) return 0
      const result = await host.deleteTab({ id: entry.id })
      tagCountsCache.current = null
      await refreshTabs()
      if (tab === entry.id) selectTab(null)
      showToast(
        `Deleted “${entry.label}”`,
        `${result.deletedClips.toLocaleString()} ${result.deletedClips === 1 ? 'clip' : 'clips'} deleted. Pinned clips were not affected.`,
      )
      return result.deletedClips
    },
    [host, refreshTabs, selectTab, showToast, tab],
  )

  /** Persists the strip order after a tab drag, then re-reads the strip; the selection stays put. */
  const reorderTabs = useCallback(
    async (order: number[]) => {
      try {
        await host.reorderTabs({ order })
        await refreshTabs()
      } catch (error) {
        showToast('Could not reorder tabs', messageOf(error), true)
      }
    },
    [host, refreshTabs, showToast],
  )

  /** Move, then re-read both the strip and the current page; the row leaves the list it came from. */
  const moveClipToTab = useCallback(
    async (clip: ClipItem, tabId: number | null) => {
      const index = visibleRef.current.findIndex((row) => row.id === clip.id)
      const t0 = performance.now()
      try {
        await host.moveToTab({ id: clip.id, tabId })
        diag('move', `id=${clip.id} -> ${cacheKeyOf(tabId)} ok ${elapsed(t0)}ms`)
      } catch (error) {
        diag('move', `id=${clip.id} failed ${elapsed(t0)}ms`)
        showToast('Could not move the clip', messageOf(error), true)
        return
      }
      if (clip.tabId == null && tabId != null) setAllCount((count) => Math.max(0, count - 1))
      else if (clip.tabId != null && tabId == null) setAllCount((count) => count + 1)
      const label = moveDestinations.find((target) => target.id === tabId)?.label ?? 'Inbox'
      showToast('Moved', `${clip.title || 'Clip'} → ${label}`)
      await refreshTabs()
      let rows: ClipItem[]
      try {
        rows = await reload()
      } catch (error) {
        showToast('Moved, but the list did not refresh', messageOf(error), true)
        return
      }
      setSelectedId((current) =>
        current != null && rows.some((row) => row.id === current)
          ? current
          : rows[Math.min(Math.max(index, 0), rows.length - 1)]?.id ?? null,
      )
    },
    [host, moveDestinations, refreshTabs, reload, showToast],
  )

  /** Ctrl+Up/Down: the first row of the previous/next day group, clamped at both ends. */
  const jumpSection = useCallback(
    (direction: 1 | -1) => {
      const rows = visibleRef.current
      if (rows.length === 0) return
      const starts = sectionStarts(rows)
      const index = rows.findIndex((row) => row.id === selectedId)
      const at = index < 0 ? 0 : index
      const current = starts.filter((start) => start <= at).pop() ?? 0
      if (direction === 1) {
        const next = starts.find((start) => start > current)
        if (next == null) return
        setSelectedId(rows[next].id)
        requestAnimationFrame(() => listRef.current?.revealTop(rows[next].id))
        return
      }
      const previous = [...starts].reverse().find((start) => start < current) ?? 0
      setSelectedId(rows[previous].id)
      requestAnimationFrame(() => listRef.current?.revealTop(rows[previous].id))
    },
    [selectedId],
  )

  /** Plain navigation collapses the range: one cursor row, no anchor. */
  const selectSingle = useCallback((id: number) => {
    setAnchorId(null)
    setSelectedIds([])
    setSelectedId(id)
  }, [])

  /** Shift+Up/Down: grow or shrink the contiguous range between anchor and cursor. */
  const extendSelection = useCallback(
    (direction: 1 | -1) => {
      const rows = visibleRef.current
      if (rows.length === 0) return
      const at = rows.findIndex((row) => row.id === selectedId)
      const from = at < 0 ? 0 : at
      const next = Math.max(0, Math.min(rows.length - 1, from + direction))
      if (next === from) return
      const anchor = anchorId ?? selectedId ?? rows[from].id
      const anchorAt = rows.findIndex((row) => row.id === anchor)
      const base = anchorAt < 0 ? from : anchorAt
      if (anchorAt < 0) setAnchorId(rows[from].id)
      else setAnchorId(anchor)
      const range = rows.slice(Math.min(base, next), Math.max(base, next) + 1).map((row) => row.id)
      setSelectedIds(range)
      setSelectedId(rows[next].id)
    },
    [anchorId, selectedId],
  )

  /** Ctrl+Shift+Left/Right: one step along the Inbox -> custom tabs -> Pinned, wrapping at the ends. */
  const moveToAdjacentTab = useCallback(
    (direction: 1 | -1) => {
      if (!selected || moveDestinations.length < 2) return
      const current = moveDestinations.findIndex((target) => target.id === (selected.tabId ?? null))
      const from = current < 0 ? 0 : current
      const next = moveDestinations[(from + direction + moveDestinations.length) % moveDestinations.length]
      void moveClipToTab(selected, next.id)
    },
    [moveClipToTab, moveDestinations, selected],
  )

  const undoDelete = useCallback(async () => {
    if (undoInFlight.current) return
    const entries = lastDeleted.current
    if (!entries || entries.length === 0) {
      showToast('Nothing to undo', 'Delete a clip first.')
      return
    }
    undoInFlight.current = true
    const remaining = [...entries].sort((a, b) => a.index - b.index)
    try {
      // Restore lowest index first so the rows land back in their old order. Drop each success
      // from the remaining list so a later failure never retries an id the host already restored.
      while (remaining.length > 0) {
        await host.restore({ id: remaining[0].clip.id })
        remaining.shift()
        lastDeleted.current = remaining.length > 0 ? remaining : null
      }
    } catch (error) {
      lastDeleted.current = remaining.length > 0 ? remaining : null
      showToast('Could not restore the clip', messageOf(error), true)
      undoInFlight.current = false
      return
    }
    lastDeleted.current = null
    showToast(entries.length === 1 ? 'Restored' : `Restored ${entries.length} clips`, `${entries[0].clip.app} · ${entries[0].clip.title}`)
    try {
      // restore changes Inbox/tab counts; refresh them before the rows paint so the counts are never stale.
      await refreshTabs()
      await reload()
      setAnchorId(null)
      setSelectedIds([])
      setSelectedId(entries[0].clip.id)
    } catch (error) {
      showToast('Restored, but the list did not refresh', messageOf(error), true)
    } finally {
      undoInFlight.current = false
    }
  }, [host, reload, refreshTabs, showToast])

  const pinItem = useCallback(async () => {
    if (!selected) return
    const t0 = performance.now()
    try {
      await host.togglePin({ id: selected.id })
      diag('pin', `id=${selected.id} ok ${elapsed(t0)}ms`)
    } catch (error) {
      diag('pin', `id=${selected.id} failed ${elapsed(t0)}ms`)
      showToast('Could not pin or unpin the clip', messageOf(error), true)
      return
    }
    if (selected.tabId == null) setAllCount((count) => Math.max(0, count - 1))
    else if (selected.pinned) setAllCount((count) => count + 1)
    const label = selected.pinned ? 'Unpinned' : 'Pinned'
    showToast(label, `${selected.app} · ${selected.title}`)
    try {
      await refreshTabs()
      await reload()
      setSelectedId(selected.id)
    } catch (error) {
      showToast(`${label}, but the list did not refresh`, messageOf(error), true)
    }
  }, [host, refreshTabs, reload, selected, showToast])

  const hideWindow = useCallback(async () => {
    try {
      await host.hide()
    } catch (error) {
      showToast('Could not hide Clip', messageOf(error), true)
    }
  }, [host, showToast])

  /** Ctrl+C: hide at once so a manual Ctrl+V just works; the copy lands async and only a failure toasts. */
  const copyAndHide = useCallback(
    (clip: ClipItem) => {
      const t0 = performance.now()
      void hideWindow() // never wait for the clipboard write: a busy clipboard must not stall the hide
      host
        .copy({ id: clip.id, plain: false })
        .then(() => diag('copy', `Ctrl+C id=${clip.id} kind=${clip.kind} ok ${elapsed(t0)}ms`))
        .catch((error: unknown) => {
          diag('copy', `Ctrl+C id=${clip.id} failed ${elapsed(t0)}ms: ${messageOf(error).slice(0, 80)}`)
          showToast('Could not copy', `${messageOf(error)} Press Ctrl+C to try again.`, true)
        })
    },
    [host, hideWindow, showToast],
  )

  /** "Open in default app": the host writes a temp file and launches the default app. */
  const openInApp = useCallback(
    async (clip: ClipItem) => {
      try {
        const result = await host.openInApp({ id: clip.id })
        if (result.launched) showToast('Opened', result.path || `${clip.app} · ${clip.title}`, false, result.path)
      } catch (error) {
        showToast('Could not open the clip', messageOf(error), true)
      }
    },
    [host, showToast],
  )

  /** The host owns the dialog, the name and the bytes; the page only reports what came back. */
  const saveClip = useCallback(
    async (clip: ClipItem, format: string) => {
      try {
        const result = await host.exportClip({ id: clip.id, format })
        if (!result.saved) return // cancelled: no toast, no error
        const path = result.path ?? ''
        const name = path.split(/[\\/]/).pop() || 'Clip'
        showToast(`Exported “${name}”`, path || 'The file was exported.', false, path)
      } catch (error) {
        showToast('Could not export the clip', messageOf(error), true)
      }
    },
    [host, showToast],
  )

  const zoomRef = useRef(settings.uiZoom)
  zoomRef.current = settings.uiZoom
  const zoomSeq = useRef(0)

  /** Zoom is a host setting (WebView2 ZoomFactor): apply, persist, and step through the range. */
  const applyZoom = useCallback(
    (zoom: number) => {
      const next = Math.min(100, Math.max(75, Math.round(zoom)))
      if (next === zoomRef.current) return
      zoomRef.current = next
      setSettings((current) => ({ ...current, uiZoom: next }))
      const seq = ++zoomSeq.current
      host
        .saveConfig({ uiZoom: next })
        .then((result) => {
          // Only the zoom is live here: applying the whole config would undo a theme the dialog is previewing.
          if (seq === zoomSeq.current) setSettings((current) => ({ ...current, uiZoom: result.config.uiZoom }))
        })
        .catch((error) => showToast('Could not save the zoom level', messageOf(error), true))
    },
    [host, showToast],
  )

  const matrixEnabled = !editorOpen && !settingsOpen && confirm == null && !tabOverlay &&
    rowMenu == null && countMenu == null && moveClip == null && tagClip == null &&
    infoClip == null && storageNotice == null

  useEffect(() => {
    if (!matrixEnabled) return
    // 5% steps across the 75–100 range: Ctrl+0 jumps to the designed size.
    const onKey = (event: KeyboardEvent) => {
      if (!(event.ctrlKey || event.metaKey) || event.altKey) return
      let next: number | null = null
      if (event.key === '0') next = 100
      else if (event.key === '+' || event.key === '=') next = Math.min(100, zoomRef.current + 5)
      else if (event.key === '-') next = Math.max(75, zoomRef.current - 5)
      if (next == null) return
      event.preventDefault()
      applyZoom(next)
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [applyZoom, matrixEnabled])

  const saveSettings = useCallback(
    async (patch: SettingsPatch): Promise<SaveConfigResult> => {
      const result = await host.saveConfig(patch)
      applySettings(result.config)
      if (!result.hotkeyError) {
        // The settings are already saved and applied: close the dialog now and refresh the list behind it
        // (a slow 1,000-row reload must not keep Settings stuck on "Saving…").
        showToast('Settings saved', 'Clip uses them right away.')
        void reload().catch((error) => showToast('Could not refresh the list', messageOf(error), true))
      }
      return result
    },
    [applySettings, host, reload, showToast],
  )

  const clearHistory = useCallback(async () => {
    try {
      // The host emits `cleared`; the event below reloads and reports, so the tray path stays identical.
      await host.clearHistory()
    } catch (error) {
      showToast('Could not clear history', messageOf(error), true)
    }
  }, [host, showToast])

  const openDataFolder = useCallback(async () => {
    try {
      await host.openDataFolder()
    } catch (error) {
      showToast('Could not open the data folder', messageOf(error), true)
    }
  }, [host, showToast])

  const deleteClips = useCallback(async (clips: ClipItem[]) => {
    if (clips.length === 0) return
    setConfirm(null)
    const rows = visibleRef.current
    const undoEntry = (clip: ClipItem) => ({ clip, index: Math.max(0, rows.findIndex((row) => row.id === clip.id)) })
    // A delete that throws midway must not claim the clips that are still there: only rows the
    // host actually removed are dropped from the list and offered to Ctrl+Z.
    const drop = (gone: ClipItem[]) => {
      const ids = new Set(gone.map((clip) => clip.id))
      setItems((current) => current.filter((row) => !ids.has(row.id)))
      setFound((current) => (current ? { ...current, items: current.items.filter((row) => !ids.has(row.id)) } : current))
      setAnchorId(null)
      setSelectedIds([])
      const at = rows.findIndex((row) => ids.has(row.id))
      if (at >= 0) {
        const kept = rows.filter((row) => !ids.has(row.id))
        const next = kept[Math.min(at, kept.length - 1)]?.id ?? null
        setSelectedId((current) => (current != null && ids.has(current) ? next : current))
      }
    }
    const deleted: ClipItem[] = []
    const t0 = performance.now()
    try {
      // One bridge call for the whole range: the host deletes in one transaction and compacts
      // once, so deleting 20 images shrinks the file instead of rewriting it 20 times.
      const result = (await host.delete({ ids: clips.map((clip) => clip.id) })) as
        | { deletedIds?: number[]; restorableIds?: number[] }
        | undefined
      const goneIds = new Set(
        Array.isArray(result?.deletedIds) && result.deletedIds.length > 0
          ? result.deletedIds
          : clips.map((clip) => clip.id),
      )
      for (const clip of clips) if (goneIds.has(clip.id)) deleted.push(clip)
      diag('delete', `id=${clips[0].id} n=${clips.length} ok=${deleted.length} ${elapsed(t0)}ms`)
      // The host also emits `deleted`; removing here keeps the rows gone even when it does not.
      // The count is owned by that event (it also covers a delete the page did not start).
      // Only text is undoable (the host never buffers images, and its buffer keeps only the newest 5);
      // use the host's restorable list so Ctrl+Z never offers a clip that cannot come back.
      const restorable = Array.isArray(result?.restorableIds) ? new Set(result.restorableIds) : null
      lastDeleted.current = deleted
        .filter((clip) => clip.kind !== 'image' && (restorable ? restorable.has(clip.id) : true))
        .map(undoEntry)
      if (lastDeleted.current.length === 0) lastDeleted.current = null
      drop(deleted)
      if (deleted.length > 0) tagCountsCache.current = null
      showToast(deleted.length === 1 ? 'Deleted' : `Deleted ${deleted.length} clips`, lastDeleted.current ? 'Press Ctrl+Z to restore it' : 'Deleted images cannot be restored')
    } catch (error) {
      diag('delete', `id=${clips[0].id} n=${clips.length} failed ${elapsed(t0)}ms`)
      if (deleted.length > 0) {
        lastDeleted.current = deleted.filter((clip) => clip.kind !== 'image').map(undoEntry)
        if (lastDeleted.current.length === 0) lastDeleted.current = null
        drop(deleted)
        showToast(
          `Deleted ${deleted.length} of ${clips.length}`,
          'The other clips could not be deleted. Press Ctrl+Z to restore the ones that were deleted.',
          true,
        )
      } else {
        lastDeleted.current = null
        showToast('Could not delete the clip', messageOf(error), true)
      }
    }
  }, [host, showToast])

  /** The dialog only opens for many clips; confirming deletes whatever it holds. */
  const confirmDelete = useCallback(() => {
    if (confirm) void deleteClips(confirm)
  }, [confirm, deleteClips])

  /** Programmatic filters (a chip or Ctrl+T) replace the query; only typed text survives a tab change. */
  const filterByTag = useCallback(
    (token: string | null) => {
      setImages(false)
      // Trailing space: the tag is done, so the `tag:` list stays closed.
      setSearchProgrammatic(token ? `${token} ` : clearTagTokens(search))
    },
    [search, setSearchProgrammatic],
  )

  /**
   * The shell calls Web.Focus() when the window appears. Land that focus on the selected row so
   * arrows, typing and Esc work from the first keystroke; a search field that already holds text
   * keeps its caret.
   */
  const focusRowsOnShow = useCallback(() => {
    if (editorOpen || settingsOpen || confirm != null || tabOverlay || rowMenu != null || countMenu != null || moveClip != null || tagClip != null || infoClip != null || storageNotice != null) return
    if (selectedId == null) return
    const active = document.activeElement
    const emptySearch = active === searchRef.current && search.trim() === ''
    if (active && active !== document.body && !emptySearch) return
    listRef.current?.focusSelected()
  }, [confirm, editorOpen, infoClip, moveClip, rowMenu, search, selectedId, settingsOpen, tabOverlay, tagClip])

  /**
   * A slow reopen lands back on the main list with keys ready: every parent-owned
   * popup is closed, the search is cleared (stale text with list focus made
   * Left/Right/Home/End look dead), then Inbox is shown with its 1st row selected.
   * The shell decides when (a "reset" event after >5s hidden); the page deliberately keeps no clock.
   * Per-tab cursor memory is cleared so every tab starts at its 1st row again.
   */
  const resetToMain = useCallback(() => {
    const t0 = performance.now()
    // The editor stays open: closing it here threw away unsaved edits after a >5 s trip to Excel.
    setSettingsOpen(false)
    setConfirm(null)
    setRowMenu(null)
    setMoveClip(null)
    setTagClip(null)
    setInfoClip(null)
    setStorageNotice(null)
    setImages(false)
    setLoadingTab(false)
    setTab(null)
    selByTab.current.clear()
    imagesPending.current = undefined
    setCountMenu(null)
    // The cleared-query reload stays parked: lastQuery is already empty, so the
    // query effect below early-returns and never fights this selection.
    searchSeq.current++
    lastQuery.current = ''
    setFound(null)
    setSearchProgrammatic('')
    setQuery('')
    setAnchorId(null)
    setSelectedIds([])
    // Instant paint from the last-known Inbox page, then refresh underneath so a
    // copy made while hidden is already the 1st row.
    const cached = itemsCache.current.get(cacheKeyOf(null))
    if (cached && cached.length > 0) {
      afterPaint((p) => diag('reset', `inbox row 1 painted from cache ${p} rows=${cached.length}`))
      setItems(cached)
      const first = cached[0].id
      setSelectedId(first)
      // Radix dialogs restore focus to their trigger on close; run after that.
      window.setTimeout(() => {
        listRef.current?.revealTop(first)
        listRef.current?.focusSelected()
      }, 50)
    } else {
      setLoadingTab(true)
      setItems([])
      setSelectedId(null)
    }
    const seq = ++tabSeq.current
    servedTab.current = { tab: null, seq }
    host
      .getItems({ tabId: null, offset: 0, limit: 1000 })
      .then((rows) => {
        if (servedTab.current?.seq === seq) servedTab.current = null
        if (seq !== tabSeq.current) return
        setLoadingTab(false)
        const fetched = elapsed(t0)
        afterPaint((p) => diag('reset', `inbox fetch ${fetched}ms rows=${rows.length} painted ${p}`))
        setItems(rows)
        const first = rows[0]?.id ?? null
        // The cached Inbox is already on screen during this refresh: a row picked in the meantime wins.
        const current = selByTab.current.get(cacheKeyOf(null))
        const keep = current != null && rows.some((row) => row.id === current) ? current : first
        setSelectedId(keep)
        if (keep != null) selByTab.current.set(cacheKeyOf(null), keep)
        if (keep != null) {
          window.setTimeout(() => {
            if (keep === first) listRef.current?.revealTop(first)
            listRef.current?.focusSelected()
          }, 50)
        } else {
          window.setTimeout(() => listRef.current?.focusSelected(), 50)
        }
      })
      .catch(() => {
        if (servedTab.current?.seq === seq) servedTab.current = null
        if (seq === tabSeq.current) setLoadingTab(false)
        window.setTimeout(() => listRef.current?.focusSelected(), 50)
      })
    void refreshTabs(true)
  }, [host, refreshTabs, setSearchProgrammatic])

  useEffect(() => {
    // diag.ts counts focus/blur flaps; this only acts on them.
    const onFocus = () => {
      focusRowsOnShow()
      // Every show re-reads the counts: a copy made while the window was hidden is already in the DB.
      void refreshTabs(true)
    }
    window.addEventListener('focus', onFocus)
    return () => window.removeEventListener('focus', onFocus)
  }, [focusRowsOnShow, refreshTabs])

  // A warm window is already focused when the page mounts, so no focus event follows: do it once.
  useEffect(() => {
    if (status !== 'ready') return
    const timer = window.setTimeout(() => listRef.current?.focusSelected(), 60)
    return () => window.clearTimeout(timer)
  }, [status])

  // Typed text whose results have not arrived yet: the list on screen still belongs to the old query, so a quick
  // Enter / Ctrl+digit is held and runs on the new results instead of pasting an unrelated row into Excel or Tally.
  const searchPending = search.trim() !== '' && found?.query !== search.trim()
  const pendingPaste = useRef<{ index: number | null; plain: boolean } | null>(null)
  useEffect(() => { pendingPaste.current = null }, [search]) // edited text after Enter: the held paste is void
  useEffect(() => {
    const want = pendingPaste.current
    if (!want || searchPending) return
    pendingPaste.current = null
    const clip = want.index == null ? selected : visible[want.index]
    if (clip) void pasteItem(clip, want.plain)
  }, [searchPending, selected, visible, pasteItem])

  useClipboardKeys({
    enabled: matrixEnabled,
    rows: visible,
    selectedId,
    search,
    searchRef,
    onSelect: selectSingle,
    onReveal: (id) => listRef.current?.reveal(id),
    onRangeExtend: extendSelection,
    onSearch: setSearchText,
    onSearchFocus: focusSearch,
    onPage: (direction) => listRef.current?.pageBy(direction),
    onSection: jumpSection,
    onMoveTab: moveToAdjacentTab,
    onTab: cycleTab,
    onPaste: (clip, plain) => {
      if (searchPending) pendingPaste.current = { index: clip === selected ? null : visible.indexOf(clip), plain }
      else void pasteItem(clip, plain)
    },
    onCopyHide: (clip) => {
      void copyAndHide(clip)
    },
    onEdit: () => selected && setEditorOpen(true),
    onOpenDefault: () => {
      if (selected && selected.kind !== 'files') void openInApp(selected)
    },
    onInfo: () => {
      if (!selected) return
      infoReturn.current = document.activeElement instanceof HTMLElement ? document.activeElement : null
      setInfoClip(selected)
    },
    onDelete: () => {
      if (!selected) return
      // Delete acts on the whole Shift+Up/Down range; every other action uses the cursor row.
      // One clip deletes at once; many ask first.
      const ids = selectedIds.length > 1 ? new Set(selectedIds) : null
      const clips = ids ? visible.filter((row) => ids.has(row.id)) : [selected]
      if (clips.length === 0) return
      if (clips.length === 1) {
        void deleteClips(clips)
        return
      }
      confirmReturn.current = document.activeElement instanceof HTMLElement ? document.activeElement : null
      setConfirm(clips)
    },
    onMove: () => {
      if (!selected) return
      moveReturn.current = document.activeElement instanceof HTMLElement ? document.activeElement : null
      setMoveClip(selected)
    },
    onTagPicker: () => {
      if (!selected) return
      tagReturn.current = document.activeElement instanceof HTMLElement ? document.activeElement : null
      setTagClip(selected)
    },
    onRestore: () => void undoDelete(),
    onPin: () => void pinItem(),
    onHide: () => void hideWindow(),
  })

  // Live capture must not disturb someone reading further down the history.
  useEffect(
    () =>
      host.onEvent(({ event, data }) => {
        if (event === 'reset') {
          diag('reset', 'received')
          // The shell hid more than 5s ago: land back on the main list, 1st row, keys ready.
          resetToMain()
          return
        }
        if (event === 'plainPaste') {
          // The global hotkey swallowed the page's own Ctrl+Shift+V: replay it through the one key matrix.
          const at = document.activeElement instanceof HTMLElement ? document.activeElement : document.body
          at.dispatchEvent(new KeyboardEvent('keydown', { key: 'V', ctrlKey: true, shiftKey: true, bubbles: true, cancelable: true }))
          return
        }
        if (event === 'captured') {
          const item = data as ClipItem | undefined
          if (!item || typeof item.id !== 'number') return
          diag('event', `captured id=${item.id} kind=${item.kind}`)
          tagCountsCache.current = null
          // Counts move for every capture, even one that belongs to another tab.
          void refreshTabs()
          const known = itemsRef.current.some((row) => row.id === item.id)
          const belongs = known || (tab === null ? item.tabId == null : item.tabId === tab)
          if (!belongs) return
          // A copy that already exists is reordered by the store; move that row and refresh its
          // fields instead of ignoring it. Selection is a separate id, so it does not move.
          setItems((rows) => moveToTop(rows, item))
          // A copy made while the window was closed is what the next open should start on, not the row
          // that happened to be selected before it.
          if (!document.hasFocus()) setSelectedId(item.id)
          // A query is a view over the same rows: only reorder the row when the results hold it.
          setFound((current) =>
            current && current.items.some((row) => row.id === item.id)
              ? { ...current, items: moveToTop(current.items, item) }
              : current,
          )
          return
        }
        if (event === 'skipped') {
          const reason = (data as { reason?: string } | undefined)?.reason
          showToast('Not saved', reason || 'This copy was not saved.')
          return
        }
        if (event === 'storage') {
          // The host re-checks on every popup open; the dialog asks once per run (owner decision:
          // copies keep saving, the notice advises, it never blocks).
          const s = data as { bytes?: number; limit?: number } | undefined
          if (typeof s?.bytes !== 'number' || typeof s?.limit !== 'number') return
          if (storageShown.current) return
          storageShown.current = true
          setStorageNotice({ bytes: s.bytes, limit: s.limit })
          return
        }
        if (event === 'hotkeyFailed') {
          const combo = (data as { combo?: string } | undefined)?.combo
          showToast(
            'Shortcut unavailable',
            combo ? `${combo} is already used by another app. Choose a different one in Settings.` : 'That shortcut is already used by another app. Choose a different one in Settings.',
          )
          return
        }
        if (event === 'themeChanged') {
          const next = (data as { theme?: string } | undefined)?.theme
          if (next === 'dark' || next === 'light') setTheme(next)
          return
        }
        if (event === 'clearFailed') {
          const reason = (data as { reason?: string } | undefined)?.reason
          showToast('Could not clear history', reason || 'Nothing was removed. Try again.', true)
          return
        }
        if (event === 'cleared') {
          // Counts and tabs live in init, not in a list page: reload the surface, not just the rows.
          void load()
          showToast('History cleared', 'Pinned clips and clips in your own tabs were kept.')
          return
        }
        if (event === 'corruptionRecovered') {
          // The host reloads the page in the same breath; this quiet note is for the moment before it does.
          const notice = (data as { notice?: string } | undefined)?.notice
          showToast('History recovered', notice || 'Clip could not read its history file, so it started a new, empty history. The old file was kept in the data folder.')
          return
        }
        if (event === 'deleted') {
          const id = (data as { id?: number } | undefined)?.id
          if (typeof id !== 'number') return
          tagCountsCache.current = null
          const at = visibleRef.current.findIndex((row) => row.id === id)
          if (at >= 0) {
            const rows = visibleRef.current.filter((row) => row.id !== id)
            setSelectedId((current) => (current === id ? rows[Math.min(at, rows.length - 1)]?.id ?? null : current))
            setSelectedIds((current) => current.filter((entry) => entry !== id))
            setAnchorId((current) => (current === id ? null : current))
          }
          setItems((rows) => rows.filter((row) => row.id !== id))
          setFound((current) =>
            current ? { ...current, items: current.items.filter((row) => row.id !== id), total: Math.max(0, current.total - 1) } : current,
          )
          void refreshTabs()
        }
      }),
    [applySettings, host, load, refreshTabs, reload, resetToMain, tab, showToast],
  )

  return (
    <Tooltip.Provider delayDuration={350}>
      <div className="app">
        <header className={clsx('topbar', !searchOpen && 'search-collapsed')}>
          <div className="brand">
            <span className="brand-mark">
              <LogoGlyph size={28} />
            </span>
            <div className="brand-text">
              <div className="brand-name">Clip</div>
            </div>
          </div>

          <div className="search">
            <IconSearch />
            <input
              ref={searchRef}
              value={search}
              onChange={(event) => setSearchText(event.target.value)}
              onFocus={() => setSearchFocused(true)}
              onBlur={() => setSearchFocused(false)}
              onKeyDown={(event) => {
                if (!suggestOpen) return
                // Ctrl+Tab / Ctrl+Shift+Tab cycle tabs from anywhere; never eat them as a tag pick.
                if (event.ctrlKey || event.metaKey) return
                if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                  // Nothing to walk: leave the key to the list instead of swallowing it.
                  if (suggestItems.length === 0) return
                  event.preventDefault()
                  event.stopPropagation()
                  const direction = event.key === 'ArrowDown' ? 1 : -1
                  setSuggestIndex(
                    (current) => (current + direction + suggestItems.length) % suggestItems.length,
                  )
                } else if (event.key === 'Enter' || (event.key === 'Tab' && !event.shiftKey)) {
                  const pick = suggestItems[suggestIndex]
                  if (!pick) return
                  event.preventDefault()
                  event.stopPropagation()
                  chooseTag(pick)
                } else if (event.key === 'Escape') {
                  // Close the list first; the window matrix clears the text on the next Esc.
                  event.preventDefault()
                  stopDialogEscape(event)
                  const at = search.search(/tag:/i)
                  if (at >= 0) {
                    const after = search.slice(at)
                    const end = after.search(/\s/)
                    setSearchText(
                      `${search.slice(0, at)}${end < 0 ? '' : after.slice(end)}`.replace(/\s+/g, ' '),
                    )
                  }
                }
              }}
              placeholder="Search clips…"
              aria-label="Search clips"
              aria-expanded={suggestOpen}
              aria-autocomplete="list"
              role="combobox"
              aria-controls="tag-suggest"
              aria-activedescendant={suggestOpen && suggestItems[suggestIndex] ? `tag-${suggestItems[suggestIndex]}` : undefined}
              spellCheck={false}
            />
            {suggestOpen && (
              <div className="suggest" role="listbox" id="tag-suggest" aria-label="Tags">
                {suggestItems.length === 0 ? (
                  <div className="suggest-empty">No matching tag</div>
                ) : (
                  suggestItems.map((name, index) => {
                    const count = tagCounts?.[name]
                    const frag = tagFrag ?? ''
                    const at = name.toLowerCase().indexOf(frag.toLowerCase())
                    return (
                      <div
                        key={name}
                        id={`tag-${name}`}
                        role="option"
                        aria-selected={index === suggestIndex}
                        className={clsx('suggest-row', index === suggestIndex && 'active')}
                        onMouseDown={(event) => event.preventDefault()}
                        onClick={() => chooseTag(name)}
                        onMouseEnter={() => setSuggestIndex(index)}
                      >
                        <span className="suggest-name">
                          {at >= 0 && frag.length > 0 ? (
                            <>
                              {name.slice(0, at)}
                              <mark className="hit">{name.slice(at, at + frag.length)}</mark>
                              {name.slice(at + frag.length)}
                            </>
                          ) : (
                            name
                          )}
                        </span>
                        <span className="suggest-count">{typeof count === 'number' ? `(${count})` : '(…)'}</span>
                      </div>
                    )
                  })
                )}
              </div>
            )}
            {search ? (
              <button
                className="icon-btn ghost"
                // 22 px: WCAG 2.5.8 passes via the spacing exception (lone target inside
                // the 34 px search box). Enlarge if neighbors ever crowd it.
                style={{ width: 22, height: 22, border: 0 }}
                onClick={() => setSearchText('')}
                aria-label="Clear search"
              >
                <IconClose />
              </button>
            ) : (
              <Keycaps combo={SHORTCUTS.search} className="search-key" />
            )}
          </div>

          <span className="spacer" />

          {today != null && today > 0 && (
            <span className="hint today-chip" style={{ marginRight: 2 }}>
              <span className="chip">
                <span className="dot" />
                {today} today
              </span>
            </span>
          )}

          <button
            className="icon-btn search-toggle"
            aria-label={searchOpen ? 'Collapse search' : 'Expand search'}
            aria-expanded={searchOpen}
            onClick={() => {
              const next = !searchOpen
              setSearchOpen(next)
              if (next) window.setTimeout(() => searchRef.current?.focus(), 0)
              // Collapsing back to the bare list: land on the selected row, not the toggle.
              else listRef.current?.focusSelected()
            }}
          >
            <IconSearch />
          </button>

          <Tooltip.Root>
            <Tooltip.Trigger asChild>
              <button
                className="icon-btn"
                onClick={() => {
                  setTheme(theme === 'light' ? 'dark' : 'light')
                  // A theme click strands focus on this button, where Up/Down is dead.
                  listRef.current?.focusSelected()
                }}
                aria-label="Toggle theme"
              >
                {theme === 'light' ? <IconMoon /> : <IconSun />}
              </button>
            </Tooltip.Trigger>
            <Tooltip.Portal>
              <Tooltip.Content className="tip" sideOffset={6}>
                {theme === 'light' ? 'Switch to dark' : 'Switch to light'}
                <Tooltip.Arrow className="tip-arrow" />
              </Tooltip.Content>
            </Tooltip.Portal>
          </Tooltip.Root>

          <Tooltip.Root>
            <Tooltip.Trigger asChild>
              <button
                className="icon-btn"
                onClick={() => {
                  settingsReturn.current = document.activeElement instanceof HTMLElement ? document.activeElement : null
                  setSettingsOpen(true)
                }}
                aria-label="Settings"
              >
                <IconSettings />
              </button>
            </Tooltip.Trigger>
            <Tooltip.Portal>
              <Tooltip.Content className="tip" sideOffset={6}>
                Settings
                <Tooltip.Arrow className="tip-arrow" />
              </Tooltip.Content>
            </Tooltip.Portal>
          </Tooltip.Root>
        </header>

        <main
          className={clsx('card', status !== 'ready' && 'counts-pending')}
          aria-busy={searching || loadingTab || status === 'loading' || undefined}
        >
          <div className="card-head">
            <TabStrip
              tabs={tabs}
              activeId={images ? IMAGES_TAB : tab}
              onSelect={chooseTab}
              onCreate={createTab}
              onRename={renameTab}
              onDelete={deleteTab}
              onReorder={reorderTabs}
              onOverlayChange={setTabOverlay}
            />
            <span className="spacer" />
            {searchActive && <span className="chip accent">Filtered</span>}
            {searching && searchBusyVisible && visible.length > 0 && (
              <span className="search-busy" role="status" aria-live="polite">Searching…</span>
            )}
            <span
              className="t-meta shown-count"
              title={
                status !== 'ready'
                  ? 'Loading clips'
                  : activeSearch
                    ? `${visible.length.toLocaleString()} of ${activeSearch.total.toLocaleString()} matches on screen · Right-click to delete shown`
                    : `${tabCount.toLocaleString()} clips in ${tabLabel} · Right-click to delete shown`
              }
              onContextMenu={(event) => {
                event.preventDefault()
                if (visible.length === 0) return
                setCountMenu({ x: event.clientX, y: event.clientY })
              }}
            >
              {status !== 'ready' ? '' : activeSearch ? `${visible.length.toLocaleString()}/${activeSearch.total.toLocaleString()}` : tabCount.toLocaleString()}
            </span>
          </div>

          {status === 'loading' && loadBusyVisible && (
            <div className="list-wrap">
              <div className="empty">
                <div className="empty-inner">
                  <span className="empty-art" aria-hidden="true">
                    <IconEmptyStack />
                  </span>
                  <div className="empty-title">Loading history…</div>
                  <div className="empty-sub">Reading your saved clips.</div>
                </div>
              </div>
            </div>
          )}

          {status === 'error' && (
            <div className="list-wrap">
              <div className="empty">
                <div className="empty-inner">
                  <span className="empty-art" aria-hidden="true">
                    <IconWarning />
                  </span>
                  <div className="empty-title">Could not load clipboard history</div>
                  <div className="empty-sub">{loadError}</div>
                  <button className="btn" style={{ marginTop: 12 }} onClick={load}>
                    Retry
                  </button>
                </div>
              </div>
            </div>
          )}

          {status === 'ready' && (
              <ClipList
                ref={listRef}
                clips={visible}
                selectedId={selectedId}
                selectedIds={selectedIds}
                timeFormat={timeFormat}
                hidePins={pinnedTab}
                showGroups={tab === null}
                onSelect={selectSingle}
                onCopy={copyItem}
                onContextMenu={(clip, x, y) => setRowMenu({ clip, x, y })}
                onTag={(id) => {
                  setImages(false)
                  // Trailing space: the tag is done, so the `tag:` list stays closed.
                  setSearchProgrammatic(`${tagToken(id)} `)
                  focusSearch()
                }}
                getThumb={host.getImagePreview ?? host.getThumb}
                getImage={host.getImage ?? host.getThumb}
                getItem={host.getItem}
                getItemPreview={host.getItemPreview}
                emptyTitle={emptyTitle}
                emptySub={emptySub}
                highlight={highlight}
                maxLines={settings.previewLines}
              />
            )}

          <div className="footer">
            <div className="footer-left">
              <span className="t-meta">{images ? 'Image results' : searchActive ? `Results for “${query}”` : tab === null ? 'Clipboard history' : `${tabLabel} history`}</span>
              {activeSearch && activeSearch.unknownTags.length > 0 && (
                <span
                  className="tag-hint"
                  title={`No tag named ${activeSearch.unknownTags.map((tag) => `“${tag}”`).join(', ')}. Searched as text.`}
                >
                  No tag named {activeSearch.unknownTags.map((tag) => `“${tag}”`).join(', ')}. Searched as text.
                </span>
              )}
            </div>
            <span className="spacer" />
            <div className="footer-right">
              <span className="hint">
                <Keycaps combo={SHORTCUTS.paste} /> paste
              </span>
              <span className="hint">
                <Keycaps combo={SHORTCUTS.filterTag} /> tags
              </span>
              <span className="hint">
                <Keycaps combo={SHORTCUTS.copy} /> copy
              </span>
              <span className="hint">
                <Keycaps combo={SHORTCUTS.plainPaste} /> plain
              </span>
              <span className="hint">
                <Keycaps combo={SHORTCUTS.close} /> {search ? 'clear' : 'hide'}
              </span>
            </div>
          </div>
        </main>
      </div>

      <SettingsDialog
        open={settingsOpen}
        onOpenChange={(open) => {
          setSettingsOpen(open)
          // The dialog hands focus back to its header button, where Up/Down is dead.
          // The main window's keyboard belongs to the list, so land on the selected row.
          if (!open) window.setTimeout(() => listRef.current?.focusSelected(), 50)
        }}
        settings={settings}
        appName={init?.name}
        appVersion={init?.version}
        onPreviewTheme={setTheme}
        onZoom={applyZoom}
        onSave={saveSettings}
        onClearHistory={() => void clearHistory()}
        onStorageUsage={host.storageUsage}
        onOpenDataFolder={() => void openDataFolder()}
        onExit={() => host.exitApp().catch((error) => showToast('Could not exit Clip', messageOf(error), true))}
        onReadSettings={host.getConfig}
        onPreviewToast={(draft) => {
          host.previewNotification(draft).catch((error) => showToast('Could not preview the notification', messageOf(error), true))
        }}
        returnFocus={settingsReturn}
      />

      <DeleteConfirm
        clips={confirm}
        onCancel={() => setConfirm(null)}
        onConfirm={() => void confirmDelete()}
        returnFocus={confirmReturn}
      />

      {rowMenu && (
        <RowMenu
          clip={rowMenu.clip}
          targets={moveDestinations}
          x={rowMenu.x}
          y={rowMenu.y}
          canSave={exportOptions(rowMenu.clip).length > 0}
          canOpen={rowMenu.clip.kind !== 'files'}
          links={peekLinks(rowMenu.clip.id)}
          onCopyLink={(text, what) => {
            setRowMenu(null)
            host.copyText(text).then(
              () => showToast('Link copied', what),
              (error) => showToast('Could not copy the link', messageOf(error), true),
            )
          }}
          onEdit={() => {
            setRowMenu(null)
            setEditorOpen(true)
          }}
          onCopy={() => {
            const clip = rowMenu.clip
            setRowMenu(null)
            void copyItem(clip)
          }}
          onSaveAs={() => {
            const clip = rowMenu.clip
            setRowMenu(null)
            void saveClip(clip, exportFormat(clip))
          }}
          onDelete={() => {
            const clip = rowMenu.clip
            setRowMenu(null)
            void deleteClips([clip])
          }}
          onOpenDefault={() => {
            const clip = rowMenu.clip
            setRowMenu(null)
            void openInApp(clip)
          }}
          onInfo={() => {
            const clip = rowMenu.clip
            setRowMenu(null)
            infoReturn.current = document.activeElement instanceof HTMLElement ? document.activeElement : null
            setInfoClip(clip)
          }}
          onMove={(tabId) => {
            const clip = rowMenu.clip
            setRowMenu(null)
            void moveClipToTab(clip, tabId)
          }}
          onClose={() => setRowMenu(null)}
        />
      )}

      {countMenu && visible.length > 0 && (
        <>
          <div
            aria-hidden
            style={{ position: 'fixed', inset: 0, zIndex: 79 }}
            onClick={() => setCountMenu(null)}
            onContextMenu={(event) => {
              event.preventDefault()
              setCountMenu(null)
            }}
          />
          <div
            className="popover ctx-menu"
            role="menu"
            aria-label="Shown clips"
            style={{
              position: 'fixed',
              // Clamp to the viewport like the row menu does: the count lives at the
              // card's right edge, so an anchored menu would clip off-screen.
              left: Math.max(8, Math.min(countMenu.x, window.innerWidth - 244)),
              top: Math.max(8, Math.min(countMenu.y, window.innerHeight - 60)),
              zIndex: 80,
            }}
            onKeyDown={(event) => {
              if (event.key !== 'Escape') return
              event.preventDefault()
              stopDialogEscape(event)
              setCountMenu(null)
              listRef.current?.focusSelected()
            }}
          >
            <button
              type="button"
              className="ctx-item danger"
              role="menuitem"
              autoFocus
              onClick={() => {
                const clips = [...visible]
                setCountMenu(null)
                if (clips.length === 1) {
                  void deleteClips(clips)
                  return
                }
                confirmReturn.current = document.activeElement instanceof HTMLElement ? document.activeElement : null
                setConfirm(clips)
              }}
            >
              <span className="ctx-label">
                {searchActive ? `Delete ${visible.length.toLocaleString()} filtered…` : `Delete ${visible.length.toLocaleString()} shown…`}
              </span>
            </button>
          </div>
        </>
      )}

      <MovePicker
        clip={moveClip}
        targets={moveDestinations}
        onChoose={(tabId) => {
          if (moveClip) void moveClipToTab(moveClip, tabId)
        }}
        onClose={() => setMoveClip(null)}
        returnFocus={moveReturn}
      />

      <TagPicker
        clip={tagClip}
        query={search}
        onChoose={filterByTag}
        onClose={() => setTagClip(null)}
        returnFocus={tagReturn}
      />

      <ClipInfo
        clip={infoClip}
        timeFormat={timeFormat}
        onClose={() => setInfoClip(null)}
        returnFocus={infoReturn}
      />

      <StorageNotice
        notice={storageNotice}
        onClose={() => setStorageNotice(null)}
      />

      {editorOpen && editorClip && (
        <EditorOverlay
          key={editorClip.id}
          clip={editorClip}
          timeFormat={timeFormat}
          getItem={host.getItem}
          getItemPreview={host.getItemPreview}
          getImage={host.getImage ?? host.getThumb}
          onSave={(html, text) => host.saveEditor({ id: editorClip.id, html, text })}
          onSaveAs={(format) => saveClip(editorClip, format)}
          onOpenInApp={() => openInApp(editorClip)}
          onCopyText={(text) => host.copyText(text)}
          onCopyImage={(png) => host.copyImage(png)}
          onOpenLink={(href) =>
            host.openLink(href).catch((error) => showToast('Could not open the link', messageOf(error), true))
          }
          onReOcr={editorClip.kind === 'image' ? () => host.reOcr({ id: editorClip.id }) : undefined}
          onSaved={() => {
            // The row is still mounted with the pre-edit body; drop it before the reload.
            forgetBody(editorClip.id)
            void reload()
            showToast('Clip saved', `${editorClip.app} · ${editorClip.title}`)
          }}
          onClose={() => setEditorOpen(false)}
        />
      )}

      <div className="toast-region" aria-live="polite">
        {toasts.map((toast) => (
          <ToastView key={toast.id} toast={toast} onDismiss={dismissToast} />
        ))}
      </div>
    </Tooltip.Provider>
  )
}
