// Entry point (run.ps1 calls this once ClipProbe is up): runs the scenarios, then writes results.json + summary.md.
// node drive.cjs --out <dir> --stalls <file> [--port 9333] [--reps 10] [--cores 4] [--gaps 120,40] [--only open,reopen,...]
const fs = require('fs');
const path = require('path');
const { startPy, attach, stats, sleep } = require('./lib.cjs');
const S = require('./scenarios.cjs');
const { paste, capture } = require('./paste.cjs');
const { word: wordPaste } = require('./word.cjs');

const arg = (name, def) => { const i = process.argv.indexOf('--' + name); return i > 0 ? process.argv[i + 1] : def; };
const out = arg('out'), stallsFile = arg('stalls');
const reps = +arg('reps', 10), cores = +arg('cores', 4), port = +arg('port', 9333);
const gaps = arg('gaps', '120,40').split(',').map(Number);
const only = arg('only', 'open,reopen,arrows,tabs,search,paste,capture').split(',');
const mask = cores > 0 ? (2 ** cores) - 1 : 0;
const dataDir = path.join(process.env.APPDATA, 'ClipProbe');

// Budgets in ms (owner benchmark: Win11, 8 GB, i3 10th gen). `info` rows are reported, not judged.
const BUDGET = {
  open: 150, reopen: 150, 'arrow-120ms': 50, 'arrow-40ms': 50, pagedown: 50, 'end/home': 50,
  'tab-120ms': 100, 'tab-40ms': 100, 'search-keystroke': 50, 'search-results': 200, paste: 400,
  toast: { ms: 500, info: true }, stored: { ms: 3000, info: true }, 'word-paste': { ms: 5000, info: true },
};
const LABEL = {
  open: 'Quick open (hotkey -> keys work)', reopen: 'Reopen after 5 s -> Inbox row 1', 'arrow-120ms': 'Arrow Down, 120 ms apart',
  'arrow-40ms': 'Arrow Down, 40 ms apart', pagedown: 'Page Down', 'end/home': 'End / Home', 'tab-120ms': 'Tab switch, 120 ms apart',
  'tab-40ms': 'Tab switch, 40 ms apart', 'search-keystroke': 'Search: each typed letter shows', 'search-results': 'Search: results settled',
  paste: 'Paste: Enter -> text arrives', toast: 'Copy -> toast visible', stored: 'Copy -> saved in history',
  'word-paste': 'Paste into Word: Enter -> settled in Word',
};

const step = (m) => { const l = `${new Date().toISOString().slice(11, 23)} ${m}`; console.log(l); fs.appendFileSync(path.join(out, 'progress.log'), l + '\n'); };

