using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using Clip.Core;
using Clip.Interop;

namespace Clip.Host
{
    /// <summary>
    /// The page's clipboard actions: paste-back, delete/restore, pin and tab moves. Paste reuses the old app's
    /// exact ladder (<see cref="ClipboardFormats.Restore"/>, image restore, rich fallback, plain text only), and
    /// every command that touches the store runs on the UI thread, where ClipboardStore's connection lives.
    /// </summary>
    internal sealed partial class ClipHost
    {
        /// <summary>Text-only undo: last 5 deletes; images are never buffered (multi-MB blobs).</summary>
        readonly List<ClipboardItem> _deleted = new List<ClipboardItem>();

        /// <summary>
        /// Set by the v2 app: any clipboard write Clip performs (copy, paste) is its own, not a new capture.
        /// Without it a write re-enters history and fires a toast for a clip the user already had.
        /// </summary>
        internal static Action<uint> SuppressCapture;

        // ---- delete / restore -------------------------------------------------

        object Delete(JsonElement p)
        {
            var ids = new List<long>();
            if (TryParam(p, "ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var v in arr.EnumerateArray())
                {
                    if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) && n > 0 && !ids.Contains(n))
                        ids.Add(n);
                    else if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out long s) && s > 0 && !ids.Contains(s))
                        ids.Add(s);
                }
            }
            else
            {
                ids.Add(Long(p, "id"));
            }
            if (ids.Count == 0) throw new ArgumentException("id required");

            var found = new List<(long id, ClipboardItem item)>();
            foreach (long id in ids)
            {
                var item = ReadFullItem(_dbPath, id);
                if (item != null) found.Add((id, item));
            }
            if (found.Count == 0) throw new ArgumentException("no clip with id " + ids[0]);

            var delIds = found.Select(e => e.id).ToList();
            _store.DeleteMany(delIds);
            foreach (var (id, item) in found)
            {
                if (item.Kind != "image") _deleted.Add(item);
                // Queued so the reply lands first and the page has already dropped the row when the event arrives.
                long emitId = id;
                OnUi(() => Emit("deleted", new { id = emitId }));
            }
            while (_deleted.Count > 5) _deleted.RemoveAt(0);
            return new { deleted = true, deletedIds = delIds };
        }

        object Restore(JsonElement p)
        {
            long id = Long(p, "id");
            // A deleted row is gone from the DB: only the session snapshot can bring it back.
            int at = _deleted.FindIndex(i => i.Id == id);
            if (at < 0)
                throw new InvalidOperationException("no deleted clip with id " + id + " in this session");
            var item = _deleted[at];
            _deleted.RemoveAt(at);

            _store.Restore(item);
            var dto = ReadDto(_dbPath, id, _pinnedTabId);
            if (dto == null) throw new InvalidOperationException("the restored clip could not be read back");
            return dto;
        }

        // ---- pin / move -------------------------------------------------------

        object TogglePin(JsonElement p)
        {
            long id = Long(p, "id");
            var (exists, _) = RowState(_dbPath, id);
            if (!exists) throw new ArgumentException("no clip with id " + id);

            _store.TogglePin(id);
            var (_, tabId) = RowState(_dbPath, id);
            return new { pinned = tabId == _pinnedTabId };
        }

        object MoveToTab(JsonElement p)
        {
            long id = Long(p, "id");
            long? tabId = Tab(p);
            var (exists, _) = RowState(_dbPath, id);
            if (!exists) throw new ArgumentException("no clip with id " + id);
            if (tabId.HasValue && !_store.ListTabs().Any(t => t.id == tabId.Value))
                throw new ArgumentException("no tab with id " + tabId);

            _store.MoveItemToTab(id, tabId); // null goes back to main history
            return new { moved = true };
        }

        // ---- paste ------------------------------------------------------------

        /// <summary>The reply's tail for every failure after the clip reached the clipboard: the owner can finish by hand.</summary>
        const string OnClipboardNote = " The clip is on the clipboard: press Ctrl+V in that app.";

        const int FocusBudgetMs = 1500;
        const int ModifierReleaseBudgetMs = 1000;

        /// <summary>
        /// Paste, in the only order that survives a slow machine: (1) read the clip off the UI thread, (2) put it on
        /// the clipboard while Clip still owns focus, fully committed, (3) hide the shell, (4) wait until the old app is
        /// in front with a focus window and no modifier is held, (5) send Ctrl+V. After step 3 there is no clipboard
        /// work left, so nothing between the hide and the chord can fail on a locked clipboard. A failure at any step
        /// leaves the clip on the clipboard when step 2 had passed, brings the shell back and replies with the reason,
        /// which the page shows as a toast (the shell is visible again, so the owner sees it).
        /// </summary>
        void BeginPaste(string id, JsonElement p)
        {
            long begun = Stopwatch.GetTimestamp();
            long clipId;
            bool plain;
            try
            {
                clipId = Long(p, "id");
                plain = Bool(p, "plain");
            }
            catch (Exception ex)
            {
                DiagLog.Write("paste", "REFUSED before focus change: " + ex.Message);
                Reply(Ok(id, new { pasted = false, error = ex.Message }));
                return;
            }
            // A second Enter while the first paste is still being prepared would hide, focus and send twice.
            if (_pasteBusy)
            {
                DiagLog.Write("paste", "REFUSED: the previous paste is still running");
                Reply(Ok(id, new { pasted = false, error = "The previous paste is still running." }));
                return;
            }
            _pasteBusy = true;
            // Sampled now, while the shell still owns the foreground: this is the app Enter pastes into.
            _ = PasteAsync(id, clipId, plain, _returnTarget(), _dbPath, begun);
        }

        /// <summary>UI thread only: true from the Enter until the paste has been sent or has failed.</summary>
        bool _pasteBusy;

        async Task PasteAsync(string id, long clipId, bool plain, IntPtr target, string db, long begun)
        {
            bool hidden = false;
            bool onClipboard = false;
            void Fail(string message)
            {
                DiagLog.Write("paste", $"FAILED ({DiagLog.Ms(begun)} ms since Enter): {message}");
                if (hidden) _show(); // a toast on a hidden page is invisible
                Reply(Ok(id, new { pasted = false, error = message }));
            }

            try
            {
                // The read (and an image's DIB decode) of a 25,000-row table or a photo runs off the UI thread.
                var (item, dib) = await Task.Run(() =>
                {
                    var row = ReadFullItem(db, clipId);
                    return (row, row?.Kind == "image" && !plain ? PasteInjector.BuildDib(row.Image) : null);
                });
                if (item == null) { Fail("no clip with id " + clipId); return; }
                // Refused while the shell is still visible: a plain paste of an empty body would paste nothing.
                if (plain && string.IsNullOrEmpty(item.Text)) { Fail(NoPlainTextError); return; }
                DiagLog.Write("paste", $"start id {item.Id} {item.Kind}{(plain ? " (plain)" : "")}, {item.SizeBytes:N0} bytes, " +
                    $"{item.Formats?.Count ?? 0} formats -> target {Describe(target)}; read {DiagLog.Ms(begun)} ms");

                uint seq = await WriteClipboardAsync(item, plain, dib, "paste");
                onClipboard = true;
                SuppressCapture?.Invoke(seq);
                DiagLog.Write("paste", $"clipboard written (sequence {seq}) {DiagLog.Ms(begun)} ms since Enter");

                if (target == IntPtr.Zero || !IsWindow(target)) { Fail("No target app to paste into." + OnClipboardNote); return; }
                if (BlockedByElevation(target)) { Fail(ElevatedPasteError); return; }

                _hide();
                hidden = true;
                if (!await ModifiersReleasedAsync(ModifierReleaseBudgetMs))
                    DiagLog.Write("paste", "a modifier is still held after " + ModifierReleaseBudgetMs + " ms: its key-up goes with the chord");
                if (!await FocusReadyAsync(target, FocusBudgetMs))
                {
                    Fail(FocusError(target) + OnClipboardNote + " Foreground is " + Describe(NativeMethods.GetForegroundWindow()) + ".");
                    return;
                }

                PasteInjector.SendPaste();
                DiagLog.Write("paste", $"Ctrl+V sent: {DiagLog.Ms(begun)} ms since Enter");
                TouchAndNotify(item.Id);
                Reply(Ok(id, new { pasted = true }));
                CheckPasteLanded(target, seq);
            }
            catch (Exception ex)
            {
                // SendInput's own refusal carries a precise message; anything else is named by its type in the log.
                DiagLog.Write("paste", $"EXCEPTION {ex.GetType().Name}: {ex.Message}");
                Fail(ex is InvalidOperationException ? ex.Message + (onClipboard ? OnClipboardNote : "") : PasteInjector.ClipboardWriteError);
            }
            finally { _pasteBusy = false; }
        }

        /// <summary>
        /// Writes the clip, waiting out a busy clipboard instead of failing on it (Excel renders for a while with our
        /// own capture snapshot holding it open). Probes first so WPF's own 1 s sleeping retry is never entered; waits
        /// <see cref="ClipboardFormats.RetryDelaysMs"/> (500 ms in all) without blocking the UI thread; logs every retry.
        /// Throws <see cref="PasteInjector.ClipboardWriteError"/> when the window is spent.
        /// </summary>
        static async Task<uint> WriteClipboardAsync(ClipboardItem item, bool plain, byte[] dib, string area)
        {
            var delays = ClipboardFormats.RetryDelaysMs;
            for (int attempt = 0; ; attempt++)
            {
                string why;
                if (!ClipboardFormats.IsFree()) why = "clipboard is held by another app";
                else
                {
                    try { return PasteInjector.WriteClipboard(item, plain, dib); }
                    catch (InvalidOperationException ex) when (ex.Message == PasteInjector.ClipboardWriteError) { why = "write did not land"; }
                }
                if (attempt >= delays.Length) throw new InvalidOperationException(PasteInjector.ClipboardWriteError);
                DiagLog.Write(area, $"clipboard retry {attempt + 1}/{delays.Length} in {delays[attempt]} ms: {why}");
                await Task.Delay(delays[attempt]);
            }
        }

        /// <summary>
        /// Ctrl+C: read on a pool worker, write on the clipboard STA, reply async. Dispatch returns at once so the
        /// page can hide immediately; a busy clipboard (~1.5 s of <see cref="CaptureRetry"/> backoff) never stalls
        /// input. A failure re-shows the shell so the page's toast is seen. Separate from paste's helper on purpose:
        /// paste's write stays on its proven path.
        /// </summary>
        void BeginCopy(string id, JsonElement p)
        {
            long clipId;
            bool plain;
            try
            {
                clipId = Long(p, "id");
                plain = Bool(p, "plain");
            }
            catch (Exception ex)
            {
                Reply(Error(id, ex));
                return;
            }
            long begun = Stopwatch.GetTimestamp();
            DiagLog.Write("copy", $"start id {clipId}{(plain ? " (plain)" : "")}");
            // Task.Run drops the UI SynchronizationContext, so every await below stays off the UI thread.
            _ = Task.Run(() => CopyAsync(id, clipId, plain, _dbPath, begun));
        }

        async Task CopyAsync(string id, long clipId, bool plain, string db, long begun)
        {
            string failure = PasteInjector.ClipboardWriteError;
            try
            {
                // Own read-only connection like every other bridge read: the store's writer never leaves the UI thread.
                ClipboardItem item = ReadFullItem(db, clipId);
                if (item == null) failure = "no clip with id " + clipId;
                else if (plain && string.IsNullOrEmpty(item.Text)) failure = NoPlainTextError;
                else if (string.IsNullOrEmpty(item.Text) && (item.Image == null || item.Image.Length == 0)
                    && (item.Formats == null || item.Formats.Count == 0)
                    && string.IsNullOrEmpty(item.Html) && string.IsNullOrEmpty(item.Rtf))
                    failure = PasteInjector.ClipboardWriteError; // nothing stored to copy: never blank the clipboard
                else
                {
                    // Decoded here (proven pool-safe by paste); the write itself needs the STA below.
                    byte[] dib = item.Kind == "image" && !plain ? PasteInjector.BuildDib(item.Image) : null;
                    uint seq = await WriteCopyAsync(item, plain, dib);
                    SuppressCapture?.Invoke(seq);
                    DiagLog.Write("copy", $"clipboard written (sequence {seq}) {DiagLog.Ms(begun)} ms since Ctrl+C");
                    TouchAndNotify(item.Id);
                    OnUi(() => Reply(Ok(id, new { copied = true })));
                    return;
                }
            }
            catch (Exception ex)
            {
                failure = ex is InvalidOperationException ? ex.Message : PasteInjector.ClipboardWriteError;
            }
            string reason = failure;
            DiagLog.Write("copy", $"FAILED ({DiagLog.Ms(begun)} ms since Ctrl+C): {reason}");
            OnUi(() =>
            {
                _show(); // the page hid already; bring it back so the failure toast is seen
                Reply(Ok(id, new { copied = false, error = reason }));
            });
        }

        /// <summary>
        /// Same policy as paste's <see cref="WriteClipboardAsync"/> — probe first so WPF's own sleeping retry is never
        /// entered — but the probe and the write both run on the writer STA while the waits stay on the pool worker.
        /// The raw restore's own short retry covers a hold that starts mid-write; the budget is still ~1.5 s, then a
        /// visible failure instead of a silent one.
        /// </summary>
        static async Task<uint> WriteCopyAsync(ClipboardItem item, bool plain, byte[] dib)
        {
            var delays = CaptureRetry.LockBackoffMs;
            for (int attempt = 0; ; attempt++)
            {
                string why;
                if (!await ClipboardFormats.OnWriterAsync(() => ClipboardFormats.IsFree())) why = "clipboard is held by another app";
                else
                {
                    try { return await ClipboardFormats.OnWriterAsync(() => PasteInjector.WriteClipboard(item, plain, dib)); }
                    catch (InvalidOperationException) { why = "write did not land"; }
                }
                if (attempt >= delays.Length) throw new InvalidOperationException(PasteInjector.ClipboardWriteError);
                DiagLog.Write("copy", $"clipboard retry {attempt + 1}/{delays.Length} in {delays[attempt]} ms: {why}");
                await Task.Delay(delays[attempt]);
            }
        }

        /// <summary>Alt (or Ctrl/Shift) from the hotkey can still be physically down: wait for the release, never fake it.</summary>
        static async Task<bool> ModifiersReleasedAsync(int budgetMs)
        {
            long start = Stopwatch.GetTimestamp();
            while (PasteInjector.ModifiersHeld())
            {
                if (DiagLog.Ms(start) >= budgetMs) return false;
                await Task.Delay(10);
            }
            return true;
        }

        /// <summary>
        /// True once the target is in front and its thread has a focus window (a deterministic check, not a settle
        /// guess). An app that is in front but reports no focus window (a frame host whose control lives on another
        /// thread) gets the chord after a short grace instead of the full budget.
        /// </summary>
        static async Task<bool> FocusReadyAsync(IntPtr target, int budgetMs)
        {
            const int NoFocusWindowGraceMs = 150;
            long start = Stopwatch.GetTimestamp();
            long frontSince = 0;
            for (int polls = 1; ; polls++)
            {
                bool inFront = ForegroundApp.Force(target);
                if (!inFront) frontSince = 0;
                else if (frontSince == 0) frontSince = Stopwatch.GetTimestamp();
                bool focused = inFront && ForegroundApp.HasFocusWindow(target);
                if (focused || (inFront && DiagLog.Ms(frontSince) >= NoFocusWindowGraceMs))
                {
                    DiagLog.Write("paste", $"target ready after {polls} poll(s), {DiagLog.Ms(start)} ms{(focused ? "" : " (in front, no focus window reported)")}");
                    return true;
                }
                if (DiagLog.Ms(start) >= budgetMs)
                {
                    DiagLog.Write("paste", $"target never took focus after {polls} polls, {DiagLog.Ms(start)} ms");
                    return false;
                }
                await Task.Delay(10);
            }
        }

        /// <summary>
        /// Global Ctrl+Shift+V: paste what is on the clipboard NOW as plain text into the app that already
        /// has focus, without ever showing the shell. Copied files paste their paths; images and empty bodies do nothing.
        /// Not the newest history row: a copy that was not saved (too large, within the capture debounce)
        /// would paste an older clip and overwrite the user's live copy.
        /// </summary>
        public void PasteLatestPlain()
        {
            using var step = DiagLog.Step("plainhotkey", "global plain-text paste", 0);
            DiagLog.Write("plainhotkey", $"{_cfg.HotkeyPlain} pressed");
            string text;
            long newestId = 0;
            try
            {
                // Over the history text limit: refuse before GetText copies hundreds of MB from Excel.
                if (LargeClipPolicy.IsTooLargePeek(ClipboardFormats.PeekUnicodeTextBytes(), _cfg.MaxTextBytes))
                {
                    DiagLog.Write("plainhotkey", "NOT pasted: clipboard text over the size limit");
                    return;
                }
                text = System.Windows.Clipboard.GetText();
                // A file copied in Explorer has no text: paste its path(s), same join as the stored "files" row.
                if (string.IsNullOrEmpty(text) && System.Windows.Clipboard.ContainsFileDropList())
                    text = string.Join(Environment.NewLine, System.Windows.Clipboard.GetFileDropList().Cast<string>());
                if (string.IsNullOrEmpty(text)) { DiagLog.Write("plainhotkey", "NOT pasted: clipboard holds no text or files"); return; }
                var recent = _store.GetRecent(1); // list metadata only; the full-body comparison runs off-thread below
                if (recent.Count > 0) newestId = recent[0].Id;
            }
            catch (Exception ex)
            {
                // clipboard locked or store busy: a hotkey must never throw
                DiagLog.Write("plainhotkey", $"NOT pasted: {ex.GetType().Name}: {ex.Message}");
                return;
            }

            IntPtr fg;
            try { fg = NativeMethods.GetForegroundWindow(); }
            catch { return; }
            uint pid = 0;
            try { NativeMethods.GetWindowThreadProcessId(fg, out pid); }
            catch { }
            bool self = fg != IntPtr.Zero && pid == (uint)Environment.ProcessId;

            if (self)
            {
                // The popup already owns the keys: its own Ctrl+Shift+V pastes the selected
                // row as plain text. A global latest-paste here would double-paste over it.
                DiagLog.Write("plainhotkey", "ignored: Clip's own window is in front (the popup handles it)");
                return;
            }

            IntPtr direct = fg;
            if (direct == IntPtr.Zero || !IsWindow(direct))
            {
                var fallback = _returnTarget?.Invoke() ?? IntPtr.Zero;
                if (fallback != IntPtr.Zero && IsWindow(fallback)) direct = fallback;
                else { DiagLog.Write("plainhotkey", "NOT pasted: no target window"); return; }
            }
            if (BlockedByElevation(direct)) { DiagLog.Write("plainhotkey", "NOT pasted: target runs as administrator"); return; }
            DiagLog.Write("plainhotkey", $"pasting {text.Length:N0} chars -> {Describe(direct)}");
            _ = PasteLatestPlainNow(text, newestId);
        }

        /// <summary>
        /// Direct plain-text write + Ctrl+V for the global hotkey: no reply, no shell, never throws. The hotkey's own
        /// Ctrl+Shift is usually still down, so the chord waits for the release instead of faking key-ups.
        /// </summary>
        async Task PasteLatestPlainNow(string text, long newestId)
        {
            try
            {
                var item = new ClipboardItem { Kind = "text", Text = text };
                uint seq = await WriteClipboardAsync(item, true, null, "plainhotkey");
                SuppressCapture?.Invoke(seq);
                if (!await ModifiersReleasedAsync(ModifierReleaseBudgetMs))
                    DiagLog.Write("plainhotkey", "a modifier is still held: its key-up goes with the chord");
                PasteInjector.SendPaste();
                DiagLog.Write("plainhotkey", "clipboard written + Ctrl+V sent");
                if (newestId > 0) TouchIfSame(newestId, text);
            }
            catch (Exception ex)
            {
                // intentional: a global hotkey never opens the shell to report; the log is the record
                DiagLog.Write("plainhotkey", $"FAILED: {ex.GetType().Name}: {ex.Message}");
            }
        }

        /// <summary>The newest row is this same copy: move it to the top. The full-body compare runs on a worker.</summary>
        void TouchIfSame(long id, string text)
        {
            string db = _dbPath;
            _ = Task.Run(() =>
            {
                try
                {
                    var row = ReadFullItem(db, id);
                    if (row != null && row.Text == text) OnUi(() => TouchAndNotify(id));
                }
                catch (Exception ex)
                {
                    DiagLog.Write("plainhotkey", $"touch skipped: {ex.GetType().Name}: {ex.Message}"); // reorder is cosmetic
                }
            });
        }

        /// <summary>
        /// Reusing a clip makes it the newest; the page moves the emitted row to the top. The Touch write is
        /// one indexed UPDATE on the UI thread; the DTO read runs on the reader thread so a paste never hitches input.
        /// </summary>
        void TouchAndNotify(long id)
        {
            try { _store.Touch(id); }
            catch (Exception) { return; } // reorder is cosmetic; the clipboard write already succeeded
            string db = _dbPath;
            long pinned = _pinnedTabId;
            _reads.Post(() =>
            {
                var dto = ReadDto(db, id, pinned);
                if (dto != null) OnUi(() => Emit("captured", dto));
            });
        }

        // ---- elevation guard --------------------------------------------------

        // Plain paste and plain copy of a clip with no text body (an image before OCR).
        const string NoPlainTextError = "This clip has no plain text. Paste it normally instead.";

        const string ElevatedPasteError =
            "That app is running as administrator \u2014 Windows blocks paste into it. The clip is on the clipboard: press Ctrl+V in that app yourself.";

        const uint ProcessQueryLimitedInformation = 0x1000;
        const uint TokenQuery = 0x0008;
        const int TokenElevation = 20;

        static readonly bool SelfElevated = IsElevated((uint)Environment.ProcessId);

        /// <summary>
        /// UIPI silently drops the injected Ctrl+V when the target runs at a higher integrity level than Clip:
        /// SendInput succeeds, so paste used to claim success and nothing landed. Compare token elevation first.
        /// </summary>
        static bool BlockedByElevation(IntPtr target)
        {
            if (SelfElevated) return false;
            NativeMethods.GetWindowThreadProcessId(target, out uint pid);
            return pid != 0 && IsElevated(pid);
        }

        /// <summary>
        /// Token elevation for a process. A process we cannot even open or query is treated as elevated:
        /// the same access rules that hide it from us also block an injected chord into its windows.
        /// </summary>
        static bool IsElevated(uint pid)
        {
            IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (process == IntPtr.Zero) return true;
            try
            {
                if (!OpenProcessToken(process, TokenQuery, out IntPtr token)) return true;
                try
                {
                    if (!GetTokenInformation(token, TokenElevation, out int elevated, sizeof(int), out _)) return true;
                    return elevated != 0;
                }
                finally { CloseHandle(token); }
            }
            finally { CloseHandle(process); }
        }

        // ---- captured event (plumbing for a future --v2 capture service) ------

        /// <summary>
        /// The page's live "captured" feed. The DTO read runs on the reader thread (its own connection), so a
        /// burst of copies never queues SQLite work on the UI thread behind input; only the finished event posts back.
        /// </summary>
        public void EmitCaptured(ClipboardItem item)
        {
            if (item == null) return;
            long id = item.Id;
            string db = _dbPath;
            long pinned = _pinnedTabId;
            _reads.Post(() =>
            {
                var dto = ReadDto(db, id, pinned);
                if (dto != null) OnUi(() => Emit("captured", dto));
            });
        }

        void Emit(string name, object data) =>
            Reply("{\"event\":" + JsonSerializer.Serialize(name, Json) + ",\"data\":" + JsonSerializer.Serialize(data, Json) + "}");

        // ---- focus guard ------------------------------------------------------

        /// <summary>
        /// 300 ms after Ctrl+V: is the target still in front and is our clip still on the clipboard? Either "no" means
        /// the keys may have gone elsewhere or a later copy replaced the clip before the app read it.
        /// </summary>
        static void CheckPasteLanded(IntPtr target, uint seq)
        {
            var later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            later.Tick += (s, e) =>
            {
                later.Stop();
                IntPtr fg = NativeMethods.GetForegroundWindow();
                uint now = NativeMethods.GetClipboardSequenceNumber();
                DiagLog.Write("paste", $"check +300 ms: target in front {(fg == target ? "yes" : "NO (" + Describe(fg) + ")")}, " +
                    $"clipboard still ours {(now == seq ? "yes" : "NO (changed)")}");
            };
            later.Start();
        }

        /// <summary>"process: title" of a window, for the log only.</summary>
        static string Describe(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "(none)";
            var sb = new StringBuilder(256);
            NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            var (app, title) = ForegroundApp.Attribute(sb.ToString(), pid, Environment.ProcessId);
            return $"{app}: {title}";
        }

        static string FocusError(IntPtr target)
        {
            var sb = new StringBuilder(256);
            NativeMethods.GetWindowText(target, sb, sb.Capacity);
            return sb.Length == 0
                ? "The previous app did not take focus back, so nothing was pasted."
                : "Focus did not return to \"" + sb + "\", so nothing was pasted.";
        }

        // ---- one-row reads (UI thread; same shape as the list query) ----------

        /// <summary>The whole row plus format blobs, for the delete undo snapshot and the paste payload.</summary>
        internal static ClipboardItem ReadFullItem(string dbPath, long id)
        {
            using var conn = OpenRead(dbPath);
            ClipboardItem item = null;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
SELECT i.id, i.kind, b.text, b.html, b.rtf, b.image, i.thumb, i.uris, i.app_name, i.window_title, i.captured_at, i.size_bytes, i.tab_id
FROM items i LEFT JOIN item_bodies b ON b.item_id = i.id WHERE i.id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    item = new ClipboardItem
                    {
                        Id = r.GetInt64(0),
                        Kind = r.IsDBNull(1) ? null : r.GetString(1),
                        Text = r.IsDBNull(2) ? null : r.GetString(2), // full body, never the preview
                        Html = r.IsDBNull(3) ? null : r.GetString(3),
                        Rtf = r.IsDBNull(4) ? null : r.GetString(4),
                        Image = r.IsDBNull(5) ? null : (byte[])r.GetValue(5),
                        Thumb = r.IsDBNull(6) ? null : (byte[])r.GetValue(6),
                        Uris = r.IsDBNull(7) ? null : r.GetString(7),
                        AppName = r.IsDBNull(8) ? null : r.GetString(8),
                        WindowTitle = r.IsDBNull(9) ? null : r.GetString(9),
                        CapturedAt = r.IsDBNull(10) ? null : r.GetString(10),
                        SizeBytes = r.IsDBNull(11) ? 0 : r.GetInt64(11),
                        TabId = r.IsDBNull(12) ? (long?)null : r.GetInt64(12)
                    };
                }
            }
            if (item == null) return null;

            var formats = new List<(string fmt, byte[] bytes)>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT fmt, data FROM item_formats WHERE item_id = $id ORDER BY id";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                while (r.Read()) formats.Add((r.GetString(0), (byte[])r.GetValue(1)));
            }
            item.Formats = formats;
            return item;
        }

        /// <summary>One row as the list DTO, read after a mutation so the page can splice it in.</summary>
        internal static ItemDto ReadDto(string dbPath, long id, long pinnedTabId)
        {
            using var conn = OpenRead(dbPath);
            ClipboardItem row = null;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
SELECT id, kind, preview, text_len, uris, app_name, window_title, captured_at, tab_id, size_bytes
FROM items WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    row = new ClipboardItem
                    {
                        Id = r.GetInt64(0),
                        Kind = r.IsDBNull(1) ? null : r.GetString(1),
                        Text = r.IsDBNull(2) ? null : r.GetString(2),
                        TextLength = r.IsDBNull(3) ? 0 : r.GetInt64(3),
                        Uris = r.IsDBNull(4) ? null : r.GetString(4),
                        AppName = r.IsDBNull(5) ? null : r.GetString(5),
                        WindowTitle = r.IsDBNull(6) ? null : r.GetString(6),
                        CapturedAt = r.IsDBNull(7) ? null : r.GetString(7),
                        TabId = r.IsDBNull(8) ? (long?)null : r.GetInt64(8),
                        SizeBytes = r.IsDBNull(9) ? 0 : r.GetInt64(9)
                    };
                }
            }
            if (row == null) return null;

            var meta = ReadMeta(conn, new List<long> { id });
            meta.TryGetValue(id, out var info);
            return ToDto(row, info, ClipTags.Classify(row, info?.Formats), pinnedTabId);
        }

        /// <summary>Existence + current tab, without loading blobs (pin/move validation).</summary>
        static (bool exists, long? tabId) RowState(string dbPath, long id)
        {
            using var conn = OpenRead(dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT tab_id FROM items WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return (false, null);
            return (true, r.IsDBNull(0) ? (long?)null : r.GetInt64(0));
        }

        // ---- Win32 ------------------------------------------------------------

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsWindow(IntPtr hWnd);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool CloseHandle(IntPtr handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetTokenInformation(IntPtr token, int informationClass, out int info, int length, out int returned);
    }
}
