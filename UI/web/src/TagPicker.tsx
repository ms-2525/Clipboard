import type { RefObject } from 'react'
import * as Dialog from '@radix-ui/react-dialog'
import type { ClipItem } from './host'
import { PickerList, type PickerItem } from './MoveToTab'
import { focusOnDialogClose, stopDialogEscape } from './useDialogBehaviour'
import { Keycaps, SHORTCUTS } from './shortcuts'

/** Mirrors Core\ClipSearch.LanguageTags: these ids filter as `code:`; every other id filters as itself. */
export const LANGUAGES = ['csharp', 'typescript', 'javascript', 'python', 'rust', 'php', 'go', 'java', 'shell']

/** The search token for a canonical tag id: `tag:spreadsheet`, `tag:code` for any language. */
export function tagToken(tag: string): string {
  return LANGUAGES.includes(tag) ? 'tag:code' : `tag:${tag}`
}

/** The clip's tags as query tokens, in first-seen order, without duplicates (`code:` once). */
function tagTokens(tags: string[]): string[] {
  return [...new Set(tags.map(tagToken))]
}

/** Every canonical id `tag:` can name, plus the `code` union. Shown a–z in the search dropdown. */
export const TAG_VOCAB = [
  'code', 'color', 'csharp', 'email', 'files', 'go', 'html', 'image', 'java',
  'javascript', 'json', 'link', 'number', 'path', 'php', 'python', 'rust',
  'shell', 'sql', 'spreadsheet', 'typescript', 'xml',
]

/** Alias a `tag:` fragment may use for a canonical id. Mirrors Core\ClipSearch.TryCanonical. */
export const TAG_ALIASES: Record<string, string> = {
  excel: 'spreadsheet', sheet: 'spreadsheet', xls: 'spreadsheet', csv: 'spreadsheet',
  img: 'image', pic: 'image', photo: 'image', screenshot: 'image',
  file: 'files', attachment: 'files',
  url: 'link', website: 'link',
  colour: 'color',
  powershell: 'shell', bash: 'shell', sh: 'shell',
}

/** The canonical id a `tag:` fragment names, or null when it names nothing. */
export function canonicalTag(frag: string): string | null {
  const lower = frag.toLowerCase()
  if ((TAG_VOCAB as readonly string[]).includes(lower)) return lower
  return TAG_ALIASES[lower] ?? null
}
/** Host grammar: `tag:name` (case-insensitive); `tag:` alone is an empty filter. */
const isTagToken = (word: string) => /^tag:[A-Za-z][A-Za-z0-9_-]*$/i.test(word)

/** Tag filters already in the query; a negated `-foo:` counts, a drive `C:` does not. */
function activeTagTokens(query: string): string[] {
  return query.split(/\s+/).filter((word) => isTagToken(word.replace(/^-/, '')))
}

/** The query without its tag filters, keeping every plain term the owner typed. */
export function clearTagTokens(query: string): string {
  return query
    .split(/\s+/)
    .filter((word) => word && !isTagToken(word.replace(/^-/, '')))
    .join(' ')
}

/** Ctrl+T: the selected clip's tags as keyboard-reachable filter tokens. */
export function TagPicker({
  clip,
  query,
  onChoose,
  onClose,
  returnFocus,
}: {
  clip: ClipItem | null
  query: string
  onChoose: (token: string | null) => void
  onClose: () => void
  /** The row that opened the picker; focus returns there on close. */
  returnFocus?: RefObject<HTMLElement | null>
}) {
  const tokens = clip ? tagTokens(clip.tags) : []
  const active = activeTagTokens(query)
  const items: PickerItem[] = tokens.map((token) => ({
    key: token,
    label: token,
    note: active.includes(token) ? 'active' : undefined,
  }))
  if (active.length > 0) items.push({ key: '', label: 'Clear tag filter' })

  return (
    <Dialog.Root open={clip != null} onOpenChange={(open) => { if (!open) onClose() }}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content
          className="dialog move-picker"
          aria-describedby="tag-desc"
          aria-modal="true"
          onEscapeKeyDown={stopDialogEscape}
          onCloseAutoFocus={(event) => focusOnDialogClose(event, returnFocus, '.row[tabindex="0"], .grid-tile[tabindex="0"]')}
        >
          <div className="dialog-head">
            <div className="grow">
              <Dialog.Title className="t-title">
                Filter by tag
              </Dialog.Title>
              <Dialog.Description id="tag-desc" className="t-sec">
                {clip ? `${clip.app} · ${clip.title || 'Untitled clip'}` : ''}
              </Dialog.Description>
            </div>
          </div>
          <div className="dialog-body">
            {clip && tokens.length === 0 && <div className="t-sec">This clip has no tags.</div>}
            {clip && items.length > 0 && (
              <PickerList
                label="Filter by tag"
                items={items}
                onChoose={(key) => {
                  onChoose(key === '' ? null : key)
                  onClose()
                }}
              />
            )}
          </div>
          <div className="dialog-foot">
            <span className="t-meta grow dialog-hints">
              <span className="hint-pair">
                <Keycaps combo={SHORTCUTS.upDown} /> choose
              </span>
              <span aria-hidden="true">·</span>
              <span className="hint-pair">
                <Keycaps combo={SHORTCUTS.paste} /> filter
              </span>
              <span aria-hidden="true">·</span>
              <span className="hint-pair">
                <Keycaps combo={SHORTCUTS.close} /> close
              </span>
            </span>
            <Dialog.Close asChild>
              <button className="btn ghost">
                Cancel <Keycaps combo={SHORTCUTS.close} />
              </button>
            </Dialog.Close>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}
