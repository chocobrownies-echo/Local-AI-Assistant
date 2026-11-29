using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Exports this plugin (Assets/UnityLocalAssistant) as a redistributable
    /// .unitypackage. The package file name deliberately does not contain
    /// "Unity" so it can be shared without advertising the engine.
    ///
    /// Output: &lt;project root&gt;/Local-AI-Assistant.unitypackage
    /// (matches the *.unitypackage entry in .gitignore, so the artifact
    /// is never committed).
    ///
    /// Uses the path-based ExportPackage overload on purpose: Unity 6000
    /// marks Object.GetInstanceID obsolete-as-error, so the instance-id
    /// overload is not usable.
    /// </summary>
    public static class PackageExporter
    {
        private const string PluginRoot = "Assets/UnityLocalAssistant";
        private const string OutputName = "Local-AI-Assistant.unitypackage";

        // Accidentally-created junk files that must never ship in the package.
        private static readonly string[] ExcludedAssets =
        {
            "Assets/UnityLocalAssistant/'",
            "Assets/UnityLocalAssistant/'+e.message",
            "Assets/UnityLocalAssistant/500",
        };

        [MenuItem("Window/Unity Local AI Assistant Export Package")]
        public static void ExportPackage()
        {
            var guids = AssetDatabase.FindAssets("", new[] { PluginRoot });
            var exportPaths = new List<string>();
            int excluded = 0;

            foreach (var guid in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;
                if (System.Array.IndexOf(ExcludedAssets, path) >= 0)
                {
                    excluded++;
                    continue;
                }
                exportPaths.Add(path);
            }

            var projectRoot = Path.GetFullPath(
                Path.Combine(Application.dataPath, ".."));
            var outputPath = Path.Combine(projectRoot, OutputName);

            // Recurse: sweeps in any children not explicitly listed.
            // .meta files are included by default, so GUIDs survive import.
            AssetDatabase.ExportPackage(exportPaths.ToArray(), outputPath,
                ExportPackageOptions.Recurse);

            if (File.Exists(outputPath))
            {
                var sizeMb = new FileInfo(outputPath).Length / (1024f * 1024f);
                Debug.Log($"[PackageExporter] Wrote {outputPath} " +
                          $"({exportPaths.Count} assets, {excluded} excluded, {sizeMb:F1} MB).");
                if (EditorUtility.DisplayDialog(
                        "Package exported",
                        $"Local-AI-Assistant.unitypackage\n" +
                        $"{exportPaths.Count} assets, {excluded} junk file(s) excluded, {sizeMb:F1} MB\n\n" +
                        $"Save location:\n{outputPath}\n\nOpen the folder in Explorer?",
                        "Open Folder", "Close"))
                {
                    System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{outputPath}\"");
                }
            }
            else
            {
                Debug.LogError($"[PackageExporter] Export failed — {outputPath} was not created.");
                EditorUtility.DisplayDialog("Package export failed",
                    $"{outputPath} was not created.", "OK");
            }
        }
    }
}
