using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Lightweight source analysis over all project scripts (Assets/**.cs,
    /// excluding demo folders). Builds a lazy in-memory index of symbols per
    /// file, then answers searches over file names, type/method/field names
    /// and full text. Regex-based by design — no parser dependency.
    /// </summary>
    public static class ScriptSearch
    {
        public sealed class ScriptSymbol
        {
            public string Kind;   // "class" | "struct" | "interface" | "enum" | "method" | "field"
            public string Name;
            public int Line;
        }

        public sealed class ScriptFileInfo
        {
            public string Path;
            public int LineCount;
            public List<ScriptSymbol> Symbols = new List<ScriptSymbol>();
        }

        public sealed class SearchHit
        {
            public string Path;
            public int Line;          // 0 = file-level (name) match
            public string Kind;
            public string Snippet;
            public int Score;
        }

        private static List<ScriptFileInfo> _index;

        static readonly Regex TypeRegex = new Regex(@"\b(class|struct|interface|enum)\s+([A-Za-z_]\w*)",
            RegexOptions.Compiled);
        static readonly Regex MethodRegex = new Regex(@"^\s*(?:public|private|protected|internal)\b.*?\b([A-Za-z_]\w*)\s*\(",
            RegexOptions.Compiled);
        static readonly Regex FieldRegex = new Regex(@"^\s*(?:public|private|protected|internal)\b[\w<>\[\],\.\s]*?\s([A-Za-z_]\w*)\s*(?:=|;)",
            RegexOptions.Compiled);

        public static IReadOnlyList<ScriptFileInfo> GetIndex()
        {
            if (_index == null) Rebuild();
            return _index;
        }

        public static void Invalidate()
        {
            _index = null;
        }

        public static void Rebuild()
        {
            _index = new List<ScriptFileInfo>();

            string[] guids = AssetDatabase.FindAssets("t:MonoScript");
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) continue;
                if (ProjectExplorer.IsExcluded(path)) continue;

                var info = new ScriptFileInfo { Path = path };
                int lineNo = 0;
                try
                {
                    var fileInfo = new FileInfo(Path.GetFullPath(path));
                    if (fileInfo.Length > 400_000) continue; // skip outliers

                    foreach (string raw in File.ReadLines(fileInfo.FullName))
                    {
                        lineNo++;
                        string line = raw.TrimStart();
                        if (line.Length == 0 || line.StartsWith("//")) continue;

                        Match m = TypeRegex.Match(line);
                        if (m.Success)
                        {
                            info.Symbols.Add(new ScriptSymbol { Kind = m.Groups[1].Value, Name = m.Groups[2].Value, Line = lineNo });
                            continue;
                        }

                        m = MethodRegex.Match(raw);
                        if (m.Success)
                        {
                            info.Symbols.Add(new ScriptSymbol { Kind = "method", Name = m.Groups[1].Value, Line = lineNo });
                            continue;
                        }

                        m = FieldRegex.Match(raw);
                        if (m.Success && !raw.Contains("("))
                        {
                            info.Symbols.Add(new ScriptSymbol { Kind = "field", Name = m.Groups[1].Value, Line = lineNo });
                        }
                    }
                }
                catch (IOException) { continue; }
                info.LineCount = lineNo;
                _index.Add(info);
            }
        }

        /// <summary>
        /// Ranks scripts by a query across file names, symbol names and full
        /// text. Returns hits with file/line references and one-line snippets.
        /// </summary>
        public static List<SearchHit> Search(string query, int maxResults)
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<SearchHit>();
            IReadOnlyList<ScriptFileInfo> index = GetIndex();

            var hits = new List<SearchHit>();
            foreach (var file in index)
            {
                string fileName = Path.GetFileNameWithoutExtension(file.Path);
                int fileScore = 0;
                var fileHits = new List<SearchHit>();

                if (fileName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    fileScore += 12;
                    fileHits.Add(new SearchHit { Path = file.Path, Line = 0, Kind = "file", Score = 12, Snippet = fileName + ".cs (" + file.LineCount + " lines)" });
                }

                foreach (var sym in file.Symbols)
                {
                    int score = 0;
                    if (string.Equals(sym.Name, query, StringComparison.OrdinalIgnoreCase)) score = 10;
                    else if (sym.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) score = 6;
                    else if (sym.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) score = 4;

                    if (score > 0)
                    {
                        // Type-kind bonus only for actual name matches — otherwise
                        // every class in the project would score 2 and flood results.
                        if (sym.Kind == "class" || sym.Kind == "struct" || sym.Kind == "interface" || sym.Kind == "enum")
                            score += 2;
                        fileScore += score;
                        fileHits.Add(new SearchHit { Path = file.Path, Line = sym.Line, Kind = sym.Kind + " " + sym.Name, Score = score, Snippet = sym.Kind + " " + sym.Name });
                    }
                }

                // One full-text hit per file keeps results diverse.
                string contentPath = Path.GetFullPath(file.Path);
                if (File.Exists(contentPath))
                {
                    try
                    {
                        int lineNo = 0;
                        foreach (string raw in File.ReadLines(contentPath))
                        {
                            lineNo++;
                            int idx = raw.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                            if (idx >= 0)
                            {
                                fileScore += 2;
                                fileHits.Add(new SearchHit
                                {
                                    Path = file.Path,
                                    Line = lineNo,
                                    Kind = "text",
                                    Score = 2,
                                    Snippet = raw.Trim()
                                });
                                break;
                            }
                        }
                    }
                    catch (IOException) { }
                }

                if (fileHits.Count > 0)
                {
                    var best = fileHits.OrderByDescending(h => h.Score).First();
                    best.Score = fileScore; // file-level score drives ranking
                    hits.Add(best);
                }
            }

            return hits.OrderByDescending(h => h.Score)
                       .ThenBy(h => h.Path, StringComparer.OrdinalIgnoreCase)
                       .Take(Math.Max(1, maxResults))
                       .ToList();
        }
    }
}

// search-fix nudged for reimport 15:03:34