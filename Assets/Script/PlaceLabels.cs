using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public class PlaceLabels : MonoBehaviour
{
    public Transform placesRoot;         // leave empty: finds "Places" by itself
    public float heightAbove = 30f;      // anchor height above the place
    public float maxDistance = 3000f;    // hidden (faded out) beyond this
    public float minDistance = 20f;      // hidden when you are right at it
    public int fontSize = 28;
    public Color color = Color.white;
    public bool show = true;             // untick during Play to hide all labels

    struct Item { public Transform anchor; public RectTransform rt; public Text text; }
    readonly List<Item> items = new List<Item>();

    void Start()
    {
        if (!placesRoot)
        {
            var found = GameObject.Find("Places");
            if (found) placesRoot = found.transform;
        }
        if (!placesRoot) { Debug.LogWarning("PlaceLabels: 'Places' not found"); return; }

        var cgo = new GameObject("PlaceLabelsCanvas");
        cgo.transform.SetParent(transform, false);
        var canvas = cgo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = -10;                         // behind your buttons
        var scaler = cgo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;

        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        foreach (Transform p in placesRoot)
        {
            var go = new GameObject(p.name, typeof(RectTransform));
            go.transform.SetParent(cgo.transform, false);

            var t = go.AddComponent<Text>();
            t.font = font;
            t.text = p.name;
            t.fontSize = fontSize;
            t.fontStyle = FontStyle.Bold;
            t.alignment = TextAnchor.LowerCenter;
            t.color = color;
            t.raycastTarget = false;                       // never blocks your touch buttons
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;

            var outline = go.AddComponent<Outline>();
            outline.effectColor = Color.black;
            outline.effectDistance = new Vector2(2f, -2f);

            var rt = t.rectTransform;
            rt.sizeDelta = new Vector2(400f, 50f);
            rt.pivot = new Vector2(0.5f, 0f);

            items.Add(new Item { anchor = p, rt = rt, text = t });
        }
    }

    // The camera that is actually showing on screen (highest depth among enabled cameras)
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

    void LateUpdate()
    {
        var cam = PickCamera();
        foreach (var it in items)
        {
            if (!cam || !show) { it.text.enabled = false; continue; }

            Vector3 wp = it.anchor.position + Vector3.up * heightAbove;
            Vector3 sp = cam.WorldToScreenPoint(wp);
            float d = Vector3.Distance(cam.transform.position, wp);

            bool visible = sp.z > 0f && d < maxDistance && d > minDistance;
            it.text.enabled = visible;
            if (!visible) continue;

            it.rt.position = new Vector3(sp.x, sp.y, 0f);

            Color c = color;
            c.a = Mathf.Clamp01((maxDistance - d) / (maxDistance * 0.4f));   // fade with distance
            it.text.color = c;
        }
    }
}