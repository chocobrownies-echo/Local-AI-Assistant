using System.Collections.Generic;
using UnityEngine;

// Builds a drivable road (mesh + collider + painted lines) from a list of centerline points.
// Right now the points come from a built-in test circuit. Later the same Build() method
// can take points converted from real East Java road data.
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshCollider))]
public class RoadBuilder : MonoBehaviour
{
    [Header("Road")]
    public float roadWidth = 9f;
    public float sampleStep = 2f;           // meters between generated points
    public Material roadMaterial;           // optional - surfaceColor is used if empty
    public Material lineMaterial;           // optional - white is used if empty
    [Tooltip("Disable when the road texture already contains painted markings.")]
    public bool generateRoadLines = true;
    [Tooltip("Fallback surface colour when no roadMaterial is assigned.")]
    public Color surfaceColor = new Color(0.16f, 0.16f, 0.17f);

    [Header("Test circuit")]
    [Tooltip("0 = flat road, 1 = normal hills, 2 = double height")]
    public float hillScale = 1f;

    [Header("Map road (optional)")]
    [Tooltip("If set, the road follows this RoadPath's waypoints instead of the test circuit.")]
    public RoadPath path;

    // Circuit recipe. Each row: {type, a, b}
    //   type 0 = straight : a = length (m)
    //   type 1 = turn     : a = radius (m), b = angle in degrees (+ right, - left)
    // Total turning = 360 degrees and the two long straights (765.8 / 334.1) close the loop.
    static readonly float[,] Recipe =
    {
        { 0, 700f,     0f },    // start/finish straight  (acceleration, top speed, braking)
        { 1, 160f,    70f },    // fast right sweeper     (high-speed stability)
        { 0, 120f,     0f },
        { 1,  70f,   -60f },    // medium left
        { 0,  80f,     0f },
        { 1,  22f,   170f },    // tight hairpin          (traction, power oversteer)
        { 0, 765.818f, 0f },    // long back straight     (with a 10 m hill)
        { 1,  90f,   -70f },    // S-bend left
        { 1,  90f,    70f },    // S-bend right
        { 0, 100f,     0f },
        { 1,  45f,    90f },    // medium right
        { 0, 334.113f, 0f },
        { 1,  60f,    90f },    // final right back onto the start straight
    };

    void Awake()
    {
        Rebuild();
    }

    // Use this from the component's three-dots menu to preview the road in the Scene view.
    [ContextMenu("Build Road (preview)")]
    void BuildPreview()
    {
        Rebuild();
    }

    // Rebuilds the mesh from the assigned RoadPath (or the test circuit in Play mode).
    // Also called from the Road Maker editor window so edits show up without entering Play mode.
    public void Rebuild()
    {
        if (path != null)
        {
            roadWidth = path.width;
            Build(path.SampleDeck(sampleStep));
        }
        else
        {
            Build(GenerateCircuit());
        }
    }

    // Map road if a RoadPath is assigned, otherwise the built-in test circuit.
    List<Vector3> GetCenterline()
    {
        if (path == null) return GenerateCircuit();
        roadWidth = path.width;
        return path.SampleDeck(sampleStep);
    }

    // ------------------------------------------------------------------
    //  Test circuit
    // ------------------------------------------------------------------
    float Elevation(float s)
    {
        return hillScale * (Bump(s, 1500f, 260f, 10f) + Bump(s, 2350f, 220f, 6f));
    }

    static float Bump(float s, float center, float halfWidth, float height)
    {
        float t = (s - center) / halfWidth;
        if (Mathf.Abs(t) >= 1f) return 0f;
        float c = Mathf.Cos(t * Mathf.PI * 0.5f);
        return height * c * c;
    }

    List<Vector3> GenerateCircuit()
    {
        var pts = new List<Vector3>();
        float x = 0f, z = 0f, heading = 0f, dist = 0f;   // heading 0 = +Z, positive turns right (+X)
        pts.Add(new Vector3(0f, Elevation(0f), 0f));

        for (int i = 0; i < Recipe.GetLength(0); i++)
        {
            bool turn = Recipe[i, 0] > 0.5f;
            float length = turn ? Mathf.Abs(Recipe[i, 2]) * Mathf.Deg2Rad * Recipe[i, 1] : Recipe[i, 1];
            int steps = Mathf.Max(1, Mathf.CeilToInt(length / sampleStep));
            float d = length / steps;
            float dh = turn ? Recipe[i, 2] * Mathf.Deg2Rad / steps : 0f;

            for (int k = 0; k < steps; k++)
            {
                float mid = heading + dh * 0.5f;
                x += Mathf.Sin(mid) * d;
                z += Mathf.Cos(mid) * d;
                heading += dh;
                dist += d;
                pts.Add(new Vector3(x, Elevation(dist), z));
            }
        }
        return pts;   // last point is (almost exactly) the first point = closed loop
    }

