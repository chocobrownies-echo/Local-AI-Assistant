// Assets/UnityLocalAssistant/Editor/Context/ScriptOutlineParser.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace UnityLocalAssistant.Editor.Context
{
    public enum SymbolKind
    {
        Namespace,
        Class,
        Struct,
        Interface,
        Enum,
        Method,
        Property,
        Field
    }

    public class CodeSymbolInfo
    {
        public string Name;
        public string Signature;
        public SymbolKind Kind;
        public int StartLine;     // 1-based (termasuk atribut/XML doc di atasnya jika ada)
        public int BodyStartLine; // Baris kurung kurawal pembuka '{'
        public int EndLine;       // 1-based baris kurung kurawal penutup '}'
        public string ParentName;
    }

    public class ScriptOutlineResult
    {
        public string FilePath { get; set; }
        public string ClassName { get; set; }
        public List<CodeSymbolInfo> Symbols { get; set; } = new List<CodeSymbolInfo>();

        public string ToTokenEfficientString()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"File: {FilePath}");

            foreach (var sym in Symbols)
            {
                string parentPrefix = string.IsNullOrEmpty(sym.ParentName) ? "" : $"{sym.ParentName}.";
                sb.AppendLine($"- [{sym.Kind}] {parentPrefix}{sym.Signature} (Lines {sym.StartLine}-{sym.EndLine}, BodyStart: {sym.BodyStartLine})");
            }

            return sb.ToString().TrimEnd();
        }
    }

    public static class ScriptOutlineParser
    {
        private static readonly Regex TypeRegex = new Regex(
            @"^\s*(?:public|private|protected|internal|abstract|sealed|static|partial|\s)*\b(class|struct|interface|enum)\s+([A-Za-z_][A-Za-z0-9_]*)",
            RegexOptions.Compiled);

        private static readonly Regex MethodRegex = new Regex(
            @"^\s*(?:public|private|protected|internal|static|virtual|override|abstract|async|sealed|new|\s)*[\w<>\[\],\.\?]+\s+([A-Za-z_][A-Za-z0-9_]*)\s*\([^;]*$",
            RegexOptions.Compiled);

        public static ScriptOutlineResult ParseScript(string filePath)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"File not found: {filePath}");

            string sourceCode = File.ReadAllText(filePath);
            return ParseSource(sourceCode, filePath);
        }

        internal static string ParseOutline(string sourceCode, string relativePath)
        {
            var result = ParseSource(sourceCode, relativePath);
            return result.ToTokenEfficientString();
        }

        public static ScriptOutlineResult ParseSource(string sourceCode, string filePath)
        {
            var result = new ScriptOutlineResult { FilePath = filePath };
            string[] lines = sourceCode.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

            int braceDepth = 0;
            int typeBodyDepth = -1;
            int memberBodyDepth = -1;

            CodeSymbolInfo currentType = null;
            CodeSymbolInfo currentMember = null;

            string pendingTypeName = null;
            string pendingTypeSignature = null;
            SymbolKind pendingTypeKind = SymbolKind.Class;
            int pendingTypeStartLine = -1;

            string pendingMemberName = null;
            string pendingMemberSignature = null;
            int pendingMemberStartLine = -1;

            for (int i = 0; i < lines.Length; i++)
            {
                int lineNumber = i + 1;
                string rawLine = lines[i];
                string cleanLine = StripCommentsAndStrings(rawLine).Trim();

                if (string.IsNullOrEmpty(cleanLine))
                    continue;

                // Deteksi deklarasi class / struct / interface / enum
                if (typeBodyDepth == -1)
                {
                    var typeMatch = TypeRegex.Match(cleanLine);
                    if (typeMatch.Success)
                    {
                        pendingTypeKind = ParseSymbolKind(typeMatch.Groups[1].Value);
                        pendingTypeName = typeMatch.Groups[2].Value;
                        pendingTypeSignature = cleanLine.TrimEnd('{').Trim();
                        pendingTypeStartLine = FindDeclarationStartLine(lines, i);

                        if (result.ClassName == null && pendingTypeKind == SymbolKind.Class)
                            result.ClassName = pendingTypeName;
                    }
                }

                // Deteksi kandidat signature method di dalam body type
                if (typeBodyDepth != -1 && braceDepth == typeBodyDepth && currentMember == null)
                {
                    if (!cleanLine.StartsWith("if") && !cleanLine.StartsWith("for") &&
                        !cleanLine.StartsWith("while") && !cleanLine.StartsWith("switch") &&
                        !cleanLine.StartsWith("catch") && !cleanLine.EndsWith(";"))
                    {
                        var methodMatch = MethodRegex.Match(cleanLine);
                        if (methodMatch.Success)
                        {
                            pendingMemberName = methodMatch.Groups[1].Value;
                            pendingMemberSignature = cleanLine.TrimEnd('{').Trim();
                            pendingMemberStartLine = FindDeclarationStartLine(lines, i);
                        }
                    }
                }

                // Hitung kedalaman kurung kurawal
                foreach (char c in cleanLine)
                {
                    if (c == '{')
                    {
                        braceDepth++;

                        if (pendingTypeName != null && typeBodyDepth == -1)
                        {
                            currentType = new CodeSymbolInfo
                            {
                                Name = pendingTypeName,
                                Signature = pendingTypeSignature,
                                Kind = pendingTypeKind,
                                StartLine = pendingTypeStartLine,
                                BodyStartLine = lineNumber,
                                EndLine = lineNumber,
                                ParentName = null
                            };
                            result.Symbols.Add(currentType);
                            typeBodyDepth = braceDepth;
                            pendingTypeName = null;
                        }
                        else if (pendingMemberName != null && currentMember == null && braceDepth == typeBodyDepth + 1)
                        {
                            currentMember = new CodeSymbolInfo
                            {
                                Name = pendingMemberName,
                                Signature = pendingMemberSignature,
                                Kind = SymbolKind.Method,
                                StartLine = pendingMemberStartLine,
                                BodyStartLine = lineNumber,
                                EndLine = lineNumber,
                                ParentName = currentType?.Name
                            };
                            result.Symbols.Add(currentMember);
                            memberBodyDepth = braceDepth;
                            pendingMemberName = null;
                        }
                    }
                    else if (c == '}')
                    {
                        if (currentMember != null && braceDepth == memberBodyDepth)
                        {
                            currentMember.EndLine = lineNumber;
                            currentMember = null;
                            memberBodyDepth = -1;
                        }
                        else if (currentType != null && braceDepth == typeBodyDepth)
                        {
                            currentType.EndLine = lineNumber;
                            currentType = null;
                            typeBodyDepth = -1;
                        }

                        braceDepth = Math.Max(0, braceDepth - 1);
                    }
                }
            }

            return result;
        }

        public static string ExtractLines(string filePath, int startLine, int endLine)
        {
            if (!File.Exists(filePath))
                return $"Error: File not found at {filePath}";

            string[] lines = File.ReadAllLines(filePath);
            var result = new StringBuilder();

            int startIdx = Math.Max(0, startLine - 1);
            int endIdx = Math.Min(lines.Length, endLine);

            for (int i = startIdx; i < endIdx; i++)
            {
                result.AppendLine($"{i + 1}: {lines[i]}");
            }

            return result.ToString().TrimEnd();
        }

        private static int FindDeclarationStartLine(string[] lines, int declarationIndex)
        {
            int startIdx = declarationIndex;
            for (int i = declarationIndex - 1; i >= 0; i--)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.StartsWith("[") || trimmed.StartsWith("///"))
                {
                    startIdx = i;
                }
                else
                {
                    break;
                }
            }
            return startIdx + 1; // 1-based
        }

        private static SymbolKind ParseSymbolKind(string keyword)
        {
            switch (keyword)
            {
                case "struct": return SymbolKind.Struct;
                case "interface": return SymbolKind.Interface;
                case "enum": return SymbolKind.Enum;
                default: return SymbolKind.Class;
            }
        }

        private static string StripCommentsAndStrings(string line)
        {
            int commentIdx = line.IndexOf("//", StringComparison.Ordinal);
            if (commentIdx >= 0)
                line = line.Substring(0, commentIdx);

            return Regex.Replace(line, "\"(?:\\\\.|[^\"\\\\])*\"", "\"\"");
        }
    }
}