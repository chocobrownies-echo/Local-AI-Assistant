# Phase 4C.1 — PAUSED HANDOFF (2026-11-23, fourth pause)

**Resume point:** run benchmark **Q5 (Minimap)** → regressions → final report.

Companion files:
- **`Phase4C1-BenchmarkAnswers.md`** — raw answers + citation verification for Q1/Q2a/Q2b/Q3.
- **`Nemotron-SystemPrompt.md`** — the new nemotron-3.5-bolt:e4b system prompt (built and compiled this session).

## 0. STATE AT THIS PAUSE — everything healthy, nothing blocking

| Signal | Value |
|---|---|
| Bridge `/ping` | **UP**, PID 11520, lock `state=idle`, heartbeat fresh |
| Compile | **0 CS errors** |
| `Assembly-CSharp-Editor.dll` | **11:57:50** |
| Newest source (`SystemPrompts.cs`) | **11:47:08** → build is **FRESH** (no `_staleDomain`) |
| 4C.1 self-test | **17/17 PASS** (re-run this session, after the three ranking fixes) |
| Benchmark | Q1 OK · Q2b OK · Q3 OK · **Q4R OK (5/5 citations)** · **Q5 not run** |
| Regressions (4A/4B) | not run this session |
| Project diff | not run |

**No blocker this time.** The bridge is live; resume directly with Q5.

> Note on the Q4 retry: the first Q4 attempt logged `Q4 evidence=9892` and then never produced a result (the `ContinueWith` continuation never ran — most likely the Editor was restarted mid-request; the AssistantWindow showed `busy=False`, `conversationLen=1`). Re-running as **Q4R** worked. If a bench run shows only the `evidence=` line and no `OK/FAILED/CANCELLED` within ~5 minutes, just re-send it with a new tag.

---

## 1. NEW THIS SESSION — nemotron-3.5-bolt:e4b system prompt

**Built and compiled.** Two files:
- `Editor/Prompts/SystemPrompts.cs` — new `NemotronAssistant` const (verbatim `@"..."` string, 4,211 chars) plus `SystemPrompts.ForModel(string model)`. The existing `Assistant` const is **unchanged**; `ForModel` returns `NemotronAssistant` only when the model id starts with `nemotron`, otherwise the old prompt.
- `Documentation/Nemotron-SystemPrompt.md` — plain-text copy for pasting into `ollama run` via `/system`, plus the rationale table and a 5-point test checklist.

**Why it differs from the old prompt:** it teaches the Phase 4C.1 evidence-block format (excerpt headers, `(complete)` vs `TRUNCATED`, `[omitted for budget: ...]` trailer, `reason:` field); it states the native-tool-call contract explicitly (JSON-as-text is never executed); it adds a diagnosis protocol (problem + `[file:LINE]` + trigger + severity + confidence, separating confirmed from needs-runtime-test); it fixes the reply language to the user's language; and it asks for internal reasoning with only the conclusion emitted.

**NOT YET WIRED.** `ForModel` exists but nothing calls it. To activate, add one line in `AssistantWindow.OnSendClicked`, after `string model = ...` and before `GenerateReplyAsync(model, evidence);`:

```csharp
_conversation[0].content = SystemPrompts.ForModel(model);
```

`_conversation[0]` is always the system message. This does **not** change model selection — that stays the user's dropdown choice, per spec §10.

**Test it** with the 5-point checklist in `Nemotron-SystemPrompt.md` (native tool calling, citation accuracy, TRUNCATED awareness, no invention on empty evidence, proposal boundary).

---

## 2. STATUS

| Step | State |
|---|---|
| PART A — Minimap Play Mode verification | **COMPLETE** (§4) |
| PART B.3-6 — scanner, method retrieval, budgets, evidence metadata | implemented |
| PART B.8 — retrieval tests | **17/17 PASS** (re-verified this session) |
| PART B.9 — architecture questions | **Q1 34/34 · Q2b 6/7 · Q3 3/5 · Q4R 5/5 · Q5 pending** |
| Regressions + final report | not started |

---

