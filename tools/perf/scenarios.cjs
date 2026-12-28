// Scenarios 1-5: open, reopen-after-idle, arrow keys, tab switching, search. Each returns { name: samples[] , notes }.
const { sleep } = require('./lib.cjs');

// A hidden popup can still own the foreground (seen after a hotkey toggle-close): open = ours AND visible.
const shellUp = async (c) => { const f = await c.py({ op: 'fg' }); return f.pid === c.pid && f.visible; };

/** Hotkey, then Home through the checked keys channel. Latency = page-clock before-hotkey ->
 * the page receiving that Home (keys are live). The Home goes through `keys` (which refuses
 * to type into a foreign window) with one retry, so a Home lost while the page was still
 * mounting reads as a slow open, never a blind-tap miss. A leftover open shell is hidden
 * first: returning 0 for it would fake fast samples out of failed hides. */
async function openShell(c) {
  if (await shellUp(c)) {
    await hideShell(c);
    await c.py({ op: 'focus' });
    for (let i = 0; i < 20 && (await shellUp(c)); i++) await sleep(100);
    if (await shellUp(c)) return null;
  }
  // Another open window (a notification or a test app) can take focus between steps; re-assert the target
  // before timing so `op: open` is never refused as a foreign foreground.
  await c.py({ op: 'focus' });
  const before = await c.P.now();
  const r = await c.py({ op: 'open' });
  if (!r.fg) return null;
  // A reopen with nothing changed need not repaint (memoised rows): keys landing is the signal, not a paint.
  for (let a = 0; a < 2; a++) {
    const k = await c.py({ op: 'keys', seq: [{ k: 'home' }] });
    if (!k.times.length) return null;
    const hit = await c.P.wait("s.ev==='key' && s.key==='Home'", before, 3000);
    if (hit) return hit.t - before;
  }
  return null;
}

/** Escape until the shell is gone (the first Escape may only clear the search), then our target gets focus back.
 * Each Escape is followed by a poll, not a fixed sleep, so a slow hide under load is waited out deterministically. */
async function hideShell(c) {
  for (let i = 0; i < 4 && (await shellUp(c)); i++) {
    await c.py({ op: 'keys', seq: [{ k: 'esc' }] });
    const t0 = Date.now();
    while (Date.now() - t0 < 1000 && (await shellUp(c))) await sleep(50);
  }
  await c.py({ op: 'focus' });
}

/** Right-arrow until the named tab is painted. Returns false when the tab does not exist. */
async function ensureTab(c, name) {
  const tabs = await c.P.tabs();
  if (!tabs.some((t) => t.name === name)) return false;
  for (let i = 0; i <= tabs.length; i++) {
    const s = await c.P.snap();
    if (s.tab === name) return true;
    const r = await c.py({ op: 'keys', seq: [{ k: 'right' }] });
    await c.P.wait(`s.ev==='paint' && s.tab!==${JSON.stringify(s.tab)}`, r.times[0], 3000);
  }
  return (await c.P.snap()).tab === name;
}

async function quickOpen(c) {
  const out = [];
  for (let i = 0; i < c.reps; i++) {
    // Under the 5 s reset: a plain reopen. No fixed sleep: wait until the target owns
    // the foreground and the shell is down, so the hotkey is never sent into the wrong window.
    await hideShell(c);
    await c.py({ op: 'focus' });
    let ready = false;
    for (let w = 0; w < 40; w++) {
      if (!(await shellUp(c)) && (await c.py({ op: 'fg' })).title === 'PerfTarget') { ready = true; break; }
      await sleep(100);
    }
    out.push(ready ? await openShell(c) : null);
    await hideShell(c);
  }
  return { open: out };
}

