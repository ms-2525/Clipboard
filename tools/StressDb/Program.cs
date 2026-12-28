using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Clip.Core;

namespace Clip.StressDb
{
    /// <summary>
    /// Builds testdata\stress\clip.db: 200 plain notes, 800 Excel range copies (500 to 20,000+ rows,
    /// 10/50/100 columns) and 1000 photos, written oldest-first through the real ClipboardStore with the
    /// capture's own size rules, then placed in Pinned / Work / Design / Archive the way a user would.
    /// Usage: StressDb [--out dir] [--plain 200] [--tables 800] [--images 1000] [--seed 42] [--maxItems 1000]
    /// </summary>
    internal static class Program
    {
        sealed class Spec
        {
            public string Kind;      // plain | table | image
            public int Rows, Cols, Seed, Slot;
            public string Dest = "inbox";
        }

        static async Task<int> Main(string[] args)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            string Arg(string name, string fallback)
            {
                int i = Array.IndexOf(args, name);
                return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
            }
            string root = RepoRoot();
            string outDir = Path.GetFullPath(Arg("--out", Path.Combine(root, "testdata", "stress")));
            string photoDir = Path.Combine(root, "testdata", "photos");
            int plain = int.Parse(Arg("--plain", "200")), tables = int.Parse(Arg("--tables", "800")), images = int.Parse(Arg("--images", "1000"));
            int seed = int.Parse(Arg("--seed", "42"));
            int maxItems = int.Parse(Arg("--maxItems", Config.MaxItemsCap.ToString(CultureInfo.InvariantCulture)));
            if (maxItems > Config.MaxItemsCap)
                Console.WriteLine($"note: Config clamps maxItems to {Config.MaxItemsCap}; Inbox beyond that would be evicted by the app, so overflow goes to the Archive tab.");
            maxItems = Math.Min(maxItems, Config.MaxItemsCap);

            var watch = Stopwatch.StartNew();
            var owner = OwnerConfig();
            long maxText = Limit(owner, "maxTextBytes", new Config().MaxTextBytes);
            long maxItemBytes = Limit(owner, "maxItemBytes", new Config().MaxItemBytes);
            long maxImage = Limit(owner, "maxImageBytes", new Config().MaxImageBytes);

            var jpegs = images > 0 ? await Photos.DownloadAsync(Path.Combine(photoDir, "jpg"), images, 1L << 30) : new List<string>();
            if (images > 0 && jpegs.Count == 0)
                throw new InvalidOperationException("no photos could be downloaded or cached");
            var specs = Plan(plain, tables, images, seed);
            Place(specs, maxItems, seed);

            Directory.CreateDirectory(outDir);
            string db = Path.Combine(outDir, "clip.db");
            foreach (var f in new[] { db, db + "-wal", db + "-shm" }) if (File.Exists(f)) File.Delete(f);

            var stats = new SortedDictionary<string, int>();
            void Count(string key) => stats[key] = stats.TryGetValue(key, out int n) ? n + 1 : 1;
            string pngCache = Path.Combine(photoDir, "png");
            Directory.CreateDirectory(pngCache);
            long storedImageBytes = 0, storedTextChars = 0;

            using (var store = new ClipboardStore(db))
            {
                var tabs = new Dictionary<string, long?>
                {
                    ["inbox"] = null, ["pinned"] = store.PinnedTabId,
                    ["Work"] = store.CreateTab("Work"), ["Design"] = store.CreateTab("Design"), ["Archive"] = store.CreateTab("Archive"),
                };
                // Precompute PNGs in parallel (the slow part), then write strictly in time order.
                var photos = new Photo[images];
                Parallel.For(0, images, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
                    i => photos[i] = Photos.Build(pngCache, jpegs, i, maxImage));

                DateTime start = DateTime.Now.AddDays(-30);
                double step = TimeSpan.FromDays(30).TotalMilliseconds / Math.Max(1, specs.Count);
                for (int i = 0; i < specs.Count; i++)
                {
                    var s = specs[i];
                    string at = start.AddMilliseconds(i * step).ToString(ClipboardItem.StampFormat, CultureInfo.InvariantCulture);
                    var item = Build(s, at, photos, maxText, maxItemBytes, Count);
                    if (item == null) continue;
                    // The capture's write, verbatim: dedupe-or-insert, then the cap. A tab-bound copy moves
                    // first, otherwise its brief Inbox stay would evict the oldest Inbox row once it is full.
                    store.WriteWithRecovery(() =>
                    {
                        if (!store.TryDedupeMoveToTop(item)) store.InsertWithFormats(item);
                        if (s.Dest == "pinned") store.TogglePin(item.Id);
                        else if (s.Dest != "inbox") store.MoveItemToTab(item.Id, tabs[s.Dest]);
                        store.EnforceCap(maxItems);
                    });
                    Count($"stored {s.Kind} -> {s.Dest}");
                    if (item.Kind == "image") storedImageBytes += item.Image.Length; else storedTextChars += item.Text.Length;
                    if (i % 100 == 0) Console.WriteLine($"  {i}/{specs.Count} written, {watch.Elapsed.TotalSeconds:0}s");
                }
                var counts = store.Counts();
                Console.WriteLine($"store.Counts(): clips={counts.clips} images={counts.images}");
                foreach (var t in store.ListTabs()) Console.WriteLine($"tab {t.name}: {t.count}");
            }

