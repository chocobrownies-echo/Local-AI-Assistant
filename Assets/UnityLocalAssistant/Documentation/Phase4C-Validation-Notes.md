# Unity Local AI Assistant — Phase 4C Validation Notes (2026-11-22)

Real-world workflow validation: architecture understanding → diagnosis →
proposal → controlled apply, against the actual EastJavaRacing project.

## Run configuration

- Model: **qwen2.5-coder:3b** (spec initial) → **gemma4:e2b** (user-approved switch after the quirk below). Ollama localhost:11434, 9 models.
- Pipeline: the real `AssistantWindow` send path (ContextRetriever evidence + bounded tool loop) driven programmatically for the automated rounds; the final apply used the REAL panel flow (Review → Approve → Apply Approved Change → dialog) operated by the user.

## Finding 1 — qwen2.5-coder:3b cannot drive the tool loop (confirmed live)

Two rounds both emitted the tool call as **prose JSON in the reply text**
(fenced and unfenced) instead of native `tool_calls`; the pipeline correctly
refused to execute prose JSON, so no tool ran and no answer came back — even
after an explicit clarification turn. Stage 1 observed this "consistently";
now confirmed in a live workflow. The safe behaviour is correct (prose is never
executed); the model is simply unusable for tool workflows. **gemma4:e2b also
emitted 0 native tool calls** but answers well from the ContextRetriever
evidence block.

## Finding 2 — architecture Q&A accuracy (gemma4:e2b)

| Q | Verdict | Detail |
|---|---|---|
| A CarController | ✓ correct | 17/17 line citations verified (drivetrain L7/11, wheels L14-15, arcade L22-28, suspension L31-33, grip L36-39); honestly flagged "methods not visible in the provided lines" |
| B RoadBuilder/RoadPath | ✓ correct | 3/3 citations verified (RoadPath.GetPoints L33, RoadBuilder doc L4, `public RoadPath path` L26) |
| C RoadTerrainCarver | ✗ conflated | described ERRoadClassMaterials' marking job as the Carver's role; the evidence contained correct Carver hints (RoadPath.cs L9-16) but no Carver-file excerpt — model error on top of a retrieval gap |
| D CameraSwitcher | ✓ mostly | 8/8 citations verified (CamPreset L21-35, target L38, startIndex/transitionTime L41-42, presets L47); active-camera mechanism inferred and hedged |
| E Minimap | ◐ partial | "obtain" correct (GameObject.Find("Car") L20-21, one line off); "display" wrong — missed the player-dot block (L56-66) and claimed the map is player-centered (it is pinned top-right) |

No invented symbols anywhere. Total citation accuracy: 28/29 verified, 1 off-by-one.

## Finding 3 — diagnosis depth is bounded by retrieval, and honesty held

CarController diagnosis ×2: ContextRetriever surfaced only the keyword-dense
config header (lines 1-40 of 531) for both plain and keyword-targeted prompts.
The model correctly refused to invent bugs, but then attached high-severity
hedged "missing implementation" findings (a non-bug — FixedUpdate exists
offscreen). Diagnosis quality is capped by evidence selection; the model never
fabricated.

## Finding 4 — confirmed real bug (live-verified) and applied fix

**Minimap player marker never renders.** Live probe: the `Minimap` on Main
Camera has `player = NULL`; the vehicle root is named "2002 Acura RSX Type-S",
so `GameObject.Find("Car")` (Minimap.cs:20-21) fails silently and the dot
(L56-66) never draws. Terrain 13000×16000 at origin matches the mapping math —
checked BEFORE claiming a coordinate bug (that assumption was FALSE).

Assistant diagnosis (given scene facts + excerpt): correct problem/evidence/
conditions, Medium severity, High confidence — but its first fix hard-coded the
new name; after one correction round it produced the convention-following fix
(`FindAnyObjectByType<CarController>()` fallback + warning, mirroring
CameraSwitcher.cs:87/92). Operator assembled the model's diff into the
full-file proposal (disclosed; neither model can emit native propose_change
calls) through the standard validator+manager path.

**Applied: PROP-001-1da6 → APPLIED and verified** (attempt 3; see Finding 5).
File 2442 → 2905 B, only `Start()` changed, 0 compiler diagnostics.

## Finding 5 — the safety chain proved itself twice, and two real bugs were fixed

- Attempt 1 rolled back: the console **error-count delta** counted the MCP
  bridge's per-reload port-rebind error (0→1) as a compile failure.
- Attempt 2 rolled back: the Package Manager's access-token error tripped the
  fresh-capture signal — a third infrastructure noise source that defeated
  prefix block-lists.
- Both restores were hash-verified (backup SHA-1 `10711fd9491b` matched the
  original every time) — the rollback mechanism is real and correct.
- **Fix:** the compile verdict is now keyed to the compiler diagnostic
  signature (`": error CS"`) captured during the cycle, plus a console scan for
  errors referencing the target file; count-deltas are report-only. Attempt 3
  applied cleanly with the bridge error present and correctly ignored.
- **Also fixed (found by this phase):** the proposal panel's ScrollViews
  (`max-height` only) collapsed to 0px — items were invisible/unclickable until
  explicit heights were set in `RefreshProposalPanel`/`SelectProposal`. The
  panel had never been visually verified with a real item before.

## Regression result

Full-project diff vs the pre-phase-4B snapshot: the ONLY out-of-scope change is
`Assets/Script/Minimap.cs` (the approved target). All assistant-scope edits
stayed in `Assets/UnityLocalAssistant/`. 0 CS diagnostics after the apply =
CarController, RoadBuilder, RoadPath, RoadTerrainCarver, CameraSwitcher,
Minimap, MobileControls all compile; EasyRoads3D assets untouched; no scene,
prefab, or ProjectSettings changes. **No Play Mode test was performed —
runtime behaviour is NOT claimed verified.**

## Environment note

The unity-open-mcp bridge v1.6.0 wedges on EVERY domain reload (leaked listener
socket; only an Editor restart clears it). Four restarts were needed this
phase. Also: two AssistantWindow UI quirks — the proposal list needs the
compiled-in height fix, and the UXML's static note still reads "Stage 1".
