using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityLocalAssistant.Editor.Context;
using UnityLocalAssistant.Tools;

namespace UnityLocalAssistant
{
    /// <summary>What a tool produces: text for the model + a short UI line.</summary>
    public sealed class ToolOutcome
    {
        public string ForModel;
        public string Display;
    }

    /// <summary>
    /// The validated tool layer exposed to the model.
    ///
    /// Safety model:
    /// - Fixed tool names only — anything else is refused before execution.
    /// - Arguments are parsed per-tool with JsonUtility; malformed JSON is
    ///   refused instead of executed.
    /// - Paths must be project-relative under Assets/, exist in the asset
    ///   database, and contain no traversal; script reads accept .cs only.
    /// - Every inspection tool is a pure read: no writes, no execution.
    /// - propose_change (Phase 4B) registers an IN-MEMORY proposal only —
    ///   it never writes to disk; applying an approved change is a separate
    ///   user action in the review panel (ProposalApplier), unreachable here.
    /// </summary>
    public static class ToolRegistry
    {
        // Hard ceilings (Phase 4A / F1): the model may LOWER these via its
        // arguments but can never raise them — they are clamped here
        // independently of model output.
        public const int MaxListEntries = 100;
        public const int MaxSearchResults = 25;
        public const int MaxConsoleEntries = 50;

        // Phase 4A / F2: reject oversized argument payloads before parsing.
        public const int MaxArgsJsonChars = 4096;

        [Serializable]
        private class ProjectListArgs { public string path; public int max_entries; }

        [Serializable]
        private class ProjectSearchArgs { public string query; public int max_results; }

        [Serializable]
        private class ScriptReadArgs { public string path; public int start_line; public int max_lines; }

        [Serializable]
        private class ScriptOutlineArgs { public string path; public string file_path; }

        [Serializable]
        private class ReadMethodBodyArgs { public string path; public string file_path; public string method_name; public string method; }

        [Serializable]
        private class ScriptSearchArgs { public string query; public int max_results; }

        [Serializable]
        private class ConsoleReadArgs { public int max_entries; public int include_warnings; }

        [Serializable]
        private class ProposeChangeArgs { public string change_type; public string path; public string proposed_content; public string summary; }

        [Serializable]
        private class SceneHierarchyArgs { public string root_path; public int max_depth; public bool selected_only; }

        [Serializable]
        private class InspectGameObjectArgs { public string target; public string component_filter; }

