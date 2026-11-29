using System.Collections.Generic;
using UnityEngine;

// Holds the waypoints (child objects) of one road and draws them in the Scene view.
public class RoadPath : MonoBehaviour
{
    public enum RoadClass { A_Primary, B_Regional, C_Village }

    // How the road interacts with the terrain (RoadTerrainCarver reads this):
    //   Conform - the ground is cut/filled to the road deck; the road is
    //             authoritative, like EasyRoads3D's terrain operations.
    //   Bridge  - terrain left untouched; the deck rides its grade-limited
    //             profile and spans dips above the ground.
    //   Tunnel  - terrain left untouched; where the profile passes below a
    //             rise the road goes under it.
    public enum TerrainMode { Conform, Bridge, Tunnel }

    public string roadId = "R1";
    public RoadClass roadClass = RoadClass.A_Primary;
    public float width = 10f;
    public bool loop = false;
    public TerrainMode terrainMode = TerrainMode.Conform;
    [Tooltip("Max road steepness in percent (rise/run). The deck profile is clamped to this, so cuts and embankments replace steep DEM grades.")]
    public float maxGradePercent = 9f;
    public Color gizmoColor = Color.yellow;

    // Shared deck-profile constants. RoadTerrainCarver stamps the ground to the
    // deck this class computes, so the carve and the mesh always agree.
    public const float ProfileStep = 3f;    // metres between deck profile samples
    public const float GradeWindow = 110f;  // moving-average window for the grade line
    public const float DeckLift = 0.2f;     // deck height above the grade line

    public Vector3[] GetPoints()
    {
        int n = transform.childCount;
        Vector3[] pts = new Vector3[n];
        for (int i = 0; i < n; i++) pts[i] = transform.GetChild(i).position;
        return pts;
    }

    // Road-authoritative deck profile: terrain heights along the spline, smoothed
    // to an engineered grade and clamped to maxGradePercent. The road mesh renders
    // exactly this, and (in Conform mode) the ground is stamped to it. This
    // replaces the old per-rebuild terrain sampling that let meshes float or clip.
    public List<Vector3> SampleDeck(float step)
    {
        // Dense profile at a fixed cadence so callers using different `step`
        // values (mesh builder vs terrain carve) evaluate identical heights.
        var dense = SampleSpline(ProfileStep);
        Terrain t = Terrain.activeTerrain;
        if (t == null) t = Object.FindFirstObjectByType<Terrain>();

        if (t != null)
        {
            var ys = new float[dense.pts.Count];
            for (int i = 0; i < dense.pts.Count; i++)
                ys[i] = t.SampleHeight(dense.pts[i]) + t.transform.position.y;

            var grade = MovingAverage(ys, ProfileStep, GradeWindow);
            ClampGrade(grade, maxGradePercent * 0.01f * ProfileStep);

            for (int i = 0; i < dense.pts.Count; i++)
                dense.pts[i] = new Vector3(dense.pts[i].x, grade[i] + t.transform.position.y + DeckLift,
                                           dense.pts[i].z);
        }
        // No terrain: keep the Catmull-Rom heights of the waypoints.

        if (dense.pts.Count == 0) return dense.pts;
        if (Mathf.Approximately(step, ProfileStep)) return dense.pts;
        return ResampleDeck(dense, step);
    }

    class SplineSamples
    {
        public List<Vector3> pts = new List<Vector3>();
        public List<float> dist = new List<float>();
    }

    // Catmull-Rom through the waypoints at a fixed cadence; dist is cumulative
    // horizontal distance so deck heights can be re-interpolated per caller step.
    SplineSamples SampleSpline(float step)
    {
        var s = new SplineSamples();
        Vector3[] p = GetPoints();
        int n = p.Length;
        if (n < 2) return s;

        int segs = loop ? n : n - 1;
        float travelled = 0f;
        for (int i = 0; i < segs; i++)
        {
            Vector3 p0 = loop ? p[(i - 1 + n) % n] : p[Mathf.Max(i - 1, 0)];
            Vector3 p1 = p[i];
            Vector3 p2 = p[(i + 1) % n];
            Vector3 p3 = loop ? p[(i + 2) % n] : p[Mathf.Min(i + 2, n - 1)];

            float len = Vector2.Distance(new Vector2(p1.x, p1.z), new Vector2(p2.x, p2.z));
            int steps = Mathf.Max(2, Mathf.CeilToInt(len / Mathf.Max(0.5f, step)));
            for (int k = 0; k < steps; k++)
            {
                Vector3 v = CatmullRom(p0, p1, p2, p3, k / (float)steps);
                if (s.pts.Count > 0) travelled += HorizontalDist(s.pts[s.pts.Count - 1], v);
                s.pts.Add(v);
                s.dist.Add(travelled);
            }
        }
        Vector3 last = loop ? s.pts[0] : p[n - 1];
        travelled += HorizontalDist(s.pts[s.pts.Count - 1], last);
        s.pts.Add(last);
        s.dist.Add(travelled);
        return s;
    }

