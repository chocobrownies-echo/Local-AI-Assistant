using System.Collections.Generic;
using System.Text;
using RoadArchitect;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Road Architect terrain tools for BlitarTerrain.
///
/// Three menu items under "Road Architect":
///   - "Diagnose Terrain vs Roads" : read-only probe. Logs every road node's Y vs the terrain
///     height underneath, and each intersection's surface height vs the terrain underneath,
///     to the Unity Console / Editor.log and writes RoadDiagnostics.txt in the project root.
///   - "Conform Terrain to Roads" : makes the terrain follow every RA road and intersection.
///     Every heightmap cell under a road corridor or intersection footprint is set to that
///     road/intersection's surface height (embedded 0.1 m), with a smooth shoulder blend back
///     to the natural terrain. Idempotent and safe to re-run — required after ANY road edit in
///     Road Architect, because RA's own terrain carve on this terrain never raises the
///     heightmap up to road level at intersections (a full re-carve is a verified no-op).
///   - "Restore Original Terrain (undo conform)" : restores the pre-conform heights saved in
///     Assets/TerrainConformBackup.json.
///
/// Heightmap layout note (verified against RA's own GetTempHeightsCoordinates): the array is
/// TRANSPOSED relative to naive expectation — x-index comes from world Z, y-index from world X.
/// Cell -> world uses the (res-1) divisor. All conform math in ConformTerrain below relies on
/// that mapping; do not "simplify" it.
///
/// Why the target is "min over roads/intersections in band, nearest centerline sample per road":
///   - a single road in the corridor defines the grade;
///   - same-level crossings (4-way intersections) have equal heights, min is harmless;
///   - a crossing road passing OVER another (overpass, e.g. Road1 over Road3) keeps the LOWER
///     road at grade so it stays drivable while the upper road hangs — instead of burying it.
/// Earlier one-shot variants (raise-only max, 2D-nearest raise, raycast-lowest, min over all
/// in-band samples) each regressed a specific case; this rule is the one verified on the
/// whole network (avg road-terrain deviation 4.00 m -> 0.47 m, all intersections flush).
/// </summary>
public static class RoadTerrainDiagnostics
{
    private const string LogTag = "#### RoadArchitect Diagnostics ####";
    private const string BackupRelPath = "TerrainConformBackup.json";

    // Conform pass parameters (tuned & verified on this project, 2026-11-27):
    private const float Embed = 0.1f;      // terrain sits 0.1 m below the road surface (RA matchTerrainSubtraction)
    private const float FlatRoad = 8f;     // fully conform up to 8 m from the road centerline
    private const float BandHalf = 12f;    // shoulder blend is back to natural terrain at 12 m
    private const float IntFlat = 10f;     // intersection footprint (corner box) + 10 m is fully conform
    private const float IntFade = 10f;     // then blend out over another 10 m
    private const float MaxDelta = 20f;    // safety: never move a cell more than this in one pass

    [System.Serializable]
    public class TerrainConformBackup
    {
        public string terrainName;
        // Repeated triples: ix (heightmap x-index, from world Z), iy (y-index, from world X),
        // original normalized height (0..1) before conforming.
        public float[] cells;
    }

    private struct ConformStats
    {
        public int changed, raised, lowered;
    }

    // ---------------- menu items ----------------

