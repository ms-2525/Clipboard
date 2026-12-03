/**
 * A copied hyperlink shows its words; these show the address behind them. The row chip ("↗ site" or
 * "↗ N links", hover for each name → address) and the text "Copy all links" puts on the clipboard.
 * The addresses come from the host (Core\ClipLinks.cs via getItem); this file only presents them.
 */
import * as Tooltip from '@radix-ui/react-tooltip'
import type { ClipLink } from './host'
import { IconExternal } from './icons'
import { useRowLinks } from './rich'

/** The row menu lists this many links; "Copy all links (N)" carries the rest. */
export const MENU_LINKS = 10

/** "docs.google.com/document/d/1Xq…": the site plus the start of the path, for a chip or a menu line. */
export function shortHref(href: string): string {
  try {
    const url = new URL(href)
    if (url.protocol === 'mailto:') return decodeURIComponent(url.pathname)
    const path = url.pathname === '/' ? '' : url.pathname.length > 18 ? `${url.pathname.slice(0, 18)}…` : url.pathname
    return url.host.replace(/^www\./, '') + path
  } catch {
    return href // the host only sends absolute web and mail addresses; never hide one that does not parse
  }
}

/** "Copy all links": one "words – address" line per link, ready for an email or a chat. */
export const allLinksText = (links: ClipLink[]): string => links.map((link) => `${link.text} – ${link.href}`).join('\r\n')

/** The row's links, read from the cached view via the per-clip notifier (a body arriving re-renders only this chip and RowBody); renders nothing when there are none (or none have arrived). */
export function LinkChip({ id }: { id: number }) {
  const links = useRowLinks(id)
  if (links.length === 0) return null
  const label = links.length === 1 ? shortHref(links[0].href) : `${links.length} links`
  return (
    <Tooltip.Root>
      <Tooltip.Trigger asChild>
        <span className="chip link-chip" aria-label={links.length === 1 ? `Link: ${links[0].href}` : `${links.length} links`}>
          <IconExternal />
          <span className="link-chip-label">{label}</span>
        </span>
      </Tooltip.Trigger>
      <Tooltip.Portal>
        <Tooltip.Content className="tip link-tip" side="top" align="start" sideOffset={6}>
          {links.slice(0, MENU_LINKS).map((link) => (
            <div key={link.href} className="link-tip-row">
              <span className="link-tip-name">{link.text}</span>
              <span className="link-tip-href">{shortHref(link.href)}</span>
            </div>
          ))}
          {links.length > MENU_LINKS && <div className="link-tip-more">+{links.length - MENU_LINKS} more</div>}
          <div className="link-tip-hint">Right-click → Copy link address</div>
          <Tooltip.Arrow className="tip-arrow" />
        </Tooltip.Content>
      </Tooltip.Portal>
    </Tooltip.Root>
  )
}
