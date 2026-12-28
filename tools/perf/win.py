"""Win32 side of the perf harness. Two modes:
  win.py serve <db>          JSON-lines command server on stdin/stdout + the Tk paste target (window "PerfTarget")
  win.py sample <pid> <out>  UI-thread hang sampler: SendMessageTimeout(WM_NULL) to one window per thread of <pid>
All times are epoch milliseconds (same clock as node Date.now and page performance.timeOrigin+now)."""
import ctypes, json, os, queue, sqlite3, struct, sys, threading, time
from ctypes import wintypes as W

u = ctypes.WinDLL('user32', use_last_error=True)
k32 = ctypes.WinDLL('kernel32', use_last_error=True)
g32 = ctypes.WinDLL('gdi32')
sh = ctypes.WinDLL('shell32')
u.GetClipboardData.restype = W.HANDLE
u.SetClipboardData.restype = W.HANDLE
u.SetClipboardData.argtypes = [W.UINT, W.HANDLE]
k32.GlobalAlloc.restype = W.HGLOBAL
k32.GlobalLock.restype = ctypes.c_void_p
k32.GlobalLock.argtypes = [W.HGLOBAL]
k32.GlobalUnlock.argtypes = [W.HGLOBAL]
k32.GlobalSize.restype = ctypes.c_size_t
k32.GlobalSize.argtypes = [W.HGLOBAL]
u.SendMessageTimeoutW.argtypes = [W.HWND, W.UINT, W.WPARAM, W.LPARAM, W.UINT, W.UINT, ctypes.POINTER(ctypes.c_size_t)]
now = lambda: time.time() * 1000


class KI(ctypes.Structure): _fields_ = [('wVk', W.WORD), ('wScan', W.WORD), ('dwFlags', W.DWORD), ('time', W.DWORD), ('ex', ctypes.c_size_t)]
class MI(ctypes.Structure): _fields_ = [('dx', W.LONG), ('dy', W.LONG), ('d', W.DWORD), ('f', W.DWORD), ('t', W.DWORD), ('ex', ctypes.c_size_t)]
class UN(ctypes.Union): _fields_ = [('ki', KI), ('mi', MI)]
class IN(ctypes.Structure): _fields_ = [('type', W.DWORD), ('u', UN)]


VK = {'right': 0x27, 'left': 0x25, 'up': 0x26, 'down': 0x28, 'enter': 0x0D, 'esc': 0x1B, 'home': 0x24, 'end': 0x23,
      'pgdn': 0x22, 'pgup': 0x21, 'shift': 0x10, 'f24': 0x87, 'pause': 0x13, 'ctrl': 0x11, 'alt': 0x12, 'f11': 0x7A, 'back': 0x08}
EXTENDED = {0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28}


def send(events):
    """events: (vk, up) pairs, or ('u', char, up) for a unicode character."""
    arr = []
    for e in events:
        if e[0] == 'u':
            arr.append(IN(1, UN(ki=KI(0, ord(e[1]), 4 | (2 if e[2] else 0), 0, 0))))
        else:
            vk, up = e
            arr.append(IN(1, UN(ki=KI(vk, 0, (2 if up else 0) | (1 if vk in EXTENDED else 0), 0, 0))))
    a = (IN * len(arr))(*arr)
    u.SendInput(len(arr), a, ctypes.sizeof(IN))


def tap(name): send([(VK[name], False), (VK[name], True)])
def hotkey(): send([(0x11, False), (0x12, False), (0x7A, False), (0x7A, True), (0x12, True), (0x11, True)])  # Ctrl+Alt+F11


def title(h):
    b = ctypes.create_unicode_buffer(256); u.GetWindowTextW(h, b, 256); return b.value