## 3. BUILD FRESHNESS — confirmed good, just keep it that way

`Assembly-CSharp-Editor.dll` (11:57:50) is newer than every source file (newest: `SystemPrompts.cs` 11:47:08), and `read_compile_errors` reports `no_errors_found`.

If you edit any `.cs` before resuming, re-check: **any new edit invalidates the build**. Force a rebuild with
`unity_open_mcp_recompile_scripts(paths_hint: [...])` and confirm the DLL mtime advances. That tool triggers a domain reload which wedges this bridge — budget one Editor restart per forced recompile, and never retry it blindly after a lost response.

### Source files changed in Phase 4C.1 (all final)
| File | Purpose |
|---|---|
| `Editor/Tools/CSharpScanner.cs` | C#-aware member spans (string/comment/verbatim-aware brace state machine) |
| `Editor/Tools/MethodRetriever.cs` | method-level selection, budgets, dependency expansion, excerpt metadata |
| `Editor/Tools/RetrievalSelfTest.cs` | 17-check suite (in-memory fixtures) |
| `Editor/Tools/ContextRetriever.cs` | rebuilt on MethodRetriever; `ExactNameMatch` ranking; `ReadScriptForRetrieval` |
| `Editor/Prompts/SystemPrompts.cs` | **new this session** — `NemotronAssistant` + `ForModel` |

**No game script was modified.** All 16 `.cs` under `Assets/Script/` are intact; `Minimap.cs` is 2905 B (the approved Phase 4C fix).

---

## 4. PART A results (final — copy into the report)

- Preflight: `Minimap.cs` is the applied 2905 B version (fix present), compile clean, scene `Assets/Scenes/BlitarRaya_V03.unity` active, vehicle **"2002 Acura RSX Type-S"** carries `CarController`. Enter-Play-Mode has domain reload **disabled** (`m_EnterPlayModeOptions: 1`), so the bridge survives Play Mode.
- Runtime probe (Play Mode, reflection): `Minimap.player` = the "2002 Acura RSX Type-S" transform (**was NULL before the fix**), map texture loaded (1024x1024), `CarController` present.
- Driving: `inputsim_pointer` press/release on the uGUI button `MobileControlsCanvas/GAS` (keyboard `W` does nothing — the project runs button mode "MODE: TOMBOL"). Reached **70-76 km/h**, travelled **(5500.7, 10497.1) -> (7054.5, 10965.7) approx 1.7 km**, `playerMatchesCar == true` throughout.
- Marker evidence: 3 composed screenshots (`C:\Users\NITRO\.unity-open-mcp\screenshots\screenshot-composed-20261123-07*.png`) — the yellow dot is visible at all three sample points, consistent with the world->map mapping (px = x/13000, pz = z/16000).
- Console during play: **0 errors**. Exited cleanly (`isPlaying:false`, no dirty scenes).

**Spec §2 checklist:** 1 PASS accessible CarController · 2 PASS player reference assigned · 3 PASS marker displayed · 4 PASS follows vehicle · 5 PASS visible while moving · 6 PASS no NullReferenceException or other runtime error · 7 PASS terrain mapping unchanged.

---

## 5. PART B results (final — copy into the report)

**New files:** `CSharpScanner.cs`, `MethodRetriever.cs`, `RetrievalSelfTest.cs`.
**Modified:** `ContextRetriever.cs` (method-level `BuildEvidence`, budget 12,000, legacy fallback retained), `SystemPrompts.cs` (nemotron prompt).

**Budgets (spec §5):** max 8 scripts · max 12,000 chars · max 4 dependency expansions · max 2 complete methods per script · max 400 lines per excerpt · max 8 keywords; omissions reported in the trailer.

**Evidence metadata (spec §6):** `### <path> — <ContainingType>.<Symbol> — lines a-b (complete|TRUNCATED) — reason: <why>`.

**Security unchanged (spec §7):** read-only; same whitelist; same Assets path firewall, traversal and GUID validation; no shell, no arbitrary C# execution, no model-controlled filesystem access, no automatic proposal application.

