using System;
using System.Collections.Generic;

namespace UnityLocalAssistant
{
    // DTOs for the Ollama REST API, shaped for Unity's JsonUtility.
    // JsonUtility only serializes public fields, silently ignores unknown JSON
    // fields, and cannot handle dictionaries — every field below matches an
    // actual key in the /api/tags and /api/chat payloads (snake_case keys like
    // parameter_size map to C# fields of the same name).
    [Serializable]
    public class OllamaModelInfo
    {
        public string name;        // tag as shown by the user, e.g. "qwen2.5-coder:3b"
        public string model;       // canonical model id
        public long size;          // on-disk size in bytes
        public OllamaModelDetails details;
    }

    [Serializable]
    public class OllamaModelDetails
    {
        public string family;
        public string parameter_size;
        public string quantization_level;
    }

    [Serializable]
    public class OllamaTagsResponse
    {
        public List<OllamaModelInfo> models = new List<OllamaModelInfo>();
    }

    /// <summary>
    /// Provider-neutral chat message. <see cref="OllamaClient"/> serializes
    /// this for Ollama's /api/chat; <see cref="OpenAIClient"/> reshapes it for
    /// /chat/completions. The extra fields beyond Ollama's own protocol exist
    /// so a single conversation list can round-trip through either provider:
    /// <see cref="tool_call_id"/> and <see cref="tool_calls"/> carry the
    /// OpenAI assistant→tool pairing contract, which Ollama simply ignores on
    /// send and its responses never populate.
    ///
    /// <see cref="images"/> (image attachments) carries the base64 payloads of
    /// a user-attached screenshot/file. Each provider renders it in its own
    /// wire form: Ollama keeps the <c>"images"</c> array on the message
    /// itself, OpenAI reshapes it into <c>content</c> parts with
    /// <c>image_url</c> data URIs. Only user messages ever carry images.
    /// </summary>
    [Serializable]
    public class OllamaChatMessage
    {
        public string role;        // "system" | "user" | "assistant" | "tool"
        public string content;
        public string tool_name;   // set on tool-result messages (Ollama 0.4x)
        public string name;        // legacy field some Ollama builds use for tool results
        public string tool_call_id;    // OpenAI tool-result ↔ assistant.tool_calls[].id link
        public List<OllamaToolCall> tool_calls; // assistant messages that requested tools (OpenAI)
        public List<string> images;  // base64-encoded attachments (vision models only)

        public OllamaChatMessage() { }

        public OllamaChatMessage(string role, string content)
        {
            this.role = role;
            this.content = content;
        }
    }

    [Serializable]
    public class OllamaChatRequest
    {
        public string model;
        public List<OllamaChatMessage> messages = new List<OllamaChatMessage>();
        public bool stream = true;
        // The "tools" array is injected into the serialized payload by
        // OllamaClient (see SendChatAsync) because tool schemas are arbitrary
        // nested JSON that JsonUtility cannot express as fields.
    }

    [Serializable]
    public class OllamaToolCall
    {
        public string id;          // OpenAI call id — links the tool result back to this call
        public int index;          // OpenAI streaming position of this call within the response
        public OllamaToolFunction function;
    }

    [Serializable]
    public class OllamaToolFunction
    {
        public string name;
        // Raw arguments as a JSON object (Ollama) — JsonUtility cannot bind it
        // as a typed field, so OllamaClient stores the extracted raw text here.
        // It is not serialized into either provider's wire payload: Ollama does
        // not echo arguments back, and OpenAIClient re-encodes it as a JSON
        // string when building the request (see OpenAIClient.BuildRequestPayload).
        public string argumentsJson;
        // OpenAI response binding only: a full (non-streamed) completion carries
        // function.arguments as a JSON *string*. The streaming path uses
        // OpenAIToolFunctionDelta.arguments instead, and Ollama's raw-extraction
        // path never touches this field — so it is null for local turns.
        public string arguments;
    }

    // ---- OpenAI /chat/completions response DTOs (Phase 7 cloud provider) ----
    // The OpenAI streaming wire shape differs from Ollama: each SSE "data:" line
    // is {"choices":[{"delta":{...}}]} where content and tool-call fragments live
    // under choices[0].delta. These are regular nested objects (the tool-call
    // "arguments" is a JSON *string* fragment in the stream), so — unlike Ollama
    // tool calls — JsonUtility binds them directly and no raw-line scraping is
    // needed. Kept in this file alongside the Ollama DTOs as the project's
    // shared chat wire types.

    // A streamed increment: text and/or one tool-call fragment.
    [Serializable]
    public class OpenAIDelta
    {
        public string content;
        public List<OpenAIToolCallDelta> tool_calls;
    }

    [Serializable]
    public class OpenAIChoice
    {
        public OpenAIDelta delta;            // streaming chunks
        public OllamaChatMessage message;    // non-streamed full completion
        public string finish_reason;
    }

    // One OpenAI stream line: {"id":"...","choices":[{...}],...}. The top-level
    // "error" (a bare string on some servers) is surfaced like Ollama's.
    [Serializable]
    public class OpenAIChatChunk
    {
        public List<OpenAIChoice> choices;
        public string error;
    }

    // A single tool-call fragment: carries a 0-based index within this
    // response's tool calls, an id (present on the first fragment), and a
    // function whose name/arguments are incremental JSON fragments.
    [Serializable]
    public class OpenAIToolCallDelta
    {
        public string id;
        public int index;
        public OpenAIToolFunctionDelta function;
    }

    [Serializable]
    public class OpenAIToolFunctionDelta
    {
        public string name;       // fragment (usually the full name on one chunk)
        public string arguments;  // fragment — a JSON-encoded string piece
    }

    // A non-SSE bare-JSON error body: {"error":{"message":"..."}}.
    [Serializable]
    public class OpenAIErrorBody
    {
        public OpenAIErrorDetail error;
    }

    [Serializable]
    public class OpenAIErrorDetail
    {
        public string message;
    }

    // One NDJSON line of a streamed /api/chat response. On request failures
    // Ollama may answer with {"error": "..."} instead of an HTTP error code,
    // so the field is surfaced explicitly.
    [Serializable]
    public class OllamaChatChunk
    {
        public OllamaChatMessage message;
        public List<OllamaToolCall> tool_calls;
        public bool done;
        public string error;
    }
}