def windows_of(pid, visible_only=False):
    out = []
    @ctypes.WINFUNCTYPE(W.BOOL, W.HWND, W.LPARAM)
    def cb(h, _):
        p = W.DWORD(); u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value == pid and (not visible_only or u.IsWindowVisible(h)): out.append(h)
        return True
    u.EnumWindows(cb, 0)
    # message-only windows (the hotkey sink) are not enumerated by EnumWindows
    h = None
    while True:
        h = u.FindWindowExW(W.HWND(-3), h, None, None)
        if not h: break
        p = W.DWORD(); u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value == pid: out.append(h)
    return out


def fg_info():
    h = u.GetForegroundWindow(); p = W.DWORD(); u.GetWindowThreadProcessId(h, ctypes.byref(p))
    return {'title': title(h), 'pid': p.value, 'visible': bool(u.IsWindowVisible(h))}


# ---- clipboard -------------------------------------------------------------------------------
CF_UNICODETEXT, CF_DIB = 13, 8
CF_HTML = u.RegisterClipboardFormatW('HTML Format')


def _open():
    for _ in range(100):
        if u.OpenClipboard(None): return True
        time.sleep(0.01)
    return False


def _put(fmt, data: bytes):
    h = k32.GlobalAlloc(0x0002, len(data)); p = k32.GlobalLock(h)
    ctypes.memmove(p, data, len(data)); k32.GlobalUnlock(h); u.SetClipboardData(fmt, h)


def set_clip(parts):
    if not _open(): raise RuntimeError('clipboard busy')
    try:
        u.EmptyClipboard()
        for fmt, data in parts: _put(fmt, data)
    finally:
        u.CloseClipboard()


def cf_html(fragment):
    head = 'Version:0.9\r\nStartHTML:{:010d}\r\nEndHTML:{:010d}\r\nStartFragment:{:010d}\r\nEndFragment:{:010d}\r\n'
    pre, post = '<html><body><!--StartFragment-->', '<!--EndFragment--></body></html>'
    hl = len(head.format(0, 0, 0, 0)); body = (pre + fragment + post).encode('utf-8')
    sf = hl + len(pre.encode()); ef = sf + len(fragment.encode('utf-8'))
    return head.format(hl, hl + len(body), sf, ef).encode('ascii') + body + b'\0'


_tables = {}


def table(rows, cols, tag):
    """Excel-shaped copy (TSV + CF_HTML). Built once per size; only the TAGTAGTAG cell changes so dedupe never merges."""
    if (rows, cols) not in _tables:
        tsv = '\r\n'.join('\t'.join('TAGTAGTAG' if (r == 0 and c == 0) else f'R{r}C{c} {r * c * 1.25:.2f}' for c in range(cols)) for r in range(rows))
        html = '<table>' + ''.join('<tr>' + ''.join(f'<td>{x}</td>' for x in line.split('\t')) + '</tr>' for line in tsv.split('\r\n')) + '</table>'
        _tables[(rows, cols)] = (tsv, html)
    tsv, html = (s.replace('TAGTAGTAG', tag) for s in _tables[(rows, cols)])
    return [(CF_UNICODETEXT, (tsv + '\0').encode('utf-16-le')), (CF_HTML, cf_html(html))]


def dib(w, h, pixels: bytes):
    return struct.pack('<IiiHHIIiiII', 40, w, h, 1, 24, 0, len(pixels), 0, 0, 0, 0) + pixels


def photo_dib(w, h, tag):
    stride = (w * 3 + 3) // 4 * 4
    return dib(w, h, tag.to_bytes(8, 'little') + os.urandom(stride * h - 8))  # noise: incompressible, worst case PNG


