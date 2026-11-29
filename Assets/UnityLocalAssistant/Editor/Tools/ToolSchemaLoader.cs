using UnityEngine;

namespace UnityLocalAssistant.Tools
{
    public static class ToolSchemaLoader
    {
        private static string _cachedToolsJson;

        public static string GetToolsJson()
        {
            if (!string.IsNullOrEmpty(_cachedToolsJson))
                return _cachedToolsJson;

            // Membaca file tool_definitions.json di folder Editor/Resources
            TextAsset jsonAsset = Resources.Load<TextAsset>("tool_definitions");
            if (jsonAsset == null)
            {
                Debug.LogError("[UnityLocalAssistant] File 'tool_definitions.json' tidak ditemukan di Editor/Resources!");
                return "[]";
            }

            _cachedToolsJson = jsonAsset.text;
            return _cachedToolsJson;
        }
    }
}