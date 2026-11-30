# Visual refresh — 30 Nov 2026 (builder note)

**Status:** implemented and mechanically verified; **no `[U]` row was signed here**. Affected
`[U]` rows in `CHECKLIST-uiux.md` return to NOT RUN until a fresh visual agent re-reads them.

## Inspiration

`pixlpin.com` screens (settings & preferences, command palette, timeline/history, list view,
empty state, notifications, media editor, clipboard manager) were read for **layout, spacing,
hierarchy and motion principles only**. No image, video, icon or design asset was downloaded,
copied or committed. All drawing is original inline SVG on the existing token system.

## What changed

| Surface | Change |
|---|---|
| Shell | Roomier gutters; search is a soft field with a 3 px accent halo on focus; quiet bordered icon buttons. |
| Tabs | One recessed trough; the active tab is a raised surface with an accent dot and accent count (instead of a solid orange block). |
| List | Edge-to-edge rows with content-aligned hairlines, no zebra; date separators are editorial micro-labels with a count, not centred pills; selection is fill + rail, focus ring unchanged. |
| Empty / loading / error | Drawn card-stack art, title/description hierarchy, same copy. |
| Images | The Images view is now a 4:3 **gallery**: chunk-virtualised rows of tiles, hover/focus states, two-line captions, same keyboard/select/copy/right-click contract. |
| Menus / pickers | 10 px radii, quieter borders, tighter rows, red-tinted danger hover, viewport-clamped context menu at narrow widths. |
| Settings | 840 px sheet, 196 px rail, 640 px content column, softer active nav, same sections and controls. |
| Editor | Quiet ribbon tools (no boxes), paper canvas with real margins, primary Save, action row wraps cleanly at 430. |
| Toast | 12 px card, larger status tile, same content contract. |

## Verification (this build)

- `npx playwright test` — **68/68 passed** (Chromium 1243, headless, 900×700).
- `npx tsc --noEmit` — clean.
- `dotnet build -c Release` — **0 warnings, 0 errors**.
- Overflow sweep, 900/720/600/480/430 × light/dark: page, settings dialog, settings body and
  editor header all report `scrollWidth == clientWidth`.
- Screenshots (not committed): `%TEMP%\opencode\clip-vision\01–25*.png`.

## Two deliberate behaviour-adjacent changes

1. **Images is a gallery, not rows.** `tabcache.spec.ts` now waits for `.grid-tile` inside that
   view. Inbox image rows still show the contracted 96×60 thumbnail.
2. **Keyboard tab handoff.** Switching list ↔ gallery unmounts the view component, so the
   keyboard handoff is driven by App after a keyboard tab switch (mouse tab clicks keep focus on
   the tab). The tab-reorder test waits 100 ms after Space because dnd-kit attaches its keyboard
   listener on the next task; the product behaviour is unchanged for a human key sequence.

## Owner decisions still open

- Keep the soft active-tab treatment, or return to the solid accent fill? One CSS rule.
- Accept the Images gallery as the new `R-09`-adjacent surface (rows are unchanged in Inbox).