    [MenuItem("Road Architect/Diagnose Terrain vs Roads")]
    public static void Diagnose()
    {
        var sb = new StringBuilder();
        sb.AppendLine(LogTag);
        sb.AppendLine(System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

#pragma warning disable 0618 // FindObjectsSortMode flagged in Unity 6; harmless here.
        Terrain[] terrains = Object.FindObjectsByType<Terrain>(FindObjectsSortMode.None);
        Road[] roads = Object.FindObjectsByType<Road>(FindObjectsSortMode.None);
        RoadIntersection[] inters = Object.FindObjectsByType<RoadIntersection>(FindObjectsSortMode.None);
#pragma warning restore 0618

        sb.AppendLine($"Terrains: {terrains.Length}  Roads: {roads.Length}  Intersections: {inters.Length}");

        foreach (Terrain t in terrains)
        {
            int res = t.terrainData.heightmapResolution;
            sb.AppendLine($"  Terrain '{t.name}': pos={t.transform.position} size={t.terrainData.size} " +
                          $"res={res} cell=({t.terrainData.size.x / (res - 1):F2} x {t.terrainData.size.z / (res - 1):F2} m)");
        }

        foreach (Road road in roads)
        {
            RoadSpline spline = road.spline;
            if (spline == null) continue;
            int n = spline.GetNodeCount();
            sb.AppendLine($"--- {road.name} (nodes={n}, laneAmount={road.laneAmount}, laneWidth={road.laneWidth}, " +
                          $"heightMod={road.isHeightModificationEnabled}, matchHeightsDist={road.matchHeightsDistance})");
            for (int i = 0; i < n; i++)
            {
                SplineNode node = spline.nodes[i];
                float terrY = TerrainHeightAt(terrains, node.pos);
                sb.AppendLine($"    {node.name}: roadY={node.pos.y:F3}  terrainY={terrY:F3}  " +
                              $"diff(road-terr)={node.pos.y - terrY:F3}  isInter={node.isIntersection}");
            }
        }

        foreach (RoadIntersection it in inters)
        {
            float terrY = TerrainHeightAt(terrains, it.transform.position);
            sb.AppendLine($"--- {it.name}: signHeight={it.signHeight:F3}  center={it.transform.position}  " +
                          $"terrainUnder={terrY:F3}  diff(road-terr)={it.signHeight - terrY:F3}");
        }

        sb.AppendLine(LogTag);
        Debug.Log(sb.ToString());

        string path = System.IO.Path.GetFullPath(
            System.IO.Path.Combine(Application.dataPath, "..", "RoadDiagnostics.txt"));
        System.IO.File.WriteAllText(path, sb.ToString());
        Debug.Log($"[RoadArchitect Diagnostics] Full report written to: {path}");
    }

    [MenuItem("Road Architect/Conform Terrain to Roads")]
    public static void ConformToRoads()
    {
#pragma warning disable 0618
        Terrain[] terrains = Object.FindObjectsByType<Terrain>(FindObjectsSortMode.None);
        Road[] roads = Object.FindObjectsByType<Road>(FindObjectsSortMode.None);
        RoadIntersection[] inters = Object.FindObjectsByType<RoadIntersection>(FindObjectsSortMode.None);
#pragma warning restore 0618

        if (terrains.Length == 0 || roads.Length == 0)
        {
            Debug.LogWarning("[RoadArchitect] Conform: no terrains or roads in scene; nothing to do.");
            return;
        }

        List<TerrainConformBackup> backups = LoadBackup();
        ConformStats total = new ConformStats();
        foreach (Terrain terrain in terrains)
        {
            ConformStats s = new ConformStats();
            ConformTerrain(terrain, roads, inters, backups, ref s);
            total.changed += s.changed;
            total.raised += s.raised;
            total.lowered += s.lowered;
        }
        SaveBackup(backups);
        AssetDatabase.SaveAssets();
        Debug.Log($"[RoadArchitect] Conform complete: {total.changed} cells updated " +
                  $"({total.raised} raised, {total.lowered} lowered). " +
                  "Re-run this menu after editing roads in Road Architect.");
    }

    [MenuItem("Road Architect/Restore Original Terrain (undo conform)")]
    public static void RestoreOriginal()
    {
        List<TerrainConformBackup> backups = LoadBackup();
        if (backups == null || backups.Count == 0)
        {
            Debug.LogWarning($"[RoadArchitect] No backup found at Assets/{BackupRelPath}; nothing to restore.");
            return;
        }

#pragma warning disable 0618
        Terrain[] terrains = Object.FindObjectsByType<Terrain>(FindObjectsSortMode.None);
#pragma warning restore 0618

        int restored = 0;
        foreach (TerrainConformBackup entry in backups)
        {
            Terrain terrain = null;
            foreach (Terrain t in terrains)
                if (t.name == entry.terrainName) { terrain = t; break; }
            if (terrain == null) continue;

            TerrainData td = terrain.terrainData;
            int res = td.heightmapResolution;
            float[,] h = td.GetHeights(0, 0, res, res);
            for (int i = 0; i + 2 < entry.cells.Length; i += 3)
            {
                int ix = (int)entry.cells[i];
                int iy = (int)entry.cells[i + 1];
                if (ix < 0 || ix >= res || iy < 0 || iy >= res) continue;
                h[ix, iy] = entry.cells[i + 2];
                restored++;
            }
            Undo.RegisterCompleteObjectUndo(td, "Restore Original Terrain");
            td.SetHeights(0, 0, h);
            EditorUtility.SetDirty(td);
        }
        AssetDatabase.SaveAssets();
        Debug.Log($"[RoadArchitect] Restored {restored} cells from Assets/{BackupRelPath}.");
    }

    // ---------------- conform core ----------------

    private static void ConformTerrain(Terrain terrain, Road[] roads, RoadIntersection[] inters,
        List<TerrainConformBackup> backups, ref ConformStats stats)
    {
        TerrainData td = terrain.terrainData;
        Vector3 tPos = terrain.transform.position;
        Vector3 tSize = td.size;
        int res = td.heightmapResolution;
        float[,] h = td.GetHeights(0, 0, res, res);

        // Natural floor: never carve below the terrain's current global minimum.
        float minNorm = 1f;
        for (int a = 0; a < res; a++)
            for (int b = 0; b < res; b++)
                if (h[a, b] < minNorm) minNorm = h[a, b];
        float lowerCap = tPos.y + minNorm * tSize.y;

        // Original (pre-conform) values for this terrain, persisted across runs so the pass
        // stays idempotent no matter how often (or after how many road edits) it is re-run.
        Dictionary<int, float> orig = new Dictionary<int, float>();
        foreach (TerrainConformBackup b in backups)
            if (b.terrainName == terrain.name && b.cells != null)
                for (int i = 0; i + 2 < b.cells.Length; i += 3)
                    orig[(int)b.cells[i + 1] * res + (int)b.cells[i]] = b.cells[i + 2];

        // Spline samples every ~1 m, per road.
        int roadCount = 0;
        List<Vector3>[] roadPos = new List<Vector3>[roads.Length];
        List<float>[] roadY = new List<float>[roads.Length];
        float highestRoadY = float.MinValue;
        for (int ri = 0; ri < roads.Length; ri++)
        {
            RoadSpline sp = roads[ri] != null ? roads[ri].spline : null;
            if (sp == null) continue;
            roadCount++;
            List<Vector3> ps = new List<Vector3>();
            List<float> ys = new List<float>();
            int steps = Mathf.Max(2, (int)sp.distance);
            for (int s = 0; s <= steps; s++)
            {
                Vector3 p = sp.GetSplineValue((float)s / steps);
                ps.Add(new Vector3(p.x, 0f, p.z));
                ys.Add(p.y);
                if (p.y > highestRoadY) highestRoadY = p.y;
            }
            roadPos[ri] = ps;
            roadY[ri] = ys;
        }
        if (roadCount == 0)
        {
            Debug.LogWarning("[RoadArchitect] Conform: no road has a spline; nothing to do.");
            return;
        }
        float upperCap = highestRoadY + 2f;

        // Intersection rectangles (from stored corners) + targets.
        int nInt = inters.Length;
        float[] iMinX = new float[nInt], iMaxX = new float[nInt];
        float[] iMinZ = new float[nInt], iMaxZ = new float[nInt];
        float[] iTarget = new float[nInt];
        for (int ii = 0; ii < nInt; ii++)
        {
            RoadIntersection it = inters[ii];
            iMinX[ii] = Mathf.Min(Mathf.Min(it.cornerRR.x, it.cornerRL.x), Mathf.Min(it.cornerLR.x, it.cornerLL.x));
            iMaxX[ii] = Mathf.Max(Mathf.Max(it.cornerRR.x, it.cornerRL.x), Mathf.Max(it.cornerLR.x, it.cornerLL.x));
            iMinZ[ii] = Mathf.Min(Mathf.Min(it.cornerRR.z, it.cornerRL.z), Mathf.Min(it.cornerLR.z, it.cornerLL.z));
            iMaxZ[ii] = Mathf.Max(Mathf.Max(it.cornerRR.z, it.cornerRL.z), Mathf.Max(it.cornerLR.z, it.cornerLL.z));
            iTarget[ii] = it.signHeight - Embed;
        }

        // Candidate cells: 12 m square band around every spline sample + intersection rects + pad.
        HashSet<int> cellSet = new HashSet<int>();
        for (int ri = 0; ri < roads.Length; ri++)
        {
            if (roadPos[ri] == null) continue;
            List<Vector3> ps = roadPos[ri];
            for (int s = 0; s < ps.Count; s++)
            {
                Vector3 p = ps[s];
                for (float ox = -BandHalf; ox <= BandHalf + 0.01f; ox += 4f)
                    for (float oz = -BandHalf; oz <= BandHalf + 0.01f; oz += 4f)
                        AddCell(cellSet, p.x + ox, p.z + oz, tPos, tSize, res);
            }
        }
        for (int ii = 0; ii < nInt; ii++)
        {
            float pad = IntFlat + IntFade + 4f;
            for (float wx = iMinX[ii] - pad; wx <= iMaxX[ii] + pad; wx += 4f)
                for (float wz = iMinZ[ii] - pad; wz <= iMaxZ[ii] + pad; wz += 4f)
                    AddCell(cellSet, wx, wz, tPos, tSize, res);
        }

        // Per-cell target. Rule (see class summary): MIN of (nearest centerline sample height per
        // road in band, intersection signHeight per footprint in band), measured by box distance
        // (point-to-cell-box) so cells whose center sits beyond the band are still caught.
        Dictionary<int, float> newlyOrig = new Dictionary<int, float>();
        List<float[]> changes = new List<float[]>(); // { ix, iy, newNormalized }

        foreach (int key in cellSet)
        {
            int iy = key / res;
            int ix = key % res;
            float minX = tPos.x + iy / (res - 1f) * tSize.x;
            float maxX = tPos.x + (iy + 1) / (res - 1f) * tSize.x;
            float minZ = tPos.z + ix / (res - 1f) * tSize.z;
            float maxZ = tPos.z + (ix + 1) / (res - 1f) * tSize.z;
            float cx = (minX + maxX) * 0.5f;
            float cz = (minZ + maxZ) * 0.5f;

            float bestH = float.MaxValue;
            float nearestD = float.MaxValue;

            for (int ri = 0; ri < roads.Length; ri++)
            {
                if (roadPos[ri] == null) continue;
                List<Vector3> ps = roadPos[ri];
                List<float> ys = roadY[ri];
                float bd = float.MaxValue;
                int bs = -1;
                for (int s = 0; s < ps.Count; s++)
                {
                    float bx = Mathf.Clamp(ps[s].x, minX, maxX);
                    float bz = Mathf.Clamp(ps[s].z, minZ, maxZ);
                    float dx = bx - ps[s].x;
                    float dz = bz - ps[s].z;
                    float d2 = dx * dx + dz * dz;
                    if (d2 < bd) { bd = d2; bs = s; }
                }
                if (bs < 0 || bd > BandHalf * BandHalf) continue;
                float d = Mathf.Sqrt(bd);
                if (d < nearestD) nearestD = d;
                if (ys[bs] < bestH) bestH = ys[bs];
            }
            for (int ii = 0; ii < nInt; ii++)
            {
                float dx = 0f;
                if (cx < iMinX[ii]) dx = iMinX[ii] - cx;
                else if (cx > iMaxX[ii]) dx = cx - iMaxX[ii];
                float dz = 0f;
                if (cz < iMinZ[ii]) dz = iMinZ[ii] - cz;
                else if (cz > iMaxZ[ii]) dz = cz - iMaxZ[ii];
                float d = Mathf.Max(dx, dz);
                if (d > IntFlat + IntFade) continue;
                if (d < nearestD) nearestD = d;
                if (iTarget[ii] < bestH) bestH = iTarget[ii];
            }
            if (bestH == float.MaxValue) continue;

            // Use the ORIGINAL (pre-conform) height as the blend base when known, so re-runs
            // are idempotent instead of drifting toward the target.
            float cur = tPos.y + h[ix, iy] * tSize.y;
            if (orig.TryGetValue(key, out float ov))
                cur = tPos.y + ov * tSize.y;

            float target = bestH - Embed;
            float w = nearestD <= FlatRoad
                ? 1f
                : 1f - Mathf.SmoothStep(0f, 1f, (nearestD - FlatRoad) / (BandHalf - FlatRoad));
            float finalT = Mathf.Lerp(cur, target, w);
            finalT = Mathf.Clamp(finalT, lowerCap, upperCap);

            float delta = finalT - cur;
            if (Mathf.Abs(delta) > MaxDelta) continue;
            if (Mathf.Abs(delta) < 0.005f) continue;

            if (!orig.ContainsKey(key)) newlyOrig[key] = h[ix, iy];
            changes.Add(new float[] { (float)ix, (float)iy, Mathf.Clamp01((finalT - tPos.y) / tSize.y) });
            if (delta > 0f) stats.raised++; else stats.lowered++;
        }

        if (changes.Count == 0) return;

        foreach (KeyValuePair<int, float> kv in newlyOrig) orig[kv.Key] = kv.Value;

        Undo.RegisterCompleteObjectUndo(td, "Conform Terrain to Roads");
        foreach (float[] ch in changes)
            h[(int)ch[0], (int)ch[1]] = ch[2];
        td.SetHeights(0, 0, h);
        EditorUtility.SetDirty(td);
        stats.changed += changes.Count;

        // Persist the merged original map for this terrain (this IS the restore point).
        TerrainConformBackup entry = null;
        foreach (TerrainConformBackup b in backups)
            if (b.terrainName == terrain.name) { entry = b; break; }
        if (entry == null)
        {
            entry = new TerrainConformBackup { terrainName = terrain.name };
            backups.Add(entry);
        }
        entry.cells = new float[orig.Count * 3];
        int ci = 0;
        foreach (KeyValuePair<int, float> kv in orig)
        {
            int ix = kv.Key % res;
            int iy = kv.Key / res;
            entry.cells[ci++] = (float)ix;
            entry.cells[ci++] = (float)iy;
            entry.cells[ci++] = kv.Value;
        }
    }

    // ---------------- helpers ----------------

    // World -> heightmap cell (RA convention, verified: x-index from world Z, y-index from world X).
    private static void AddCell(HashSet<int> cellSet, float wx, float wz, Vector3 tPos, Vector3 tSize, int res)
    {
        int ix = (int)Mathf.Floor((wz - tPos.z) / tSize.z * res);
        int iy = (int)Mathf.Floor((wx - tPos.x) / tSize.x * res);
        if (ix >= 0 && ix < res && iy >= 0 && iy < res) cellSet.Add(iy * res + ix);
    }

    /// <summary>World-space terrain height via SampleHeight (authoritative in this Unity build).</summary>
    private static float TerrainHeightAt(Terrain[] terrains, Vector3 worldPos)
    {
        Terrain best = null;
        float bestDist = float.MaxValue;
        foreach (Terrain t in terrains)
        {
            Vector3 min = t.transform.position;
            Vector3 max = min + t.terrainData.size;
            float dx = Mathf.Max(Mathf.Max(min.x - worldPos.x, 0f), worldPos.x - max.x);
            float dz = Mathf.Max(Mathf.Max(min.z - worldPos.z, 0f), worldPos.z - max.z);
            float d = dx * dx + dz * dz;
            if (d < bestDist) { bestDist = d; best = t; }
        }
        if (best == null) return float.NaN;
        return best.SampleHeight(worldPos);
    }

    /// <summary>
    /// Loads the backup. Current format (hand-rolled — JsonUtility cannot deserialize a bare
    /// List root): [{"terrainName":"BlitarTerrain","cells":[ix,iy,origNorm,...]},...].
    /// Falls back to the legacy one-terrain format ([[ix,iy,origNorm],...]) written by the first
    /// conform pass, attributing it to the (first) terrain in the scene.
    /// </summary>
    private static List<TerrainConformBackup> LoadBackup()
    {
        var result = new List<TerrainConformBackup>();
        string path = System.IO.Path.Combine(Application.dataPath, BackupRelPath);
        if (!System.IO.File.Exists(path)) return result;
        string json = System.IO.File.ReadAllText(path);

        if (TryLoadCurrent(json, result))
            return result;

        if (TryLoadLegacy(json, out float[] cells))
        {
            string terrainName = "BlitarTerrain";
#pragma warning disable 0618
            Terrain[] terrains = Object.FindObjectsByType<Terrain>(FindObjectsSortMode.None);
#pragma warning restore 0618
            if (terrains.Length > 0) terrainName = terrains[0].name;
            result.Add(new TerrainConformBackup { terrainName = terrainName, cells = cells });
        }
        return result;
    }

    /// <summary>
    /// Parses the current format [{"terrainName":"...","cells":[ix,iy,origNorm,...]},...].
    /// Tolerant of whitespace/newlines inside the cells array (File.ReadAllText + manual scan).
    /// </summary>
    private static bool TryLoadCurrent(string json, List<TerrainConformBackup> result)
    {
        json = json.Trim();
        if (json.Length < 4 || json[0] != '[' || json[json.Length - 1] != ']') return false;
        // Must look like the object format to claim it (legacy is [[...]]).
        int firstObj = json.IndexOf('{' , 1);
        if (firstObj < 0) return false;

        int pos = 0;
        int found = 0;
        while (true)
        {
            int ob = json.IndexOf('{', pos);
            if (ob < 0) break;
            int cb = json.IndexOf('}', ob);
            if (cb < 0) break;
            string obj = json.Substring(ob, cb - ob + 1);
            pos = cb + 1;

            string name = ExtractString(obj, "terrainName");
            string cellsStr = ExtractArray(obj, "cells");
            if (name == null || cellsStr == null) continue;

            var cells = new List<float>();
            foreach (string token in cellsStr.Split(','))
            {
                string t = token.Trim();
                if (t.Length == 0) continue;
                if (float.TryParse(t, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float v))
                    cells.Add(v);
            }
            if (cells.Count == 0) continue;
            result.Add(new TerrainConformBackup { terrainName = name, cells = cells.ToArray() });
            found++;
        }
        return found > 0;
    }

    private static string ExtractString(string obj, string key)
    {
        int k = obj.IndexOf("\"" + key + "\"", System.StringComparison.Ordinal);
        if (k < 0) return null;
        int c1 = obj.IndexOf('"', k + key.Length + 2);
        if (c1 < 0) return null;
        int c2 = obj.IndexOf('"', c1 + 1);
        if (c2 < 0) return null;
        return obj.Substring(c1 + 1, c2 - c1 - 1);
    }

    private static string ExtractArray(string obj, string key)
    {
        int k = obj.IndexOf("\"" + key + "\"", System.StringComparison.Ordinal);
        if (k < 0) return null;
        int b1 = obj.IndexOf('[', k);
        if (b1 < 0) return null;
        int b2 = obj.IndexOf(']', b1);
        if (b2 < 0) return null;
        return obj.Substring(b1 + 1, b2 - b1 - 1);
    }

    /// <summary>Parses the legacy [[ix,iy,origNorm],...] array written by the first conform pass.</summary>
    private static bool TryLoadLegacy(string json, out float[] cells)
    {
        cells = null;
        json = json.Trim();
        if (json.Length < 2 || json[0] != '[' || json[json.Length - 1] != ']') return false;
        json = json.Substring(1, json.Length - 2);

        var list = new List<float>();
        int pi = 0;
        while (true)
        {
            int s1 = json.IndexOf('[', pi);
            if (s1 < 0) break;
            int e1 = json.IndexOf(']', s1);
            if (e1 < 0) break;
            string inner = json.Substring(s1 + 1, e1 - s1 - 1);
            string[] parts = inner.Split(',');
            if (parts.Length >= 3 &&
                float.TryParse(parts[0].Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float ix) &&
                float.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float iy) &&
                float.TryParse(parts[2].Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float n))
            {
                list.Add(ix);
                list.Add(iy);
                list.Add(n);
            }
            pi = e1 + 1;
        }
        if (list.Count == 0) return false;
        cells = list.ToArray();
        return true;
    }

    // Writes [{"terrainName":"...","cells":[ix,iy,origNorm,...]},...] — the format
    // TryLoadCurrent parses. (JsonUtility.ToJson cannot serialize a List root.)
    private static void SaveBackup(List<TerrainConformBackup> backups)
    {
        var sb = new StringBuilder();
        sb.Append('[');
        for (int e = 0; e < backups.Count; e++)
        {
            TerrainConformBackup b = backups[e];
            if (e > 0) sb.Append(',');
            sb.Append("{\"terrainName\":\"");
            sb.Append(b.terrainName);
            sb.Append("\",\"cells\":[");
            float[] cells = b.cells;
            if (cells != null)
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(cells[i].ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            sb.Append("]}");
        }
        sb.Append(']');
        string path = System.IO.Path.Combine(Application.dataPath, BackupRelPath);
        System.IO.File.WriteAllText(path, sb.ToString());
    }
}
