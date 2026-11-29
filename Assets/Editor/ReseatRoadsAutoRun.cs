// One-shot helper so automation can trigger the road reseat without clicking
// the menu. Runs RoadTerrainFixer.ReseatAll when Temp/reseat_roads.flag exists,
// then deletes the flag. Mirrors BlitarRayaV03AutoRun.
using System.IO;
using UnityEditor;

[InitializeOnLoad]
public static class ReseatRoadsAutoRun
{
    const string Flag = "Temp/reseat_roads.flag";

    static ReseatRoadsAutoRun()
    {
        EditorApplication.delayCall += TryRun;
    }

    static void TryRun()
    {
        if (!File.Exists(Flag)) return;
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            EditorApplication.isPlaying = false;
            EditorApplication.delayCall += TryRun;
            return;
        }
        if (EditorApplication.isCompiling || EditorApplication.isUpdating)
        {
            EditorApplication.delayCall += TryRun;
            return;
        }

        File.Delete(Flag);
        RoadTerrainFixer.ReseatAll();
    }
}
