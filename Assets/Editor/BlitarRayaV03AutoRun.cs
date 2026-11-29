// One-shot helper used to build V03 from automation without clicking the menu.
// It only runs when Temp/v03_build.flag exists, and deletes the flag first.
using System.IO;
using UnityEditor;

[InitializeOnLoad]
public static class BlitarRayaV03AutoRun
{
    const string Flag = "Temp/v03_build.flag";

    static BlitarRayaV03AutoRun()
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
        BlitarRayaV03Builder.Build(false);
    }
}