async function reopenAfterIdle(c) {
  const lat = [], notes = [];
  const pinned = (await c.P.tabs()).find((t) => /pinned/i.test(t.name))?.name;
  const onInboxRow1 = (s) => s.tab === 'Inbox' && s.q === '' && s.idx === 0 && s.id > 0 && s.first === s.id;
  for (let i = 0; i < c.reps; i++) {
    c.step(`reopen #${i + 1}`);
    await openShell(c);
    if (pinned) await ensureTab(c, pinned);
    await hideShell(c);
    const hideAt = await c.P.now();
    await sleep(5600);
    const before = await c.P.snap();
    // The shell resets to Inbox row 1 while hidden, so there need not be any new paint after the
    // hotkey. Verify the live page state / first-row marker instead of waiting for a paint event.
    const r = await c.py({ op: 'open' });
    if (!r.fg) {
      lat.push(null);
      notes.push({ shownBefore: before.tab, firstPaintTab: null, firstPaintMs: null, resetEventMs: null, staleFrame: true });
      await hideShell(c);
      continue;
    }
    let s = await c.P.snap();
    let landed = onInboxRow1(s) ? s : null;
    if (!landed) {
      // A reset emitted on show lands asynchronously: allow that fallback briefly without requiring a paint.
      const end = Date.now() + 1500;
      while (!landed && Date.now() < end) {
        await sleep(25);
        s = await c.P.snap();
        if (onInboxRow1(s)) landed = s;
      }
    }
    let ms = null;
    if (landed) {
      // Same latency channel as quickOpen: hotkey -> the page receiving a live Home key.
      const k = await c.py({ op: 'keys', seq: [{ k: 'home' }] });
      const hit = k.times.length ? await c.P.wait("s.ev==='key' && s.key==='Home'", r.hot, 3000) : null;
      ms = hit ? hit.t - r.hot : null;
    }
    lat.push(ms);
    const reset = await c.P.page.evaluate(([from]) => {
      const e = window.__perf.L.find((x) => x.ev === 'event' && x.name === 'reset' && x.t >= from);
      return e ? e.t : null;
    }, [hideAt]);
    notes.push({ shownBefore: before.tab, firstPaintTab: landed?.tab ?? s.tab ?? null, firstPaintMs: ms != null ? Math.round(ms) : null,
      resetEventMs: reset != null ? Math.round(reset - r.hot) : null, staleFrame: !landed });
    await hideShell(c);
  }
  return { reopen: lat, reopenNotes: notes };
}

async function arrows(c) {
  const res = {};
  await openShell(c);
  await ensureTab(c, 'Inbox');
  for (const gap of c.gaps) {
    let r = await c.py({ op: 'keys', seq: [{ k: 'home' }] });
    await c.P.wait("s.ev==='paint' && s.idx===0", r.times[0], 3000);
    const n = (await c.P.snap()).n;
    const downs = Math.min(50, n - 1);
    r = await c.py({ op: 'keys', seq: Array.from({ length: downs }, () => ({ k: 'down', gap })) });
    const lat = [];
    for (let i = 0; i < downs; i++) {
      const hit = await c.P.wait(`s.ev==='paint' && s.idx>=${i + 1}`, r.times[i], 3000);
      lat.push(hit ? hit.t - r.times[i] : null);
    }
    res[`arrow-${gap}ms`] = lat;
    // Page from a known position: the downs above leave the cursor wherever the DB size
    // dictates (at the last row when the history is short), where PageDown cannot move and
    // every sample would read as a miss. Home first; a list that fits on one screen is skipped, not missed.
    const sinceHome = await c.P.now();
    r = await c.py({ op: 'keys', seq: [{ k: 'home' }] });
    if (r.times.length) await c.P.wait('s.ev===\'paint\' && s.idx===0', sinceHome, 3000);
    const page = [];
    for (let i = 0; i < 3; i++) {
      const s0 = await c.P.snap();
      if (s0.idx >= s0.n - 1) { res.pageNotes = [`gap ${gap}ms: ${s0.n} rows fit without paging`]; break; }
      r = await c.py({ op: 'keys', seq: [{ k: 'pgdn' }] });
      if (!r.times.length) { page.push(null); continue; }
      // Same clock as every other key: the send time, never the harness round trip before it.
      const hit = await c.P.wait(`s.ev==='paint' && s.idx>${s0.idx}`, r.times[0], 3000);
      page.push(hit ? Math.round(hit.t - r.times[0]) : null);
    }
    res.pagedown = (res.pagedown ?? []).concat(page);
    const jumps = [];
    for (const [k, pred] of [['end', `s.idx===${n - 1}`], ['home', 's.idx===0']]) {
      r = await c.py({ op: 'keys', seq: [{ k }] });
      const hit = await c.P.wait(`s.ev==='paint' && ${pred}`, r.times[0], 3000);
      jumps.push(hit ? hit.t - r.times[0] : null);
    }
    res['end/home'] = (res['end/home'] ?? []).concat(jumps);
  }
  await hideShell(c);
  return res;
}