def screenshot_dib(tag):
    """A real screen grab (what PrintScreen puts on the clipboard), with a counter stamped in so dedupe never hides it."""
    w, h = u.GetSystemMetrics(0), u.GetSystemMetrics(1)
    sdc = u.GetDC(None); mdc = g32.CreateCompatibleDC(sdc); bmp = g32.CreateCompatibleBitmap(sdc, w, h)
    g32.SelectObject(mdc, bmp); g32.BitBlt(mdc, 0, 0, w, h, sdc, 0, 0, 0x00CC0020)
    stride = (w * 3 + 3) // 4 * 4; buf = ctypes.create_string_buffer(stride * h)
    bi = ctypes.create_string_buffer(struct.pack('<IiiHHIIiiII', 40, w, h, 1, 24, 0, 0, 0, 0, 0, 0) + b'\0' * 16)
    g32.GetDIBits(mdc, bmp, 0, h, buf, bi, 0)
    g32.DeleteObject(bmp); g32.DeleteDC(mdc); u.ReleaseDC(None, sdc)
    return dib(w, h, tag.to_bytes(8, 'little') + buf.raw[8:])


def clip_image_size():
    if not _open(): return None
    try:
        h = u.GetClipboardData(CF_DIB)
        if not h: return None
        p = k32.GlobalLock(h); w, hh = struct.unpack('<ii', ctypes.string_at(p + 4, 8)); k32.GlobalUnlock(h)
        return [w, abs(hh)]
    finally:
        u.CloseClipboard()


# ---- sampler ---------------------------------------------------------------------------------
class RECT(ctypes.Structure): _fields_ = [('l', W.LONG), ('t', W.LONG), ('r', W.LONG), ('b', W.LONG)]
u.GetWindowRect.argtypes = [W.HWND, ctypes.POINTER(RECT)]


def main_window(pid):
    """The shell window: title == exe name AND the largest such window (the hidden notification window carries
    the same title on the toast thread and must not be mistaken for the UI thread)."""
    snap = k32.CreateToolhelp32Snapshot(2, 0); e = PE(); e.dwSize = ctypes.sizeof(PE); ok = k32.Process32FirstW(snap, ctypes.byref(e))
    exe = None
    while ok:
        if e.pid == pid: exe = os.path.splitext(e.exe)[0]; break
        ok = k32.Process32NextW(snap, ctypes.byref(e))
    k32.CloseHandle(snap)
    if not exe: return None
    best, best_area = None, -1
    for h in windows_of(pid):
        if title(h) != exe: continue
        r = RECT(); u.GetWindowRect(h, ctypes.byref(r))
        area = max(0, r.r - r.l) * max(0, r.b - r.t)
        if area > best_area: best, best_area = h, area
    return best


def sample(pid, out):
    """One WM_NULL per thread every 50 ms; a reply slower than 30 ms is logged as a stall.
    Only the shell's UI thread is sampled: WPF worker threads (toast, capture bitmap) create their
    own dispatcher windows and their busy time is not the app's window freezing."""
    res = ctypes.c_size_t()
    pumped, idle_workers = set(), set()  # a thread that never answered is a worker whose WPF objects made a dispatcher window it never pumps
    with open(out, 'a', buffering=1) as f:
        while True:
            h = main_window(pid)
            if not h:
                time.sleep(0.2); continue
            tid = u.GetWindowThreadProcessId(h, None)
            threads = {tid: h}
            if not threads and not windows_of(pid): time.sleep(0.5)
            for tid, h in threads.items():
                if tid in idle_workers: continue
                t0 = now(); ok = u.SendMessageTimeoutW(h, 0, 0, 0, 0, 5000, ctypes.byref(res)); ms = now() - t0
                if ok: pumped.add(tid)
                elif tid not in pumped:
                    idle_workers.add(tid); f.write(json.dumps({'t': round(t0), 'tid': tid, 'win': title(h), 'unpumped': True}) + chr(10)); continue
                if ms > 30 or not ok:
                    f.write(json.dumps({'t': round(t0), 'ms': round(ms), 'tid': tid, 'win': title(h), 'timeout': not ok}) + '\n')
            time.sleep(0.05)


