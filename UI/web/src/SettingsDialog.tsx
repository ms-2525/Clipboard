import { useCallback, useEffect, useRef, useState, type RefObject } from 'react'
import clsx from 'clsx'
import * as Dialog from '@radix-ui/react-dialog'
import * as Switch from '@radix-ui/react-switch'
import * as Slider from '@radix-ui/react-slider'
import * as RadioGroup from '@radix-ui/react-radio-group'
import * as Progress from '@radix-ui/react-progress'
import { messageOf, type HostSettings, type NotificationPreviewDraft, type SaveConfigResult, type SettingsPatch } from './host'
import { formatBytes } from './ClipInfo'
import { Keycaps, SHORTCUTS, shortcutSections } from './shortcuts'
import { stopDialogEscape } from './useDialogBehaviour'
import { IconBell, IconChevron, IconClose, IconDatabase, IconInfo, IconKeyboard, IconMonitor, IconMoon, IconSettings, IconSun, LogoGlyph } from './icons'

interface Props {
  open: boolean
  onOpenChange: (open: boolean) => void
  settings: HostSettings
  /** Product name/version from the host assembly (init); About hides the line when absent. */
  appName?: string
  appVersion?: string
  /** Applies a theme immediately so the dialog previews its own choice. */
  onPreviewTheme: (theme: 'light' | 'dark') => void
  /** Zoom is live: it applies and persists as soon as it changes. */
  onZoom: (zoom: number) => void
  onSave: (patch: SettingsPatch) => Promise<SaveConfigResult>
  onClearHistory: () => void
  /** Shows %APPDATA%\Clip (database, config, logs) in Explorer — same folder as the tray menu. */
  onOpenDataFolder: () => void
  /** Ends Clip (same as the tray's Exit). */
  onExit: () => void
  /** Fresh clip.db usage for the Clear row; advisory, so a failure simply shows no readout. */
  onStorageUsage: () => Promise<{ bytes: number; limit: number }>
  /**
   * Live settings read on open. "Start on login" is the tray's Startup-folder shortcut, which can be
   * switched from the tray menu while this dialog is closed, so the switch must not trust the snapshot
   * the page loaded at startup.
   */
  onReadSettings?: () => Promise<HostSettings>
  /** Shows the real native toast at its real coordinates with the unsaved draft settings. */
  onPreviewToast: (draft: NotificationPreviewDraft) => void
  /** The Settings button; Radix has no Trigger here, so close restores focus to it explicitly. */
  returnFocus?: RefObject<HTMLElement | null>
}

const ZOOM_MIN = 75
const ZOOM_MAX = 100
const ZOOM_STEP = 5

/**
 * This Radix build focuses the next radio during keydown, before its document
 * listener arms the "arrow just pressed" check, so the item never becomes checked.
 * Apply the value on the way down; roving focus still moves with the same key.
 */
function arrowPick<T extends string>(current: T, options: readonly T[], key: string): T | null {
  const dir = key === 'ArrowRight' || key === 'ArrowDown' ? 1 : key === 'ArrowLeft' || key === 'ArrowUp' ? -1 : 0
  if (dir === 0) return null
  const index = options.indexOf(current)
  const at = index < 0 ? 0 : index
  return options[(at + dir + options.length) % options.length]
}

/** Modifier order the host's parser accepts (and the one the old settings used). */
const MODIFIERS = ['Ctrl', 'Alt', 'Shift', 'Win'] as const

/** KeyboardEvent → "Ctrl+Shift+V", the combo string HotKeyWindow parses. */
function comboOf(event: KeyboardEvent): string | null {
  const key = event.key
  if (key === 'Control' || key === 'Alt' || key === 'Shift' || key === 'Meta') return null
  let name = key
  if (/^[a-z]$/i.test(key)) name = key.toUpperCase()
  else if (/^[0-9]$/.test(key) === true) name = key
  else if (key === ' ') name = 'Space'
  else if (key === '+') name = '='
  else if (key === 'Escape' || key === 'Tab' || key === 'Enter' || key === 'Backspace') return null
  else if (/^F\d{1,2}$/i.test(key)) name = key.toUpperCase()
  else if (key.length > 1) name = key[0].toUpperCase() + key.slice(1).toLowerCase()
  const mods = MODIFIERS.filter((mod) =>
    mod === 'Ctrl' ? event.ctrlKey || event.metaKey : mod === 'Alt' ? event.altKey : mod === 'Shift' ? event.shiftKey : false,
  )
  if (mods.length === 0) return null
  return [...mods, name].join('+')
}

type Section = 'general' | 'appearance' | 'shortcuts' | 'notifications' | 'storage' | 'about'

const SECTIONS: { id: Section; label: string; icon: React.ComponentType }[] = [
  { id: 'general', label: 'General', icon: IconSettings },
  { id: 'appearance', label: 'Appearance', icon: IconSun },
  { id: 'shortcuts', label: 'Shortcuts', icon: IconKeyboard },
  { id: 'notifications', label: 'Notifications', icon: IconBell },
  { id: 'storage', label: 'Storage', icon: IconDatabase },
  { id: 'about', label: 'About', icon: IconInfo },
]

