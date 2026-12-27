# UI audit progress

Checked on the Vite page (`?mock=real`, `?mock=1000`) at a 2× device scale, 900×700. Another agent was editing this repo at the same time, so hot files were left alone until they had been quiet.

## Screens

| Screen | Result |
|---|---|
| Inbox list | Fixed. Image rows were a full-width 240px band with the words hidden. Rich rows showed a sliced `ent-->` from a CF_HTML offset. |
| Rich text editor | Discard bar sits under the title. Second Cancel closes. Image frame keeps a 240px slot so the sheet does not jump. |
| Images tab | First tile is selected on open (`aria-selected` on tile 1) for both fixtures. Not a current defect. |
| Settings / zoom | Zoom is WebView2 `ZoomFactor` from 75 to 100 in 5% steps (slider and keyboard), default 100; the slider applies on release. Not re-measured inside the running exe. |
| Toast | WPF text mode set to Display + ClearType. |
| Tray | Not changed. The 1px menu host stays transparent on purpose. |

## Defects

| Defect | Status | Evidence |
|---|---|---|
| List text starts with `ent-->` / missing the real paragraph | Fixed in `cfHtmlFragment` | Before: `clip-ui-shots/10-wpf-row.png`. After: `clip-ui-shots/11-list-after.png` |
| Image row is a wide empty band | Fixed. Thumb is 96×60 beside the text | Before: `clip-ui-shots/01-list-real.png`. After: `clip-ui-shots/11-list-after.png` |
| Discard bar floated over the footer | Fixed. Bar is in the header stack | After: `clip-ui-shots/04-discard-banner.png` (top 54px, full width). Second Cancel closes |
| Second Cancel did not close | Fixed. Same cascade as Esc | Probe `AFTER2CANCEL 0` |
| Image editor jumped when the picture arrived | Fixed. Slot is 240px tall before the bytes arrive | `clip-ui-shots/14-image-editor.png`, measured height 240 |
| Soft text on high DPI | Page no longer forces grayscale antialiasing. Ligatures off so a missing liga glyph cannot eat a letter | `webkitFontSmoothing` measured `auto` |
| Toast text mode Ideal | Fixed in `NotificationWindow.xaml` | Display + ClearType |
| Images tab does not select the first item | Not reproduced. First tile selected on `?mock=real` and `?mock=1000` | `clip-ui-shots/06-images.png`, `clip-ui-shots/13-images-1000.png` |

Shots live in `%TEMP%\clip-ui-shots`.
