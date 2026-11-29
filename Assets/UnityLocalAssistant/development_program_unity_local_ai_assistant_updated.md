# PROJECT: Unity Local AI Assistant

## 1. ROLE

Act as a Senior Unity Editor Tools Developer, C# Software Architect, and Local AI Integration Engineer.

Your task is to develop and maintain a functional, stable, and model-agnostic Unity Local AI Assistant inside my existing Unity project (`EastJavaRacing`).

You must work incrementally, inspect the existing project before modifying anything, and prioritize stability, maintainability, compatibility, and low VRAM overhead.

---

## 2. EXISTING PROJECT ENVIRONMENT

- **Project:** EastJavaRacing
- **Engine:** Unity 6.6 (6000.6.7f1)
- **Operating System:** Windows
- **Build Target:** Android
- **Graphics API:** DirectX 12
- **GPU:** NVIDIA GTX 1650 Ti, 4 GB VRAM
- **RAM:** 16 GB
- **Budget Constraint:** No immediate hardware upgrade budget.

This assistant is intended to support development of my existing racing game project.

- Do not create a new Unity project.
- Do not create or replace my existing Scenes.
- Do not modify existing gameplay systems unless explicitly requested.

---

## 3. AI MODEL ENVIRONMENT & PROVIDER STRATEGY

- **Primary Local Inference Provider:** Ollama (`http://localhost:11434/api/chat`)
- **Context Window Budget (`num_ctx`):** 4096 – 8192 tokens (strictly capped to prevent KV-cache spillover into System RAM while Unity Editor is active).

### Active & Evaluated Local Models

- **`qwen3.5:4b` (Primary Recommended Local Model):** Terbukti paling stabil, responsif, dan akurat dalam mengeksekusi *native tool-calling* serta *reasoning* terstruktur pada batas VRAM 4 GB.
- **`qwen2.5-coder:3b` (Lightweight Fallback):** Cepat untuk *inline coding* atau generasi C# sederhana saat VRAM sedang padat oleh *scene* berat, meski kemampuan *multi-step tool calling* berada di bawah `qwen3.5:4b`.
- **`gemma4:e2b` (Ultra-Light / CPU-RAM Fallback):** Cocok untuk inspeksi teks ringan atau ketika GPU harus diprioritaskan penuh untuk rendering Unity.
- **`nemotron-3.5-bolt:e4b` (Archived / Not Recommended for 4GB VRAM):** Cenderung memakan memori besar dan kurang optimal berjalan penuh di VGA 4 GB pada setup saat ini.

### Hybrid / Cloud Overflow Option (Opsional untuk Tugas Berat)
- Arsitektur tetap mendukung *endpoint* kompatibel OpenAI/Ollama untuk model cloud (seperti `deepseek/deepseek-v4-flash` atau `glm-5.3`) khusus saat mengerjakan analisis lintas-skrip skala besar (*Phase 7*) tanpa membebani GPU lokal.

### Operational Rules
- Verify available models using the Ollama API; do not assume every listed model is installed.
- Do not download models without asking for permission.
- Do not run multiple large models simultaneously.
- Keep the architecture model-agnostic so models can be switched without modifying core code.
- Never assume local fine-tuning is feasible on this hardware.

---

## 4. MODEL RECOMMENDATIONS FOR FUTURE USAGE (4 GB VRAM + UNITY 6)

Unity 6 (DirectX 12) secara default menggunakan sekitar **1.2 GB – 1.8 GB VRAM** saat terbuka, menyisakan ruang aman sekitar **2.2 GB – 2.8 GB VRAM** untuk LLM lokal. Panduan pemilihan model untuk penggunaan jangka panjang:

| Kategori / Skenario | Rekomendasi Model | Estimasi VRAM / Ukuran | Alasan Teknis & Kecocokan |
| :--- | :--- | :--- | :--- |
| **Daily Driver Utama (Coding + Tools)** | **`qwen3.5:4b`** (atau varian *agentic/coder* `q4_K_M`) | ~2.7 – 3.5 GB | Dukungan *native tool calling* dan *thinking/reasoning* bawaan terbaik di kelas 4B. Jauh lebih patuh pada skema JSON argumen dibanding Gemma 2B maupun Nemotron E4B. |
| **Mode Hemat VRAM (Scene Berat / Play Mode)** | **`qwen2.5-coder:3b`** (`q4_K_M`) | ~1.9 – 2.1 GB | Sangat ringan, masuk sepenuhnya ke VRAM tanpa *offload* ke RAM sistem. Ideal untuk perbaikan *syntax*, pembuatan fungsi C# tunggal, dan analisis log konsol. |
| **Inspeksi Ringan / Chat Cepat** | **`gemma4:e2b`** | ~1.5 – 1.8 GB | Latensi sangat rendah untuk tanya-jawab dokumentasi atau struktur proyek dasar saat GPU sedang terbebani rendering. |
| **Tugas Kompleks (Multi-File Refactor)** | **Cloud API Fallback** (`deepseek-v4-flash` / `glm-5.3`) | Cloud | Cocok untuk *multi-agent orchestration* atau analisis simultan `CarController` + `RoadBuilder` + `RoadTerrainCarver` yang membutuhkan konteks >16k–32k token. |

---

## 5. DEVELOPMENT PRINCIPLES

1. Build a Unity Editor Extension (`Assets/UnityLocalAssistant/Editor/`), not a runtime game feature.
2. Use Unity `EditorWindow` and UI Toolkit.
3. Keep the implementation modular.
4. Use asynchronous networking (`async/await` + `CancellationToken`) to avoid blocking the Unity Editor.
5. Enforce strict Tool Schema & Argument Sanitization (`ToolRegistry`, `ToolSchemaLoader`) to handle formatting quirks from 2B–4B parameter models.
6. Provide error handling, cancellation, and timeout support.
7. Preserve the existing project structure and avoid unnecessary third-party dependencies.
8. Keep code compatible with Unity 6.6 (`6000.6.7f1`).
9. Never overwrite existing project files without explicit approval (always use `propose_change` diff preview, backup, and rollback).
10. Never execute destructive operations or modify Scenes, GameObjects, or components without user approval.
11. Do not expose API keys, credentials, or private project information in logs.

---

## 6. TARGET FOLDER STRUCTURE

Dedicated folder: `Assets/UnityLocalAssistant/`

```text
Assets/UnityLocalAssistant/
├── Editor/
│   ├── AI/
│   ├── Context/
│   ├── Tools/
│   └── UI/
├── Models/
└── Documentation/
    └── development_program_unity_local_ai_assistant_updated.md
```

---

## 7. DEVELOPMENT PHASES & UPDATED STATUS

> *For the human-readable story of each phase — what it does, why, and the difficulties hit and how they were resolved — see* **§7.5 Development Narrative**. *The subsections below keep the terse status detail.*

### PHASE 1: PROJECT INSPECTION `[COMPLETED]`
- Inspected Unity version, project configuration, `Assets` folder structure, existing Editor scripts, Assembly Definitions, and installed packages.

### PHASE 2: EDITOR WINDOW `[COMPLETED]`
- Dockable Unity Editor Window accessible via `Window > Unity Local AI Assistant`.
- Implemented UI Toolkit chat interface, prompt input, model selector, connection status, response panel, loading indicator, and change proposals diff panel.
- **Chat Room UI Modernization (25 Nov 2026) — COMPLETED:**
  - **Markdown rendering** via new `Editor/UI/AssistantMarkdown.cs`: renders `#`–`###` headings, `**bold**`, `` `inline code` `` chips, fenced code blocks (with language tag), pipe tables (bold header + separator-row handling), and `-`/`*` bullet lists into UI Toolkit elements. Assistant bubbles now render formatted replies instead of raw markdown text; user/system bubbles stay plain.
  - **Streaming pipeline rework** in `AssistantWindow.cs`: the assistant bubble hosts a `VisualElement` container re-rendered from accumulated raw text (throttled to 60 ms per rebuild, flushed at each tool-loop turn end and at final). The raw tool-call JSON cleanup now operates on the accumulated string before re-render.
  - **Composer card** (`ChatWindow.uxml`/`.uss`): input row wrapped in a rounded card with focus highlight, placeholder *"Ask me anything about your project…"*, and three racing-themed quick-prompt chips (*Check the console for errors*, *Outline CarController.cs*, *Review my car physics handling*) that send on click. Chip texts centralized in the `QuickPrompts` array (easy to edit).
  - **Message card restyle**: user/assistant bubbles are now rounded cards with subtle borders instead of left-accent bars; system notes keep the amber tint.
  - Verified with a forced live recompile — clean result, no new compiler errors.
  - **Window-size squeeze fix + Excel-style tables (25 Nov 2026) — COMPLETED:**
    - The window can be maximized/docked at any size, but the interface outside the chat area must never be squeezed: `minSize = (300, 240)` on `AssistantWindow`, and all chrome elements (`.header`, `.model-row`, `.proposal-panel`, `.composer`, `.footer`) are now `flex-shrink: 0`. Only `.chat-history` is the flexible child (`flex-grow/flex-shrink: 1`, `min-height: 60px`) — below the minimum the chat list scrolls instead of pushing the composer/footer off the window.
    - **Excel-style table rendering** (`ChatWindow.uss` + `AssistantMarkdown.cs`): tables now draw a full 1px grid (table = top+left, every cell = right+bottom, so no doubled lines); rows are `nowrap` so columns always stay aligned; all columns get equal width (`flex: 1 1 0` + `overflow: hidden`); the header row is bold on a tinted background; cell text now parses inline `**bold**`/`` `code` `` via `AppendInline` (raw asterisks no longer visible), with a plain `.md-cell-text` label for markup-free cells.
    - Verified: zero `error CS` after the latest "Reloading assemblies" in `Logs/Editor.log` (live bridge was in a stale domain-reload state at check time — process responsive, log tail fresh).

