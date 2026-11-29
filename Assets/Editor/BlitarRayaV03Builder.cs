// Builds the Blitar Raya V03 map from the real DEMNAS (BIG) ~8 m DEM.
// Menu: EastJavaRacing > Build Blitar Raya V03 (DEM)
//
// Copies BlitarRaya_V02.unity, replaces the old terrain/roads/places, then adds:
//   - 13 x 16 km DEM terrain with 5 terrain layers
//   - roads matched to the road-classification reference image:
//       red touge/mountain network on Kelud (climbs + rim loop),
//       green coastal/scenic route along the south coast,
//       orange primary / yellow regional / white village main roads
//   - terrain under every road carved to a smoothed grade
//   - DEM-derived rivers (Resources/rivers.json)
//   - south-coast ocean plane
//   - place labels + minimap
//   - car spawn at Blitar and camera setup

using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

public static class BlitarRayaV03Builder
{
    // ---- DEM constants (must match MapData/prepare_blitar_dem.py) ----
    const float SIZE_X = 13000f;
    const float SIZE_Z = 16000f;
    const float HEIGHT = 1800f;
    // The reference DEM is horizontally compressed to fit the playable map.
    // Reduce elevation relief to compensate and keep roads/driving slopes gentler.
    const float TERRAIN_RELIEF_SCALE = 0.75f;
    const int RES = 1025;

    const float WEST = 112.040f;
    const float EAST = 112.380f;
    const float SOUTH = -8.360f;
    const float NORTH = -7.920f;

    const string SRC_SCENE = "Assets/Editor/BlitarRaya_V02.unity";
    const string DST_SCENE = "Assets/Scenes/BlitarRaya_V03.unity";
    const string TERRAIN_DIR = "Assets/Terrain/BlitarRaya";
    const string RAW_PATH = TERRAIN_DIR + "/blitar_raya_heightmap.raw";
    const string TERRAIN_ASSET = TERRAIN_DIR + "/BlitarRayaTerrain.asset";
    const string MINIMAP_SRC = TERRAIN_DIR + "/blitar_raya_rivers_preview.png";
    const string MINIMAP_DST = "Assets/Resources/blitar_minimap.png";

    static readonly Color PPrimary = new Color(0.95f, 0.36f, 0.05f);
    static readonly Color PRegional = new Color(0.96f, 0.72f, 0.28f);
    static readonly Color PVillage = new Color(0.96f, 0.96f, 0.92f);
    // Road-classification-map colours: red = touge/mountain, green = coastal/scenic.
    static readonly Color PTouge = new Color(0.93f, 0.16f, 0.28f);
    static readonly Color PScenic = new Color(0.20f, 0.85f, 0.40f);

    // ------------------------------------------------------------------
    //  Menu
    // ------------------------------------------------------------------
    [MenuItem("EastJavaRacing/Build Blitar Raya V03 (DEM)")]
    public static void BuildMenu() { Build(true); }

    [MenuItem("EastJavaRacing/Apply Asphalt to Primary Roads")]
    public static void ApplyPrimaryRoadAsphalt()
    {
        var material = CreatePrimaryRoadMaterial();
        string[] ids = { "P1_West_Trunk", "P3_Main_East", "P4_East_Corridor" };
        int updated = 0;
        foreach (string id in ids)
        {
            var go = GameObject.Find(id + "_Mesh");
            if (go == null) continue;
            var builder = go.GetComponent<RoadBuilder>();
            if (builder == null) continue;
            builder.roadMaterial = material;
            builder.generateRoadLines = false;
            builder.Rebuild();
            EditorUtility.SetDirty(builder);
            EditorUtility.SetDirty(go);
            updated++;
        }
        if (updated == 0)
        {
            Debug.LogWarning("No primary Roads_V3 mesh objects found in the open scene.");
            return;
        }
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        AssetDatabase.SaveAssets();
        Debug.Log($"Applied asphalt material to {updated} primary road meshes.");
    }

    // interactive=false is used by the one-shot auto-runner: saves open scenes
    // instead of showing the "save changes?" dialog.
    public static void Build(bool interactive)
    {
        if (!File.Exists(SRC_SCENE))
        {
            Debug.LogError("Source scene missing: " + SRC_SCENE);
            return;
        }
        if (!File.Exists(RAW_PATH))
        {
            Debug.LogError("Heightmap missing: " + RAW_PATH + " (run python MapData/prepare_blitar_dem.py)");
            return;
        }

        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning("V03 build: exit Play mode first.");
            return;
        }