            WriteConfig(owner, Path.Combine(outDir, "config.json"), maxItems);
            foreach (var kv in stats) Console.WriteLine($"{kv.Key}: {kv.Value}");
            Console.WriteLine($"stored image PNG bytes: {storedImageBytes / 1048576.0:0.0} MB; stored text: {storedTextChars / 1e6:0.0} M chars");
            Console.WriteLine($"db: {new FileInfo(db).Length / 1048576.0:0.0} MB at {db}; total {watch.Elapsed.TotalSeconds:0}s");
            return 0;
        }

        /// <summary>Row buckets (&gt;500 ... &gt;20000) x column mixes; counts scale with --tables.</summary>
        static readonly (int min, int max, int c10, int c50, int c100)[] Buckets =
        {
            (501, 999, 150, 70, 30),
            (1001, 4999, 120, 60, 20),
            (5001, 9999, 90, 45, 15),
            (10001, 19999, 80, 30, 10),
            (20001, 25000, 60, 15, 5),
        };

        static List<Spec> Plan(int plain, int tables, int images, int seed)
        {
            var r = new Random(seed);
            var specs = new List<Spec>();
            for (int i = 0; i < plain; i++) specs.Add(new Spec { Kind = "plain", Seed = i });
            int totalWeight = Buckets.Sum(b => b.c10 + b.c50 + b.c100), made = 0;
            foreach (var b in Buckets)
                foreach (var (cols, n) in new[] { (10, b.c10), (50, b.c50), (100, b.c100) })
                    for (int k = 0; k < n * tables / totalWeight && made < tables; k++, made++)
                        specs.Add(new Spec { Kind = "table", Rows = r.Next(b.min, b.max + 1), Cols = cols, Seed = 1000 + made });
            for (int i = 0; i < images; i++) specs.Add(new Spec { Kind = "image", Slot = i });
            return specs.OrderBy(_ => r.Next()).ToList(); // interleave kinds over the 30 days
        }

        /// <summary>Pinned ~40 (big tables, images, notes), Work/Design 30 each, newest rest in Inbox up to the cap, older in Archive.</summary>
        static void Place(List<Spec> specs, int maxItems, int seed)
        {
            var r = new Random(seed + 1);
            void Take(Func<Spec, bool> pick, int n, string dest)
            {
                foreach (var s in specs.Where(s => s.Dest == "inbox" && pick(s)).OrderBy(_ => r.Next()).Take(n).ToList()) s.Dest = dest;
            }
            Take(s => s.Kind == "table" && s.Rows > 5000 && (long)s.Rows * s.Cols < 600_000, 10, "pinned");
            Take(s => s.Kind == "image", 15, "pinned");
            Take(s => s.Kind == "plain", 15, "pinned");
            Take(s => s.Kind != "image", 30, "Work");
            Take(s => s.Kind == "image", 30, "Design");
            int inbox = 0;
            for (int i = specs.Count - 1; i >= 0; i--) // newest first
                if (specs[i].Dest == "inbox" && ++inbox > maxItems) specs[i].Dest = "Archive";
        }

