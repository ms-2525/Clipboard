import { defineConfig, type Plugin } from 'vite'
import react from '@vitejs/plugin-react'
import { viteSingleFile } from 'vite-plugin-singlefile'

/**
 * Production CSP, verbatim from index.html. The shipped page is ONE self-contained document (the singlefile
 * plugin inlines all JS/CSS), so this meta alone is the real policy in the exe.
 */
const PROD_CSP =
  "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data: blob:; " +
  "font-src data: 'self'; connect-src 'none'; media-src 'none'; frame-src 'none'; object-src 'none'; " +
  "base-uri 'none'; form-action 'none'"

/**
 * Dev-only CSP for `vite` (+ HMR). Vite serves modules as separate HTTP files and injects /@vite/client
 * for hot reload, which the production policy (inline-only, connect-src 'none') blocks — that is why the
 * dev page used to render blank. This REPLACES the directives dev needs (a duplicate directive is ignored,
 * so appending would silently keep the strict one) and leaves the rest of PROD_CSP untouched. `apply:
 * 'serve'` keeps it out of `vite build`, so the exe always ships PROD_CSP.
 */
function devCsp(): Plugin {
  const dev: Record<string, string> = {
    'script-src': "'self' 'unsafe-inline' http://localhost:* ws://localhost:*",
    'style-src': "'self' 'unsafe-inline'",
    'connect-src': "'self' http://localhost:* ws://localhost:*",
    'font-src': "'self' data:",
  }
  // Turn "a b; c d" into a directive map, replacing the ones dev widens, then serialize back.
  const merged = PROD_CSP.split(';')
    .map((part) => part.trim())
    .filter(Boolean)
    .map((part) => {
      const name = part.split(/\s+/)[0]
      return dev[name] ? `${name} ${dev[name]}` : part
    })
    .concat(Object.keys(dev).filter((name) => !PROD_CSP.includes(name)).map((name) => `${name} ${dev[name]}`))
    .join('; ')

  return {
    name: 'clip-dev-csp',
    apply: 'serve',
    transformIndexHtml(html) {
      return html.replace(
        /<meta http-equiv="Content-Security-Policy"[^>]*>/,
        `<meta http-equiv="Content-Security-Policy" content="${merged}">`,
      )
    },
  }
}

export default defineConfig({
  base: './',
  plugins: [react(), viteSingleFile(), devCsp()],
  build: {
    outDir: 'dist',
    target: 'chrome120',
    assetsInlineLimit: 100000000,
    cssCodeSplit: false,
    chunkSizeWarningLimit: 2000,
  },
})