    // ------------------------------------------------------------------
    //  Road mesh
    // ------------------------------------------------------------------
    public void Build(List<Vector3> center)
    {
        if (center == null || center.Count < 2) return;

        int n = center.Count;
        float half = roadWidth * 0.5f;

        // Smooth the lateral direction over neighboring samples to avoid visible
        // width/edge kinks on tightly sampled splines.
        var rights = new Vector3[n];
        var dists = new float[n];
        for (int i = 0; i < n; i++)
        {
            Vector3 fwd = center[Mathf.Min(i + 2, n - 1)] - center[Mathf.Max(i - 2, 0)];
            fwd.y = 0f;
            fwd.Normalize();
            rights[i] = Vector3.Cross(Vector3.up, fwd);
            if (i > 0) dists[i] = dists[i - 1] + Vector3.Distance(center[i], center[i - 1]);
        }
        for (int pass = 0; pass < 2; pass++)
        {
            var smoothed = (Vector3[])rights.Clone();
            for (int i = 1; i < n - 1; i++)
                smoothed[i] = (rights[i - 1] + rights[i] * 2f + rights[i + 1]).normalized;
            rights = smoothed;
        }

        // --- road surface ---
        var verts = new Vector3[n * 2];
        var uvs = new Vector2[n * 2];
        var tris = new int[(n - 1) * 6];
        for (int i = 0; i < n; i++)
        {
            verts[2 * i] = center[i] - rights[i] * half;
            verts[2 * i + 1] = center[i] + rights[i] * half;
            // Repeat the asphalt texture at a road-scale cadence; this keeps
            // its pattern consistent regardless of total route length.
            uvs[2 * i] = new Vector2(0f, dists[i] / 4f);
            uvs[2 * i + 1] = new Vector2(1f, dists[i] / 4f);
        }
        for (int i = 0; i < n - 1; i++)
        {
            int a = 2 * i, b = 2 * (i + 1), t = i * 6;
            tris[t] = a; tris[t + 1] = b; tris[t + 2] = b + 1;
            tris[t + 3] = a; tris[t + 4] = b + 1; tris[t + 5] = a + 1;
        }

        var mf = GetComponent<MeshFilter>();
        var mr = GetComponent<MeshRenderer>();
        var mc = GetComponent<MeshCollider>();
        ReplaceMesh(mf, MakeMesh("Road", verts, tris, uvs));
        mr.sharedMaterial = roadMaterial != null ? roadMaterial : MakeMaterial(surfaceColor);
        mc.sharedMesh = null;               // force the collider to rebuild
        mc.sharedMesh = mf.sharedMesh;

        // --- painted lines (visual only, no collider) ---
        Transform linesT = transform.Find("RoadLines");
        if (!generateRoadLines)
        {
            if (linesT != null) linesT.gameObject.SetActive(false);
            return;
        }

        var lv = new List<Vector3>();
        var lt = new List<int>();
        Vector3 lift = Vector3.up * 0.04f;
        for (int i = 0; i < n - 1; i++)
        {
            AddStripe(lv, lt, center, rights, i, -(half - 0.5f), 0.25f, lift);   // left edge line
            AddStripe(lv, lt, center, rights, i, half - 0.5f, 0.25f, lift);      // right edge line
            if (dists[i] % 12f < 4f)
                AddStripe(lv, lt, center, rights, i, 0f, 0.2f, lift);            // dashed center line
        }

        if (linesT == null)
        {
            var go = new GameObject("RoadLines");
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>();
            go.AddComponent<MeshRenderer>();
            linesT = go.transform;
        }
        ReplaceMesh(linesT.GetComponent<MeshFilter>(), MakeMesh("RoadLines", lv.ToArray(), lt.ToArray(), null));
        linesT.GetComponent<MeshRenderer>().sharedMaterial =
            lineMaterial != null ? lineMaterial : MakeMaterial(new Color(0.95f, 0.95f, 0.9f));
    }

    static void AddStripe(List<Vector3> v, List<int> t, List<Vector3> c, Vector3[] r,
                          int i, float offset, float width, Vector3 lift)
    {
        float lo = offset - width * 0.5f, hi = offset + width * 0.5f;
        Vector3 a0 = c[i] + r[i] * lo + lift;
        Vector3 a1 = c[i] + r[i] * hi + lift;
        Vector3 b0 = c[i + 1] + r[i + 1] * lo + lift;
        Vector3 b1 = c[i + 1] + r[i + 1] * hi + lift;
        int k = v.Count;
        v.Add(a0); v.Add(b0); v.Add(b1); v.Add(a1);
        t.Add(k); t.Add(k + 1); t.Add(k + 2);
        t.Add(k); t.Add(k + 2); t.Add(k + 3);
    }

    static Mesh MakeMesh(string name, Vector3[] verts, int[] tris, Vector2[] uvs)
    {
        var m = new Mesh { name = name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        m.vertices = verts;
        m.triangles = tris;
        if (uvs != null) m.uv = uvs;
        m.RecalculateNormals();
        m.RecalculateBounds();
        return m;
    }

    static void ReplaceMesh(MeshFilter mf, Mesh mesh)
    {
        if (mf.sharedMesh != null)
        {
            if (Application.isPlaying) Destroy(mf.sharedMesh);
            else DestroyImmediate(mf.sharedMesh);
        }
        mf.sharedMesh = mesh;
    }

    static Material MakeMaterial(Color color)
    {
        Shader sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        var m = new Material(sh);
        m.color = color;
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.1f);
        return m;
    }
}
