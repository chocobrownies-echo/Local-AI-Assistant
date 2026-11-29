using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Phase 4C.1 retrieval self-test (spec §8): exercises the C#-aware
    /// scanner and the method-level retriever against IN-MEMORY fixture
    /// sources — no files are created, no game scripts are touched, and the
    /// whole suite is synchronous (no domain reloads).
    /// </summary>
    internal static class RetrievalSelfTest
    {
        private static int _pass, _fail, _index;

        [MenuItem("Window/Unity Local AI Assistant Phase 4C.1 Self-Test")]
        private static void RunMenu()
        {
            Debug.Log("[UA-4C1] === Phase 4C.1 retrieval self-test start ===");
            try
            {
                Test01_SimpleMethod();
                Test02_MultilineSignature();
                Test03_NestedBlocks();
                Test04_BracesInStrings();
                Test05_BracesInComments();
                Test06_FieldsAndProperties();
                Test07_SameNameMethods();
                Test08_MethodAtEndOfLargeFile();
                Test09_LineNumberAccuracy();
                Test10_DependencyExtraction();
                Test11_DuplicatePrevention();
                Test12_CharBudget();
                Test13_MaxScripts();
                Test14_MaxDependencyExpansions();
                Test15_TruncatedMethodReporting();
                Test16_MalformedSource();
                TestSanity_BuildEvidenceIntegration();
            }
            catch (Exception ex)
            {
                Check(false, "suite threw", ex.ToString());
            }
            Debug.Log($"[UA-4C1] === Phase 4C.1 retrieval self-test COMPLETE: {_pass} pass / {_fail} fail ===");
        }

        // ---- fixtures ----

        private static MethodRetriever.ScriptInput Script(string path, string body)
        {
            return new MethodRetriever.ScriptInput { Path = path, Content = body };
        }

        private static void Check(bool pass, string name, string detail)
        {
            _index++;
            if (pass) _pass++; else _fail++;
            string line = "[UA-4C1] " + _index + ") " + name + " → " + (pass ? "PASS" : "FAIL") +
                          (string.IsNullOrEmpty(detail) ? "" : "  | " + detail);
            if (pass) Debug.Log(line);
            else Debug.LogError(line);
        }

        // ---- tests ----

        private static void Test01_SimpleMethod()
        {
            var src = "class A\n{\n    void Go()\n    {\n        int x = 1;\n    }\n}\n";
            var scan = CSharpScanner.Scan(src);
            var m = scan.Symbols.Find(s => s.Kind == "method" && s.Name == "Go");
            Check(m != null && m.StartLine == 3 && m.EndLine == 6 && m.Complete && m.ContainingType == "A",
                "simple method extraction (lines 3-6, in class A)",
                m == null ? "not found" : m.StartLine + "-" + m.EndLine + " complete=" + m.Complete);
        }

        private static void Test02_MultilineSignature()
        {
            var src = "class A\n{\n    public void Wide(int a,\n        int b,\n        int c)\n    {\n        Do(a);\n    }\n}\n";
            var scan = CSharpScanner.Scan(src);
            var m = scan.Symbols.Find(s => s.Kind == "method" && s.Name == "Wide");
            Check(m != null && m.StartLine == 3 && m.EndLine == 8 && m.Complete,
                "multiline method signature",
                m == null ? "not found" : m.StartLine + "-" + m.EndLine);
        }

        private static void Test03_NestedBlocks()
        {
            var sb = new StringBuilder();
            sb.AppendLine("class A");
            sb.AppendLine("{");
            sb.AppendLine("    void Go()");
            sb.AppendLine("    {");
            sb.AppendLine("        for (int i = 0; i < 3; i++)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (i > 1)");
            sb.AppendLine("            {");
            sb.AppendLine("                Debug.Log(i);");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            var scan = CSharpScanner.Scan(sb.ToString());
            var m = scan.Symbols.Find(s => s.Kind == "method" && s.Name == "Go");
            Check(m != null && m.StartLine == 3 && m.EndLine == 12,
                "nested blocks keep the method span to its own close",
                m == null ? "not found" : m.StartLine + "-" + m.EndLine);
        }

        private static void Test04_BracesInStrings()
        {
            var sb = new StringBuilder();
            sb.AppendLine("class A");
            sb.AppendLine("{");
            sb.AppendLine("    string Label() => \"}\";"); // arrow member ending in a brace char
            sb.AppendLine("    void Go()");
            sb.AppendLine("    {");
            sb.AppendLine("        var s = \"}{ /* { */\";");
            sb.AppendLine("        var t = $\"value {s} end\";");
            sb.AppendLine("        var v = @\"line\" + \"}\";");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            var scan = CSharpScanner.Scan(sb.ToString());
            var go = scan.Symbols.Find(s => s.Kind == "method" && s.Name == "Go");
            var label = scan.Symbols.Find(s => s.Name == "Label");
            Check(go != null && go.StartLine == 4 && go.EndLine == 9 &&
                  label != null && label.StartLine == 3 && label.EndLine == 3,
                  "braces inside string literals do not end members",
                  "Go=" + (go == null ? "?" : go.StartLine + "-" + go.EndLine) +
                  " Label=" + (label == null ? "?" : label.StartLine + "-" + label.EndLine));
        }

        private static void Test05_BracesInComments()
        {
            var sb = new StringBuilder();
            sb.AppendLine("class A");
            sb.AppendLine("{");
            sb.AppendLine("    void Go()");
            sb.AppendLine("    {");
            sb.AppendLine("        // closing brace in comment: }");
            sb.AppendLine("        /* block comment with { and } inside */");
            sb.AppendLine("        int x = 1;");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            var scan = CSharpScanner.Scan(sb.ToString());
            var m = scan.Symbols.Find(s => s.Kind == "method" && s.Name == "Go");
            Check(m != null && m.StartLine == 3 && m.EndLine == 8,
                "braces inside comments do not end members",
                m == null ? "not found" : m.StartLine + "-" + m.EndLine);
        }

        private static void Test06_FieldsAndProperties()
        {
            var src = "class A\n{\n    public float speed = 5f;\n    private int count;\n    public bool Show { get; set; }\n    public Vector3 Offset => new Vector3(1, 2, 3);\n}\n";
            var scan = CSharpScanner.Scan(src);
            var speed = scan.Symbols.Find(s => s.Kind == "field" && s.Name == "speed");
            var count = scan.Symbols.Find(s => s.Kind == "field" && s.Name == "count");
            var show = scan.Symbols.Find(s => s.Name == "Show");
            var offset = scan.Symbols.Find(s => s.Name == "Offset");
            Check(speed != null && speed.StartLine == 3 && count != null && count.StartLine == 4 &&
                  show != null && show.StartLine == 5 && show.EndLine == 5 &&
                  offset != null && offset.StartLine == 6 && offset.EndLine == 6,
                  "fields and properties map to their lines",
                  "speed=" + (speed?.StartLine.ToString() ?? "?") + " count=" + (count?.StartLine.ToString() ?? "?") +
                  " Show=" + (show == null ? "?" : show.StartLine + "-" + show.EndLine) +
                  " Offset=" + (offset == null ? "?" : offset.StartLine + "-" + offset.EndLine));
        }

        private static void Test07_SameNameMethods()
        {
            var sb = new StringBuilder();
            sb.AppendLine("class A");
            sb.AppendLine("{");
            sb.AppendLine("    void Reload() { }");
            sb.AppendLine("    void Reload(int amount) { }");
            sb.AppendLine("    void Fire() { }");
            sb.AppendLine("}");
            var scan = CSharpScanner.Scan(sb.ToString());
            int reloads = scan.Symbols.FindAll(s => s.Kind == "method" && s.Name == "Reload").Count;
            // Retrieval: one excerpt per NAME group (overloads collapse).
            var scripts = new List<MethodRetriever.ScriptInput> { Script("Assets/Script/A.cs", sb.ToString()) };
            string evidence = MethodRetriever.BuildFromScripts(scripts, new List<string> { "Reload" }, 12000, out var report);
            int reloadExcerpts = report.Included.FindAll(e => e.Symbol != null && e.Symbol.EndsWith(".Reload")).Count;
            Check(reloads == 2 && reloadExcerpts == 1,
                  "multiple methods with the same name: scanner keeps both, retriever dedups",
                  "scanner spans=" + reloads + " retrieval excerpts=" + reloadExcerpts);
        }

        private static void Test08_MethodAtEndOfLargeFile()
        {
            var sb = new StringBuilder("class A\n{\n");
            for (int i = 0; i < 300; i++) sb.AppendLine("    void Filler" + i + "() { }");
            sb.AppendLine("    void TheLastOne()");
            sb.AppendLine("    {");
            sb.AppendLine("        FinalStep();");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            var scan = CSharpScanner.Scan(sb.ToString());
            var m = scan.Symbols.Find(s => s.Kind == "method" && s.Name == "TheLastOne");
            Check(m != null && m.StartLine == 303 && m.EndLine == 306,
                  "method near the end of a large file",
                  m == null ? "not found" : m.StartLine + "-" + m.EndLine + " of " + scan.LineCount);
        }

        private static void Test09_LineNumberAccuracy()
        {
            var sb = new StringBuilder();
            sb.AppendLine("// padding comment");
            sb.AppendLine("");
            sb.AppendLine("class B");
            sb.AppendLine("{");
            sb.AppendLine("    const int Marker = 7;");
            sb.AppendLine("");
            sb.AppendLine("    void Precise()");
            sb.AppendLine("    {");
            sb.AppendLine("        int value = Marker;");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            var scan = CSharpScanner.Scan(sb.ToString());
            var field = scan.Symbols.Find(s => s.Kind == "field" && s.Name == "Marker");
            var m = scan.Symbols.Find(s => s.Kind == "method" && s.Name == "Precise");
            Check(field != null && field.StartLine == 5 && m != null && m.StartLine == 7 && m.EndLine == 10,
                  "line-number accuracy with blank lines and comments",
                  "field=" + (field?.StartLine.ToString() ?? "?") + " method=" + (m == null ? "?" : m.StartLine + "-" + m.EndLine));
        }

        private static void Test10_DependencyExtraction()
        {
            var caller = "class Caller\n{\n    public void Run()\n    {\n        SampleDeck(3);\n    }\n}\n";
            var callee = "class Road\n{\n    public void SampleDeck(int step)\n    {\n        var x = step;\n    }\n}\n";
            var scripts = new List<MethodRetriever.ScriptInput>
            {
                Script("Assets/Script/Caller.cs", caller),
                Script("Assets/Script/Road.cs", callee)
            };
            string evidence = MethodRetriever.BuildFromScripts(scripts, new List<string> { "Run" }, 12000, out var report);
            var dep = report.Included.Find(e => e.Kind == "dependency" && e.Symbol != null && e.Symbol.EndsWith("SampleDeck"));
            bool reason = dep != null && dep.Reason.Contains("called by");
            Check(dep != null && reason && evidence != null && evidence.Contains("SampleDeck"),
                  "dependency extraction pulls the called method from another script",
                  dep == null ? "no dependency excerpt" : dep.Path + " " + dep.Symbol + " (" + dep.Reason + ")");
        }

        private static void Test11_DuplicatePrevention()
        {
            var src = "class A\n{\n    void ProcessGrip()\n    {\n        UpdateGrip();\n        gripCurve = null;\n    }\n}\n";
            var scripts = new List<MethodRetriever.ScriptInput> { Script("Assets/Script/A.cs", src) };
            string evidence = MethodRetriever.BuildFromScripts(scripts, new List<string> { "Grip", "gripCurve", "ProcessGrip" }, 12000, out var report);
            bool noDup = report.Included.FindAll(e => e.Symbol != null && e.Symbol.EndsWith("ProcessGrip")).Count == 1;
            Check(noDup && evidence != null,
                  "duplicate/overlap prevention (one excerpt for a method hit by 3 keywords)",
                  "included=" + report.Included.Count);
        }

        private static void Test12_CharBudget()
        {
            var sb = new StringBuilder("class A\n{\n");
            for (int i = 0; i < 6; i++)
            {
                sb.AppendLine("    void BigMethod" + i + "()");
                sb.AppendLine("    {");
                for (int j = 0; j < 60; j++) sb.AppendLine("        DoStep" + i + "(" + j + ");");
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            var scripts = new List<MethodRetriever.ScriptInput> { Script("Assets/Script/A.cs", sb.ToString()) };
            string evidence = MethodRetriever.BuildFromScripts(scripts, new List<string> { "BigMethod" }, 1200, out var report);
            Check(evidence != null && report.CharsUsed <= 1200 && report.Omitted.Count > 0 && report.BudgetExceeded,
                  "context character budget enforced with omissions reported",
                  "used=" + report.CharsUsed + "/1200 omitted=" + report.Omitted.Count);
        }

        private static void Test13_MaxScripts()
        {
            var scripts = new List<MethodRetriever.ScriptInput>();
            for (int i = 0; i < 12; i++)
                scripts.Add(Script("Assets/Script/S" + i + ".cs", "class S" + i + "\n{\n    void Work" + i + "() { }\n}\n"));
            var keywords = new List<string>();
            for (int i = 0; i < 12; i++) keywords.Add("Work" + i);
            MethodRetriever.BuildFromScripts(scripts, keywords, 12000, out var report);
            Check(report.ScriptsUsed <= MethodRetriever.MaxScripts,
                  "maximum script count (≤8 scanned)",
                  "scriptsUsed=" + report.ScriptsUsed);
        }

        private static void Test14_MaxDependencyExpansions()
        {
            var callerSb = new StringBuilder("class Caller\n{\n    public void Run()\n    {\n");
            for (int i = 0; i < 6; i++) callerSb.AppendLine("        Helper" + i + "();");
            callerSb.AppendLine("    }");
            callerSb.AppendLine("}");
            var calleeSb = new StringBuilder("class Helpers\n{\n");
            for (int i = 0; i < 6; i++)
            {
                calleeSb.AppendLine("    public void Helper" + i + "()");
                calleeSb.AppendLine("    {");
                calleeSb.AppendLine("        var v = " + i + ";");
                calleeSb.AppendLine("    }");
            }
            calleeSb.AppendLine("}");
            var scripts = new List<MethodRetriever.ScriptInput>
            {
                Script("Assets/Script/Caller.cs", callerSb.ToString()),
                Script("Assets/Script/Helpers.cs", calleeSb.ToString())
            };
            MethodRetriever.BuildFromScripts(scripts, new List<string> { "Run" }, 12000, out var report);
            int deps = report.Included.FindAll(e => e.Kind == "dependency").Count;
            Check(deps <= MethodRetriever.MaxDependencyExpansions && deps > 0,
                  "maximum dependency expansions (≤4)",
                  "dependencies=" + deps);
        }

        private static void Test15_TruncatedMethodReporting()
        {
            var sb = new StringBuilder("class A\n{\n    void Huge()\n    {\n");
            for (int i = 0; i < 480; i++) sb.AppendLine("        Step(" + i + ");");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            var scripts = new List<MethodRetriever.ScriptInput> { Script("Assets/Script/A.cs", sb.ToString()) };
            string evidence = MethodRetriever.BuildFromScripts(scripts, new List<string> { "Huge" }, 2000, out var report);
            bool marked = evidence != null && evidence.Contains("TRUNCATED") && evidence.Contains("full span was lines 3–485");
            var inc = report.Included.Find(e => e.Symbol != null && e.Symbol.EndsWith("Huge"));
            Check(marked && inc != null && !inc.Complete,
                  "truncated method is reported as such",
                  inc == null ? "no excerpt" : "complete=" + inc.Complete + " span 3-" + inc.EndLine);
        }

        private static void Test16_MalformedSource()
        {
            var unclosed = "class A\n{\n    void Broken()\n    {\n        int x = 1;";
            var scan = CSharpScanner.Scan(unclosed);
            var m = scan.Symbols.Find(s => s.Kind == "method" && s.Name == "Broken");
            bool ok1 = !scan.SourceComplete && m != null && !m.Complete && m.EndLine == 5;

            var garbage = "this is not !!! csharp {{{ ]]\nat all";
            var scan2 = CSharpScanner.Scan(garbage);
            bool ok2 = scan2 != null && scan2.LineCount == 2; // must not throw

            var scripts = new List<MethodRetriever.ScriptInput> { Script("Assets/Script/Bad.cs", unclosed) };
            string evidence = MethodRetriever.BuildFromScripts(scripts, new List<string> { "Broken" }, 4000, out _);
            Check(ok1 && ok2 && evidence != null,
                  "malformed/incomplete source handled without throwing",
                  "unclosed: complete=" + scan.SourceComplete + " span=" + (m == null ? "?" : m.StartLine + "-" + m.EndLine + "/" + m.Complete));
        }

        private static void TestSanity_BuildEvidenceIntegration()
        {
            string evidence = ContextRetriever.BuildEvidence("How does CarController handle wheelRadius and suspension?", 12000);
            bool ok = evidence != null &&
                      evidence.Contains("CarController.cs") &&
                      evidence.Contains("retrieval:");
            Check(ok, "BuildEvidence integration (real project files, metadata trailer)",
                  evidence == null ? "null evidence" : evidence.Length + " chars, trailer=" +
                  evidence.Contains("[retrieval:"));
        }
    }
}
