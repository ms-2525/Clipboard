using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// Repo-wide rules that were previously review-only: hygiene markers, layering, color homes,
    /// ledger path existence and shared page-module coverage.
    /// </summary>
    public sealed class RepoRulesTests
    {
        static readonly Regex Hygiene = new Regex(@"\bTODO\b|\bFIXME\b|\[DEBUG\]|\bConsole\.WriteLine\b", RegexOptions.Compiled);
        static readonly Regex UsingClip = new Regex(@"^\s*using\s+(?:static\s+)?(Clip(?:\.[A-Za-z_][A-Za-z0-9_]*)*)\s*;", RegexOptions.Compiled);
        static readonly Regex AppReference = new Regex(@"\bClip\.App\b", RegexOptions.Compiled);
        static readonly Regex HexColour = new Regex(@"#[0-9A-Fa-f]{3,8}\b", RegexOptions.Compiled);
        static readonly Regex LedgerPath = new Regex(@"[A-Za-z0-9_.\-*%]+(?:[\\/][A-Za-z0-9_.\-*%]+)+\.(?:csproj|cs|tsx|ts|xaml|md|json|ps1|cjs|cmd)\b", RegexOptions.Compiled);
        static readonly Regex RelativeImport = new Regex(@"\bfrom\s+['""](\.{1,2}/[^'""]+)['""]", RegexOptions.Compiled);

        static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "Clip.csproj"))) return dir.FullName;
            throw new InvalidOperationException("Clip.csproj not found above the test output folder");
        }

        static IEnumerable<string> ProductionCs(string root)
        {
            foreach (var layer in new[] { "Core", "Interop", "Host", "UI" })
            {
                var dir = Path.Combine(root, layer);
                if (!Directory.Exists(dir)) continue;
                foreach (var file in CsFiles(dir)) yield return file;
            }
            foreach (var name in new[] { "App.xaml.cs", "App.V2.cs" })
            {
                var file = Path.Combine(root, name);
                if (File.Exists(file)) yield return file;
            }
        }

        static IEnumerable<string> CsFiles(string dir)
        {
            var pending = new Stack<string>();
            pending.Push(dir);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                var name = Path.GetFileName(current);
                if (name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("web", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var file in Directory.EnumerateFiles(current, "*.cs")) yield return file;
                foreach (var sub in Directory.EnumerateDirectories(current)) pending.Push(sub);
            }
        }

        static bool IsBuildOutput(string path) =>
            path.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase);

        static string Rel(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

        [Fact]
        public void ProductionCode_HasNoHygieneMarkers()
        {
            var root = RepoRoot();
            var hits = new List<string>();
            foreach (var file in ProductionCs(root))
            {
                var lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                    if (Hygiene.IsMatch(lines[i])) hits.Add($"{Rel(root, file)}:{i + 1}: {lines[i].Trim()}");
            }
            Assert.True(hits.Count == 0, "Hygiene markers in production code:\n" + string.Join("\n", hits));
        }

        [Fact]
        public void ProductionCode_HoldsLayerImportDirections()
        {
            var root = RepoRoot();
            var hits = new List<string>();
            foreach (var file in ProductionCs(root))
            {
                var layer = Rel(root, file).Split('/')[0];
                if (layer is not ("Core" or "Interop" or "Host")) continue;
                var lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    var match = UsingClip.Match(lines[i]);
                    string code = lines[i].Split("//")[0];
                    bool appRef = AppReference.IsMatch(code);
                    bool forbidden = false;
                    if (match.Success)
                    {
                        string ns = match.Groups[1].Value;
                        forbidden = (layer is "Core" or "Interop")
                            ? ns == "Clip.Host" || ns.StartsWith("Clip.Host.", StringComparison.Ordinal) ||
                              ns == "Clip.UI" || ns.StartsWith("Clip.UI.", StringComparison.Ordinal)
                            : ns == "Clip.UI" || ns.StartsWith("Clip.UI.", StringComparison.Ordinal);
                    }
                    // Host/Core/Interop never reference the composition root; App assigns ClipHost hooks instead.
                    if (forbidden || appRef) hits.Add($"{Rel(root, file)}:{i + 1}: {lines[i].Trim()}");
                }
            }
            Assert.True(hits.Count == 0, "Forbidden layer imports:\n" + string.Join("\n", hits));
        }

        [Fact]
        public void Colours_LiveOnlyInThemeDictionaries()
        {
            // Document-content colors (export HTML/Markdown) are generated content, not app chrome;
            // the app's WPF UI and composition root must take every color from the theme dictionaries.
            var root = RepoRoot();
            var hits = new List<string>();
            var files = new List<string>();
            var ui = Path.Combine(root, "UI");
            void Add(string file)
            {
                var ext = Path.GetExtension(file);
                if (ext != ".cs" && ext != ".xaml") return;
                var rel = Rel(root, file);
                if (rel.Equals("UI/Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
                    rel.Equals("UI/Themes/Light.xaml", StringComparison.OrdinalIgnoreCase)) return;
                files.Add(file);
            }
            if (Directory.Exists(ui))
            {
                foreach (var file in Directory.EnumerateFiles(ui, "*", SearchOption.TopDirectoryOnly)) Add(file);
                var themes = Path.Combine(ui, "Themes");
                if (Directory.Exists(themes))
                    foreach (var file in Directory.EnumerateFiles(themes, "*.xaml", SearchOption.TopDirectoryOnly)) Add(file);
            }
            foreach (var name in new[] { "App.xaml.cs", "App.V2.cs" })
            {
                var file = Path.Combine(root, name);
                if (File.Exists(file)) files.Add(file);
            }
            foreach (var file in files)
            {
                var lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                    if (HexColour.IsMatch(lines[i])) hits.Add($"{Rel(root, file)}:{i + 1}: {lines[i].Trim()}");
            }
            Assert.True(hits.Count == 0, "Hardcoded colors outside the theme dictionaries:\n" + string.Join("\n", hits));
        }

        [Fact]
        public void LedgerPaths_ExistInRepo()
        {
            var root = RepoRoot();
            var hits = new List<string>();
            foreach (var doc in new[] { "AI_LEDGER.md", "docs\\ledger\\shared-modules.md" })
            {
                var docPath = Path.Combine(root, doc);
                Assert.True(File.Exists(docPath), "Missing ledger document: " + doc);
                var text = File.ReadAllText(docPath);
                foreach (Match match in LedgerPath.Matches(text))
                {
                    var token = match.Value.Replace('/', '\\');
                    // Runtime data paths and environment placeholders are not repo-relative files.
                    if (token.Contains('%') || token.StartsWith("Config.", StringComparison.Ordinal)) continue;
                    bool exists;
                    if (token.Contains('*'))
                    {
                        int slash = token.LastIndexOf('\\');
                        string dir = slash >= 0 ? Path.Combine(root, token.Substring(0, slash)) : root;
                        string pattern = slash >= 0 ? token.Substring(slash + 1) : token;
                        exists = Directory.Exists(dir) && Directory.EnumerateFiles(dir, pattern).Any();
                    }
                    else
                    {
                        exists = File.Exists(Path.Combine(root, token));
                    }
                    if (!exists) hits.Add($"{doc}:{LineOf(text, match.Index)}: {match.Value}");
                }
            }
            Assert.True(hits.Count == 0, "Ledger paths that do not exist:\n" + string.Join("\n", hits));
        }

        static int LineOf(string text, int index)
        {
            int line = 1;
            for (int i = 0; i < index && i < text.Length; i++) if (text[i] == '\n') line++;
            return line;
        }

        [Fact]
        public void SharedPageModules_AreListedInSharedModulesLedger()
        {
            var root = RepoRoot();
            var src = Path.Combine(root, "UI", "web", "src");
            var files = Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase))
                .Where(f => !IsBuildOutput(f))
                .ToList();
            var importers = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                foreach (Match match in RelativeImport.Matches(File.ReadAllText(file)))
                {
                    var target = ResolveImport(Path.GetDirectoryName(file), match.Groups[1].Value);
                    if (target == null || target.Equals(file, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!importers.TryGetValue(target, out var set))
                        importers[target] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    set.Add(file);
                }
            }

            var ledger = File.ReadAllText(Path.Combine(root, "docs", "ledger", "shared-modules.md"));
            var intentional = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // add a basename with why if truly private
            var missing = new List<string>();
            foreach (var pair in importers)
            {
                if (pair.Value.Count < 2) continue;
                string name = Path.GetFileName(pair.Key);
                if (intentional.Contains(name)) continue;
                if (!ledger.Contains(name, StringComparison.Ordinal))
                    missing.Add($"{Rel(root, pair.Key)} ({pair.Value.Count} importers)");
            }
            Assert.True(missing.Count == 0,
                "Shared page modules missing from docs\\ledger\\shared-modules.md:\n" + string.Join("\n", missing));
        }

        static string ResolveImport(string dir, string spec)
        {
            var basePath = Path.GetFullPath(Path.Combine(dir, spec.Replace('/', Path.DirectorySeparatorChar)));
            foreach (var candidate in new[]
                     {
                         basePath, basePath + ".ts", basePath + ".tsx",
                         Path.Combine(basePath, "index.ts"), Path.Combine(basePath, "index.tsx")
                     })
                if (File.Exists(candidate)) return candidate;
            return null;
        }
    }
}
