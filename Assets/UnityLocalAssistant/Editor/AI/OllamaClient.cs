using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>Thrown when Ollama reports an error the UI should show verbatim.</summary>
    public sealed class OllamaException : Exception
    {
        public OllamaException(string message) : base(message) { }
    }

    /// <summary>A tool the model asked the assistant to execute.</summary>
    public sealed class ToolCallRequest
    {
        public string Name;
        public string ArgumentsJson;
        // Call id the provider assigned (OpenAI "call_id"). The caller echoes it
        // back on the matching tool-result message so the provider can pair
        // result ↔ request. Null on Ollama, whose protocol has no call ids.
        public string Id;
    }

    /// <summary>One completed chat turn: streamed text and/or tool call requests.</summary>
    public sealed class ChatTurnResult
    {
        public string Content = string.Empty;
        public List<ToolCallRequest> ToolCalls = new List<ToolCallRequest>();
    }

    /// <summary>
    /// Minimal HTTP client for the local Ollama REST API. Uses System.Net.Http
    /// (part of the .NET Standard 2.1 profile — no external dependencies) so
    /// every call is fully asynchronous and cancellable. Awaits resume on the
    /// Unity editor synchronisation context, which keeps the main thread free
    /// and lets token callbacks touch UI elements directly.
    /// </summary>
    public sealed class OllamaClient : IChatProvider, IDisposable
    {
        public const string DefaultBaseUrl = "http://localhost:11434";

        /// <summary>UI label — local inference keeps the GPU warm, so it is marked as such.</summary>
        public string DisplayName { get { return "ollama (local)"; } }

        // Phase 4A / F2: hard stream limits, enforced independently of model output.
        // Phase 4B: the line cap was raised to 512 KB so propose_change calls
        // carrying full file content (~256 KB budget + envelope) fit in one
        // NDJSON chunk; the response cap is unchanged.
        public const int MaxLineChars = 524288;                 // 512 KB per NDJSON line
        public const long MaxResponseChars = 8 * 1024 * 1024;   // 8 MB per streamed response

        private readonly string _baseUrl;
        private readonly HttpClient _http;

        public OllamaClient(string baseUrl = DefaultBaseUrl)
        {
            _baseUrl = baseUrl.TrimEnd('/');
            // Per-request timeouts are enforced with CancellationTokenSource
            // instead of HttpClient.Timeout so that in-flight streamed replies
            // can be cancelled mid-generation as well.
            _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        }

        public void Dispose()
        {
            _http.Dispose();
        }

        /// <summary>GET /api/tags — list the models currently installed in Ollama.</summary>
        public async Task<List<OllamaModelInfo>> ListModelsAsync(CancellationToken ct)
        {
            using (var response = await _http.GetAsync(_baseUrl + "/api/tags", ct))
            {
                string body = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                    throw new OllamaException($"HTTP {(int)response.StatusCode} from /api/tags: {Truncate(body, 200)}");

                var parsed = JsonUtility.FromJson<OllamaTagsResponse>(body);
                if (parsed == null || parsed.models == null)
                    throw new OllamaException("/api/tags returned an unexpected payload (no \"models\" array).");
                return parsed.models;
            }
        }

        /// <summary>
        /// POST /api/chat with stream=true. The response is NDJSON: one JSON
        /// object per line, ending with a chunk whose "done" flag is true.
        /// Content tokens are forwarded to <paramref name="onToken"/> as they
        /// arrive. When <paramref name="toolsJson"/> is provided (a JSON array
        /// of OpenAI-style tool definitions) the model may answer with
        /// tool_calls instead of text; those are returned in the result for
        /// the caller to validate and execute.
        /// <paramref name="numCtx"/> / <paramref name="numPredict"/> (Phase 9)
        /// are the per-turn context/answer sizes from the resolved
        /// <see cref="AssistantBudget"/>; the defaults are the Phase 4A
        /// hardcodes for call sites that do not resolve a budget.
        /// </summary>
        public async Task<ChatTurnResult> SendChatAsync(string model, IReadOnlyList<OllamaChatMessage> messages,
            Action<string> onToken, CancellationToken ct, string toolsJson = null,
            int numCtx = 8192, int numPredict = 2048)
        {
            // The payload is built explicitly (not via JsonUtility.ToJson) so the
            // shared OllamaChatMessage's Phase 7 fields (tool_calls, tool_call_id,
            // argumentsJson) are NEVER leaked into Ollama's wire format — Ollama
            // pairs tool results by tool_name and does not understand the OpenAI
            // tool_calls shape. Only role/content (plus tool_name/name on tool
            // results) are emitted, matching the pre-Phase 7 payload exactly.
            string payload = BuildOllamaPayload(model, messages);
            string extraFields = "\"think\":false,\"options\":{\"num_predict\":" + numPredict
                                 + ",\"num_ctx\":" + numCtx + "},";
            if (!string.IsNullOrEmpty(toolsJson))
            {
                extraFields += "\"tools\":" + toolsJson + ",";
            }
            payload = payload.Insert(1, extraFields);

            using (var content = new StringContent(payload, Encoding.UTF8, "application/json"))
            using (var message = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/api/chat") { Content = content })
            // ResponseHeadersRead is essential: with the default option HttpClient
            // buffers the entire body and streaming would deliver nothing until done.
            using (var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (!response.IsSuccessStatusCode)
                {
                    string body = await response.Content.ReadAsStringAsync();
                    throw new OllamaException($"HTTP {(int)response.StatusCode} from /api/chat: {Truncate(body, 200)}");
                }

                var result = new ChatTurnResult();
                long totalBytes = 0;
                using (var stream = await response.Content.ReadAsStreamAsync())
                using (var reader = new StreamReader(stream))
                {
                    bool done = false;
                    while (!done)
                    {
                        ct.ThrowIfCancellationRequested();

                        string line = await reader.ReadLineAsync();
                        if (line == null) break; // server closed the stream
                        if (line.Length == 0) continue;

                        // Phase 4A / F2: hard stream limits, enforced independently
                        // of model output. (ReadLineAsync allocates the line before
                        // the check runs — bounding mid-line would need char-by-char
                        // reads, deliberately skipped as complexity.)
                        if (line.Length > MaxLineChars)
                            throw new OllamaException($"response line exceeded {MaxLineChars} chars — aborting stream.");
                        totalBytes += line.Length;
                        if (totalBytes > MaxResponseChars)
                            throw new OllamaException($"response exceeded {MaxResponseChars} chars — aborting stream.");

                        OllamaChatChunk chunk;
                        try
                        {
                            chunk = JsonUtility.FromJson<OllamaChatChunk>(line);
                        }
                        catch (Exception inner)
                        {
                            throw new OllamaException("Malformed response chunk from Ollama: " + inner.Message);
                        }
                        if (chunk == null) continue;

                        if (!string.IsNullOrEmpty(chunk.error))
                            throw new OllamaException("Ollama error: " + chunk.error);

                        if (chunk.message != null && !string.IsNullOrEmpty(chunk.message.content))
                        {
                            result.Content += chunk.message.content;
                            if (onToken != null) onToken(chunk.message.content);
                        }

                        if ((chunk.tool_calls != null && chunk.tool_calls.Count > 0) || line.Contains("\"tool_calls\""))
                        {
                            var extracted = ExtractToolCalls(line);
                            if (extracted.Count > 0)
                                result.ToolCalls.AddRange(extracted);
                        }

                        if (chunk.done) done = true;
                    }

                    if (!done)
                        throw new OllamaException("Ollama closed the stream before the reply completed.");
                }

                // Fallback untuk model kecil (qwen2.5-coder:3b / gemma4:e2b) yang menulis
                // tool call sebagai teks JSON di message.content alih-alih field tool_calls.
                if (result.ToolCalls.Count == 0 && !string.IsNullOrWhiteSpace(result.Content))
                {
                    var fallbackCalls = ExtractFallbackToolCallsFromText(result.Content);
                    if (fallbackCalls.Count > 0)
                    {
                        result.ToolCalls.AddRange(fallbackCalls);
                        result.Content = string.Empty; // Bersihkan teks mentah JSON agar tidak tampil sebagai jawaban akhir
                    }
                }

                return result;
            }
        }


        /// <summary>
        /// Phase 4A / F5: pair each call's name and arguments WITHIN its own
        /// "function" object. Ollama 0.4x tool_calls carry no call IDs, so the
        /// object boundary is the only association the protocol provides — names
        /// and arguments are never paired across calls by array position.
        /// Calls without a name, or without an arguments object, are rejected.
        /// Multiple tool calls in one response are parsed independently of
        /// each other. Both protocol variants for arguments are accepted: a
        /// JSON object (current Ollama) or a JSON-encoded string (OpenAI style).
        /// </summary>
        internal static List<ToolCallRequest> ExtractToolCalls(string ndjsonLine)
        {
            var calls = new List<ToolCallRequest>();
            List<string> functionObjects = JsonLite.ExtractAllObjects(ndjsonLine, "function");
            foreach (string fn in functionObjects)
            {
                List<string> names = JsonLite.ExtractAllStrings(fn, "name");
                string name = names.Count > 0 ? JsonLite.DecodeJsonString(names[0]) : null;
                if (string.IsNullOrEmpty(name))
                {
                    Debug.Log("[UnityLocalAssistant] rejected tool call with missing/empty name.");
                    continue;
                }

                string argsJson;
                List<string> argObjects = JsonLite.ExtractAllObjects(fn, "arguments");
                if (argObjects.Count > 0)
                {
                    argsJson = argObjects[0];
                }
                else
                {
                    // Some Ollama builds emit arguments as a JSON-encoded string.
                    List<string> argStrings = JsonLite.ExtractAllStrings(fn, "arguments");
                    if (argStrings.Count == 0)
                    {
                        Debug.Log($"[UnityLocalAssistant] rejected tool call '{name}' with no arguments object.");
                        continue;
                    }
                    argsJson = JsonLite.DecodeJsonString(argStrings[0]) ?? "{}";
                }

                calls.Add(new ToolCallRequest { Name = name, ArgumentsJson = argsJson });
            }
            return calls;
        }
        internal static List<ToolCallRequest> ExtractFallbackToolCallsFromText(string content)

        {

            var calls = new List<ToolCallRequest>();

            if (string.IsNullOrWhiteSpace(content) || !content.Contains("\"name\""))

                return calls;



            // Bungkus teks menjadi pseudo-NDJSON jika ada blok JSON { "name": "...", "arguments": {...} }

            List<string> names = JsonLite.ExtractAllStrings(content, "name");

            string name = names.Count > 0 ? JsonLite.DecodeJsonString(names[0]) : null;

            if (string.IsNullOrEmpty(name)) return calls;



            List<string> argObjects = JsonLite.ExtractAllObjects(content, "arguments");

            string argsJson = argObjects.Count > 0 ? argObjects[0] : "{}";



            calls.Add(new ToolCallRequest { Name = name, ArgumentsJson = argsJson });

            return calls;

        }
        /// <summary>
        /// Serializes a conversation for Ollama's /api/chat: only the fields
        /// Ollama's schema defines. Tool-result messages additionally carry
        /// tool_name (Ollama 0.4x) and name (legacy builds). Assistant tool-call
        /// details are intentionally omitted — Ollama regrounds the answer from
        /// the tool results it is given, and echoing OpenAI-shaped tool_calls
        /// back would be malformed for its parser.
        /// </summary>
        internal static string BuildOllamaPayload(string model, IReadOnlyList<OllamaChatMessage> messages)
        {
            var sb = new StringBuilder(1024);
            sb.Append('{');
            sb.Append("\"model\":").Append(JsonLite.EncodeJsonString(model));
            sb.Append(",\"messages\":[");
            for (int i = 0; i < messages.Count; i++)
            {
                var m = messages[i];
                if (i > 0) sb.Append(',');
                sb.Append('{');
                sb.Append("\"role\":").Append(JsonLite.EncodeJsonString(m.role));
                sb.Append(",\"content\":").Append(JsonLite.EncodeJsonString(m.content ?? string.Empty));
                // Image attachments: Ollama's own wire form is a base64 array on
                // the message. Only vision-capable models interpret it; text
                // models ignore the field.
                if (m.role == "user" && m.images != null && m.images.Count > 0)
                {
                    sb.Append(",\"images\":[");
                    for (int k = 0; k < m.images.Count; k++)
                    {
                        if (k > 0) sb.Append(',');
                        sb.Append(JsonLite.EncodeJsonString(m.images[k] ?? string.Empty));
                    }
                    sb.Append(']');
                }
                if (m.role == "tool")
                {
                    if (!string.IsNullOrEmpty(m.tool_name))
                        sb.Append(",\"tool_name\":").Append(JsonLite.EncodeJsonString(m.tool_name));
                    if (!string.IsNullOrEmpty(m.name))
                        sb.Append(",\"name\":").Append(JsonLite.EncodeJsonString(m.name));
                }
                sb.Append('}');
            }
            sb.Append("]");
            sb.Append(",\"stream\":true");
            sb.Append('}');
            return sb.ToString();
        }

        private static string Truncate(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            text = text.Replace("\n", " ");
            return text.Length <= max ? text : text.Substring(0, max) + "…";
        }
    }
}