# ---- process tree: CPU cap + memory (in-process: the run must not spawn helpers) ---------------
class PE(ctypes.Structure):
    _fields_ = [('dwSize', W.DWORD), ('cntUsage', W.DWORD), ('pid', W.DWORD), ('heap', ctypes.c_size_t), ('mod', W.DWORD),
                ('threads', W.DWORD), ('ppid', W.DWORD), ('prio', W.LONG), ('flags', W.DWORD), ('exe', W.WCHAR * 260)]


class PMC(ctypes.Structure):
    _fields_ = [('cb', W.DWORD), ('faults', W.DWORD), ('peakWs', ctypes.c_size_t), ('ws', ctypes.c_size_t),
                ('a', ctypes.c_size_t), ('b', ctypes.c_size_t), ('c', ctypes.c_size_t), ('d', ctypes.c_size_t),
                ('pagefile', ctypes.c_size_t), ('peakPagefile', ctypes.c_size_t), ('private', ctypes.c_size_t)]


k32.CreateToolhelp32Snapshot.restype = W.HANDLE
k32.OpenProcess.restype = W.HANDLE


def procs(mask=0, name='ClipProbe.exe'):
    snap = k32.CreateToolhelp32Snapshot(2, 0); e = PE(); e.dwSize = ctypes.sizeof(PE); rows = []
    ok = k32.Process32FirstW(snap, ctypes.byref(e))
    while ok:
        rows.append((e.pid, e.ppid, e.exe)); ok = k32.Process32NextW(snap, ctypes.byref(e))
    k32.CloseHandle(snap)
    root = next((p for p, _, x in rows if x.lower() == name.lower()), None)
    if root is None: return {'error': name + ' not running'}
    tree, i = [root], 0
    while i < len(tree):
        tree += [p for p, pp, _ in rows if pp == tree[i] and p not in tree]; i += 1
    total = private = app = 0
    for pid in tree:
        h = k32.OpenProcess(0x0200 | 0x1000 | 0x0010, False, pid)  # set info | query limited | vm read
        if not h: continue
        if mask: k32.SetProcessAffinityMask(h, ctypes.c_size_t(mask))
        m = PMC(); m.cb = ctypes.sizeof(PMC)
        if k32.K32GetProcessMemoryInfo(h, ctypes.byref(m), m.cb):
            total += m.ws; private += m.private
            if pid == root: app = m.ws
        k32.CloseHandle(h)
    mb = lambda b: round(b / 2 ** 20)
    return {'pid': root, 'processes': len(tree), 'appMB': mb(app), 'totalMB': mb(total), 'privateMB': mb(private)}


