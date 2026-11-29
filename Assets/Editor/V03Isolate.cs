// Temporary isolation helper: hides Ocean after play starts so a screenshot can
// confirm whether the large blue surface is the sea plane or the river mesh.
using System.IO;
using UnityEditor;
using UnityEngine;

[InitializeOnLoad]
public static class V03Isolate
{
    const string Flag = "Temp/v03_hide_ocean.flag";
    static double start;
    static bool waiting;

    static V03Isolate()
    {
        if (!File.Exists(Flag)) return;
        File.Delete(Flag);
        EditorApplication.playModeStateChanged += OnPlay;
        EditorApplication.delayCall += () => EditorApplication.isPlaying = true;
    }

    static void OnPlay(PlayModeStateChange c)
    {
        if (c == PlayModeStateChange.EnteredPlayMode)
        {
            start = Time.realtimeSinceStartup;
            waiting = true;
            EditorApplication.update += Tick;
        }
    }

    static void Tick()
    {
        if (!waiting || Time.realtimeSinceStartup - start < 4f) return;
        waiting = false;
        EditorApplication.update -= Tick;
        var ocean = GameObject.Find("Ocean");
        if (ocean != null) ocean.SetActive(false);
        Debug.Log("ISOLATE: Ocean hidden");
    }
}