        [Serializable]
        private class RunUnityTestsArgs { public string test_mode; public string test_filter; }
        // OpenAI-style tool schemas sent with /api/chat. Ollama 0.4x understands
        // this format; the assistant package's models all advertise tool support.
        private const string ToolsJson = @"
[
  { ""type"": ""function"", ""function"": {
      ""name"": ""project_list"",
      ""description"": ""List the immediate folders and files under a project-relative asset path (read-only). Use this to understand the folder structure. Third-party demo folders are excluded from searches."",
      ""parameters"": { ""type"": ""object"", ""properties"": {
          ""path"": { ""type"": ""string"", ""description"": ""Asset folder path, e.g. Assets or Assets/Script. Defaults to Assets."" },
          ""max_entries"": { ""type"": ""integer"", ""description"": ""Optional cap on returned entries (default 60)."" } } } } },
  { ""type"": ""function"", ""function"": {
      ""name"": ""project_search"",
      ""description"": ""Search Unity asset names in the project (scripts, prefabs, scenes, materials...). Returns project-relative paths with asset types."",
      ""parameters"": { ""type"": ""object"", ""properties"": {
          ""query"": { ""type"": ""string"", ""description"": ""Asset name or partial name, e.g. CarController or Minimap."" },
          ""max_results"": { ""type"": ""integer"", ""description"": ""Optional cap (default 15)."" } },
          ""required"": [""query""] } } },
  { ""type"": ""function"", ""function"": {
      ""name"": ""script_search"",
      ""description"": ""Search project C# source code: class, method and field names, plus full text. Returns file:line references with the matching symbol or line — use before reading a file."",
      ""parameters"": { ""type"": ""object"", ""properties"": {
          ""query"": { ""type"": ""string"", ""description"": ""Identifier or keyword, e.g. RoadBuilder, accelerate, wheelRadius."" },
          ""max_results"": { ""type"": ""integer"", ""description"": ""Optional cap (default 10)."" } },
          ""required"": [""query""] } } },
  { ""type"": ""function"", ""function"": {
      ""name"": ""script_outline"",
      ""description"": ""List all classes, methods, properties and fields with exact start-end line numbers in a .cs file. Always call this first on large files."",
      ""parameters"": { ""type"": ""object"", ""properties"": {
          ""path"": { ""type"": ""string"", ""description"": ""Project-relative .cs path, e.g. Assets/Script/CarController.cs."" } },
          ""required"": [""path""] } } },
  { ""type"": ""function"", ""function"": {
      ""name"": ""read_method_body"",
      ""description"": ""Read the complete code body of a specific method in a .cs file by method name (preferred over script_read after calling script_outline)."",
      ""parameters"": { ""type"": ""object"", ""properties"": {
          ""path"": { ""type"": ""string"", ""description"": ""Project-relative .cs path, e.g. Assets/Script/CarController.cs."" },
          ""method_name"": { ""type"": ""string"", ""description"": ""Method name to read, e.g. Update or ApplyMotorTorque."" } },
          ""required"": [""path"", ""method_name""] } } },
  { ""type"": ""function"", ""function"": {
      ""name"": ""script_read"",
      ""description"": ""Read lines from a project .cs file with line numbers (read-only, bounded to 400 lines per call). Use read_method_body for methods, or script_read for fields/headers."",
      ""parameters"": { ""type"": ""object"", ""properties"": {
          ""path"": { ""type"": ""string"", ""description"": ""Project-relative .cs path, e.g. Assets/Script/CarController.cs."" },
          ""start_line"": { ""type"": ""integer"", ""description"": ""1-based first line to read (default 1)."" },
          ""max_lines"": { ""type"": ""integer"", ""description"": ""Max lines to read (default 120, max 400)."" } },
          ""required"": [""path""] } } },
  { ""type"": ""function"", ""function"": {
      ""name"": ""console_read"",
      ""description"": ""Read current Unity Console errors (and optionally warnings) without clearing them. Returns severity, first message line and source references."",
      ""parameters"": { ""type"": ""object"", ""properties"": {
          ""max_entries"": { ""type"": ""integer"", ""description"": ""Optional cap (default 15)."" },
          ""include_warnings"": { ""type"": ""integer"", ""description"": ""1 to include warnings, 0 for errors only (default 0)."" } } } } },
  { ""type"": ""function"", ""function"": {
      ""name"": ""propose_change"",
      ""description"": ""Propose a C# code change under Assets/Script/ for the user to review in the proposal panel. The proposal is registered IN MEMORY ONLY — you can NEVER write files or apply changes. The user may approve it and apply it themselves (with an automatic verified backup and rollback on compile failure; a rolled-back create removes the new file). For modify/create provide the COMPLETE new file content (not a fragment); max 256 KB."",
      ""parameters"": { ""type"": ""object"", ""properties"": {
          ""change_type"": { ""type"": ""string"", ""enum"": [""modify"", ""create"", ""delete""], ""description"": ""Kind of change. modify and create can be applied by the user; delete is preview-only."" },
          ""path"": { ""type"": ""string"", ""description"": ""Project-relative path under Assets/Script/, e.g. Assets/Script/CarController.cs. For create, the file must not exist yet (parent folders may be new)."" },
          ""proposed_content"": { ""type"": ""string"", ""description"": ""Complete proposed file content for modify/create; ignored for delete. Max 256 KB."" },
          ""summary"": { ""type"": ""string"", ""description"": ""Short human-readable change summary (max 300 chars)."" } },
          ""required"": [""change_type"", ""path""] } } },
  { ""type"": ""function"", ""function"": {
      ""name"": ""get_scene_hierarchy"",
      ""description"": ""List GameObjects in the active scene hierarchy (read-only). Use to understand the scene layout before inspecting a specific object."",
      ""parameters"": { ""type"": ""object"", ""properties"": {
          ""root_path"": { ""type"": ""string"", ""description"": ""Optional hierarchy path, e.g. 'Player/CarBody'. Omit for the scene roots."" },
          ""max_depth"": { ""type"": ""integer"", ""description"": ""Max child depth (default 2)."" },
          ""selected_only"": { ""type"": ""boolean"", ""description"": ""If true, only the editor's currently selected objects (default false)."" } } } } },
  { ""type"": ""function"", ""function"": {
      ""name"": ""inspect_gameobject"",
      ""description"": ""Read the components and serializable field/property values of a GameObject (read-only)."",
      ""parameters"": { ""type"": ""object"", ""properties"": {
          ""target"": { ""type"": ""string"", ""description"": ""GameObject name or hierarchy path, e.g. 'Main Camera' or 'Car/WheelFL'. Use '@selected' for the active selection."" },
          ""component_filter"": { ""type"": ""string"", ""description"": ""Optional component type filter, e.g. 'Rigidbody' or 'CarController'."" } },
          ""required"": [""target""] } } },
  { ""type"": ""function"", ""function"": {
      ""name"": ""run_unity_tests"",
      ""description"": ""Run Unity EditMode or PlayMode tests and return a pass/fail summary with the failing stack traces. Use after proposing a change when the user asks for test results — it can take minutes."",
      ""parameters"": { ""type"": ""object"", ""properties"": {
          ""test_mode"": { ""type"": ""string"", ""enum"": [""EditMode"", ""PlayMode""], ""description"": ""Test mode (default EditMode)."" },
          ""test_filter"": { ""type"": ""string"", ""description"": ""Optional test class or method name filter."" } } } } }
]";

        /// <summary>
        /// The canonical tool name list — the single source of truth for what
        /// this build can actually EXECUTE (see TryExecute). The advertised
        /// schema and the executor can never drift apart: anything the model
        /// is told about is on this list, and only this list is executed.
        /// </summary>
        private static readonly string[] ExecutableToolNames =
        {
            "project_list", "project_search", "script_search", "script_outline",
            "read_method_body", "script_read", "console_read", "propose_change",
            "get_scene_hierarchy", "inspect_gameobject", "run_unity_tests"
        };

        private static bool IsExecutable(string name)
        {
            foreach (string n in ExecutableToolNames)
                if (name == n) return true;
            return false;
        }

        public static string BuildToolsJson()
        {
            string extraTools = ToolSchemaLoader.GetToolsJson();
            if (string.IsNullOrWhiteSpace(extraTools))
                return ToolsJson;

            string trimmedExtra = extraTools.Trim();
            // Buang tanda kurung siku pembuka '[' dan penutup ']' dari file JSON eksternal
            if (trimmedExtra.StartsWith("[") && trimmedExtra.EndsWith("]"))
            {
                trimmedExtra = trimmedExtra.Substring(1, trimmedExtra.Length - 2).Trim();
            }

            if (string.IsNullOrEmpty(trimmedExtra))
                return ToolsJson;

            // The external schema file (tool_definitions.json) is a legacy
            // Phase 1 artifact and is NOT trusted: it advertised old tool
            // names (get_script_outline, read_code_range, ...) that no longer
            // exist in the executor, so the model called them and got
            // "unknown tool" errors. Every entry is now filtered against the
            // canonical executable list, deduplicated against the built-in
            // ToolsJson, and dropped (with a log) if it names an unknown tool.
            var entries = JsonLite.ExtractAllObjects(extraTools, "function");
            var sb = new System.Text.StringBuilder();
            int kept = 0;
            foreach (string entry in entries)
            {
                var names = JsonLite.ExtractAllStrings(entry, "name");
                if (names.Count == 0)
                {
                    Debug.LogWarning("[UnityLocalAssistant] tool_definitions.json entry without a function name — dropped");
                    continue;
                }
                string name = JsonLite.DecodeJsonString(names[0]);
                if (name == null || ToolsJson.Contains("\"name\": \"" + name + "\""))
                    continue; // not executable, or duplicate of a built-in schema
                if (!IsExecutable(name))
                {
                    Debug.LogWarning("[UnityLocalAssistant] tool_definitions.json advertises '" + name +
                                     "' which the executor cannot run — dropped");
                    continue;
                }
                // Re-wrap: the extraction yields the inner function object;
                // the provider expects the full {"type","function"} entry.
                sb.Append("{ \"type\": \"function\", \"function\": ").Append(entry).Append(" },\n");
                kept++;
            }

            if (kept == 0)
                return ToolsJson;

            // Sisipkan item yang lolos filter tepat sebelum ']' milik ToolsJson
            string baseTools = ToolsJson.TrimEnd();
            if (baseTools.EndsWith("]"))
            {
                return baseTools.Substring(0, baseTools.Length - 1) + ",\n" + sb.ToString().TrimEnd(',') + "\n]";
            }

            return ToolsJson;
        }

        /// <summary>
        /// Validates and executes a tool call. Never throws — failures come
        /// back as an error string so the model can recover.
        /// </summary>
        public static bool TryExecute(string name, string argumentsJson, out ToolOutcome outcome, out string error)
        {
            outcome = null;
            error = null;

            switch (name)
            {
                case "project_list": return ExecuteProjectList(argumentsJson, out outcome, out error);
                case "project_search": return ExecuteProjectSearch(argumentsJson, out outcome, out error);
                case "script_search": return ExecuteScriptSearch(argumentsJson, out outcome, out error);
                case "script_outline": return ExecuteScriptOutline(argumentsJson, out outcome, out error);
                case "read_method_body": return ExecuteReadMethodBody(argumentsJson, out outcome, out error);
                case "script_read": return ExecuteScriptRead(argumentsJson, out outcome, out error);
                case "console_read": return ExecuteConsoleRead(argumentsJson, out outcome, out error);
                case "propose_change": return ExecuteProposeChange(argumentsJson, out outcome, out error);
                case "get_scene_hierarchy": return ExecuteGetSceneHierarchy(argumentsJson, out outcome, out error);
                case "inspect_gameobject": return ExecuteInspectGameObject(argumentsJson, out outcome, out error);
                default:
                    error = "unknown tool '" + name + "'. Available: project_list, project_search, script_search, script_outline, read_method_body, script_read, console_read, propose_change, get_scene_hierarchy, inspect_gameobject, run_unity_tests";
                    return false;
            }
        }

        static bool ExecuteProjectList(string argsJson, out ToolOutcome outcome, out string error)
        {
            outcome = null;
            var args = ParseArgs<ProjectListArgs>(argsJson, out error);
            if (args == null) return false;

            string path = NormalizeFolder(args.path, out error);
            if (path == null) return false;

            string result = ProjectExplorer.ListDirectory(path,
                args.max_entries > 0 ? Math.Min(args.max_entries, MaxListEntries) : 60, out error);
            if (result == null) return false;

            outcome = new ToolOutcome
            {
                ForModel = result,
                Display = path + " → " + result.Split('\n').Length + " entries"
            };
            return true;
        }

        static bool ExecuteProjectSearch(string argsJson, out ToolOutcome outcome, out string error)
        {
            outcome = null;
            var args = ParseArgs<ProjectSearchArgs>(argsJson, out error);
            if (args == null) return false;
            if (string.IsNullOrWhiteSpace(args.query))
            {
                error = "query is required";
                return false;
            }

            string result = ProjectExplorer.SearchAssetsByName(args.query.Trim(),
                args.max_results > 0 ? Math.Min(args.max_results, MaxSearchResults) : 15, out error);
            if (result == null) return false;

            outcome = new ToolOutcome
            {
                ForModel = result,
                Display = "'" + args.query.Trim() + "' → " + result.Split('\n').Length + " match(es)"
            };
            return true;
        }

        static bool ExecuteScriptSearch(string argsJson, out ToolOutcome outcome, out string error)
        {
            outcome = null;
            var args = ParseArgs<ScriptSearchArgs>(argsJson, out error);
            if (args == null) return false;
            if (string.IsNullOrWhiteSpace(args.query))
            {
                error = "query is required";
                return false;
            }

            List<ScriptSearch.SearchHit> hits = ScriptSearch.Search(args.query.Trim(),
                args.max_results > 0 ? Math.Min(args.max_results, MaxSearchResults) : 10);
            if (hits.Count == 0)
            {
                outcome = new ToolOutcome
                {
                    ForModel = "no scripts matched '" + args.query.Trim() + "' in the project index",
                    Display = "'" + args.query.Trim() + "' → 0 hits"
                };
                return true;
            }

            var sb = new StringBuilder();
            foreach (var hit in hits)
            {
                sb.Append(hit.Path);
                if (hit.Line > 0) sb.Append(":").Append(hit.Line);
                sb.Append("  — ").Append(hit.Kind);
                if (!string.IsNullOrEmpty(hit.Snippet)) sb.Append("  | ").Append(hit.Snippet);
                sb.AppendLine();
            }
            outcome = new ToolOutcome
            {
                ForModel = sb.ToString().TrimEnd(),
                Display = "'" + args.query.Trim() + "' → " + hits.Count + " hit(s)"
            };
            return true;
        }

        static bool ExecuteScriptOutline(string argsJson, out ToolOutcome outcome, out string error)
        {
            outcome = null;
            var args = ParseArgs<ScriptOutlineArgs>(argsJson, out error);
            if (args == null) return false;

            string rawPath = !string.IsNullOrWhiteSpace(args.path) ? args.path : args.file_path;
            string path;
            if (!TryValidateScriptPath(rawPath, out path, out error)) return false;

            string fullPath = System.IO.Path.GetFullPath(path);
            string source = System.IO.File.ReadAllText(fullPath);
            var scan = CSharpScanner.Scan(source);

            var sb = new StringBuilder();
            sb.AppendLine(path + " (" + scan.LineCount + " lines):");
            foreach (var sym in scan.Symbols)
            {
                string owner = string.IsNullOrEmpty(sym.ContainingType) ? "" : sym.ContainingType + ".";
                sb.AppendLine("- [" + sym.Kind + "] " + owner + sym.Name + " (lines " + sym.StartLine + "-" + sym.EndLine + ")");
            }

            outcome = new ToolOutcome
            {
                ForModel = sb.ToString().TrimEnd(),
                Display = path + " outline (" + scan.Symbols.Count + " symbols)"
            };
            return true;
        }

        static bool ExecuteReadMethodBody(string argsJson, out ToolOutcome outcome, out string error)
        {
            outcome = null;
            var args = ParseArgs<ReadMethodBodyArgs>(argsJson, out error);
            if (args == null) return false;

            string rawPath = !string.IsNullOrWhiteSpace(args.path) ? args.path : args.file_path;
            string path;
            if (!TryValidateScriptPath(rawPath, out path, out error)) return false;

            string methodName = !string.IsNullOrWhiteSpace(args.method_name) ? args.method_name : args.method;
            if (string.IsNullOrWhiteSpace(methodName))
            {
                error = "method_name is required";
                return false;
            }

            string result = MethodRetrievalTools.ReadMethodBody(path, methodName.Trim());
            if (result.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
            {
                error = result;
                return false;
            }

            outcome = new ToolOutcome
            {
                ForModel = result,
                Display = path + " → " + methodName.Trim() + "()"
            };
            return true;
        }

        static bool ExecuteScriptRead(string argsJson, out ToolOutcome outcome, out string error)
        {
            outcome = null;
            var args = ParseArgs<ScriptReadArgs>(argsJson, out error);
            if (args == null) return false;

            string path;
            if (!TryValidateScriptPath(args.path, out path, out error)) return false;

            int total;
            string result = ScriptReader.ReadWithLineNumbers(path, args.start_line, args.max_lines, out total, out error);
            if (result == null) return false;

            outcome = new ToolOutcome
            {
                ForModel = result,
                Display = path + " (" + total + " lines total)"
            };
            return true;
        }

        static bool ExecuteConsoleRead(string argsJson, out ToolOutcome outcome, out string error)
        {
            outcome = null;
            var args = ParseArgs<ConsoleReadArgs>(argsJson, out error);
            if (args == null) return false;

            List<ConsoleAnalyzer.ConsoleEntry> entries = ConsoleAnalyzer.ReadEntries(
                args.max_entries > 0 ? Math.Min(args.max_entries, MaxConsoleEntries) : 15,
                args.include_warnings == 1,
                out error);
            if (entries == null) return false;

            int errors = 0, warnings = 0;
            foreach (var e in entries)
            {
                if (e.Severity == "error") errors++; else warnings++;
            }
            outcome = new ToolOutcome
            {
                ForModel = ConsoleAnalyzer.FormatForModel(entries),
                Display = errors + " error(s), " + warnings + " warning(s)"
            };
            return true;
        }

        static bool ExecuteProposeChange(string argsJson, out ToolOutcome outcome, out string error)
        {
            outcome = null;
            var args = ParseArgs<ProposeChangeArgs>(argsJson, out error, ChangeProposal.MaxContentChars + 8192);
            if (args == null) return false;

            ProposedChangeType type;
            string typeKey = (args.change_type ?? string.Empty).Trim().ToLowerInvariant();
            if (typeKey == "modify") type = ProposedChangeType.Modify;
            else if (typeKey == "create") type = ProposedChangeType.Create;
            else if (typeKey == "delete") type = ProposedChangeType.Delete;
            else
            {
                error = "change_type must be 'modify', 'create' or 'delete'";
                return false;
            }

            var draft = new ChangeProposal
            {
                FilePath = args.path,
                ChangeType = type,
                ProposedContent = type == ProposedChangeType.Delete ? null : (args.proposed_content ?? string.Empty),
                Summary = args.summary
            };

            if (!ChangeProposalValidator.ValidateAndFill(draft, out error, out string warning)) return false;
            if (!ChangeProposalManager.Instance.TryRegister(draft, out ChangeProposal registered, out error)) return false;

            string diffNote = "n/a";
            if (type != ProposedChangeType.Delete)
            {
                var diff = DiffPreview.Compute(draft.OriginalContent, draft.ProposedContent, out bool diffTruncated, out _);
                if (diff != null)
                {
                    DiffPreview.FormatBounded(diff, out int added, out int removed);
                    diffNote = "+" + added + "/-" + removed + (diffTruncated ? " (truncated preview)" : "");
                }
                else
                {
                    diffNote = "file too large for inline diff";
                }
            }

            outcome = new ToolOutcome
            {
                ForModel = "Proposal " + registered.Id + " registered IN MEMORY ONLY (not applied to disk). " +
                           "Type: " + type + " — " + registered.FilePath + ". Diff: " + diffNote +
                           (string.IsNullOrEmpty(warning) ? "" : " Warning: " + warning) +
                           ". Status: awaiting explicit user review in the panel. " +
                           "Do NOT claim the change was applied, approved or rejected; the user decides everything in the " +
                           "panel, and only the user can apply an approved change there (never you).",
                Display = registered.Id + " " + type + " " + registered.FilePath + (diffNote == "n/a" ? "" : " (" + diffNote + ")")
            };
            return true;
        }

        static bool ExecuteGetSceneHierarchy(string argsJson, out ToolOutcome outcome, out string error)
        {
            outcome = null;
            var args = ParseArgs<SceneHierarchyArgs>(argsJson, out error);
            if (args == null) return false;

            string rootPath = args.root_path ?? string.Empty;
            int maxDepth = !string.IsNullOrEmpty(argsJson) && argsJson.Contains("\"max_depth\"") ? args.max_depth : 2;

            string result = SceneInspectorTool.GetSceneHierarchy(rootPath, maxDepth, args.selected_only);
            outcome = new ToolOutcome
            {
                ForModel = result,
                Display = string.IsNullOrEmpty(rootPath) ? "Scene hierarchy" : "Hierarchy: " + rootPath
            };
            return true;
        }

        static bool ExecuteInspectGameObject(string argsJson, out ToolOutcome outcome, out string error)
        {
            outcome = null;
            var args = ParseArgs<InspectGameObjectArgs>(argsJson, out error);
            if (args == null) return false;

            if (string.IsNullOrWhiteSpace(args.target))
            {
                error = "target is required (GameObject name/path or '@selected')";
                return false;
            }

            string filter = args.component_filter ?? string.Empty;
            string result = SceneInspectorTool.InspectGameObject(args.target.Trim(), filter);
            outcome = new ToolOutcome
            {
                ForModel = result,
                Display = "Inspected " + args.target.Trim()
            };
            return true;
        }

        public static async System.Threading.Tasks.Task<(bool ok, ToolOutcome outcome, string error)> ExecuteRunUnityTestsAsync(string argsJson)
        {
            var args = ParseArgs<RunUnityTestsArgs>(argsJson, out string parseError);
            if (args == null) return (false, null, parseError);

            try
            {
                string testMode = string.IsNullOrWhiteSpace(args.test_mode) ? "EditMode" : args.test_mode.Trim();
                string testFilter = args.test_filter ?? string.Empty;

                string result = await TestRunnerTool.RunUnityTestsAsync(testMode, testFilter);
                return (true, new ToolOutcome
                {
                    ForModel = result,
                    Display = $"Tests ({testMode}" + (string.IsNullOrEmpty(testFilter) ? "" : $": {testFilter}") + ")"
                }, null);
            }
            catch (Exception ex)
            {
                return (false, null, "run_unity_tests failed: " + ex.Message);
            }
        }

        // ---- shared validation ----

        private static T ParseArgs<T>(string argumentsJson, out string error, int maxChars = 4096) where T : new()
        {
            error = null;
            if (string.IsNullOrWhiteSpace(argumentsJson))
                return new T();

            if (argumentsJson.Length > maxChars)
            {
                error = $"tool arguments exceed max length ({maxChars} chars)";
                return default;
            }

            try
            {
                // Ubah nilai angka yang terbungkus tanda kutip (misal "start_line": "45" -> "start_line": 45)
                string sanitizedJson = System.Text.RegularExpressions.Regex.Replace(
                    argumentsJson,
                    @":\s*""(-?\d+)""",
                    ": $1"
                );

                T result = UnityEngine.JsonUtility.FromJson<T>(sanitizedJson);
                if (result == null)
                {
                    error = "could not parse tool arguments";
                    return default;
                }
                return result;
            }
            catch (System.Exception ex)
            {
                error = $"could not parse tool arguments: {ex.Message}";
                return default;
            }
        }

        static string NormalizeFolder(string raw, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(raw)) return "Assets";
            string path = raw.Trim().Replace('\\', '/').TrimEnd('/');
            if (path.Equals("Assets", StringComparison.OrdinalIgnoreCase)) return "Assets";
            string validated;
            if (!TryValidateAssetPath(path, false, out validated, out error)) return null;
            return validated;
        }

        static bool TryValidateAssetPath(string raw, bool mustBeScript, out string assetPath, out string error)
        {
            assetPath = null;
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "path is required";
                return false;
            }
            string path = raw.Trim().Replace('\\', '/');
            if (!path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                error = "path must be project-relative under Assets/ (e.g. Assets/Script/CarController.cs)";
                return false;
            }
            if (path.Contains(".."))
            {
                error = "path traversal is not allowed";
                return false;
            }
            if (ProjectExplorer.IsExcluded(path))
            {
                error = "folder is excluded from assistant inspection: " + path;
                return false;
            }
            if (mustBeScript && !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                error = "only .cs files are accepted";
                return false;
            }
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid))
            {
                error = "path not found in the project: " + path + " — use project_search or project_list first";
                return false;
            }
            assetPath = path;
            return true;
        }

        static bool TryValidateScriptPath(string raw, out string assetPath, out string error)
        {
            return TryValidateAssetPath(raw, true, out assetPath, out error);
        }
    }
}

