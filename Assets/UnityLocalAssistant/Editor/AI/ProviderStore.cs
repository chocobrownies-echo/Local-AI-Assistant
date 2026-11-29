using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Wire protocol a custom provider speaks. Only <see cref="OpenAICompatible" />
    /// and <see cref="OllamaNative" /> have a live client behind them
    /// (OpenAIClient / OllamaClient); <see cref="AnthropicMessages" /> is stored
    /// for providers that expose the Anthropic shape and is routed through the
    /// OpenAI-compatible client, which is the only HTTP client in this project.
    /// </summary>
    public enum ApiFormat
    {
        OpenAICompatible,   // /v1/chat/completions
        AnthropicMessages,  // /v1/messages
        OllamaNative,       // /api/chat
    }

    /// <summary>
    /// One model id inside a provider's configured model list, with optional
    /// capability tags rendered as pill badges in the UI ("Vision", "Tools",
    /// "Local").
    /// </summary>
    [Serializable]
    public class ModelEntry
    {
        public string id = string.Empty;
        public List<string> tags = new List<string>();

        public ModelEntry() { }

        public ModelEntry(string id)
        {
            this.id = id;
        }
    }

    /// <summary>
    /// One provider (built-in local Ollama, or a user-managed custom endpoint)
    /// as shown in the Model settings view. Serialized to EditorPrefs as JSON
    /// (see <see cref="ProviderStore" />); one instance per provider.
    /// </summary>
    [Serializable]
    public class ProviderConfig
    {
        public string id = string.Empty;
        public string name = string.Empty;
        public string baseUrl = string.Empty;
        public ApiFormat apiFormat = ApiFormat.OpenAICompatible;
        // Stored (masked in the UI). An empty value falls back to the
        // environment variable named by ProviderStore.LegacyEnvVarName.
        public string apiKey = string.Empty;
        public bool isEnabled = true;
        public bool isBuiltIn = false;   // the local Ollama entry — never deletable
        public string selectedModel = string.Empty;
        public List<ModelEntry> models = new List<ModelEntry>();

        // Phase 9 context-budget overrides (0 = "use the tier default" for
        // every numeric field). budgetOverride is -1 = auto (cloud → Large,
        // local → from the model's Ollama parameter_size), 0 = Compact,
        // 1 = Large. Stored as ints because JsonUtility round-trips enums
        // only on declared enum fields and -1 (auto) is not an enum value.
        public int budgetOverride = -1;
        public int numCtx = 0;
        public int numPredict = 0;
        public int maxToolTurns = 0;
        public int maxToolResultChars = 0;
        public int retrievalBudgetChars = 0;

        /// <summary>Deep copy via the same JSON round-trip the store uses.</summary>
        public ProviderConfig Clone()
        {
            return JsonUtility.FromJson<ProviderConfig>(JsonUtility.ToJson(this));
        }

        public static ProviderConfig CreateBuiltInOllama()
        {
            return new ProviderConfig
            {
                id = ProviderStore.BuiltInOllamaId,
                name = "Ollama",
                baseUrl = OllamaClient.DefaultBaseUrl,
                apiFormat = ApiFormat.OllamaNative,
                apiKey = string.Empty,
                isEnabled = true,
                isBuiltIn = true,
                selectedModel = AssistantWindow.PreferredDefaultModel,
            };
        }
    }

    /// <summary>
    /// Reasoning-effort level shown in the model-selector popover footer.
    /// Persisted to EditorPrefs; cycles with the Ctrl+T window shortcut.
    /// </summary>
    public enum EffortLevel
    {
        Low = 0,
        Medium = 1,
        High = 2,
        Max = 3,
    }

    /// <summary>
    /// Persistence + migration for the multi-provider model configuration.
    ///
    /// Everything lives in EditorPrefs (editor-only, never ships in a player
    /// build): the provider list as one JSON blob (<c>ula.providers.json</c>),
    /// the active provider id, and the effort level. On first run the Phase 7
    /// single cloud endpoint (the legacy <c>ula.cloud.*</c> prefs) is migrated
    /// into a "DeepSeek" custom provider so an existing setup keeps working
    /// unchanged, and the built-in local Ollama entry is always present.
    /// </summary>
    public static class ProviderStore
    {
        public const string BuiltInOllamaId = "ula-ollama-built-in";
        private const string MigratedDeepSeekId = "ula-cloud-deepseek";

        private const string PrefProviders = "ula.providers.json";
        private const string PrefActiveProvider = "ula.active.provider";
        private const string PrefEffort = "ula.effort";

        /// <summary>
        /// Environment-variable fallback for a provider without a stored API
        /// key (kept from the Phase 7 cloud provider so a rotated key never
        /// has to be re-typed into the editor).
        /// </summary>
        public const string LegacyEnvVarName = "UNITY_LOCAL_ASSISTANT_CLOUD_API_KEY";

        public static readonly List<string> ApiFormatNames = new List<string>
        {
            "OpenAI Compatible (/v1/chat/completions)",
            "Anthropic Messages (/v1/messages)",
            "Ollama Native (/api/chat)",
        };

        /// <summary>Loads (and, on first run, migrates) the provider list.</summary>
        public static List<ProviderConfig> Load()
        {
            EnsureMigrated();
            string json = EditorPrefs.GetString(PrefProviders, string.Empty);
            var parsed = string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<ProviderConfigList>(json);
            var list = parsed != null && parsed.providers != null
                ? parsed.providers
                : new List<ProviderConfig>();

            if (list.Find(p => p != null && p.id == BuiltInOllamaId) == null)
            {
                list.Insert(0, ProviderConfig.CreateBuiltInOllama());
                Save(list);
            }
            return list;
        }

        public static void Save(List<ProviderConfig> providers)
        {
            var list = new ProviderConfigList { providers = providers ?? new List<ProviderConfig>() };
            EditorPrefs.SetString(PrefProviders, JsonUtility.ToJson(list));
        }

        public static ProviderConfig Find(List<ProviderConfig> providers, string id)
        {
            if (providers == null || string.IsNullOrEmpty(id)) return null;
            return providers.Find(p => p != null && p.id == id);
        }

        /// <summary>The provider the next chat turn runs on (falls back to Ollama).</summary>
        public static string ActiveProviderId
        {
            get { return EditorPrefs.GetString(PrefActiveProvider, BuiltInOllamaId); }
            set { EditorPrefs.SetString(PrefActiveProvider, value ?? BuiltInOllamaId); }
        }

        /// <summary>Reasoning effort, clamped to the enum range on read.</summary>
        public static EffortLevel Effort
        {
            get
            {
                int v = EditorPrefs.GetInt(PrefEffort, 1);
                if (v < 0 || v > 3) v = 1;
                return (EffortLevel)v;
            }
            set { EditorPrefs.SetInt(PrefEffort, (int)value); }
        }

        /// <summary>
        /// The key an <see cref="OpenAIClient"/> built from this provider uses:
        /// the stored EditorPrefs key, or the environment variable when the
        /// provider stores none.
        /// </summary>
        public static string EffectiveApiKey(ProviderConfig p)
        {
            if (p != null && !string.IsNullOrEmpty(p.apiKey)) return p.apiKey;
            return System.Environment.GetEnvironmentVariable(LegacyEnvVarName) ?? string.Empty;
        }

        /// <summary>
        /// Resolves the effective <see cref="AssistantBudget"/> for one chat
        /// turn on this provider. <paramref name="autoTier"/> is the tier
        /// detected for the selected model (cloud → Large; local → from its
        /// Ollama parameter_size). The provider's manual tier override
        /// (budgetOverride 0/1) wins over auto; each numeric override (0 =
        /// unset) wins over the tier defaults, per-field, and everything is
        /// clamped to sane floors by <see cref="AssistantBudget.Resolve"/>.
        /// </summary>
        public static AssistantBudget EffectiveBudget(ProviderConfig p, BudgetTier autoTier)
        {
            BudgetTier tier = autoTier;
            if (p != null && (p.budgetOverride == 0 || p.budgetOverride == 1))
                tier = (BudgetTier)p.budgetOverride;
            if (p == null)
                return AssistantBudget.Resolve(tier, 0, 0, 0, 0, 0);
            return AssistantBudget.Resolve(tier,
                p.numCtx, p.numPredict, p.maxToolTurns,
                p.maxToolResultChars, p.retrievalBudgetChars);
        }

        /// <summary>The tier the auto-detection produced (ignores overrides).</summary>
        public static string DescribeAutoTier(BudgetTier autoTier)
        {
            return autoTier == BudgetTier.Large ? "Large (≥4B / cloud)" : "Compact (≤4B / unknown)";
        }

        /// <summary>True when a custom provider has enough config to chat.</summary>
        public static bool IsReady(ProviderConfig p)
        {
            if (p == null || p.isBuiltIn) return false;
            return !string.IsNullOrEmpty(p.baseUrl) &&
                   !string.IsNullOrEmpty(EffectiveApiKey(p)) &&
                   p.models != null && p.models.Count > 0;
        }

        /// <summary>Human-readable readiness state for the settings card footer.</summary>
        public static string ReadinessMessage(ProviderConfig p)
        {
            if (p == null) return string.Empty;
            if (p.isBuiltIn) return string.Empty;
            if (!p.isEnabled) return "Disabled";
            var missing = new List<string>();
            if (string.IsNullOrEmpty(p.baseUrl)) missing.Add("base URL");
            if (string.IsNullOrEmpty(EffectiveApiKey(p))) missing.Add("API key");
            if (p.models == null || p.models.Count == 0) missing.Add("at least one model");
            return missing.Count == 0
                ? "Ready"
                : "Incomplete — set " + string.Join(", ", missing);
        }

        // ---- first-run migration ----

        /// <summary>
        /// On the very first run (no providers blob yet) migrates the Phase 7
        /// single cloud endpoint into a "DeepSeek" custom provider and creates
        /// the built-in Ollama entry. Runs at most once; afterwards the blob is
        /// the single source of truth.
        /// </summary>
        private static void EnsureMigrated()
        {
            if (EditorPrefs.HasKey(PrefProviders)) return;

            var list = new List<ProviderConfig> { ProviderConfig.CreateBuiltInOllama() };

            var deepseek = new ProviderConfig
            {
                id = MigratedDeepSeekId,
                name = "DeepSeek",
                baseUrl = ProviderSettings.BaseUrl,
                apiFormat = ApiFormat.OpenAICompatible,
                apiKey = ProviderSettings.ApiKey,
                isEnabled = true,
            };
            if (!string.IsNullOrEmpty(ProviderSettings.Model))
            {
                deepseek.models.Add(new ModelEntry(ProviderSettings.Model));
                deepseek.selectedModel = ProviderSettings.Model;
            }
            list.Add(deepseek);
            Save(list);

            // The old ☁ Cloud toggle expressed "default to the cloud provider";
            // carry that over as the active provider.
            EditorPrefs.SetString(PrefActiveProvider,
                ProviderSettings.Enabled ? deepseek.id : BuiltInOllamaId);
        }

        [Serializable]
        private class ProviderConfigList
        {
            public List<ProviderConfig> providers = new List<ProviderConfig>();
        }
    }
}