async function tabSwitch(c) {
  const res = {}, notes = [];
  await openShell(c);
  await ensureTab(c, 'Inbox');
  const tabs = await c.P.tabs();
  for (const gap of c.gaps) {
    // One full cycle visits every tab; repeat until each gap has >= reps samples.
    for (let rep = 0; rep < Math.max(1, Math.ceil(c.reps / tabs.length)); rep++) {
      const s0 = await c.P.snap();
      const at = tabs.findIndex((t) => t.name === s0.tab);
      const r = await c.py({ op: 'keys', seq: tabs.map(() => ({ k: 'right', gap })) });
      const lat = res[`tab-${gap}ms`] ?? (res[`tab-${gap}ms`] = []);
      for (let i = 0; i < tabs.length; i++) {
        const want = tabs[(Math.max(0, at) + i + 1) % tabs.length];
        const rowsReady = want.count === 0 ? 'true' : 's.first!==-1';
        const hit = await c.P.wait(`s.ev==='paint' && s.tab===${JSON.stringify(want.name)} && ${rowsReady}`, r.times[i], 3000);
        if (hit) lat.push(hit.t - r.times[i]);
        else notes.push(`gap ${gap}ms: ${want.name} never painted (coalesced or slow)`);
      }
    }
  }
  await hideShell(c);
  return { ...res, tabNotes: notes };
}

async function search(c) {
  const res = { 'search-keystroke': [], 'search-results': [] };
  await openShell(c);
  await ensureTab(c, 'Inbox');
  for (const q of [c.word, 'tag:image']) {
    for (const gap of c.gaps) {
      // Clear deterministically: Esc until the box is empty (an Esc on an empty box hides
      // the popup instead, so reopen when that happens).
      for (let e = 0; e < 3 && (await c.P.snap()).q; e++) {
        await c.py({ op: 'keys', seq: [{ k: 'esc' }] });
        await sleep(200);
        if (!(await shellUp(c))) await openShell(c);
      }
      const sincePage = await c.P.now();
      const r = await c.py({ op: 'keys', seq: [...q].map((ch) => ({ k: ch, gap })) });
      if (!r.times.length) {
        for (let i = 0; i < q.length; i++) res['search-keystroke'].push(null);
        res['search-results'].push(null);
        continue;
      }
      for (let i = 0; i < q.length; i++) {
        const hit = await c.P.wait(`s.ev==='paint' && s.q.startsWith(${JSON.stringify(q.slice(0, i + 1))})`, r.times[i], 3000);
        res['search-keystroke'].push(hit ? hit.t - r.times[i] : null);
      }
      // Results are settled when the rows (not the paints) stop changing: thumbnail loads
      // keep painting long after the list is correct, so a paint-quiet timer either fires
      // early on a quiet gap or never fires at all. All page-clock, no send-time mixing.
      const echo = await c.P.wait(`s.ev==='paint' && s.q===${JSON.stringify(q)}`, sincePage, 5000);
      if (!echo) { res['search-results'].push(null); continue; }
      let last = '', steady = 0, done = null;
      for (let w = 0; w < 400; w++) {
        const s = await c.P.snap();
        if (s.q !== q) { last = ''; await sleep(25); continue; }
        // Track the result set (total hits, first row, count label), not the number of mounted DOM rows:
        // a preview body loading later re-measures row heights and remounts the virtual window without the results changing.
        const key = JSON.stringify([s.n, s.first, s.count]);
        const t = await c.P.now();
        if (key === last) {
          if (t - steady >= 500) { done = steady; break; } // settled when the rows last changed, not when we stopped watching
        } else { last = key; steady = t; }
        await sleep(25); // finer than the 100 ms polls this used to take: the change time is observed, not rounded up
      }
      res['search-results'].push(done != null ? Math.round(done - echo.t) : null);
    }
  }
  await hideShell(c);
  return res;
}

module.exports = { openShell, hideShell, ensureTab, shellUp, quickOpen, reopenAfterIdle, arrows, tabSwitch, search };
