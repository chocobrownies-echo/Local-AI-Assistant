# EastJavaRacing — Blitar Raya

An open-world racing game built in Unity, set in the fictional region of **Blitar Raya**. Driving feel is inspired by **Gran Turismo 4** handling and **Forza Horizon 1** open-world exploration.

## Tech Stack

- **Unity 6** (`6000.6.7f1`)
- C# (MVC-leaning script organization under `Assets/Script`)
- Unity Input System (mobile controls supported)
- EasyRoads3D for quick road prototyping; custom **RoadArchitect** tooling for the production road/terrain pipeline
- Terrain-based open world with carved road cuts

## Project Layout

| Path | Contents |
|---|---|
| `Assets/Scenes/` | World scenes — `BlitarRaya_V03.unity` is the main/active scene |
| `Assets/Script/` | Gameplay & tooling scripts (car controller, cameras, HUD, road tools) |
| `Assets/RoadArchitect/` | Custom road-building editor tooling |
| `Assets/UnityLocalAssistant/` | Custom local-LLM editor AI assistant plugin (see below) |
| `Assets/Vehicle/` | Vehicle assets (e.g. 2002 Acura RSX Type-S) |
| `Assets/Terrain/` | Terrain data for Blitar Raya |
| `Assets/Tests/` | Editor tests |
| `Docs/` | Engineering notes & fix logs |
| `Packages/manifest.json` | UPM package list |

### Key Scripts

- **`CarController.cs`** — vehicle driving model
- **`FollowCamera.cs` / `CameraSwitcher.cs`** — chase camera & camera modes
- **`Minimap.cs` / `CompassHUD.cs`** — navigation HUD
- **`MobileControls.cs`** — on-screen touch controls
- **`RoadBuilder.cs` / `RoadTerrainCarver.cs` / `JunctionDetector.cs`** — road & terrain editing pipeline
- **`PlaceObjectSpawner.cs` / `PlaceLabels.cs`** — world decoration

## UnityLocalAssistant (Editor AI Plugin)

`Assets/UnityLocalAssistant` is a custom **in-editor AI assistant** that connects to local LLMs (Ollama) and cloud OpenAI-compatible endpoints. Highlights:

- **UI Toolkit chat window** in the Editor with markdown rendering, composer, and quick-prompt chips
- **Provider-neutral chat** — `IChatProvider` abstraction with local Ollama and cloud SSE clients; model selector + per-model context-budget tiers
- **Tool calling** — flat, token-efficient tool schemas; the assistant can create reviewable *proposals* that a user applies to the project
- **Image attachments** — file dialog + clipboard paste (vision-capable models only)
- **Grounding** — retrieves relevant project evidence (code/scene context) while excluding the plugin's own source
- **Model-aware context budgets** — auto-sizes context window per model parameter count, with per-provider overrides

See the plugin folder and `Docs/` for details.

## Getting Started

1. Install **Unity 6** (`6000.6.7f1` or newer)
2. Open this folder as a Unity project (all UPM dependencies resolve automatically)
3. Wait for initial import/compilation (the main scene is large — first open can take a while)
4. Open `Assets/Scenes/BlitarRaya_V03.unity` to play in the world

### Optional — Local AI Assistant

**Install as a package** (recommended): import `Local-AI-Assistant.unitypackage` into any Unity 6 project via **Assets → Import Package → Custom Package…** — then open **Window → Unity Local AI Assistant**. To regenerate the package inside a project that contains the plugin, use **Window → Unity Local AI Assistant Export Package** (outputs to the project root).

To use the assistant with local models, install [Ollama](https://ollama.com) and pull a model, then open the UnityLocalAssistant window in the Editor and connect.

## Notes

- `Library/`, `Logs/`, `UserSettings/`, and build artifacts are git-ignored and regenerate automatically.
- `Assets/Scenes/BlitarRaya_V03.unity` is a large scene file (~95 MB) — keep it lean; if it ever exceeds 100 MB it can't be pushed to GitHub without Git LFS or history rewriting.
