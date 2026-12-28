using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Clip.Core;
using Clip.Interop;
using Microsoft.Win32;

namespace Clip.Host
{
    /// <summary>
    /// The "Export" path. Conversion, the offered name and every refusal live in <see cref="ClipExport"/>;
    /// this file owns only the OS dialog and the one write to the path the user confirmed.
    /// </summary>
    internal sealed partial class ClipHost
    {
        /// <summary>
        /// Bridge method "export". Loading, preparation and the file write run on a worker; only AskPath and the
        /// reply stay on the UI thread (the dispatcher's nested message loop keeps the page alive while the dialog
        /// is open).
        /// </summary>
        void BeginExport(string id, JsonElement p)
        {
            long clipId;
            string requested;
            bool launch;
            try
            {
                clipId = Long(p, "id");
                requested = String(p, "format") ?? "auto";
                launch = Bool(p, "launch");
            }
            catch (Exception ex)
            {
                Reply(Error(id, ex));
                return;
            }
            _ = ExportAsync(id, clipId, requested, launch);
        }

        async Task ExportAsync(string id, long clipId, string requested, bool launch)
        {
            try
            {
                if (launch)
                {
                    // The editor's "Open in app": the same bytes Export would write, but to a temp file the OS opens.
                    var launched = await Task.Run(() => ExportLaunch(_store, _dbPath, clipId));
                    Reply(Ok(id, launched));
                    return;
                }

                // Loading the clip and preparing its bytes run off the UI thread; a contradictory format is
                // still refused before any dialog opens.
                var (item, formats, planned, suggested) = await Task.Run(() =>
                {
                    var (loaded, names) = LoadExportItem(_store, _dbPath, clipId);
                    var prepared = ClipExport.Prepare(loaded, names, requested);
                    if (!prepared.Ok) throw new InvalidOperationException(prepared.Error);
                    return (loaded, names, prepared, ClipExport.SuggestedName(loaded.Text, prepared.Extension, CapturedAt(loaded.CapturedAt)));
                });

                object outcome = null;
                _modals.Enter();
                try
                {
                    string chosen = AskPath(planned, suggested);
                    if (chosen == null)
                    {
                        outcome = new { saved = false, cancelled = true };
                    }
                    else
                    {
                        outcome = await Task.Run(() =>
                        {
                            // The user can type another extension in the box; it still has to match the clip's kind.
                            var final = ClipExport.Prepare(item, formats, Path.GetExtension(chosen));
                            if (!final.Ok) throw new InvalidOperationException(final.Error);

                            try
                            {
                                ClipExport.Write(chosen, final.Bytes);
                            }
                            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                            {
                                // PathTooLongException is an IOException; the page toasts this sentence.
                                throw new InvalidOperationException("Could not export the clip: " + ex.Message);
                            }
                            return (object)new { saved = true, path = chosen };
                        });
                    }
                }
                finally
                {
                    // Save, cancel or a failed write: the dialog took activation, so the shell comes back first.
                    _modals.Leave();
                    _show();
                }
                Reply(Ok(id, outcome));
            }
            catch (Exception ex)
            {
                Reply(Error(id, ex));
            }
        }

        /// <summary>Loads the clip fields Export/Open-in-app need, plus its format names.</summary>
        static (ClipboardItem item, List<string> formats) LoadExportItem(ClipboardStore store, string dbPath, long id)
        {
            var stored = store.GetImage(id);
            if (stored == null) throw new ArgumentException("That clip no longer exists.");
            var formats = store.GetFormats(id).Select(f => f.fmt).ToList();
            var rich = store.GetRich(id);
            var item = new ClipboardItem
            {
                Id = id,
                Kind = stored.Kind,
                Text = store.GetText(id),
                Html = rich?.Html,
                Rtf = rich?.Rtf,
                Image = stored.Image,
                CapturedAt = CapturedAtOf(dbPath, id)
            };
            return (item, formats);
        }

