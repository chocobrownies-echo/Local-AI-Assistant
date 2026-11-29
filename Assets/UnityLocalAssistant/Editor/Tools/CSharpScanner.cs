using System;
using System.Collections.Generic;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Lightweight C#-aware scanner that maps class/method/property/field
    /// declarations to exact line spans. Built for retrieval (Phase 4C.1):
    /// it must know where a method STARTS and ENDS, so brace matching runs
    /// through a character state machine that correctly skips braces inside
    /// string literals (regular, verbatim, interpolated), char literals and
    /// comments — a naive brace counter would end a method in the middle of
    /// a "// }" comment or a "}" string literal.
    ///
    /// Deliberately NOT a full parser: member detection is modifier-anchored
    /// line regexes (same convention ScriptSearch uses) combined with the
    /// state machine, which also makes multiline signatures, expression-bodied
    /// members, nested types (CamPreset-style) and fields-with-initializers
    /// resolve correctly. IsComplete=false reports malformed sources (EOF
    /// before a member closes). Pure in-memory computation — no IO.
    /// </summary>
    public static class CSharpScanner
    {
        public sealed class SymbolSpan
        {
            public string Kind;            // class|struct|interface|enum|method|property|field
            public string Name;
            public string ContainingType;  // innermost enclosing type name ("" at top level)
            public int StartLine;          // 1-based, declaration line
            public int EndLine;            // 1-based, inclusive; == StartLine for single-line members
            public bool Complete;          // false when EOF hit before the member closed
            public string Signature;       // trimmed declaration line
            internal int BodyDepth;        // code-brace depth the member lives at (end condition)
            internal bool OwnBodyOpened;   // the member's own '{' was processed
        }

        public sealed class ScanResult
        {
            public string[] Lines;
            public int LineCount;
            public List<SymbolSpan> Symbols = new List<SymbolSpan>();
            public bool SourceComplete = true; // false when a member was left open at EOF
        }

        static readonly System.Text.RegularExpressions.Regex TypeRegex =
            new System.Text.RegularExpressions.Regex(
                @"^\s*(?:public|private|protected|internal|static|abstract|sealed|partial|new|\s)*\b(class|struct|interface|enum)\s+([A-Za-z_]\w*)",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        // Modifier-anchored member patterns + a type-keyword pattern for the
        // (rare) modifier-less methods. Order matters: first match on a line wins.
        static readonly System.Text.RegularExpressions.Regex[] MemberRegexes =
        {
            new System.Text.RegularExpressions.Regex(
                @"^\s*(?:public|private|protected|internal|static|virtual|override|abstract|sealed|async|extern|unsafe|partial|new)\b[^;{()=]*?\b([A-Za-z_]\w*)\s*\(",
                System.Text.RegularExpressions.RegexOptions.Compiled),                                    // method
            new System.Text.RegularExpressions.Regex(
                @"^\s*(?:public|private|protected|internal|static|virtual|override|abstract|sealed|async|unsafe|new)\b[^;{()=]*?\b([A-Za-z_]\w*)\s*(=>|\{)",
                System.Text.RegularExpressions.RegexOptions.Compiled),                                    // property / indexer-ish
            new System.Text.RegularExpressions.Regex(
                @"^\s*(?:public|private|protected|internal|static|const|readonly|new|volatile)\b[\w<>\[\],\.\s\?]*?\s([A-Za-z_]\w*)\s*(=|;)",
                System.Text.RegularExpressions.RegexOptions.Compiled),                                    // field
            new System.Text.RegularExpressions.Regex(
                @"^\s*(?:void|bool|byte|int|uint|long|float|double|string|Vector2|Vector3|Quaternion|Transform|GameObject|IEnumerator)\s+([A-Za-z_]\w*)\s*\(",
                System.Text.RegularExpressions.RegexOptions.Compiled)                                     // modifier-less method
        };

        public static ScanResult Scan(string source)
        {
            string[] lines = (source ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            var result = new ScanResult { Lines = lines, LineCount = lines.Length };

            // Character state machine state (survives across lines).
            int depth = 0, parenDepth = 0;
            bool inLineComment = false, inBlockComment = false, inString = false, inVerbatim = false, inChar = false;
            bool escaped = false;
            var openBraces = new Stack<int>();   // code-brace depth BEFORE each open '{'
            var open = new List<SymbolSpan>();   // members whose end has not been found

            for (int li = 0; li < lines.Length; li++)
            {
                int lineNo = li + 1;
                string line = lines[li];
                bool lineStartsInCode = !inLineComment && !inBlockComment && !inString && !inVerbatim && !inChar;

                // ---- member/type detection on code lines ----
                if (lineStartsInCode && line.TrimStart().Length > 0)
                {
                    var typeMatch = TypeRegex.Match(line);
                    if (typeMatch.Success && TypeRegexIsNotConstraint(typeMatch))
                    {
                        var span = new SymbolSpan
                        {
                            Kind = typeMatch.Groups[1].Value,
                            Name = typeMatch.Groups[2].Value,
                            StartLine = lineNo,
                            BodyDepth = depth,
                            Signature = Trim(line)
                        };
                        result.Symbols.Add(span);
                        open.Add(span);
                    }
                    else if (depth >= 1)
                    {
                        var span = MatchMember(line, lineNo, depth);
                        if (span != null)
                        {
                            result.Symbols.Add(span);
                            open.Add(span);
                        }
                    }
                }

                // ---- character scan: state transitions + end resolution ----
                for (int i = 0; i < line.Length; i++)
                {
                    char c = line[i];
                    char next = i + 1 < line.Length ? line[i + 1] : '\0';

                    if (inLineComment) break;
                    if (inBlockComment) { if (c == '*' && next == '/') { inBlockComment = false; i++; } continue; }
                    if (inString)
                    {
                        if (escaped) { escaped = false; continue; }
                        if (c == '\\' && !inVerbatim) { escaped = true; continue; }
                        if (inVerbatim && c == '"' && next == '"') { i++; continue; }
                        if (c == '"') inString = false;
                        continue;
                    }
                    if (inChar)
                    {
                        if (escaped) { escaped = false; continue; }
                        if (c == '\\') { escaped = true; continue; }
                        if (c == '\'') inChar = false;
                        continue;
                    }

                    if (c == '/' && next == '/') { inLineComment = true; break; }
                    if (c == '/' && next == '*') { inBlockComment = true; i++; continue; }
                    if (c == '"') { inString = true; inVerbatim = i > 0 && line[i - 1] == '@'; escaped = false; continue; }
                    if (c == '\'') { inChar = true; escaped = false; continue; }

                    if (c == '(') { parenDepth++; continue; }
                    if (c == ')') { if (parenDepth > 0) parenDepth--; continue; }
                    if (c == '{')
                    {
                        // The innermost open member living at this depth gets
                        // its body opened by this brace (field initializers
                        // included — their span then ends at the initializer's
                        // closing brace, which is on the '};' line).
                        for (int k = open.Count - 1; k >= 0; k--)
                        {
                            if (open[k].BodyDepth == depth && !open[k].OwnBodyOpened)
                            {
                                open[k].OwnBodyOpened = true;
                                break;
                            }
                        }
                        openBraces.Push(depth);
                        depth++;
                        continue;
                    }
                    if (c == '}')
                    {
                        int bodyDepth = openBraces.Count > 0 ? openBraces.Pop() : 0;
                        depth = bodyDepth;
                        CloseMembers(open, m => m.BodyDepth == bodyDepth && m.OwnBodyOpened, lineNo);
                        continue;
                    }
                    if (c == ';' && parenDepth == 0)
                    {
                        // Ends field / arrow-bodied members that never opened a
                        // body brace at their own level.
                        CloseMembers(open, m => m.BodyDepth == depth && !m.OwnBodyOpened, lineNo);
                        continue;
                    }
                }
                if (inLineComment) inLineComment = false; // line comments end at the newline
            }

            // Anything still open ran to EOF: span to the last line, incomplete.
            foreach (var s in open)
            {
                s.EndLine = lines.Length;
                s.Complete = false;
                result.SourceComplete = false;
            }

            AssignContainingTypes(result);
            return result;
        }

        /// <summary>Closes the innermost matching open members at this line.</summary>
        static void CloseMembers(List<SymbolSpan> open, Predicate<SymbolSpan> match, int lineNo)
        {
            for (int i = open.Count - 1; i >= 0; i--)
            {
                var s = open[i];
                if (!match(s)) continue;
                s.EndLine = lineNo;
                s.Complete = true;
                open.RemoveAt(i);
            }
        }

        static SymbolSpan MatchMember(string line, int lineNo, int depth)
        {
            foreach (var rx in MemberRegexes)
            {
                var m = rx.Match(line);
                if (!m.Success) continue;
                string name = m.Groups[1].Value;
                if (IsControlKeyword(name)) continue;

                bool hasParen = line.Contains("(");
                bool hasBrace = line.Contains("{");
                int parenIdx = line.IndexOf('(');
                int braceIdx = line.IndexOf('{');
                int arrowIdx = line.IndexOf("=>", StringComparison.Ordinal);
                string kind;
                if (hasParen && (!hasBrace || parenIdx < braceIdx) && (arrowIdx < 0 || parenIdx < arrowIdx))
                    kind = "method";                        // name(params) … { }  or  … => expr
                else if (arrowIdx >= 0 || hasBrace)
                    kind = "property";                      // Name => …  /  Name { get; set; }
                else
                    kind = "field";

                return new SymbolSpan
                {
                    Kind = kind,
                    Name = name,
                    StartLine = lineNo,
                    BodyDepth = depth,
                    Signature = Trim(line)
                };
            }
            return null;
        }

        static bool IsControlKeyword(string name)
        {
            switch (name)
            {
                case "get":
                case "set":
                case "while":
                case "for":
                case "foreach":
                case "if":
                case "switch":
                case "using":
                case "lock":
                case "catch":
                case "return":
                case "new":
                    return true;
                default:
                    return false;
            }
        }

        // "where T : class" constraint lines after generics can resemble type
        // declarations; require the keyword to be followed by an identifier and
        // not be part of a constraint clause on the previous line — the simple
        // shape check here covers the common false positive.
        static bool TypeRegexIsNotConstraint(System.Text.RegularExpressions.Match m)
        {
            return m.Groups[2].Value != "where";
        }

        static void AssignContainingTypes(ScanResult result)
        {
            var types = result.Symbols.FindAll(
                s => s.Kind == "class" || s.Kind == "struct" || s.Kind == "interface" || s.Kind == "enum");
            foreach (var sym in result.Symbols)
            {
                sym.ContainingType = string.Empty;
                foreach (var t in types)
                {
                    if (ReferenceEquals(t, sym)) continue;
                    if (t.StartLine <= sym.StartLine && sym.StartLine <= t.EndLine)
                    {
                        // Prefer the innermost (smallest span) enclosing type.
                        if (sym.ContainingType.Length == 0 ||
                            (t.EndLine - t.StartLine) < EnclosingSpanOf(types, sym.ContainingType, sym.StartLine))
                            sym.ContainingType = t.Name;
                    }
                }
            }
        }

        static int EnclosingSpanOf(List<SymbolSpan> types, string typeName, int nearLine)
        {
            int best = int.MaxValue;
            foreach (var t in types)
            {
                if (t.Name == typeName && t.StartLine <= nearLine)
                    best = Math.Min(best, t.EndLine - t.StartLine);
            }
            return best == int.MaxValue ? 0 : best;
        }

        static string Trim(string line)
        {
            string t = (line ?? string.Empty).Trim();
            return t.Length > 160 ? t.Substring(0, 160) + "…" : t;
        }
    }
}
