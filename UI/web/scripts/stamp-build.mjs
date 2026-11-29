// Stamps the built page with a per-build id and prints it. build-release.cmd then proves the
// published exe embeds THIS page, not a name-only marker that any older build also satisfies.
import { readFileSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const here = dirname(fileURLToPath(import.meta.url))
const page = join(here, '..', 'dist', 'index.html')
const stamp = String(Date.now())
const html = readFileSync(page, 'utf8')
const tagged = /clip-build content=(\d+|__CLIP_BUILD__)/
const next = tagged.test(html)
  ? html.replace(/clip-build content=(\d+|__CLIP_BUILD__)/g, `clip-build content=${stamp}`)
  : html.replace('</head>', `<meta name=clip-build content=${stamp}></head>`)
writeFileSync(page, next)
console.log(stamp)
