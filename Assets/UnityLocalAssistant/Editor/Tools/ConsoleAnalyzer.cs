using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Read-only Unity Console analyzer. Reads entries through reflection into
    /// the internal UnityEditor.LogEntries API (same pattern as Unity's own AI
    /// package), NEVER clears the console, and returns a bounded, de-duplicated
    /// list of errors/warnings for the model.
    /// </summary>
    public static class ConsoleAnalyzer
    {
        public sealed class ConsoleEntry
        {
            public string Severity;   // "error" | "warning"
            public string Message;    // first line of the log entry
            public string File;
            public int Line;
            public string StackHead;  // up to 2 stack lines, errors only
        }

        // LogEntry.mode bits, Unity 6000.x layout — verified against Unity's own
        // com.unity.ai.assistant ReadConsole implementation for this editor line.
        // (Unity <= 2023 used 1<<0/1<<2/1<<3; 6000.x moved the type bits up.)
        const int ModeBitAssert = 1 << 1;
        const int ModeBitException = 1 << 4;
        const int ModeBitError = 1 << 8;
        const int ModeBitWarning = 1 << 9;
        const int ModeBitLog = 1 << 10;

        // Phase 4A / F4: first-line truncation bound.
        const int MaxFirstLineChars = 200;

        static MethodInfo _startGettingEntries, _endGettingEntries, _getCount, _getEntryInternal;
        static FieldInfo _modeField, _messageField, _fileField, _lineField;
        static bool _reflectionReady;
        static string _reflectionError;

        static ConsoleAnalyzer()
        {
            try
            {
                Type logEntries = typeof(EditorApplication).Assembly.GetType("UnityEditor.LogEntries");
                Type logEntry = typeof(EditorApplication).Assembly.GetType("UnityEditor.LogEntry");
                if (logEntries == null || logEntry == null) throw new Exception("internal console types not found");

                BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                _startGettingEntries = logEntries.GetMethod("StartGettingEntries", flags);
                _endGettingEntries = logEntries.GetMethod("EndGettingEntries", flags);
                _getCount = logEntries.GetMethod("GetCount", flags);
                _getEntryInternal = logEntries.GetMethod("GetEntryInternal", flags);
                _modeField = logEntry.GetField("mode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _messageField = logEntry.GetField("message", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _fileField = logEntry.GetField("file", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _lineField = logEntry.GetField("line", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                if (_startGettingEntries == null || _endGettingEntries == null || _getCount == null ||
                    _getEntryInternal == null || _modeField == null || _messageField == null ||
                    _fileField == null || _lineField == null)
                    throw new Exception("one or more LogEntries members were not found");
                _reflectionReady = true;
            }
            catch (Exception ex)
            {
                _reflectionError = ex.Message;
            }
        }

        /// <summary>
        /// Returns the current console errors (and optionally warnings), oldest
        /// first, capped and de-duplicated. Message is the first line; stack
        /// head keeps a little context for errors. Returns null on failure.
        /// </summary>
        public static List<ConsoleEntry> ReadEntries(int maxEntries, bool includeWarnings, out string error)
        {
            error = null;
            if (!_reflectionReady)
            {
                error = "console reflection unavailable: " + _reflectionError;
                return null;
            }
            maxEntries = maxEntries <= 0 ? 15 : maxEntries;

            var results = new List<ConsoleEntry>();
            try
            {
                _startGettingEntries.Invoke(null, null);
                int total = (int)_getCount.Invoke(null, null);
                Type logEntryType = typeof(EditorApplication).Assembly.GetType("UnityEditor.LogEntry");
                object entry = Activator.CreateInstance(logEntryType);
                object[] args = new object[2];

                string lastKey = null;
                for (int i = 0; i < total && results.Count < maxEntries; i++)
                {
                    args[0] = i;
                    args[1] = entry;
                    _getEntryInternal.Invoke(null, args);

                    int mode = (int)_modeField.GetValue(entry);
                    string message = (string)_messageField.GetValue(entry) ?? string.Empty;
                    string file = (string)_fileField.GetValue(entry);
                    int line = (int)_lineField.GetValue(entry);
                    if (string.IsNullOrEmpty(message)) continue;

                    bool isError = (mode & (ModeBitError | ModeBitException | ModeBitAssert)) != 0;
                    bool isWarning = (mode & ModeBitWarning) != 0;
                    if (!isError && !(isWarning && includeWarnings)) continue;

                    // First line is the message; anything after is stack trace.
                    // Phase 4A / F4: cap the line so one huge entry cannot flood
                    // the model context (stack head is already capped below).
                    string[] parts = message.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    string firstLine = parts.Length > 0 ? parts[0] : message.Trim();
                    if (firstLine.Length > MaxFirstLineChars)
                        firstLine = firstLine.Substring(0, MaxFirstLineChars) + "…";

                    // De-duplicate identical consecutive entries.
                    string key = firstLine + "|" + file + "|" + line;
                    if (key == lastKey) continue;
                    lastKey = key;

                    var consoleEntry = new ConsoleEntry
                    {
                        Severity = isError ? "error" : "warning",
                        Message = firstLine,
                        File = file,
                        Line = line
                    };

                    if (isError)
                    {
                        var stackLines = new List<string>();
                        foreach (string p in parts)
                        {
                            string t = p.TrimStart();
                            if (t.StartsWith("at ") || t.StartsWith("UnityEngine.") || t.StartsWith("UnityEditor.") || t.Contains("(at "))
                            {
                                stackLines.Add(t.Length > 160 ? t.Substring(0, 160) : t);
                                if (stackLines.Count >= 2) break;
                            }
                        }
                        if (stackLines.Count > 0) consoleEntry.StackHead = string.Join("\n", stackLines);
                    }

                    results.Add(consoleEntry);
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
            finally
            {
                try { _endGettingEntries.Invoke(null, null); }
                catch { /* console iteration teardown must never throw upward */ }
            }

            return results;
        }

        /// <summary>
        /// Exact total number of error-severity entries currently in the
        /// console (no cap, no de-duplication), EXCLUDING known editor
        /// infrastructure noise. Used by the application service to detect NEW
        /// compile errors by comparing counts before/after a compile. The
        /// bridge's per-reload port-rebind failure is logged as an error in
        /// some sessions and must not count as a compile error. Returns false
        /// if the console cannot be read.
        /// </summary>
        public static bool CountErrors(out int errorCount, out string error)
        {
            errorCount = 0;
            error = null;
            if (!_reflectionReady)
            {
                error = "console reflection unavailable: " + _reflectionError;
                return false;
            }

            try
            {
                _startGettingEntries.Invoke(null, null);
                int total = (int)_getCount.Invoke(null, null);
                Type logEntryType = typeof(EditorApplication).Assembly.GetType("UnityEditor.LogEntry");
                object entry = Activator.CreateInstance(logEntryType);
                object[] args = new object[2];

                for (int i = 0; i < total; i++)
                {
                    args[0] = i;
                    args[1] = entry;
                    _getEntryInternal.Invoke(null, args);
                    int mode = (int)_modeField.GetValue(entry);
                    if ((mode & (ModeBitError | ModeBitException | ModeBitAssert)) == 0) continue;

                    string message = (string)_messageField.GetValue(entry) ?? string.Empty;
                    if (IsInfrastructureNoise(message)) continue;
                    errorCount++;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try { _endGettingEntries.Invoke(null, null); }
                catch { /* console iteration teardown must never throw upward */ }
            }
        }

        /// <summary>
        /// Editor infrastructure messages that are logged at error severity but
        /// are not compile errors of project scripts. Keep in sync with
        /// ProposalApplier.CaptureLogError's filter.
        /// </summary>
        public static bool IsInfrastructureNoise(string message)
        {
            if (string.IsNullOrEmpty(message)) return false;
            return message.StartsWith("[Unity Open MCP Bridge]", StringComparison.Ordinal) ||
                   message.StartsWith("[UnityLocalAssistant]", StringComparison.Ordinal);
        }

        /// <summary>Formats entries for the model with severity prefixes.</summary>
        public static string FormatForModel(List<ConsoleEntry> entries)
        {
            if (entries == null || entries.Count == 0) return "no console errors or warnings";
            var lines = new List<string>(entries.Count);
            foreach (var e in entries)
            {
                string line = "[" + e.Severity + "] " + e.Message;
                if (!string.IsNullOrEmpty(e.File) && e.Line > 0) line += "  (" + e.File + ":" + e.Line + ")";
                if (!string.IsNullOrEmpty(e.StackHead)) line += "\n    " + e.StackHead.Replace("\n", "\n    ");
                lines.Add(line);
            }
            return string.Join("\n", lines);
        }
    }
}
