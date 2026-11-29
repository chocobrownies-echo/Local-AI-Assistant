using System.Collections.Generic;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Minimal JSON helpers for the one thing JsonUtility cannot do: reading
    /// object-valued keys (e.g. a tool call's "arguments": {...}) whose inner
    /// keys are arbitrary. Only brace-matching extraction — no parsing.
    /// </summary>
    public static class JsonLite
    {
        /// <summary>
        /// Returns the raw text of every "{...}" value found for the given key,
        /// in document order. Handles nested objects and quoted strings
        /// (including escapes) during brace matching.
        /// </summary>
        public static List<string> ExtractAllObjects(string json, string key)
        {
            var results = new List<string>();
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return results;

            string needle = "\"" + key + "\"";
            int i = 0;
            while (true)
            {
                int k = json.IndexOf(needle, i, System.StringComparison.Ordinal);
                if (k < 0) break;

                int p = k + needle.Length;
                while (p < json.Length && char.IsWhiteSpace(json[p])) p++;
                if (p >= json.Length || json[p] != ':') { i = k + needle.Length; continue; }
                p++;
                while (p < json.Length && char.IsWhiteSpace(json[p])) p++;
                if (p >= json.Length || json[p] != '{') { i = k + needle.Length; continue; }

                int depth = 0;
                int start = p;
                bool inString = false;
                bool escaped = false;
                bool matched = false;

                for (; p < json.Length; p++)
                {
                    char c = json[p];
                    if (inString)
                    {
                        if (escaped) escaped = false;
                        else if (c == '\\') escaped = true;
                        else if (c == '"') inString = false;
                        continue;
                    }
                    if (c == '"') { inString = true; continue; }
                    if (c == '{') depth++;
                    else if (c == '}')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            results.Add(json.Substring(start, p - start + 1));
                            i = p + 1;
                            matched = true;
                            break;
                        }
                    }
                }
                if (!matched) break; // malformed tail — keep what we have
            }
            return results;
        }

        /// <summary>
        /// Returns the raw (still quoted, escapes intact) JSON string values
        /// found for the given key, in document order.
        /// </summary>
        public static List<string> ExtractAllStrings(string json, string key)
        {
            var results = new List<string>();
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return results;

            string needle = "\"" + key + "\"";
            int i = 0;
            while (true)
            {
                int k = json.IndexOf(needle, i, System.StringComparison.Ordinal);
                if (k < 0) break;

                int p = k + needle.Length;
                while (p < json.Length && char.IsWhiteSpace(json[p])) p++;
                if (p >= json.Length || json[p] != ':') { i = k + needle.Length; continue; }
                p++;
                while (p < json.Length && char.IsWhiteSpace(json[p])) p++;
                if (p >= json.Length || json[p] != '"') { i = k + needle.Length; continue; }

                int start = p;
                bool escaped = false;
                bool closed = false;
                p++;
                for (; p < json.Length; p++)
                {
                    char c = json[p];
                    if (escaped) { escaped = false; continue; }
                    if (c == '\\') { escaped = true; continue; }
                    if (c == '"') { closed = true; break; }
                }
                if (!closed) break; // malformed tail — keep what we have
                results.Add(json.Substring(start, p - start + 1));
                i = p + 1;
            }
            return results;
        }

        [System.Serializable]
        private class StringHolder { public string value; }

        /// <summary>Decodes a raw JSON string token (quotes included) to its value via JsonUtility.</summary>
        public static string DecodeJsonString(string quoted)
        {
            if (string.IsNullOrEmpty(quoted) || quoted[0] != '"') return quoted;
            var holder = JsonUtility.FromJson<StringHolder>("{\"value\":" + quoted + "}");
            return holder != null ? holder.value : null;
        }

        /// <summary>
        /// Encodes a value as a JSON string literal (surrounding quotes included,
        /// with control characters and quotes escaped). The inverse of
        /// <see cref="DecodeJsonString" />. Used by the provider clients to build
        /// request payloads by hand, where JsonUtility (which cannot represent
        /// arbitrary tool schemas) is unsuitable.
        /// </summary>
        public static string EncodeJsonString(string value)
        {
            if (value == null) return "null";
            var sb = new System.Text.StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
