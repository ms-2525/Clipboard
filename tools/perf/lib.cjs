// Shared plumbing for drive.cjs: the python command channel, page instrumentation, waits and stats.
const path = require('path');
const { spawn } = require('child_process');
const readline = require('readline');

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

/** win.py serve: one JSON command per line, answers in order. */
function startPy(db) {
  const proc = spawn('python', ['-I', path.join(__dirname, 'win.py'), 'serve', db], { stdio: ['pipe', 'pipe', 'inherit'] });
  const waiting = [];
  let dead = null;
  const fail = (err) => {
    if (dead) return;
    dead = err instanceof Error ? err : new Error(String(err));
    while (waiting.length) waiting.shift()({ ok: false, error: dead.message });
  };
  proc.on('error', fail);
  proc.on('exit', (code, signal) => fail(new Error(`python helper exited (${code ?? signal}) before answering`)));
  proc.stdin.on('error', fail);
  readline.createInterface({ input: proc.stdout }).on('line', (line) => waiting.shift()?.(JSON.parse(line)));
  const py = (cmd) => new Promise((resolve, reject) => {
    const settle = (r) => (r.ok ? resolve(r) : reject(new Error(`${cmd.op}: ${r.error}`)));
    if (dead) return settle({ ok: false, error: dead.message });
    waiting.push(settle);
    proc.stdin.write(JSON.stringify(cmd) + '\n');
  });
  py.close = () => proc.kill();
  return py;
}

/** Page-side recorder: every DOM change is logged once painted (double rAF), with a snapshot of what is on screen. */
const INSTRUMENT = () => {
  if (window.__perf) return;
  const L = [], lt = [];
  const now = () => performance.timeOrigin + performance.now();
  const snap = () => {
    const sel = document.querySelector('[role=option][aria-selected=true]');
    const first = document.querySelector('[role=option][data-index="0"]');
    return {
      tab: document.querySelector('[role=tab][aria-selected=true] .tab-label')?.textContent ?? null,
      idx: sel ? +sel.dataset.index : -1,
      id: sel ? +sel.dataset.id : -1,
      n: sel ? +sel.getAttribute('aria-setsize') : document.querySelectorAll('[role=option]').length,
      first: first ? +first.dataset.id : -1,
      q: document.querySelector('input[placeholder^="Search"]')?.value ?? '',
      count: document.querySelector('.shown-count')?.textContent ?? '',
      rows: document.querySelectorAll('[role=option]').length,
    };
  };
  let pending = false;
  new MutationObserver(() => {
    if (pending) return;
    pending = true;
    requestAnimationFrame(() => requestAnimationFrame(() => { pending = false; L.push({ ev: 'paint', t: now(), ...snap() }); }));
  }).observe(document.body, { subtree: true, childList: true, attributes: true, characterData: true });
  addEventListener('keydown', (e) => L.push({ ev: 'key', t: now(), key: e.key }), true);
  chrome.webview.addEventListener('message', (e) => { if (e.data?.event) L.push({ ev: 'event', t: now(), name: e.data.event }); });
  try {
    new PerformanceObserver((list) => list.getEntries().forEach((x) => lt.push({ t: performance.timeOrigin + x.startTime, ms: x.duration }))).observe({ entryTypes: ['longtask'] });
  } catch { /* longtask unsupported: renderer stalls just go unreported */ }
  // First entry after `since` satisfying pred(entry); polls so entries logged after the call count too.
  const wait = (src, since, timeout) => new Promise((resolve) => {
    const pred = new Function('s', 'return ' + src);
    const end = now() + timeout;
    const tick = () => {
      const hit = L.find((e) => e.t >= since && pred(e));
      if (hit) return resolve(hit);
      if (now() > end) return resolve(null);
      setTimeout(tick, 5);
    };
    tick();
  });
  // Time of the last paint once the screen has been still for `quiet` ms (search results settling).
  const settle = (since, quiet, timeout) => new Promise((resolve) => {
    const end = now() + timeout;
    const tick = () => {
      const paints = L.filter((e) => e.ev === 'paint' && e.t >= since);
      const last = paints[paints.length - 1];
      if (last && now() - last.t >= quiet) return resolve(last);
      if (now() > end) return resolve(last ?? null);
      setTimeout(tick, 20);
    };
    tick();
  });
  window.__perf = { L, lt, snap, wait, settle, now };
};

async function attach(port) {
  const { chromium } = require(path.join(__dirname, '../../UI/web/node_modules/playwright'));
  const browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`);
  const page = browser.contexts()[0].pages().find((p) => p.url().includes('clip.local')) ?? browser.contexts()[0].pages()[0];
  await page.waitForSelector('[role=tab]', { timeout: 30000 });
  await page.evaluate(INSTRUMENT);
  const P = {
    browser, page,
    snap: () => page.evaluate(() => window.__perf.snap()),
    now: () => page.evaluate(() => window.__perf.now()),
    wait: (pred, since, timeout = 3000) => page.evaluate(([p, s, t]) => window.__perf.wait(p, s, t), [pred, since, timeout]),
    settle: (since, quiet = 300, timeout = 8000) => page.evaluate(([s, q, t]) => window.__perf.settle(s, q, t), [since, quiet, timeout]),
    longtasks: (from, to) => page.evaluate(([a, b]) => window.__perf.lt.filter((x) => x.t >= a && x.t <= b), [from, to]),
    tabs: () => page.evaluate(() => [...document.querySelectorAll('[role=tab]')].map((t) => ({
      name: t.querySelector('.tab-label')?.textContent ?? t.textContent,
      count: Number((t.querySelector('.tab-count')?.textContent ?? '0').replace(/\D/g, '')),
    }))),
    trim: () => page.evaluate(() => { const L = window.__perf.L; if (L.length > 5000) L.splice(0, L.length - 1000); }),
  };
  return P;
}

function stats(xs) {
  const v = xs.filter((x) => typeof x === 'number' && isFinite(x)).sort((a, b) => a - b);
  if (!v.length) return { n: 0, p50: null, p95: null, max: null };
  const q = (p) => v[Math.min(v.length - 1, Math.ceil(p * v.length) - 1)];
  return { n: v.length, p50: Math.round(q(0.5)), p95: Math.round(q(0.95)), max: Math.round(v[v.length - 1]) };
}

module.exports = { sleep, startPy, attach, stats };