### PHASE 3: OLLAMA INTEGRATION `[COMPLETED]`
- Implemented asynchronous Ollama HTTP client with availability checks, installed model discovery, model switching, timeout, error handling, and cancellation support.

### PHASE 4: CODING ASSISTANT `[COMPLETED]`
- Implemented C# code explanation, generation, debugging assistance, and code review.
- Implemented in-memory code proposal (`propose_change`) with diff preview, automatic backup, and rollback safety mechanisms.

### PHASE 5: PROJECT CONTEXT AND RETRIEVAL `[COMPLETED]`
- Implemented `CSharpScanner` and `ScriptSearch` excluding `Library`, `Temp`, `Obj`, `Logs`, build output, and third-party demo folders.
- Implemented token-efficient **Method-Level Retrieval** (`ScriptOutlineParser`, `MethodRetrievalTools.cs`: `script_outline`, `read_method_body`, `read_code_range`) with strict context ceilings.

### PHASE 6: UNITY EDITOR & SCENE INSPECTION TOOLS `[COMPLETED - READY FOR MODEL BENCHMARK]`
Status: **Selesai secara arsitektur & infrastruktur tool.** Seluruh *tool* telah terdaftar pada `ToolRegistry.cs` dan `tool_definitions.json`. Akurasi eksekusi kini bergantung pada kapabilitas *tool-calling* model yang dipilih:
- **Project & Script Tools:** `project_list`, `project_search`, `script_search`, `script_outline`, `read_method_body`, `read_code_range`.
- **Console Diagnostics:** `console_read` untuk membaca error/warning kompilasi Unity secara langsung.
- **Scene & Hierarchy Inspection:** Inspeksi hierarki Scene, GameObject aktif/terpilih, dan properti Component.
- **Test Runner Integration:** Dukungan eksekusi dan pembacaan hasil Unity Test Runner.
- **Safe Code Modification:** `propose_change` dengan sanitasi argumen otomatis.

### PHASE 7: AGENT ORCHESTRATION `[IN PROGRESS — STEP 1 COMPLETE, STEP 2 PENDING]`
- Implement logical agent roles: **Planner** -> **Context Retriever** -> **Coder** -> **Reviewer** in a controlled loop before user approval.
- *Note:* Best executed using `qwen3.5:4b` with compressed prompts or a Cloud API model to avoid multi-turn context overflow on 4 GB VRAM.

**Phase 7 Step 1 — Cloud API Overflow Provider (25 Nov 2026) — COMPLETED & VERIFIED (live recompile clean):**
  - **Problem solved:** a 4 GB VRAM card can only afford a small local model with an 8192-token context, which overflows on multi-turn agent work (planner → retriever → coder → reviewer over several large scripts). This step routes heavy work to an OpenAI-compatible cloud endpoint so the local GPU never holds that KV-cache. The architecture stays **model-agnostic / provider-neutral** — switching is a config change, not a code change.
  - **Provider abstraction (`Editor/AI/ChatProvider.cs`):** new `IChatProvider` interface (`DisplayName` + `SendChatAsync(model, messages, onToken, ct, toolsJson) → ChatTurnResult`). Both `OllamaClient` (local) and the new `OpenAIClient` (cloud) implement the *same* shape, so the chat loop, tool execution and conversation history are identical regardless of where the model runs.
  - **OpenAI client (`Editor/AI/OpenAIClient.cs`):** streaming SSE `/chat/completions` client. Works with DeepSeek, Zhipu/GLM, Moonshot, or Ollama's own `/v1` compatibility layer. Accumulates incremental tool-call fragments by `index` (reconstructing `id`, `name` and the JSON-string `arguments`); handles bare-JSON error bodies and non-streamed full completions; same 512 KB / 8 MB hard stream limits as the local client; fully cancellable; no third-party deps (System.Net.Http).
  - **Provider-neutral conversation type:** `OllamaChatMessage` gained `tool_call_id` + `tool_calls` (the OpenAI assistant→tool pairing contract) and `OllamaToolFunction` gained `arguments`/`argumentsJson`. **Local flow is provably unchanged:** `OllamaClient.BuildOllamaPayload` now builds the Ollama request explicitly (only `role`/`content` + `tool_name`/`name` on tool results) so the new OpenAI fields are **never leaked** into Ollama's wire format (Ollama pairs tool results by `tool_name`).
  - **Settings & key safety (`Editor/AI/ProviderSettings.cs`):** EditorPrefs-persisted base URL / model / API key. The API key is **never logged** and travels only in the `Authorization: Bearer` header (operational rule 11); the UI shows a masked field, and the key can instead be read from the `UNITY_LOCAL_ASSISTANT_CLOUD_API_KEY` env var to keep it out of EditorPrefs entirely.
  - **UI (`ChatWindow.uxml` / `.uss` / `AssistantWindow.cs`):** a "☁ Cloud" toggle + cloud-model field + "Endpoint…" foldout (base URL, masked API key, Save / Remove-stored-key, live status). Selecting it routes the whole turn to the cloud provider; the local model row is dimmed while cloud is active so the active provider is obvious. The provider for a turn is fixed at send time (a mid-loop toggle cannot split one conversation across backends).
  - **Verification (protocol):** a `dotnet` harness ran the **real** `JsonLite`/`OllamaDto`/`OpenAIClient`/`OllamaClient` source against a Unity-faithful `JsonUtility` stub — **34/34 tests pass** (SSE tool-call accumulation, request round-trip with `arguments`-as-JSON-string + `tool_call_id` pairing, the Ollama no-leak guarantee, error bodies, non-streamed completions, encode/decode round-trip).
  - **Verification (compile):** the **entire plugin** (all 31 `Editor/**/*.cs`, including the refactored `AssistantWindow.cs`) was compiled verbatim against the **real Unity 6000.6.7 module assemblies** (Core / UIElements / IMGUI / JSONSerialize / InputLegacy + UnityEditor.Core / UnityEditor.UIElements) and the project's own TestRunner assemblies — **Build succeeded, 0 warnings, 0 errors**. This confirms the `_cloudEnabled` CS0103 entries that were still in `Editor.log` are stale (captured mid-edit during the refactor) and the final source is compile-clean, so the pending live recompile is expected to come back clean.
  - **Toggle bug caught & fixed pre-compile:** Unity 6 `Toggle` has **no `changed` event** (confirmed by reflection against `UnityEngine.UIElementsModule` 6000.6.7f1), and the generic `RegisterCallback<ChangeEvent>` surface proved unreliable in this environment — so the final wiring subscribes to **no toggle event at all**: `_cloudToggle.value` is simply polled at the single decision point (`OnSendClicked`) and persisted to `ProviderSettings.Enabled`, which is also how the toggle is seeded on window re-open.
  - **Live recompile CONFIRMED CLEAN (25 Nov 2026, 5:44 PM):** after the editor was reopened (3 Unity instances had been fighting over bridge port 25982, leaving a stale `reloading` instance-lock), a fresh `Reloading assemblies` (Editor.log line 4615) came back with **0 `error CS`** and `Scripting: successfully reloaded assembly`. The 12 stale `_cloudEnabled` CS0103 entries from the mid-edit window are gone. Per the project's verify convention the *project* `Logs/Editor.log` is the source of truth (not `bridge_status`, which still reported `dead_bridge` on a stale lock — cosmetic). **Step 1 is done.** Step 2 (Planner → Retriever → Coder → Reviewer loop) is next.

