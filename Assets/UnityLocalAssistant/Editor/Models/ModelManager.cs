using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Model discovery and caching on top of <see cref="OllamaClient"/>.
    /// The model list always comes from the live GET /api/tags response —
    /// nothing is treated as installed until Ollama reports it.
    /// </summary>
    public sealed class ModelManager
    {
        private readonly OllamaClient _client;
        private List<OllamaModelInfo> _models = new List<OllamaModelInfo>();

        public ModelManager(OllamaClient client)
        {
            _client = client;
        }

        public bool IsConnected { get; private set; }
        public string LastError { get; private set; }
        public IReadOnlyList<OllamaModelInfo> Models { get { return _models; } }

        /// <summary>Re-queries /api/tags. Returns true when Ollama answered successfully.</summary>
        public async Task<bool> RefreshAsync(CancellationToken ct)
        {
            try
            {
                List<OllamaModelInfo> models = await _client.ListModelsAsync(ct);
                _models = models ?? new List<OllamaModelInfo>();
                IsConnected = true;
                LastError = null;
                Debug.Log($"[UnityLocalAssistant] Ollama connected — {_models.Count} model(s) available.");
                return true;
            }
            catch (OperationCanceledException)
            {
                IsConnected = false;
                LastError = "no response within the timeout (is Ollama running at " + OllamaClient.DefaultBaseUrl + "?)";
                return false;
            }
            catch (Exception ex)
            {
                IsConnected = false;
                LastError = ex.Message;
                return false;
            }
        }

        /// <summary>Finds a model by tag name or canonical id, or null when absent.</summary>
        public OllamaModelInfo FindModel(string name)
        {
            return _models.Find(m => m.name == name || m.model == name);
        }
    }
}
