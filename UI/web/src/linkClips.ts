import type { ClipBody, ClipItem, ClipLink } from './host'

/**
 * Mock only: the host answers `links` from Core\ClipLinks.cs. This mirrors its contract (http, https and
 * mailto only; each address once, in document order; empty words fall back to the address) so the preview
 * and e2e see what WebView2 sees. Never used in WebView2.
 */
export function mockLinksOf(html: string | null): ClipLink[] {
  if (!html) return []
  const doc = new DOMParser().parseFromString(html, 'text/html')
  const seen = new Set<string>()
  const out: ClipLink[] = []
  for (const anchor of Array.from(doc.querySelectorAll('a[href]'))) {
    const href = (anchor.getAttribute('href') ?? '').trim()
    if (!/^(?:https?:\/\/[^/\s]+|mailto:\S+)/i.test(href) || seen.has(href)) continue
    seen.add(href)
    out.push({ text: (anchor.textContent ?? '').replace(/\s+/g, ' ').trim() || href, href })
  }
  return out
}

const ONE_HTML = '<p><a href="https://docs.google.com/document/d/1Xq9Report2026Q3/edit">Quarterly report – Q3 2026</a></p>'

const PARA_HTML =
  '<p>Please file the GSTR-3B before the 20th on the <a href="https://www.gst.gov.in/">GST portal</a>. ' +
  'The working papers are in the <a href="https://drive.google.com/drive/folders/1AbcClientFY26">client folder</a>, ' +
  'and the signed copy of <a href="https://drive.google.com/file/d/9Inv42/view">Invoice #42</a> is attached. ' +
  'If the challan fails, check the <a href="https://www.gst.gov.in/help/payment">payment help page</a> ' +
  'or write to <a href="mailto:accounts@example.com">accounts@example.com</a>. ' +
  'The <a href="https://www.gst.gov.in/">GST portal</a> is the same one as last month.</p>'

const PLAIN_HTML = '<p>Meeting moved to <strong>Thursday 4 pm</strong>. Bring the bank reconciliation.</p>'

const textOf = (html: string) => new DOMParser().parseFromString(html, 'text/html').body.textContent ?? ''

const base = {
  kind: 'rich' as const,
  pinned: false,
  tabId: null,
  hasImage: false,
  hasHtml: true,
  hasRtf: false,
  formats: ['HTML Format', 'Text'],
  tags: [],
  truncated: false,
  remainingChars: 0,
  sizeBytes: 3200,
}

const FIXTURES: { item: Omit<ClipItem, 'text'>; html: string }[] = [
  { item: { ...base, id: 501, app: 'msedge', title: 'Google Docs - Microsoft Edge', time: '2026-12-03T10:42:00.000' }, html: ONE_HTML },
  { item: { ...base, id: 502, app: 'OUTLOOK', title: 'RE: GST filing for November', time: '2026-12-03T10:31:00.000' }, html: PARA_HTML },
  { item: { ...base, id: 503, app: 'WINWORD', title: 'Team notes.docx', time: '2026-12-03T09:58:00.000' }, html: PLAIN_HTML },
]

/** `?mock=links`: one linked title, a paragraph with five addresses (one repeated), and rich text with none. */
export const LINK_CLIPS: { item: ClipItem; body: ClipBody }[] = FIXTURES.map(({ item, html }) => ({
  item: { ...item, text: textOf(html) },
  body: { text: textOf(html), html, rtf: null, formats: item.formats },
}))