/** Corners the host accepts (Core also allows "center" for a hand-edited config; the dialog offers corners only). */
const NOTIF_POSITIONS = [
  { value: 'bottom-right', label: 'Bottom right' },
  { value: 'bottom-left', label: 'Bottom left' },
  { value: 'top-right', label: 'Top right' },
  { value: 'top-left', label: 'Top left' },
] as const

export function SettingsDialog({ open, onOpenChange, settings, appName, appVersion, onPreviewTheme, onZoom, onSave, onClearHistory, onOpenDataFolder, onExit, onPreviewToast, onStorageUsage, onReadSettings, returnFocus }: Props) {
  const [autostart, setAutostart] = useState(settings.startOnLogin)
  const [diagnosticLogs, setDiagnosticLogs] = useState(settings.diagnosticLogs)
  const [cap, setCap] = useState(settings.maxItems)
  const [rowLines, setRowLines] = useState(settings.previewLines)
  const [showImagesInAll, setShowImagesInAll] = useState(settings.showImagesInAll)
  const [seconds, setSeconds] = useState(settings.notification.durationSec)
  const [notifWidth, setNotifWidth] = useState(settings.notification.width)
  const [notifHeight, setNotifHeight] = useState(settings.notification.height)
  const [mainMonitorOnly, setMainMonitorOnly] = useState(settings.notification.mainMonitorOnly)
  const [notifEnabled, setNotifEnabled] = useState(settings.notification.enabled)
  const [notifPosition, setNotifPosition] = useState(settings.notification.position)
  const [storageFailed, setStorageFailed] = useState(false)
  const [themeChoice, setThemeChoice] = useState(settings.themeChoice)
  const [zoomDraft, setZoomDraft] = useState(settings.uiZoom)
  const [timeFormat, setTimeFormat] = useState(settings.timeFormat)
  const [hotkey, setHotkey] = useState(settings.hotkey)
  const [plainHotkey, setPlainHotkey] = useState(settings.hotkeyPlain)
  const [capturing, setCapturing] = useState<'open' | 'plain' | null>(null)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState('')
  const [confirmClear, setConfirmClear] = useState(false)
  const [confirmExit, setConfirmExit] = useState(false)
  const [storage, setStorage] = useState<{ bytes: number; limit: number } | null>(null)
  const [section, setSection] = useState<Section>('general')
  const captureRef = useRef<HTMLButtonElement>(null)
  const bodyRef = useRef<HTMLDivElement>(null)
  const navRef = useRef<HTMLDivElement>(null)
  const confirmRef = useRef<HTMLDivElement>(null)
  const wasOpen = useRef(false)
  /** True once a save has committed: the close that follows must not undo the new theme. */
  const committed = useRef(false)
  // The fade is the scroll affordance: it is present exactly while content remains below.
  const [more, setMore] = useState(false)
  // The scroll gutter exists only while the body really scrolls (a 10px reserve would skew the pane).
  const [scrolls, setScrolls] = useState(false)
  const [navMore, setNavMore] = useState(false)
  const measure = useCallback(() => {
    const body = bodyRef.current
    if (body) {
      setMore(body.scrollHeight - body.scrollTop - body.clientHeight > 4)
      setScrolls(body.scrollHeight > body.clientHeight + 1)
    }
    const nav = navRef.current
    if (nav) setNavMore(nav.scrollWidth - nav.scrollLeft - nav.clientWidth > 4)
  }, [])

  // The values the drafts were seeded from. Dirty is measured against this snapshot, not the live
  // prop: the prop can still be the pre-init defaults when the dialog opens on a cold start, and
  // comparing against it would invent unsaved changes (and let Save persist those defaults).
  const baseRef = useRef(settings)
  /** The prop snapshot last seeded, separate from baseRef which live reads also move ahead. */
  const seededRef = useRef(settings)
  const draftRef = useRef({ autostart, diagnosticLogs, notifEnabled })
  draftRef.current = { autostart, diagnosticLogs, notifEnabled }

  const resetDrafts = useCallback((s: HostSettings) => {
    draftRef.current = { autostart: s.startOnLogin, diagnosticLogs: s.diagnosticLogs, notifEnabled: s.notification.enabled }
    setAutostart(s.startOnLogin)
    setDiagnosticLogs(s.diagnosticLogs)
    setCap(s.maxItems)
    setRowLines(s.previewLines)
    setShowImagesInAll(s.showImagesInAll)
    setSeconds(s.notification.durationSec)
    setNotifWidth(s.notification.width)
    setNotifHeight(s.notification.height)
    setMainMonitorOnly(s.notification.mainMonitorOnly)
    setNotifEnabled(s.notification.enabled)
    setNotifPosition(s.notification.position)
    setStorageFailed(false)
    setThemeChoice(s.themeChoice)
    setTimeFormat(s.timeFormat)
    setHotkey(s.hotkey)
    setPlainHotkey(s.hotkeyPlain)
    setCapturing(null)
    setSaving(false)
    setError('')
    setConfirmClear(false)
    setConfirmExit(false)
  }, [])

  // Every open starts from the saved values; a live zoom change must not reset the draft underneath.
  useEffect(() => {
    if (open && !wasOpen.current) {
      resetDrafts(settings)
      baseRef.current = settings
      seededRef.current = settings
      setStorage(null)
      setSection('general')
      committed.current = false
      // Advisory readout: a failure leaves the Clear row without a usage figure, never an error.
      void onStorageUsage()
        .then(setStorage)
        .catch(() => setStorageFailed(true))
    }
    wasOpen.current = open
  }, [open, settings, onStorageUsage, resetDrafts])

  // The tray can switch "Start on login" while this dialog is shut, so that one switch is re-read live
  // on every open rather than trusting the snapshot the page loaded at startup. Anything else the user
  // may have started editing meanwhile is left alone.
  useEffect(() => {
    if (!open) return
    let live = true
    void onReadSettings?.()
      .then((current) => {
        if (!live) return
        const base = baseRef.current
        const drafts = draftRef.current
        // Only refresh a field the user has not edited since the dialog opened; its base moves
        // with it so live tray changes never read as unsaved changes. A touched field keeps its
        // draft and its old base, so it still counts as dirty.
        const startOnLogin = drafts.autostart === base.startOnLogin
        const diagnosticLogs = drafts.diagnosticLogs === base.diagnosticLogs
        const notifEnabled = drafts.notifEnabled === base.notification.enabled
        if (startOnLogin) setAutostart(current.startOnLogin)
        if (diagnosticLogs) setDiagnosticLogs(current.diagnosticLogs)
        if (notifEnabled) setNotifEnabled(current.notification.enabled)
        baseRef.current = {
          ...base,
          startOnLogin: startOnLogin ? current.startOnLogin : base.startOnLogin,
          diagnosticLogs: diagnosticLogs ? current.diagnosticLogs : base.diagnosticLogs,
          notification: {
            ...base.notification,
            enabled: notifEnabled ? current.notification.enabled : base.notification.enabled,
          },
        }
      })
      .catch(() => {}) // advisory: keep the snapshot when the host cannot answer
    return () => {
      live = false
    }
  }, [open, onReadSettings])

  // Re-measure when the dialog opens, a section changes, a group expands or the window resizes.
  useEffect(() => {
    if (!open) return
    const frame = requestAnimationFrame(() => {
      // An inline confirm at the bottom of a narrow pane must stay visible once its row expands.
      if (confirmClear || confirmExit) confirmRef.current?.scrollIntoView({ block: 'nearest' })
      measure()
    })
    window.addEventListener('resize', measure)
    return () => {
      cancelAnimationFrame(frame)
      window.removeEventListener('resize', measure)
    }
  }, [open, section, confirmClear, confirmExit, error, capturing, measure])

  // Hotkey capture: the field takes the next chord, Esc cancels the capture only (not the dialog).
  useEffect(() => {
    if (!open || !capturing) return
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.preventDefault()
        stopDialogEscape(event)
        setCapturing(null)
        return
      }
      event.preventDefault()
      event.stopPropagation()
      const combo = comboOf(event)
      if (!combo) return
      if (capturing === 'open') setHotkey(combo)
      else setPlainHotkey(combo)
      setError('')
      setCapturing(null)
    }
    window.addEventListener('keydown', onKey, true)
    return () => window.removeEventListener('keydown', onKey, true)
  }, [open, capturing])

  const pickTheme = (choice: 'light' | 'dark' | 'system') => {
    setThemeChoice(choice)
    // System previews too: resolve it the way the OS would, so no radio goes dead on screen.
    onPreviewTheme(choice === 'system' ? (window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light') : choice)
  }

  /**
   * Radix calls this for Cancel, Close, Esc and the save path. A theme picked for preview is a
   * draft: leaving without saving puts the saved theme back, so Cancel really cancels.
   */
  const requestOpenChange = (next: boolean) => {
    setCapturing(null)
    if (!next) {
      if (!committed.current && themeChoice !== settings.themeChoice) onPreviewTheme(settings.theme)
      committed.current = false
    }
    onOpenChange(next)
  }

  // Keep the thumb still while dragging: applying zoom rescales the dialog under the pointer.
  // The draft shows the percentage; the host zooms once, when the slider is released.
  useEffect(() => {
    setZoomDraft(settings.uiZoom)
  }, [open, settings.uiZoom])

  const pickZoom = (zoom: number) => {
    setCapturing(null)
    onZoom(zoom)
  }

  const pickSection = (next: Section) => {
    setSection(next)
    setCapturing(null)
    // Keep the pane's scroll position at the top when switching sections.
    bodyRef.current?.scrollTo({ top: 0 })
  }

  // Zoom is excluded: it applies and persists the moment it moves, so it is never an unsaved draft.
  const base = baseRef.current
  const sectionDirty: Partial<Record<Section, boolean>> = {
    general: autostart !== base.startOnLogin || diagnosticLogs !== base.diagnosticLogs,
    appearance:
      themeChoice !== base.themeChoice ||
      timeFormat !== base.timeFormat ||
      rowLines !== base.previewLines ||
      showImagesInAll !== base.showImagesInAll,
    shortcuts: hotkey !== base.hotkey || plainHotkey !== base.hotkeyPlain,
    notifications:
      notifEnabled !== base.notification.enabled ||
      notifPosition !== base.notification.position ||
      seconds !== base.notification.durationSec ||
      notifWidth !== base.notification.width ||
      notifHeight !== base.notification.height ||
      mainMonitorOnly !== base.notification.mainMonitorOnly,
    storage: cap !== base.maxItems,
  }
  const dirty = Object.values(sectionDirty).some(Boolean)

  // Cold start: the dialog can open before the host's saved settings arrive, seeding drafts from
  // defaults. While the draft is still untouched, re-seed it from the real values when they land;
  // once the user edits anything, their draft wins and the snapshot stays put.
  useEffect(() => {
    if (!open || dirty || seededRef.current === settings) return
    resetDrafts(settings)
    baseRef.current = settings
    seededRef.current = settings
  }, [open, settings, dirty, resetDrafts])

  /** Resolves true only when everything saved and the dialog closed. */
  const save = async (): Promise<boolean> => {
    if (saving) return false
    setSaving(true)
    setError('')
    try {
      const result = await onSave({
        theme: themeChoice,
        timeFormat,
        maxItems: cap,
        previewLines: rowLines,
        showImagesInAll,
        uiZoom: settings.uiZoom,
        hotkey,
        hotkeyPlain: plainHotkey,
        startOnLogin: autostart,
        diagnosticLogs,
        notification: { enabled: notifEnabled, position: notifPosition, durationSec: seconds, width: notifWidth, height: notifHeight, mainMonitorOnly },
      })
      if (result.hotkeyError) {
        // The host kept the bindings that still work; say which ones are live and leave the dialog open.
        setHotkey(result.config.hotkey)
        setPlainHotkey(result.config.hotkeyPlain)
        setError(result.hotkeyError)
        setSection('shortcuts')
        setConfirmExit(false)
        return false
      }
      committed.current = true
      onOpenChange(false)
      return true
    } catch (failure) {
      // The banner above the footer carries the message; jumping sections would hide the draft that failed.
      setError(messageOf(failure))
      setConfirmExit(false)
      return false
    } finally {
      setSaving(false)
    }
  }

  return (
    <>
    <Dialog.Root open={open} onOpenChange={requestOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content
          className="dialog settings"
          aria-describedby="settings-desc"
          aria-modal="true"
          onEscapeKeyDown={(event) => {
            stopDialogEscape(event)
            // One Esc, one layer: an inline confirm takes the first Esc, Settings stays open.
            if (confirmClear || confirmExit) {
              event.preventDefault()
              setConfirmClear(false)
              setConfirmExit(false)
            }
          }}
          onCloseAutoFocus={(event) => {
            // Radix restores focus to a Dialog.Trigger; this dialog has none, so name the button.
            event.preventDefault()
            returnFocus?.current?.focus()
          }}
        >
          <div className="dialog-head">
            <div className="grow">
              <Dialog.Title className="t-title">
                Settings
              </Dialog.Title>
              <Dialog.Description id="settings-desc" className="t-sec tight">
                Clip runs in the tray and keeps your history on this PC.
              </Dialog.Description>
            </div>
            <Dialog.Close asChild>
              <button className="icon-btn ghost" aria-label="Close settings">
                <IconClose />
              </button>
            </Dialog.Close>
          </div>

          <div className="dialog-body-wrap">
            <div className={clsx('dialog-body', scrolls && 'scrolling')} ref={bodyRef} onScroll={measure}>
              <div className="settings-shell">
                <nav className={clsx('settings-nav', navMore && 'fade-right')} aria-label="Settings sections" ref={navRef} onScroll={measure}>
                  {SECTIONS.map(({ id, label, icon: Icon }) => (
                    <button
                      key={id}
                      type="button"
                      className="settings-nav-item"
                      data-on={section === id}
                      aria-current={section === id ? 'page' : undefined}
                      onClick={() => pickSection(id)}
                    >
                      <Icon />
                      {label}
                      {sectionDirty[id] && (
                        <>
                          <span className="nav-dirty" aria-hidden="true" />
                          <span className="sr-only"> (unsaved changes)</span>
                        </>
                      )}
                    </button>
                  ))}
                </nav>

                <div className="settings-pane" key={section}>
                  {section === 'general' && (
                    <>
                      <div className="settings-pane-head">
                        <div className="t-title">General</div>
                        <div className="t-sec">How Clip starts, and what it records to help fix problems.</div>
                      </div>
                      <div className="set-group">
                        <div className="set-subtitle">Startup</div>
                        <div className="set-row">
                          <div className="grow">
                            <div className="label">Start on login</div>
                            <div className="t-sec">Start Clip automatically when you sign in to Windows.</div>
                          </div>
                          <Switch.Root className="switch" checked={autostart} onCheckedChange={setAutostart} aria-label="Start on login">
                            <span className="thumbdot" />
                          </Switch.Root>
                        </div>
                        <div className="t-sec set-note">Clip always starts hidden in the tray. Open it with your shortcut — see Shortcuts.</div>
                      </div>

                      <div className="set-group">
                        <div className="set-subtitle">Diagnostics</div>
                        <div className="set-row">
                          <div className="grow">
                            <div className="label">Diagnostic logs</div>
                            <div className="t-sec">Saves technical notes about speed and paste problems, in the data folder (see Storage), to help fix them. Turning this off stops the log threads and uses fewer resources.</div>
                          </div>
                          <Switch.Root className="switch" checked={diagnosticLogs} onCheckedChange={setDiagnosticLogs} aria-label="Diagnostic logs">
                            <span className="thumbdot" />
                          </Switch.Root>
                        </div>
                      </div>
                    </>
                  )}

                  {section === 'shortcuts' && (
                    <>
                      <div className="settings-pane-head">
                        <div className="t-title">Shortcuts</div>
                        <div className="t-sec">The two shortcuts that work in any app, and every key the list answers to.</div>
                      </div>
                      <div className="set-group">
                        <div className="set-subtitle">Global</div>
                        <div className="set-row">
                          <div className="grow">
                            <div className="label">Open Clip shortcut</div>
                            <div className="t-sec">
                              {capturing === 'open' ? (
                                <>Press the new shortcut. <Keycaps combo={SHORTCUTS.close} /> keeps the current one.</>
                              ) : 'Click the keys, then press the new shortcut.'}
                            </div>
                          </div>
                          <button
                            ref={captureRef}
                            className={clsx('btn ghost hotkey-field', capturing === 'open' && 'capturing')}
                            onClick={() => {
                              setError('')
                              setCapturing((on) => (on === 'open' ? null : 'open'))
                            }}
                            onBlur={() => {
                              if (capturing === 'open') setCapturing(null)
                            }}
                            aria-label="Change the open Clip shortcut"
                          >
                            {capturing === 'open' ? 'Press keys…' : <Keycaps combo={hotkey} />}
                          </button>
                        </div>
                        <div className="set-row">
                          <div className="grow">
                            <div className="label">Plain-text paste shortcut</div>
                            <div className="t-sec">
                              {capturing === 'plain' ? (
                                <>Press the new shortcut. <Keycaps combo={SHORTCUTS.close} /> keeps the current one.</>
                              ) : 'Pastes the newest clip as plain text, without opening the list.'}
                            </div>
                          </div>
                          <button
                            className={clsx('btn ghost hotkey-field', capturing === 'plain' && 'capturing')}
                            onClick={() => {
                              setError('')
                              setCapturing((on) => (on === 'plain' ? null : 'plain'))
                            }}
                            onBlur={() => {
                              if (capturing === 'plain') setCapturing(null)
                            }}
                            aria-label="Change the plain-text paste shortcut"
                          >
                            {capturing === 'plain' ? 'Press keys…' : <Keycaps combo={plainHotkey} />}
                          </button>
                        </div>
                      </div>
                      {/* The globals are edited above; the matrix below repeats only the fixed in-list keys. */}
                      <div className="shortcut-groups">
                        {shortcutSections(hotkey, plainHotkey)
                          .filter((group) => group.title !== 'Global')
                          .map((group) => (
                            <div className="set-group" key={group.title}>
                              <div className="set-subtitle">{group.title}</div>
                              {group.entries.map((entry) => (
                                <div className="set-row" key={entry.combo + entry.label}>
                                  <div className="grow">
                                    <div className="label readonly">{entry.label}</div>
                                  </div>
                                  <Keycaps combo={entry.combo} />
                                </div>
                              ))}
                            </div>
                          ))}
                      </div>
                    </>
                  )}

                  {section === 'appearance' && (
                    <>
                      <div className="settings-pane-head">
                        <div className="t-title">Appearance</div>
                        <div className="t-sec">Theme previews live; App size applies when you let go and saves at once; the rest saves with the button.</div>
                      </div>
                      <div className="set-group">
                        <div className="set-subtitle">Theme</div>
                        <RadioGroup.Root
                          className="radio-row"
                          value={themeChoice}
                          onValueChange={(value) => pickTheme(value as 'light' | 'dark' | 'system')}
                          aria-label="Theme"
                          onKeyDownCapture={(event) => {
                            const next = arrowPick(themeChoice, ['light', 'dark', 'system'] as const, event.key)
                            if (next) pickTheme(next)
                          }}
                        >
                          <RadioGroup.Item className="radio-card" value="light" data-on={themeChoice === 'light'}>
                            <IconSun />
                            Light
                          </RadioGroup.Item>
                          <RadioGroup.Item className="radio-card" value="dark" data-on={themeChoice === 'dark'}>
                            <IconMoon />
                            Dark
                          </RadioGroup.Item>
                          <RadioGroup.Item className="radio-card" value="system" data-on={themeChoice === 'system'}>
                            <IconMonitor />
                            System
                          </RadioGroup.Item>
                        </RadioGroup.Root>
                      </div>
                      <div className="set-group">
                        <div className="set-subtitle">List display</div>
                        <div className="set-row">
                          <div className="grow">
                            <div className="label">Row preview lines</div>
                            <div className="t-sec">Wrapped lines shown per clip; images stay fixed.</div>
                          </div>
                          <Slider.Root className="slider" min={1} max={20} step={1} value={[rowLines]} onValueChange={([value]) => setRowLines(value)}>
                            <Slider.Track className="slider-track">
                              <Slider.Range className="slider-range" />
                            </Slider.Track>
                            <Slider.Thumb className="slider-thumb" aria-label="Row preview lines" />
                          </Slider.Root>
                          <span className="set-value">{rowLines}</span>
                        </div>
                        <div className="set-row">
                          <div className="grow">
                            <div className="label">Show images in Inbox</div>
                            <div className="t-sec">When off, image clips appear only in the Images tab.</div>
                          </div>
                          <Switch.Root className="switch" checked={showImagesInAll} onCheckedChange={setShowImagesInAll} aria-label="Show images in Inbox">
                            <span className="thumbdot" />
                          </Switch.Root>
                        </div>
                        <div className="set-row">
                          <div className="grow">
                            <div className="label">Time format</div>
                            <div className="t-sec">Show times in the list as 24-hour or 12-hour.</div>
                          </div>
                          <RadioGroup.Root
                            className="radio-inline"
                            value={timeFormat}
                            onValueChange={(value) => setTimeFormat(value as '12h' | '24h')}
                            aria-label="Time format"
                            onKeyDownCapture={(event) => {
                              const next = arrowPick(timeFormat, ['24h', '12h'] as const, event.key)
                              if (next) setTimeFormat(next)
                            }}
                          >
                            <RadioGroup.Item className="radio-card" value="24h" data-on={timeFormat === '24h'}>
                              24-hour
                            </RadioGroup.Item>
                            <RadioGroup.Item className="radio-card" value="12h" data-on={timeFormat === '12h'}>
                              12-hour
                            </RadioGroup.Item>
                          </RadioGroup.Root>
                        </div>
                      </div>
                      <div className="set-group">
                        <div className="set-subtitle">Zoom</div>
                        <div className="set-row">
                          <div className="grow">
                            <div className="label">App size</div>
                            <div className="t-sec">Scales Clip's window; lower fits more.</div>
                          </div>
                          <Slider.Root
                            className="slider"
                            min={ZOOM_MIN}
                            max={ZOOM_MAX}
                            step={ZOOM_STEP}
                            value={[zoomDraft]}
                            onValueChange={([value]) => setZoomDraft(value)}
                            onValueCommit={([value]) => pickZoom(value)}
                          >
                            <Slider.Track className="slider-track">
                              <Slider.Range className="slider-range" />
                            </Slider.Track>
                            {/* The thumb is the slider. A label on the root never reaches it. */}
                            <Slider.Thumb className="slider-thumb" aria-label="App size" aria-valuetext={`${zoomDraft}%`} />
                          </Slider.Root>
                          <span className="set-value">{zoomDraft}%</span>
                        </div>
                        <div className="t-sec set-note">
                          Applies on release and saves. <Keycaps combo={SHORTCUTS.zoomStep} /> step 5%; <Keycaps combo={SHORTCUTS.zoomReset} /> resets.
                        </div>
                      </div>
                    </>
                  )}

                  {section === 'notifications' && (
                    <>
                      <div className="settings-pane-head">
                        <div className="t-title">Notifications</div>
                        <div className="t-sec">The small confirmation that appears after each copy.</div>
                      </div>
                      <div className="set-group">
                        <div className="set-subtitle">Copy confirmation</div>
                        <div className="set-row">
                          <div className="grow">
                            <div className="label">Show notifications</div>
                            <div className="t-sec">A short notification confirms each copy.</div>
                          </div>
                          <Switch.Root className="switch" checked={notifEnabled} onCheckedChange={setNotifEnabled} aria-label="Show notifications">
                            <span className="thumbdot" />
                          </Switch.Root>
                        </div>
                        <div className="set-row" data-disabled={notifEnabled ? undefined : 'true'}>
                          <div className="grow">
                            <div className="label">Seconds to display</div>
                            <div className="t-sec">How long the toast stays on screen.</div>
                          </div>
                          <Slider.Root className="slider" min={1} max={10} step={1} value={[seconds]} onValueChange={([value]) => setSeconds(value)} disabled={!notifEnabled}>
                            <Slider.Track className="slider-track">
                              <Slider.Range className="slider-range" />
                            </Slider.Track>
                            <Slider.Thumb className="slider-thumb" aria-label="Seconds to display" />
                          </Slider.Root>
                          <span className="set-value">{seconds}s</span>
                        </div>
                        <div className="set-row" data-disabled={notifEnabled ? undefined : 'true'}>
                          <div className="grow">
                            <div className="label">Maximum width</div>
                            <div className="t-sec">How wide the notification can get.</div>
                          </div>
                          <Slider.Root className="slider" min={240} max={900} step={10} value={[notifWidth]} onValueChange={([value]) => setNotifWidth(value)} disabled={!notifEnabled}>
                            <Slider.Track className="slider-track">
                              <Slider.Range className="slider-range" />
                            </Slider.Track>
                            <Slider.Thumb className="slider-thumb" aria-label="Maximum width" />
                          </Slider.Root>
                          <span className="set-value">{notifWidth} px</span>
                        </div>
                        <div className="set-row" data-disabled={notifEnabled ? undefined : 'true'}>
                          <div className="grow">
                            <div className="label">Maximum height</div>
                            <div className="t-sec">How tall the notification can get; short text stays short.</div>
                          </div>
                          <Slider.Root className="slider" min={60} max={700} step={10} value={[notifHeight]} onValueChange={([value]) => setNotifHeight(value)} disabled={!notifEnabled}>
                            <Slider.Track className="slider-track">
                              <Slider.Range className="slider-range" />
                            </Slider.Track>
                            <Slider.Thumb className="slider-thumb" aria-label="Maximum height" />
                          </Slider.Root>
                          <span className="set-value">{notifHeight} px</span>
                        </div>
                        <div className="set-row" data-disabled={notifEnabled ? undefined : 'true'}>
                          <div className="grow">
                            <div className="label">Position</div>
                            <div className="t-sec">Which corner of the screen the notification appears in.</div>
                          </div>
                          <RadioGroup.Root
                            className="radio-inline radio-corners"
                            value={notifPosition}
                            onValueChange={setNotifPosition}
                            aria-label="Position"
                            disabled={!notifEnabled}
                            onKeyDownCapture={(event) => {
                              const next = arrowPick(notifPosition, NOTIF_POSITIONS.map((p) => p.value) as unknown as readonly string[], event.key)
                              if (next) setNotifPosition(next)
                            }}
                          >
                            {NOTIF_POSITIONS.map((p) => (
                              <RadioGroup.Item key={p.value} className="radio-card" value={p.value} data-on={notifPosition === p.value}>
                                {p.label}
                              </RadioGroup.Item>
                            ))}
                          </RadioGroup.Root>
                        </div>
                        <div className="set-row" data-disabled={notifEnabled ? undefined : 'true'}>
                          <div className="grow">
                            <div className="label">Show on main monitor only</div>
                            <div className="t-sec">Off: appears on the monitor you copied from. On: always on your main monitor.</div>
                          </div>
                          <Switch.Root className="switch" checked={mainMonitorOnly} onCheckedChange={setMainMonitorOnly} aria-label="Show on main monitor only" disabled={!notifEnabled}>
                            <span className="thumbdot" />
                          </Switch.Root>
                        </div>
                        <div className="set-row">
                          <div className="grow">
                            <div className="label">Preview notification</div>
                            <div className="t-sec">Shows a real one with these settings, before you save.</div>
                          </div>
                          <button className="btn ghost sm" disabled={!notifEnabled} onClick={() => onPreviewToast({ width: notifWidth, height: notifHeight, durationSec: seconds, position: notifPosition, mainMonitorOnly })} type="button">
                            Preview
                          </button>
                        </div>
                      </div>
                    </>
                  )}

                  {section === 'storage' && (
                    <>
                      <div className="settings-pane-head">
                        <div className="t-title">Storage</div>
                        <div className="t-sec">How much Clip keeps, and where it lives on this PC.</div>
                      </div>
                      <div className="set-group">
                        <div className="set-subtitle">How much to keep</div>
                        <div className="set-row">
                          <div className="grow">
                            <div className="label">History limit</div>
                            <div className="t-sec">Oldest unpinned clips are removed first. Text clips and images each keep up to this many.</div>
                          </div>
                          <Slider.Root className="slider" min={100} max={1000} step={100} value={[cap]} onValueChange={([value]) => setCap(value)}>
                            <Slider.Track className="slider-track">
                              <Slider.Range className="slider-range" />
                            </Slider.Track>
                            <Slider.Thumb className="slider-thumb" aria-label="History limit" />
                          </Slider.Root>
                          <span className="set-value">{cap.toLocaleString()}</span>
                        </div>
                      </div>
                      <div className="set-group">
                        <div className="set-subtitle">Local database</div>
                        {storageFailed && <div className="t-sec set-note">Could not read the database size right now.</div>}
                        {storage && storage.limit > 0 && (
                          <div className="storage-meter">
                            <Progress.Root
                              className="storage-meter-track"
                              aria-label="Clip database usage"
                              max={storage.limit}
                              value={Math.min(storage.bytes, storage.limit)}
                            >
                              <Progress.Indicator
                                className="storage-meter-fill"
                                style={{ width: '100%', transform: `translateX(-${(100 - Math.min(100, (storage.bytes / storage.limit) * 100)).toFixed(1)}%)` }}
                              />
                            </Progress.Root>
                            <div className="t-sec">
                              {formatBytes(storage.bytes)} of {formatBytes(storage.limit)} used
                            </div>
                          </div>
                        )}
                        <div className="set-row">
                          <div className="grow">
                            <div className="label">Data folder</div>
                            <div className="t-sec">Database, settings and logs live here.</div>
                          </div>
                          <button className="btn sm" onClick={onOpenDataFolder}>
                            Open…
                          </button>
                        </div>
                      </div>
                      <div className="set-group">
                        <div className="set-subtitle">Clear history</div>
                        {confirmClear ? (
                          <div className="set-row" role="group" aria-label="Clear history" ref={confirmRef}>
                            <div className="grow">
                              <div className="label">Delete all clips in Inbox and Images?</div>
                              <div className="t-sec">Pinned clips and clips in your own tabs stay. This cannot be undone.</div>
                            </div>
                            <button className="btn ghost sm" onClick={() => setConfirmClear(false)}>
                              Keep clips
                            </button>
                            <button
                              className="btn danger sm"
                              onClick={() => {
                                setConfirmClear(false)
                                requestOpenChange(false)
                                onClearHistory()
                              }}
                            >
                              Delete clips
                            </button>
                          </div>
                        ) : (
                          <div className="set-row">
                            <div className="grow">
                              <div className="label">Clear history</div>
                              <div className="t-sec">Delete all clips in Inbox and Images; pinned clips and clips in your own tabs stay.</div>
                            </div>
                            <button className="btn sm" onClick={() => setConfirmClear(true)}>
                              Clear…
                            </button>
                          </div>
                        )}
                      </div>
                    </>
                  )}

                  {section === 'about' && (
                    <>
                      <div className="settings-pane-head">
                        <div className="t-title">About</div>
                        <div className="t-sec">Build info, known limits, and ending the app.</div>
                      </div>
                      <div className="about-card">
                        <span className="brand-mark">
                          <LogoGlyph size={28} />
                        </span>
                        <div className="grow">
                          <div className="about-name">
                            {appName || 'Clip'}
                            {appVersion && <span className="about-version">Version {appVersion}</span>}
                          </div>
                          <div className="t-sec">Clipboard history for Windows. Lives in the tray and keeps your copies on this PC only.</div>
                        </div>
                      </div>
                      <div className="set-group">
                        <div className="set-subtitle">Known limits</div>
                        <ul className="limit-list">
                          <li>Colour emoji may show as boxes in Clip. The copied text is not changed.</li>
                          <li>Formatting from Google Docs, Notion or a web page is simplified when pasted back into those apps. The words stay.</li>
                          <li>Text read from images is only there to help you find them. Never rely on it for amounts.</li>
                          <li>Excel drops leading zeros (007 becomes 7) when it opens a CSV file. Clip saves the file correctly.</li>
                        </ul>
                      </div>
                      <div className="set-group">
                        <div className="set-subtitle">App</div>
                        {confirmExit ? (
                          <div className="set-row" role="group" aria-label="Exit Clip" ref={confirmRef}>
                            <div className="grow">
                              <div className="label">Exit Clip? It stops keeping your copies until you start it again.</div>
                            </div>
                            <button className="btn ghost sm" onClick={() => setConfirmExit(false)} autoFocus>
                              Cancel
                            </button>
                            <button className="btn sm" onClick={onExit} disabled={saving}>
                              Exit without saving
                            </button>
                            <button className="btn primary sm" onClick={() => void save().then((saved) => saved && onExit())} disabled={saving}>
                              {saving ? 'Saving…' : 'Save and exit'}
                            </button>
                          </div>
                        ) : (
                          <div className="set-row">
                            <div className="grow">
                              <div className="label">Exit Clip</div>
                              <div className="t-sec">Stops Clip keeping your copies until you start it again. The tray icon goes with it.</div>
                            </div>
                            <button className="btn sm" onClick={() => setConfirmExit(true)}>
                              Exit Clip…
                            </button>
                          </div>
                        )}
                      </div>
                    </>
                  )}
                </div>
              </div>
            </div>
            {more && (
              <div className="scroll-fade" aria-hidden="true">
                <IconChevron />
              </div>
            )}
          </div>

          {error && (
            <div className="settings-error" role="alert">
              {error}
            </div>
          )}
          <div className="dialog-foot">
            <span className="spacer" />
            <Dialog.Close asChild>
              <button className="btn ghost">
                Cancel <Keycaps combo={SHORTCUTS.close} />
              </button>
            </Dialog.Close>
            <button className="btn primary" onClick={() => void save()} disabled={saving || !dirty}>
              {saving ? 'Saving…' : 'Save changes'}
            </button>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
    </>
  )
}
