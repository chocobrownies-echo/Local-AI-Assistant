using System.Collections.Generic;
using System.Text;
using UnityEngine.UIElements;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Lightweight markdown renderer for the assistant chat. Local models
    /// habitually answer in markdown (headings, bold, code, tables); this
    /// renders that into UI Toolkit elements so a reply reads like a proper
    /// chat message instead of a wall of raw asterisks and pipes.
    ///
    /// Supported: #/##/### headings, **bold**, `inline code`, ``` fenced
    /// code blocks (language tag shown), - / * bullet lists, | pipe tables,
    /// and plain paragraph lines. No external dependency.
    /// </summary>
    public static class AssistantMarkdown
    {
        /// <summary>
        /// Appends the rendered markdown to <paramref name="container"/>.
        /// The container is NOT cleared — callers manage its lifetime (the
        /// streaming path clears a private live element before re-rendering).
        /// </summary>
        public static void RenderInto(VisualElement container, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = text.Split('\n');

            int i = 0;
            while (i < lines.Length)
            {
                string line = lines[i];
                string trimmed = line.TrimStart();

                // Fenced code block (```lang ... ```).
                if (trimmed.StartsWith("```", System.StringComparison.Ordinal))
                {
                    i = AppendCodeBlock(container, lines, i, trimmed.Substring(3).Trim());
                    continue;
                }

                if (trimmed.Length == 0) { i++; continue; }

                // Pipe table: consume the whole run of | lines at once.
                if (trimmed.StartsWith("|", System.StringComparison.Ordinal))
                {
                    i = AppendTable(container, lines, i);
                    continue;
                }

                // Headings (limit to h3; deeper hashes are odd in chat).
                int hash = 0;
                while (hash < trimmed.Length && hash <= 3 && trimmed[hash] == '#') hash++;
                if (hash > 0 && hash < trimmed.Length && trimmed[hash] == ' ')
                {
                    var h = new Label(StripMarks(trimmed.Substring(hash + 1).Trim()));
                    h.AddToClassList("md-h" + hash);
                    container.Add(h);
                    i++;
                    continue;
                }

                // Bullet list item.
                if (trimmed.StartsWith("- ", System.StringComparison.Ordinal) ||
                    trimmed.StartsWith("* ", System.StringComparison.Ordinal) ||
                    trimmed.StartsWith("• ", System.StringComparison.Ordinal))
                {
                    var li = new VisualElement();
                    li.AddToClassList("md-li");
                    var bullet = new Label("•");
                    bullet.AddToClassList("md-seg");
                    li.Add(bullet);
                    AppendInline(li, " " + trimmed.Substring(2));
                    container.Add(li);
                    i++;
                    continue;
                }

                // Plain paragraph line: inline-segmented so `code` and **bold**
                // get their own styled labels.
                var p = new VisualElement();
                p.AddToClassList("md-p");
                AppendInline(p, line.TrimEnd());
                container.Add(p);
                i++;
            }
        }

        /// <summary>
        /// Splits <paramref name="text"/> into styled inline segments
        /// (plain / bold / inline-code) and appends them to <paramref name="parent"/>.
        /// </summary>
        private static void AppendInline(VisualElement parent, string text)
        {
            var plain = new StringBuilder();
            void Flush()
            {
                if (plain.Length == 0) return;
                var l = new Label(plain.ToString());
                l.AddToClassList("md-seg");
                parent.Add(l);
                plain.Clear();
            }

            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];

                if (c == '`')
                {
                    int end = text.IndexOf('`', i + 1);
                    if (end > i)
                    {
                        Flush();
                        var code = new Label(text.Substring(i + 1, end - i - 1));
                        code.AddToClassList("md-code");
                        parent.Add(code);
                        i = end + 1;
                        continue;
                    }
                }

                if (c == '*' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    int end = text.IndexOf("**", i + 2, System.StringComparison.Ordinal);
                    if (end > i + 1)
                    {
                        Flush();
                        var b = new Label(text.Substring(i + 2, end - i - 2));
                        b.AddToClassList("md-seg");
                        b.AddToClassList("md-bold");
                        parent.Add(b);
                        i = end + 2;
                        continue;
                    }
                }

                plain.Append(c);
                i++;
            }
            Flush();
        }

        /// <summary>Collects lines until the closing fence; returns the next index to read.</summary>
        private static int AppendCodeBlock(VisualElement container, string[] lines, int i, string lang)
        {
            var block = new VisualElement();
            block.AddToClassList("md-codeblock");
            if (!string.IsNullOrEmpty(lang))
            {
                var tag = new Label(lang);
                tag.AddToClassList("md-codelang");
                block.Add(tag);
            }

            var body = new StringBuilder();
            int j = i + 1;
            for (; j < lines.Length; j++)
            {
                if (lines[j].TrimStart().StartsWith("```", System.StringComparison.Ordinal)) break;
                body.Append(lines[j]);
                if (j + 1 < lines.Length) body.Append('\n');
            }

            var label = new Label(body.Length > 0 ? body.ToString() : string.Empty);
            label.AddToClassList("md-codeblock-text");
            block.Add(label);
            container.Add(block);
            return j < lines.Length ? j + 1 : j;
        }

        /// <summary>Collects the run of | lines starting at i and builds a table element.</summary>
        private static int AppendTable(VisualElement container, string[] lines, int i)
        {
            var rows = new List<string>();
            int j = i;
            for (; j < lines.Length; j++)
            {
                if (!lines[j].TrimStart().StartsWith("|", System.StringComparison.Ordinal)) break;
                rows.Add(lines[j]);
            }

            var table = new VisualElement();
            table.AddToClassList("md-table");
            int rowIdx = 0;
            foreach (string row in rows)
            {
                if (IsSeparatorRow(row)) continue; // | --- | :--- | alignment line
                var rowEl = new VisualElement();
                rowEl.AddToClassList("md-table-row");
                foreach (string rawCell in SplitRow(row))
                {
                    var cellEl = new VisualElement();
                    cellEl.AddToClassList("md-cell");
                    if (rowIdx == 0) cellEl.AddToClassList("md-cell-head");
                    // Inline **bold** / `code` markup inside cells (local models
                    // bold headers and stats heavily); plain text as fallback.
                    string cellText = rawCell.Trim();
                    if (cellText.IndexOf("**", System.StringComparison.Ordinal) >= 0 ||
                        cellText.IndexOf('`') >= 0)
                    {
                        AppendInline(cellEl, cellText);
                    }
                    else
                    {
                        var label = new Label(cellText);
                        label.AddToClassList("md-cell-text");
                        cellEl.Add(label);
                    }
                    rowEl.Add(cellEl);
                }
                table.Add(rowEl);
                rowIdx++;
            }

            if (table.childCount > 0) container.Add(table);
            return j;
        }

        private static bool IsSeparatorRow(string row)
        {
            string trimmed = row.Trim().Trim('|');
            if (trimmed.IndexOf('-') < 0) return false;
            foreach (char c in trimmed)
            {
                if (c != '-' && c != ':' && c != ' ') return false;
            }
            return true;
        }

        private static IEnumerable<string> SplitRow(string row)
        {
            string t = row.Trim();
            if (t.StartsWith("|", System.StringComparison.Ordinal)) t = t.Substring(1);
            if (t.EndsWith("|", System.StringComparison.Ordinal)) t = t.Substring(0, t.Length - 1);
            return t.Split('|');
        }

        private static string StripMarks(string text)
        {
            return text.Replace("**", string.Empty).Replace("`", string.Empty);
        }
    }
}
