using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace UnityLocalAssistant.Tools
{
    public static class TestRunnerTool
    {
        public static Task<string> RunUnityTestsAsync(string testModeStr = "EditMode", string testFilter = "")
        {
            var tcs = new TaskCompletionSource<string>();
            var api = ScriptableObject.CreateInstance<TestRunnerApi>();

            TestMode mode = testModeStr.Equals("PlayMode", StringComparison.OrdinalIgnoreCase)
                ? TestMode.PlayMode
                : TestMode.EditMode;

            var filter = new Filter
            {
                testMode = mode
            };

            if (!string.IsNullOrWhiteSpace(testFilter))
            {
                // Mendukung pencarian substring nama test/class melalui regex
                filter.testNames = new[] { testFilter };
            }

            var collector = new TestResultCollector(api, tcs);
            api.RegisterCallbacks(collector);

            try
            {
                api.Execute(new ExecutionSettings(filter));
            }
            catch (Exception ex)
            {
                api.UnregisterCallbacks(collector);
                UnityEngine.Object.DestroyImmediate(api);
                tcs.SetResult($"Gagal memulai Test Runner: {ex.Message}");
            }

            return tcs.Task;
        }

        private class TestResultCollector : ICallbacks
        {
            private readonly TestRunnerApi _api;
            private readonly TaskCompletionSource<string> _tcs;
            private readonly List<ITestResultAdaptor> _failedTests = new List<ITestResultAdaptor>();

            public TestResultCollector(TestRunnerApi api, TaskCompletionSource<string> tcs)
            {
                _api = api;
                _tcs = tcs;
            }

            public void RunStarted(ITestAdaptor testsToRun) { }

            public void TestStarted(ITestAdaptor test) { }

            public void TestFinished(ITestResultAdaptor result)
            {
                // Hanya kumpulkan leaf test (bukan suite/assembly container)
                if (!result.Test.IsSuite && result.TestStatus == TestStatus.Failed)
                {
                    _failedTests.Add(result);
                }
            }

            public void RunFinished(ITestResultAdaptor result)
            {
                var sb = new StringBuilder();
                sb.AppendLine("=== Unity Test Runner Summary ===");
                sb.AppendLine($"Status: {result.TestStatus} | Duration: {result.Duration:F2}s");
                sb.AppendLine($"Passed: {result.PassCount} | Failed: {result.FailCount} | Skipped: {result.SkipCount}");

                if (_failedTests.Count > 0)
                {
                    sb.AppendLine("\n--- Failed Tests ---");
                    foreach (var fail in _failedTests)
                    {
                        sb.AppendLine($"[FAIL] {fail.Test.FullName}");
                        sb.AppendLine($"  Message: {fail.Message?.Trim()}");

                        if (!string.IsNullOrEmpty(fail.StackTrace))
                        {
                            // Ambil 3 baris pertama stack trace agar hemat context window
                            string[] lines = fail.StackTrace.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                            int limit = Math.Min(lines.Length, 3);
                            sb.AppendLine("  Trace:");
                            for (int i = 0; i < limit; i++)
                            {
                                sb.AppendLine($"    {lines[i].Trim()}");
                            }
                        }
                    }
                }

                _api.UnregisterCallbacks(this);
                UnityEngine.Object.DestroyImmediate(_api);
                _tcs.TrySetResult(sb.ToString());
            }
        }
    }
}