**Self-test:** 17/17 PASS, twice (before and after the ranking fixes). The first run exposed three real bugs — dependency-vs-type-header ordering, budget-truncation trailer overshoot, truncated-span end reporting — all fixed.

---

## 6. BENCHMARK — Q5 remains

### Do NOT re-run Q1, Q2b, Q3 or Q4R
All answers and citation checks are in `Phase4C1-BenchmarkAnswers.md` plus §6b below.

### 6b. Q4R result (CameraSwitcher) — 5/5 citations verified
Cited `lookAtOffset` L27, `cam = GetComponent<Camera>()` L83, the presets guard L96, `SetMode(Mathf.Clamp(startIndex, 0, presets.Length - 1), true)` L104, and `NextCamera()` L108. **All five lines verified exact.** It correctly identified `SetMode` as the single choke point that assigns the active preset, and `NextCamera` as the cycler. (4C baseline was 8/8 — Q4R is on par.)

### Run Q5 (Minimap) with the bench harness
900 s cap; the window's 300 s `ChatTimeoutMs` is too short for ~12k evidence and silently drops the turn. `execute_csharp`, `paths_hint: ["Assets/UnityLocalAssistant"]`:

```csharp
string question = "How does Minimap obtain and display the player position? Explain its key fields and methods with [Minimap.cs:LINE] citations from the evidence. Do not invent anything.";
string evidence = UnityLocalAssistant.ContextRetriever.BuildEvidence(question);
UnityEngine.Debug.Log("[UA-4C1BENCH] Q5 evidence=" + (evidence == null ? 0 : evidence.Length));
var msgs = new System.Collections.Generic.List<UnityLocalAssistant.OllamaChatMessage>();
msgs.Add(new UnityLocalAssistant.OllamaChatMessage("system", UnityLocalAssistant.SystemPrompts.Assistant));
msgs.Add(new UnityLocalAssistant.OllamaChatMessage("user", (evidence ?? "") + "\n\nUSER QUESTION: " + question));
var client = new UnityLocalAssistant.OllamaClient();
var cts = new System.Threading.CancellationTokenSource(System.TimeSpan.FromSeconds(900));
var task = client.SendChatAsync("gemma4:e2b", msgs, null, cts.Token, UnityLocalAssistant.ToolRegistry.BuildToolsJson());
task.ContinueWith(t => {
  try {
    if (t.IsFaulted) UnityEngine.Debug.LogError("[UA-4C1BENCH] Q5 FAILED: " + t.Exception.GetBaseException().Message);
    else if (t.IsCanceled) UnityEngine.Debug.LogError("[UA-4C1BENCH] Q5 CANCELLED");
    else UnityEngine.Debug.Log("[UA-4C1BENCH] Q5 OK len=" + (t.Result.Content == null ? 0 : t.Result.Content.Length) + "\n<<<ANSWER>>>" + t.Result.Content + "<<<END>>>");
  } finally { client.Dispose(); cts.Dispose(); }
}, System.Threading.Tasks.TaskScheduler.Default);
return "STARTED Q5 evidence=" + (evidence == null ? 0 : evidence.Length);
```

Read back from `Logs/Editor.log` (`UA-4C1BENCH Q5 OK`, through `<<<END>>>`). Expect ~150-250 s.

### Then verify Q5 citations
4C baseline for E was **partial**: it got `GameObject.Find("Car")` right but **missed the player-dot block (L56-66)** and wrongly claimed the map is player-centered. The fixed retrieval should now surface the `OnGUI` dot block, because the name-matched `Minimap` file contributes its methods.

WARNING: `Minimap.cs` was **modified** by the approved Phase 4C fix (2905 B): `Start()` now has the `FindAnyObjectByType<CarController>()` fallback at **lines 20-33**, so line numbers differ from the 4C run. Also expect the model to describe the fallback — that is correct, not a hallucination.

---

## 7. Remaining work — ordered checklist

