import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import clsx from 'clsx'
import * as Dialog from '@radix-ui/react-dialog'
import { EditorContent, useEditor } from '@tiptap/react'
import { Extension, type Editor } from '@tiptap/core'
import { EditorState } from '@tiptap/pm/state'
import StarterKit from '@tiptap/starter-kit'
import { BackgroundColor, Color, FontFamily, FontSize, TextStyle } from '@tiptap/extension-text-style'
import Highlight from '@tiptap/extension-highlight'
import { TableKit } from '@tiptap/extension-table'
import { ExcelTableCell, ExcelTableHeader, ExcelTableRow, primeSheetFrom } from './excelTable'
import TaskList from '@tiptap/extension-task-list'
import TaskItem from '@tiptap/extension-task-item'
import { EditorToolbar, type EditorPop } from './EditorToolbar'
import { EditorConfirm } from './EditorConfirm'
import { BreakMarks, handleBreakBackspace } from './breakMarks'
import { ClipImage } from './clipImage'
import { EditorLinkCard } from './EditorLinkCard'
import { EditorImageMenu } from './EditorImageMenu'
import { cfHtmlFragment } from './rich'
import { documentTextOf, isTableText, tableShape, tsvTableHtml } from './tsvTable'
import type { ClipBody, ClipItem, ItemPreview } from './host'
import { formatTime, type TimeFormat } from './format'
import { IconCheck, IconClose, IconWarning } from './icons'
import { stopDialogEscape } from './useDialogBehaviour'
import { Keycaps, SHORTCUTS } from './shortcuts'

interface Props {
  clip: ClipItem
  timeFormat: TimeFormat
  getItem: (id: number) => Promise<ClipBody | null>
  /** Power Query head for large clips: top rows + exact totals, never the full multi-MB body. */
  getItemPreview?: (id: number, maxRows?: number) => Promise<ItemPreview | null>
  /** Full image for image clips; the OCR text below is what F2 is for. */
  getImage?: (id: number) => Promise<string | null>
  onSave: (html: string, text: string) => Promise<{ saved: boolean; error?: string }>
  /** The main window's Export: the host shows the dialog and toasts; never throws. */
  onSaveAs: (format: string) => Promise<void>
  /** The host opens the stored clip in its default app and toasts; never throws. */
  onOpenInApp: () => Promise<void>
  /** Re-runs Windows OCR over the stored image; throws with the user-facing reason on failure. */
  onReOcr?: () => Promise<{ text: string; words: number }>
  /** Link card: plain address on the clipboard; rejects with the user-facing reason. */
  onCopyText: (text: string) => Promise<void>
  /** One picture from the body, as PNG bytes. Capture stores a new image clip. */
  onCopyImage: (pngBase64: string) => Promise<void>
  /** Link card: open a web or mail address; the caller toasts a failure. */
  onOpenLink: (href: string) => void
  onClose: () => void
  onSaved: () => void
}

const escapeHtml = (s: string) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')

/** Plain text becomes paragraphs. Spaces at the start of a line are part of the copy. */
const textToHtml = (text: string) =>
  (text || '')
    .split(/\r?\n/)
    .map((line) => `<p>${escapeHtml(line)}</p>`)
    .join('')

/** Plain text keeps every space. Rich HTML still uses the editor's normal collapse. */
const plainContent = { emitUpdate: false, parseOptions: { preserveWhitespace: 'full' as const } }

/**
 * A clip with no HTML table body: cells still have to be cells. A tab-separated grid becomes a real
 * table so the browser aligns the columns and an edit keeps them (the save path writes TSV back out);
 * anything else stays paragraphs, exactly as before.
 */
const bodyToHtml = (text: string) => (isTableText(text) ? tsvTableHtml(text) ?? textToHtml(text) : textToHtml(text))

const kindLabel = (kind: ClipItem['kind']) =>
  kind === 'rich'
    ? 'Rich text'
    : kind === 'image'
      ? 'Image'
      : kind === 'files'
        ? 'Files'
        : kind === 'sheet'
          ? 'Spreadsheet'
          : 'Text'