        if (interactive)
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        }
        else
        {
            EditorSceneManager.SaveOpenScenes();
        }

        // If V03 is currently open, move away before deleting/replacing it.
        if (SceneManager.GetActiveScene().path == DST_SCENE)
            EditorSceneManager.OpenScene(SRC_SCENE, OpenSceneMode.Single);

        Directory.CreateDirectory("Assets/Scenes");
        AssetDatabase.Refresh();

        if (File.Exists(DST_SCENE)) AssetDatabase.DeleteAsset(DST_SCENE);
        if (!AssetDatabase.CopyAsset(SRC_SCENE, DST_SCENE))
        {
            Debug.LogError("Could not copy " + SRC_SCENE + " to " + DST_SCENE);
            return;
        }

        var scene = EditorSceneManager.OpenScene(DST_SCENE, OpenSceneMode.Single);

        CleanupOldMap();

        Terrain terrain = BuildTerrain();
        BuildOcean();
        BuildRoads(terrain);
        BuildRivers(terrain);
        BuildPlaces(terrain);
        SetupLighting();
        SetupCarAndCamera(terrain);
        CopyMinimap();

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, DST_SCENE);
        AddToBuildSettings();
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Selection.activeGameObject = terrain.gameObject;

        var roadsRoot = GameObject.Find("Roads_V3");
        var placesRoot = GameObject.Find("Places");
        var riversGO = GameObject.Find("Rivers_DEM");
        int riverVerts = 0;
        if (riversGO != null)
        {
            var mf = riversGO.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null) riverVerts = mf.sharedMesh.vertexCount;
        }
        var bt = Place("Blitar City");
        var rim = Place("Kelud Rim");
        Debug.Log("BlitarRaya_V03 built: 13x16 km DEM terrain, roads, rivers, places and minimap.");
        Debug.Log($"V03 check: terrain={terrain.terrainData.size} layers={terrain.terrainData.terrainLayers.Length} " +
                  $"roadObjects={(roadsRoot ? roadsRoot.transform.childCount : 0)} places={(placesRoot ? placesRoot.transform.childCount : 0)} " +
                  $"riverVerts={riverVerts}");
        Debug.Log($"V03 heights: Blitar={terrain.SampleHeight(new Vector3(bt.x, 0f, bt.y)):0}m " +
                  $"KeludRim={terrain.SampleHeight(new Vector3(rim.x, 0f, rim.y)):0}m");
    }

    // ------------------------------------------------------------------
    //  Cleanup
    // ------------------------------------------------------------------
    static void CleanupOldMap()
    {
        string[] kill =
        {
            "BlitarTerrain", "Roads", "Roads_V2", "Roads_V3",
            "Landmarks", "Places", "PlayerSpawn",
            "Ocean", "Rivers", "Rivers_DEM",
        };

        // Root-object sweep, including inactive objects (old V02 leftovers).
        var scene = SceneManager.GetActiveScene();
        foreach (var go in scene.GetRootGameObjects())
        {
            if (System.Array.IndexOf(kill, go.name) >= 0)
                Object.DestroyImmediate(go);
        }
    }

    // ------------------------------------------------------------------
    //  Terrain
    // ------------------------------------------------------------------
    static Terrain BuildTerrain()
    {
        var td = AssetDatabase.LoadAssetAtPath<TerrainData>(TERRAIN_ASSET);
        if (td != null) AssetDatabase.DeleteAsset(TERRAIN_ASSET);

        td = new TerrainData();
        td.heightmapResolution = RES;
        td.size = new Vector3(SIZE_X, HEIGHT, SIZE_Z);
        AssetDatabase.CreateAsset(td, TERRAIN_ASSET);

        float[,] heights = ReadRawHeights();
        td.SetHeights(0, 0, heights);

        ApplyTerrainLayers(td, heights);

        var go = Terrain.CreateTerrainGameObject(td);
        go.name = "BlitarTerrain";
        go.transform.position = Vector3.zero;

        var terrain = go.GetComponent<Terrain>();
        // Low pixel error so LOD-simplified ground can't sink below the road
        // decks carved into the heightmap (1800 m height range magnifies it).
        terrain.heightmapPixelError = 3f;
        terrain.basemapDistance = 9000f;
        terrain.drawInstanced = true;
        terrain.shadowCastingMode = ShadowCastingMode.On;

        return terrain;
    }

    static float[,] ReadRawHeights()
    {
        byte[] raw = File.ReadAllBytes(RAW_PATH);
        int expected = RES * RES * 2;
        if (raw.Length != expected)
            throw new InvalidDataException("Heightmap size " + raw.Length + ", expected " + expected);

        // RAW layout: uint16 LE, row-major, row 0 = south edge (same as Unity terrain).
        var heights = new float[RES, RES];
        for (int y = 0; y < RES; y++)
        {
            int row = y * RES * 2;
            for (int x = 0; x < RES; x++)
            {
                int i = row + x * 2;
                ushort v = (ushort)(raw[i] | (raw[i + 1] << 8));
                // DEM elevations are encoded relative to sea level (zero), so
                // scaling the normalized height scales terrain relief as well.
                heights[y, x] = (v / 65535f) * TERRAIN_RELIEF_SCALE;
            }
        }
        return heights;
    }

    static void ApplyTerrainLayers(TerrainData td, float[,] heights)
    {
        string[] names = { "grass", "scrub", "forest", "rock", "sand" };
        float[] tiles = { 170f, 200f, 260f, 230f, 130f };
        var layers = new TerrainLayer[names.Length];
        Directory.CreateDirectory(TERRAIN_DIR + "/Layers");

        for (int i = 0; i < names.Length; i++)
        {
            string texPath = TERRAIN_DIR + "/Textures/terrain_" + names[i] + ".png";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            if (tex == null)
            {
                AssetDatabase.ImportAsset(texPath, ImportAssetOptions.ForceUpdate);
                tex = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            }
            if (tex == null) Debug.LogWarning("Terrain texture missing: " + texPath);

            string layerPath = TERRAIN_DIR + "/Layers/terrain_" + names[i] + ".terrainlayer";
            var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(layerPath);
            if (layer == null)
            {
                layer = new TerrainLayer();
                AssetDatabase.CreateAsset(layer, layerPath);
            }
            layer.name = "terrain_" + names[i];
            layer.diffuseTexture = tex;
            layer.tileSize = new Vector2(tiles[i], tiles[i]);
            layer.metallic = 0f;
            layer.smoothness = 0.06f;
            layer.normalScale = 1f;
            EditorUtility.SetDirty(layer);
            layers[i] = layer;
        }
        td.terrainLayers = layers;

        const int ares = 1024;
        td.alphamapResolution = ares;
        var maps = new float[ares, ares, names.Length];

        float cellX = SIZE_X / (RES - 1);
        float cellZ = SIZE_Z / (RES - 1);

        for (int ay = 0; ay < ares; ay++)
        {
            int sy = Mathf.Clamp(Mathf.RoundToInt(ay / (float)(ares - 1) * (RES - 1)), 0, RES - 1);
            int y0 = Mathf.Max(0, sy - 1), y1 = Mathf.Min(RES - 1, sy + 1);
            for (int ax = 0; ax < ares; ax++)
            {
                int sx = Mathf.Clamp(Mathf.RoundToInt(ax / (float)(ares - 1) * (RES - 1)), 0, RES - 1);
                int x0 = Mathf.Max(0, sx - 1), x1 = Mathf.Min(RES - 1, sx + 1);

                float h = heights[sy, sx];
                float dz = (heights[y1, sx] - heights[y0, sx]) * HEIGHT / Mathf.Max(1f, (y1 - y0) * cellZ);
                float dx = (heights[sy, x1] - heights[sy, x0]) * HEIGHT / Mathf.Max(1f, (x1 - x0) * cellX);
                float slope = Mathf.Sqrt(dx * dx + dz * dz);

                TerrainWeights(h, slope, out float grass, out float scrub,
                               out float forest, out float rock, out float sand);

                maps[ay, ax, 0] = grass;
                maps[ay, ax, 1] = scrub;
                maps[ay, ax, 2] = forest;
                maps[ay, ax, 3] = rock;
                maps[ay, ax, 4] = sand;
            }
        }
        td.SetAlphamaps(0, 0, maps);
    }

    static void TerrainWeights(float hn, float slope,
                               out float grass, out float scrub,
                               out float forest, out float rock, out float sand)
    {
        // hn = normalised height (0..1 over 1800 m), slope = rise / run.
        sand = 1f - Mathf.InverseLerp(0.006f, 0.020f, hn);          // coastal strip
        float rockSlope = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.55f, 1.25f, slope));
        float rockAlt = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.72f, 0.93f, hn));
        rock = Mathf.Max(rockSlope, rockAlt) * (1f - sand);

        float forestBand = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.025f, 0.14f, hn))
                         * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.52f, 0.78f, hn)));
        forest = forestBand * (1f - rock) * (1f - sand);

        float scrubBand = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.015f, 0.09f, hn));
        scrub = scrubBand * (1f - forest) * (1f - rock) * (1f - sand) * 0.85f;

        grass = Mathf.Max(0.001f, 1f - sand - rock - forest - scrub);

        float sum = grass + scrub + forest + rock + sand;
        grass /= sum; scrub /= sum; forest /= sum; rock /= sum; sand /= sum;
    }

    // ------------------------------------------------------------------
    //  Ocean
    // ------------------------------------------------------------------
    static void BuildOcean()
    {
        // A very large sea plane so the map edge reads as open water/haze.
        var plane = GameObject.CreatePrimitive(PrimitiveType.Plane);
        plane.name = "Ocean";
        var col = plane.GetComponent<Collider>();
        if (col != null) Object.DestroyImmediate(col);

        const float extent = 160000f;   // 160 km x 160 km
        plane.transform.position = new Vector3(SIZE_X * 0.5f, 0.8f, SIZE_Z * 0.5f);
        plane.transform.localScale = new Vector3(extent / 10f, 1f, extent / 10f);
        plane.GetComponent<MeshRenderer>().sharedMaterial = CreateWaterMaterial();
    }

    static Material CreateWaterMaterial()
    {
        string path = TERRAIN_DIR + "/Water.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            var sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            m = new Material(sh) { name = "Water" };
            AssetDatabase.CreateAsset(m, path);
        }

        m.color = new Color(0.08f, 0.33f, 0.52f, 1f);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", m.color);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.92f);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.15f);
        if (m.HasProperty("_Surface"))
        {
            m.SetFloat("_Surface", 0f);   // opaque: a transparent 160 km plane sorts badly
            m.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetFloat("_SrcBlend", (float)BlendMode.One);
            m.SetFloat("_DstBlend", (float)BlendMode.Zero);
            m.SetFloat("_ZWrite", 1f);
            m.renderQueue = -1;
            m.SetShaderPassEnabled("ShadowCaster", true);
        }
        EditorUtility.SetDirty(m);
        return m;
    }

    // ------------------------------------------------------------------
    //  Roads
    // ------------------------------------------------------------------
    class Route
    {
        public string id;
        public RoadPath.RoadClass cls;
        public float width;
        public Color color;
        public bool loop;
        public Vector2[] pts;
        public float meshSampleStep = 2f;
    }

    static void BuildRoads(Terrain terrain)
    {
        var root = new GameObject("Roads_V3");

        var routes = new List<Route>();

        Vector2 Srengat = Place("Srengat");
        Vector2 Kalipucung = Place("Kalipucung");
        Vector2 Blitar = Place("Blitar City");
        Vector2 Nglegok = Place("Nglegok");
        Vector2 Gandusari = Place("Gandusari");
        Vector2 Ngebra = Place("Ngebra");
        Vector2 Talun = Place("Talun");
        Vector2 Wlingi = Place("Wlingi");
        Vector2 Kesamben = Place("Kesamben");
        Vector2 Kanigoro = Place("Kanigoro");
        Vector2 Garum = Place("Garum");
        Vector2 Lodoyo = Place("Lodoyo");
        Vector2 Binangun = Place("Binangun");
        Vector2 Bakung = Place("Bakung");
        Vector2 Tambakrejo = Place("Tambakrejo");
        Vector2 TambakrejoBeach = Place("Tambakrejo Beach");
        Vector2 Serang = Place("Serang");
        Vector2 SerangBeach = Place("Serang Beach");
        Vector2 Rejotangan = Place("Rejotangan");

        // ---- primary (orange) ----
        routes.Add(SmoothPrimary("P1_West_Trunk",
            Srengat, Kalipucung, Bend(Kalipucung, Blitar, 0.55f, 320f), Blitar));
        routes.Add(Primary("P2_Rejotangan",
            Rejotangan, Bend(Rejotangan, Blitar, 0.33f, 260f),
            Bend(Rejotangan, Blitar, 0.70f, -220f), Blitar));
        routes.Add(SmoothPrimary("P3_Main_East",
            Blitar, Bend(Blitar, Ngebra, 0.5f, 300f), Ngebra,
            Bend(Ngebra, Talun, 0.5f, -260f), Talun,
            Bend(Talun, Wlingi, 0.5f, 180f), Wlingi));
        routes.Add(SmoothPrimary("P4_East_Corridor",
            Wlingi, Bend(Wlingi, Kesamben, 0.5f, 240f), Kesamben,
            Bend(Kesamben, Binangun, 0.5f, -240f), Binangun));
        // P5_South_Coast now lives in the coastal/scenic section below.

        // ---- regional (yellow) ----
        routes.Add(Regional("R1_Blitar_Nglegok",
            Blitar, Bend(Blitar, Nglegok, 0.5f, 240f), Nglegok));
        routes.Add(Regional("R2_Ngebra_Kanigoro",
            Ngebra, Bend(Ngebra, Kanigoro, 0.5f, 180f), Kanigoro));
        routes.Add(Regional("R3_Gandusari_Talun",
            Gandusari, Bend(Gandusari, Talun, 0.5f, -190f), Talun));
        routes.Add(Regional("R4_Kanigoro_Lodoyo",
            Kanigoro, Bend(Kanigoro, Lodoyo, 0.5f, 180f), Lodoyo));
        routes.Add(Regional("R5_Kanigoro_Kesamben",
            Kanigoro, Bend(Kanigoro, Kesamben, 0.5f, -280f), Kesamben));
        routes.Add(Regional("R6_Lodoyo_Binangun",
            Lodoyo, Bend(Lodoyo, Binangun, 0.5f, 240f), Binangun));
        routes.Add(Regional("R7_Serang_Binangun",
            Serang, Bend(Serang, Binangun, 0.5f, -220f), Binangun));
        routes.Add(Regional("R8_Lodoyo_Tambakrejo",
            Lodoyo, Bend(Lodoyo, Tambakrejo, 0.35f, -280f),
            Bend(Lodoyo, Tambakrejo, 0.7f, -160f), Tambakrejo));

        // ---- village (white) ----
        routes.Add(Village("V1_Nglegok_Gandusari",
            Nglegok, Bend(Nglegok, Gandusari, 0.5f, 180f), Gandusari));
        routes.Add(Village("V2_Bakung_Coast",
            Bakung, Bend(Bakung, PlaceLonLat(112.120f, -8.325f), 0.5f, 140f),
            PlaceLonLat(112.120f, -8.325f)));
        routes.Add(Village("V3_Tambakrejo_Beach",
            Tambakrejo, Bend(Tambakrejo, TambakrejoBeach, 0.5f, -120f), TambakrejoBeach));
        routes.Add(Village("V4_Srengat_Rejotangan",
            Srengat, Bend(Srengat, Rejotangan, 0.5f, 150f), Rejotangan));
        routes.Add(Village("V5_Garum_Gandusari",
            Garum, Bend(Garum, Gandusari, 0.5f, 130f), Gandusari));

        // ---- coastal / scenic (green on the classification map) ----
        // P5 keeps its id but wears the scenic green and meanders along the
        // shoreline from the west edge to the southeast corner.
        var p5 = Primary("P5_South_Coast",
            PlaceLonLat(112.062f, -8.330f),
            PlaceLonLat(112.092f, -8.312f),
            Bend(PlaceLonLat(112.092f, -8.312f), TambakrejoBeach, 0.5f, 260f),
            PlaceLonLat(112.152f, -8.334f),
            TambakrejoBeach,
            Bend(TambakrejoBeach, SerangBeach, 0.55f, 180f),
            SerangBeach,
            PlaceLonLat(112.318f, -8.301f));
        p5.color = PScenic;
        routes.Add(p5);

        routes.Add(Scenic("S1_Serang_Coast_Spur",
            Serang, PlaceLonLat(112.268f, -8.325f), PlaceLonLat(112.296f, -8.334f), SerangBeach));
        routes.Add(Scenic("S2_Southeast_Coast",
            PlaceLonLat(112.332f, -8.290f), PlaceLonLat(112.348f, -8.308f), PlaceLonLat(112.362f, -8.322f)));

        // ---- Kelud touge (red on the classification map) ----
        Vector2 KeludRim = Place("Kelud Rim");
        routes.Add(Touge("P6_Kelud_Switchbacks", Gandusari, KeludRim, 8, 650f, 9f, PTouge));
        routes.Add(Touge("T2_Kelud_NE_Switchbacks", PlaceLonLat(112.352f, -8.112f),
            PlaceLonLat(112.317f, -7.960f), 7, 640f, 8f, PTouge));
        routes.Add(Touge("T3_Kelud_East_Hairpins", PlaceLonLat(112.353f, -8.048f),
            PlaceLonLat(112.366f, -8.118f), 5, 320f, 8f, PTouge));
        routes.Add(Touge("T5_Kelud_NW_Climb", PlaceLonLat(112.245f, -7.998f),
            PlaceLonLat(112.296f, -7.942f), 5, 380f, 8f, PTouge));
        routes.Add(RimLoop());

        foreach (var r in routes) SpawnRoad(root.transform, terrain, r);

        // The road deck (RoadPath.SampleDeck: grade-limited, clamped to the
        // road's max grade) is authoritative: stamp the ground to it so cuts
        // and embankments follow the meshes exactly. Bridge/Tunnel roads are
        // skipped by the carver.
        RoadTerrainCarver.ConformTerrain(terrain, root.GetComponentsInChildren<RoadPath>());

        Undo.RegisterCreatedObjectUndo(root, "Build Blitar Raya roads");
    }

    static Route Primary(string id, params Vector2[] pts) =>
        new Route { id = id, cls = RoadPath.RoadClass.A_Primary, width = 14f, color = PPrimary, pts = pts };
    // EasyRoads3D Free v3.2.5f2 is present in this project. Keep the current
    // Roads_V3 route authoring/terrain-carving workflow, but use dense spline
    // sampling on the three requested corridors for a smooth drivable mesh.
    static Route SmoothPrimary(string id, params Vector2[] pts) =>
        new Route { id = id, cls = RoadPath.RoadClass.A_Primary, width = 14f,
            color = PPrimary, pts = pts, meshSampleStep = 0.65f };
    static Route Regional(string id, params Vector2[] pts) =>
        new Route { id = id, cls = RoadPath.RoadClass.B_Regional, width = 9f, color = PRegional, pts = pts };
    static Route Village(string id, params Vector2[] pts) =>
        new Route { id = id, cls = RoadPath.RoadClass.C_Village, width = 6f, color = PVillage, pts = pts };
    static Route Scenic(string id, params Vector2[] pts) =>
        new Route { id = id, cls = RoadPath.RoadClass.B_Regional, width = 8f, color = PScenic, pts = pts };

    static Route Touge(string id, Vector2 start, Vector2 end, int halfCycles, float swing,
                       float width, Color color, bool loop = false)
    {
        // Sine-shaped mountain road: halfCycles switchback legs between start and
        // end, with a sin(t*pi) envelope so the ends stay pinned on the junctions.
        int steps = Mathf.Max(3, halfCycles * 2 + 1);
        var pts = new Vector2[steps];
        Vector2 d = end - start;
        Vector2 n = new Vector2(-d.y, d.x).normalized;
        for (int i = 0; i < steps; i++)
        {
            float t = i / (float)(steps - 1);
            float envelope = Mathf.Sin(t * Mathf.PI);
            pts[i] = Vector2.Lerp(start, end, t) + n * (Mathf.Sin(t * Mathf.PI * halfCycles) * swing * envelope);
        }
        pts[0] = start;
        pts[steps - 1] = end;

        return new Route
        {
            id = id,
            cls = RoadPath.RoadClass.B_Regional,
            width = width,
            color = color,
            loop = loop,
            pts = pts,
        };
    }

    static Route RimLoop()
    {
        // Crater-rim touge loop tying the Kelud climbs together.
        var pts = new[]
        {
            PlaceLonLat(112.308f, -7.938f),
            PlaceLonLat(112.316f, -7.944f),
            PlaceLonLat(112.318f, -7.953f),
            PlaceLonLat(112.311f, -7.959f),
            PlaceLonLat(112.302f, -7.957f),
            PlaceLonLat(112.299f, -7.948f),
        };
        return new Route
        {
            id = "T4_Kelud_Rim_Loop",
            cls = RoadPath.RoadClass.B_Regional,
            width = 8f,
            color = PTouge,
            loop = true,
            pts = pts,
        };
    }

    static void SpawnRoad(Transform root, Terrain terrain, Route r)
    {
        var road = new GameObject(r.id);
        road.transform.SetParent(root, false);

        var rp = road.AddComponent<RoadPath>();
        rp.roadId = r.id;
        rp.roadClass = r.cls;
        rp.width = r.width;
        rp.loop = r.loop;
        rp.gizmoColor = r.color;

        for (int i = 0; i < r.pts.Length; i++)
        {
            var wp = new GameObject("WP" + i.ToString("00"));
            wp.transform.SetParent(road.transform, false);
            wp.transform.position = WorldOnTerrain(terrain, r.pts[i]);
        }

        var meshGO = new GameObject(r.id + "_Mesh");
        meshGO.transform.SetParent(root, false);
        meshGO.transform.position = Vector3.zero;
        var rb = meshGO.AddComponent<RoadBuilder>();
        rb.path = rp;
        rb.roadWidth = r.width;
        rb.surfaceColor = r.color;
        rb.sampleStep = r.meshSampleStep;
        if (r.id == "P1_West_Trunk" || r.id == "P3_Main_East" || r.id == "P4_East_Corridor")
        {
            rb.roadMaterial = CreatePrimaryRoadMaterial();
            rb.generateRoadLines = false;
        }
    }

    static Material CreatePrimaryRoadMaterial()
    {
        const string path = "Assets/Materials/PrimaryRoad_Asphalt.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            Directory.CreateDirectory("Assets/Materials");
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            material = new Material(shader) { name = "PrimaryRoad_Asphalt" };
            AssetDatabase.CreateAsset(material, path);
        }

        var asphalt = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/EasyRoads3D/textures/roads/road2Lane_A.tga");
        var normal = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/EasyRoads3D/textures/roads/road_N.png");
        if (asphalt != null)
        {
            if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", asphalt);
            if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", asphalt);
        }
        if (normal != null)
        {
            if (material.HasProperty("_BumpMap")) material.SetTexture("_BumpMap", normal);
            if (material.HasProperty("_BumpScale")) material.SetFloat("_BumpScale", 0.35f);
            material.EnableKeyword("_NORMALMAP");
        }
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
        if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
        if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.18f);
        EditorUtility.SetDirty(material);
        return material;
    }

    static Vector2 Bend(Vector2 a, Vector2 b, float t, float offset)
    {
        Vector2 d = b - a;
        Vector2 p = Vector2.Lerp(a, b, t);
        if (d.sqrMagnitude < 0.001f) return p;
        Vector2 n = new Vector2(-d.y, d.x).normalized;
        return p + n * offset;
    }

    // ------------------------------------------------------------------
    //  Rivers
    // ------------------------------------------------------------------
    [System.Serializable] class RiverData { public RiverSegment[] segments; }
    [System.Serializable] class RiverSegment { public float x1, z1, x2, z2, w; }

    static void BuildRivers(Terrain terrain)
    {
        string path = "Assets/Resources/rivers.json";
        if (!File.Exists(path))
        {
            Debug.LogWarning("rivers.json missing; skipping rivers.");
            return;
        }

        var data = JsonUtility.FromJson<RiverData>(File.ReadAllText(path));
        if (data == null || data.segments == null || data.segments.Length == 0)
        {
            Debug.LogWarning("rivers.json empty; skipping rivers.");
            return;
        }

        var segs = data.segments;
        var verts = new Vector3[segs.Length * 4];
        var uvs = new Vector2[segs.Length * 4];
        var tris = new int[segs.Length * 6];

        for (int i = 0; i < segs.Length; i++)
        {
            var s = segs[i];
            Vector2 a = new Vector2(s.x1, s.z1);
            Vector2 b = new Vector2(s.x2, s.z2);
            Vector2 d = b - a;
            if (d.sqrMagnitude < 0.0001f) d = Vector2.up;
            d.Normalize();
            Vector2 right = new Vector2(-d.y, d.x);
            float half = Mathf.Max(1.5f, s.w * 0.5f);

            // Extend each segment by half its width so adjacent cells join up.
            Vector2 a0 = a - d * half;
            Vector2 b0 = b + d * half;
            float ya = RiverY(terrain, a0);
            float yb = RiverY(terrain, b0);

            int v = i * 4;
            verts[v + 0] = new Vector3(a0.x - right.x * half, ya, a0.y - right.y * half);
            verts[v + 1] = new Vector3(a0.x + right.x * half, ya, a0.y + right.y * half);
            verts[v + 2] = new Vector3(b0.x + right.x * half, yb, b0.y + right.y * half);
            verts[v + 3] = new Vector3(b0.x - right.x * half, yb, b0.y - right.y * half);

            uvs[v + 0] = new Vector2(0f, 0f);
            uvs[v + 1] = new Vector2(1f, 0f);
            uvs[v + 2] = new Vector2(1f, 1f);
            uvs[v + 3] = new Vector2(0f, 1f);

            int t = i * 6;
            tris[t + 0] = v + 0; tris[t + 1] = v + 2; tris[t + 2] = v + 1;
            tris[t + 3] = v + 0; tris[t + 4] = v + 3; tris[t + 5] = v + 2;
        }

        var mesh = new Mesh { name = "DEMRivers", indexFormat = IndexFormat.UInt32 };
        mesh.vertices = verts;
        mesh.uv = uvs;
        mesh.triangles = tris;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        var go = new GameObject("Rivers_DEM");
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = CreateRiverMaterial();
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
    }

    static float RiverY(Terrain t, Vector2 p)
    {
        float y = t.SampleHeight(new Vector3(p.x, 0f, p.y)) + t.transform.position.y;
        return y + 0.6f;
    }

    static Material CreateRiverMaterial()
    {
        string path = TERRAIN_DIR + "/River.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            var sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            m = new Material(sh) { name = "River" };
            AssetDatabase.CreateAsset(m, path);
        }
        m.color = new Color(0.08f, 0.42f, 0.85f, 1f);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", m.color);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.35f);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.0f);
        if (m.HasProperty("_EmissionColor"))
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", new Color(0.02f, 0.10f, 0.22f));
        }
        EditorUtility.SetDirty(m);
        return m;
    }

    // ------------------------------------------------------------------
    //  Places
    // ------------------------------------------------------------------
    // Real WGS84 coordinates. World X/Z are computed from the DEM bbox.
    static readonly (string name, float lon, float lat)[] PlaceData =
    {
        ("Srengat", 112.058f, -8.073f),
        ("Kalipucung", 112.100f, -8.090f),
        ("Blitar City", 112.1615f, -8.0955f),
        ("Nglegok", 112.219f, -8.030f),
        ("Gandusari", 112.285f, -8.050f),
        ("Ngebra", 112.230f, -8.055f),
        ("Talun", 112.298f, -8.080f),
        ("Garum", 112.275f, -8.072f),
        ("Wlingi", 112.333f, -8.083f),
        ("Kesamben", 112.365f, -8.146f),
        ("Kanigoro", 112.219f, -8.130f),
        ("Lodoyo", 112.250f, -8.170f),
        ("Binangun", 112.330f, -8.190f),
        ("Bakung", 112.100f, -8.250f),
        ("Tambakrejo", 112.200f, -8.280f),
        ("Tambakrejo Beach", 112.205f, -8.305f),
        ("Serang", 112.280f, -8.300f),
        ("Serang Beach", 112.285f, -8.315f),
        ("Rejotangan", 112.040f, -8.135f),
        ("Kelud Rim", 112.3077f, -7.948f),
        ("Kelud Summit", 112.3077f, -7.9346f),
    };

    static readonly Dictionary<string, Vector2> PlaceCache = new Dictionary<string, Vector2>();

    static Vector2 Place(string name)
    {
        if (PlaceCache.TryGetValue(name, out var cached)) return cached;
        foreach (var p in PlaceData)
            if (p.name == name)
            {
                var v = PlaceLonLat(p.lon, p.lat);
                PlaceCache[name] = v;
                return v;
            }
        Debug.LogWarning("Unknown place: " + name);
        return new Vector2(SIZE_X * 0.5f, SIZE_Z * 0.5f);
    }

    static Vector2 PlaceLonLat(float lon, float lat)
    {
        float x = (lon - WEST) / (EAST - WEST) * SIZE_X;
        float z = (lat - SOUTH) / (NORTH - SOUTH) * SIZE_Z;
        return new Vector2(x, z);
    }

    static void BuildPlaces(Terrain terrain)
    {
        var root = new GameObject("Places");
        foreach (var p in PlaceData)
        {
            var go = new GameObject(p.name);
            go.transform.SetParent(root.transform, false);
            go.transform.position = WorldOnTerrain(terrain, PlaceLonLat(p.lon, p.lat));

            // Small flat disc so labels have a visible anchor on the map.
            var marker = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            marker.name = "Marker";
            Object.DestroyImmediate(marker.GetComponent<Collider>());
            marker.transform.SetParent(go.transform, false);
            marker.transform.localPosition = Vector3.up * 2f;
            marker.transform.localScale = new Vector3(45f, 1.5f, 45f);
            var mr = marker.GetComponent<MeshRenderer>();
            var mat = new Material(mr.sharedMaterial);
            mat.color = new Color(1f, 0.86f, 0.25f);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", mat.color);
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }
        Undo.RegisterCreatedObjectUndo(root, "Build Blitar Raya places");
    }

    // ------------------------------------------------------------------
    //  Car / camera
    // ------------------------------------------------------------------
    static void SetupCarAndCamera(Terrain terrain)
    {
        Vector2 blitar = Place("Blitar City");
        Vector2 ngebra = Place("Ngebra");
        Vector2 firstBend = Bend(blitar, ngebra, 0.5f, 300f);
        Vector2 dir = (ngebra - firstBend).normalized;
        Vector2 carXZ = firstBend;

        Vector3 spawn = WorldOnTerrain(terrain, carXZ) + Vector3.up * 1.8f;
        Quaternion facing = Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.y), Vector3.up);

        var car = GameObject.Find("Car");
        if (car != null)
        {
            var rb = car.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.position = spawn;
                rb.rotation = facing;
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            car.transform.SetPositionAndRotation(spawn, facing);
        }

        var oldSpawn = GameObject.Find("PlayerSpawn");
        if (oldSpawn != null) Object.DestroyImmediate(oldSpawn);
        var ps = new GameObject("PlayerSpawn");
        ps.transform.SetPositionAndRotation(spawn, facing);

        var cam = Camera.main;
        if (cam != null)
        {
            cam.farClipPlane = 60000f;
            cam.nearClipPlane = 0.3f;
            cam.transform.position = spawn + new Vector3(0f, 40f, -90f);
            cam.transform.rotation = Quaternion.Euler(12f, 0f, 0f);
            if (cam.GetComponent<Minimap>() == null) cam.gameObject.AddComponent<Minimap>();
        }

        var labels = GameObject.Find("PlaceLabels");
        if (labels != null)
        {
            var pl = labels.GetComponent<PlaceLabels>();
            if (pl != null)
            {
                pl.maxDistance = 9000f;
                pl.heightAbove = 45f;
                pl.fontSize = 30;
            }
        }
    }

    static void SetupLighting()
    {
        var lightGO = GameObject.Find("Directional Light");
        if (lightGO == null) return;
        var light = lightGO.GetComponent<Light>();
        if (light == null) return;
        light.type = LightType.Directional;
        light.color = new Color(1f, 0.96f, 0.88f);
        light.intensity = 1.15f;
        light.shadows = LightShadows.Soft;
        light.shadowStrength = 0.75f;
        lightGO.transform.rotation = Quaternion.Euler(48f, -35f, 0f);
        RenderSettings.sun = light;

        // Flat ambient lifts the shadowed north slopes so they read as terrain, not water.
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.46f, 0.50f, 0.54f);
        RenderSettings.ambientIntensity = 1f;

        var sky = CreateSkyMaterial();
        if (sky != null)
        {
            RenderSettings.skybox = sky;
            DynamicGI.UpdateEnvironment();
        }

        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.ExponentialSquared;
        RenderSettings.fogDensity = 0.000055f;
        RenderSettings.fogColor = new Color(0.62f, 0.72f, 0.82f);
    }

    static Material CreateSkyMaterial()
    {
        string path = TERRAIN_DIR + "/Sky.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            var sh = Shader.Find("Skybox/Procedural");
            if (sh == null) return null;
            m = new Material(sh) { name = "BlitarSky" };
            AssetDatabase.CreateAsset(m, path);
        }
        if (m.HasProperty("_SkyTint")) m.SetColor("_SkyTint", new Color(0.45f, 0.58f, 0.78f));
        if (m.HasProperty("_GroundColor")) m.SetColor("_GroundColor", new Color(0.60f, 0.70f, 0.80f));
        if (m.HasProperty("_AtmosphereThickness")) m.SetFloat("_AtmosphereThickness", 1.05f);
        if (m.HasProperty("_Exposure")) m.SetFloat("_Exposure", 1.0f);
        EditorUtility.SetDirty(m);
        return m;
    }

    // ------------------------------------------------------------------
    //  Minimap / build settings
    // ------------------------------------------------------------------
    static void CopyMinimap()
    {
        if (!File.Exists(MINIMAP_SRC)) return;
        Directory.CreateDirectory("Assets/Resources");
        File.Copy(MINIMAP_SRC, MINIMAP_DST, true);
        AssetDatabase.ImportAsset(MINIMAP_DST, ImportAssetOptions.ForceUpdate);

        var importer = AssetImporter.GetAtPath(MINIMAP_DST) as TextureImporter;
        if (importer != null)
        {
            importer.textureType = TextureImporterType.Default;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.mipmapEnabled = false;
            importer.maxTextureSize = 1024;
            importer.SaveAndReimport();
        }
    }

    static void AddToBuildSettings()
    {
        var scenes = EditorBuildSettings.scenes.ToList();
        scenes.RemoveAll(s => s.path == DST_SCENE);
        for (int i = 0; i < scenes.Count; i++)
            if (scenes[i].path == SRC_SCENE)
                scenes[i] = new EditorBuildSettingsScene(SRC_SCENE, false);
        scenes.Insert(0, new EditorBuildSettingsScene(DST_SCENE, true));
        EditorBuildSettings.scenes = scenes.ToArray();
    }

    // ------------------------------------------------------------------
    //  Helpers
    // ------------------------------------------------------------------
    static Vector3 WorldOnTerrain(Terrain t, Vector2 xz)
    {
        float y = t.SampleHeight(new Vector3(xz.x, 0f, xz.y)) + t.transform.position.y;
        return new Vector3(xz.x, y + 0.25f, xz.y);
    }
}
