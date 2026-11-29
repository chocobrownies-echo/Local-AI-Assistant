using UnityEditor;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Persistent configuration for the Phase 7 cloud overflow provider,
    /// stored in EditorPrefs (editor-only, never ships in a player build).
    ///
    /// Security (operational rule 11): the API key is never written to the
    /// console or into model payloads — only the Authorization header. The UI
    /// exposes a masked field; a non-empty <see cref="ApiKey"/> may instead be
    /// pulled from the <see cref="EnvVarName"/> environment variable via
    /// <see cref="ApiKeyFromEnv"/> so a key can stay out of EditorPrefs
    /// entirely.
    /// </summary>
    public static class ProviderSettings
    {
        public const string EnvVarName = "UNITY_LOCAL_ASSISTANT_CLOUD_API_KEY";

        private const string PrefEnabled = "ula.cloud.enabled";
        private const string PrefBaseUrl = "ula.cloud.base_url";
        private const string PrefModel = "ula.cloud.model";
        private const string PrefApiKey = "ula.cloud.api_key";

        public const string DefaultCloudModel = "deepseek-chat";

        /// <summary>Whether new conversations default to the cloud provider.</summary>
        public static bool Enabled
        {
            get { return EditorPrefs.GetBool(PrefEnabled, false); }
            set { EditorPrefs.SetBool(PrefEnabled, value); }
        }

        /// <summary>
        /// Base URL of the OpenAI-compatible API — the URL up to (and including)
        /// <c>/v1</c>; the client appends <c>/chat/completions</c>.
        /// </summary>
        public static string BaseUrl
        {
            get { return EditorPrefs.GetString(PrefBaseUrl, "https://api.deepseek.com/v1"); }
            set { EditorPrefs.SetString(PrefBaseUrl, (value ?? string.Empty).Trim()); }
        }

        /// <summary>Model id sent as "model" (free text — provider-specific).</summary>
        public static string Model
        {
            get { return EditorPrefs.GetString(PrefModel, DefaultCloudModel); }
            set { EditorPrefs.SetString(PrefModel, value ?? string.Empty); }
        }

        /// <summary>API key (masked in the UI). Empty when unset or env-sourced.</summary>
        public static string ApiKey
        {
            get { return EditorPrefs.GetString(PrefApiKey, string.Empty); }
            set { EditorPrefs.SetString(PrefApiKey, value ?? string.Empty); }
        }

        /// <summary>
        /// The key the active <see cref="OpenAIClient"/> should use: the
        /// EditorPrefs key, or the environment variable when that is set (the
        /// env var wins, so a rotated key does not require an EditorPrefs edit).
        /// </summary>
        public static string EffectiveApiKey
        {
            get
            {
                string env = System.Environment.GetEnvironmentVariable(EnvVarName);
                return string.IsNullOrEmpty(env) ? ApiKey : env;
            }
        }

        /// <summary>True when the cloud provider has enough config to be used.</summary>
        public static bool IsCloudConfigured
        {
            get
            {
                string base_ = BaseUrl;
                return base_.Length > 0 && !string.IsNullOrEmpty(Model) &&
                       !string.IsNullOrEmpty(EffectiveApiKey);
            }
        }

        /// <summary>
        /// Masks a key for display: shows the last four characters only. An
        /// empty key yields the empty string.
        /// </summary>
        public static string MaskedKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;
            string tail = key.Length <= 4 ? key : key.Substring(key.Length - 4);
            return "••••" + tail;
        }

        /// <summary>
        /// Clears only the stored API key (leaves base URL / model / enabled).
        /// Called after reading an env-var key into the field, or by the user
        /// via the "remove stored key" action.
        /// </summary>
        public static void ClearStoredKey()
        {
            EditorPrefs.SetString(PrefApiKey, string.Empty);
        }

        /// <summary>True when an API key is currently stored in EditorPrefs.</summary>
        public static bool HasStoredKey
        {
            get { return !string.IsNullOrEmpty(EditorPrefs.GetString(PrefApiKey)); }
        }
    }
}
