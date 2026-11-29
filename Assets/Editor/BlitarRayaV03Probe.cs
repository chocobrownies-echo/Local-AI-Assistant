// Temporary diagnostic helper (auto-runs once when Temp/v03_probe.flag exists).
using System.IO;
using UnityEditor;
using UnityEngine;

[InitializeOnLoad]
public static class BlitarRayaV03Probe
{
    const string Flag = "Temp/v03_probe.flag";
    static double startTime;
    static bool waiting;

    static BlitarRayaV03Probe()
    {
        if (!File.Exists(Flag)) return;
        File.Delete(Flag);
        EditorApplication.playModeStateChanged += OnPlayMode;
        EditorApplication.delayCall += () => EditorApplication.isPlaying = true;
    }

    static void OnPlayMode(PlayModeStateChange change)
    {
        if (change == PlayModeStateChange.EnteredPlayMode)
        {
            startTime = Time.realtimeSinceStartup;
            waiting = true;
            EditorApplication.update += Probe;
        }
    }

    static void Probe()
    {
        if (!waiting || Time.realtimeSinceStartup - startTime < 5f) return;
        waiting = false;
        EditorApplication.update -= Probe;

        var cam = Camera.main;
        if (cam == null) { Debug.LogError("PROBE: no camera"); EditorApplication.isPlaying = false; return; }

        var ocean = GameObject.Find("Ocean");
        if (ocean != null) ocean.SetActive(false);
        var rivers = GameObject.Find("Rivers_DEM");
        if (rivers != null) rivers.SetActive(false);
        var terrain = GameObject.Find("BlitarTerrain");
        if (terrain != null) terrain.SetActive(false);
        Debug.Log("ISOLATE: ocean + rivers + terrain hidden (v4)");
    }
}
