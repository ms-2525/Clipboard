// Scenario "word": keyboard-only paste into a REAL Word document the owner opened (Document1), verified through
// Word's COM object model: text read back, tables, rows/columns, pictures. Word is only ever the paste target;
// the document is emptied between cases and never saved. Run: run.ps1 -Only word
const path = require('path');
const { execFileSync } = require('child_process');
const fs = require('fs');
const os = require('os');
const { sleep } = require('./lib.cjs');
const { openShell, hideShell } = require('./scenarios.cjs');
const { navTo } = require('./paste.cjs');

const ps = (...args) => execFileSync('powershell', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', path.join(__dirname, 'word.ps1'), ...args],
  { encoding: 'utf8', timeout: 300000 }).trim(); // Word lays out a 2.4M-char paste for minutes
const norm = (s) => (s ?? '').replace(/\r\n/g, '\n').replace(/\r/g, '\n').replace(/[ \t\n]+$/, '');

/** Polls Word until the body stops changing for 1.5 s (big pastes render for a while), up to 90 s. */
async function settled(textFile) {
  let last = '', since = Date.now(), st = null;
  const end = Date.now() + 90000;
  while (Date.now() < end) {
    st = JSON.parse(ps('stats'));
    const key = JSON.stringify(st);
    if (key !== last) { last = key; since = Date.now(); }
    else if (st.chars > 1 && Date.now() - since > 1500) break;
    await sleep(400);
  }
  return JSON.parse(ps('stats', '-Text', textFile));
}

async function word(c) {
  const q = async (sql, args) => (await c.py({ op: 'db', sql, args })).rows;
  const rows = (await q(`select i.id, i.kind, b.html is not null, length(b.text), b.image is not null, b.text
    from items i left join item_bodies b on b.item_id = i.id where i.tab_id is null order by i.sort_seq desc, i.id desc`))
    .map(([id, kind, html, len, img, text]) => ({ id, kind, html: !!html, len: len ?? 0, img: !!img, text }));
  const inbox = c.cfg.showImagesInAll === false ? rows.filter((r) => !r.img && r.kind !== 'image') : rows;
  const images = rows.filter((r) => r.img || r.kind === 'image');
  const pinnedTab = (await q("select id from tabs where kind='builtin' limit 1"))[0]?.[0];
  const pinned = (await q(`select i.id, i.kind, b.html is not null, length(b.text), b.image is not null, b.text from items i
    left join item_bodies b on b.item_id = i.id where i.tab_id=? order by i.sort_seq desc, i.id desc`, [pinnedTab]))
    .map(([id, kind, html, len, img, text]) => ({ id, kind, html: !!html, len: len ?? 0, img: !!img, text }));
  const lines = (r) => norm(r.text).split('\n').length;
  const at = (tab, list, pred) => { const i = list.findIndex(pred); return i < 0 ? null : { tab, idx: i, row: list[i] }; };

  const cases = [
    ['plain text', at('Inbox', inbox, (r) => r.kind === 'text' && !r.html && r.len > 50 && r.len < 3000 && !r.text.includes('\t'))],
    ['rich table (HTML)', at('Inbox', inbox, (r) => r.html && r.text?.includes('\t') && r.len < 300000)],
    ['rich table, plain paste', at('Inbox', inbox, (r) => r.html && r.text?.includes('\t') && r.len < 300000), true],
    ['20,000+ row table', at('Inbox', inbox, (r) => !r.html && r.text?.includes('\t') && lines(r) >= 20000)],
    ['last Inbox row', inbox.length ? { tab: 'Inbox', idx: inbox.length - 1, row: inbox[inbox.length - 1] } : null],
    ['photo', images.length ? { tab: 'Images', idx: Math.floor(images.length / 2), row: images[Math.floor(images.length / 2)] } : null],
    ['pinned', pinned.length ? { tab: 'Pinned', idx: 0, row: pinned[0] } : null],
  ];

  const hwnd = +ps('hwnd');
  await c.py({ op: 'settarget', hwnd });
  const results = [], lat = [];
  const tmp = path.join(os.tmpdir(), 'clip-word-body.txt');
  try {
    for (const [name, want, plain] of cases) {
      c.step(`word: ${name}`);
      if (!want) { results.push({ name, skipped: 'no such row in this DB' }); continue; }
      ps('clear');
      const fg = await c.py({ op: 'focus' });
      if (!/Word/.test(fg.title ?? '')) { results.push({ name, ok: false, why: 'Word did not take the foreground: ' + fg.title }); continue; }
      await openShell(c);
      const navError = await navTo(c, want);
      const rec = { name, id: want.row.id, kind: want.row.kind, chars: want.row.len };
      if (navError) { results.push({ ...rec, ok: false, why: 'navigation: ' + navError }); await hideShell(c); continue; }
      const t0 = Date.now();
      const r = await c.py({ op: 'keys', seq: [{ k: plain ? 'plainpaste' : 'enter' }] });
      if (!r.times.length) { results.push({ ...rec, ok: false, why: 'keys refused: ' + r.aborted }); continue; }
      const st = await settled(tmp);
      rec.ms = Date.now() - t0;
      const got = norm(fs.readFileSync(tmp, 'utf8'));
      const isImage = want.row.img || want.row.kind === 'image';
      if (isImage) {
        rec.ok = st.pictures === 1;
        rec.detail = `${st.pictures} picture(s) in Word`;
      } else if (want.row.html && !plain && want.row.text.includes('\t')) {
        const wantRows = lines(want.row), wantCols = norm(want.row.text).split('\n')[0].split('\t').length;
        rec.ok = st.tables >= 1 && st.rows === wantRows && st.cols === wantCols;
        rec.detail = `Word table ${st.rows} x ${st.cols}, stored ${wantRows} x ${wantCols}`;
      } else {
        const expect = norm(want.row.text);
        rec.ok = got === expect && st.tables === 0;
        let at = 0; while (at < got.length && got[at] === expect[at]) at++;
        rec.detail = `${got.length} chars in Word, stored ${expect.length}, tables ${st.tables}` + (rec.ok ? '' : `, first difference at char ${at}`);
      }
      lat.push(rec.ms);
      results.push(rec);
      c.step(`word: ${name} -> ${rec.ok ? 'OK' : 'FAIL'} (${rec.detail})`);
    }
  } finally {
    ps('clear');
    await c.py({ op: 'settarget', hwnd: 0 });
    await c.py({ op: 'focus' });
  }
  return { wordResults: results, 'word-paste': lat };
}

module.exports = { word };
