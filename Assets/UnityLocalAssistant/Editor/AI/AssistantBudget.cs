using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Capability tier for the context budgets. Phase 9 (2026-11-26): the
    /// original numbers were tuned for a 4 GB VRAM card running a ≤4B local
    /// model (Phase 4A), and they were applied to EVERY provider — a cloud
    /// model with a 128k window and a 7B+ local model got the same tight
    /// budgets as a 3B coder. Tier <see cref="Compact"/> keeps those proven
    /// small-model values; tier <see cref="Large"/> lifts them for models
    /// that can actually use the extra context.
    /// </summary>
    public enum BudgetTier
    {
        Compact, // small local model (≤4B / MoE-small / unknown) — status quo
        Large,   // cloud model or local ≥4B — lifted budgets
    }

    /// <summary>
    /// The single choke-point for every context budget the agent loop applies
    /// to a chat turn:
    ///  - <see cref="NumCtx"/> / <see cref="NumPredict"/> → Ollama request options
    ///    (the cloud provider ignores them — its endpoint owns the window).
    ///  - <see cref="MaxToolTurns"/> → tool-call loop cap in AssistantWindow.
    ///  - <see cref="MaxToolResultChars"/> → per-tool-result truncation cap.
    ///  - <see cref="RetrievalBudgetChars"/> → ContextRetriever.BuildEvidence budget.
    /// Values are per-turn, resolved once in AssistantWindow.OnSendClicked from
    /// the model's tier plus the per-provider overrides in Model settings.
    /// </summary>
    public struct AssistantBudget
    {
        public int NumCtx;                 // tokens — Ollama options.num_ctx
        public int NumPredict;             // tokens — Ollama options.num_predict
        public int MaxToolTurns;           // tool-call loop cap per answer
        public int MaxToolResultChars;     // per tool result, before the trailer
        public int RetrievalBudgetChars;   // evidence block char budget

        /// <summary>
        /// Proven small-model values — exactly the Phase 4A/7 hardcodes
        /// (num_ctx 8192, num_predict 2048, 4 tool turns, 2400 chars per
        /// result, 4500 chars of retrieval evidence).
        /// </summary>
        public static readonly AssistantBudget CompactDefaults = new AssistantBudget
        {
            NumCtx = 8192,
            NumPredict = 2048,
            MaxToolTurns = 4,
            MaxToolResultChars = 2400,
            RetrievalBudgetChars = 4500,
        };

        /// <summary>
        /// Default for a large context window: doubled where the Phase 7
        /// overflow rationale applies (the whole point of the cloud tier was
        /// that agent work overflowed 8192 tokens), lifted where the old cap
        /// was arbitrary. Still conservative enough for a 6-8 GB card.
        /// </summary>
        public static readonly AssistantBudget LargeDefaults = new AssistantBudget
        {
            NumCtx = 16384,
            NumPredict = 4096,
            MaxToolTurns = 8,
            MaxToolResultChars = 6000,
            RetrievalBudgetChars = 9000,
        };

        /// <summary>The untouched defaults for a tier.</summary>
        public static AssistantBudget DefaultsFor(BudgetTier tier)
        {
            return tier == BudgetTier.Large ? LargeDefaults : CompactDefaults;
        }

        /// <summary>
        /// Parses an Ollama <c>details.parameter_size</c> string ("7b", "70b",
        /// "8x7b", "e4b", …) into an approximate dense-equivalent parameter
        /// count in billions. Matrix-style "NxMb" names multiply out.
        /// MoE-expert styles ("e4b"), quantization-only strings and empty
        /// values yield 0 = "cannot be determined".
        /// </summary>
        public static float ParseParameterSizeB(string parameterSize)
        {
            if (string.IsNullOrEmpty(parameterSize)) return 0f;
            string s = parameterSize.Trim().ToLowerInvariant();

            // Matrix naming: "8x7b" → 56B.
            int x = s.IndexOf('x');
            if (x > 0)
            {
                string left = s.Substring(0, x);
                string right = s.Substring(x + 1);
                float a = ParseOne(left);
                float b = ParseOne(right);
                if (a > 0f && b > 0f) return a * b;
                return 0f;
            }
            return ParseOne(s);
        }

        static float ParseOne(string s)
        {
            // Strip a trailing "b" (billions) if present; anything else
            // (e.g. "e4b" with no digit right after a unit boundary is fine,
            // but "1.5t" terabytes-style or pure "e4b" MoE tags without a
            // recognizable dense size) must not be guessed at.
            int i = 0;
            int dot = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (c >= '0' && c <= '9') i++;
                else if (c == '.' && dot == 0) { dot = 1; i++; }
                else break;
            }
            if (i == 0) return 0f; // no leading digits — not a size
            float v;
            if (!float.TryParse(s.Substring(0, i), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out v))
                return 0f;
            return v;
        }

        /// <summary>
        /// Automatic tier from a local model's Ollama details: ≥4B dense-
        /// equivalent → Large; below 4B or undeterminable (MoE "e4b" tags,
        /// missing field) → Compact, because those profiles are the ones the
        /// compact budgets were built for. Cloud models never reach this —
        /// they are always Large by provider type.
        /// </summary>
        public static BudgetTier TierForParameterSize(float billions)
        {
            return billions >= 4f ? BudgetTier.Large : BudgetTier.Compact;
        }

        /// <summary>
        /// Resolves the effective budget: the tier's defaults with any
        /// non-zero per-provider override applied per-field (0 = "use the
        /// tier default"). Also clamps everything to sane minimums so a
        /// mistyped 0/1 in settings cannot produce a 0-turn loop or an
        /// empty-context request.
        /// </summary>
        public static AssistantBudget Resolve(BudgetTier tier,
            int numCtx, int numPredict, int maxToolTurns,
            int maxToolResultChars, int retrievalBudgetChars)
        {
            var b = DefaultsFor(tier);
            if (numCtx > 0) b.NumCtx = numCtx;
            if (numPredict > 0) b.NumPredict = numPredict;
            if (maxToolTurns > 0) b.MaxToolTurns = maxToolTurns;
            if (maxToolResultChars > 0) b.MaxToolResultChars = maxToolResultChars;
            if (retrievalBudgetChars > 0) b.RetrievalBudgetChars = retrievalBudgetChars;

            // Hard floors (independent of tier): below these the agent loop
            // stops working at all, which is a settings mistake, not a tier.
            b.NumCtx = Mathf.Clamp(b.NumCtx, 2048, 262144);
            b.NumPredict = Mathf.Clamp(b.NumPredict, 256, 65536);
            b.MaxToolTurns = Mathf.Clamp(b.MaxToolTurns, 1, 32);
            b.MaxToolResultChars = Mathf.Clamp(b.MaxToolResultChars, 500, 200000);
            b.RetrievalBudgetChars = Mathf.Clamp(b.RetrievalBudgetChars, 500, 200000);
            return b;
        }
    }
}
