using System;
using System.IO;
using System.Text;
using UnityEngine;
using UnityLocalAssistant.Editor.Context;

namespace UnityLocalAssistant.Editor.Tools
{
    public static class ToolExecutor
    {
        private const int MAX_LINES_PER_READ = 150; // Pengaman agar Qwen tidak menyedot terlalu banyak token

        public static string ExecuteGetScriptOutline(string relativePath)
        {
            string fullPath = ResolveAssetPath(relativePath);
            if (!File.Exists(fullPath))
                return $"Error: File not found at '{relativePath}'.";

            try
            {
                string sourceCode = File.ReadAllText(fullPath);
                // Panggil ScriptOutlineParser yang telah Anda buat di fase sebelumnya
                string outline = ScriptOutlineParser.ParseOutline(sourceCode, relativePath);
                return string.IsNullOrWhiteSpace(outline)
                    ? "Outline empty. Use script_read from line 1 to 100."
                    : outline;
            }
            catch (Exception ex)
            {
                return $"Error parsing outline: {ex.Message}";
            }
        }

        public static string ExecuteReadCodeRange(string relativePath, int startLine, int endLine)
        {
            string fullPath = ResolveAssetPath(relativePath);
            if (!File.Exists(fullPath))
                return $"Error: File not found at '{relativePath}'.";

            try
            {
                string[] allLines = File.ReadAllLines(fullPath);
                int totalLines = allLines.Length;

                // Normalisasi dan sanitasi input dari model 4B
                int safeStart = Mathf.Clamp(startLine, 1, Mathf.Max(1, totalLines));
                int requestedEnd = Mathf.Clamp(endLine, safeStart, totalLines);

                // Paksa batas maksimum baris agar context window tidak meluap
                bool wasTruncated = false;
                if ((requestedEnd - safeStart + 1) > MAX_LINES_PER_READ)
                {
                    requestedEnd = safeStart + MAX_LINES_PER_READ - 1;
                    wasTruncated = true;
                }

                StringBuilder sb = new StringBuilder();
                sb.AppendLine($"// File: {relativePath} (Lines {safeStart}-{requestedEnd} of {totalLines})");

                for (int i = safeStart - 1; i < requestedEnd; i++)
                {
                    sb.AppendLine($"{i + 1}: {allLines[i]}");
                }

                if (wasTruncated)
                {
                        sb.AppendLine($"// [Truncated at {MAX_LINES_PER_READ} lines. Call script_read again if you need lines {requestedEnd + 1}-{totalLines}.]");
                }

                return sb.ToString();
            }
            catch (Exception ex)
            {
                return $"Error reading file range: {ex.Message}";
            }
        }

        private static string ResolveAssetPath(string relativePath)
        {
            string cleanPath = relativePath.Replace("\\", "/").TrimStart('/');
            if (cleanPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                cleanPath = cleanPath.Substring("Assets/".Length);
            }
            return Path.Combine(Application.dataPath, cleanPath);
        }
    }
}