**Phase 7 Step 1b — Multi-Provider Model Selector UI, ZCode-style (26 Nov 2026) — COMPLETED & VERIFIED (headless compile clean):**
  - **Scope (UI-layer only, constraint 1):** replaced Step 1's cramped `DropdownField` model row + inline "☁ Cloud" checkbox + `Endpoint…` foldout with a compact **model-selector trigger** in the header (`[provider icon] provider ▾` + `↻` refresh + `⚙` settings). Clicking it opens a **floating overlay popover**; its **Manage models** entry opens a **two-pane Model settings** view. The **backend is untouched** — Ollama/OpenAI HTTP clients, the tool registry, and patching are unchanged; the provider is still resolved at the single decision point (send). Preserved verbatim: top status bar, the `Change proposals (0)` foldout, the chat scroll view, the quick-action chips, and the bottom composer.
  - **New data layer (`Editor/AI/ProviderStore.cs`):** `ProviderConfig` (id, name, baseUrl, `ApiFormat` = OpenAI-Compatible / Anthropic / Ollama-Native, masked `apiKey`, `isEnabled`, `isBuiltIn`, `selectedModel`, `List<ModelEntry>` with capability tags) + `enum EffortLevel` (Low/Medium/High/Max). Persisted to **EditorPrefs as JSON** (`ula.providers.json`, `ula.active.provider`, `ula.effort`). **First-run migration** carries Step 1's single cloud endpoint (`ProviderSettings`) into a "DeepSeek" custom provider, always creates the built-in local Ollama entry, and maps the old ☁ Cloud toggle onto the active-provider id — an existing setup keeps working unchanged.
  - **Popover (TARGET UI 1):** primary card = active-provider header row (icon + name + `API`/`Local` badge + chevron) that reveals a cascading **provider sub-menu** (enabled providers with `✓` on the active one, divider, bottom **Manage models** action); a **Models** section (rows with `Vision`/`Tools`/`Local` capability pills, `✓` on the selected model); and an **Effort footer** (muted `Effort` label + bold level + `Ctrl+T` badge, a window **`Ctrl+T`/`Cmd+T`** shortcut to cycle the level, and a `SliderInt` with a teal→blue gradient track + white thumb).
  - **Model settings (TARGET UI 2):** two-pane (~200 px sidebar + flexible detail). Left: **LOCAL / BUILT-IN** (Ollama) + **CUSTOM PROVIDERS** (saved providers; status dot green=ready / orange=incomplete / gray=disabled). Right detail card: provider icon + editable name (read-only for Ollama) + Enable toggle + `⋯` context menu (Duplicate/Delete) + Base URL + API Format `DropdownField` + **API key** field + **Model list** (capability tags, `×` delete, `+ Add model` inline editor, empty-state box) + footer **Save Provider** button + readiness status ("Ready" green / "Incomplete — set …" amber).
  - **Bug fix (constraint 2):** the `Unknown type: 'UnityEditor.UIElements.PasswordField'` UXML error is gone — the API key is now a standard `UnityEngine.UIElements.TextField` with `isPasswordField = true` plus an inline eye-toggle button (👁/🙈) that flips `isPasswordField` and re-masks/reveals the value.
  - **Verification (compile):** the whole plugin was verified with the **headless batch compile** (`unity_open_mcp_compile_check`, exact 6000.6.7f1 install, editor closed so no lock/bridge interference) → **`compile_passed`, 0 errors, exit 0**. The real compiler surfaced three genuine API mismatches that were fixed before it passed: (a) **`SliderInt` has no `valueChanged`** in this build (CS1061) → switched to `RegisterCallback<ChangeEvent<int>>`; (b) **`TrickleDown` has no `.Bubble`** (CS0117) — `TrickleDown` is a single-value marker enum (only `TrickleDown.TrickleDown`) → used the no-arg `RegisterCallback` overload (defaults to the trickle-down phase); (c) **`TextField`/`BaseTextField` have no `placeholderValue`** (CS1061 — that property belongs to `DropdownField`) → removed the three placeholder sites (the fields keep their UXML labels; the code-created add-model field gets an inline hint `Label` instead).
  - **Live state / verify path:** the editor's asset-watcher had **wedged** (log frozen, live MCP bridge down after a mid-edit compile failure) and the running editor held the project lock, so the final green was obtained via the **headless** path rather than a live recompile. Reopen the editor to use the window — EditorPrefs (providers / effort / active provider) already persist across the restart, and the migrated "DeepSeek" provider + built-in Ollama entry appear on first open of the settings view.

### PHASE 8: TESTING, BENCHMARKING & GAME DEBUGGING `[IN PROGRESS — ACTIVE FOCUS]`
- Validate end-to-end tool-calling stability using `qwen3.5:4b` on real **EastJavaRacing** scripts.
- Benchmark RAM and VRAM consumption across `qwen3.5:4b`, `qwen2.5-coder:3b`, and `gemma4:e2b` alongside Unity 6.

