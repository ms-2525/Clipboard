// Scenario 6 (paste the exact chosen clip, keyboard only, verify content) and 7 (capture + toast under load).
const { sleep } = require('./lib.cjs');
const { openShell, hideShell, ensureTab, shellUp } = require('./scenarios.cjs');

/** The rows each view shows, in the store's order (ORDER BY sort_seq DESC, id DESC), re-read before every pick. */
async function views(c) {
  const sql = `select i.id, i.kind, length(b.text), b.image is not null, substr(b.text, 1, 3000) from items i
               left join item_bodies b on b.item_id = i.id where i.tab_id is null order by i.sort_seq desc, i.id desc`;
  const rows = (await c.py({ op: 'db', sql })).rows
    .map(([id, kind, len, img, head]) => ({ id, kind, len: len ?? 0, img: !!img, cols: head ? head.split('\n')[0].split('\t').length : 0 }));
  const isImage = (r) => r.kind === 'image' || r.img;
  const pinnedTab = (await c.py({ op: 'db', sql: "select id from tabs where name='Pinned' or kind='builtin' order by kind='builtin' desc limit 1" })).rows[0]?.[0];
  const pinned = pinnedTab == null ? [] : (await c.py({ op: 'db', sql: `select i.id, i.kind, length(b.text), b.image is not null from items i left join item_bodies b on b.item_id = i.id where i.tab_id=? order by i.sort_seq desc, i.id desc`, args: [pinnedTab] })).rows
    .map(([id, kind, len, img]) => ({ id, kind, len: len ?? 0, img: !!img }));
  return { Inbox: c.cfg.showImagesInAll === false ? rows.filter((r) => !isImage(r)) : rows, Images: rows.filter(isImage), Pinned: pinned };
}

const rand = (n) => Math.floor(Math.random() * n);

/** kind -> { tab, idx, row } in the current order. */
function pick(v, kind) {
  const inbox = v.Inbox, n = inbox.length;
  const at = (tab, list, idx) => (idx >= 0 && idx < list.length ? { tab, idx, row: list[idx] } : null);
  const best = (pred, cmp) => { const c = inbox.map((r, i) => ({ r, i })).filter(({ r }) => pred(r)); if (!c.length) return null; const p = cmp ? c.sort(cmp)[0] : c[rand(c.length)]; return at('Inbox', inbox, p.i); };
  switch (kind) {
    case 'random': return at('Inbox', inbox, rand(n));
    case 'files': return best((r) => r.kind === 'files');
    case 'pos899': return at('Inbox', inbox, Math.min(898, n - 1));
    case 'last': return at('Inbox', inbox, n - 1);
    case 'largest': return best((r) => r.kind !== 'image', (a, b) => b.r.len - a.r.len);
    case 'cols50': return best((r) => r.cols === 50);
    case 'cols100': return best((r) => r.cols === 100);
    case 'image': return at('Images', v.Images, rand(v.Images.length));
    case 'pinned': return at('Pinned', v.Pinned, rand(v.Pinned.length));
  }
  return null;
}

/** The list is showing `tab` with a selected, rendered row and no load/search busy flag. */
async function listReady(c, tab, timeout = 5000) {
  const end = Date.now() + timeout;
  while (Date.now() < end) {
    const s = await c.P.snap();
    if (s.tab === tab && s.id > 0 && s.idx >= 0 && s.n > 0) {
      const busy = await c.P.page.evaluate(() => document.querySelector('main.card')?.getAttribute('aria-busy') === 'true');
      if (!busy) return s;
    }
    await sleep(25);
  }
  return null;
}

/** Keyboard keys need the list row focused, not the search field or a button (the matrix ignores keys there). */
async function focusSelectedRow(c) {
  return c.P.page.evaluate(() => {
    const active = document.activeElement;
    if (active instanceof HTMLElement && active.matches('.list [role=option][data-id]')) return true;
    const row = document.querySelector('.list [role=option][aria-selected="true"][tabindex="0"]')
      ?? document.querySelector('.list [role=option][aria-selected="true"]');
    if (!(row instanceof HTMLElement)) return false;
    row.focus({ preventScroll: true });
    return document.activeElement === row;
  });
}

