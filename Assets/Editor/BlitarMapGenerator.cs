// Put this in Assets/Editor/BlitarMapGenerator.cs  (the folder MUST be named "Editor")
// Needs RoadPath.cs in Assets/Scripts/
// Menu: EastJavaRacing > Generate Blitar Map V0.1

using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BlitarMapGenerator
{
    const float TerrainSize = 6000f;
    const float TerrainHeight = 1000f;

    struct WP
    {
        public string name; public float x, z;
        public WP(string n, float x, float z) { name = n; this.x = x; this.z = z; }
    }

    struct RoadDef
    {
        public string id, label;
        public RoadPath.RoadClass cls;
        public float width;
        public bool loop;
        public Color color;
        public WP[] points;
    }

    [MenuItem("EastJavaRacing/Generate Blitar Map V0.1")]
    public static void Generate()
    {
        Directory.CreateDirectory("Assets/Scenes");
        Directory.CreateDirectory("Assets/Terrain");
        AssetDatabase.Refresh();

        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

        // ---------- Terrain (6 km x 6 km, 1000 m height range) ----------
        var td = new TerrainData();
        td.heightmapResolution = 1025;
        td.size = new Vector3(TerrainSize, TerrainHeight, TerrainSize);
        AssetDatabase.CreateAsset(td, "Assets/Terrain/BlitarTerrain.asset");

        GameObject terrainGO = Terrain.CreateTerrainGameObject(td);
        terrainGO.name = "BlitarTerrain";
        terrainGO.transform.position = Vector3.zero; // world X/Z = 0..6000
        Terrain terrain = terrainGO.GetComponent<Terrain>();

        // ---------- Roads ----------
        var roads = new RoadDef[]
        {
            new RoadDef {
                id = "R1", label = "R1_NorthSouthSpine", cls = RoadPath.RoadClass.A_Primary, width = 11f,
                color = Color.red,
                points = new[] {
                    new WP("Kelud Pass", 3000, 5600), new WP("Bend N1", 2850, 5150),
                    new WP("Wlingi", 2900, 4700), new WP("Bend N2", 3100, 4000),
                    new WP("Blitar City", 3000, 3300), new WP("Kanigoro", 3100, 2300),
                    new WP("Coastal Junction", 3000, 1500) } },

            new RoadDef {
                id = "R2", label = "R2_JLS_Raya_Coastal", cls = RoadPath.RoadClass.A_Primary, width = 11f,
                color = Color.cyan,
                points = new[] {
                    new WP("Tambak Port", 600, 1200), new WP("JLS Bend 1", 1500, 1000),
                    new WP("JLS Bend 2", 2300, 1300), new WP("Coastal Junction", 3000, 1500),
                    new WP("JLS Bend 3", 3700, 1250), new WP("Cliff Coast", 4300, 900),
                    new WP("JLS Bend 4", 4800, 1200), new WP("Serang Bay", 5400, 800) } },

            new RoadDef {
                id = "R3", label = "R3_Kelud_Ring", cls = RoadPath.RoadClass.B_Regional, width = 8f,
                loop = true, color = new Color(1f, 0.5f, 0f),
                points = new[] {
                    new WP("Forest", 2400, 5100), new WP("Kelud Loop N", 3000, 5450),
                    new WP("Scenic Point", 3650, 5200), new WP("Kelud Loop S", 3300, 4850),
                    new WP("Loop SW", 2700, 4850) } },

            new RoadDef {
                id = "R4", label = "R4_Sugarcane_Circuit", cls = RoadPath.RoadClass.B_Regional, width = 8f,
                color = Color.green,
                points = new[] {
                    new WP("Garum", 4400, 3900), new WP("Sugarcane District", 4500, 3200),
                    new WP("Talun", 4300, 2700), new WP("Kanigoro", 3100, 2300) } },

            new RoadDef {
                id = "R5", label = "R5_West_Forest_Route", cls = RoadPath.RoadClass.B_Regional, width = 8f,
                color = Color.magenta,
                points = new[] {
                    new WP("Forest Hills", 1200, 4800), new WP("Hidden Lake", 1500, 3900),
                    new WP("Wlingi", 2900, 4700) } },
        };

        var roadsRoot = new GameObject("Roads");
        foreach (var r in roads)
        {
            var go = new GameObject(r.label);
            go.transform.SetParent(roadsRoot.transform);
            var rp = go.AddComponent<RoadPath>();
            rp.roadId = r.id; rp.roadClass = r.cls; rp.width = r.width;
            rp.loop = r.loop; rp.gizmoColor = r.color;

            foreach (var p in r.points)
            {
                var wp = new GameObject(p.name);
                wp.transform.SetParent(go.transform);
                wp.transform.position = new Vector3(p.x, GroundY(terrain, p.x, p.z), p.z);
            }

            // Drivable road: RoadBuilder reads the waypoints and builds mesh + collider + lines on Play.
            // Must stay at position (0,0,0) because the mesh is built in world-aligned coordinates.
            var meshGO = new GameObject(r.label + "_Mesh");
            meshGO.transform.SetParent(roadsRoot.transform);
            meshGO.transform.position = Vector3.zero;
            var rb = meshGO.AddComponent<RoadBuilder>();   // also adds MeshFilter/Renderer/Collider
            rb.path = rp;
            rb.roadWidth = r.width;
        }

        // ---------- Landmark blockouts (gray cubes) ----------
        var lmRoot = new GameObject("Landmarks");
        Landmark(lmRoot, terrain, "Station",   3050, 3350, new Vector3(60, 25, 30));
        Landmark(lmRoot, terrain, "Mall",      3200, 3250, new Vector3(80, 30, 60));
        Landmark(lmRoot, terrain, "Harbor",     650, 1150, new Vector3(90, 15, 50));
        Landmark(lmRoot, terrain, "Temple",    3450, 3900, new Vector3(40, 35, 40));
        Landmark(lmRoot, terrain, "Viewpoint", 3700, 5200, new Vector3(25, 12, 25));

        // ---------- Player spawn at Blitar City ----------
        var spawn = new GameObject("PlayerSpawn");
        spawn.transform.position = new Vector3(3020, GroundY(terrain, 3020, 3300) + 1.5f, 3300);
        spawn.transform.rotation = Quaternion.Euler(0, 0, 0); // facing north toward Kelud

        // ---------- Scene camera near spawn ----------
        var cam = Camera.main;
        if (cam != null)
        {
            cam.farClipPlane = 6000f;
            cam.transform.position = new Vector3(3020, 60, 3200);
            cam.transform.rotation = Quaternion.Euler(20, 0, 0);
        }

        EditorSceneManager.SaveScene(scene, "Assets/Scenes/BlitarRaya_V01.unity");
        AssetDatabase.SaveAssets();
        Debug.Log("BlitarRaya_V01 generated: 6x6 km terrain, 5 road paths, landmarks and spawn.");
    }

    // Use this on a scene that already exists (keeps your car, camera and UI).
    // Adds a RoadBuilder object for every RoadPath that doesn't have one yet.
    [MenuItem("EastJavaRacing/Add Road Meshes To Current Scene")]
    public static void AddRoadMeshes()
    {
        var paths = Object.FindObjectsByType<RoadPath>(FindObjectsSortMode.None);
        var builders = Object.FindObjectsByType<RoadBuilder>(FindObjectsSortMode.None);
        int added = 0;

        foreach (var rp in paths)
        {
            bool hasBuilder = false;
            foreach (var b in builders)
                if (b.path == rp) { hasBuilder = true; break; }
            if (hasBuilder) continue;

            var go = new GameObject(rp.name + "_Mesh");
            go.transform.SetParent(rp.transform.parent);
            go.transform.position = Vector3.zero;   // mesh is built in world coordinates
            var rb = go.AddComponent<RoadBuilder>();
            rb.path = rp;
            rb.roadWidth = rp.width;
            Undo.RegisterCreatedObjectUndo(go, "Add road mesh");
            added++;
        }

        EditorSceneManager.MarkAllScenesDirty();
        Debug.Log("Added " + added + " road mesh object(s). Press Play to build the roads.");
    }

    static float GroundY(Terrain t, float x, float z)
    {
        return t.SampleHeight(new Vector3(x, 0, z)) + t.transform.position.y + 0.2f;
    }

    static void Landmark(GameObject parent, Terrain t, string name, float x, float z, Vector3 size)
    {
        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.name = name;
        cube.transform.SetParent(parent.transform);
        cube.transform.localScale = size;
        cube.transform.position = new Vector3(x, GroundY(t, x, z) + size.y * 0.5f, z);
    }
}
