// Scenarios 1-5: open, reopen-after-idle, arrow keys, tab switching, search. Each returns { name: samples[] , notes }.
const { sleep } = require('./lib.cjs');

// A hidden popup can still own the foreground (seen after a hotkey toggle-close): open = ours AND visible.
const shellUp = async (c) => { const f = await c.py({ op: 'fg' }); return f.pid === c.pid && f.visible; };

/** Hotkey; the helper waits until the popup is the VISIBLE foreground, then taps Home once.
 * Latency = hotkey -> the page receives that Home (keys are live). Blind taps right after the hotkey closed the popup. */
async function openShell(c) {
  if (await shellUp(c)) return 0;
  const r = await c.py({ op: 'open' });
  if (!r.fg) return null;
  const hit = await c.P.wait("s.ev==='key' && s.key==='Home'", r.hot, 3000);
  return hit ? hit.t - r.hot : null;
}

/** Escape until the shell is gone (the first Escape may only clear the search), then our target gets focus back. */
async function hideShell(c) {
  for (let i = 0; i < 4 && (await shellUp(c)); i++) {
    await c.py({ op: 'keys', seq: [{ k: 'esc' }] });
    await sleep(250);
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
    await c.py({ op: 'focus' });
    await sleep(1200); // under the 5 s reset: a plain reopen
    out.push(await openShell(c));
    await hideShell(c);
  }
  return { open: out };
}

async function reopenAfterIdle(c) {
  const lat = [], notes = [];
  const pinned = (await c.P.tabs()).find((t) => /pinned/i.test(t.name))?.name;
  for (let i = 0; i < c.reps; i++) {
    c.step(`reopen #${i + 1}`);
    await openShell(c);
    if (pinned) await ensureTab(c, pinned);
    await hideShell(c);
    await sleep(5600);
    const before = await c.P.snap();
    const r = await c.py({ op: 'keys', seq: [{ k: 'hot' }] });
    const t0 = r.times[0];
    const done = await c.P.wait("s.ev==='paint' && s.tab==='Inbox' && s.idx===0", t0, 6000);
    const first = await c.P.wait("s.ev==='paint'", t0, 6000);
    const reset = await c.P.wait("s.ev==='event' && s.name==='reset'", t0, 3000);
    lat.push(done ? done.t - t0 : null);
    notes.push({ shownBefore: before.tab, firstPaintTab: first?.tab ?? null, firstPaintMs: first ? Math.round(first.t - t0) : null,
      resetEventMs: reset ? Math.round(reset.t - t0) : null, staleFrame: !!first && first.tab !== 'Inbox' });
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
    const page = [];
    for (let i = 0; i < 3; i++) {
      const prev = (await c.P.snap()).idx;
      r = await c.py({ op: 'keys', seq: [{ k: 'pgdn' }] });
      const hit = await c.P.wait(`s.ev==='paint' && s.idx>${prev}`, r.times[0], 3000);
      page.push(hit ? hit.t - r.times[0] : null);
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
      if ((await c.P.snap()).q) {
        await c.py({ op: 'keys', seq: [{ k: 'esc' }] });
        await sleep(400);
      }
      const r = await c.py({ op: 'keys', seq: [...q].map((ch) => ({ k: ch, gap })) });
      for (let i = 0; i < q.length; i++) {
        const hit = await c.P.wait(`s.ev==='paint' && s.q.startsWith(${JSON.stringify(q.slice(0, i + 1))})`, r.times[i], 3000);
        res['search-keystroke'].push(hit ? hit.t - r.times[i] : null);
      }
      const tl = r.times[r.times.length - 1];
      const last = await c.P.settle(tl, 400, 10000);
      res['search-results'].push(last ? last.t - tl : null);
    }
  }
  await hideShell(c);
  return res;
}

module.exports = { openShell, hideShell, ensureTab, shellUp, quickOpen, reopenAfterIdle, arrows, tabSwitch, search };