/**
 * The stored text plane. HTML carries the look; this is what plain paste, search, .txt, CSV and .md
 * export read, so a hard break (Excel's Alt+Enter) and a merged cell's columns must survive here
 * too, not only in the markup.
 */
const bodyTextOf = (editor: Editor): string => documentTextOf(editor.getJSON(), editor.schema)

/** The host refuses these too; the page refuses first so a bad body never leaves the browser. */
const MAX_HTML = 2_000_000

/**
 * Pasted HTML carries the font on the block (<p style="font-family…">), not only on spans.
 * The list keeps block styles (rich.tsx preserves them on every element) but TipTap marks
 * only read spans — without this the same clip renders in two different fonts.
 */
const ClipBlockFont = Extension.create({
  name: 'clipBlockFont',
  addGlobalAttributes() {
    return [
      {
        types: ['paragraph', 'heading', 'blockquote', 'bulletList', 'orderedList', 'listItem', 'taskItem', 'codeBlock'],
        attributes: {
          fontFamily: {
            default: null,
            parseHTML: (element) => element.style.fontFamily || null,
            renderHTML: (attributes) => (attributes.fontFamily ? { style: `font-family: ${attributes.fontFamily}` } : {}),
          },
          fontSize: {
            default: null,
            parseHTML: (element) => element.style.fontSize || null,
            renderHTML: (attributes) => (attributes.fontSize ? { style: `font-size: ${attributes.fontSize}` } : {}),
          },
        },
      },
    ]
  },
})