### PHASE 9: MODEL-AWARE CONTEXT BUDGETS `[COMPLETED — 26 NOV 2026, COMPILE VERIFIED]`
- **Problem:** every context budget was hardcoded for a ≤4B local model (Phase 4A): `num_ctx 8192` / `num_predict 2048` in `OllamaClient`, `MaxToolTurns = 4` / `MaxToolResultChars = 2400` in `AssistantWindow`, `DefaultBudgetChars = 4500` in `ContextRetriever`, and "8192 tokens" baked into both system prompts. A cloud model (128k+ window) or a ≥4B local model was throttled to the same tight budgets — visible in chat as "Tool loop limit reached" on 4-turn questions and "4424/4500 chars" evidence ceilings.
- **New choke-point (`Editor/AI/AssistantBudget.cs`):** `struct AssistantBudget` (NumCtx, NumPredict, MaxToolTurns, MaxToolResultChars, RetrievalBudgetChars) with `CompactDefaults` (8192 / 2048 / 4 / 2400 / 4500 — exactly the old hardcodes) and `LargeDefaults` (16384 / 4096 / 8 / 6000 / 9000). `ParseParameterSizeB` reads Ollama's `details.parameter_size` ("7b"→7, "8x7b"→56, MoE "e4b"/""→0 = unknown); `TierForParameterSize`: ≥4B → Large, below/unknown → Compact. `Resolve()` applies per-provider overrides (0 = tier default) and clamps to sane floors.
- **Tier detection + override (`ProviderStore.cs`):** `ProviderConfig` gained `budgetOverride` (-1 auto / 0 compact / 1 large) + five numeric override fields, all persisted in the existing `ula.providers.json` blob (zero-migration). `ProviderStore.EffectiveBudget(p, autoTier)` is the single resolver: cloud providers are **always Large by type**; local Ollama models come from their live `/api/tags` parameter size (data already cached in `ModelManager` — no new API call).
- **Wiring:** `IChatProvider.SendChatAsync` gained optional `numCtx`/`numPredict` (defaults = old hardcodes, so existing call sites are byte-identical). `OllamaClient` emits them into `options`; `OpenAIClient` accepts but deliberately does NOT send them (a cloud endpoint owns its window; sending `max_tokens` could hard-cap long answers). `AssistantWindow.OnSendClicked` resolves the budget **once per turn**, rewrites the conversation's system prompt via `SystemPrompts.ForModel(model, numCtx)`, and passes `budget.RetrievalBudgetChars` into `ContextRetriever.BuildEvidence` (which already accepted a `budgetChars` parameter). The tool loop, `TruncateForModel` and the "Tool loop limit reached (N turns)" note all read from the budget.
- **Dynamic system prompts (`SystemPrompts.cs`):** the hardcoded "8192 tokens" in both prompts is now the live `numCtx`. **Bug fixed en route:** `SystemPrompts.ForModel()` (the nemotron prompt selector) was **never called** in the live chat — `NewConversation()` always used the generic prompt; it now runs per turn.
- **UI (`ChatWindow.uxml` / `.uss` / `AssistantWindow.cs`):** a **"Context & budget" foldout** in the Model settings detail panel — Tier dropdown (Auto / Compact / Large), five IntegerFields (0 = tier default), and a live **"→ effective"** preview line (ctx, predict, turns, chars/result, retrieval) computed from the current field values before Save. The Save button now works for the built-in Ollama provider too (its other fields stay read-only; budget values persist). Model-selector popover + settings model list show the model's **parameter-size badge** (e.g. `7B`, `4B`) so the auto tier is self-explanatory.
- **Deliberately untouched:** the 512 KB / 8 MB stream safety limits in both clients (memory protection, not context budget) and the proposal 256 KB / LCS 4M budgets (different domain).
- **Verification (compile):** live `Assets/Refresh` via MCP — the first pass surfaced exactly one real error (CS0029: `DropdownField.choices` is `List<string>`, not `string[]`) which was fixed; after the second refresh the project `Logs/Editor.log` shows `Reloading assemblies after forced synchronous recompile` with **0 `error CS` after the reload marker** (verified by line-position comparison, per the project's verify convention — the MCP bridge lock read stale `reloading` on a healthy process, a known cosmetic quirk). UXML parse clean (no new USS warnings from the added foldout; pre-existing `border`/`z-index` warnings unchanged). **Remaining live check:** open the window, pick a small vs a large model, and confirm the resolved numbers in the foldout preview + that a ≥4B model gets 16384 ctx / 8 turns in chat.

### PHASE 10: IMAGE ATTACHMENTS (CHAT VISION INPUT) `[COMPLETED — 26 NOV 2026, COMPILE VERIFIED]`
- **Problem:** the chat composer was text-only — the user could not show the assistant a screenshot (e.g. a console error, a scene view, a reference image from a design doc) to ask about. A racing-dev workflow that "reads a photo" — "what's wrong with this render?", "reproduce the crossroad in this screenshot" — was impossible.
- **Data model (`Editor/AI/OllamaDto.cs`):** `OllamaChatMessage` gained `List<string> images` (base64 payloads). Only **user** messages ever carry images; the conversation list itself stays text, so the same list round-trips through both providers.
- **Wire forms (both providers, no new API surface):** `OllamaClient.BuildOllamaPayload` emits `"images":[…]` on the message when present (Ollama's native vision shape). `OpenAIClient.BuildRequestPayload` reshapes an image-carrying user message into OpenAI **content parts** — a `text` part + one `image_url` part per attachment as a `data:image/png;base64,…` URI — and keeps the cheap plain-string `content` for text-only messages. Nothing is logged (the base64 blob stays inside the request body only).
- **Composer UI (`AssistantWindow.cs` / `ChatWindow.uxml` / `.uss`):** a **📎 attach button** in the input row opens a native file dialog (filters `.png/.jpg/.jpeg/.webp/.bmp`, starts in the active scene folder). **Ctrl+V / Cmd+V** pastes a screenshot off the clipboard. Pending images show as a **removable chip strip** above the input; the send bubble shows the question + a `📎 filename` summary. Limits: 4 images / 4 MB each, enforced before any send.
- **Guard rails:** a **heuristic vision-model check** (`ModelLooksVisionCapable`) blocks the send with a clear message when the selected model id matches no known vision family (llava, minicpm-v, qwen2.5-vl, gemini, …) — so a text model doesn't silently drop the image. The outgoing message gets an explicit `[The user attached N image(s): …]` trailer so the model is told to look. Attachments ride **only on the next send** and are cleared immediately after (and on Clear / window close), so they never pollute later turns.
- **Clipboard helper (`Editor/UI/ClipboardImage.cs`, NEW):** this Unity 6 build has **no `UnityEngine.ImageUtility`** (confirmed CS0234 against the live editor assembly), so pasted screenshots are read directly off the Windows clipboard: `CF_BITMAP` → `GetObject`/`CreateCompatibleDC`/`GetDIBits` (32-bit top-down BGRA) → per-pixel channel swap to RGBA → `Texture2D.SetPixelData` → `EncodeToPNG`. Windows-only, editor-only, fails gracefully with a human-readable note (no image on clipboard / not 32-bit).
- **System prompt (`SystemPrompts.cs`):** new rule (7) — "if the user's message carries attached images, they arrive with the user message: read them, describe what you see, and reference them in your answer."
- **Deliberately untouched:** the tool loop, retrieval budget, and all Phase 9 budget logic. Images are an input channel only — no new tools, no scene writes, still a read-only assistant that can never modify files.
- **Verification (compile):** iterated against the **live** editor via MCP. The live `CompilationPipeline` caught the real errors as they were fixed: `KeyboardEvent` → `KeyDownEvent` (no `KeyboardEvent` type in this UI Toolkit build, CS0246); `const string[]` → `static readonly` (CS0133); missing `UnityEngine.ImageUtility` (CS0103/CS0234) → replaced with the self-contained `ClipboardImage` P/Invoke helper; `SetPixelData(byte[],int)` (not `SetPixels32`, CS1503) + fully-qualified `UnityEngine.Object` (CS0104). After a deterministic forced recompile + `AssetDatabase.Refresh` (the new file had to be imported to enter the compile unit), `Logs/Editor.log` shows **0 `error CS` after the last "Reloading assemblies"** and `Assembly-CSharp-Editor.dll` rebuilt newer than source; the live bridge then reported `no_errors_found`. **Remaining live check (manual):** open the window, attach a screenshot (📎 or Ctrl+V) on a **vision model** (e.g. llava / qwen2.5-vl) and confirm the model references the image; also confirm the text-model guard fires.

### PHASE 11: TOOL SCHEMA DRIFT FIX + APPLYABLE CREATE PROPOSALS `[COMPLETED — 27 NOV 2026, COMPILE VERIFIED]`
- **Problem (user-reported):** in chat, the model called `read_code_range` and the registry answered "unknown tool 'read_code_range'" → "Generation cancelled". Root cause: **two sources of truth for the tool schema**. `tool_definitions.json` (a stale Phase-1 artifact) still advertised the retired names (`read_code_range`, `get_script_outline`) and was merged *over* the built-in `ToolsJson`, which had the current names (`script_read`, `script_outline`, …); `ToolRegistry.TryExecute` only knew the current names, so anything the stale JSON advertised was guaranteed to fail at execution time.
- **Single source of truth (`Editor/Tools/ToolRegistry.cs`):** the built-in `ToolsJson` verbatim string is now the canonical schema — the `get_scene_hierarchy`, `inspect_gameobject` and `run_unity_tests` schemas moved in from the JSON file, so all 11 tools are built in. A canonical `ExecutableToolNames` whitelist (exactly the 11 names `TryExecute` dispatches) guards the merge: external entries with unknown names are **dropped + logged**, duplicates of built-ins are skipped, and surviving entries are re-wrapped into `{"type":"function","function":{…}}` (via `JsonLite.ExtractAllObjects/ExtractAllStrings/DecodeJsonString`) — the legacy extensibility path still works, but retired names can never be advertised again. `tool_definitions.json` emptied to `[]`.
- **Prompt & error-text sync:** `SystemPrompts.cs` (both `ForContext` and `NemotronAssistant`) now list the exact 11 tools and the correct proposal rules (modify = complete file, create = complete file, delete = preview-only); `MethodRetrievalTools` error text "Gunakan get_script_outline" → "Gunakan script_outline"; `ToolExecutor` helper messages `read_code_range` → `script_read`.
- **Capability answer (verified): the assistant CAN now both MODIFY and CREATE code and apply it to disk — with approval.** The Stage 2 pipeline: model calls `propose_change` (registered **in memory only**, never writes) → user clicks **Approve** in the proposal panel → user clicks **Apply Approved Change** (confirm dialog showing the exact write) → `ProposalApplier` re-validates the path firewall → stale check (SHA-1 of the on-disk file vs the proposal's snapshot) → **verified backup** outside `Assets/` (`C:\Users\NITRO\EastJavaRacingBackups\LocalAssistant`) → write (BOM-preserving) → read-back verify → `AssetDatabase.ImportAsset/Refresh` → compile watch via `EditorApplication.update` ticks + `error CS` capture from `Application.logMessageReceived` → **Applied**, or **automatic rollback** (exactly one attempt) when new compile errors appear. `ChangeProposalValidator`/`ProposalApplier` are now wired for `create` too: the target must NOT exist (stale check), parent folders are auto-created on write, no backup is needed because **rollback of a create = deleting the new file** (+ best-effort empty-parent cleanup under `Assets/` + `Refresh`); the apply gate accepts Modify + Create, **delete remains preview-only**. The panel's apply dialog carries a create-specific safety note.
- **Self-test coverage (`Editor/Proposals/Stage2SelfTest.cs`):** the phased Stage 2 self-test grew from 4 to **7 phases + a post-reload finalizer** — Phase 5 (create-apply: refusal without approval, "already exists" rejection when the file is planted on disk, valid create → approve → apply → file on disk with byte-exact content), Phase 6 (create-rollback: deliberately broken create → failing compile → automatic delete), Phase 7 (post-rollback assertions: `RolledBack` + `success` + file gone) + regression runs of the Phase 4A/4B self-test menus. **Live run pending** (menu `Window/Unity Local AI Assistant Phase 4B Stage 2 Self-Test`).
- **Follow-on fix — invalid `ToolsJson` braces (27 Nov 2026):** when the `get_scene_hierarchy`/`inspect_gameobject`/`run_unity_tests` schemas were moved *into* the built-in `ToolsJson` verbatim string (above), two closing braces were dropped on the way in: the `get_scene_hierarchy` entry ended `…(default false)." } } } },` (4 closers, missing the entry-close `}`) and `run_unity_tests` ended `…name filter." } } } }` (4 closers, same). The result was **malformed JSON** (net +2 unclosed `{`); a strict parser rejected the whole request. This only bit the **cloud / OpenAI-compatible path** (`OpenAIClient.BuildRequestPayload` splices `BuildToolsJson()` verbatim into the `tools` field) — endpoints returned `HTTP 400 … invalid_json` / "Malformed JSON in request body". The **local Ollama path tolerated it** (it re-parses permissively / drops the bad `tools`), which is why local chat kept working while cloud requests (Coarena gemini-3-flash, tokenlab AMD) 400'd on every turn. **Fix:** restored the two missing `}` so each of the 11 entries closes `value→properties→parameters→function→entry` (`} } } } },` / `} } } } }`). Verified by extracting the verbatim string and round-tripping it through a strict JSON parser: **VALID, 11 tools, 0 structurally bad entries** (the old string failed that same parser at position 5955). Pure change inside a `@"…"`, no C# structural edit, so no compile risk.
- **Verification (compile, 27 Nov 2026):** forced recompile via the live bridge (`RequestScriptCompilation` with the dirty-scene guard bypassed — `BlitarRaya_V03.unity`'s dirty flag re-sets continuously from a scene process, so the deterministic recompile had to run with `ignore_scene_dirty`). `Logs/Editor.log`: **0 `error CS` after the last "Reloading assemblies"**; live bridge `no_errors_found` (generation 4, source matches); **live reflection probe** against the running assembly's private `ToolRegistry.BuildToolsJson()` returned the full JSON (7142 chars) with **exactly 11 tools and zero stale names** (`read_code_range`/`get_script_outline` absent). The original chat failure (RoadBuilder/RoadPath prompt) is fixed at the source; re-running that prompt is the remaining end-to-end smoke test.

### PHASE 12: PACKAGE EXPORT FOR REDISTRIBUTION `[COMPLETED — 29 NOV 2026, COMPILE VERIFIED]`
- **Goal:** ship the plugin as a redistributable `.unitypackage` **without "Unity" in the file name** → `Local-AI-Assistant.unitypackage` (also the GitHub repo name).
- **New editor tool (`Editor/PackageExporter.cs`):** menu `Window/Unity Local AI Assistant Export Package` exports the whole `Assets/UnityLocalAssistant` folder to `<project root>/Local-AI-Assistant.unitypackage` (the `*.unitypackage` `.gitignore` entry keeps the artifact out of the repo). An explicit denylist (`'`, `'+e.message`, `500` — a stray curl cookie jar + a JS error fragment accidentally saved as assets at the plugin root) keeps junk out of the package. Result dialog shows save location + asset counts, with "Open Folder". Uses the **path-based** `AssetDatabase.ExportPackage(string[] paths, …)` overload — Unity 6000.6 marks `Object.GetInstanceID()` as **obsolete-as-error**, so the instance-id overload is unusable. `.meta` files are included by default → **GUIDs survive import**.
- **Verification (compile, 29 Nov 2026):** v1 of the script failed with 5 errors (CS0104 `Debug` ambiguous — `using System.Diagnostics`; CS0619 `GetInstanceID` obsolete-as-error; CS0117 `ExportPackageOptions.IncludeMetaFiles` does not exist in 6000.6) → all fixed in v2. `Logs/Editor.log`: **0 `error CS` after the last "Reloading assemblies"**; editor assembly mtime newer than the source file. Caveat: the bridge lockfile sat at a stale `reloading` state (reported `dead_bridge`) through the recompile window while the process was healthy — per the stale-lock rule, the log + mtime comparison decided.
- **First package shipped:** the editor was closed before the menu could be exercised, so the initial `Local-AI-Assistant.unitypackage` (771 KB, 107 assets + metas, 0 junk) was built **directly from disk**: staging copy under `%TEMP%` (never touched `Assets/`) → junk removal → canonical `packageMANIFEST` (`<epoch>` + `Assets/UnityLocalAssistant: 73984b512291970488f8926736d2bf4f`) → USTAR via Windows' built-in `tar`. Validated with `tar -tf` (123 entries, correct paths, no junk) + manifest content read-back. **Remaining manual test:** Assets → Import Package → Custom Package in a scratch project — confirm clean import + `Window/Unity Local AI Assistant` menu present.
- **Housekeeping:** the 3 junk files deleted from the project (recoverable from git history); README documents the install path (import package, or regenerate via the menu).

---

## 7.5 DEVELOPMENT NARRATIVE — WHAT EACH PHASE DID & THE DIFFICULTIES HIT

A plain-language walkthrough of every phase: what was built, why it was built that way,
and the concrete difficulties that came up (and how each was resolved). Kept here as the
human-readable history that sits alongside the terse status tables in §7 / §9 / §10.

### Phase 1 — Project Inspection
**What & why:** before writing any code, the existing project was inspected (Unity version,
`Assets` layout, existing Editor scripts, Assembly Definitions, installed packages) so the
assistant could be shaped to fit `EastJavaRacing` instead of fighting it.
**Difficulty:** the project has **no `.asmdef`** for the assistant — everything compiles into
`Assembly-CSharp-Editor`. That was fine in itself but became important later: it meant any
compile check had to mirror Unity's exact reference set (see Phase 7 difficulties).

### Phase 2 — Editor Window
**What & why:** a dockable `EditorWindow` (`Window > Unity Local AI Assistant`) built on the
UI Toolkit (UXML `ChatWindow.uxml` + USS `ChatWindow.uss`), with prompt input, model
selector, connection status, streaming response panel, and a change-proposal diff panel.
**Difficulty:** the UI had to survive any window size / docking without squeezing the chrome.
Fixed with `minSize (300×240)` + `flex-shrink: 0` on every chrome element so only the chat
list is flexible. Markdown rendering (`AssistantMarkdown.cs`) was added here so assistant
bubbles show headings/bold/inline-code/fenced-code/Excel-style tables/lists instead of raw
markdown text.

### Phase 3 — Ollama Integration
**What & why:** an asynchronous Ollama HTTP client (`OllamaClient.SendChatAsync`) with
availability checks, installed-model discovery, model switching, timeout, error handling and
cancellation, streaming via NDJSON `/api/chat`.
**Difficulty:** `Unity.JsonUtility` cannot serialize arbitrary nested tool schemas, so the
`toolsJson` payload is **spliced verbatim** into the JSON by string insertion rather than
serialized. A fallback was added because small models sometimes emit the tool call as JSON
*text inside `message.content`* instead of using the structured `tool_calls` field.

### Phase 4 — Coding Assistant
**What & why:** C# explanation/generation/debugging/review, plus an **in-memory**
`propose_change` tool with diff preview, automatic backup, and rollback — so the assistant
can suggest edits without ever writing to disk unapproved (operational rule 9).
**Difficulty:** keeping proposals strictly in-memory so a bad model output can never corrupt a
real project file. The apply path is gated behind explicit user approval with a backup/rollback
safety net.

### Phase 5 — Project Context & Retrieval
**What & why:** `CSharpScanner` + `ScriptSearch` to find code, excluding `Library`/`Temp`/`Obj`/
`Logs`/build/third-party folders, plus **method-level retrieval** (`ScriptOutlineParser`,
`MethodRetrievalTools`: `script_outline`, `read_method_body`, `read_code_range`) with strict
context ceilings.
**Difficulty:** the 4 GB card's model has a small context, so the whole file can never be
dumped in. Method-level retrieval (a brace-state-machine parser, `CSharpScanner`) extracts only
the requested methods, capped at ~12,000 chars / 8 candidate scripts. A subtle rule learned
here: the plugin's **own** folder is excluded from *auto-evidence retrieval only* (via
`ContextRetriever.IsPluginPath`), never via `ExcludedFolders`, or explicit "read my own source"
requests would break.

### Phase 6 — Editor & Scene Inspection Tools
**What & why:** a full tool suite registered in `ToolRegistry.cs` — project/script tools,
`console_read` (reads Unity compile errors/warnings), scene & hierarchy inspection,
Test Runner integration, and safe `propose_change`.
**Difficulty:** a small model garbles verbose/nested JSON schemas. The fix is a **hard
constraint** that every tool schema be *flat* (single-level `properties`, one-sentence
descriptions with explicit limits). This made tool-calling reliability on `qwen3.5:4b` stable
enough for the inspection tools to work. (The on-disk `tool_definitions.json` resource still
holds a stale 5-tool set that doesn't match the registry's 8 — wiring it in is deferred until
the names/schemas are harmonized.)

### Phase 7 — Agent Orchestration (Step 1: Cloud Overflow Provider) ✅
**What & why:** a 4 GB card can only run a small local model with an 8192-token context, which
overflows on multi-turn agent work (planner → retriever → coder → reviewer over several large
scripts). Step 1 makes the chat backend **provider-neutral** so heavy work can be routed to an
OpenAI-compatible cloud endpoint (DeepSeek / GLM / Moonshot / Ollama's own `/v1`) without the
local GPU ever holding that KV-cache. Switching is a config change, not a code change.
**How:** new `IChatProvider` (`ChatProvider.cs`) implemented by both `OllamaClient` (local) and
the new `OpenAIClient` (cloud, streaming SSE, accumulates tool-call fragments by `index`,
handles bare-JSON errors + non-streamed completions). `OllamaChatMessage` gained the OpenAI
`tool_call_id`/`tool_calls` fields; `ProviderSettings.cs` stores base URL/model/key (key never
logged, masked in UI, optional env var); the UI adds a "☁ Cloud" toggle + Endpoint foldout.
**Difficulties hit (this session):**
1. **Ollama payload leakage (regression risk).** Adding OpenAI fields to the shared
   `OllamaChatMessage` would have made `JsonUtility.ToJson` leak `tool_calls`/`tool_call_id`
   into Ollama's wire format (malformed for Ollama). Fixed by giving `OllamaClient` an explicit
   `BuildOllamaPayload` that emits only `role`/`content` + `tool_name`/`name` — verified by a
   dedicated "no-leak" harness test.
2. **Wrong SSE shape assumption.** First draft parsed `chunk.message.content`/`chunk.tool_calls`
   at the top level; the real OpenAI streaming shape is `choices[0].delta` with tool-call
   **deltas** whose `arguments` arrive as JSON-*string* fragments across chunks. Fixed with
   dedicated OpenAI response DTOs bound via real `JsonUtility`.
3. **`Unity 6 Toggle` has no `changed` event** (confirmed by reflection against
   `UnityEngine.UIElementsModule` 6000.6.7f1), and the generic `RegisterCallback<ChangeEvent>`
   surface proved unreliable here. Final design: **no toggle event subscription at all** —
   `_cloudToggle.value` is polled at the single decision point (`OnSendClicked`) and persisted
   to `ProviderSettings.Enabled`.
4. **Stale compile errors / dead bridge.** The editor was in a 3-Unity-instance port-25982
   conflict with a stale `reloading` instance-lock, so `bridge_status` said `dead_bridge` and
   `read_compile_errors` reported 11 stale errors (some from earlier mid-edit generations).
   Resolved two ways: (a) a `dotnet` harness ran the **real** AI source against a
   Unity-faithful `JsonUtility` stub → **34/34 protocol tests pass**; (b) a **full offline
   compile of all 31 plugin files** against the real Unity 6000.6.7 *module* assemblies →
   **0 warnings / 0 errors** (the trick: reference the `*Module` DLLs only, never the bare
   `UnityEngine.dll`/`UnityEditor.dll` facades, which in Unity 6.6 are *not* type-forwarders
   and cause CS0433 duplicates under plain csc). Finally confirmed live: after reopening the
   editor, a fresh `Reloading assemblies` came back with **0 `error CS`**.

### Phase 7 (Step 1b) — Multi-Provider Model Selector UI, ZCode-style ✅
**What & why:** Step 1's UI was functional but cramped — a `DropdownField` for the model, an
inline "☁ Cloud" checkbox, and an `Endpoint…` foldout. Step 1b reshapes the *selection* UX to
match the clean ZCode App design: a compact model-selector trigger in the header, a floating
cascading popover (provider → models → effort), and a proper two-pane **Model settings** view
for managing multiple providers. Strictly the **UI layer** — the HTTP clients, Ollama API,
tool registry and patching backend are untouched, and the provider is still resolved only at
send time. A new `ProviderStore` (EditorPrefs JSON) generalizes the single-endpoint
`ProviderSettings` into a provider list with capability tags, and a first-run migration lifts
the existing cloud config into a "DeepSeek" provider so nothing is lost.
**Difficulties hit (this session):**
1. **`Unknown type: 'UnityEditor.UIElements.PasswordField'`** (long-standing UXML load failure):
   Unity 6 has no such UXML-tag type. Fixed with a standard `TextField` +
   `isPasswordField = true` + an inline eye toggle that flips `isPasswordField` and re-masks.
2. **Three UI-Toolkit API assumptions the real compiler rejected** (only the genuine
   `csc`/Tundra output is trustworthy — `read_compile_errors` kept merging stale historical
   generations from the log tail): `SliderInt` has **no `valueChanged`** in 6000.6.7f1 →
   `RegisterCallback<ChangeEvent<int>>`; `TrickleDown` is a **single-value marker enum**
   (no `.Bubble`) → the no-arg `RegisterCallback` overload; `BaseTextField` has **no
   `placeholderValue`** (that's a `DropdownField`/`Pickable` property) → labels/hints instead.
3. **Wedged editor + dead bridge made live verification impossible.** The asset watcher stopped
   picking up edits (frozen log) and the live MCP bridge died in Safe Mode after a mid-edit
   compile failure, while the running editor held the project lock (headless spawn blocked).
   Resolution: user closed the editor entirely, then `unity_open_mcp_compile_check` (batch)
   ran a clean compile of the final files → **`compile_passed`, 0 errors**. Lesson: when the
   live bridge and watcher are both wedged, close the editor and verify headless — the batch
   compile is the authoritative oracle.

### Phase 8 — Testing, Benchmarking & Game Debugging (in progress)
**What & why:** shift from building tool infrastructure to **real-world validation** — proving
`qwen3.5:4b` reliably drives the tools on actual `EastJavaRacing` scripts (`CarController`,
`RoadBuilder`/`RoadPath`, `RoadTerrainCarver`), and benchmarking RAM/VRAM across the candidate
models alongside Unity 6.
**Difficulty:** the same 4 GB constraint — benchmarks must be taken with the Editor open
(~1.2–1.8 GB VRAM already used) so the numbers reflect the real working condition, not an
idealized one.

### Phase 9 — Model-Aware Context Budgets ✅
**What & why:** the Phase 4A budgets were tuned for a 4 GB card running a ≤4B model, and they
were applied to *every* provider. A cloud model with a 128k window — or a user's own ≥4B local
model — was artificially capped at 8192 ctx, 4 tool turns and a 4500-char evidence block, which
is exactly what the user hit in chat ("Tool loop limit reached" + "4424/4500 chars" on a question
that needed ~6 tool calls). Phase 9 makes the budgets **capability-tiered and user-adjustable**:
auto-detection (cloud → Large; local → from Ollama's already-fetched `parameter_size`, ≥4B →
Large, MoE/unknown → Compact) with a per-provider override, and all five numbers editable in
Model settings with a live "effective" preview. The compact tier keeps the proven small-model
values *byte-identical*, so existing setups are unaffected until they opt in.
**Difficulties hit:**
1. **`DropdownField.choices` is `List<string>`** (CS0029) — caught by the live recompile; the
   `string[]` initializer was the one API mismatch in the whole change.
2. **`const` cannot reference a `static readonly` field** — the original plan was to point
   `ContextRetriever.DefaultBudgetChars` at `AssistantBudget.CompactDefaults.RetrievalBudgetChars`
   (it is a default parameter value, hence must be a compile-time constant); resolved by keeping
   the literal `4500` with a comment that it mirrors the Compact tier.
3. **Save-button early-out hid the Ollama budget fields** — `OnSaveProvider` used to
   `return` for built-in providers before any write; the foldout is now read *before* that
   check so Ollama's tier/overrides persist too (its other fields remain disabled).
4. **Stale MCP bridge lock again** — after the clean recompile the instance lock still read
   `reloading`/`dead_bridge` while the editor was healthy (heartbeat frozen on a live process).
   Per project convention the *log* decided: last CS0029 at line 2998 **before** the reload
   marker at line 3048, zero `error CS` after → compile clean. No editor restart needed.
5. **Dead prompt API found en route** — `SystemPrompts.ForModel()` (nemotron variant) had never
   been called by the live chat; `NewConversation()` hardwired the generic prompt. The per-turn
   prompt rewrite in `OnSendClicked` fixes it as a side effect of the dynamic-`numCtx` change.

### Phase 10 — Image Attachments (Chat Vision Input) ✅
**What & why:** a racing developer constantly needs to *show* the assistant something — a console
screenshot, a scene view, a crossroad reference image from a design doc. The composer was text-only,
so "what's wrong in this render?" or "reproduce this intersection" had no input channel. Phase 10
adds an attachment path that feeds a screenshot/file/clipboard image into the *user* message, for
both the local (Ollama) and cloud (OpenAI-compatible) providers. The same `OllamaChatMessage` list
round-trips through both: Ollama gets a native `"images":[base64…]` array; OpenAI gets the message
reshaped into `content` parts (`text` + `image_url` data-URI).
**Difficulties hit:**
1. **`UnityEngine.ImageUtility` does not exist in this Unity 6 build** (CS0234, confirmed by
   compiling a probe snippet against the live editor assembly). Windows clipboard images could not
   be read the easy way, so a self-contained `ClipboardImage` helper was written: it reads the
   `CF_BITMAP` clipboard format via `GetObject`/`CreateCompatibleDC`/`GetDIBits`, converts the
   bottom-up 32-bit BGR pixels to Unity's top-down RGBA, and `EncodeToPNG`s them. Windows-only and
   editor-only, and it fails with a human note rather than throwing into the send loop.
2. **`KeyboardEvent` is not a type in this UI Toolkit build** (CS0246). The composer's paste
   handler uses `KeyDownEvent` + `Ctrl/Cmd+V` detection instead.
3. **A `const string[]` of extensions is illegal** (CS0133) — changed to `static readonly`.
4. **`SetPixelData(byte[], int)` is the correct overload, not `SetPixels32(byte[])`** (CS1503), and
   `Object` is ambiguous in this file (CS0104) — fully qualified as `UnityEngine.Object`.
5. **A brand-new file is not compiled until the AssetDatabase imports it** — the first forced
   recompile failed with `CS0103 ClipboardImage does not exist` because the file had only been
   written to disk; an `AssetDatabase.Refresh()` (fired atomically with the scene save through the
   bridge) pulled it into the compile unit, after which the deterministic rebuild was clean.
6. **Stale bridge read, again** — after the clean rebuild the offline `read_compile_errors` still
   echoed the *previous* generation's errors (line 149/151) for code that no longer existed on disk.
   Per project convention the **raw log** decided: 0 `error CS` after the last "Reloading
   assemblies", the rebuilt `Assembly-CSharp-Editor.dll` is newer than source, and the live bridge
   returned `no_errors_found`. The `read_compile_errors` offline path is a known trap when the
   editor is mid-reload.

### Phase 11 — Tool Schema Drift Fix + Applyable Create Proposals ✅
**What & why:** two independent problems surfaced at once. (1) In real chat the model called
`read_code_range` and the registry rejected it ("unknown tool" → "Generation cancelled") — the
tool *schema* the model saw and the *executor* it landed on had drifted apart. (2) The user asked
whether the assistant can already revise **or create** code and apply it directly, keeping the
two-step approval. The fix makes the schema a single source of truth (so the model can only ever
be told about tools that can actually run) and extends the proven Stage 2 apply pipeline from
modify-only to modify + create, with create-rollback semantics.
**Difficulties hit:**
1. **Two sources of truth for the tool list** — `tool_definitions.json` (Phase-1 artifact) was
   merged *over* the built-in `ToolsJson`, re-advertising retired names (`read_code_range`,
   `get_script_outline`) that `TryExecute` had long since renamed. The merge was kept (legacy
   extensibility) but made fail-safe: a canonical `ExecutableToolNames` whitelist (mirror of
   `TryExecute`'s dispatch) drops + logs unknown names and skips built-in duplicates, so the
   advertised schema and the executor can no longer diverge.
2. **Stray quote inside a C# verbatim JSON string** — two `description` lines in the built-in
   `ToolsJson` (a `@"…"` literal where `""` escapes a quote) ended `.""",` instead of `."",`, so
   the string terminated early and the compiler emitted **202 cascading errors**. Caught by a
   per-line quote-parity audit (PowerShell `[regex]::Matches(line,'"').Count` — CMD single-line
   `powershell -Command` mangles the quoting, a `.ps1` file is required).
3. **The scene's dirty flag re-sets continuously** — after the user saved `BlitarRaya_V03.unity`,
   the bridge still reported the scene dirty (some in-scene process marks it dirty again every
   tick), so the deterministic recompile path was blocked; `execute_csharp`'s `ignore_scene_dirty`
   bypass ran `RequestScriptCompilation()` instead. (Related: `recompile_scripts` has *no*
   `ignore_scene_dirty` parameter in this build — only `execute_csharp` does; and
   `CompilationPipeline.RequestScriptCompilation()` returns **void**, so it must be called as a
   bare statement, not assigned.)
4. **`read_compile_errors` kept reporting a dead generation** — its offline log-fallback re-served
   the *previous* compile generation's 50 errors (lines 146–150, the pre-fix state) long after
   the new clean generation wrote itself to `Editor.log`. The log decided: **0 `error CS` after
   the last "Reloading assemblies"**, and the live bridge returned `no_errors_found` (generation
   4, source matches). Extra belt-and-braces: a **live reflection probe** invoked the running
   assembly's private `ToolRegistry.BuildToolsJson()` and asserted the output contains exactly the
   11 canonical tools and no stale names — proving the *running* (not just the on-disk) code is
   the fix.
5. **Create-rollback needs different semantics than modify-rollback** — modify restores a verified
   backup; create has no pre-state, so rollback = `File.Delete` of the new file + best-effort
   deletion of now-empty parent folders (bounded to the `Assets/` subtree, stopping at the first
   non-empty folder) + `AssetDatabase.Refresh` (not `ImportAsset` — the file is gone). The stale
   check inverts too: create fails if the file *now exists* (it didn't at proposal time), and the
   validator's existence check for create uses direct `File.Exists` (not GUID lookup) so a file
   written by an external editor without a `.meta` still counts as "exists".
6. **The in-migrated schema was itself invalid JSON (dropped braces)** — moving the
   `get_scene_hierarchy`/`inspect_gameobject`/`run_unity_tests` entries into the built-in
   `ToolsJson` lost two closing braces, so the whole `tools` array was malformed (net +2 unclosed
   `{`). The **local Ollama path tolerated it** (permissive re-parse / drops the bad `tools`), but
   the **cloud OpenAI-compatible path is strict**: `OpenAIClient.BuildRequestPayload` splices
   `BuildToolsJson()` verbatim into the body, so every cloud turn 400'd with `invalid_json` /
   "Malformed JSON in request body" (seen on Coarena gemini-3-flash and tokenlab AMD). That
   divergence — same payload, local works / cloud fails — is the giveaway that the *request
   body*, not the endpoint, was bad. Diagnosis: extracted the `@"…"` string, round-tripped it
   through a strict JSON parser (fails at position 5955), then did a string-aware bracket-balance
   scan to localize the two under-closed entries. Fix: restored the missing `}` so each entry
   closes `value→properties→parameters→function→entry`; re-parse now returns **VALID, 11 tools,
   0 structurally bad entries**. (The earlier "stray-quote" difficulty — item 2 — was the same
   family of bug, a different instance: that one corrupted C# compilation, this one corrupted the
   *JSON value* while leaving the C# string literal syntactically fine, so it compiled clean and
   only surfaced at the wire boundary.)

### Phase 12 — Package Export for Redistribution ✅
**What & why:** the user wanted the plugin distributed as a `.unitypackage` whose file name does
not expose "Unity" — `Local-AI-Assistant.unitypackage`, matching the GitHub repo name. Two
deliverables: a permanent editor menu that regenerates the package any time the plugin changes,
and the actual first package file.
**Difficulties hit:**
1. **Three Unity 6 API mismatches in the first script version** — `using System.Diagnostics`
   made every `Debug.Log` **CS0104-ambiguous** against `UnityEngine.Debug`;
   `Object.GetInstanceID()` is **obsolete-as-error** in 6000.6 (the error message
   "Use GetEntityId instead" is a trap — `EntityId` is the **Entities/NetCode** API, not
   `UnityEngine.Object`'s); and `ExportPackageOptions.IncludeMetaFiles` does **not exist** in this
   build (it was added in later 6000.x). All three fixed by switching to the path-based
   `ExportPackage(string[], …)` overload (instance IDs avoided entirely), fully qualifying
   `System.Diagnostics.Process`, and relying on meta-inclusion being the default (it is — verified
   in the shipped archive: both `.cs` and `.cs.meta` present).
2. **The editor was closed right after the clean recompile** — the bridge lockfile stayed at a
   stale `reloading`/`dead_bridge` state, and `read_compile_errors` kept re-serving the old
   generation's 5 errors from its offline log fallback. The same stale-evidence pattern as
   Phase 11's item 4: the deciding checks were `Logs/Editor.log` (**0 `error CS` after the last
   "Reloading assemblies"**) and DLL-vs-source mtime comparison (newer = compiled).
3. **The editor being closed also meant the menu could not be exercised** — so the first package
   was built from disk with a clean-room pipeline: staging copy under `%TEMP%` (never inside the
   project's `Assets/`, so no stray files for Unity to import), junk removal, canonical
   `packageMANIFEST` (epoch line + `Assets/UnityLocalAssistant: <root-folder-guid>`), and USTAR
   with Windows' built-in `tar`. The archive was validated structurally (`tar -tf`: 123 entries,
   correct relative paths, zero junk files; manifest content read back byte-for-byte). What this
   approach still can't prove is a real Unity import — hence the remaining scratch-project import
   test.

---

## 8. IMPLEMENTATION RULES

Work one phase or debugging task at a time.

For every task:
1. Explain the implementation or debugging plan.
2. Identify files that will be created, inspected, or modified.
3. Implement only the approved scope.
4. Inspect the resulting code and check Unity 6 compatibility.
5. Run compilation checks or tests.
6. Report the results and wait for user approval before proceeding.

If an operation fails:
- Explain the actual error and identify its likely cause.
- Propose a minimal correction without silently rewriting unrelated code.

---

## 9. CURRENT AI CAPABILITY STATUS

| Kemampuan | Status Terbaru | Keterangan |
| :--- | :--- | :--- |
| Chat & Streaming dengan Ollama | **Berhasil** | Stabil dengan `qwen3.5:4b` |
| Render Markdown di chat room | **Berhasil** | Heading, bold, inline code, code block, tabel **model Excel** (grid 1px, kolom rata, header tinted, bold/code inline di sel), bullet list (`AssistantMarkdown.cs`) + composer card & quick-prompt chips |
| Window tidak menghimpit UI (ukuran bebas/maximized) | **Berhasil** | `minSize (300×240)` + chrome `flex-shrink: 0`; hanya area chat yang fleksibel (scroll saat kecil) |
| Membaca script Unity | **Berhasil** | Terverifikasi |
| Mencari simbol dan referensi | **Berhasil** | Terverifikasi |
| Method-level retrieval | **Berhasil** | `script_outline`, `read_method_body`, `script_read` |
| Sanitasi argumen & Tool Registry | **Berhasil** | Schema single-source-of-truth: whitelist `ExecutableToolNames` — model hanya bisa ditawarkan 11 tools yang benar-benar bisa dieksekusi (drift `read_code_range`/`get_script_outline` mustahil terulang; `tool_definitions.json` dikosongkan `[]`) |
| Membaca Unity Console | **Berhasil** | `console_read` aktif |
| Mengambil konteks proyek | **Berhasil** | Terverifikasi |
| Membuat proposal kode & Diff | **Berhasil** | `propose_change` aktif |
| Backup & Rollback otomatis | **Berhasil** | Aman dan terisolasi dari modifikasi otomatis |
| Memantau kompilasi | **Berhasil (Terbatas)** | Dapat membaca log error konsol pasca-kompilasi |
| Inspeksi Scene, GameObject & Component | **Siap (Tergantung Model)** | Infrastruktur selesai; membutuhkan model akurat (`qwen3.5:4b`+) |
| Dukungan Unity Test Runner | **Siap (Tergantung Model)** | Terintegrasi dalam definisi *tool* |
| Diagnosis bug kompleks | **Siap Diuji** | Fokus pada skrip inti `EastJavaRacing` |
| Play Mode verification | **Belum Diverifikasi** | Dijadwalkan pada Phase 8 |
| Cloud API overflow provider (Phase 7 Step 1) | **Selesai & Terverifikasi (live + offline)** | `IChatProvider` + `OpenAIClient` (SSE, tool-call streaming, pairing `tool_call_id`) + `ProviderSettings` (key ter-mask, opsi env var). Protokol 34/34 via harness; **31 file ter-compile bersih (0 error/0 warning) terhadap modul Unity 6000.6.7**; **recompile live bersih (0 `error CS`, log line 4615)**. Alur Ollama lokal tidak berubah (payload tidak bocor field OpenAI). Detail & kesulitan: §7.5 |
| Skema tool valid di jalur cloud (fix `ToolsJson` kurung hilang, 27 Nov 2026) | **Selesai & Terverifikasi (parse JSON strict: 11 tools, 0 salah struktur)** | Saat schema scene/test di-migrasi ke `ToolsJson` bawaan, **2 kurung `}` hilang** → array `tools` jadi JSON tidak valid (net +2 `{` tak tertutup). Jalur **lokal Ollama menoleransi** (re-parse permisif / buang `tools` rusak), tapi **jalur cloud OpenAI-compatible ketat**: `BuildRequestPayload` menempelkan `BuildToolsJson()` verbatim → tiap turn 400 `invalid_json` / "Malformed JSON in request body" (Coarena gemini-3-flash, tokenlab AMD). Fix: kembalikan 2 `}` yang hilang (masing-masing entry menutup `value→properties→parameters→function→entry`). Terverifikasi round-trip parser strict: **VALID, 11 tools, 0 entry rusak** (string lama gagal di position 5955). Perubahan murni di dalam `@"…"` (bukan struktur C#) → tanpa risiko compile. Detail & kesulitan: §7 (PHASE 11) + §7.5 (item 6) |
| Selektor model multi-provider (UI ZCode-style, Step 1b) | **Selesai & Terverifikasi (headless compile bersih)** | Trigger selector di header + popover kaskade (provider→model→effort + `Ctrl+T`) + view **Model settings** dua-pane (sidebar provider + kartu konfigurasi). `ProviderStore` (EditorPrefs JSON) + migrasi otomatis dari `ProviderSettings`; bug `PasswordField` diperbaiki (`TextField` + `isPasswordField` + eye toggle). **Compile headless 0 error**; backend HTTP/Ollama/tool/patching tak berubah. Detail & kesulitan: §7.5 |
| Multi-agent orchestration | **Dimulai (Step 1 selesai)** | Cloud provider siap; alur Planner → Retriever → Coder → Reviewer menyusul |
| Budget konteks model-aware (Phase 9) | **Selesai & Terverifikasi (compile live bersih, 26 Nov 2026)** | `AssistantBudget` (Compact 8192/2048/4turn/2400c/4500c ↔ Large 16384/4096/8turn/6000c/9000c) — tier otomatis (cloud = Large; Ollama dari `parameter_size` ≥4B = Large, MoE/unknown = Compact) + override per-provider + semua angka editable di Model settings (foldout "Context & budget" + preview efektif). `num_ctx`/`num_predict` dikirim ke Ollama, tidak ke cloud. Prompt sistem kini memakai `num_ctx` aktual (bug `ForModel` tak pernah dipanggil ikut diperbaiki). Status quo model kecil tetap identik. Detail & kesulitan: §7 + §7.5 |
| **Menerapkan (apply) proposal modify + create ke disk (Phase 11)** | **Selesai & Terverifikasi (compile live bersih, 27 Nov 2026)** | Pipeline Stage 2 kini menerima `modify` **dan `create`** (delete tetap preview-only): model `propose_change` (hanya in-memory) → user **Approve** → user **Apply Approved Change** (dialog konfirmasi) → validasi ulang firewall path → stale check SHA-1 (create: file **tidak boleh** sudah ada) → backup terverifikasi di luar `Assets/` (modify) → write (create: parent folder auto-dibuat) → read-back verify → Refresh → compile watch → **Applied** atau **rollback otomatis 1x** (rollback create = hapus file baru + bersihkan folder kosong + Refresh). Dialog apply punya catatan keamanan khusus-create. Self-test Stage 2 diperluas 4→7 fase + finalizer pasca-reload (create-apply byte-exact, create-rollback via compile gagal, + regresi Phase 4A/4B). **Sisa uji (manual):** jalankan menu `Phase 4B Stage 2 Self-Test` & ulangi prompt RoadBuilder/RoadPath lama. Detail: §7 (PHASE 11) + §7.5 |
| Membaca foto/gambar dari kolom chat (Phase 10) | **Selesai & Terverifikasi (compile live bersih, 26 Nov 2026)** | Tombol 📎 (dialog file, mulai di folder scene) + **Ctrl+V** (screenshot dari clipboard via helper P/Invoke `ClipboardImage` — `UnityEngine.ImageUtility` tidak ada di build ini). Chip lampiran yang bisa dihapus; max 4 gambar / 4 MB. Base64 ikut pesan **user** saja: Ollama → field `images[]`, OpenAI → content parts `text`+`image_url` (data-URI). Guard model-vision (llava/minicpm-v/qwen2.5-vl/gemini/…) memblokir kirim ke model teks + trailer `[The user attached N image(s)]`. Lampiran dibersihkan setelah kirim / Clear. Assist tetap read-only. **Sisa uji manual:** tempel screenshot pada model vision & konfirmasi model merujuk gambar; tes guard model-teks. Detail & kesulitan: §7 (PHASE 10) + §7.5 |
| Export plugin sebagai `.unitypackage` (Phase 12) | **Selesai & Terverifikasi (compile bersih, 29 Nov 2026)** | Menu `Window/Unity Local AI Assistant Export Package` → `Local-AI-Assistant.unitypackage` di root proyek (nama **tanpa "Unity"**; di-`gitignore`). Pakai overload `ExportPackage(paths[], Recurse)` — `GetInstanceID()` **obsolete-as-error** di 6000.6; `.meta` ikut otomatis → **GUID survive import**. Denylist 3 file sampah (`'`, `'+e.message`, `500`) di-exclude. Paket pertama (771 KB, 107 aset) dibangun dari disk (staging `%TEMP%` + `packageMANIFEST` + `tar` USTAR) karena editor tertutup; tervalidasi `tar -tf` + baca manifest. **Sisa uji manual:** import di proyek scratch (Assets → Import Package → Custom Package). Detail & kesulitan: §7 (PHASE 12) + §7.5 |

---

## 10. NEXT WORK ITEMS & PRIORITY

Fokus pengembangan saat ini bergeser dari **pembangunan infrastruktur tool** menjadi **pengujian nyata dan debugging proyek EastJavaRacing**:

| Pekerjaan | Prioritas / Beban AI | Status & Rencana Eksekusi |
| :--- | :--- | :--- |
| **Phase 4C.1 — Method-level retrieval** | Selesai | Terverifikasi kompilasi di Unity 6 |
| **Perbaikan tool-calling reliability** | Selesai | Argumen sanitasi & fallback aktif di `ToolRegistry` |
| **Debugging `CarController` (End-to-End Phase 6)** | **Prioritas 1 (Tinggi)** | Uji `qwen3.5:4b` (`num_ctx: 4096/8192`) untuk outline, baca metode fisika, dan inspeksi GameObject mobil di Scene |
| **Analisis `RoadBuilder` dan `RoadPath`** | **Prioritas 2 (Tinggi)** | Gunakan *method-level retrieval* untuk membedah logika generasi mesh jalan secara bertahap |
| **Analisis `RoadTerrainCarver`** | **Prioritas 3 (Sedang-Tinggi)** | Audit performa & logika *terrain carving* tanpa memuat seluruh file ke konteks |
| **Model benchmarking (`qwen3.5:4b` vs `qwen2.5-coder:3b`)** | **Prioritas 4 (Sedang)** | Catat kecepatan (*tokens/sec*), penggunaan VRAM, dan akurasi *multi-turn tool calling* |
| **Peningkatan compiler diagnostics** | **Prioritas 5 (Sedang)** | Tambahkan mekanisme *auto-retry* jika muncul error kompilasi setelah `propose_change` |
| **Phase 7 — Multi-agent orchestration** | **Prioritas 6 (Sangat Tinggi)** | **Step 1 (Cloud API overflow provider) SELESAI & TERVERIFIKASI** — recompile live bersih (0 `error CS` setelah `Reloading assemblies` line 4615, 25 Nov 2026) + compile offline 31 file 0 error. Susul **Step 2**: alur Planner → Retriever → Coder → Reviewer. Narasi lengkap per-fase & kesulitan di **§7.5** |
| **Phase 7 Step 1b — UI selektor multi-provider** | **Selesai (26 Nov 2026)** | **SELESAI & TERVERIFIKASI (headless compile bersih, 0 error).** Selektor model gaya ZCode (trigger + popover kaskade + effort `Ctrl+T`) + view Model settings dua-pane + `ProviderStore` (EditorPrefs JSON, migrasi otomatis) + fix bug `PasswordField`. **Aksi tersisa:** buka ulang editor untuk memakai jendela (provider sudah ber-migrasi di EditorPrefs); lalu uji popover/settings secara manual. Detail: §7 + §7.5 + §9 |
| **Phase 10 — Image attachments (chat vision input)** | **Selesai (26 Nov 2026)** | **SELESAI & TERVERIFIKASI (compile live bersih: 0 `error CS` setelah `Reloading assemblies`; bridge `no_errors_found`).** 📎 (file) + Ctrl+V (clipboard via `ClipboardImage` P/Invoke, karena `ImageUtility` tidak ada di build ini). Guard model-vision; base64 hanya di pesan user (Ollama `images[]` / OpenAI `image_url`). **Aksi tersisa (manual):** uji tempel screenshot pada model vision (llava / qwen2.5-vl) + tes guard model-teks. Detail: §7 (PHASE 10) + §7.5 + §9 |
| **Phase 9 — Budget konteks model-aware** | **Selesai (26 Nov 2026)** | **SELESAI & TERVERIFIKASI (compile live bersih — 0 `error CS` setelah `Reloading assemblies`).** `AssistantBudget` 2 tier (Compact = status quo; Large 16384/4096/8turn) + deteksi otomatis (cloud/Large, Ollama ≥4B/Large, MoE/unknown/Compact) + override & 5 field angka di Model settings + foldout "Context & budget" dengan preview efektif + badge ukuran model + prompt sistem dinamis. **Aksi tersisa (live):** pilih model kecil vs ≥4B, konfirmasi angka efektifnya di foldout & bahwa model besar dapat 16384 ctx / 8 turn; cek menu Self-Test Phase 4A/4B tetap PASS. Detail: §7 + §7.5 + §9 |
| **Phase 11 — Fix drift schema tool + apply proposal create** | **Selesai (27 Nov 2026)** | **SELESAI & TERVERIFIKASI (compile live bersih: 0 `error CS` setelah `Reloading assemblies`; bridge `no_errors_found` gen 4; probe live `BuildToolsJson()` = 11 tools, 0 nama stale; JSON strict-valid 11 tools 0 rusak).** Akar masalah "unknown tool `read_code_range`": `tool_definitions.json` stale dip-merge di atas `ToolsJson` bawaan. Solusi: schema canonical di `ToolsJson` (scene/test tools dipindah ke built-in) + whitelist `ExecutableToolNames` (entry eksternal tak dikenal di-drop + di-log; duplikat dilewati) + JSON dikosongkan `[]`; prompt & error text disinkronkan (11 tools, create dapat di-apply, delete preview-only). **Follow-on (27 Nov):** 2 kurung `}` hilang saat migrasi schema ke built-in → `tools` jadi JSON invalid → **setiap turn cloud 400 `invalid_json`** (lokal Ollama toleran); diperbaiki, parser strict kini **VALID 11 tools 0 rusak**. **Kapasitas baru:** `create` ikut pipeline Stage 2 (rollback = hapus file), self-test 7 fase + finalizer. **Aksi tersisa (manual):** (1) **chat ulang lewat cloud (Coarena/tokenlab)** — tidak boleh lagi muncul `invalid_json`/400; (2) ulangi prompt lama RoadBuilder/RoadPath di chat — model tidak boleh lagi memanggil tool tak dikenal; (3) jalankan `Window/Unity Local AI Assistant Phase 4B Stage 2 Self-Test` (kini mencakup create-apply/rollback). Detail: §7 (PHASE 11) + §7.5 + §9 |
| **Phase 12 — Export plugin sebagai `.unitypackage`** | **Selesai (29 Nov 2026)** | **SELESAI & TERVERIFIKASI (compile bersih: 0 `error CS` setelah `Reloading assemblies`; DLL mtime > source).** Menu export `PackageExporter.cs` → `Local-AI-Assistant.unitypackage` (tanpa "Unity" di nama, di-`gitignore`); overload path-based karena `GetInstanceID()` obsolete-as-error; `IncludeMetaFiles` tidak ada di 6000.6 (meta ikut = default, sudah ada di archive). Denylist 3 file sampah; file sampah dihapus dari proyek (masih ada di git history). Paket pertama 771 KB/107 aset dibangun dari disk (`%TEMP%` + manifest + `tar`), tervalidasi `tar -tf` + manifest. **Aksi tersisa (manual):** import `Local-AI-Assistant.unitypackage` di proyek scratch (Assets → Import Package → Custom Package) → konfirmasi import bersih + menu `Window/Unity Local AI Assistant` muncul; selanjutnya regenerate lewat menu export. Detail: §7 (PHASE 12) + §7.5 + §9 |