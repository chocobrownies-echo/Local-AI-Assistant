using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using static RoadPath;

public static class RoadNetworkImporter
{
    // u: 0 = west edge, 1 = east edge | v: 0 = north edge, 1 = south edge
    class P { public string name; public float u, v; }
    static P N(string name, float u, float v) => new P { name = name, u = u, v = v };
    static P B(float u, float v) => N("Bend", u, v);

    // Labeled places
    static readonly P Gandusari = N("Gandusari", 0.82f, 0.27f);
    static readonly P Nglegok = N("Nglegok", 0.55f, 0.24f);
    static readonly P Wlingi = N("Wlingi", 0.95f, 0.34f);
    static readonly P Talun = N("Talun", 0.78f, 0.37f);
    static readonly P Ngebra = N("Ngebra", 0.55f, 0.33f);
    static readonly P Srengat = N("Srengat", 0.05f, 0.31f);
    static readonly P Kalipucung = N("Kalipucung", 0.22f, 0.36f);
    static readonly P Blitar = N("Blitar City", 0.37f, 0.39f);
    static readonly P Rejotangan = N("Rejotangan", 0.09f, 0.44f);
    static readonly P Kanigoro = N("Kanigoro", 0.56f, 0.46f);
    static readonly P Lodoyo = N("Lodoyo", 0.55f, 0.55f);
    static readonly P Binangun = N("Binangun", 0.96f, 0.70f);
    static readonly P Bakung = N("Bakung", 0.04f, 0.76f);
    static readonly P Tambakrejo = N("Tambakrejo", 0.31f, 0.88f);
    static readonly P Beach = N("Tambakrejo Beach", 0.30f, 0.93f);
    static readonly P Serang = N("Serang", 0.635f, 0.86f);

    // Unlabeled junctions
    static readonly P Gate = N("Bend", 0.985f, 0.50f);   // Kesamben side
    static readonly P Wunguk = N("Bend", 0.31f, 0.67f);

    static P[] Labeled => new[] { Gandusari, Nglegok, Wlingi, Talun, Ngebra, Srengat, Kalipucung,
        Blitar, Rejotangan, Kanigoro, Lodoyo, Binangun, Bakung, Tambakrejo, Beach, Serang };

    static List<(string id, RoadClass cls, P[] pts)> Routes() => new()
    {
        // PRIMARY (orange)
        ("P1_West_Trunk",   RoadClass.Primary,  new[]{ Srengat, Kalipucung, B(.30f,.38f), Blitar }),
        ("P2_Rejotangan",   RoadClass.Primary,  new[]{ Rejotangan, B(.23f,.47f), B(.32f,.48f), B(.35f,.42f), Blitar }),
        ("P3_Main_East",    RoadClass.Primary,  new[]{ Blitar, B(.47f,.34f), Ngebra, B(.67f,.335f), Talun, B(.88f,.355f), Wlingi }),
        ("P4_East_Corridor",RoadClass.Primary,  new[]{ Wlingi, B(.98f,.42f), Gate, B(.98f,.60f), Binangun }),
        ("P5_South_Coast",  RoadClass.Primary,  new[]{ B(.02f,.85f), B(.15f,.87f), Tambakrejo, B(.47f,.875f), Serang }),
        // REGIONAL (yellow)
        ("R1_Blitar_Nglegok",     RoadClass.Regional, new[]{ Blitar, B(.41f,.31f), Nglegok }),
        ("R2_Ngebra_Kanigoro",    RoadClass.Regional, new[]{ Ngebra, B(.56f,.40f), Kanigoro }),
        ("R3_Gandusari_Talun",    RoadClass.Regional, new[]{ Gandusari, B(.80f,.33f), Talun }),
        ("R4_Kanigoro_Lodoyo",    RoadClass.Regional, new[]{ Kanigoro, B(.55f,.50f), Lodoyo }),
        ("R5_Kanigoro_EastGate",  RoadClass.Regional, new[]{ Kanigoro, B(.70f,.47f), B(.88f,.48f), Gate }),
        ("R6_Lodoyo_Binangun",    RoadClass.Regional, new[]{ Lodoyo, B(.68f,.58f), B(.80f,.63f), Binangun }),
        ("R7_Serang_Binangun",    RoadClass.Regional, new[]{ Serang, B(.69f,.77f), B(.77f,.71f), Binangun }),
        ("R8_Lodoyo_Tambakrejo",  RoadClass.Regional, new[]{ Lodoyo, B(.41f,.56f), B(.33f,.60f), Wunguk, B(.25f,.73f), B(.26f,.80f), Tambakrejo }),
        // VILLAGE (white)
        ("V1_Nglegok_Gandusari",  RoadClass.Village,  new[]{ Nglegok, B(.68f,.26f), Gandusari }),
        ("V2_Bakung_Inland",      RoadClass.Village,  new[]{ Bakung, B(.15f,.72f), B(.25f,.73f) }),
        ("V3_Bakung_Coast",       RoadClass.Village,  new[]{ Bakung, B(.06f,.82f), B(.15f,.87f) }),
        ("V4_Tambakrejo_Beach",   RoadClass.Village,  new[]{ Tambakrejo, B(.30f,.90f), Beach }),
        ("V5_Srengat_Rejotangan", RoadClass.Village,  new[]{ Srengat, B(.06f,.38f), Rejotangan }),
    };