/** Keyboard only: Home/End/PageUp/PageDown/Up/Down until the wanted row id is the selected one. */
async function navTo(c, want) {
  if (!(await ensureTab(c, want.tab))) return 'tab missing';
  const ready = await listReady(c, want.tab);
  if (!ready) {
    const s = await c.P.snap();
    const busy = await c.P.page.evaluate(() => document.querySelector('main.card')?.getAttribute('aria-busy') ?? null);
    return `list not ready on ${want.tab} (snap ${JSON.stringify(s)}, busy=${busy})`;
  }
  if (!(await focusSelectedRow(c))) return `could not focus the selected row on ${want.tab}`;
  let page = 8, misses = 0;
  for (let step = 0, retargets = 0; step < 400; step++) {
    const s = await c.P.snap();
    if (s.id === want.row.id) return null;
    if (want.idx === s.idx) {
      // Screen order differs from the store's: find the wanted row among the rendered ones and aim there.
      const at = await c.P.page.evaluate((id) => document.querySelector(`[role=option][data-id="${id}"]`)?.dataset.index ?? null, want.row.id);
      if (at == null || ++retargets > 3) return `row order differs from the store (row ${want.idx + 1} shows id ${s.id})`;
      want.idx = +at;
      continue;
    }
    const d = want.idx - s.idx, toEnd = s.n - 1 - want.idx;
    let key;
    if (want.idx === 0 || (d < 0 && want.idx < -d)) key = 'home';
    else if (want.idx === s.n - 1 || (d > 0 && toEnd < d && toEnd < page)) key = 'end';
    else if (Math.abs(d) >= page) key = d > 0 ? 'pgdn' : 'pgup';
    else key = d > 0 ? 'down' : 'up';
    const since = await c.P.now();
    const r = await c.py({ op: 'keys', seq: [{ k: key }] });
    // A refused key (foreground is not ours) used to wait 2 s per step for 400 steps: a 13-minute silent hang.
    if (!r.times.length) return `keys refused: foreground is ${JSON.stringify(r.aborted)}`;
    const hit = await c.P.wait(`s.ev==='paint' && s.idx!==${s.idx}`, since, 3000);
    if (!hit) {
      // A key can be lost while the page is busy or focus drifted: re-arm focus and retry a few times,
      // but a list that genuinely does not move still fails.
      if (++misses > 5) return `no movement after ${key} (at row ${s.idx + 1} of ${s.n})`;
      await focusSelectedRow(c);
      continue;
    }
    misses = 0;
    if ((key === 'pgdn' || key === 'pgup') && hit.idx >= 0) page = Math.max(2, Math.abs(hit.idx - s.idx));
  }
  return 'could not reach row';
}

async function paste(c) {
  const kinds = ['random', 'pos899', 'last', 'largest', 'cols50', 'cols100', 'image', 'files', 'pinned'];
  const lat = [], results = [];
  for (let rep = 0; rep < c.reps; rep++) {
    for (const kind of kinds) {
      const want = pick(await views(c), kind);
      c.step(`paste ${kind} ${want ? want.tab + ' #' + (want.idx + 1) : '-'}`);
      if (!want) { results.push({ kind, skipped: 'no such row in this DB' }); continue; }
      await c.py({ op: 'focus' });
      await c.py({ op: 'clear' });
      await openShell(c);
      const navError = await navTo(c, want);
      const rec = { kind, tab: want.tab, idx: want.idx, id: want.row.id, rowKind: want.row.kind, chars: want.row.len };
      if (navError) { results.push({ ...rec, correct: false, error: 'navigation: ' + navError }); await hideShell(c); continue; }
      const r = await c.py({ op: 'keys', seq: [{ k: 'enter' }] });
      const t0 = r.times[0];
      if (want.row.kind === 'files') {
        // A files row pastes as CF_HDROP, which a text target cannot show: comparing target
        // text would fail even when the paste is right (same-length mismatch seen 2026-12-02).
        // Poll the clipboard path list against the stored newline-joined paths instead.
        // No latency sample: there is no target text arrival to time, only correctness.
        let cf = null;
        const end = Date.now() + 15000;
        while (Date.now() < end) {
          cf = await c.py({ op: 'clipfiles', id: want.row.id });
          if (cf.match) break;
          await sleep(100);
        }
        rec.correct = !!cf.match;
        rec.ms = cf.t != null ? Math.round(cf.t - t0) : null;
        rec.detail = `clipboard files ${JSON.stringify(cf.got)} vs stored ${JSON.stringify(cf.want)}`;
      } else if (want.row.kind === 'image' || want.row.img) {
        await sleep(1500);
        const ci = await c.py({ op: 'clipimage', id: want.row.id });
        rec.correct = !!ci.got && !!ci.want && ci.got[0] === ci.want[0] && ci.got[1] === ci.want[1];
        rec.detail = `clipboard ${JSON.stringify(ci.got)} vs stored ${JSON.stringify(ci.want)}`;
      } else {
        const p = await c.py({ op: 'pasted', id: want.row.id, timeout: 30000 });
        rec.correct = p.match;
        rec.ms = p.arrived ? Math.round(p.arrived - t0) : null;
        rec.detail = `got ${p.len} chars, want ${p.want}`;
        if (rec.ms != null) lat.push(rec.ms);
      }
      rec.fgAfter = (await c.py({ op: 'fg' })).title;
      if (await shellUp(c)) { rec.shellStillOpen = true; rec.correct = false; await hideShell(c); }
      results.push(rec);
    }
  }
  return { paste: lat, pasteResults: results };
}

