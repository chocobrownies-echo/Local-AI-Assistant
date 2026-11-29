namespace UnityLocalAssistant
{
    /// <summary>
    /// Which inference backend a chat turn runs on. The two backends share one
    /// request/response shape (<see cref="IChatProvider"/>), so the chat loop,
    /// tool execution and conversation history are identical regardless of
    /// where the model runs — switching is a configuration choice, not a code
    /// change.
    ///
    /// Phase 7 rationale: a 4 GB VRAM card can only afford a small local model
    /// with an 8192-token context, which overflows on multi-turn agent work
    /// (planner → retriever → coder → reviewer over several large scripts).
    /// <see cref="Cloud"/> routes exactly that heavy work to an
    /// OpenAI-compatible endpoint without loading any model locally.
    /// </summary>
    public enum ProviderKind
    {
        Local, // Ollama at http://localhost:11434
        Cloud, // OpenAI-compatible /chat/completions endpoint
    }

    /// <summary>
    /// Provider-neutral chat completion interface. Implementations must be
    /// fully asynchronous (awaitable, cancellable via
    /// <paramref name="ct" /> on <see cref="SendChatAsync" />), forward
    /// streamed content tokens to <paramref name="onToken" /> as they arrive,
    /// and return tool calls in <see cref="ChatTurnResult.ToolCalls" /> for
    /// the caller to validate and execute — the provider itself never runs
    /// tools.
    /// </summary>
    public interface IChatProvider
    {
        /// <summary>Human-readable label for the UI, e.g. "ollama (local)" or a cloud model id.</summary>
        string DisplayName { get; }

        /// <summary>
        /// One completion over a conversation. <paramref name="toolsJson" />,
        /// when non-null, is a JSON array of OpenAI-style tool definitions the
        /// provider must present to the model; the provider may answer with
        /// tool calls instead of text in that case.
        /// <paramref name="numCtx"/> / <paramref name="numPredict"/> (Phase 9)
        /// size the model's context window and answer length; defaults keep
        /// the legacy 8192/2048 so existing call sites are unchanged. Only
        /// the local provider consumes them — the cloud endpoint owns its own
        /// window and ignores the values.
        /// </summary>
        System.Threading.Tasks.Task<ChatTurnResult> SendChatAsync(string model,
            System.Collections.Generic.IReadOnlyList<OllamaChatMessage> messages,
            System.Action<string> onToken,
            System.Threading.CancellationToken ct,
            string toolsJson = null,
            int numCtx = 8192,
            int numPredict = 2048);
    }
}