(async () => {
  let py, P;
  try {
    fs.mkdirSync(out, { recursive: true });
    step('start');
    const cfg = JSON.parse(fs.readFileSync(path.join(dataDir, 'config.json'), 'utf8'));
    py = startPy(path.join(dataDir, 'clip.db'));
    await py({ op: 'focus' });
    step('target window up');
    P = await attach(port);
    step('page attached');
    const procs = () => py({ op: 'procs', mask });
    const mem = [{ at: 'start', ...(await procs()) }];
    step(`cpu capped to ${cores || 'all'} threads, memory ${mem[0].totalMB} MB working set / ${mem[0].privateMB} MB private`);
    const pid = mem[0].pid;
    if (!pid) throw new Error('ClipProbe is not running: ' + JSON.stringify(mem[0]));
    if (stallsFile) await py({ op: 'sample', pid, out: stallsFile });

    const heads = (await py({ op: 'db', sql: "select substr(b.text,1,300) from items i join item_bodies b on b.item_id = i.id where i.kind!='image' and b.text is not null limit 400" })).rows;
    const freq = {};
    for (const [t] of heads) for (const w of (t.match(/[A-Za-z]{5,}/g) ?? [])) freq[w.toLowerCase()] = (freq[w.toLowerCase()] ?? 0) + 1;
    const word = Object.entries(freq).sort((a, b) => b[1] - a[1])[0]?.[0] ?? 'invoice';

    const c = { py, P, pid, reps, gaps, cfg, word, step };
    const runs = { open: S.quickOpen, reopen: S.reopenAfterIdle, arrows: S.arrows, tabs: S.tabSwitch, search: S.search, paste, capture, word: wordPaste };
    const samples = {}, notes = {}, windows = [];
    for (const name of only) {
      const t0 = Date.now();
      step(name + ' ...');
      try {
        const r = await runs[name](c);
        for (const [k, v] of Object.entries(r)) (Array.isArray(v) && v.length > 0 && v.every((x) => x == null || typeof x === 'number') ? samples : notes)[k] = v;
      } catch (e) {
        notes[name + 'Error'] = String(e.stack ?? e);
        await S.hideShell(c).catch(() => {});
      }
      const t1 = Date.now();
      windows.push({ name, t0, t1, longtasks: await P.longtasks(t0, t1) });
      mem.push({ at: name, ...(await procs()) });
      await P.trim();
      step(`${name} done in ${Math.round((t1 - t0) / 1000)} s`);
    }
    await sleep(500);
    py.close();

    const stalls = fs.existsSync(stallsFile) ? fs.readFileSync(stallsFile, 'utf8').trim().split('\n').filter(Boolean).map((l) => JSON.parse(l)) : [];
    const perWindow = windows.map((w) => {
      const s = stalls.filter((x) => !x.unpumped && x.t >= w.t0 && x.t <= w.t1); // unpumped = a worker thread's idle dispatcher window, not the UI
      return { scenario: w.name, uiStallMax: Math.max(0, ...s.map((x) => x.ms)), uiStallsOver100: s.filter((x) => x.ms > 100).length,
        notResponding: s.filter((x) => x.ms > 5000 || x.timeout).length, pageLongTaskMax: Math.round(Math.max(0, ...w.longtasks.map((x) => x.ms))),
        pageLongTasks: w.longtasks.length };
    });

    const rows = Object.entries(samples).map(([k, v]) => {
      const st = stats(v), b = BUDGET[k], ms = typeof b === 'object' ? b.ms : b, missed = v.filter((x) => x == null).length;
      const pass = b == null ? 'n/a' : typeof b === 'object' && b.info ? 'info' : missed === 0 && st.p95 != null && st.p95 <= ms ? 'PASS' : 'FAIL';
      return { key: k, label: LABEL[k] ?? k, ...st, missed, budget: ms ?? null, pass };
    });
    const pr = notes.pasteResults ?? [];
    const pasteOk = pr.filter((x) => !x.skipped);
    const memEnd = mem[mem.length - 1];
    const result = { when: new Date().toISOString(), reps, gaps, cores, word, rows, perWindow, memory: mem, notes, stalls };
    fs.writeFileSync(path.join(out, 'results.json'), JSON.stringify(result, null, 1));

    const md = [];
    md.push(`# Clip perf run ${result.when}`, '', `CPU limited to ${cores || 'all'} logical processors; reps ${reps}; key gaps ${gaps.join(' / ')} ms; search word "${word}".`, '');
    md.push('| What | p50 ms | p95 ms | max ms | samples | missed | budget ms | result |', '|---|---|---|---|---|---|---|---|');
    for (const r of rows) md.push(`| ${r.label} | ${r.p50 ?? '-'} | ${r.p95 ?? '-'} | ${r.max ?? '-'} | ${r.n} | ${r.missed} | ${r.budget ?? '-'} | ${r.pass} |`);
    if (pasteOk.length) {
      const good = pasteOk.filter((x) => x.correct).length;
      md.push(`| Paste: right content arrived | | | | ${pasteOk.length} | ${pasteOk.length - good} wrong/missing | 100% | ${good === pasteOk.length ? 'PASS' : 'FAIL'} |`);
    }
    md.push(`| Memory app + WebView2 at end | | | ${memEnd.totalMB ?? '-'} MB (private ${memEnd.privateMB ?? '-'} MB) | | | 400 MB | ${memEnd.totalMB <= 400 ? 'PASS' : 'FAIL'} |`, '');
    md.push('## App frozen? (UI thread did not answer)', '', '| Scenario | longest UI stall ms | stalls > 100 ms | Not Responding (> 5 s) | longest page task ms | result |', '|---|---|---|---|---|---|');
    for (const w of perWindow) md.push(`| ${w.scenario} | ${w.uiStallMax} | ${w.uiStallsOver100} | ${w.notResponding} | ${w.pageLongTaskMax} | ${w.uiStallMax <= 100 ? 'PASS' : 'FAIL'} |`);
    if (notes.reopenNotes) md.push('', '## Reopen after 5 s', '', ...notes.reopenNotes.map((n, i) => `- #${i + 1}: before ${n.shownBefore}; first paint ${n.firstPaintTab} at ${n.firstPaintMs} ms; reset event ${n.resetEventMs} ms${n.staleFrame ? ' **STALE TAB SHOWN**' : ''}`));
    if (pr.length) md.push('', '## Every paste', '', ...pr.map((x) => `- ${x.kind} ${x.tab ?? ''} #${(x.idx ?? -1) + 1} id ${x.id ?? '-'} (${x.rowKind ?? ''}, ${x.chars ?? 0} chars): ${x.skipped ?? (x.correct ? 'OK' : 'FAIL')} ${x.ms != null ? x.ms + ' ms' : ''} ${x.error ?? x.detail ?? ''}${x.shellStillOpen ? ' (popup stayed open)' : ''}`));
    const wr = notes.wordResults ?? [];
    if (wr.length) md.push('', '## Paste into Word (Document1)', '', ...wr.map((x) => `- ${x.name} id ${x.id ?? '-'} (${x.kind ?? ''}, ${x.chars ?? 0} chars): ${x.skipped ?? (x.ok ? 'OK' : 'FAIL')} ${x.ms != null ? x.ms + ' ms' : ''} ${x.why ?? x.detail ?? ''}`));
    if (notes.captures) md.push('', '## Every copy', '', ...notes.captures.map((x) => `- ${x.kind} ${(x.bytes / 1e6).toFixed(1)} MB: toast ${x.toastMs ?? 'never'} ms, saved ${x.stored ? x.storedMs + ' ms' : 'NO'}`));
    if (notes.bursts) md.push('', ...notes.bursts.map((b) => `- burst: ${b.copies} copies in 1 s -> ${b.stored} saved`));
    if (notes.tabNotes?.length) md.push('', '## Tab notes', '', ...notes.tabNotes.map((n) => '- ' + n));
    for (const [k, v] of Object.entries(notes)) if (k.endsWith('Error')) md.push('', `## ${k}`, '', '```', v, '```');
    fs.writeFileSync(path.join(out, 'summary.md'), md.join('\n') + '\n');
    console.log(md.join('\n'));
  } finally {
    py?.close();
    await P?.browser.close().catch(() => {});
  }
  process.exit(0);
})().catch((e) => { console.error(e); process.exit(1); });
