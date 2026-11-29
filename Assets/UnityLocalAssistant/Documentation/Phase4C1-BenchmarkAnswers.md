# Phase 4C.1 B.9 — Benchmark Answers Collected (raw)

Model: **gemma4:e2b** (separately documented benchmark; existing window selection qwen2.5-coder:3b failed with Ollama "prediction aborted").
Pipeline: `ContextRetriever.BuildEvidence` + `OllamaClient.SendChatAsync` + `ToolRegistry.BuildToolsJson()` — identical components to the AssistantWindow path, with a 900 s cap instead of the window's 300 s `ChatTimeoutMs` (the richer 12k evidence pushed gemma past the UI timeout).

## Q1 — CarController movement/physics  (evidence 12,693 chars)

Cited `FixedUpdate()` at CarController.cs:333, closing brace 464. Phases: reset 335-340, flip 342-347, fSpeed 350, speedPct 352, steering 356-361, angularDamping 364, airDrag 372, downforce 373, wheel loop 377, raycast 390, compression 404, suspensionForce 406, AddForceAtPosition 407, slip 415, gripCurve 416-417, mu 421, fullFriction 422, braking 430-431, driveForce 433, coast 435, longCap 437-438, latLimit 443-444, latForce 446, combined force 448, arcade yaw assist 451-463.

**Verification: 34/34 citations checked and CORRECT.**
(4C comparison: only the config header lines 1-40 was retrievable; the physics loop was invisible.)

## Q2a — RoadBuilder ↔ RoadPath  (evidence 12,918 chars) — REGRESSION FOUND

Answer cited `rb.path = rp;` at RoadNetworkImporter.cs:107 and `rb.roadWidth = rp.width;` at :108.
**Evidence inspection showed NO RoadBuilder.cs or RoadPath.cs excerpts at all** — only Editor scripts whose *names* contain "Road" (ERRoadClassMaterials, RoadMakerWindow, RoadTerrainFixer…) won the 8-script cap.
Citation check: line 107 is actually `rb.roadWidth = rp.width;` and 108 is `}` → **1 wrong / 1 right**, and the target files were absent.

### Three fixes applied as a result
1. `ContextRetriever`: exact file-name matches rank first in candidate selection (`ExactNameMatch`).
2. `MethodRetriever`: body-mention scoring requires a distinctive ≥6-char keyword and ≥3 hits (generic "Road"/"data" no longer floods).
3. `MethodRetriever`: excerpts from name-matched files get `+10` rank (`NameMatched`), and name-matched files also contribute their key public methods (a question naming a TYPE never matched a method name).

## Q2b — RoadBuilder ↔ RoadPath  (evidence 12,874 chars, after fixes)

Correct relationship; cited RoadPath.cs:18 (roadId), :19 (roadClass), :33 (GetPoints), RoadBuilder.cs:11 (roadWidth), :13 (roadMaterial), :26 (public RoadPath path), RoadNetworkImporter.cs:107.
**Verification: 6/7 correct** — line 107 is `rb.roadWidth = rp.width;` while the model quoted `rb.path = rp;` (which is at 106). Off-by-one only.
Evidence now leads with `RoadBuilder.Rebuild`, `RoadPath.GetPoints`, `RoadPath.SampleDeck`.

## Q3 — RoadTerrainCarver  (evidence 12,263 chars)

Described `ConformOne` → `ConformTerrain`, `td.heightmapResolution`, `GetHeights`, `rp.terrainMode == Conform`, `rp.SampleDeck(RoadPath.ProfileStep)`, `Stamp(...)`, `SetHeights`. Cited RoadTerrainCarver.cs:31, :33, :45 and RoadNetworkImporter.cs:105, :108.
**Verification: 3/5 correct** — :31 (`if (rp.terrainMode != RoadPath.TerrainMode.Conform) continue;`) and :33 (`var deck = rp.SampleDeck(RoadPath.ProfileStep);`) exact; :45 is blank (ConformOne is at 47); :105 exact; :108 is `}`.
(4C comparison: this question previously CONFLATED RoadTerrainCarver with ERRoadClassMaterials and got the role completely wrong. Now correct in substance.)

## Q4 — CameraSwitcher — NOT COLLECTED
Request was sent but the assembly was STALE (MethodRetriever.cs newer than Assembly-CSharp-Editor.dll), so it ran against the previous build. Forced recompile via `unity_open_mcp_recompile_scripts` compiled clean (0 CS errors) but wedged the bridge; session paused before Q4 could be re-run on the final build.

## Q5 — Minimap — NOT RUN

## Code state at pause (FINAL — do not change)
- `MethodRetriever.cs` 21,644 B; `IsNameMatched`/`_keywordsForCall` refs = 0 (clean revert); `NameMatched` refs = 8; one `Rank` definition.
- Compile: **0 CS errors** in Editor.log; Assembly-CSharp-Editor.dll rebuilt at 11:12:40, MethodRetriever.cs last touched 11:23:53 → the 11:12 build predates the final edit; a deterministic recompile was requested and completed clean, but confirm with `read_compile_errors` on resume.
