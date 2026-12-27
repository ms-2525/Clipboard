import { Fragment, type CSSProperties, type ReactNode } from 'react'

/**
 * One home for the shortcut labels shown on screen (menus, footers, buttons, dialogs, Settings).
 * The matching key handling lives in useClipboardKeys.ts, App.tsx (zoom) and EditorOverlay.tsx.
 */
export const SHORTCUTS = {
  // List
  paste: 'Enter',
  copy: 'Ctrl+C',
  plainPaste: 'Ctrl+Shift+V',
  pasteRow: 'Ctrl+1 … Ctrl+9',
  upDown: '↑ / ↓',
  rangeRows: 'Shift+↑ / Shift+↓',
  firstLast: 'Home / End',
  pageMove: 'PageUp / PageDown',
  changeTab: '← / → / Ctrl+Tab',
  prevNextDay: 'Ctrl+↑ / Ctrl+↓',
  moveTabAdjacent: 'Ctrl+Shift+← / Ctrl+Shift+→',
  close: 'Esc',
  // Search
  search: 'Ctrl+K',
  searchAlt: 'Ctrl+F',
  // Clip
  edit: 'F2',
  delete: 'Del',
  undo: 'Ctrl+Z',
  pin: 'Ctrl+P',
  moveTab: 'Ctrl+M',
  filterTag: 'Ctrl+T',
  openDefault: 'Ctrl+O',
  info: 'Ctrl+I',
  // Editor
  save: 'Ctrl+S',
  bold: 'Ctrl+B',
  italic: 'Ctrl+I',
  underline: 'Ctrl+U',
  redo: 'Ctrl+Y',
  // View
  zoomReset: 'Ctrl+0',
  zoomStep: 'Ctrl++ / Ctrl+−',
  // Dialogs and tabs
  dialogKeys: '↑ ↓ Enter Esc',
  reorderTab: 'Space ← → Enter Esc',
} as const

interface Entry {
  combo: string
  label: string
}

export interface ShortcutSection {
  title: string
  entries: Entry[]
}

/** The whole key matrix in one place: useClipboardKeys + App zoom + editor + pickers. */
export function shortcutSections(openHotkey: string, plainHotkey: string): ShortcutSection[] {
  return [
    {
      title: 'Global',
      entries: [
        { combo: openHotkey, label: 'Show Clip' },
        { combo: plainHotkey, label: 'Paste the newest clip as plain text, without opening Clip' },
      ],
    },
    {
      title: 'List',
      entries: [
        { combo: SHORTCUTS.paste, label: 'Paste the selected clip' },
        { combo: SHORTCUTS.copy, label: 'Copy the selected clip and hide (paste it yourself)' },
        { combo: SHORTCUTS.plainPaste, label: 'Paste the selected clip as plain text' },
        { combo: SHORTCUTS.pasteRow, label: 'Paste row 1 to 9' },
        { combo: SHORTCUTS.upDown, label: 'Move the selection' },
        { combo: SHORTCUTS.rangeRows, label: 'Select a range of rows' },
        { combo: SHORTCUTS.firstLast, label: 'First / last row' },
        { combo: SHORTCUTS.pageMove, label: 'Move one page' },
        { combo: SHORTCUTS.changeTab, label: 'Change tab' },
        { combo: SHORTCUTS.prevNextDay, label: 'Previous / next day' },
        { combo: SHORTCUTS.moveTabAdjacent, label: 'Move the clip to the next tab' },
        { combo: SHORTCUTS.close, label: 'Clear the search, then hide Clip' },
      ],
    },
    {
      title: 'Search',
      entries: [
        { combo: SHORTCUTS.search, label: 'Focus the search box' },
        { combo: SHORTCUTS.searchAlt, label: 'Focus the search box' },
        { combo: 'Type', label: 'Search from anywhere in the list' },
      ],
    },
    {
      title: 'Clip',
      entries: [
        { combo: SHORTCUTS.edit, label: 'Open the editor' },
        { combo: SHORTCUTS.delete, label: 'Delete the selected clips' },
        { combo: SHORTCUTS.undo, label: 'Undo text delete' },
        { combo: SHORTCUTS.pin, label: 'Pin or unpin' },
        { combo: SHORTCUTS.moveTab, label: 'Move to a tab' },
        { combo: SHORTCUTS.filterTag, label: 'Filter by tag' },
        { combo: SHORTCUTS.openDefault, label: 'Open in default app' },
        { combo: SHORTCUTS.info, label: 'Show clip info' },
      ],
    },
    {
      title: 'Editor',
      entries: [
        { combo: SHORTCUTS.save, label: 'Save and keep editing' },
        { combo: SHORTCUTS.edit, label: 'Close the editor' },
        { combo: SHORTCUTS.close, label: 'Close the editor (asks first if there are unsaved changes)' },
        { combo: SHORTCUTS.bold, label: 'Bold' },
        { combo: SHORTCUTS.italic, label: 'Italic' },
        { combo: SHORTCUTS.underline, label: 'Underline' },
        { combo: SHORTCUTS.undo, label: 'Undo typing' },
        { combo: `${SHORTCUTS.redo} / Ctrl+Shift+Z`, label: 'Redo typing' },
      ],
    },
    {
      title: 'View',
      entries: [
        { combo: SHORTCUTS.zoomReset, label: 'Zoom to 100%' },
        { combo: SHORTCUTS.zoomStep, label: 'Step the zoom' },
      ],
    },
    {
      title: 'Dialogs',
      entries: [{ combo: SHORTCUTS.dialogKeys, label: 'Choose, confirm, close' }],
    },
    {
      title: 'Tabs',
      entries: [{ combo: SHORTCUTS.reorderTab, label: 'Pick up, move, drop or cancel a custom tab' }],
    },
  ]
}

/** "Ctrl++" splits to Ctrl / '' / '': the empty middle is the literal '+' key, the trailing empty is not a key. */
function keyParts(word: string): string[] {
  const parts = word.split('+')
  const keys: string[] = []
  for (let i = 0; i < parts.length; i++) {
    if (parts[i] !== '') keys.push(parts[i])
    else if (i > 0 && i < parts.length - 1) keys.push('+')
  }
  return keys
}

const SEPARATORS = new Set(['/', '·', '…'])

/**
 * Renders a shortcut label as keycap chips: "Ctrl+Shift+V" → three caps, "↑ / ↓" keeps the slash as
 * plain text, and "Ctrl++" keeps the plus key. One renderer for every place a shortcut is shown.
 */
export function Keycaps({ combo, className, style }: { combo: string; className?: string; style?: CSSProperties }) {
  const nodes: ReactNode[] = []
  combo
    .split(' ')
    .filter(Boolean)
    .forEach((word, wordIndex) => {
      if (SEPARATORS.has(word)) {
        nodes.push(
          <span key={`sep-${wordIndex}`} className="keycap-sep">
            {word}
          </span>,
        )
        return
      }
      keyParts(word).forEach((part, partIndex) => {
        nodes.push(
          <span key={`${wordIndex}-${partIndex}-${part}`} className="keycap">
            {part}
          </span>,
        )
      })
    })
  return (
    <span className={className ? `keycaps ${className}` : 'keycaps'} style={style}>
      {nodes.map((node, index) => (
        <Fragment key={index}>
          {index > 0 ? ' ' : null}
          {node}
        </Fragment>
      ))}
    </span>
  )
}