        /// <summary>
        /// One export with the shell and its dialog injected, so a harness can drive save and cancel without a
        /// window. The popup hides itself whenever it loses activation; that is exactly what opening the dialog
        /// does, so the gate is held across it and the shell is brought back (visible and focused) before this
        /// returns — and therefore before the reply that carries the page's toast.
        /// </summary>
        internal static object Export(ClipboardStore store, string dbPath, long id, string requested,
            Func<ClipExportResult, string, string> askPath, ModalGate modals, Action show)
        {
            var (item, formats) = LoadExportItem(store, dbPath, id);

            // Refuses a format that contradicts the kind (png for text, txt for a spreadsheet) before any dialog.
            var planned = ClipExport.Prepare(item, formats, requested);
            if (!planned.Ok) throw new InvalidOperationException(planned.Error);

            modals.Enter();
            try
            {
                string chosen = askPath(planned,
                    ClipExport.SuggestedName(item.Text, planned.Extension, CapturedAt(item.CapturedAt)));
                if (chosen == null) return new { saved = false, cancelled = true };

                // The user can type another extension in the box; it still has to match the clip's kind.
                var final = ClipExport.Prepare(item, formats, Path.GetExtension(chosen));
                if (!final.Ok) throw new InvalidOperationException(final.Error);

                try
                {
                    ClipExport.Write(chosen, final.Bytes);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // PathTooLongException is an IOException; the page toasts this sentence.
                    throw new InvalidOperationException("Could not export the clip: " + ex.Message);
                }
                return new { saved = true, path = chosen };
            }
            finally
            {
                // Save, cancel or a failed write: the dialog took activation, so the shell comes back first.
                modals.Leave();
                show();
            }
        }

        /// <summary>The real Save dialog, owned by the shell so the owner keeps it in front of the app.</summary>
        string AskPath(ClipExportResult planned, string suggested)
        {
            var dlg = new SaveFileDialog
            {
                Title = "Export clip",
                FileName = suggested,
                DefaultExt = planned.Extension,
                AddExtension = true,
                OverwritePrompt = true,
                ValidateNames = true,
                CheckPathExists = true,
                Filter = Filter(planned)
            };
            return dlg.ShowDialog(Window.GetWindow(_web)) == true ? dlg.FileName : null;
        }

        static string Filter(ClipExportResult planned)
        {
            // The planned extension wins over the kind: a tabular text clip now saves as .csv.
            if (string.Equals(planned.Extension, ".csv", StringComparison.Ordinal)) return "CSV (*.csv)|*.csv";
            switch (planned.Kind)
            {
                case ClipExportKind.Spreadsheet: return "CSV (*.csv)|*.csv";
                case ClipExportKind.Image: return "PNG image (*.png)|*.png";
                default: return "Text (*.txt)|*.txt|Markdown (*.md)|*.md";
            }
        }

        /// <summary>
        /// The editor's "Open in app" (bridge "export" with launch:true). No dialog: the clip is written to a
        /// temp file and handed to the OS default app. A table opens as styled HTML (exactly what
        /// the editor renders); other rich text opens as Markdown; RTF-only opens as .rtf; a TSV
        /// grid without HTML opens as a Markdown pipe table; every other kind reuses the exact
        /// Save-as bytes, so a file list is refused the same way.
        /// </summary>
        internal static object ExportLaunch(ClipboardStore store, string dbPath, long id)
        {
            var (path, ext) = TempClipFile(store, dbPath, id);
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception)
            {
                throw new InvalidOperationException("Windows has no app set up to open " + ext + " files.");
            }
            return new { saved = false, launched = true, path };
        }

        /// <summary>The clip's Save-as bytes written to a temp file for the default app to open.</summary>
        static (string path, string ext) TempClipFile(ClipboardStore store, string dbPath, long id)
        {
            var (item, formats) = LoadExportItem(store, dbPath, id);

            // Every kind decision lives in ClipExport.ResolveOpen (pure, unit-tested): tables open
            // as styled HTML, prose as Markdown, RTF-only as .rtf, else the Save-as auto bytes.
            var opened = ClipExport.ResolveOpen(item, formats);
            if (!opened.Ok) throw new InvalidOperationException(opened.Error);
            string ext = opened.Extension;
            byte[] bytes = opened.Bytes;

            string dir = Path.Combine(Path.GetTempPath(), ClipExport.ProductStem);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, ClipExport.SuggestedName(item.Text, ext, CapturedAt(item.CapturedAt)));
            try
            {
                File.WriteAllBytes(path, bytes);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new InvalidOperationException("Could not open the clip: " + ex.Message);
            }
            return (path, ext);
        }

        /// <summary>The clip's captured time via the existing read-only helper; the fallback name is stamped with it.</summary>
        static string CapturedAtOf(string dbPath, long id)        {
            using var conn = OpenRead(dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT captured_at FROM items WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteScalar() as string;
        }

        static DateTime CapturedAt(string stored) =>
            DateTime.TryParse(stored, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)
                ? when
                : DateTime.Now;
    }

    /// <summary>
    /// A host dialog holds the shell. The popup hides on any Deactivated, which is what opening a dialog
    /// produces, so the shell asks this gate first: while a dialog is open, losing activation is the dialog,
    /// not the user clicking away. A count, so a dialog opened from a dialog cannot re-enable the hide early.
    /// </summary>
    internal sealed class ModalGate
    {
        int _open;

        public bool Open => _open > 0;

        public void Enter() => _open++;

        public void Leave()
        {
            if (_open > 0) _open--;
        }
    }
}
