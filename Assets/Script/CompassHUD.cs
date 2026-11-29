using UnityEngine;
using UnityEngine.UI;

public class CompassHUD : MonoBehaviour
{
    public enum Source { ActiveCamera, Car }
    public Source source = Source.ActiveCamera;   // what the compass follows
    public Transform car;                         // only needed if Source = Car

    public Vector2 offset = new Vector2(0f, -130f); // from top-center (move it if it overlaps your HUD)
    public float width = 700f;                      // strip width
    public float visibleDegrees = 150f;             // how many degrees fit in the strip
    public int fontSize = 30;
    public Color color = Color.white;

    static readonly string[] Names = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
    const int TickStep = 15;

    Text[] ticks;
    Text readout;
    Font font;

    void Start()
    {
        var cgo = new GameObject("CompassCanvas");
        cgo.transform.SetParent(transform, false);
        var canvas = cgo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = -9;                          // behind your buttons
        var scaler = cgo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;

        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        // strip root, anchored to top-center
        var rootGO = new GameObject("Compass", typeof(RectTransform));
        rootGO.transform.SetParent(cgo.transform, false);
        var strip = rootGO.GetComponent<RectTransform>();
        strip.anchorMin = strip.anchorMax = new Vector2(0.5f, 1f);
        strip.pivot = new Vector2(0.5f, 1f);
        strip.sizeDelta = new Vector2(width, 50f);
        strip.anchoredPosition = offset;

        NewImage("Background", strip, new Color(0f, 0f, 0f, 0.35f), new Vector2(width + 40f, 50f));

        ticks = new Text[360 / TickStep];
        for (int i = 0; i < ticks.Length; i++)
        {
            int ang = i * TickStep;
            bool cardinal = ang % 45 == 0;
            ticks[i] = NewText(cardinal ? Names[ang / 45] : "|", strip,
                               cardinal ? fontSize : Mathf.RoundToInt(fontSize * 0.6f), cardinal);
        }

        // center pointer
        NewImage("Pointer", strip, new Color(1f, 0.85f, 0.1f, 1f), new Vector2(4f, 56f));

        // readout under the strip
        readout = NewText("", strip, fontSize, true);
        readout.rectTransform.anchoredPosition = new Vector2(0f, -50f);
        var ol = readout.gameObject.AddComponent<Outline>();
        ol.effectColor = Color.black;
        ol.effectDistance = new Vector2(2f, -2f);
    }

    Image NewImage(string n, Transform parent, Color c, Vector2 size)
    {
        var go = new GameObject(n, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var img = go.GetComponent<Image>();
        img.color = c;
        img.raycastTarget = false;
        img.rectTransform.sizeDelta = size;
        return img;
    }

    Text NewText(string s, Transform parent, int size, bool bold)
    {
        var go = new GameObject("t", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<Text>();
        t.font = font;
        t.text = s;
        t.fontSize = size;
        t.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
        t.alignment = TextAnchor.MiddleCenter;
        t.color = color;
        t.raycastTarget = false;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.rectTransform.sizeDelta = new Vector2(80f, 50f);
        return t;
    }

    Camera PickCamera()
    {
        Camera best = null;
        foreach (var c in Camera.allCameras)
        {
            if (c.targetTexture != null) continue;
            if (best == null || c.depth > best.depth) best = c;
        }
        return best;
    }

    // 0 = north (+Z), 90 = east (+X)
    bool TryGetHeading(out float h)
    {
        h = 0f;
        Vector3 f;
        if (source == Source.Car && car) f = car.forward;
        else
        {
            var cam = PickCamera();
            if (!cam) return false;
            f = cam.transform.forward;
            if (Mathf.Abs(f.y) > 0.95f) f = cam.transform.up;   // looking straight down
        }
        f.y = 0f;
        if (f.sqrMagnitude < 0.0001f) return false;
        h = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        if (h < 0f) h += 360f;
        return true;
    }

    void LateUpdate()
    {
        if (ticks == null || !TryGetHeading(out float heading)) return;

        float half = visibleDegrees * 0.5f;
        for (int i = 0; i < ticks.Length; i++)
        {
            float delta = Mathf.DeltaAngle(heading, i * TickStep);   // + = to the right
            float ad = Mathf.Abs(delta);
            bool vis = ad <= half;
            ticks[i].enabled = vis;
            if (!vis) continue;

            ticks[i].rectTransform.anchoredPosition = new Vector2(delta / visibleDegrees * width, 0f);
            Color c = color;
            c.a = 1f - Mathf.Pow(ad / half, 3f);                       // fade near the edges
            ticks[i].color = c;
        }

        int deg = Mathf.RoundToInt(heading) % 360;
        readout.text = Names[Mathf.RoundToInt(heading / 45f) % 8] + "  " + deg.ToString("000") + "°";
    }
}