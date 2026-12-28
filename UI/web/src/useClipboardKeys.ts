import { useEffect, useRef } from 'react'
import type { ClipItem } from './host'
import { afterPaint, diag, elapsed } from './diag'

export interface KeyActions {
  /** False while an overlay owns the keyboard (editor, settings, delete confirm). */
  enabled: boolean
  rows: ClipItem[]
  selectedId: number | null
  search: string
  searchRef: { current: HTMLInputElement | null }
  onSelect: (id: number) => void
  /** Scrolls the chosen row into view even when it is already the selected id (e.g. after a capture moved it). */
  onReveal?: (id: number) => void
  /** Shift+Up/Down: extend the contiguous range instead of moving the cursor. */
  onRangeExtend: (direction: 1 | -1) => void
  onSearch: (value: string) => void
  onSearchFocus: () => void
  /** Move a measured page (the list owns the row heights). */
  onPage: (direction: 1 | -1) => void
  /** Ctrl+Up/Down: the nearest time section (calendar day) in the direction. */
  onSection: (direction: 1 | -1) => void
  /** Ctrl+Shift+Left/Right: move the selected clip one tab along the strip order. */
  onMoveTab: (direction: 1 | -1) => void
  /** Left/Right and Ctrl+Tab / Ctrl+Shift+Tab: change tab. */
  onTab: (direction: 1 | -1) => void
  onPaste: (clip: ClipItem, plain: boolean) => void
  /** Ctrl+C: copy the selected clip and hide, so it can be pasted manually with Ctrl+V. */
  onCopyHide: (clip: ClipItem) => void
  onEdit: () => void
  onOpenDefault: () => void
  onInfo: () => void
  onDelete: () => void
  onMove: () => void
  /** Ctrl+T: the selected clip's tags, as a keyboard path to the chip filter. */
  onTagPicker: () => void
  onRestore: () => void
  onPin: () => void
  onHide: () => void
}

/**
 * One key matrix for the whole surface (DESIGN-language §3: the index is the paste key).
 * It listens on the window, so every key works whether focus is in the search box or the list;
 * only typing is left to the search box, and only when what is typed is text.
 */
