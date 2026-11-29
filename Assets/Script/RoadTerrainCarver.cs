using System.Collections.Generic;
using UnityEngine;

// Stamps Unity terrain to the road deck. The road is authoritative: for
// TerrainMode.Conform roads the ground under each deck is retargeted to
// (deck - GroundDrop) and blended out over a shoulder, so cuts and embankments
// follow the road profile exactly. Bridge/Tunnel roads are skipped - the
// terrain stays untouched so decks can span or tunnel through it.
public static class RoadTerrainCarver
{
    public const float Shoulder = 40f;    // metres of blended ground beyond each road edge
    public const float GroundDrop = 0.3f; // ground sits this far below the road deck

    // Conforms every Conform-mode road in one heightmap pass. Deck profiles are
    // sampled against the current terrain first, so carving one road never
    // shifts a later road's target profile. Narrow roads stamp first so wide
    // ones win at junctions.
    public static void ConformTerrain(Terrain terrain, IEnumerable<RoadPath> roads)
    {
        var td = terrain.terrainData;
        int res = td.heightmapResolution;
        float[,] h = td.GetHeights(0, 0, res, res);
        float cellX = td.size.x / (res - 1);
        float cellZ = td.size.z / (res - 1);
        float heightRange = td.size.y;

        var stamps = new List<(Vector2 pos, float y, float half)>();
        foreach (var rp in roads)
        {
            if (rp == null || rp.transform.childCount < 2) continue;
            if (rp.terrainMode != RoadPath.TerrainMode.Conform) continue;

            var deck = rp.SampleDeck(RoadPath.ProfileStep);
            float half = rp.width * 0.5f;
            for (int i = 0; i < deck.Count; i++)
                stamps.Add((new Vector2(deck[i].x, deck[i].z), deck[i].y - GroundDrop, half));
        }

        stamps.Sort((a, b) => a.half.CompareTo(b.half));
        foreach (var s in stamps)
            Stamp(h, res, cellX, cellZ, s.pos, s.y, s.half, heightRange, terrain.transform.position);

        td.SetHeights(0, 0, h);
    }

    // Single-road variant used by RoadMakerWindow after waypoint edits.
    public static void ConformOne(Terrain terrain, RoadPath rp)
    {
        if (terrain == null || rp == null || rp.transform.childCount < 2) return;
        if (rp.terrainMode != RoadPath.TerrainMode.Conform) return;
        ConformTerrain(terrain, new[] { rp });
        EditorBridgeSetTerrainDirty(terrain);
        terrain.Flush();
    }

    static void EditorBridgeSetTerrainDirty(Terrain terrain)
    {
#if UNITY_EDITOR
        UnityEditor.EditorUtility.SetDirty(terrain.terrainData);
#endif
    }

    static void Stamp(float[,] h, int res, float cellX, float cellZ,
                      Vector2 p, float y, float half, float heightRange, Vector3 terrainPos)
    {
        // Pin everything up to one heightmap cell beyond the road edge at full
        // weight (cells are 13-16 m wide on the Blitar Raya terrain - wider
        // than a road), so the bilinear surface between the pinned corridor
        // and the blended shoulder can't sag below the deck on slopes.
        float pin = half + Mathf.Max(cellX, cellZ);
        float fullR = pin + Shoulder;
        float target = (y - terrainPos.y) / heightRange;   // heights are normalised 0..1
        int cx = Mathf.RoundToInt((p.x - terrainPos.x) / cellX);
        int cz = Mathf.RoundToInt((p.y - terrainPos.z) / cellZ);
        int rx = Mathf.CeilToInt(fullR / cellX);
        int rz = Mathf.CeilToInt(fullR / cellZ);

        for (int z = -rz; z <= rz; z++)
        {
            int iz = cz + z;
            if (iz < 0 || iz >= res) continue;
            float dz = z * cellZ;
            for (int x = -rx; x <= rx; x++)
            {
                int ix = cx + x;
                if (ix < 0 || ix >= res) continue;
                float dx = x * cellX;
                float d = Mathf.Sqrt(dx * dx + dz * dz);
                float w;
                if (d <= pin) w = 1f;
                else if (d >= fullR) continue;
                else w = 1f - Mathf.SmoothStep(0f, 1f, (d - pin) / Shoulder);
                h[iz, ix] = Mathf.Lerp(h[iz, ix], target, w);
            }
        }
    }
}
