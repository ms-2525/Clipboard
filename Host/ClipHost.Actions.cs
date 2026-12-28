using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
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
        /// <summary>Undo keeps the last 5 non-image clips with full bodies/formats for faithful Restore; images are never buffered (multi-MB blobs).</summary>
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

            // Metadata first: only the last 5 non-image rows are kept for undo, and only those full bodies/formats are
            // read (a multi-select of photos or big tables used to load every blob on the UI thread just to drop it).
            var rows = ReadRowStates(_dbPath, ids);
            var found = ids.Where(rows.ContainsKey).Select(id => (id, row: rows[id])).ToList();
            if (found.Count == 0) throw new ArgumentException("That clip no longer exists.");
            var undo = found.Where(e => e.row.kind != "image").TakeLast(5)
                .Select(e => ReadFullItem(_dbPath, e.id)).Where(item => item != null).ToList();

            var delIds = found.Select(e => e.id).ToList();
            _store.DeleteMany(delIds);
            _deleted.AddRange(undo);
            foreach (long id in delIds)
            {
                // Queued so the reply lands first and the page has already dropped the row when the event arrives.
                long emitId = id;
                OnUi(() => Emit("deleted", new { id = emitId }));
            }
            while (_deleted.Count > 5) _deleted.RemoveAt(0);
            // Only rows still in the undo buffer can be restored; tell the page so it never offers undo for the rest.
            var restorableIds = undo.Select(i => i.Id).Where(id => _deleted.Exists(d => d.Id == id)).ToArray();
            return new { deleted = true, deletedIds = delIds, restorableIds };
        }

        object Restore(JsonElement p)
        {
            long id = Long(p, "id");
            // A deleted row is gone from the DB: only the session snapshot can bring it back.
            int at = _deleted.FindIndex(i => i.Id == id);
            if (at < 0)
                throw new InvalidOperationException("That clip cannot be restored: it was not deleted in this session.");
            var item = _deleted[at];
            _store.Restore(item);
            _deleted.RemoveAt(at);

            var dto = ReadDto(_dbPath, id, _pinnedTabId);
            if (dto == null) throw new InvalidOperationException("The clip was restored but could not be shown. Close and reopen Clip.");
            return dto;
        }

        // ---- pin / move -------------------------------------------------------

        object TogglePin(JsonElement p)
        {
            long id = Long(p, "id");
            var (exists, _, _) = RowState(_dbPath, id);
            if (!exists) throw new ArgumentException("That clip no longer exists.");

            _store.TogglePin(id);
            var (_, tabId, _) = RowState(_dbPath, id);
            return new { pinned = tabId == _pinnedTabId };
        }

        object MoveToTab(JsonElement p)
        {
            long id = Long(p, "id");
            long? tabId = Tab(p);
            var (exists, _, _) = RowState(_dbPath, id);
            if (!exists) throw new ArgumentException("That clip no longer exists.");
            if (tabId.HasValue && !_store.ListTabs().Any(t => t.id == tabId.Value))
                throw new ArgumentException("That tab no longer exists.");

            _store.MoveItemToTab(id, tabId); // null goes back to main history
            return new { moved = true };
        }

        // ---- paste ------------------------------------------------------------

        /// <summary>The reply's tail for every failure after the clip reached the clipboard: the owner can finish by hand.</summary>
        const string OnClipboardNote = " The clip is on the clipboard: press Ctrl+V in that app.";

        const int FocusBudgetMs = 1500;
        const int ModifierReleaseBudgetMs = 1000;

        /// <summary>Every clipboard write and paste runs through this queue, in the order the user asked.</summary>
        readonly ClipboardActionQueue _clipboardActions = new ClipboardActionQueue();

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
                Reply(Ok(id, new { pasted = false, code = "busy", error = "The previous paste is still running." }));
                return;
            }
            StopLandedCheck(); // a new paste owns the focus/clipboard checks now
            _pasteBusy = true;
            // Sampled now, while the shell still owns the foreground: this is the app Enter pastes into.
            IntPtr target = _returnTarget();
            _clipboardActions.Enqueue(() => PasteAsync(id, clipId, plain, target, _dbPath, begun));
        }

        /// <summary>
        /// UI thread only: true from the moment a paste is requested until it has been sent or has failed, including
        /// time waiting behind an earlier copy, so a second Enter is refused instead of queued.
        /// </summary>
        bool _pasteBusy;

        async Task PasteAsync(string id, long clipId, bool plain, IntPtr target, string db, long begun)
        {
            bool onClipboard = false;
            bool hid = false;
            bool replied = false;
            void Fail(string message)
            {
                DiagLog.Write("paste", $"FAILED ({DiagLog.Ms(begun)} ms since Enter): {message}");
                // After our own hide the shell's page toast is invisible: use the non-activating notification so the
                // target app keeps focus and the owner can just press Ctrl+V. Otherwise bring the shell back.
                if (hid && _notify != null) _notify(message);
                else _show();
                Reply(Ok(id, new { pasted = false, error = message, onClipboard }));
            }

            ClipboardPriority.BeginWrite(); // capture yields the clipboard instead of holding it through a slow Excel render
            try
            {
                // The read (and an image's DIB decode) of a 25,000-row table or a photo runs off the UI thread.
                var (item, dib) = await Task.Run(() =>
                {
                    var row = ReadFullItem(db, clipId);
                    return (row, row?.Kind == "image" && !plain ? PasteInjector.BuildDib(row.Image) : null);
                });
                if (item == null) { Fail("That clip no longer exists."); return; }
                // Refused while the shell is still visible: a plain paste of an empty body would paste nothing.
                if (plain && string.IsNullOrEmpty(item.Text)) { Fail(NoPlainTextError); return; }
                DiagLog.Write("paste", $"start id {item.Id} {item.Kind}{(plain ? " (plain)" : "")}, {item.SizeBytes:N0} bytes, " +
                    $"{item.Formats?.Count ?? 0} formats -> target {Describe(target)}; read {DiagLog.Ms(begun)} ms");

                // Refuse BEFORE touching the clipboard: overwriting the user's current copy to then say there is
                // nowhere to paste destroys it for nothing. Post-write checks below still catch target death or
                // elevation changes during a slow clipboard write.
                if (target == IntPtr.Zero || !IsWindow(target)) { Fail("There is no app to paste into."); return; }
                if (BlockedByElevation(target)) { Fail("That app is running as administrator, so Windows blocks pasting into it."); return; }

                uint seq = await WriteClipboardAsync(item, plain, dib, "paste", CaptureRetry.WriteBackoffMs);
                onClipboard = true;
                SuppressCapture?.Invoke(seq);
                DiagLog.Write("paste", $"clipboard written (sequence {seq}) {DiagLog.Ms(begun)} ms since Enter");

                // The clipboard write can wait seconds behind a busy owner: if the user moved to another app
                // meanwhile, never drag the old target back and paste into it. Already being in the intended
                // target app is fine: no focus steal is needed. A zero foreground aborts like before.
                IntPtr front = NativeMethods.GetForegroundWindow();
                if (!PasteTargetWindow.MayTakeFocusForPaste(IsClipWindow(front), front == target))
                {
                    string moved = "Clip did not paste because the app changed while it was getting ready." + OnClipboardNote;
                    DiagLog.Write("paste", $"ABORTED before hide: the foreground is no longer Clip ({DiagLog.Ms(begun)} ms since Enter)");
                    if (_notify != null) _notify(moved);
                    else _show();
                    Reply(Ok(id, new { pasted = false, error = moved, onClipboard }));
                    return;
                }

                if (target == IntPtr.Zero || !IsWindow(target)) { Fail("There is no app to paste into." + OnClipboardNote); return; }
                if (BlockedByElevation(target)) { Fail(ElevatedPasteError); return; }

                _hide();
                hid = true;
                if (!await ModifiersReleasedAsync(ModifierReleaseBudgetMs))
                    DiagLog.Write("paste", "a modifier is still held after " + ModifierReleaseBudgetMs + " ms: its key-up goes with the chord");
                if (!await FocusReadyAsync(target, FocusBudgetMs))
                {
                    Fail(FocusError(target) + OnClipboardNote);
                    return;
                }

                PasteInjector.SendPaste();
                DiagLog.Write("paste", $"Ctrl+V sent: {DiagLog.Ms(begun)} ms since Enter");
                // Reply first: the page learns the truth even if the store lock delays the cosmetic reorder below.
                Reply(Ok(id, new { pasted = true }));
                replied = true;
                TouchAndNotify(item.Id);
                // A reply already went out: a failed diagnostics timer must never turn it into a second failure reply.
                try { CheckPasteLanded(target, seq); }
                catch (Exception checkEx) { DiagLog.Write("paste", $"landed check skipped: {checkEx.GetType().Name}"); }
            }
            catch (Exception ex)
            {
                // The success reply already went out: post-reply work must never turn it into a second failure reply.
                if (replied) { DiagLog.Write("paste", $"post-reply work FAILED {ex.GetType().Name}: {ex.Message}"); return; }
                // SendInput's own refusal carries a precise message; anything else is named by its type in the log.
                DiagLog.Write("paste", $"EXCEPTION {ex.GetType().Name}: {ex.Message}");
                string reason = ex is InvalidOperationException ? ex.Message : PasteInjector.ClipboardWriteError;
                Fail(reason + (onClipboard && !reason.Contains("on the clipboard") ? OnClipboardNote : ""));
            }
            finally
            {
                ClipboardPriority.EndWrite();
                _pasteBusy = false;
            }
        }

        /// <summary>
        /// Writes the clip, waiting out a busy clipboard instead of failing on it (Excel renders for a while with our
        /// own capture snapshot holding it open). One async retry loop is the only retry policy; each writer-STA call
        /// is time-capped by the remaining campaign budget, so a hung clipboard call or owner can never keep
        /// <c>_pasteBusy</c> set forever. Every retry is logged. Throws <see cref="PasteInjector.ClipboardWriteError"/>
        /// when the budget is spent.
        /// </summary>
        static async Task<uint> WriteClipboardAsync(ClipboardItem item, bool plain, byte[] dib, string area, int[] delays, bool captureBack = false, uint expectedSeq = 0)
        {
            ClipboardPriority.BeginWrite();
            try
            {
                long started = Stopwatch.GetTimestamp();
                for (int attempt = 0; ; attempt++)
                {
                    int timeout = ClipboardWritePlan.CallTimeoutMs(DiagLog.Ms(started), ClipboardWritePlan.BudgetMs, ClipboardFormats.WriterCallTimeoutMs);
                    if (timeout <= 0) throw new InvalidOperationException(PasteInjector.ClipboardWriteError);
                    string why;
                    // A ClipboardChangedException is not caught here: retrying would only fight the newer copy.
                    try { return await ClipboardFormats.OnWriterAsync(() => PasteInjector.WriteClipboard(item, plain, dib, captureBack, expectedSeq), timeout); }
                    catch (ClipboardWriteFailedException ex)
                    {
                        // Clip emptied the clipboard itself before failing: accept its own new version on retry,
                        // while still rejecting any copy that landed after that cleanup.
                        if (expectedSeq != 0 && ex.FailedSequence != 0) expectedSeq = ex.FailedSequence;
                        why = "write did not land";
                    }
                    catch (InvalidOperationException ex) when (ex.Message == PasteInjector.ClipboardWriteError) { why = "write did not land"; }
                    catch (TimeoutException) { why = "clipboard writer did not answer"; }
                    int wait = ClipboardWritePlan.RetryWaitMs(DiagLog.Ms(started), ClipboardWritePlan.BudgetMs, attempt, delays);
                    if (wait < 0) throw new InvalidOperationException(PasteInjector.ClipboardWriteError);
                    DiagLog.Write(area, $"clipboard retry {attempt + 1}/{delays.Length} in {wait} ms: {why}");
                    await Task.Delay(wait);
                }
            }
            finally { ClipboardPriority.EndWrite(); }
        }

        /// <summary>
        /// Ctrl+C: read on a pool worker, write on the clipboard STA, reply async. Dispatch returns at once so the
        /// page can hide immediately; a busy clipboard (~1.5 s of <see cref="CaptureRetry"/> backoff) never stalls
        /// input. A failure re-shows the shell so the page's toast is seen.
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
            // Task.Run drops the UI SynchronizationContext, so every await below stays off the UI thread. Queued here
            // on the UI thread so this copy keeps its place ahead of a paste requested right after it.
            _clipboardActions.Enqueue(() => Task.Run(() => CopyAsync(id, clipId, plain, _dbPath, begun)));
        }

        async Task CopyAsync(string id, long clipId, bool plain, string db, long begun)
        {
            string failure = PasteInjector.ClipboardWriteError;
            ClipboardPriority.BeginWrite();
            try
            {
                // Own read-only connection like every other bridge read: the store's writer never leaves the UI thread.
                ClipboardItem item = ReadFullItem(db, clipId);
                if (item == null) failure = "That clip no longer exists.";
                else if (plain && string.IsNullOrEmpty(item.Text)) failure = NoPlainTextError;
                else if (string.IsNullOrEmpty(item.Text) && (item.Image == null || item.Image.Length == 0)
                    && (item.Formats == null || item.Formats.Count == 0)
                    && string.IsNullOrEmpty(item.Html) && string.IsNullOrEmpty(item.Rtf))
                    failure = PasteInjector.ClipboardWriteError; // nothing stored to copy: never blank the clipboard
                else
                {
                    // Decoded here (proven pool-safe by paste); the write itself needs the STA below.
                    byte[] dib = item.Kind == "image" && !plain ? PasteInjector.BuildDib(item.Image) : null;
                    uint seq = await WriteClipboardAsync(item, plain, dib, "copy", CaptureRetry.WriteBackoffMs);
                    SuppressCapture?.Invoke(seq);
                    DiagLog.Write("copy", $"clipboard written (sequence {seq}) {DiagLog.Ms(begun)} ms since Ctrl+C");
                    OnUi(() =>
                    {
                        // Reply before the cosmetic store reorder can wait on a busy store lock.
                        Reply(Ok(id, new { copied = true }));
                        TouchAndNotify(item.Id);
                    });
                    return;
                }
            }
            catch (Exception ex)
            {
                failure = ex is InvalidOperationException ? ex.Message : PasteInjector.ClipboardWriteError;
            }
            finally { ClipboardPriority.EndWrite(); }
            string reason = failure;
            DiagLog.Write("copy", $"FAILED ({DiagLog.Ms(begun)} ms since Ctrl+C): {reason}");
            OnUi(() =>
            {
                _show(); // the page hid already; bring it back so the failure toast is seen
                Reply(Ok(id, new { copied = false, error = reason }));
            });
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

        /// <summary>True when <paramref name="hwnd"/> belongs to this Clip process (its shell or another own window).</summary>
        static bool IsClipWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            return pid == (uint)Environment.ProcessId;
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
                // Someone else came to the front after the shell hid (the user switched apps): never snatch it back.
                // A transient zero foreground is allowed through: normal Windows activation resolves it.
                IntPtr foreground = NativeMethods.GetForegroundWindow();
                if (foreground != IntPtr.Zero && !PasteTargetWindow.MayTakeFocusForPaste(IsClipWindow(foreground), foreground == target))
                {
                    DiagLog.Write("paste", $"target focus abandoned after {polls} poll(s): another app came to the front");
                    return false;
                }
                // Normal activation only: an AttachThreadInput to a stuck target froze the UI thread for the whole budget.
                bool inFront = ForegroundApp.TryActivate(target);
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
            IntPtr fg;
            try { fg = NativeMethods.GetForegroundWindow(); }
            catch { return; }
            uint pid = 0;
            try { NativeMethods.GetWindowThreadProcessId(fg, out pid); }
            catch { } // pid stays 0: treated as a foreign window
            if (fg != IntPtr.Zero && pid == (uint)Environment.ProcessId)
            {
                // RegisterHotKey swallows the keystroke system-wide, so the popup never sees its own
                // Ctrl+Shift+V: hand it to the page, which pastes the selected row as plain text.
                DiagLog.Write("plainhotkey", "Clip's own window is in front: forwarded to the popup");
                Emit("plainPaste", new { });
                return;
            }
            // A plain paste is a one-shot action on whatever is on the clipboard now. Running a second one behind an
            // in-flight copy/paste would let the first paste land and then paste the same text again: refuse repeats.
            if (_clipboardActions.Busy)
            {
                PlainFail("Nothing was pasted: Clip is still finishing another clipboard action. Try again.");
                return;
            }
            IntPtr direct = fg;
            if (direct == IntPtr.Zero || !IsWindow(direct))
            {
                var fallback = _returnTarget?.Invoke() ?? IntPtr.Zero;
                if (fallback != IntPtr.Zero && IsWindow(fallback)) direct = fallback;
                else { PlainFail("Nothing was pasted: no app is in front to paste into."); return; }
            }
            if (BlockedByElevation(direct))
            {
                PlainFail("That app is running as administrator, so Windows blocks Clip from pasting into it.");
                return;
            }
            _clipboardActions.Enqueue(() => PasteLatestPlainNow(direct));
        }

        /// <summary>Global hotkey has no shell to reply into: a non-activating toast is the only feedback that it refused.</summary>
        void PlainFail(string message)
        {
            DiagLog.Write("plainhotkey", "NOT pasted: " + message);
            OnUi(() => _notify?.Invoke(message));
        }

        /// <summary>
        /// Reads the clipboard text on the writer STA (Excel's delayed render and WPF's sleeping retry must never
        /// stall the UI thread), then writes it back plain and sends Ctrl+V: no reply, no shell, never throws.
        /// The hotkey's own Ctrl+Shift is usually still down, so the chord waits for the release instead of faking key-ups.
        /// </summary>
        async Task PasteLatestPlainNow(IntPtr target)
        {
            ClipboardPriority.BeginWrite();
            bool written = false;
            try
            {
                // WM_HOTKEY can arrive while the taskbar or tray overflow holds the foreground: not a paste target,
                // and GetClassName is resolved off the UI thread so a hung shell cannot block it.
                if (await Task.Run(() => ForegroundWatch.IsShellSurface(target)))
                {
                    PlainFail("Nothing was pasted: the taskbar or system tray is in front, not an app.");
                    return;
                }
                string refusal = null;
                uint readSeq = 0;
                string text = await ClipboardFormats.OnWriterAsync(() =>
                {
                    // Read under one owned clipboard lock: while we hold it no other app can replace the clip,
                    // and the version is sampled after any delayed render our own read triggered, so the
                    // text and readSeq belong together without rejecting Excel/Word delayed-render copies.
                    string t = null;
                    for (int attempt = 0; ; attempt++)
                    {
                        if (!ClipboardFormats.TryOpen())
                        {
                            if (attempt >= 19)
                            {
                                refusal = "Nothing was pasted: the clipboard stayed busy. Try again.";
                                return null;
                            }
                            Thread.Sleep(50);
                            continue;
                        }
                        try
                        {
                            // Over the history text limit: refuse before copying hundreds of MB from Excel.
                            t = ClipboardFormats.ReadTextOpen(_cfg.MaxTextBytes, out bool textTooLarge, out bool textUnreadable);
                            if (textTooLarge)
                            {
                                refusal = "Nothing was pasted: this clipboard text is too large to paste as plain text.";
                                return null;
                            }
                            if (textUnreadable)
                            {
                                refusal = "Nothing was pasted: the clipboard text could not be read. Copy it again.";
                                return null;
                            }
                            // A file copied in Explorer has no text: paste its path(s), same join as the stored "files" row.
                            if (string.IsNullOrEmpty(t))
                            {
                                var files = ClipboardFormats.ReadFilesOpen();
                                if (files != null) t = string.Join(Environment.NewLine, files);
                            }
                            readSeq = ClipboardFormats.SequenceNumber();
                        }
                        finally { ClipboardFormats.Close(); }
                        break;
                    }
                    if (string.IsNullOrEmpty(t))
                    {
                        refusal = "Nothing was pasted: the clipboard has no text or files.";
                        return null;
                    }
                    return t;
                });
                if (text == null) { if (refusal != null) PlainFail(refusal); return; }
                // Off the writer thread: the store lock can be held for seconds (Clear, a big insert), and the writer
                // owns Clip's last clipboard write, so it must stay free to answer other apps.
                var recent = await Task.Run(() => _store.GetRecent(1)); // list metadata only
                // A newer copy arrived while we waited for the store: never overwrite it with the text read earlier.
                if (ClipboardFormats.SequenceNumber() != readSeq)
                {
                    PlainFail("Nothing was pasted: the clipboard changed while Clip was getting ready. Try again.");
                    return;
                }
                long newestId = recent.Count > 0 ? recent[0].Id : 0;
                DiagLog.Write("plainhotkey", $"pasting {text.Length:N0} chars -> {Describe(target)}");
                var item = new ClipboardItem { Kind = "text", Text = text };
                // readSeq is checked inside the clipboard lock before EmptyClipboard, so a copy that lands during a
                // long write retry aborts instead of being overwritten by this older text.
                uint seq = await WriteClipboardAsync(item, true, null, "plainhotkey", CaptureRetry.WriteBackoffMs, false, readSeq);
                written = true;
                SuppressCapture?.Invoke(seq);
                if (!await ModifiersReleasedAsync(ModifierReleaseBudgetMs))
                    DiagLog.Write("plainhotkey", "a modifier is still held: its key-up goes with the chord");
                // The user may have switched apps while the clipboard was busy or a modifier was held: never paste
                // this text into a window that did not ask for it.
                if (NativeMethods.GetForegroundWindow() != target)
                {
                    PlainFail("Nothing was pasted: the app you were in is no longer in front.");
                    return;
                }
                // Never send the chord after someone else replaced what we wrote (Ctrl+V would paste their clip,
                // or a newer copy during the modifier wait would be silently re-formatted).
                if (ClipboardFormats.SequenceNumber() != seq)
                {
                    PlainFail("Nothing was pasted: the clipboard changed before Ctrl+V could be sent. Try again.");
                    return;
                }
                PasteInjector.SendPaste();
                DiagLog.Write("plainhotkey", "clipboard written + Ctrl+V sent");
                if (newestId > 0) TouchIfSame(newestId, text);
            }
            catch (ClipboardChangedException)
            {
                DiagLog.Write("plainhotkey", "aborted: a newer copy replaced the clipboard before the write landed");
                PlainFail("Nothing was pasted: a newer copy replaced the clipboard. Press the hotkey again.");
            }
            catch (Exception ex)
            {
                DiagLog.Write("plainhotkey", $"FAILED: {ex.GetType().Name}: {ex.Message}");
                string reason = written
                    ? "Could not finish the plain-text paste. The text is on the clipboard: press Ctrl+V in that app."
                    : ex is InvalidOperationException ? ex.Message : "Could not paste as plain text. Try again.";
                PlainFail(reason);
            }
            finally { ClipboardPriority.EndWrite(); }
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
            "That app is running as administrator, so Windows blocks pasting into it. The clip is on the clipboard: press Ctrl+V in that app.";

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

        DispatcherTimer _landedTimer;
        int _landedCheck;

        /// <summary>Cancels the previous paste's 300 ms / 1 s landing checks (a new paste or shell exit owns them).</summary>
        void StopLandedCheck()
        {
            _landedCheck++;
            _landedTimer?.Stop();
            _landedTimer = null;
        }

        /// <summary>
        /// 300 ms and 1 s after Ctrl+V: is the target still in front and is our clip still on the clipboard?
        /// SendInput only queues keys; if another app (not Clip itself) lost the target's foreground and the clip
        /// is still ours, say so once through the non-activating toast and never auto-retry the chord (a duplicate
        /// paste is worse than a hint).
        /// </summary>
        void CheckPasteLanded(IntPtr target, uint seq)
        {
            StopLandedCheck();
            int generation = _landedCheck;
            int checks = 0;
            bool notified = false;
            uint selfPid = (uint)Environment.ProcessId;
            NativeMethods.GetWindowThreadProcessId(target, out uint targetPid);
            var later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            later.Tick += (s, e) =>
            {
                try
                {
                    if (generation != _landedCheck) { later.Stop(); return; }
                    checks++;
                    IntPtr fg = NativeMethods.GetForegroundWindow();
                    uint now = NativeMethods.GetClipboardSequenceNumber();
                    uint fgPid = 0;
                    if (fg != IntPtr.Zero) NativeMethods.GetWindowThreadProcessId(fg, out fgPid);
                    // A child/popup of the target app (same PID) still counts as the target being in front.
                    bool front = fg == target || (fgPid != 0 && fgPid == targetPid);
                    bool clipFront = fgPid == selfPid;
                    bool ours = now == seq;
                    DiagLog.Write("paste", $"check +{(checks == 1 ? 300 : 1000)} ms: target in front {(front ? "yes" : "NO (" + Describe(fg) + ")")}, " +
                        $"clipboard still ours {(ours ? "yes" : "NO (changed)")}");
                    if (!front && !clipFront && ours && !notified)
                    {
                        notified = true;
                        _notify?.Invoke("Paste may not have reached that app. The clip is on the clipboard: press Ctrl+V in that app.");
                    }
                    if (checks == 1) later.Interval = TimeSpan.FromMilliseconds(700);
                    else { later.Stop(); if (ReferenceEquals(_landedTimer, later)) _landedTimer = null; }
                }
                catch (Exception ex)
                {
                    later.Stop();
                    DiagLog.Write("paste", $"landed check failed: {ex.GetType().Name}");
                }
            };
            _landedTimer = later;
            later.Start();
        }

        /// <summary>App name of a window, for the log only — window titles can hold document names, so they stay out of diag.log.</summary>
        static string Describe(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "(none)";
            var sb = new StringBuilder(256);
            NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            var (app, _) = ForegroundApp.Attribute(sb.ToString(), pid, Environment.ProcessId);
            return app;
        }

        static string FocusError(IntPtr target)
        {
            var sb = new StringBuilder(256);
            NativeMethods.GetWindowText(target, sb, sb.Capacity);
            return sb.Length == 0
                ? "The app you were using did not come back to the front, so nothing was pasted."
                : "\u201c" + sb + "\u201d did not come back to the front, so nothing was pasted.";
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
                cmd.CommandText = "SELECT " + ClipboardStore.ItemListColumns + " FROM items WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                if (r.Read()) row = ClipboardStore.ReadListItem(r);
            }
            if (row == null) return null;

            var meta = ReadMeta(conn, new List<long> { id });
            meta.TryGetValue(id, out var info);
            return ToDto(row, info, ClipTags.Classify(row, info?.Formats), pinnedTabId);
        }

        /// <summary>
        /// Existence + kind + current tab for many ids on ONE read-only connection, in chunks under SQLite's
        /// parameter limit (multi-select delete validation used to open one connection per id).
        /// </summary>
        static Dictionary<long, (bool exists, string kind, long? tabId)> ReadRowStates(string dbPath, List<long> ids)
        {
            const int Batch = 500;
            var map = new Dictionary<long, (bool exists, string kind, long? tabId)>();
            using var conn = OpenRead(dbPath);
            for (int start = 0; start < ids.Count; start += Batch)
            {
                using var cmd = conn.CreateCommand();
                var names = new List<string>();
                for (int i = start; i < ids.Count && i < start + Batch; i++)
                {
                    string name = "$p" + i;
                    names.Add(name);
                    cmd.Parameters.AddWithValue(name, ids[i]);
                }
                cmd.CommandText = $"SELECT id, kind, tab_id FROM items WHERE id IN ({string.Join(",", names)})";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    map[r.GetInt64(0)] = (true, r.GetString(1), r.IsDBNull(2) ? (long?)null : r.GetInt64(2));
            }
            return map;
        }

        /// <summary>Existence + current tab, without loading blobs (pin/move validation).</summary>
        static (bool exists, long? tabId, string kind) RowState(string dbPath, long id)
        {
            using var conn = OpenRead(dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT tab_id, kind FROM items WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return (false, null, null);
            return (true, r.IsDBNull(0) ? (long?)null : r.GetInt64(0), r.GetString(1));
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
