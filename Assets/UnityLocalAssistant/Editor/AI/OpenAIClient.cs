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
    /// <summary>
    /// HTTP client for any OpenAI-compatible <c>/chat/completions</c> endpoint
    /// (DeepSeek, Zhipu/GLM, Moonshot, or Ollama's own <c>/v1</c>
    /// compatibility layer). Phase 7 overflow path: heavy multi-turn agent work
    /// runs here so the local 4 GB VRAM never holds the KV-cache for it.
    ///
    /// Protocol notes:
    /// - The request is built by hand (not via JsonUtility) because tool
    ///   schemas are arbitrary nested JSON that JsonUtility cannot express, and
    ///   assistant <c>tool_calls[].function.arguments</c> must be a JSON-encoded
    ///   *string*, which JsonUtility also cannot produce.
    /// - The response is Server-Sent Events: <c>data: {…}</c> lines terminated
    ///   by <c>data: [DONE]</c>. Each chunk is
    ///   <c>{"choices":[{"delta":{…}}]}</c> — content and tool-call fragments
    ///   live under <c>choices[0].delta</c>. Tool calls arrive as incremental
    ///   fragments (an <c>index</c>, an <c>id</c> on the first fragment, and
    ///   <c>function.name</c>/<c>function.arguments</c> pieces) accumulated per
    ///   index; <c>arguments</c> is a JSON *string* fragment, appended raw.
    /// - The wire DTOs (<see cref="OpenAIChatChunk"/>,
    ///   <see cref="OpenAIToolCallDelta"/>, …) are regular nested objects, so
    ///   JsonUtility binds them directly — no raw-line scraping.
    /// - The API key travels only in the Authorization header — never logged
    ///   (operational rule 11) and never written into the conversation payload.
    /// </summary>
    public sealed class OpenAIClient : IChatProvider, IDisposable
    {
        // Same hard stream limits as the local client, so a runaway or hostile
        // endpoint cannot exhaust memory mid-stream.
        public const int MaxLineChars = 524288;                 // 512 KB per SSE data line
        public const long MaxResponseChars = 8 * 1024 * 1024;   // 8 MB per streamed response

        private readonly string _baseUrl;
        private readonly string _apiKey;
        private readonly HttpClient _http;

        public OpenAIClient(string baseUrl, string apiKey)
        {
            _baseUrl = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
            _apiKey = apiKey ?? string.Empty;
            _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        }

        public string DisplayName { get { return "cloud"; } }

        /// <summary>True when base URL + a non-empty API key are both set.</summary>
        public bool IsConfigured { get { return _baseUrl.Length > 0 && _apiKey.Length > 0; } }

        public void Dispose()
        {
            _http.Dispose();
        }

        /// <summary>
        /// One streamed completion. <paramref name="toolsJson" /> (a JSON array
        /// of OpenAI-style tool definitions, as produced by
        /// <see cref="ToolRegistry.BuildToolsJson"/> ) is forwarded verbatim to
        /// the provider's "tools" field.
        /// </summary>
        public async Task<ChatTurnResult> SendChatAsync(string model,
            IReadOnlyList<OllamaChatMessage> messages,
            Action<string> onToken,
            CancellationToken ct,
            string toolsJson = null, int numCtx = 8192, int numPredict = 2048)
        {
            // Phase 9: numCtx/numPredict are accepted for interface symmetry
            // but deliberately NOT sent — a cloud endpoint owns its own context
            // window, and sending max_tokens could hard-cap otherwise long
            // answers.
            if (string.IsNullOrEmpty(model))
                throw new OllamaException("cloud model id is empty — set a model in the Endpoint foldout.");

            string payload = BuildRequestPayload(model, messages, toolsJson);

            var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/chat/completions")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _apiKey);
            // ResponseHeadersRead: the default option buffers the whole body,
            // which would defeat streaming (tokens would arrive all at once).
            using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (!response.IsSuccessStatusCode)
                {
                    string body = await response.Content.ReadAsStringAsync();
                    throw new OllamaException(
                        "HTTP " + (int)response.StatusCode + " from " + _baseUrl + "/chat/completions: " +
                        Sanitize(body, 200));
                }

                var result = new ChatTurnResult();
                var pending = new Dictionary<int, PendingToolCall>();
                long totalBytes = 0;
                bool sawData = false;

                using (var stream = await response.Content.ReadAsStreamAsync())
                using (var reader = new StreamReader(stream))
                {
                    string line;
                    while ((line = await reader.ReadLineAsync()) != null)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (line.Length == 0) continue;

                        if (line.Length > MaxLineChars)
                            throw new OllamaException("response line exceeded " + MaxLineChars + " chars — aborting stream.");
                        totalBytes += line.Length;
                        if (totalBytes > MaxResponseChars)
                            throw new OllamaException("response exceeded " + MaxResponseChars + " chars — aborting stream.");

                        // Not an SSE frame: a bare-JSON error object or a whole
                        // non-streamed completion. Both reuse the same DTOs.
                        if (!line.StartsWith("data:", StringComparison.Ordinal))
                        {
                            ApplyNonSseLine(line, result, pending, onToken);
                            continue;
                        }

                        string data = line.Substring(5).Trim();
                        if (data == "[DONE]") break;
                        sawData = true;

                        ApplyDataLine(data, result, pending, onToken);
                    }

                    if (!sawData && result.Content.Length == 0 && result.ToolCalls.Count == 0
                        && pending.Count == 0)
                        throw new OllamaException("provider closed the stream with no content.");
                }

                AddPendingToResult(pending, result);

                // Small-model guard (mirrors the local client): a model that
                // wrote a tool call as JSON text instead of the native mechanism.
                if (result.ToolCalls.Count == 0 && !string.IsNullOrWhiteSpace(result.Content))
                {
                    var fallback = OllamaClient.ExtractFallbackToolCallsFromText(result.Content);
                    if (fallback.Count > 0)
                    {
                        result.ToolCalls.AddRange(fallback);
                        result.Content = string.Empty;
                    }
                }

                return result;
            }
        }

        /// <summary>
        /// Parses and applies one SSE "data:" payload (the JSON after "data:").
        /// Internal so the protocol can be exercised without a live endpoint.
        /// </summary>
        internal static void ApplyDataLine(string data, ChatTurnResult result,
            Dictionary<int, PendingToolCall> pending, Action<string> onToken)
        {
            OpenAIChatChunk chunk;
            try
            {
                chunk = JsonUtility.FromJson<OpenAIChatChunk>(data);
            }
            catch (Exception inner)
            {
                throw new OllamaException("Malformed response chunk: " + inner.Message);
            }
            if (chunk == null) return;
            if (!string.IsNullOrEmpty(chunk.error))
                throw new OllamaException("provider error: " + Sanitize(chunk.error, 200));
            if (chunk.choices == null || chunk.choices.Count == 0) return;
            ApplyChoice(chunk.choices[0], result, pending, onToken);
        }

        /// <summary>Promotes accumulated per-index tool-call fragments to the result.</summary>
        internal static void AddPendingToResult(Dictionary<int, PendingToolCall> pending, ChatTurnResult result)
        {
            foreach (var kv in pending)
            {
                var p = kv.Value;
                if (string.IsNullOrEmpty(p.Name))
                {
                    if (!string.IsNullOrEmpty(p.Arguments))
                        Debug.Log("[UnityLocalAssistant] rejected cloud tool call with missing name (index " + kv.Key + ").");
                    continue;
                }
                result.ToolCalls.Add(new ToolCallRequest
                {
                    Name = p.Name,
                    ArgumentsJson = string.IsNullOrEmpty(p.Arguments) ? "{}" : p.Arguments,
                    Id = p.Id
                });
            }
        }

        /// <summary>Applies one choices[0] entry (streaming delta or full message).</summary>
        internal static void ApplyChoice(OpenAIChoice choice, ChatTurnResult result,
            Dictionary<int, PendingToolCall> pending, Action<string> onToken)
        {
            if (choice == null) return;

            if (choice.delta != null)
            {
                if (!string.IsNullOrEmpty(choice.delta.content))
                {
                    result.Content += choice.delta.content;
                    if (onToken != null) onToken(choice.delta.content);
                }
                if (choice.delta.tool_calls != null)
                    AccumulateToolCalls(choice.delta.tool_calls, pending);
            }
            else if (choice.message != null)
            {
                // A non-streamed full completion (stream:false providers or a
                // single-shot answer delivered on a bare-JSON line).
                if (!string.IsNullOrEmpty(choice.message.content))
                {
                    result.Content += choice.message.content;
                    if (onToken != null) onToken(choice.message.content);
                }
                if (choice.message.tool_calls != null)
                {
                    foreach (var tc in choice.message.tool_calls)
                    {
                        if (tc == null || tc.function == null || string.IsNullOrEmpty(tc.function.name)) continue;
                        result.ToolCalls.Add(new ToolCallRequest
                        {
                            Name = tc.function.name,
                            ArgumentsJson = string.IsNullOrEmpty(tc.function.arguments) ? "{}" : tc.function.arguments,
                            Id = tc.id
                        });
                    }
                }
            }
        }

        /// <summary>
        /// A line that is not an SSE "data:" frame. Two shapes are possible:
        /// a bare-JSON error ({"error":{"message":"…"}} or {"error":"…"}) or a
        /// whole non-streamed completion object. Both reuse the standard DTOs.
        /// </summary>
        internal static void ApplyNonSseLine(string line, ChatTurnResult result,
            Dictionary<int, PendingToolCall> pending, Action<string> onToken)
        {
            line = line.Trim();
            if (line.Length == 0 || line[0] != '{') return; // keep-alive comments etc.

            OpenAIChatChunk chunk;
            try
            {
                chunk = JsonUtility.FromJson<OpenAIChatChunk>(line);
            }
            catch (Exception)
            {
                return; // unparseable non-SSE line — ignore, not a completion
            }
            if (chunk == null) return;

            if (!string.IsNullOrEmpty(chunk.error))
                throw new OllamaException("provider error: " + Sanitize(chunk.error, 200));

            // {"error":{"message":"…"}} — the string field above cannot bind an
            // object, so read the structured variant separately.
            OpenAIErrorBody errBody;
            try
            {
                errBody = JsonUtility.FromJson<OpenAIErrorBody>(line);
            }
            catch (Exception)
            {
                errBody = null;
            }
            if (errBody != null && errBody.error != null && !string.IsNullOrEmpty(errBody.error.message))
                throw new OllamaException("provider error: " + Sanitize(errBody.error.message, 200));

            if (chunk.choices != null && chunk.choices.Count > 0)
                ApplyChoice(chunk.choices[0], result, pending, onToken);
        }

        /// <summary>Accumulates tool-call fragments into the per-index sink.</summary>
        internal static void AccumulateToolCalls(List<OpenAIToolCallDelta> fragments,
            Dictionary<int, PendingToolCall> pending)
        {
            foreach (var d in fragments)
            {
                if (d == null) continue;
                int idx = d.index; // 0-based position within this response's calls
                PendingToolCall p;
                if (!pending.TryGetValue(idx, out p))
                {
                    p = new PendingToolCall();
                    pending[idx] = p;
                }
                if (!string.IsNullOrEmpty(d.id)) p.Id = d.id;
                if (d.function != null)
                {
                    if (!string.IsNullOrEmpty(d.function.name)) p.Name += d.function.name;
                    // arguments is a JSON string fragment — append raw; the
                    // concatenation reconstructs the full arguments object.
                    if (!string.IsNullOrEmpty(d.function.arguments)) p.Arguments += d.function.arguments;
                }
            }
        }

        /// <summary>
        /// Builds the /chat/completions request body. Each conversation
        /// <see cref="OllamaChatMessage"/> is reshaped into the OpenAI wire
        /// form: tool results carry <c>tool_call_id</c>; assistant turns that
        /// requested tools carry a <c>tool_calls</c> array whose
        /// <c>arguments</c> is a JSON-encoded string.
        /// </summary>
        internal static string BuildRequestPayload(string model,
            IReadOnlyList<OllamaChatMessage> messages,
            string toolsJson)
        {
            var sb = new StringBuilder(2048 + (toolsJson != null ? toolsJson.Length : 0));
            sb.Append('{');
            sb.Append("\"model\":").Append(JsonLite.EncodeJsonString(model)).Append(',');
            sb.Append("\"stream\":true");
            sb.Append(",\"messages\":[");
            for (int i = 0; i < messages.Count; i++)
            {
                var m = messages[i];
                if (i > 0) sb.Append(',');
                sb.Append('{');
                sb.Append("\"role\":").Append(JsonLite.EncodeJsonString(m.role));
                // OpenAI wire form for images: the message "content" becomes a
                // parts array (a text part + one image_url data-URI part per
                // attachment) instead of a bare string. Text-only messages
                // keep the cheap string form.
                bool hasImages = m.role == "user" && m.images != null && m.images.Count > 0;
                if (!hasImages)
                {
                    sb.Append(",\"content\":").Append(JsonLite.EncodeJsonString(m.content ?? string.Empty));
                }
                else
                {
                    sb.Append(",\"content\":[");
                    sb.Append("{\"type\":\"text\",\"text\":").Append(JsonLite.EncodeJsonString(m.content ?? string.Empty));
                    for (int k = 0; k < m.images.Count; k++)
                    {
                        sb.Append("},{\"type\":\"image_url\",\"image_url\":{\"url\":\"data:image/png;base64,")
                          .Append(m.images[k] ?? string.Empty).Append("\"}}");
                    }
                    sb.Append("]");
                }

                if (m.role == "tool")
                {
                    // The tool result must reference the call it answers.
                    string id = !string.IsNullOrEmpty(m.tool_call_id) ? m.tool_call_id : m.name;
                    sb.Append(",\"tool_call_id\":").Append(JsonLite.EncodeJsonString(id));
                }
                else if (m.role == "assistant" && m.tool_calls != null && m.tool_calls.Count > 0)
                {
                    sb.Append(",\"tool_calls\":[");
                    for (int j = 0; j < m.tool_calls.Count; j++)
                    {
                        var tc = m.tool_calls[j];
                        if (j > 0) sb.Append(',');
                        sb.Append("{\"id\":").Append(JsonLite.EncodeJsonString(tc.id ?? string.Empty));
                        sb.Append(",\"type\":\"function\",\"function\":{\"name\":");
                        sb.Append(JsonLite.EncodeJsonString(tc.function != null ? tc.function.name : string.Empty));
                        // arguments as a JSON string (OpenAI wire format) — the
                        // original object text the model produced this turn.
                        string argObj = tc.function != null && !string.IsNullOrEmpty(tc.function.argumentsJson)
                            ? tc.function.argumentsJson : "{}";
                        sb.Append(",\"arguments\":").Append(JsonLite.EncodeJsonString(argObj));
                        sb.Append("}}");
                    }
                    sb.Append("]");
                }

                sb.Append('}');
            }
            sb.Append(']');

            if (!string.IsNullOrEmpty(toolsJson))
                sb.Append(",\"tools\":").Append(toolsJson);

            sb.Append('}');
            return sb.ToString();
        }

        internal class PendingToolCall
        {
            public string Id;
            public string Name;
            public string Arguments;
        }

        /// <summary>Compacts control characters for log output (keys never enter
        /// a logged path — the Authorization header is the only key channel).</summary>
        private static string Sanitize(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string s = text.Replace("\n", " ");
            if (s.Length > max) s = s.Substring(0, max) + "…";
            return s;
        }
    }
}
