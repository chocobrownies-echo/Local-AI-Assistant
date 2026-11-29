using UnityEngine;

// Top-down minimap for the Blitar Raya map. Draws a baked hillshade/DEM image
// with a live player marker. No scene setup needed beyond adding this component
// to a camera: it loads Resources/blitar_minimap.png and finds the "Car" object.
public class Minimap : MonoBehaviour
{
    public float widthFraction = 0.20f;
    public float mapWidthMeters = 13000f;
    public float mapHeightMeters = 16000f;
    public bool show = true;

    Texture2D map;
    Transform player;
    GUIStyle labelStyle;

    void Start()
    {
        map = Resources.Load<Texture2D>("blitar_minimap");
        var car = GameObject.Find("Car"); // Attempt backward compatibility
        if (car == null)
        {
            var controller = FindAnyObjectByType<CarController>();
            if (controller != null)
            {
                player = controller.transform;
            }
            else
            {
                Debug.LogWarning("Minimap: Could not find 'Car' or any GameObject with CarController component for player marker.");
            }
        }
        else
        {
            player = car.transform;
        }
    }

    void OnGUI()
    {
        if (!show || map == null) return;

        float w = Mathf.Clamp(Screen.height * widthFraction, 130f, 300f);
        float h = w * (mapHeightMeters / mapWidthMeters);
        float margin = 14f;
        Rect r = new Rect(Screen.width - w - margin, margin, w, h);

        // Panel + border
        GUI.color = new Color(0f, 0f, 0f, 0.45f);
        GUI.DrawTexture(new Rect(r.x - 4f, r.y - 4f, r.width + 8f, r.height + 8f),
                        Texture2D.whiteTexture);
        GUI.color = Color.white;
        GUI.DrawTexture(r, map, ScaleMode.StretchToFill);

        if (labelStyle == null)
        {
            labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
            };
        }
        labelStyle.fontSize = Mathf.Max(10, Mathf.RoundToInt(w * 0.085f));
        labelStyle.normal.textColor = new Color(1f, 1f, 1f, 0.95f);

        // North arrow + title
        GUI.Label(new Rect(r.x, r.y - labelStyle.fontSize - 2f, r.width, labelStyle.fontSize + 4f), "N", labelStyle);
        GUI.Label(new Rect(r.x, r.y + r.height - 2f, r.width, labelStyle.fontSize + 4f), "BLITAR RAYA", labelStyle);

        // Live player dot
        if (player != null)
        {
            float px = Mathf.Clamp01(player.position.x / mapWidthMeters);
            float pz = Mathf.Clamp01(player.position.z / mapHeightMeters);
            float cx = r.x + px * r.width;
            float cy = r.y + (1f - pz) * r.height;

            GUI.color = new Color(1f, 0.82f, 0.1f, 1f);
            GUI.DrawTexture(new Rect(cx - 4f, cy - 4f, 8f, 8f), Texture2D.whiteTexture);
            GUI.color = Color.white;
        }
    }
}
