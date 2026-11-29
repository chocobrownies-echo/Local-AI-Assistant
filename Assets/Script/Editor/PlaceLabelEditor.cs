using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Generates editable, 3D TextMeshPro labels for each direct child of Places.
/// Labels are parented to Marker when present, otherwise to the Place itself.
/// </summary>
public static class PlaceLabelEditor
{
    private const string RootName = "Places";
    private const string MarkerName = "Marker";
    private const string LabelSuffix = " (Editor Place Label)";

    [MenuItem("Tools/EastJavaRacing/Generate Place Labels (Scene)")]
    private static void GenerateLabels()
    {
        GameObject rootObject = GameObject.Find(RootName);
        if (rootObject == null)
        {
            Debug.LogWarning("PlaceLabelEditor: Could not find an active scene object named 'Places'.");
            return;
        }

        int created = 0;
        int updated = 0;
        for (int i = 0; i < rootObject.transform.childCount; i++)
        {
            Transform place = rootObject.transform.GetChild(i);
            Transform anchor = place.Find(MarkerName);
            if (anchor == null)
                anchor = place;

            string labelName = place.name + LabelSuffix;
            Transform existing = anchor.Find(labelName);
            TextMeshPro label;
            if (existing != null)
            {
                label = existing.GetComponent<TextMeshPro>();
                if (label == null)
                    label = Undo.AddComponent<TextMeshPro>(existing.gameObject);
                updated++;
            }
            else
            {
                GameObject labelObject = new GameObject(labelName, typeof(TextMeshPro));
                Undo.RegisterCreatedObjectUndo(labelObject, "Generate Place Label");
                labelObject.transform.SetParent(anchor, false);
                label = labelObject.GetComponent<TextMeshPro>();
                created++;
            }

            label.text = place.name;
            label.fontSize = 5f;
            label.alignment = TextAlignmentOptions.Center;
            label.color = Color.white;
            label.outlineWidth = 0.15f;
            label.outlineColor = Color.black;
            label.transform.localPosition = new Vector3(0f, 30f, 0f);
            // 3D TMP text lies in its local XY plane; rotate it upward so it
            // is readable from the map's top view.
            label.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
            label.transform.localScale = Vector3.one;
            EditorUtility.SetDirty(label);
        }

        EditorSceneManager.MarkSceneDirty(rootObject.scene);
        Debug.Log("PlaceLabelEditor: created " + created + " and updated " + updated +
                  " label(s). Labels are children of Marker when available.", rootObject);
    }
}