# ---- serve: Tk target + commands -------------------------------------------------------------
def serve(db):
    import tkinter as tk
    root = tk.Tk(); root.title('PerfTarget'); root.geometry('600x300+60+60')
    txt = tk.Text(root); txt.pack(fill='both', expand=1); txt.focus_set()
    # Tk does not always hand focus back to the text widget when the window is reactivated after Clip hid;
    # a Ctrl+V sent while the toplevel has focus is silently dropped and the test would call that a lost paste.
    state = {'modified_at': None, 'app': None}
    def on_mod(_):
        if txt.edit_modified() and state['modified_at'] is None: state['modified_at'] = now()
    txt.bind('<<Modified>>', on_mod)

    def resilient_paste(_e):
        # Tk's stock Ctrl+V opens the clipboard once and silently pastes nothing when another reader held it
        # for a moment (multi-MB clips under load); real editors retry a busy clipboard briefly.
        deadline = time.time() + 2
        data = None
        while True:
            try:
                data = root.clipboard_get()
                break
            except tk.TclError:
                if time.time() >= deadline:
                    return 'break'
                time.sleep(0.01)
        if data:
            txt.insert('insert', data)
        return 'break'
    txt.bind('<<Paste>>', resilient_paste)
    def idle(ms):
        end = now() + ms
        while now() < end:
            root.update(); time.sleep(0.002)

    cmds = queue.Queue()
    threading.Thread(target=lambda: [cmds.put(l) for l in sys.stdin], daemon=True).start()
    con = sqlite3.connect(f'file:{db}?mode=ro', uri=True)

    def target_hwnd(): return state.get('target') or u.FindWindowW(None, 'PerfTarget')  # settarget: e.g. a real Word window

    def focus():
        # Attach to the foreground thread (same trick as the app's ForegroundApp.Force). Never tap Alt:
        # a bare Alt puts the focused window - often this Tk window - into a modal menu loop.
        h = target_hwnd(); fg = u.GetForegroundWindow()
        if fg != h:
            me = k32.GetCurrentThreadId(); other = u.GetWindowThreadProcessId(fg, None)
            attached = other and other != me and u.AttachThreadInput(me, other, True)
            u.BringWindowToTop(h); u.SetForegroundWindow(h)
            if attached: u.AttachThreadInput(me, other, False)
        if not state.get('target'): txt.focus_force()  # an external target (Word) must keep the foreground
        root.update()
        return fg_info()

    def ours():
        p = W.DWORD(); u.GetWindowThreadProcessId(u.GetForegroundWindow(), ctypes.byref(p))
        if state.get('target'): return p.value in (state.get('app'), state.get('targetpid'))  # never the harness's own window
        return p.value in (os.getpid(), state.get('app'))

    def norm(s): return (s or '').replace('\r\n', '\n').replace('\r', '\n').rstrip()

    def run(c):
        op = c['op']
        if op == 'keys':  # [{k: name|char string, gap}] -> send times
            times = []
            for item in c['seq']:
                if not ours():  # safety: never type into a window the harness does not own
                    return {'times': times, 'aborted': fg_info()['title']}
                times.append(now())
                k = item['k']
                if k == 'hot': hotkey()
                elif k == 'plainpaste': send([(0x11, False), (0x10, False), (0x56, False), (0x56, True), (0x10, True), (0x11, True)])  # Ctrl+Shift+V
                elif k in VK: tap(k)
                else: send([('u', ch, up) for ch in k for up in (False, True)])
                idle(item.get('gap') or 0)
            return {'times': times}
        if op == 'open':  # hotkey, wait until the popup is the VISIBLE foreground; the driver then proves keys land with its own Home
            if not ours(): return {'aborted': fg_info()['title']}
            t_hot = now(); hotkey(); end = t_hot + c.get('timeout', 3000)
            while now() < end:
                f = fg_info()
                if f['pid'] == state['app'] and f['visible']:
                    return {'hot': t_hot, 'fg': now()}
                idle(2)
            return {'hot': t_hot, 'fg': None, 'last': fg_info()}
        if op == 'focus': return focus()
        if op == 'settarget':  # hwnd 0 = back to the harness's own PerfTarget window
            h = c.get('hwnd') or None; state['target'] = h; p = W.DWORD()
            if h: u.GetWindowThreadProcessId(h, ctypes.byref(p))
            state['targetpid'] = p.value or None; return {'pid': p.value}
        if op == 'procs':
            r = procs(c.get('mask', 0)); state['app'] = r.get('pid'); return r
        if op == 'sample':  # hang sampler on a daemon thread of this same process
            threading.Thread(target=sample, args=(c['pid'], c['out']), daemon=True).start(); return {}
        if op == 'fg': return fg_info()
        if op == 'watchfg':  # foreground/visibility transitions for c.ms after the call
            seen, end, t0 = [], now() + c.get('ms', 600), now()
            while now() < end:
                f = fg_info(); key = (f['pid'], f['visible'], f['title'])
                if not seen or seen[-1][1:] != list(key): seen.append([round(now() - t0)] + list(key))
                idle(3)
            return {'seen': seen}
        if op == 'clear':
            txt.delete('1.0', 'end'); root.update(); txt.edit_modified(False); state['modified_at'] = None; return {}
        if op == 'pasted':  # wait until the target text is stable, then compare with the DB row
            row = con.execute('select text from item_bodies where item_id=?', (c['id'],)).fetchone()
            want = norm(row[0] if row else None)
            # Done when the text matches, or once it has held still for 2 s at full length: a stray early
            # character must not end the wait before the paste lands (seen: "got 1 chars, want 407").
            end = now() + c.get('timeout', 15000); last, since = -1, now()
            while now() < end:
                root.update(); n = len(txt.get('1.0', 'end-1c'))
                if n != last: last, since = n, now()
                elif n >= len(want) and now() - since > 2000: break
                if n == len(want) and norm(txt.get('1.0', 'end-1c')) == want: break
                idle(50)
            got = txt.get('1.0', 'end-1c')
            return {'arrived': state['modified_at'], 'len': len(got), 'want': len(want), 'match': norm(got) == want}
        if op == 'clipimage':
            row = con.execute('select image from item_bodies where item_id=?', (c['id'],)).fetchone()
            png = row[0] if row and row[0] else b''
            want = list(struct.unpack('>II', png[16:24])) if len(png) >= 24 else None
            return {'got': clip_image_size(), 'want': want}
        if op == 'clipfiles':  # files rows paste as CF_HDROP: compare the clipboard path list, not target text
            row = con.execute('select text from item_bodies where item_id=?', (c['id'],)).fetchone()
            want = [os.path.normcase(p.strip()) for p in norm(row[0] if row and row[0] else '').split('\n') if p.strip()]
            got = []
            if _open():
                try:
                    h = u.GetClipboardData(15)
                    if h:
                        n = sh.DragQueryFileW(h, 0xFFFFFFFF, None, 0)
                        for i in range(n):
                            ln = sh.DragQueryFileW(h, i, None, 0)
                            buf = ctypes.create_unicode_buffer(ln + 1)
                            sh.DragQueryFileW(h, i, buf, ln + 1)
                            got.append(os.path.normcase(buf.value.strip()))
                finally:
                    u.CloseClipboard()
            return {'t': now(), 'got': got, 'want': want, 'match': got == want}
        if op == 'setclip':
            kind, tag = c['kind'], c['tag']
            if kind == 'text': parts = [(CF_UNICODETEXT, (f'perf text {tag} ' + 'lorem ipsum ' * 20 + '\0').encode('utf-16-le'))]
            elif kind == 'table': parts = table(c.get('rows', 20000), c.get('cols', 50), f'perf{tag}')
            elif kind == 'photo': parts = [(CF_DIB, photo_dib(c.get('w', 3000), c.get('h', 2000), tag))]
            else: parts = [(CF_DIB, screenshot_dib(tag))]
            t = now(); set_clip(parts); return {'t': t, 'bytes': sum(len(p[1]) for p in parts)}
        if op == 'toast':  # first time a visible non-shell window of pid appears after c.since
            end = now() + c.get('timeout', 4000)
            while True:
                vis = [h for h in windows_of(c['pid'], True) if title(h) not in c.get('ignore', [])]
                if vis: return {'t': now(), 'title': title(vis[0])}
                if now() >= end: return {'t': None}
                idle(10)
        if op == 'db':
            return {'rows': con.execute(c['sql'], c.get('args', [])).fetchall()}
        raise ValueError(op)

    busy = [False]

    def pump():
        if busy[0]: return  # idle() re-enters the Tk loop; commands stay strictly sequential
        busy[0] = True
        while not cmds.empty():
            line = cmds.get()
            try:
                c = json.loads(line); r = run(c); r['ok'] = True
            except Exception as e:  # report to the driver, never kill the target window
                r = {'ok': False, 'error': repr(e)}
            sys.stdout.write(json.dumps(r) + '\n'); sys.stdout.flush()
        busy[0] = False
        root.after(5, pump)
    root.after(5, pump); root.mainloop()


if __name__ == '__main__':
    if sys.argv[1] == 'serve': serve(sys.argv[2])
    elif sys.argv[1] == 'sample': sample(int(sys.argv[2]), sys.argv[3])