    [MenuItem("EastJavaRacing/Build Road Network V2")]
    static void Build()
    {
        var tGO = GameObject.Find("BlitarTerrain");
        if (!tGO) { Debug.LogError("BlitarTerrain not found"); return; }

        var terrain = tGO.GetComponent<Terrain>();
        Bounds b = terrain
            ? new Bounds(terrain.transform.position + terrain.terrainData.size / 2f, terrain.terrainData.size)
            : tGO.GetComponent<Renderer>().bounds;

        var old = GameObject.Find("Roads_V2");
        if (old) Undo.DestroyObjectImmediate(old);
        var oldPlaces = GameObject.Find("Places");
        if (oldPlaces) Undo.DestroyObjectImmediate(oldPlaces);

        var root = new GameObject("Roads_V2");
        foreach (var r in Routes())
        {
            var road = new GameObject(r.id);
            road.transform.SetParent(root.transform, false);

            var rp = road.AddComponent<RoadPath>();
            rp.roadId = r.id.Split('_')[0];            // "P1", "R3", "V2"...
            switch (r.cls)
            {
                case RoadClass.Primary:
                    rp.roadClass = RoadPath.RoadClass.A_Primary;
                    rp.width = 11f; rp.gizmoColor = new Color(1f, 0.3f, 0f); break;
                case RoadClass.Regional:
                    rp.roadClass = RoadPath.RoadClass.B_Regional;
                    rp.width = 8f; rp.gizmoColor = Color.yellow; break;
                default:
                    rp.roadClass = RoadPath.RoadClass.C_Village;
                    rp.width = 5f; rp.gizmoColor = Color.white; break;
            }
            foreach (var p in r.pts) Spawn(road.transform, p, b, terrain);

            // Mesh object, same pattern as your generator: must sit at (0,0,0)
            var meshGO = new GameObject(r.id + "_Mesh");
            meshGO.transform.SetParent(root.transform, false);
            meshGO.transform.position = Vector3.zero;
            var rb = meshGO.AddComponent<RoadBuilder>();
            rb.path = rp;
            rb.roadWidth = rp.width;
        }

        var places = new GameObject("Places");
        foreach (var p in Labeled) Spawn(places.transform, p, b, terrain);

        Undo.RegisterCreatedObjectUndo(root, "Build Road Network V2");
        Undo.RegisterCreatedObjectUndo(places, "Build Road Network V2");
        Selection.activeGameObject = root;
    }

    static void Spawn(Transform parent, P p, Bounds b, Terrain t)
    {
        float x = b.min.x + p.u * b.size.x;
        float z = b.max.z - p.v * b.size.z;          // +Z = north
        float y = t ? t.SampleHeight(new Vector3(x, 0, z)) + t.transform.position.y : b.max.y;
        var go = new GameObject(p.name);
        go.transform.SetParent(parent, false);
        go.transform.position = new Vector3(x, y, z);
    }
}