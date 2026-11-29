using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Read-only project explorer. Everything is rooted inside Assets/ — the
    /// tool can never see or touch anything outside the Unity project.
    /// Generated and third-party example folders are skipped by default.
    /// </summary>
    public static class ProjectExplorer
    {
        // Third-party demos / examples that carry no signal for project
        // questions and would only waste model context.
        public static readonly string[] ExcludedFolders =
        {
            "Assets/TextMesh Pro",
            "Assets/TutorialInfo",
            "Assets/EasyRoads3D scenes",
            "Assets/_Recovery"
        };

        public static bool IsExcluded(string assetPath)
        {
            string p = assetPath.Replace('\\', '/');
            foreach (string folder in ExcludedFolders)
            {
                if (p.StartsWith(folder + "/", System.StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p, folder, System.StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>Lists immediate children of an asset folder (read-only).</summary>
        public static string ListDirectory(string assetPath, int maxEntries, out string error)
        {
            error = null;
            string fullPath = Path.GetFullPath(assetPath);
            if (!Directory.Exists(fullPath))
            {
                error = "folder not found: " + assetPath;
                return null;
            }

            var lines = new List<string>();
            try
            {
                foreach (string dir in Directory.GetDirectories(fullPath).OrderBy(d => d))
                {
                    string name = Path.GetFileName(dir);
                    lines.Add("[dir]  " + assetPath.TrimEnd('/') + "/" + name);
                    if (lines.Count >= maxEntries) return string.Join("\n", lines);
                }
                foreach (string file in Directory.GetFiles(fullPath).OrderBy(f => f))
                {
                    if (file.EndsWith(".meta", System.StringComparison.OrdinalIgnoreCase)) continue;
                    var info = new FileInfo(file);
                    lines.Add(string.Format("[file] {0}/{1}  ({2:0.#} KB)",
                        assetPath.TrimEnd('/'), Path.GetFileName(file), info.Length / 1024.0));
                    if (lines.Count >= maxEntries) return string.Join("\n", lines);
                }
            }
            catch (System.Exception ex)
            {
                error = ex.Message;
                return null;
            }

            return lines.Count > 0 ? string.Join("\n", lines) : "(empty folder)";
        }

        /// <summary>
        /// Searches asset file names (and MonoScript names) via AssetDatabase,
        /// excluding third-party demo folders. Returns "path (type)" lines.
        /// </summary>
        public static string SearchAssetsByName(string query, int maxResults, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(query))
            {
                error = "query is required";
                return null;
            }

            // Phase 4A / F3: the query goes straight into AssetDatabase.FindAssets,
            // whose ':'-prefixed tokens (t:, l:, glob:, …) are filter syntax that
            // could widen enumeration. Ordinary asset names on Windows can never
            // contain ':', so any ':' here is filter syntax — reject it outright.
            if (query.Contains(':'))
            {
                error = "AssetDatabase filter syntax (t:, l:, glob:, …) is not allowed — use a plain name or keyword";
                return null;
            }
            if (query.Length > 200)
            {
                error = "query too long (max 200 characters)";
                return null;
            }

            string[] guids = AssetDatabase.FindAssets(query);
            var lines = new List<string>();
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", System.StringComparison.OrdinalIgnoreCase)) continue;
                if (IsExcluded(path)) continue;

                // Prefer informative types; fall back to extension.
                var obj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
                string type = obj != null ? obj.GetType().Name : Path.GetExtension(path).TrimStart('.');
                lines.Add(path + "  (" + type + ")");
                if (lines.Count >= maxResults) break;
            }

            return lines.Count > 0
                ? string.Join("\n", lines)
                : "no assets matching '" + query + "' (search covers asset names in Assets/, excluding demo folders)";
        }
    }
}