        static ClipboardItem Build(Spec s, string at, Photo[] photos, long maxText, long maxItemBytes, Action<string> count)
        {
            if (s.Kind == "image")
            {
                var p = photos[s.Slot];
                if (p.Skip != null) { count("refused image: " + p.Skip); return null; }
                return new ClipboardItem
                {
                    Kind = "image", Image = File.ReadAllBytes(p.PngPath), Thumb = File.ReadAllBytes(p.ThumbPath),
                    ImageHash = p.Hash, AppName = "msedge", WindowTitle = "Photo - Unsplash", CapturedAt = at, SizeBytes = p.PngBytes,
                };
            }

            string text, html = null, rtf = null;
            List<(string fmt, byte[] bytes)> formats;
            string app;
            if (s.Kind == "plain")
            {
                text = PlainText.Make(s.Seed);
                app = s.Seed % 3 == 0 ? "notepad" : s.Seed % 3 == 1 ? "WINWORD" : "msedge";
                formats = new List<(string fmt, byte[] bytes)>
                {
                    ("UnicodeText", Encoding.Unicode.GetBytes(text + "\0")),
                    ("Locale", BitConverter.GetBytes(0x4009)),
                    ("Text", Encoding.GetEncoding(1252).GetBytes(text + "\0")),
                    ("OemText", Encoding.GetEncoding(437).GetBytes(text + "\0")),
                };
            }
            else
            {
                var grid = Tables.Grid(s.Rows, s.Cols, s.Seed);
                text = Tables.Tsv(grid);
                app = "EXCEL";
                // CaptureService order: too large -> refused; text-only tier -> no formats; else rich + snapshot.
                if (LargeClipPolicy.IsTooLarge(text, maxText)) { count($"refused table {Bucket(s)} (over MaxTextBytes)"); return null; }
                if (LargeClipPolicy.IsTextOnly(text)) { formats = new List<(string fmt, byte[] bytes)>(); count($"text-only table {Bucket(s)}"); }
                else
                {
                    html = Tables.CfHtml(grid);
                    rtf = Tables.Rtf(grid);
                    var dropped = new List<string>();
                    formats = Tables.ApplyBudget(Tables.ExcelFormats(text, html, rtf, Tables.Csv(grid)), maxItemBytes, dropped);
                    count($"rich table {Bucket(s)}");
                    if (dropped.Count > 0) count("formats dropped by MaxItemBytes: " + string.Join("+", dropped));
                }
            }
            return new ClipboardItem
            {
                Kind = "text", Text = text, Html = html, Rtf = rtf, Formats = formats, AppName = app,
                WindowTitle = app == "EXCEL" ? $"Ledger_{s.Seed}.xlsx - Excel" : "Notes", CapturedAt = at,
                SizeBytes = Encoding.UTF8.GetByteCount(text),
            };
        }

        static string Bucket(Spec s) =>
            $"rows {(s.Rows > 20000 ? ">20000" : s.Rows > 10000 ? ">10000" : s.Rows > 5000 ? ">5000" : s.Rows > 1000 ? ">1000" : ">500")} x {s.Cols} cols";

        static JsonObject OwnerConfig()
        {
            // Read-only: the owner's real settings are the base; their folder is never written.
            string path = Path.Combine(Environment.GetEnvironmentVariable("APPDATA") ?? "", "Clip", "config.json");
            return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject() : new JsonObject();
        }

        static long Limit(JsonObject cfg, string name, long fallback) =>
            cfg.TryGetPropertyValue(name, out var v) && v != null ? v.GetValue<long>() : fallback;

        static void WriteConfig(JsonObject owner, string path, int maxItems)
        {
            var cfg = owner.DeepClone().AsObject();
            cfg["hotkey"] = "Ctrl+Alt+F11";
            cfg["hotkeyPlain"] = "Ctrl+Alt+F10";
            cfg["maxItems"] = maxItems;
            // The advisory storage dialog blocks the list's keys until dismissed; a perf run must not hit it.
            cfg["maxStorageBytes"] = 16L * 1024 * 1024 * 1024;
            var note = cfg["notification"] as JsonObject ?? new JsonObject();
            note["enabled"] = true;
            cfg["notification"] = note;
            File.WriteAllText(path, cfg.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }

        static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "Clip.csproj"))) return dir.FullName;
            throw new InvalidOperationException("run from inside the Clip repo");
        }
    }
}