export function EditorOverlay({ clip, timeFormat, getItem, getItemPreview, getImage, onSave, onSaveAs, onOpenInApp, onReOcr, onCopyText, onCopyImage, onOpenLink, onClose, onSaved }: Props) {
  const [dirty, setDirty] = useState(false)
  const [confirmDiscard, setConfirmDiscard] = useState(false)
  const [confirmConvert, setConfirmConvert] = useState(false)
  const [size, setSize] = useState(14)
  const [pop, setPop] = useState<EditorPop>(null)
  /** Break-mark visibility (¶/↵): off by default so the editor opens exactly as before. */
  const [showBreaks, setShowBreaks] = useState(false)
  const [loading, setLoading] = useState(true)
  /** Delayed cue: fast clips never flash a loading label; only a read that takes time shows it. */
  const [loadingCue, setLoadingCue] = useState(false)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState('')
  const [imgSrc, setImgSrc] = useState<string | null>(null)
  const [imgPending, setImgPending] = useState(false)
  /** A successful save stays confirmed until the next edit or close; it is a state, never a timer. */
  const [saved, setSaved] = useState(false)
  const showSaved = saved && !dirty && !confirmDiscard && !confirmConvert
  /** Bumped on every editor update: the count must move on each keystroke, not only when `dirty` flips. */
  const [revision, setRevision] = useState(0)
  const baseline = useRef('')
  /** Bumped on every successful save: a body read that started before it is stale and must not land. */
  const saveSeq = useRef(0)
  /** Clip id whose body is on screen: a same-id refresh must not clobber fresh typing. */
  const loadedId = useRef<number | null>(null)
  /** Power Query head for large clips: exact totals while only 500 rows render. Never saved back. */
  const [preview, setPreview] = useState<ItemPreview | null>(null)
  const isLarge = (clip.truncated ? clip.remainingChars + (clip.text?.length ?? 0) : 0) > 100_000
  const readOnlyPreview = isLarge && preview != null && preview.truncated
  // Captured during the first render, before Radix moves focus into the dialog.
  const returnFocus = useRef<HTMLElement | null>(document.activeElement instanceof HTMLElement ? document.activeElement : null)

  const editor = useEditor({
    extensions: [
      StarterKit.configure({
        link: { openOnClick: false },
        // No trailing paragraph after lists: the extra blank line below a list
        // is never created, and tables/code keep theirs (cursor escape hatch).
        trailingNode: { notAfter: ['bulletList', 'orderedList', 'taskList'] },
      }),
      TextStyle,
      Color,
      BackgroundColor,
      FontFamily,
      FontSize,
      ClipBlockFont,
      Highlight.configure({ multicolor: true }),
      // Excel's cell fills/rules live in a <style> block; the stock cell keeps none of it.
      TableKit.configure({
        table: { resizable: false },
        tableCell: false,
        tableHeader: false,
        tableRow: false,
      }),
      ExcelTableCell,
      ExcelTableHeader,
      ExcelTableRow,
      TaskList,
      TaskItem.configure({ nested: true }),
      BreakMarks,
      ClipImage,
    ],
    content: '',
    autofocus: false,
    editorProps: {
      // Down-arrow through a long clip keeps the caret this far inside the scrollport,
      // so the last line never hides behind the foot + bottom breathing room.
      scrollThreshold: 80,
      scrollMargin: 80,
      // An empty trailing paragraph after a list (or table) cannot be joined by stock
      // Backspace, so the blank line strands; delete it and land at the end of the list.
      handleKeyDown: (view, event) => handleBreakBackspace(view, event),
    },
    onUpdate: ({ editor: instance }) => {
      setDirty(instance.getHTML() !== baseline.current)
      // The confirmation belongs to the last save; any edit makes it stale.
      setSaved(false)
      setRevision((value) => value + 1)
    },
  })

  // Large heads are read-only by construction: the toolbar writes HTML into the doc, so hiding it
  // (plus non-editable below) blocks rich-text edits that would freeze on 50k rows or silently
  // fork the stored body. Paste/copy/export/Open-in-app still use the full stored body.
  // Guarded to large only: calling setEditable on every small-clip open marked the doc dirty and
  // broke F2-to-close (e2e keyboard.spec 174/294/330/409), so the small-clip path stays untouched.
  useEffect(() => {
    if (!editor || !readOnlyPreview) return
    editor.setEditable(false)
  }, [editor, readOnlyPreview])

  useEffect(() => {
    if (!editor) return
    // A save owns the document while it runs: cancelling the read here (the cleanup below) means a
    // body fetched before the save can never land on top of the saved one. The effect runs again
    // once `saving` is false, and then the saved body is what it reads.
    if (saving) return
    // A same-clip refresh (the post-save reload) racing fresh keystrokes must not
    // wipe them: typing wins, and the next save persists it. Checked up front so
    // the skip never strands the loading state.
    if (clip.id === loadedId.current && editor.getHTML() !== baseline.current) return
    let cancelled = false
    // A read that started before a save landed is stale even if no keystroke arrived.
    const seq = saveSeq.current
    // The document as it stood when the read started. A save landing a moment ago opens a window
    // where the body is still identical, so the guard above cannot see the keystroke that arrives
    // while getItem is in flight; comparing again after the await does.
    const before = editor.getHTML()
    // Only the first open shows a loading state. A refresh of the clip already on screen must stay
    // silent: swapping the editor for a loader blurs it, and keystrokes typed during that beat are
    // lost before the reload puts the body back.
    const firstLoad = loadedId.current !== clip.id
    if (firstLoad) {
      setLoading(true)
      setError('')
    }
    void (async () => {
      // Large clips open the Power Query head (top 500 rows + exact totals), never the full
      // multi-MB body: TipTap would freeze on 50k rows, and saving a head would destroy data.
      // Paste/copy/export/Open-in-app still use the full stored body, so display is capped, data is not.
      if (isLarge && getItemPreview) {
        try {
          const head = await getItemPreview(clip.id, 500)
          if (cancelled || saveSeq.current !== seq) return
          if (editor.getHTML() !== before) {
            if (firstLoad) setLoading(false)
            return
          }
          if (head) {
            setPreview(head)
            setLoadedClip({ id: clip.id, text: head.text ?? clip.text ?? '' })
            const html = bodyToHtml(head.text ?? clip.text ?? '')
            primeSheetFrom(html)
            if (editor.getHTML() !== html) {
              editor.commands.setContent(html || '<p></p>', plainContent)
              editor.view.updateState(
                EditorState.create({ schema: editor.schema, doc: editor.state.doc, plugins: editor.state.plugins }),
              )
            }
            // Read-only head: no baseline to get dirty against, and no caret steal for a preview.
            baseline.current = editor.getHTML()
            loadedId.current = clip.id
            setDirty(false)
            if (firstLoad) setLoading(false)
            return
          }
        } catch {
          // Fall through to the full-body path below (small clips keep editing in full).
        }
      }
      setPreview(null)
      let body: ClipBody | null = null
      try {
        body = await getItem(clip.id)
      } catch {
        // A body the host cannot read still opens: the list preview is the best text there is.
      }
      if (cancelled || saveSeq.current !== seq) {
        if (firstLoad) setLoading(false)
        return
      }
      // Typing that landed while the read was in flight wins over the stored body: it is
      // unsaved work, and the next save persists it.
      if (editor.getHTML() !== before) {
        if (firstLoad) setLoading(false)
        return
      }
      setLoadedClip({ id: clip.id, text: body?.text ?? clip.text ?? '' })
      // getItem carries the whole stored body (never the list preview), so a truncated clip edits in full.
      // An image clip's body is the words under the picture. Stored HTML is a previous editor snapshot
      // and was hiding a later correction, so the image editor always opens from the text.
      const copiedPlain = clip.kind === 'image' || !body?.html
      const html =
        clip.kind === 'image'
          ? bodyToHtml(body?.text ?? clip.text ?? '')
          : body?.html
            ? cfHtmlFragment(body.html)
            : bodyToHtml(body?.text ?? clip.text ?? '')
      // Excel keeps every cell's look in a <style> block; resolve it before the cells are parsed,
      // or each td arrives without its class and the grid opens unstyled.
      primeSheetFrom(html)
      // A same-clip refresh (the list reloading after a save) must not rewrite an identical
      // document or move the caret: the save already wrote exactly this body, and stealing focus
      // mid-typing put the next keystrokes at the start of the clip.
      if (editor.getHTML() !== html) {
        editor.commands.setContent(html || '<p></p>', copiedPlain ? plainContent : { emitUpdate: false })
        // The programmatic load is not an undo step: rebuild the state with the same
        // doc and plugins so a clean Ctrl+Z is a no-op instead of wiping the body.
        editor.view.updateState(
          EditorState.create({ schema: editor.schema, doc: editor.state.doc, plugins: editor.state.plugins }),
        )
      }
      baseline.current = editor.getHTML()
      loadedId.current = clip.id
      setDirty(false)
      if (firstLoad) {
        setLoading(false)
        requestAnimationFrame(() => editor.commands.focus('start'))
      }
    })()
    return () => {
      cancelled = true
    }
  }, [clip.id, clip.kind, clip.text, editor, getItem, getItemPreview, isLarge, saving])

  // Image clips: the picture on top, the OCR text below it in the editor.
  useEffect(() => {
    if (clip.kind !== 'image' || !getImage) {
      setImgSrc(null)
      setImgPending(false)
      return
    }
    let cancelled = false
    setImgSrc(null)
    setImgPending(true)
    void getImage(clip.id)
      .then((url) => {
        if (cancelled) return
        setImgSrc(url)
        setImgPending(false)
      })
      .catch(() => {
        // The OCR text below is the point of F2; a missing picture must not hide it.
        if (!cancelled) setImgPending(false)
      })
    return () => {
      cancelled = true
    }
  }, [clip.id, clip.kind, getImage])

  const requestClose = useCallback(() => {
    if (saving) return
    // Same cascade as Esc: the first press opens the one leave prompt (it also covers the
    // file-list-to-text warning), the next one discards and closes. Never more than two presses.
    if (confirmDiscard || !dirty) {
      onClose()
      return
    }
    setConfirmConvert(false)
    setConfirmDiscard(true)
  }, [confirmDiscard, dirty, onClose, saving])

  // F2 toggles the editor: from the list it opens, and here it closes. Only a dirty body asks
  // about discarding; a clean one just closes.
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'F2') return
      event.preventDefault()
      requestClose()
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [requestClose])

  // Esc cascade: popover → discard prompt → close. Radix owns the keystroke and the focus trap.
  const onEscape = useCallback(
    (event: KeyboardEvent) => {
      // The window key matrix re-subscribes the moment this close commits, while the same
      // keystroke is still bubbling to the window: without this it would hide the whole app.
      event.preventDefault()
      stopDialogEscape(event)
      if (pop) setPop(null)
      else requestClose()
    },
    [pop, requestClose],
  )

  /** Writes the editor body to the store; true when the stored clip now matches the screen. Never closes. */
  const persist = useCallback(async (): Promise<boolean> => {
    if (!editor || saving || loading) return false
    // A large-clip head is read-only by construction: saving 500 rows would destroy the rest.
    if (readOnlyPreview) {
      setError('Large clips open as a read-only preview. Use Open in app to see all of it. Paste still pastes everything.')
      return false
    }
    // Compare the live document with the baseline, not the dirty flag: right after Re-read
    // the flag can lag one render behind setContent, and a Ctrl+S in that window must save.
    if (editor.getHTML() === baseline.current) return true
    const html = editor.getHTML()
    const text = bodyTextOf(editor)
    if (!text.trim()) {
      setError('The editor has no text, so nothing was saved.')
      return false
    }
    if (html.length > MAX_HTML) {
      setError('This clip is too large to save (over 2 MB of formatted text).')
      return false
    }
    if (/<script/i.test(html)) {
      setError('Clip cannot save content that contains a script.')
      return false
    }
    setSaving(true)
    setError('')
    try {
      const result = await onSave(html, text)
      if (!result.saved) {
        setError(result.error || 'The clip could not be saved.')
        setSaving(false)
        return false
      }
      // The baseline is the snapshot that was just written, never the live document: a keystroke
      // that landed while the host was saving is unsaved work, and the post-save reload must skip
      // it instead of wiping it.
      baseline.current = html
      saveSeq.current += 1
      setLoadedClip({ id: clip.id, text })
      setDirty(editor.getHTML() !== html)
      setConfirmConvert(false)
      // A stale leave prompt would turn the next close into a silent discard.
      setConfirmDiscard(false)
      setSaved(true)
      onSaved()
      setSaving(false)
      return true
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure))
      setSaving(false)
      return false
    }
  }, [dirty, editor, loading, onSave, onSaved, saving])

  const save = useCallback(async () => {
    // A file list pastes as files; saving turns it into plain text, so ask first.
    // Ctrl+S / Save clip persist and stay open; Esc or Cancel closes. The green bar confirms the write.
    if (clip.kind === 'files' && dirty && !confirmConvert) {
      setConfirmDiscard(false)
      setConfirmConvert(true)
      return
    }
    await persist()
  }, [clip.kind, confirmConvert, dirty, persist])

  // The leave prompt already says a file list becomes text, so this writes without a second ask.
  // The prompt hides first so a failed save's error bar is visible and the editor stays open.
  const saveAndClose = useCallback(async () => {
    setConfirmDiscard(false)
    if (await persist()) onClose()
  }, [persist, onClose])

  const keepEditing = useCallback(() => {
    setConfirmDiscard(false)
    editor?.commands.focus()
  }, [editor])

  // Open in app / Export act on the stored clip, so a dirty editor is written first; a failed
  // write aborts before the host is asked. Both callbacks toast and never throw.
  const openHere = useCallback(async () => {
    if (await persist()) await onOpenInApp()
  }, [persist, onOpenInApp])

  const saveHereAs = useCallback(async () => {
    if (await persist()) await onSaveAs('auto')
  }, [persist, onSaveAs])

  const [reReading, setReReading] = useState(false)

  /** Re-runs OCR over the stored image and shows the fresh text. Does not write the clip. */
  const reRead = useCallback(async () => {
    if (!editor || saving || loading || reReading || !onReOcr) return
    setReReading(true)
    setError('')
    try {
      const result = await onReOcr()
      const text = (result.text ?? '').replace(/\r\n/g, '\n')
      if (!text.trim()) {
        setError('No text found in this image.')
        return
      }
      // Leave the last saved body as the baseline: this read is unsaved until Save clip.
      editor.commands.setContent(textToHtml(text), plainContent)
      setDirty(editor.getHTML() !== baseline.current)
      setSaved(false)
      setRevision((value) => value + 1)
      setConfirmConvert(false)
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure))
    } finally {
      setReReading(false)
    }
  }, [editor, loading, onReOcr, reReading, saving])

  // Ctrl+S / Cmd+S saves: the browser would otherwise open its Save-page dialog.
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 's') {
        event.preventDefault()
        void save()
      }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [save])

  const singleLine = () => {
    if (!editor) return
    const text = editor.getText().replace(/\s*\n+\s*/g, ' ').trim()
    editor.commands.setContent(`<p>${escapeHtml(text)}</p>`)
    setDirty(editor.getHTML() !== baseline.current)
    setSaved(false)
  }

  // The stored body's own text, so a clean open names exactly what the list row names: the
  // document on screen is built from the stored HTML, whose blocks can differ from the stored
  // text (a 254-line note opening as 274 blocks), while paste and the list read the stored text.
  const [loadedClip, setLoadedClip] = useState<{ id: number; text: string } | null>(null)
  const storedText = loadedClip && loadedClip.id === clip.id ? loadedClip.text : null
  // Split label: grey character count, orange shape. A grid names its shape, a multi-line
  // note its lines, a one-liner stays just a character count — the same rule as the list footer.
  const countParts = (text: string, chars: number): { charsLabel: string; detail: string | null } => {
    const charsLabel = `${chars.toLocaleString()} ${chars === 1 ? 'character' : 'characters'}`
    if (!text) return { charsLabel, detail: null }
    if (isTableText(text)) {
      const { rows, cols } = tableShape(text)
      if (rows <= 1) return { charsLabel, detail: null }
      return { charsLabel, detail: `${rows.toLocaleString()} rows × ${cols.toLocaleString()} columns` }
    }
    const { rows } = tableShape(text)
    return rows > 1 ? { charsLabel, detail: `${rows.toLocaleString()} lines` } : { charsLabel, detail: null }
  }
  // Live document text for the edited state, via the save path's own serialization.
  const liveText = useMemo(() => {
    if (!editor || loading) return ''
    try {
      return bodyTextOf(editor)
    } catch {
      return ''
    }
  }, [editor, revision, dirty, loading])
  // Clean means stored: the footer matches the main window until the first keystroke, then it
  // follows the live document (which is also what a save would write). One serialization for both
  // halves of the dirty label, so rows and characters can never disagree with each other.
  const count = !dirty && storedText != null ? countParts(storedText, storedText.length) : countParts(liveText, liveText.length)
  useEffect(() => {
    if (!loading) {
      setLoadingCue(false)
      return
    }
    const timer = window.setTimeout(() => setLoadingCue(true), 140)
    return () => window.clearTimeout(timer)
  }, [loading])
  if (!editor) return null
  const highlight = 'var(--highlight)'
  // The stylesheet floats this bar at the bottom of the window, over the footer. Keep it in the
  // header stack so Save / Discard stay on screen at every zoom.
  const flowBanner = { position: 'static', inset: 'auto', transform: 'none', width: '100%', maxWidth: 'none', borderRadius: 0, flexShrink: 0 } as const

  return (
    <Dialog.Root open>
      <Dialog.Portal>
        <Dialog.Content
          className="editor-overlay"
          aria-label="Clip editor"
          aria-modal="true"
          onEscapeKeyDown={onEscape}
          onCloseAutoFocus={(event) => {
            // Radix restores focus to a Dialog.Trigger; this editor has none, so give it the row.
            // preventScroll: closing must show the list exactly as it was left, not re-scroll to it.
            event.preventDefault()
            returnFocus.current?.focus({ preventScroll: true })
          }}
        >
          <div className="editor-head">
            <button className="icon-btn ghost" onClick={requestClose} aria-label="Close editor" title={`Close (${SHORTCUTS.close} or ${SHORTCUTS.edit})`}>
              <IconClose />
            </button>
            <div className="grow">
              <div className="editor-title">
                Editing clip
                {dirty && <span className="dirty-dot" title="Unsaved changes" />}
                <span className="chip editor-chip">{kindLabel(clip.kind)}</span>
              </div>
              <div className="t-meta editor-sub">
                {clip.app || 'Unknown'} · {clip.title} · {formatTime(clip.time, timeFormat)}
              </div>
            </div>
            <div className="editor-actions">
              <button className="btn ghost" onClick={requestClose}>
                Cancel <Keycaps combo={SHORTCUTS.close} />
              </button>
              {clip.kind !== 'files' && (
                <>
                  <button
                    className="btn ghost"
                    onClick={() => void openHere()}
                    disabled={saving || loading}
                    title={clip.kind === 'image' ? 'Open the image in its default app' : 'Open this clip in its default app'}
                  >
                    Open in app
                  </button>
                  <button
                    className="btn ghost"
                    onClick={() => void saveHereAs()}
                    disabled={saving || loading}
                    title="Export this clip to a file"
                  >
                    Export
                  </button>
                </>
              )}
              <button
                className="btn primary"
                onClick={() => void save()}
                disabled={saving || loading || readOnlyPreview}
                title={readOnlyPreview ? 'Large clips open read-only: paste still pastes everything' : `Save clip (${SHORTCUTS.save})`}
              >
                {saving ? 'Saving…' : <>Save clip <Keycaps combo={SHORTCUTS.save} /></>}
              </button>
            </div>
          </div>

          {readOnlyPreview && preview && (
            <div className="discard-banner" role="status" style={flowBanner}>
              <IconWarning />
              <span style={{ fontWeight: 600 }}>
                Showing {preview.previewRows.toLocaleString()} of {preview.totalRows.toLocaleString()} rows
                {preview.totalCols > 1 && isTableText(preview.text ?? '') ? ` × ${preview.totalCols} columns` : ''} ({preview.totalChars.toLocaleString()} characters)
              </span>
              <span className="banner-sub">Read-only preview: rich editing is off for this size. Nothing is cut off: paste still pastes everything, and Open in app shows all of it.</span>
            </div>
          )}

          {error && (
            <div className="discard-banner error-banner" role="alert" style={flowBanner}>
              <IconWarning />
              <span>{error}</span>
            </div>
          )}

          {dirty && !confirmDiscard && !confirmConvert ? (
            <div className="discard-banner" style={flowBanner}>
              <IconWarning />
              <span style={{ fontWeight: 600 }}>Unsaved changes</span>
              <span className="banner-sub">Save the clip, or revert to the saved version.</span>
              <span className="grow" />
              <button
                className="btn ghost sm"
                onClick={() => {
                  editor.commands.setContent(baseline.current, plainContent)
                  setDirty(false)
                }}
              >
                Revert edits
              </button>
            </div>
          ) : (
            showSaved && (
              <div
                className="discard-banner"
                role="status"
                style={{
                  ...flowBanner,
                  background: 'color-mix(in srgb, var(--sage) 14%, var(--surface))',
                  borderBottom: '1px solid color-mix(in srgb, var(--sage) 45%, transparent)',
                  color: 'var(--sage)',
                }}
              >
                <IconCheck />
                <span style={{ fontWeight: 600 }}>Saved</span>
                <span className="banner-sub">Your edits are in this clip. Keep editing, or press Esc to close.</span>
              </div>
            )
          )}

          {!readOnlyPreview && !loading && (
            <EditorToolbar editor={editor} pop={pop} setPop={setPop} size={size} onSize={setSize} onSingleLine={singleLine} highlight={highlight} showBreaks={showBreaks} onToggleBreaks={() => setShowBreaks((value) => !value)} />
          )}

          <div className="editor-scroll">
            <div className={clsx('editor-page', showBreaks && 'show-breaks')} style={{ minHeight: '100%' }}>
              {loading ? (
                loadingCue ? <div className="t-sec" role="status">Loading the full clip…</div> : null
              ) : (
                <>
                  {clip.kind === 'image' && (
                    <div style={{ marginBottom: 12 }}>
                      {/* Reserved frame: the sheet must not jump when the picture bytes arrive. */}
                      <div style={{ height: 240, display: 'flex', alignItems: 'center', justifyContent: 'center' }}>
                        {imgSrc ? (
                          <img src={imgSrc} alt="" decoding="async" draggable={false} style={{ maxWidth: '100%', maxHeight: '100%', objectFit: 'contain' }} />
                        ) : imgPending ? (
                          <span className="t-sec" role="status">Loading picture…</span>
                        ) : null}
                      </div>
                      <div className="t-sec" style={{ marginTop: 6 }}>
                        Text read from the image: edit it below. It stays searchable.
                      </div>
                      {onReOcr && (
                        <div style={{ marginTop: 6 }}>
                          <button
                            className="btn ghost sm"
                            onClick={() => void reRead()}
                            disabled={saving || loading || reReading}
                            title="Read the picture again. This does not save the clip."
                          >
                            {reReading ? 'Reading…' : 'Re-read text from image'}
                          </button>
                        </div>
                      )}
                    </div>
                  )}
                  <div style={{ fontSize: size, lineHeight: 1.6 }}>
                    <EditorContent editor={editor} />
                    <EditorLinkCard editor={editor} onEdit={() => setPop('link')} onCopy={onCopyText} onOpen={onOpenLink} />
                    <EditorImageMenu editor={editor} onCopy={onCopyImage} />
                  </div>
                </>
              )}
            </div>
          </div>
          {/* Outside the scrolling sheet: the count, save state and keycaps stay visible on a long clip. */}
          <div className="editor-foot">
            <span className="t-meta">
              {loading ? (
                loadingCue ? 'Loading…' : ''
              ) : readOnlyPreview && preview ? (
                <>
                  Showing {preview.previewRows.toLocaleString()} of{' '}
                  <span className="editor-count-strong">
                    {preview.totalRows.toLocaleString()} rows
                    {preview.totalCols > 1 && isTableText(preview.text ?? '') ? ` × ${preview.totalCols.toLocaleString()} columns` : ''}
                  </span>{' '}
                  · {preview.totalChars.toLocaleString()} characters total
                </>
              ) : (
                <>
                  {count.detail && (
                    <>
                      <span className="editor-count-strong">{count.detail}</span> ·{' '}
                    </>
                  )}
                  {count.charsLabel}
                </>
              )}
            </span>
            {clip.tags.map((id) => (
              <span key={id} className="chip tag">
                {id}
              </span>
            ))}
            <span className="spacer" />
            {!loading && <span className="t-meta">{dirty ? 'Unsaved changes' : 'Saved to this clip'}</span>}
            <span className="hint editor-foot-hint">
              <Keycaps combo={SHORTCUTS.save} /> Save
              <Keycaps combo={`${SHORTCUTS.close} / ${SHORTCUTS.edit}`} style={{ marginLeft: 8 }} /> Close
            </span>
          </div>

          {/* One leave prompt for every close path (Cancel, ×, Esc, F2): all three choices at once. */}
          {confirmDiscard && dirty && (
            <EditorConfirm
              title="Save changes before closing?"
              description={
                clip.kind === 'files'
                  ? 'This clip is a list of files. Saving turns it into plain text, so pasting gives the paths as text, not files.'
                  : 'Your edits to this clip have not been saved yet.'
              }
              onBack={keepEditing}
              hint={<><Keycaps combo={SHORTCUTS.paste} /> Save · <Keycaps combo={SHORTCUTS.close} /> Discard</>}
            >
              <button className="btn danger" onClick={onClose}>
                Discard and close
              </button>
              <button className="btn primary" autoFocus onClick={() => void saveAndClose()}>
                {clip.kind === 'files' ? 'Save as text and close' : 'Save and close'}
              </button>
            </EditorConfirm>
          )}

          {/* Ctrl+S / Save clip on a file list: saving stays open, so this only asks about the conversion. */}
          {confirmConvert && (
            <EditorConfirm
              title="Save as text?"
              description="This clip is a list of files. Saving turns it into plain text, so pasting gives the paths as text, not files."
              onBack={() => {
                setConfirmConvert(false)
                editor.commands.focus()
              }}
              hint={<><Keycaps combo={SHORTCUTS.paste} /> Save as text · <Keycaps combo={SHORTCUTS.close} /> Ask to discard</>}
            >
              <button
                className="btn primary"
                autoFocus
                onClick={async () => {
                  // Card first, so a failed save's error bar is not hidden behind it.
                  setConfirmConvert(false)
                  await persist()
                  editor.commands.focus()
                }}
              >
                Save as text
              </button>
            </EditorConfirm>
          )}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}
