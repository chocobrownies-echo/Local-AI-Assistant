using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace UnityLocalAssistant.Tools
{
    public static class MethodRetrievalTools
    {
        /// <summary>
        /// Membaca isi tubuh metode secara utuh berdasarkan nama metode.
        /// Cocok untuk LLM lokal agar tidak salah menghitung start_line dan end_line.
        /// </summary>
        public static string ReadMethodBody(string filePath, string methodName)
        {
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(methodName))
                return "Error: Parameter 'file_path' dan 'method_name' wajib diisi.";

            string fullPath = ResolveAssetPath(filePath);
            if (!File.Exists(fullPath))
                return $"Error: File tidak ditemukan di '{filePath}'.";

            string[] lines = File.ReadAllLines(fullPath);

            // Mendukung input "MethodName" atau "ClassName.MethodName"
            string targetMethod = methodName.Contains(".")
                ? methodName.Split('.').Last().Trim()
                : methodName.Trim();

            // Pola regex untuk mendeteksi deklarasi metode C# (mengabaikan pemanggilan fungsi)
            // Mencocokkan modifier opsional, return type, nama metode, dan kurung buka parameter
            string pattern = $@"^\s*(?:public|private|protected|internal|static|virtual|override|async|sealed|new|\s)*[\w<>\[\],\s\?]+\s+{Regex.Escape(targetMethod)}\s*(?:<[^>]+>)?\s*\(";
            Regex methodRegex = new Regex(pattern);

            int startLineIndex = -1;

            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.StartsWith("//") || trimmed.StartsWith("/*"))
                    continue;

                if (methodRegex.IsMatch(lines[i]))
                {
                    startLineIndex = i;
                    break;
                }
            }

            if (startLineIndex == -1)
                return $"Error: Metode '{targetMethod}' tidak ditemukan di '{filePath}'. Gunakan script_outline untuk melihat daftar metode yang tersedia.";

            // Lacak kurung kurawal { } untuk menemukan akhir metode
            int braceCount = 0;
            bool foundOpeningBrace = false;
            int endLineIndex = startLineIndex;

            for (int i = startLineIndex; i < lines.Length; i++)
            {
                string line = StripStringsAndComments(lines[i]);

                foreach (char c in line)
                {
                    if (c == '{')
                    {
                        braceCount++;
                        foundOpeningBrace = true;
                    }
                    else if (c == '}')
                    {
                        braceCount--;
                    }
                }

                endLineIndex = i;

                // Mendukung expression-bodied member (contoh: public int GetVal() => _val;)
                if (!foundOpeningBrace && line.Contains("=>") && line.EndsWith(";"))
                {
                    break;
                }

                if (foundOpeningBrace && braceCount == 0)
                {
                    break;
                }
            }

            // Mundur sedikit jika ada atribut [SerializeField] / [ContextMenu] atau summary tepat di atas metode
            int headerStartIndex = startLineIndex;
            while (headerStartIndex > 0)
            {
                string prevLine = lines[headerStartIndex - 1].Trim();
                if (prevLine.StartsWith("[") || prevLine.StartsWith("///"))
                    headerStartIndex--;
                else
                    break;
            }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"// File: {filePath} | Method: {targetMethod} (Lines {headerStartIndex + 1}-{endLineIndex + 1})");

            for (int i = headerStartIndex; i <= endLineIndex; i++)
            {
                sb.AppendLine($"{i + 1,4}: {lines[i]}");
            }

            return sb.ToString();
        }

        private static string ResolveAssetPath(string filePath)
        {
            string normalized = filePath.Replace("\\", "/");
            if (Path.IsPathRooted(normalized))
                return normalized;

            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            return Path.Combine(projectRoot, normalized);
        }

        /// <summary>
        /// Menghapus literal string dan komentar satu baris agar penghitungan kurung kurawal akurat.
        /// </summary>
        private static string StripStringsAndComments(string line)
        {
            // Hapus komentar //
            int commentIdx = line.IndexOf("//", StringComparison.Ordinal);
            if (commentIdx >= 0)
                line = line.Substring(0, commentIdx);

            // Hapus isi string "..." agar karakter '{' atau '}' di dalam string tidak ikut dihitung
            return Regex.Replace(line, "\"(?:\\\\.|[^\"\\\\])*\"", "\"\"");
        }
    }
}