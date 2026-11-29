using System;
using System.Collections.Generic;
using System.Text;

namespace UnityLocalAssistant
{
    public enum DiffKind
    {
        Unchanged,
        Added,
        Removed
    }

    public sealed class DiffLine
    {
        public DiffKind Kind;
        public string Text;
        public int OriginalLine;   // 1-based, 0 when not applicable
        public int ProposedLine;   // 1-based, 0 when not applicable
    }

    /// <summary>
    /// Bounded LCS-based line diff for proposal previews. Files beyond the
    /// LCS budget fall back to a stats-only summary rather than allocating an
    /// unbounded table. Pure computation — no IO.
    /// </summary>
    public static class DiffPreview
    {
        public const int MaxLcsLines = 1500;                 // per side
        public const long MaxLcsProduct = 4_000_000;         // n*m budget
        public const int MaxEmittedLines = 300;              // output cap
        public const int ContextLines = 2;                   // context around hunks

        public static List<DiffLine> Compute(string original, string proposed, out bool truncated, out string error)
        {
            truncated = false;
            error = null;

            string[] a = SplitLines(original);
            string[] b = SplitLines(proposed);

            if (a.Length > MaxLcsLines || b.Length > MaxLcsLines || (long)a.Length * b.Length > MaxLcsProduct)
            {
                truncated = true;
                return null;
            }

            // LCS length table.
            int n = a.Length, m = b.Length;
            int[,] lcs = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
            {
                for (int j = m - 1; j >= 0; j--)
                {
                    lcs[i, j] = string.Equals(a[i], b[j], StringComparison.Ordinal)
                        ? lcs[i + 1, j + 1] + 1
                        : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
                }
            }

            var diff = new List<DiffLine>(Math.Max(n, m));
            int oi = 0, pi = 0;
            while (oi < n && pi < m)
            {
                if (string.Equals(a[oi], b[pi], StringComparison.Ordinal))
                {
                    diff.Add(new DiffLine { Kind = DiffKind.Unchanged, Text = a[oi], OriginalLine = oi + 1, ProposedLine = pi + 1 });
                    oi++; pi++;
                }
                else if (lcs[oi + 1, pi] >= lcs[oi, pi + 1])
                {
                    diff.Add(new DiffLine { Kind = DiffKind.Removed, Text = a[oi], OriginalLine = oi + 1, ProposedLine = 0 });
                    oi++;
                }
                else
                {
                    diff.Add(new DiffLine { Kind = DiffKind.Added, Text = b[pi], OriginalLine = 0, ProposedLine = pi + 1 });
                    pi++;
                }
            }
            for (; oi < n; oi++)
                diff.Add(new DiffLine { Kind = DiffKind.Removed, Text = a[oi], OriginalLine = oi + 1, ProposedLine = 0 });
            for (; pi < m; pi++)
                diff.Add(new DiffLine { Kind = DiffKind.Added, Text = b[pi], OriginalLine = 0, ProposedLine = pi + 1 });

            return diff;
        }

        /// <summary>
        /// Formats the diff as "+/−" hunks with a little context, bounded by
        /// <see cref="MaxEmittedLines"/>, and reports the added/removed counts.
        /// </summary>
        public static string FormatBounded(List<DiffLine> diff, out int added, out int removed)
        {
            added = 0;
            removed = 0;
            if (diff == null || diff.Count == 0) return "(no differences)";

            foreach (var line in diff)
            {
                if (line.Kind == DiffKind.Added) added++;
                else if (line.Kind == DiffKind.Removed) removed++;
            }

            var sb = new StringBuilder();
            int emitted = 0;
            bool skipping = false;
            for (int i = 0; i < diff.Count; i++)
            {
                bool changed = diff[i].Kind != DiffKind.Unchanged;
                bool nearChange = false;
                if (!changed)
                {
                    for (int j = Math.Max(0, i - ContextLines); j <= Math.Min(diff.Count - 1, i + ContextLines); j++)
                    {
                        if (diff[j].Kind != DiffKind.Unchanged) { nearChange = true; break; }
                    }
                }

                if (!changed && !nearChange)
                {
                    if (!skipping)
                    {
                        sb.AppendLine("    ⋯");
                        skipping = true;
                        emitted++;
                    }
                    continue;
                }
                skipping = false;

                if (emitted >= MaxEmittedLines)
                {
                    sb.AppendLine("    ⋯ (diff truncated at " + MaxEmittedLines + " lines)");
                    break;
                }

                string prefix = diff[i].Kind == DiffKind.Added ? "+ " : diff[i].Kind == DiffKind.Removed ? "- " : "  ";
                sb.AppendLine(prefix + diff[i].Text);
                emitted++;
            }

            return sb.ToString().TrimEnd();
        }

        private static string[] SplitLines(string text)
        {
            if (string.IsNullOrEmpty(text)) return Array.Empty<string>();
            return text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        }
    }
}
