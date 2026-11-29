// Reseat menu for the road-authoritative terrain pipeline.
//
// The road deck (RoadPath.SampleDeck: terrain-derived, smoothed grade, clamped
// to the road's maxGradePercent) is the single source of truth. The mesh
// renders it and RoadTerrainCarver stamps the ground to it for Conform roads;
// Bridge/Tunnel roads leave the terrain untouched on purpose.
//
// Menu: EastJavaRacing > Reseat Roads on Terrain
//   1. Logs each road's max cut/fill (deck vs current ground).
//   2. Conforms the terrain under every Conform-mode road.
//   3. Rebuilds every RoadBuilder mesh, then saves the scene + terrain asset.
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class RoadTerrainFixer
{
    [MenuItem("EastJavaRacing/Reseat Roads on Terrain")]
    public static void ReseatAll()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning("Reseat roads: exit Play mode first.");
            return;
        }

        Terrain terrain = FindTerrain();
        if (terrain == null)
        {
            Debug.LogError("Reseat roads: no terrain found in the scene.");
            return;
        }

        var roads = Object.FindObjectsByType<RoadPath>(FindObjectsInactive.Include);
        var carveable = new List<RoadPath>();
        foreach (var rp in roads)
            if (rp != null && rp.transform.childCount >= 2)
                carveable.Add(rp);

        if (carveable.Count == 0)
        {
            Debug.LogWarning("Reseat roads: no RoadPath with 2+ waypoints found.");
            return;
        }

        int conformed = 0, skipped = 0;
        foreach (var rp in carveable)
        {
            if (rp.terrainMode == RoadPath.TerrainMode.Conform)
            {
                conformed++;
                Debug.Log($"Reseat roads: {rp.roadId} max cut/fill = {MaxCutFill(terrain, rp):0.0} m");
            }
            else
            {
                skipped++;
                Debug.Log($"Reseat roads: {rp.roadId} skipped ({rp.terrainMode} - terrain untouched).");
            }
        }

        RoadTerrainCarver.ConformTerrain(terrain, carveable);

        // The rendered terrain must track the heightmap closely or roads float
        // above LOD-simplified ground on hills (1800 m height range makes even
        // a small pixel error visible). Raise this again if Android GPU cost
        // becomes a problem.
        terrain.heightmapPixelError = 3f;
        EditorUtility.SetDirty(terrain);

        // Snap waypoint Ys onto the conform ground so gizmos and editor
        // overlays track the meshes (waypoint Y is visual only; the deck comes
        // from SampleDeck). Bridge/Tunnel waypoints keep their authored Ys.
        foreach (var rp in carveable)
        {
            if (rp.terrainMode != RoadPath.TerrainMode.Conform) continue;
            foreach (Transform wp in rp.transform)
            {
                Vector3 pos = wp.position;
                pos.y = terrain.SampleHeight(pos) + terrain.transform.position.y + 0.25f;
                wp.position = pos;
            }
            EditorUtility.SetDirty(rp.gameObject);
        }

        int rebuilt = 0;
        foreach (var rb in Object.FindObjectsByType<RoadBuilder>(FindObjectsInactive.Include))
        {
            if (rb == null) continue;
            rb.Rebuild();
            EditorUtility.SetDirty(rb);
            rebuilt++;
        }

        EditorUtility.SetDirty(terrain.terrainData);
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        AssetDatabase.SaveAssets();

        Debug.Log($"Reseat roads done: {conformed} roads conformed, {skipped} skipped " +
                  $"(bridge/tunnel), {rebuilt} meshes rebuilt. Scene and terrain asset saved.");
    }

    static Terrain FindTerrain()
    {
        var t = Terrain.activeTerrain;
        if (t != null) return t;
        var go = GameObject.Find("BlitarTerrain");
        return go != null ? go.GetComponent<Terrain>() : null;
    }

    // Largest vertical distance between the road deck and the current ground -
    // how deep the deepest cut or tallest embankment will be.
    static float MaxCutFill(Terrain terrain, RoadPath rp)
    {
        var deck = rp.SampleDeck(RoadPath.ProfileStep);
        float max = 0f;
        foreach (var p in deck)
        {
            float groundY = terrain.SampleHeight(p) + terrain.transform.position.y;
            max = Mathf.Max(max, Mathf.Abs(p.y - groundY));
        }
        return max;
    }
}