export function useClipboardKeys(actions: KeyActions) {
  // Latest actions in a ref so the window listener mounts once per `enabled` state instead of
  // tearing down and re-adding on every render (arrow presses re-render the list).
  const latest = useRef(actions)
  latest.current = actions
  const { enabled } = actions

  useEffect(() => {
    if (!enabled) return

    const handle = (event: KeyboardEvent) => {
      const current = latest.current
      const { rows, selectedId, search, searchRef } = current
      // An IME owns the keystroke that is composing a character; never act on half of it.
      if (event.isComposing || event.keyCode === 229) return

      const target = event.target as HTMLElement
      if (!target || typeof target.closest !== 'function') return
      const isTextField = (el: HTMLElement | null) =>
        !!el && (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.tagName === 'SELECT' || el.isContentEditable)
      // A field owns its caret: the event target or whatever currently holds focus.
      const focused = document.activeElement instanceof HTMLElement ? document.activeElement : null
      const typing = isTextField(target) || isTextField(focused)
      // A search box holding text is typing, not the list: text-editing chords (Ctrl+Shift+Arrow,
      // Ctrl+P/M/O/I/T) must never move, pin, open or launch a clip mid-typing.
      const typingText = typing && search.trim() !== ''
      const onControl = !!target.closest('button, a, [role="tab"]')
      const mod = event.ctrlKey || event.metaKey
      const key = event.key
      const lower = key.toLowerCase()
      const selected = rows.find((clip) => clip.id === selectedId) ?? null
      const index = rows.findIndex((clip) => clip.id === selectedId)

      const take = () => event.preventDefault()

      if (event.altKey) return

      if (mod) {
        // Ctrl+1..Ctrl+9 paste the visible row; a bare digit is search text.
        if (!event.shiftKey && /^[1-9]$/.test(key)) {
          const clip = rows[Number(key) - 1]
          if (clip) {
            take()
            current.onPaste(clip, false)
          }
          return
        }
        if (!typingText && !event.shiftKey && (key === 'ArrowUp' || key === 'ArrowDown')) {
          take()
          current.onSection(key === 'ArrowDown' ? 1 : -1)
          return
        }
        if (!typingText && event.shiftKey && (key === 'ArrowLeft' || key === 'ArrowRight')) {
          take()
          current.onMoveTab(key === 'ArrowRight' ? 1 : -1)
          return
        }
        // Ctrl+Tab cycles tabs like Left/Right, from anywhere — including the search
        // box while it holds text, where plain arrows belong to the caret.
        // Plain Tab is untouched: it still moves focus and picks a tag suggestion.
        if (key === 'Tab') {
          take()
          current.onTab(event.shiftKey ? -1 : 1)
          return
        }
        if (lower === 'f' || lower === 'k') {
          take()
          current.onSearchFocus()
          return
        }
        if (event.shiftKey && lower === 'v') {
          if (selected) {
            take()
            current.onPaste(selected, true)
          }
          return
        }
        if (!typingText && lower === 'p') {
          if (selected) {
            take()
            current.onPin()
          }
          return
        }
        if (!typingText && lower === 'm') {
          if (selected) {
            take()
            current.onMove()
          }
          return
        }
        // Ctrl+T must not fire while text is being typed: T is a letter first. An empty search
        // box is still the list, and the footer advertises the chord there.
        if (!typingText && lower === 't') {
          if (selected) {
            take()
            current.onTagPicker()
          }
          return
        }
        // Ctrl+C copies the selected clip and hides, so it can be pasted manually.
        // Native copy wins while the search box holds text being copied.
        if (lower === 'c' && !event.shiftKey) {
          const copyingSearchText = typing && search.trim() !== ''
          if (!copyingSearchText && selected) {
            take()
            current.onCopyHide(selected)
          }
          return
        }
        // Ctrl+Z belongs to the search field while it owns the caret: undo the typing, not a delete.
        if (lower === 'z' && !typing) {
          take()
          current.onRestore()
          return
        }
        if (!typingText && lower === 'o') {
          if (selected) {
            take()
            current.onOpenDefault()
          }
          return
        }
        if (!typingText && lower === 'i') {
          if (selected) {
            take()
            current.onInfo()
          }
          return
        }
        // Ctrl+A/X stay with the search field (Ctrl+C copies the clip, handled above).
        return
      }

      // A text field owns its caret: only Escape, both arrows (into the list), Enter (paste the
      // highlighted result) and F2 (edit it) may act — except an EMPTY search box, which is
      // still the list: Left/Right/Home/End drive the tabs and rows while there is no text
      // to move through. The moment it holds text, the caret owns those keys again.
      const emptySearchBox =
        (target === searchRef.current || focused === searchRef.current) && search.trim() === ''
      const listKeyFromEmptySearch =
        emptySearchBox && (key === 'ArrowLeft' || key === 'ArrowRight' || key === 'Home' || key === 'End' || key === 'PageUp' || key === 'PageDown')
      if (typing && !listKeyFromEmptySearch && key !== 'Escape' && key !== 'ArrowDown' && key !== 'ArrowUp' && key !== 'Enter' && key !== 'F2') return

      // ArrowDown is measured by the list, so it works in the search box too.
      if (rows.length > 0 && !onControl) {
        const at = index < 0 ? 0 : index
        // Shift+Up/Down grows the range for a multi-delete; the caret keeps its search-box meaning.
        if (!typing && event.shiftKey && (key === 'ArrowDown' || key === 'ArrowUp')) {
          take()
          current.onRangeExtend(key === 'ArrowDown' ? 1 : -1)
          return
        }
        const moveTo = (id: number) => {
          current.onSelect(id)
          // A changed selection scrolls itself in ClipList's effect; only an unchanged id (a capture
          // reordered the selected row off-screen) needs the explicit reveal.
          if (id === selectedId) current.onReveal?.(id)
        }
        if (key === 'ArrowDown') {
          take()
          moveTo(rows[Math.min(at + 1, rows.length - 1)].id)
          return
        }
        if (key === 'ArrowUp') {
          take()
          moveTo(rows[Math.max(at - 1, 0)].id)
          return
        }
        if (key === 'Home') {
          take()
          moveTo(rows[0].id)
          return
        }
        if (key === 'End') {
          take()
          moveTo(rows[rows.length - 1].id)
          return
        }
        if (key === 'PageDown' || key === 'PageUp') {
          take()
          current.onPage(key === 'PageDown' ? 1 : -1)
          return
        }
      }

      // Left/Right change tab. A text field returned above, so the caret is never stolen.
      if (key === 'ArrowLeft' || key === 'ArrowRight') {
        take()
        current.onTab(key === 'ArrowRight' ? 1 : -1)
        return
      }

      // Escape is global: clear the search first, then hide the window. A focused button or tab
      // must not swallow it, or the popup could not be dismissed from the keyboard.
      if (key === 'Escape') {
        take()
        if (search) current.onSearch('')
        else current.onHide()
        return
      }

      // F2 is global too: open the editor. While the editor is open it owns F2 and closes itself.
      if (key === 'F2') {
        if (selected) {
          take()
          current.onEdit()
        }
        return
      }

      // Digits 1-9 are ordinary search text; the search field owns paste keys.
      if (key === 'Delete') {
        if (selected) {
          take()
          current.onDelete()
        }
        return
      }

      // Printable text starts a search from anywhere that is not a text field, so the window is
      // usable the instant it appears. Space and the digit paste keys are the only exceptions.
      if (key.length === 1 && key !== ' ') {
        take()
        current.onSearchFocus()
        current.onSearch(search + key)
        return
      }

      // A focused button or tab keeps its own Enter/Space.
      if (onControl) return

      if (key === 'Enter' && selected) {
        take()
        current.onPaste(selected, false)
      }
    }

    // One diag line per handled key (preventDefault = we acted). Typed characters log as "char":
    // the search text itself must never reach the log.
    const onKey = (event: KeyboardEvent) => {
      const t0 = performance.now()
      handle(event)
      if (!event.defaultPrevented) return
      const typed = event.key.length === 1 && !event.ctrlKey && !event.metaKey
      const label = `${event.ctrlKey || event.metaKey ? 'Ctrl+' : ''}${event.shiftKey ? 'Shift+' : ''}${typed ? 'char' : event.key}`
      const sync = elapsed(t0)
      afterPaint((ms) => diag('key', `${label} handled ${sync}ms painted ${ms}`))
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [enabled])
}
