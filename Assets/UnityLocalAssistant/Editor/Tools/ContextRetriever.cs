using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Builds the bounded "project evidence" block that is prepended to user
    /// questions. Phase 4C.1: retrieval is METHOD-LEVEL — candidate scripts are
    /// scored via <see cref="ScriptSearch"/>, then <see cref="MethodRetriever"/>
    /// extracts complete relevant methods, matching fields/properties and
    /// bounded cross-script dependency excerpts through the C#-aware
    /// <see cref="CSharpScanner"/>. Falls back to the original header/focused
    /// excerpts when the scanner finds nothing. Read-only throughout; output
    /// always carries [path:line] references so the model can cite — and be
    /// checked against — real project files.
    /// </summary>
    public static class ContextRetriever
    {
        // Phase 9: mirrors AssistantBudget.CompactDefaults.RetrievalBudgetChars
        // (kept as a literal const because a default parameter value must be a
        // compile-time constant). The live per-turn budget is resolved in
        // AssistantWindow.OnSendClicked and passed in explicitly.
        public const int DefaultBudgetChars = 4500; // Hemat token untuk model 4B dengan tool calling
        public const int MaxFiles = 4;          // legacy fallback cap
        public const int MaxCandidateScripts = MethodRetriever.MaxScripts;   // 8 (spec §5)

        static readonly string[] Stopwords =
        {
            "the", "and", "for", "are", "but", "not", "you", "all", "can", "her", "was", "one",
            "our", "out", "day", "get", "has", "him", "his", "how", "its", "new", "now", "old",
            "see", "two", "way", "who", "did", "why", "what", "where", "when", "which", "does",
            "this", "that", "with", "from", "they", "them", "there", "their", "have", "been",
            "will", "would", "could", "should", "into", "than", "then", "about", "between",
            "explain", "find", "show", "tell", "give", "list", "identify", "analyze", "possible",
            "related", "relationship", "dependencies", "current", "project", "scripts", "script",
            "file", "files", "code", "please", "using", "use", "used", "work", "works", "working",
            "handle", "handles", "control", "controls", "make", "made", "answer", "question"
        };

        // The plugin's own source is not project evidence for game questions:
        // retrieval used to fill the 12,000-char budget with its own files
        // (~3,000+ tokens of ToolExecutor.cs / ToolRegistry.cs at num_ctx 6144).
        // Explicit search/read tools keep working on these paths — only the
        // automatic evidence block filters them out.
        public static readonly string PluginFolder = "Assets/UnityLocalAssistant";

        public static bool IsPluginPath(string assetPath)
        {
            string p = (assetPath ?? string.Empty).Replace('\\', '/');
            return p.StartsWith(PluginFolder + "/", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, PluginFolder, StringComparison.OrdinalIgnoreCase);
        }

        public static List<string> ExtractKeywords(string question)
        {
            var keywords = new List<string>();
            if (string.IsNullOrWhiteSpace(question)) return keywords;

            // Split on non-identifier characters, keep camelCase parts too
            // ("CarController" also yields "Car", "Controller").
            foreach (string token in System.Text.RegularExpressions.Regex.Split(question, "[^A-Za-z_0-9]+"))
            {
                if (token.Length < 3) continue;
                string lower = token.ToLowerInvariant();
                if (Stopwords.Contains(lower)) continue;
                if (!keywords.Contains(token) && !int.TryParse(token, out _)) keywords.Add(token);

                foreach (string part in SplitCamelCase(token))
                {
                    if (part.Length >= 4 && !Stopwords.Contains(part.ToLowerInvariant()) && !keywords.Contains(part))
                        keywords.Add(part);
                }
            }
            return keywords.Take(8).ToList();
        }

        static IEnumerable<string> SplitCamelCase(string token)
        {
            return System.Text.RegularExpressions.Regex
                .Replace(token, "([a-z0-9])([A-Z])", "$1 $2")
                .Split(' ');
        }

        /// <summary>
        /// Builds the evidence block, or null when nothing relevant was found.
        /// </summary>
        public static string BuildEvidence(string question, int budgetChars = DefaultBudgetChars)
        {
            if (string.IsNullOrWhiteSpace(question)) return null;
            if (budgetChars <= 0) budgetChars = DefaultBudgetChars;

            List<string> keywords = ExtractKeywords(question);
            if (keywords.Count == 0) return null;

            var sections = new List<string>();
            int used = 0;

            // Console questions get a live console summary as evidence.
            bool consoleRelated = keywords.Any(k =>
                k.Equals("console", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("error", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("errors", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("warning", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("warnings", StringComparison.OrdinalIgnoreCase));
            if (consoleRelated)
            {
                string consoleError;
                List<ConsoleAnalyzer.ConsoleEntry> entries =
                    ConsoleAnalyzer.ReadEntries(8, true, out consoleError);
                string formatted = entries != null
                    ? ConsoleAnalyzer.FormatForModel(entries)
                    : "console unavailable: " + consoleError;
                string section = "### UNITY CONSOLE (live, read-only)\n" + formatted;
                sections.Add(section);
                used += section.Length;
            }

            int retrievalBudget = Math.Max(0, budgetChars - used);

            // ---- Phase 4C.1: method-level retrieval over scored candidates ----
            var bestPerFile = new Dictionary<string, ScriptSearch.SearchHit>();
            foreach (string keyword in keywords)
            {
                foreach (ScriptSearch.SearchHit hit in ScriptSearch.Search(keyword, 8))
                {
                    if (IsPluginPath(hit.Path)) continue; // keep plugin code out of auto-retrieval
                    if (!bestPerFile.TryGetValue(hit.Path, out var existing) || hit.Score > existing.Score)
                        bestPerFile[hit.Path] = hit;
                }
            }

            // Ranking (Phase 4C.1 fix): a file whose NAME equals a keyword is
            // the subject of the question and must outrank files that merely
            // mention the keyword in their bodies. Without this, "RoadBuilder
            // and RoadPath" retrieved only Editor scripts named *Road* and
            // dropped the two files actually asked about (found by the B.9
            // benchmark: Q2 evidence had no RoadBuilder.cs/RoadPath.cs at all).
            var candidates = bestPerFile.Values
                .OrderByDescending(h => ExactNameMatch(h.Path, keywords) ? 1 : 0)
                .ThenByDescending(h => h.Score)
                .ThenBy(h => h.Path, StringComparer.OrdinalIgnoreCase)
                .Take(MaxCandidateScripts)
                .ToList();

            var scripts = new List<MethodRetriever.ScriptInput>();
            foreach (var hit in candidates)
            {
                string content = ReadScriptForRetrieval(hit.Path, out _);
                if (content == null) continue;
                scripts.Add(new MethodRetriever.ScriptInput { Path = hit.Path, Content = content });
            }

            string methodEvidence = scripts.Count > 0
                ? MethodRetriever.BuildFromScripts(scripts, keywords, retrievalBudget, out var report)
                : null;

            if (methodEvidence != null)
            {
                sections.Add(methodEvidence);
                used += methodEvidence.Length;
            }
            else
            {
                // ---- fallback: legacy header/focused excerpts ----
                foreach (var hit in candidates.Take(MaxFiles))
                {
                    if (used >= budgetChars) break;

                    string excerpt = BuildExcerpt(hit, keywords, out string error);
                    if (excerpt == null) continue;

                    if (used + excerpt.Length > budgetChars)
                        excerpt = excerpt.Substring(0, Math.Max(0, budgetChars - used)) + "\n[…budget cut]";
                    sections.Add(excerpt);
                    used += excerpt.Length;
                }
            }

            if (sections.Count == 0) return null;

            var sb = new StringBuilder();
            sb.AppendLine("PROJECT EVIDENCE (retrieved from EastJavaRacing by read-only tools — cite as [Assets/path.cs:LINE]):");
            foreach (string section in sections)
            {
                sb.AppendLine(section);
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>True when the file's base name exactly matches a question keyword.</summary>
        static bool ExactNameMatch(string assetPath, List<string> keywords)
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(assetPath);
            if (string.IsNullOrEmpty(name)) return false;
            foreach (string k in keywords)
            {
                if (string.Equals(name, k, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// Reads a candidate script for retrieval under the same guards the
        /// read-only tools use: project-relative Assets path, exclusion list,
        /// size cap. Never throws.
        /// </summary>
        static string ReadScriptForRetrieval(string assetPath, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(assetPath) ||
                    !assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
                    ProjectExplorer.IsExcluded(assetPath))
                {
                    error = "path outside the retrieval allow-list";
                    return null;
                }
                string fullPath = System.IO.Path.GetFullPath(assetPath);
                if (!System.IO.File.Exists(fullPath)) { error = "file not found"; return null; }
                if (new System.IO.FileInfo(fullPath).Length > 400_000) { error = "file too large"; return null; }
                return System.IO.File.ReadAllText(fullPath);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        static string BuildExcerpt(ScriptSearch.SearchHit hit, List<string> keywords, out string error)
        {
            error = null;
            if (hit.Kind == "file" || hit.Line <= 0)
            {
                // Header excerpt: signatures usually live at the top of a script.
                return ScriptReader.ReadWithLineNumbers(hit.Path, 1, 40, out _, out error);
            }

            // Focused excerpt around the best matching symbol.
            int start = Math.Max(1, hit.Line - 6);
            return ScriptReader.ReadWithLineNumbers(hit.Path, start, 32, out _, out error);
        }
    }
}
