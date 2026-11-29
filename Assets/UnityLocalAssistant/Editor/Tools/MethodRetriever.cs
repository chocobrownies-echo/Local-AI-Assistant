using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Method-level evidence selection (Phase 4C.1). Takes scored candidate
    /// scripts, extracts COMPLETE relevant methods (C#-aware spans from
    /// <see cref="CSharpScanner"/>) plus matching fields/properties, expands
    /// cross-script method references, and assembles everything into a strictly
    /// budgeted evidence text with per-excerpt metadata.
    ///
    /// Budgets (spec §5): ≤8 scripts, ≤12000 chars, ≤4 dependency expansions,
    /// ≤2 complete methods per script, ≤400 lines per excerpt, ≤8 keywords.
    /// Priority when over budget: matching methods → their fields → related
    /// method references → dependency excerpts. Omissions are reported.
    /// Pure computation over caller-provided content — the caller (ContextRetriever)
    /// performs all IO through the existing read-only path restrictions.
    /// </summary>
    public static class MethodRetriever
    {
        public const int MaxScripts = 8;
        public const int MaxTotalChars = 12000;
        public const int MaxDependencyExpansions = 4;
        public const int MaxMethodsPerScript = 2;
        public const int MaxLinesPerExcerpt = 400;
        public const int MaxKeywords = 8;
        private const int MinTruncationChars = 600; // below this a cut excerpt is dropped instead

        public sealed class ScriptInput
        {
            public string Path;
            public string Content;
        }

        public sealed class Excerpt
        {
            public string Path;
            public string Symbol;
            public string Kind;          // method | fields | type-header | dependency
            public int StartLine;        // 1-based, inclusive
            public int EndLine;          // 1-based, inclusive (may be the 400-line cap)
            public int OriginalEndLine;  // the scanner's true span end (for truncation notes)
            public bool Complete;
            public string Reason;
            public string Text;          // final line-numbered excerpt incl. its header line
            public bool Included;        // made it into the final evidence
            public bool NameMatched;     // the file's base name equals a question keyword
        }

        public sealed class Report
        {
            public List<Excerpt> Included = new List<Excerpt>();
            public List<string> Omitted = new List<string>();
            public int ScriptsUsed;
            public int CharsUsed;
            public bool BudgetExceeded;
        }

        sealed class ScoredMethod
        {
            public CSharpScanner.SymbolSpan Span;
            public int Score;
            public string Reason;
        }

        // Per-call set of files whose base name equals a keyword. Set at the
        // start of BuildFromScripts (single-threaded editor use).
        private static HashSet<string> _nameMatchedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static string BuildFromScripts(IList<ScriptInput> scripts, List<string> keywords,
            int budgetChars, out Report report)
        {
            report = new Report();
            if (scripts == null || scripts.Count == 0 || keywords == null || keywords.Count == 0) return null;

            keywords = keywords.Take(MaxKeywords).ToList();
            // File names that equal a keyword: excerpts from these files rank first.
            var nameMatchedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in scripts)
            {
                if (string.IsNullOrEmpty(s?.Path)) continue;
                string baseName = System.IO.Path.GetFileNameWithoutExtension(s.Path);
                foreach (string k in keywords)
                {
                    if (string.Equals(baseName, k, StringComparison.OrdinalIgnoreCase)) { nameMatchedPaths.Add(s.Path); break; }
                }
            }
            _nameMatchedPaths = nameMatchedPaths;
            var used = new StringBuilder();
            int chars = 0;
            int scriptCount = 0;
            var seenSpans = new HashSet<string>(StringComparer.Ordinal); // path|start|end dedup
            var scans = new Dictionary<string, CSharpScanner.ScanResult>(StringComparer.OrdinalIgnoreCase);
            var excerpts = new List<Excerpt>();

            var pool = scripts.Take(MaxScripts).ToList();
            report.ScriptsUsed = pool.Count;

            // ---- 1. per-script: matching methods (≤2) ----
            foreach (var script in pool)
            {
                if (string.IsNullOrEmpty(script?.Content)) continue;
                var scan = CSharpScanner.Scan(script.Content);
                scans[script.Path] = scan;

                foreach (var m in SelectMethods(scan, script.Path, keywords))
                {
                    AddExcerpt(script.Path, m.Span, "method", m.Reason, scan, excerpts, seenSpans, scriptCount);
                }
            }

            // ---- 2. fields/properties matching keywords (spec priority 2) ----
            foreach (var script in pool)
            {
                if (!scans.TryGetValue(script.Path, out var scan)) continue;
                var fieldSpans = scan.Symbols
                    .Where(s => (s.Kind == "field" || s.Kind == "property") &&
                                keywords.Any(k => s.Name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0))
                    .Take(6)
                    .ToList();
                foreach (var fs in fieldSpans)
                {
                    AddExcerpt(script.Path, fs, "fields", "field/property matches keyword", scan, excerpts, seenSpans, scriptCount);
                }
            }

            // ---- 3. dependency expansions (≤4) — MUST run before type headers,
            // otherwise a file's whole-file type-header span would overlap and
            // block the finer dependency spans (found by the self-test). ----
            ExpandDependencies(pool, scans, excerpts, keywords, seenSpans, report);

            // ---- 3b. name-matched files: also include their key methods.
            // A question about "RoadBuilder" names a TYPE, not a method, so the
            // method matcher finds nothing and only fields would surface. The
            // caller wants to know what the type DOES, so take its public
            // methods (bounded by the per-script method cap). ----
            foreach (var script in pool)
            {
                if (!_nameMatchedPaths.Contains(script.Path)) continue;
                if (!scans.TryGetValue(script.Path, out var scan)) continue;
                var publicMethods = scan.Symbols
                    .Where(s => s.Kind == "method" && s.Signature != null &&
                                (s.Signature.Contains("public") || s.Signature.Contains("internal")) &&
                                !s.Signature.Contains("private"))
                    .OrderBy(s => s.StartLine)
                    .Take(MaxMethodsPerScript)
                    .ToList();
                foreach (var pm in publicMethods)
                {
                    AddExcerpt(script.Path, pm, "method",
                        "key method of the type named in the question", scan, excerpts, seenSpans, scriptCount);
                }
            }

            // ---- 4. type headers for matched files that ended up with no excerpt ----
            foreach (var script in pool)
            {
                if (!scans.TryGetValue(script.Path, out var scan)) continue;
                if (excerpts.Any(e => e.Path == script.Path)) continue; // already covered
                var type = scan.Symbols.FirstOrDefault(s => s.Kind == "class" || s.Kind == "struct" || s.Kind == "interface" || s.Kind == "enum");
                if (type == null) continue;
                AddExcerpt(script.Path, new CSharpScanner.SymbolSpan
                {
                    Kind = type.Kind,
                    Name = type.Name,
                    StartLine = type.StartLine,
                    EndLine = Math.Min(type.EndLine, type.StartLine + 39), // header block, bounded
                    Complete = type.EndLine <= type.StartLine + 39,
                    Signature = type.Signature
                }, "type-header", "file matched without a method hit", scan, excerpts, seenSpans, scriptCount);
            }

            // ---- 5. budgeted assembly in priority order ----
            var ordered = excerpts
                .OrderByDescending(e => Rank(e))
                .ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.StartLine)
                .ToList();

            foreach (var e in ordered)
            {
                int remaining = budgetChars - chars;
                if (remaining <= 0) { report.Omitted.Add(e.Path + " " + e.Symbol + " (budget exhausted)"); continue; }

                if (e.Text.Length <= remaining)
                {
                    used.Append(e.Text);
                    chars += e.Text.Length;
                    e.Included = true;
                    report.Included.Add(e);
                }
                else if (remaining >= MinTruncationChars)
                {
                    // Reserve room for the trailer so the final evidence stays
                    // within the budget (the naive cut+append overshoots).
                    string suffix = "\n[…TRUNCATED at budget — full span was lines " + e.StartLine + "–" +
                                    e.OriginalEndLine + "]";
                    string cut = TruncateToBudget(e.Text, remaining - suffix.Length);
                    e.Text = cut + suffix;
                    e.Complete = false;
                    used.Append(e.Text);
                    chars += e.Text.Length;
                    e.Included = true;
                    report.Included.Add(e);
                }
                else
                {
                    report.Omitted.Add(e.Path + " " + e.Symbol + " (remaining budget " + remaining + " chars < excerpt " + e.Text.Length + ")");
                }
            }

            report.CharsUsed = chars;
            report.BudgetExceeded = report.Omitted.Count > 0;

            if (report.Included.Count == 0) return null;

            var sb = new StringBuilder();
            sb.AppendLine("PROJECT EVIDENCE (retrieved from EastJavaRacing by read-only tools — cite as [Assets/path.cs:LINE]):");
            foreach (var e in report.Included)
            {
                sb.AppendLine(e.Text);
                sb.AppendLine();
            }
            if (report.Omitted.Count > 0)
            {
                sb.AppendLine("[omitted for budget: " + string.Join("; ", report.Omitted.Take(6).ToArray()) +
                              (report.Omitted.Count > 6 ? "; +" + (report.Omitted.Count - 6) + " more" : "") + "]");
            }
            sb.AppendLine("[retrieval: " + report.ScriptsUsed + " script(s) scanned, " + report.Included.Count +
                          " excerpt(s), " + chars + "/" + budgetChars + " chars]");
            return sb.ToString().TrimEnd();
        }

        // ---- selection helpers ----

        static IEnumerable<ScoredMethod> SelectMethods(CSharpScanner.ScanResult scan, string path, List<string> keywords)
        {
            var scored = new List<ScoredMethod>();
            foreach (var s in scan.Symbols)
            {
                if (s.Kind != "method") continue;
                int best = 0;
                string why = null;

                foreach (string k in keywords)
                {
                    if (string.Equals(s.Name, k, StringComparison.OrdinalIgnoreCase))
                    {
                        if (best < 10) { best = 10; why = "method name equals '" + k + "'"; }
                    }
                    else if (s.Name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (best < 6) { best = 6; why = "method name contains '" + k + "'"; }
                    }
                }

                if (best < 4)
                {
                    // Body text scoring: count keyword occurrences inside the span.
                    // Only DISTINCTIVE keywords count — a 4-6 char generic token
                    // like "Road" or "data" matches every editor script and used
                    // to crowd out the files actually asked about (Phase 4C.1
                    // benchmark Q2). Require >= 6 chars and >= 3 hits.
                    int hits = 0; string hitWord = null;
                    for (int line = s.StartLine; line <= s.EndLine && line <= scan.Lines.Length; line++)
                    {
                        string body = scan.Lines[line - 1];
                        foreach (string k in keywords)
                        {
                            if (k.Length < 6) continue;
                            if (body.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) { hits++; hitWord = hitWord ?? k; }
                        }
                    }
                    if (hits >= 3) { best = 2 + Math.Min(2, hits / 8); why = "body mentions '" + hitWord + "' ×" + hits; }
                }

                if (best > 0) scored.Add(new ScoredMethod { Span = s, Score = best, Reason = why });
            }

            return scored
                .GroupBy(s => s.Span.Name) // multiple overloads count once per name group
                .Select(g => g.OrderByDescending(s => s.Score).First())
                .OrderByDescending(s => s.Score)
                .ThenBy(s => s.Span.StartLine)
                .Take(MaxMethodsPerScript);
        }

        static void AddExcerpt(string path, CSharpScanner.SymbolSpan span, string kind, string reason,
            CSharpScanner.ScanResult scan, List<Excerpt> excerpts, HashSet<string> seen, int scriptCount)
        {
            int start = Math.Max(1, span.StartLine);
            int end = Math.Min(span.EndLine, start + MaxLinesPerExcerpt - 1);
            bool complete = span.Complete && end == span.EndLine;
            string key = path + "|" + start + "|" + end;

            // Duplicate/overlap prevention: same span, or a span contained in
            // an already-selected one, is skipped.
            foreach (var key2 in seen)
            {
                if (!key2.StartsWith(path + "|", StringComparison.Ordinal)) continue;
                var parts = key2.Substring(path.Length + 1).Split('|');
                if (parts.Length == 2 && int.TryParse(parts[0], out int s2) && int.TryParse(parts[1], out int e2))
                {
                    if ((start >= s2 && end <= e2) || (s2 >= start && e2 <= end)) return;
                }
            }
            if (!seen.Add(key)) return;

            var sb = new StringBuilder();
            sb.AppendLine("### " + path + " — " + SpanLabel(span) + " — lines " + start + "–" + end +
                          (complete ? " (complete)" : " (TRUNCATED at " + MaxLinesPerExcerpt + " lines)") +
                          " — reason: " + reason);
            for (int line = start; line <= end && line <= scan.Lines.Length; line++)
                sb.Append(line.ToString()).Append("→ ").AppendLine(scan.Lines[line - 1]);

            excerpts.Add(new Excerpt
            {
                Path = path,
                Symbol = SpanLabel(span),
                Kind = kind,
                StartLine = start,
                EndLine = end,
                OriginalEndLine = span.EndLine,
                Complete = complete,
                Reason = reason,
                Text = sb.ToString().TrimEnd(),
                NameMatched = _nameMatchedPaths.Contains(path)
            });
        }

        static string SpanLabel(CSharpScanner.SymbolSpan span)
        {
            return string.IsNullOrEmpty(span.ContainingType)
                ? span.Kind + " " + span.Name
                : span.ContainingType + "." + span.Name;
        }

        /// <summary>
        /// Priority rank. Files whose NAME matches the question outrank
        /// everything else: they are the subject of the question, so a field
        /// from RoadPath.cs is more useful than a method from an unrelated
        /// *Road*.cs editor script (Phase 4C.1 benchmark Q2 fix).
        /// </summary>
        static int Rank(Excerpt e)
        {
            int baseRank;
            switch (e.Kind)
            {
                case "method": baseRank = 4; break;
                case "fields": baseRank = 3; break;
                case "type-header": baseRank = 2; break;
                case "dependency": baseRank = 1; break;
                default: baseRank = 0; break;
            }
            return baseRank + (e.NameMatched ? 10 : 0);
        }

        static string TruncateToBudget(string text, int maxChars)
        {
            if (text.Length <= maxChars) return text;
            int cut = text.LastIndexOf('\n', Math.Min(maxChars, text.Length - 1));
            if (cut <= 0) cut = maxChars;
            return text.Substring(0, cut).TrimEnd();
        }

        // ---- dependency expansion ----

        static void ExpandDependencies(List<ScriptInput> pool,
            Dictionary<string, CSharpScanner.ScanResult> scans,
            List<Excerpt> excerpts, List<string> keywords, HashSet<string> seen, Report report)
        {
            int expansions = 0;

            // All call-shaped identifiers inside already-included method spans.
            var calls = new List<(string symbol, string sourcePath, string sourceMethod)>();
            foreach (var e in excerpts)
            {
                if (e.Kind != "method" && e.Kind != "dependency") continue;
                if (!scans.TryGetValue(e.Path, out var scan)) continue;
                string[] lines = scan.Lines;
                for (int line = e.StartLine; line <= Math.Min(e.EndLine, lines.Length); line++)
                {
                    foreach (var m in System.Text.RegularExpressions.Regex.Matches(
                        lines[line - 1], @"([A-Za-z_]\w*)\s*\(",
                        System.Text.RegularExpressions.RegexOptions.Compiled))
                    {
                        string sym = ((System.Text.RegularExpressions.Match)m).Groups[1].Value;
                        if (sym == e.Symbol || sym.Length < 4) continue;
                        if (IsBuiltinOrControl(sym)) continue;
                        if (keywords.Contains(sym)) continue;
                        if (!calls.Any(c => c.symbol == sym)) calls.Add((sym, e.Path, e.Symbol));
                    }
                }
            }

            foreach (var call in calls)
            {
                if (expansions >= MaxDependencyExpansions) break;
                if (scriptCountFor(report) >= MaxScripts) break;
                if (excerpts.Any(x => x.Symbol.EndsWith("." + call.symbol, StringComparison.Ordinal))) continue;

                // Find the script that declares this method: prefer pooled
                // scripts already scanned, else one new script from the pool order.
                ScriptInput target = null;
                CSharpScanner.ScanResult targetScan = null;
                foreach (var script in pool)
                {
                    if (scans.TryGetValue(script.Path, out var s))
                    {
                        var span = s.Symbols.FirstOrDefault(x => x.Kind == "method" && x.Name == call.symbol);
                        if (span != null) { target = script; targetScan = s; break; }
                    }
                }

                if (target == null && scriptCountFor(report) < MaxScripts)
                {
                    // One new script is allowed per expansion while under the 8-script cap.
                    foreach (var script in pool)
                    {
                        if (scans.ContainsKey(script.Path)) continue;
                        if (string.IsNullOrEmpty(script.Content)) continue;
                        var s = CSharpScanner.Scan(script.Content);
                        scans[script.Path] = s;
                        var span = s.Symbols.FirstOrDefault(x => x.Kind == "method" && x.Name == call.symbol);
                        if (span != null) { target = script; targetScan = s; break; }
                    }
                }

                if (target == null || targetScan == null) continue;
                var methodSpan = targetScan.Symbols.FirstOrDefault(x => x.Kind == "method" && x.Name == call.symbol);
                if (methodSpan == null) continue;

                int before = excerpts.Count;
                AddExcerpt(target.Path, methodSpan, "dependency",
                    "called by " + call.sourcePath + " " + call.sourceMethod, targetScan, excerpts, seen, report.ScriptsUsed);
                if (excerpts.Count > before) expansions++;
            }
        }

        static int scriptCountFor(Report report) { return report.ScriptsUsed; }

        static bool IsBuiltinOrControl(string name)
        {
            switch (name)
            {
                case "if": case "while": case "for": case "foreach": case "switch": case "return":
                case "using": case "lock": case "catch": case "Debug": case "Mathf": case "Print":
                case "GetHeight": case "SetHeight": case "GetPixel":
                    return true;
                default:
                    return name.Length < 4;
            }
        }
    }
}