1. Run **Q5**, verify its citations (§6b).
2. **Regressions:** `Window > Unity Local AI Assistant Phase 4A Self-Test` (12 checks) and `...Phase 4B Self-Test` (14 checks) + `read_compile_errors` → all PASS.
3. **Full-project diff** vs `C:\Users\NITRO\EastJavaRacingBackups\pre-phase4B-snapshot.csv`, tolerating the 7-hour timezone-offset artifact (compare sizes). Expect changes **only** under `Assets/UnityLocalAssistant/` plus the already-approved `Assets/Script/Minimap.cs`.
4. **Write** `Documentation/Phase4C1-Validation-Notes.md` (Part A runtime + Part B implementation/budgets/tests + the Q1-Q5 comparison table against 4C + the nemotron prompt section), deliver the final report, and update memory `phase-4c1-retrieval` from PAUSED to COMPLETE.
5. Optionally wire `SystemPrompts.ForModel` (§1) — needs a recompile, so do it **after** the benchmark and regressions are recorded.

---

## 8. Data already secured (do not redo)

| Artifact | Location |
|---|---|
| PART A runtime results | §4 of this file |
| PART B implementation, budgets, 17/17 | §5 of this file |
| Q1 / Q2a / Q2b / Q3 answers + verification | `Phase4C1-BenchmarkAnswers.md` |
| Q4R answer + 5/5 verification | §6b of this file |
| nemotron prompt + rationale + test plan | `Nemotron-SystemPrompt.md` |
| Marker screenshots (3) | `C:\Users\NITRO\.unity-open-mcp\screenshots\screenshot-composed-20261123-07*.png` |

---

## 9. Environment gotchas

- Bridge v1.6.0 wedges on **every** domain reload (port leak). Only an Editor restart clears it. `recompile_scripts` also triggers a reload, so budget one restart per forced recompile. Play Mode does **not** reload the domain here, so the bridge survives play sessions.
- **Three distinct bridge states** — diagnose before acting: (a) `/ping` times out but `netstat` shows `LISTENING` → classic wedge, restart; (b) `/ping` **connection refused** and `netstat` empty → nothing bound (seen after a mid-compile restart); the registry logs `Registered 89 typed tool(s)` but no listener, the log goes silent and the lock freezes at `state: reloading` → restart and wait for a **fully loaded** editor; (c) bridge answers but `execute_csharp` returns a `_staleDomain` warning naming a newer source → never trust `no_errors_found` or a benchmark answer until rebuilt.
- Direct `POST http://127.0.0.1:25982/tools/...` returns **400** on this bridge build — use the MCP tools; drive the Editor via `execute_csharp` / `execute_menu` and read results from `Logs/Editor.log`.
- `execute_csharp` in Play Mode refuses `read_only` — pass `paths_hint` explicitly.
- Snippet assembly boundary: qualify `UnityEngine.Object.FindAnyObjectByType<T>()`; game types (`Minimap`, `CarController`, `RoadPath`) are in the **global namespace**.
- Reading `Logs/Editor.log` from inside an `execute_csharp` snippet throws `Sharing violation` — read it with PowerShell instead.
- `Editor.log` rotates on Editor restart; the previous session lives in `Editor-prev.log`.
- The window's model selection resets to `qwen2.5-coder:3b` on restart. qwen fails with an Ollama-side **"prediction aborted"** — documented observed behavior; per spec §10 do **not** implement a prose-JSON detector and do **not** auto-switch models.
- `gemma4:e2b` emits **0 native tool calls** and answers from the evidence block — expected.
- **NEVER rewrite these UTF-8 docs with `Get-Content`/`WriteAllLines` in Windows PowerShell 5.1** — no-BOM files get decoded as ANSI and every em-dash becomes mojibake (this happened and had to be repaired). Use the editor file tools, or `[System.IO.File]::ReadAllText($p,[Text.Encoding]::UTF8)` with an explicit UTF-8 round-trip.
- PowerShell here-strings piped through cmd get mangled; write `.ps1` files under `C:\Users\NITRO\AppData\Local\Temp\zcode-phase4c\`. The `send-chat.ps1` / `poll-chat.ps1` there target the dead raw-POST route and are **not** usable.
