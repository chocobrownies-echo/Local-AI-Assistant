# EastJavaRacing — Blitar Raya Map Memory

## Current objective
Build a playable Unity racing map inspired by the user's Blitar Raya reference image, grounded in real Blitar-area topography. The attached reference is a stylized, near-square top-down map: Kelud and dense switchbacks in the northeast, flatter agricultural/city area to the north and west, hilly forested terrain and rivers to the south, and the Indian Ocean/coast along the southern edge. It uses orange main roads, thin white local roads, blue hydrography, contour/topographic shading, labels, a compass, and a scale bar.

## Decisions already made
- Playable terrain size: **13 km × 16 km** (X × Z), compressed geography.
- Create a new, non-destructive scene: `Assets/Scenes/BlitarRaya_V03.unity`; keep V02 as source/backup.
- Terrain source: **Copernicus GLO-30 DSM**, OpenTopography dataset ID `OTSDEM.032021.4326.3`, cropped bbox lon `112.040..112.380`, lat `-8.360..-7.920` (includes southern coast/ocean).
- Unity terrain: X=13000, Z=16000, height=1800, heightmap=1025; RAW row 0 is south.
- DEM-derived drainage uses priority-flood/D8 accumulation (not OSM).
- Include terrain layers, place labels + minimap, Kelud switchback road, DEM rivers/hydrography.
- Road widths: primary 14 m, regional 9 m, village 6 m. Main orange roads; village roads light/white.
- Car spawn lies on the first P3 waypoint/bend between Blitar and Ngebra, not the congested Blitar junction.
- Custom skybox/fog and a large sea plane hide the finite terrain edge. Camera uses `CameraSwitcher` and auto-finds `CarController`.
- Build settings should have V03 enabled at index 0 and V02 disabled.

## Implemented project state (from latest verified handoff)
- Main generator: `Assets/Editor/BlitarRayaV03Builder.cs`, menu item `EastJavaRacing/Build Blitar Raya V03 (DEM)`.
- Generated scene: `Assets/Scenes/BlitarRaya_V03.unity`.
- Generated terrain data: `Assets/Terrain/BlitarRaya/BlitarRayaTerrain.asset`; heightmap RAW: `Assets/Terrain/BlitarRaya/blitar_raya_heightmap.raw`.
- Terrain textures are under `Assets/Terrain/BlitarRaya/Textures/`.
- River data: `Assets/Resources/rivers.json` (2,153 segments); minimap source: `Assets/Resources/blitar_minimap.png`.
- Runtime scripts include `Assets/Script/RoadBuilder.cs` (has `surfaceColor` fallback), `RoadPath.cs`, `PlaceLabels.cs`, and `Minimap.cs`.
- DEM prep/hydrology scripts: `MapData/prepare_blitar_dem.py`, `MapData/make_rivers.py`.
- Last reported successful build/play validation: terrain dimensions correct, 5 terrain layers, 38 road objects, 21 places, 21,324 river vertices; Blitar elevation 174 m, Kelud Rim 1285 m; car on road, labels/minimap visible, ~60 FPS.
- River accumulation threshold=40000; width formula `0.07*sqrt(accum)`, clamped 4–20 m; lift=0.6 m.
- Old inactive `Roads`/`Landmarks` roots were removed from V03; expected roots include Main Camera, BlitarTerrain, Rivers_DEM, Ocean, Roads_V3, Places, and Car.
- Unity version 6000.6.7f1; Android mobile target. Project is not a git repository.

## Pending cleanup / validation
The previous handoff identified these temporary files for cleanup after the final build:
- `Assets/Editor/BlitarRayaV03Probe.cs`
- `Assets/Editor/V03Isolate.cs`
- `Assets/Editor/BlitarRayaV03AutoRun.cs`
- `MapData/inspect_v03_roads.py`
- Any temporary `Temp/*.flag` files

Check Unity is out of Play mode before asset operations, refresh/recompile, and inspect `Logs/Editor.log` for `error CS`. An optional final Play-mode visual check was still pending. Unity editor was reported running as PID 11720; logs are project-relative. The previous automation required a domain reload for `[InitializeOnLoad]`.

## Caveats and visual reference
- The latest supplied image is a visual map reference; it emphasizes coast at the south, Kelud's prominent northern/eastern switchbacks, dense blue streams, orange arterial roads, white local roads, and a south-central hilly/forested belt. Compare V03 against those cues if making further refinements.
- The builder's scene layout and verified V03 map use the earlier specified bbox and 13×16 km dimensions; do not silently replace the dataset, scene, or dimensions.
- `blitar_raya_meta.json` reportedly still contains a stale note saying “26x32 km selected”; actual selected terrain is 13×16 km.
- `TerrainLayer` is instantiated using `new TerrainLayer()` in this Unity version (not `ScriptableObject.CreateInstance`).