async function waitNoToast(c) {
  for (let i = 0; i < 30; i++) {
    const t = await c.py({ op: 'toast', pid: c.pid, timeout: 0, ignore: [] });
    if (!t.t) return;
    await sleep(300);
  }
}

const maxId = async (c) => (await c.py({ op: 'db', sql: 'select coalesce(max(id),0) from items' })).rows[0][0];
const sawSkip = (c, since) => c.P.page.evaluate(
  ([t]) => window.__perf.L.some((e) => e.ev === 'event' && e.name === 'skipped' && e.t >= t),
  [since],
);

async function capture(c) {
  const res = { toast: [], stored: [], captures: [] };
  const failures = [];
  if (await shellUp(c)) await hideShell(c);
  await c.py({ op: 'focus' });
  for (const kind of ['text', 'table', 'photo', 'screenshot']) {
    for (let i = 0; i < c.reps; i++) {
      c.step(`copy ${kind} #${i + 1}`);
      await waitNoToast(c);
      const before = await maxId(c);
      const since = await c.P.now();
      const set = await c.py({ op: 'setclip', kind, tag: Date.now() % 1e9, rows: 20000, cols: 50 });
      const toast = await c.py({ op: 'toast', pid: c.pid, timeout: 6000, ignore: [] });
      let stored = null, skipped = false;
      for (let w = 0; w < 100 && stored == null && !skipped; w++) {
        const row = (await c.py({ op: 'db', sql: 'select id, kind from items where id > ? order by id desc limit 1', args: [before] })).rows[0];
        if (row) stored = { at: Date.now() - set.t, kind: row[1] };
        else if (await sawSkip(c, since)) skipped = true;
        else await sleep(100);
      }
      // A copy past the configured ceiling is expected to be skipped with the app's skip notice;
      // an under-limit copy must be saved, and every copy must end in one of the two outcomes.
      const limit = kind === 'text' || kind === 'table'
        ? (c.cfg.maxTextBytes ?? 15 * 1024 * 1024)
        : (c.cfg.maxImageBytes ?? 15 * 1024 * 1024);
      const overLimit = set.bytes > limit;
      const ok = !!stored || (skipped && overLimit);
      const rec = { kind, bytes: set.bytes, t: set.t, toastMs: toast.t ? Math.round(toast.t - set.t) : null,
        stored: !!stored, storedMs: stored?.at ?? null, skipped, ok };
      if (!ok) {
        rec.error = skipped ? `skipped an under-limit copy (${set.bytes} bytes <= ${limit})` : 'neither saved nor skipped';
        failures.push(`${kind} #${i + 1}: ${rec.error}`);
      }
      res.captures.push(rec);
      if (rec.toastMs != null) res.toast.push(rec.toastMs);
      if (rec.storedMs != null) res.stored.push(rec.storedMs);
    }
  }
  res.bursts = [];
  for (let b = 0; b < c.reps; b++) {
    await waitNoToast(c);
    const before = await maxId(c), t = Date.now();
    for (let i = 0; i < 5; i++) { await c.py({ op: 'setclip', kind: 'text', tag: Date.now() % 1e9 + i }); await sleep(200); }
    await sleep(5000);
    const n = (await c.py({ op: 'db', sql: 'select count(*) from items where id > ?', args: [before] })).rows[0][0];
    res.bursts.push({ t, copies: 5, stored: n });
  }
  return failures.length ? { ...res, captureError: failures.join('; ') } : res;
}

module.exports = { paste, capture, navTo };
