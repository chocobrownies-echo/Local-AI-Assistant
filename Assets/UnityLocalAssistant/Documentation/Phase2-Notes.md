# Unity Local AI Assistant — Phase 2 Notes (2026-11-22)

## What was built

- **`Window > Unity Local AI Assistant`** — dockable EditorWindow (UI Toolkit):
  connection status pill, model selector fed live from Ollama, streaming chat
  history, Enter-to-send prompt field, Send/Stop toggle, Clear conversation,
  animated spinner while generating.
- **`Window > Unity Local AI Assistant Self-Test`** — sends the Phase-2 Task D
  verification prompt ("Explain what a Unity MonoBehaviour is…") through the
  full UI pipeline on `qwen2.5-coder:3b` and logs the round-trip result to the
  console. Repeatable smoke test.
- **`OllamaClient`** (`Editor/AI/OllamaClient.cs`) — GET `/api/tags` and POST
  `/api/chat` on `System.Net.Http` (built into the .NET Standard 2.1 profile —
  no external packages, no UnityWebRequest).
- **`ModelManager`** (`Editor/Models/ModelManager.cs`) — live model discovery
  from `/api/tags`; nothing is treated as installed until Ollama reports it.
- **`SystemPrompts`** (`Editor/Prompts/SystemPrompts.cs`) — initial read-only
  chat persona. The Planner/Coder/Debugger/Reviewer roles (Phase 3+) will be
  variations of this prompt, not extra models.

## Design decisions

- **System.Net.Http instead of UnityWebRequest** — real `Task`-based async with
  `CancellationToken` support, and continuations resume on Unity's editor
  synchronisation context, so tokens can update UI labels directly while the
  Editor stays fully responsive.
- **Streaming is ON.** `/api/chat` runs with `stream=true`; the client reads
  NDJSON lines and renders each token as it arrives. The two details that make
  this reliable: `HttpCompletionOption.ResponseHeadersRead` (otherwise
  HttpClient buffers the whole body before returning) and per-request
  cancellation via `CancellationTokenSource` (allows mid-generation Stop).
- **JsonUtility for JSON** — zero dependencies; DTO fields map 1:1 to Ollama's
  snake_case keys (`Editor/AI/OllamaDto.cs`).

## Limitations (initial version, by design)

- Single-line prompt field (Enter sends; no multiline editor).
- Conversation history lives in memory only — it resets on script recompile or
  Editor restart.
- "Thinking" models (`gemma4:e2b`, `nemotron-3.5-bolt:e4b`) do not expose
  reasoning tokens separately here; reasoning-in-content varies by model.
- The assistant is strictly read-only: it cannot execute code or modify files.
  A code-review/approval gate arrives with the Phase 3 tool system.
- No assembly definition — code compiles into `Assembly-CSharp-Editor` via the
  `Editor` folder rule, consistent with the rest of the project.

## Endpoints used

| Endpoint | Purpose |
|---|---|
| `GET http://localhost:11434/api/tags` | model discovery |
| `POST http://localhost:11434/api/chat` | streaming chat (`stream: true`) |
