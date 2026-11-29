using System.IO;
using System.Text;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Read-only C# source reader with line numbers and bounded output, so a
    /// single tool call can never flood the model context with a huge file.
    /// </summary>
    public static class ScriptReader
    {
        public const int DefaultMaxLines = 120;
        public const int HardMaxLines = 400;

        /// <summary>
        /// Reads [startLine, startLine+maxLines) of a project script,
        /// prefixing every line as "   N→ source". startLine is 1-based.
        /// </summary>
        public static string ReadWithLineNumbers(string assetPath, int startLine, int maxLines,
            out int totalLines, out string error)
        {
            totalLines = 0;
            error = null;
            startLine = startLine < 1 ? 1 : startLine;
            maxLines = maxLines <= 0 ? DefaultMaxLines : System.Math.Min(maxLines, HardMaxLines);

            string fullPath = Path.GetFullPath(assetPath);
            if (!File.Exists(fullPath))
            {
                error = "file not found: " + assetPath;
                return null;
            }
            if (new FileInfo(fullPath).Length > 1_500_000)
            {
                error = "file too large to read in one call (" + assetPath + ")";
                return null;
            }

            var sb = new StringBuilder();
            int firstRead = -1, lastRead = -1;
            try
            {
                int lineNo = 0;
                foreach (string raw in File.ReadLines(fullPath))
                {
                    lineNo++;
                    if (lineNo >= startLine && lineNo < startLine + maxLines)
                    {
                        if (firstRead < 0) firstRead = lineNo;
                        lastRead = lineNo;
                        sb.Append(lineNo.ToString()).Append("→ ").AppendLine(raw);
                    }
                    // The scan always runs to the end: totalLines is what lets the
                    // model know whether more of the file remains to be read.
                }
                totalLines = lineNo;
            }
            catch (System.Exception ex)
            {
                error = ex.Message;
                return null;
            }

            if (firstRead < 0)
            {
                error = "start_line " + startLine + " is past the end of the file (" + totalLines + " lines)";
                return null;
            }

            string header = string.Format("{0} — lines {1}-{2} of {3}", assetPath, firstRead, lastRead, totalLines);
            string footer = lastRead < totalLines
                ? "\n(truncated — read again with start_line " + (lastRead + 1) + " for more)"
                : "\n(end of file)";
            return header + "\n" + sb.ToString() + footer;
        }
    }
}