    // Re-walks the spline at the caller's cadence and interpolates the dense
    // deck by travelled distance, so mesh and carve share one height field.
    List<Vector3> ResampleDeck(SplineSamples dense, float step)
    {
        var denseDist = dense.dist;
        var densePts = dense.pts;
        var s = SampleSpline(step);

        var result = new List<Vector3>(s.pts.Count);
        int j = 0;
        for (int i = 0; i < s.pts.Count; i++)
        {
            float d = s.dist[i];
            while (j < denseDist.Count - 2 && denseDist[j + 1] < d) j++;
            float t = Mathf.InverseLerp(denseDist[j], denseDist[j + 1], d);
            Vector3 v = s.pts[i];
            v.y = Mathf.Lerp(densePts[j].y, densePts[j + 1].y, t);
            result.Add(v);
        }
        return result;
    }

    static float HorizontalDist(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    static float[] MovingAverage(float[] ys, float spacing, float window)
    {
        int n = ys.Length;
        var avg = new float[n];
        int half = Mathf.Max(1, Mathf.RoundToInt(window * 0.5f / spacing));
        double[] pre = new double[n + 1];
        for (int i = 0; i < n; i++) pre[i + 1] = pre[i] + ys[i];
        for (int i = 0; i < n; i++)
        {
            int a = Mathf.Max(0, i - half), b = Mathf.Min(n - 1, i + half);
            avg[i] = (float)((pre[b + 1] - pre[a]) / (b - a + 1));
        }
        return avg;
    }

    // Limits |grade| to maxStep per sample. Only ever lowers the profile, so
    // steep climbs become cuts and steep descents get embankments - never a
    // road that launches off a ridge.
    static void ClampGrade(float[] y, float maxStep)
    {
        for (int i = 1; i < y.Length; i++)
            if (y[i] > y[i - 1] + maxStep) y[i] = y[i - 1] + maxStep;
        for (int i = y.Length - 2; i >= 0; i--)
            if (y[i] > y[i + 1] + maxStep) y[i] = y[i + 1] + maxStep;
    }

    static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return 0.5f * ((2f * p1) + (-p0 + p2) * t
                     + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2
                     + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }

    void OnDrawGizmos()
    {
        int n = transform.childCount;
        if (n == 0) return;

        bool selected = false;
#if UNITY_EDITOR
        selected = UnityEditor.Selection.Contains(gameObject);
#endif

        Gizmos.color = gizmoColor;
        float radius = selected ? Mathf.Max(6f, width * 0.5f) : 3.5f;

        // Conform roads ride the carved ground, so snap gizmos to the terrain
        // to track the mesh. Bridge/Tunnel decks leave the ground behind on
        // purpose - keep the authored waypoint heights there.
        Terrain terr = terrainMode == TerrainMode.Conform ? Terrain.activeTerrain : null;

        for (int i = 0; i < n; i++)
        {
            Vector3 p = SnapY(transform.GetChild(i).position, terr);
            Gizmos.DrawSphere(p, radius);

            if (i < n - 1)
                Gizmos.DrawLine(p, SnapY(transform.GetChild(i + 1).position, terr));
            else if (loop)
                Gizmos.DrawLine(p, SnapY(transform.GetChild(0).position, terr));

#if UNITY_EDITOR
            // Labels only for the selected road, otherwise a 40-road map turns
            // into an unreadable pile of waypoint names.
            if (selected && !transform.GetChild(i).name.StartsWith("Bend"))
                UnityEditor.Handles.Label(p + Vector3.up * 30f, roadId + " - " + transform.GetChild(i).name);
#endif
        }
    }

    static Vector3 SnapY(Vector3 p, Terrain t)
        => t == null ? p
                     : new Vector3(p.x, t.SampleHeight(p) + t.transform.position.y + 0.2f, p.z);
}
