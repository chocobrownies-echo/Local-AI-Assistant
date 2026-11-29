// Adds an "Open in Road Maker" button to every RoadPath inspector.
using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(RoadPath))]
public class RoadPathEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        EditorGUILayout.Space(6f);
        if (GUILayout.Button("Open in Road Maker", GUILayout.Height(26f)))
            RoadMakerWindow.OpenRoad((RoadPath)target);
    }
}
