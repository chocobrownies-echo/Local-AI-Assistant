using UnityEngine;
using UnityEditor;

public class JunctionDetector : EditorWindow
{
    public float angleThreshold = 60f; // Degrees - Adjusted to 60

    [MenuItem("Tools/Junction Detector")]
    public static void ShowWindow()
    {
        GetWindow<JunctionDetector>("Junction Detector");
    }

    void OnGUI()
    {
        GUILayout.Label("Junction Detector", EditorStyles.boldLabel);
        angleThreshold = EditorGUILayout.FloatField("Angle Threshold (Degrees)", angleThreshold);
    }

    void Update()
    {
        // This is a simplified example.  It needs to be integrated with your road system.
        //  This code assumes you have a way to access road segments and their angles.
        RoadSegment[] roadSegments = FindObjectsOfType<RoadSegment>(); // Replace with your actual road segment class

        foreach (RoadSegment segment in roadSegments)
        {
            // Check for junctions (simplified - needs refinement)
            if (IsJunction(segment))
            {
                Debug.DrawLine(segment.startPoint, segment.endPoint, Color.red); // Highlight the junction
            }
        }
    }

    bool IsJunction(RoadSegment segment)
    {
        // Implement your logic here to determine if a junction exists.
        // This is a placeholder - you'll need to adapt it to your road setup.
        // For example, you might check the angle between consecutive road segments.

        float angle = CalculateAngle(segment.startPoint, segment.endPoint);
        return Mathf.Abs(angle) > angleThreshold;
    }

    float CalculateAngle(Vector3 a, Vector3 b)
    {
        return Mathf.Atan2(b.y - a.y, b.x - a.x) * Mathf.Rad2Deg;
    }
}

// Example RoadSegment class (adapt to your actual road segment class)
public class RoadSegment : MonoBehaviour
{
    public Vector3 startPoint;
    public Vector3 endPoint;
}