using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
#endif

/// <summary>
/// Kontrol sentuh untuk Android: gas, rem, kemudi (tilt / tombol), reset, ganti gigi.
/// Semua UI dibuat otomatis lewat kode, jadi cukup tempel script ini di 1 GameObject kosong.
/// Juga menampilkan FPS di pojok kiri atas.
/// </summary>
public class MobileControls : MonoBehaviour
{
    // ===== Nilai yang dibaca CarController =====
    public static bool Active;            // true kalau kontrol sentuh sedang dipakai
    public static float Throttle;         // 0..1
    public static float Brake;            // 0..1
    public static float Handbrake;        // 0..1
    public static float Steer;            // -1..1

    static bool shiftUp, shiftDown, resetCar;
    public static bool ConsumeShiftUp()   { bool v = shiftUp;   shiftUp = false;   return v; }
    public static bool ConsumeShiftDown() { bool v = shiftDown; shiftDown = false; return v; }
    public static bool ConsumeReset()     { bool v = resetCar;  resetCar = false;  return v; }

    static bool flip, toggleAuto;
    public static bool AutomaticDisplay = true;   // diisi CarController supaya label tombol sesuai
    public static bool ConsumeFlip()       { bool v = flip;       flip = false;       return v; }
    public static bool ConsumeToggleAuto() { bool v = toggleAuto; toggleAuto = false; return v; }

    // ===== Pengaturan =====
    [Header("Umum")]
    public bool showInEditor = true;      // true = UI juga muncul di laptop untuk dites pakai mouse
    public int targetFps = 60;            // coba 120 nanti kalau 60 sudah stabil

    [Header("Kemudi")]
    public bool useTilt = false;          // false = tombol kiri/kanan, true = miringkan HP
    public float tiltRange = 0.4f;        // makin kecil makin sensitif
    public float tiltDeadzone = 0.04f;
    public float buttonSteerSpeed = 4f;   // kecepatan setir kembali/berbelok saat tombol ditekan

    HoldButton gas, brake, handbrake, left, right;
    Text tiltLabel, transLabel;
    float steerSmoothed;

    // FPS
    float fpsTimer, fpsMin = 999f, fpsShown;
    int fpsFrames;
    GUIStyle fpsStyle;

    void Awake()
    {
        Active = Application.isMobilePlatform || showInEditor;
        Application.targetFrameRate = targetFps;
        QualitySettings.vSyncCount = 0;
        Screen.sleepTimeout = SleepTimeout.NeverSleep;
        Screen.orientation = ScreenOrientation.LandscapeLeft;

        if (!Active) return;
        EnsureEventSystem();
        BuildUI();
#if ENABLE_INPUT_SYSTEM
        if (Accelerometer.current != null) InputSystem.EnableDevice(Accelerometer.current);
#endif
    }

    // ---------- UI ----------
    void EnsureEventSystem()
    {
        if (FindAnyObjectByType<EventSystem>() != null) return;
        var go = new GameObject("EventSystem");
        go.AddComponent<EventSystem>();
#if ENABLE_INPUT_SYSTEM
        var module = go.AddComponent<InputSystemUIInputModule>();
        module.AssignDefaultActions();
#else
        go.AddComponent<StandaloneInputModule>();
#endif
    }

    void BuildUI()
    {
        var canvasGo = new GameObject("MobileControlsCanvas");
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;
        canvasGo.AddComponent<GraphicRaycaster>();

        // Pedal kanan bawah
        gas   = MakeButton(canvas.transform, "GAS",  new Vector2(1, 0), new Vector2(-170, 190), new Vector2(240, 320), new Color(0.2f, 0.75f, 0.3f, 0.55f));
        brake = MakeButton(canvas.transform, "REM",  new Vector2(1, 0), new Vector2(-440, 150), new Vector2(220, 220), new Color(0.85f, 0.25f, 0.2f, 0.55f));
        handbrake = MakeButton(canvas.transform, "HANDBRAKE", new Vector2(1, 0), new Vector2(-440, 325), new Vector2(220, 100), new Color(0.95f, 0.55f, 0.15f, 0.65f));

        // Kemudi kiri bawah
        left  = MakeButton(canvas.transform, "<",    new Vector2(0, 0), new Vector2(170, 170), new Vector2(240, 240), new Color(0.3f, 0.5f, 0.9f, 0.55f));
        right = MakeButton(canvas.transform, ">",    new Vector2(0, 0), new Vector2(440, 170), new Vector2(240, 240), new Color(0.3f, 0.5f, 0.9f, 0.55f));

        // Tombol aksi kecil
        var up   = MakeButton(canvas.transform, "GIGI +", new Vector2(1, 0), new Vector2(-170, 450), new Vector2(200, 100), new Color(0.9f, 0.7f, 0.1f, 0.6f));
        var down = MakeButton(canvas.transform, "GIGI -", new Vector2(1, 0), new Vector2(-170, 560), new Vector2(200, 100), new Color(0.9f, 0.7f, 0.1f, 0.6f));
        var rst  = MakeButton(canvas.transform, "RESET",  new Vector2(0, 0.5f), new Vector2(130, 55), new Vector2(200, 90), new Color(0.7f, 0.7f, 0.7f, 0.6f));
        var mode = MakeButton(canvas.transform, "MODE: TOMBOL", new Vector2(0.5f, 1), new Vector2(0, -90), new Vector2(340, 90), new Color(0.3f, 0.3f, 0.3f, 0.6f));
        tiltLabel = mode.label;

        var trans   = MakeButton(canvas.transform, "AUTO",  new Vector2(1, 0), new Vector2(-170, 670), new Vector2(220, 100), new Color(0.9f, 0.7f, 0.1f, 0.6f));
        var flipBtn = MakeButton(canvas.transform, "BALIK", new Vector2(0, 0.5f), new Vector2(130, -55), new Vector2(200, 90), new Color(0.7f, 0.7f, 0.7f, 0.6f));
        transLabel = trans.label;
        trans.onPress   = () => toggleAuto = true;
        flipBtn.onPress = () => flip = true;

        up.onPress   = () => shiftUp = true;
        down.onPress = () => shiftDown = true;
        rst.onPress  = () => resetCar = true;
        mode.onPress = () => { useTilt = !useTilt; RefreshModeLabel(); };
        RefreshModeLabel();
    }

    void RefreshModeLabel()
    {
        if (tiltLabel != null) tiltLabel.text = useTilt ? "MODE: TILT" : "MODE: TOMBOL";
        left.gameObject.SetActive(!useTilt);
        right.gameObject.SetActive(!useTilt);
    }

    HoldButton MakeButton(Transform parent, string text, Vector2 anchor, Vector2 pos, Vector2 size, Color color)
    {
        var go = new GameObject(text);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        var img = go.AddComponent<Image>();
        img.color = color;

        var tgo = new GameObject("Label");
        tgo.transform.SetParent(go.transform, false);
        var trt = tgo.AddComponent<RectTransform>();
        trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one;
        trt.offsetMin = trt.offsetMax = Vector2.zero;
        var t = tgo.AddComponent<Text>();
        t.text = text;
        t.alignment = TextAnchor.MiddleCenter;
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.fontSize = 44;
        t.color = Color.white;
        t.raycastTarget = false;
        t.resizeTextForBestFit = true;
        t.resizeTextMinSize = 18;
        t.resizeTextMaxSize = 44;

        var hb = go.AddComponent<HoldButton>();
        hb.label = t;
        return hb;
    }

    // Tombol yang bisa ditahan (multi-touch jalan karena tiap tombol punya handler sendiri)
    public class HoldButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
    {
        public bool held;
        public System.Action onPress;
        public Text label;
        public void OnPointerDown(PointerEventData e) { held = true; onPress?.Invoke(); }
        public void OnPointerUp(PointerEventData e)   { held = false; }
        void OnDisable() { held = false; }
    }

    // ---------- Update ----------
    void Update()
    {
        UpdateFps();
        if (transLabel != null) transLabel.text = AutomaticDisplay ? "AUTO" : "MANUAL";
        if (!Active || gas == null) return;

        Throttle = gas.held ? 1f : 0f;
        Brake = brake.held ? 1f : 0f;
        Handbrake = handbrake.held ? 1f : 0f;

        float target = 0f;
        if (useTilt)
        {
            float tilt = ReadTilt();
            if (Mathf.Abs(tilt) < tiltDeadzone) tilt = 0f;
            target = Mathf.Clamp(tilt / tiltRange, -1f, 1f);
            steerSmoothed = Mathf.MoveTowards(steerSmoothed, target, 8f * Time.unscaledDeltaTime);
        }
        else
        {
            if (left.held)  target -= 1f;
            if (right.held) target += 1f;
            steerSmoothed = Mathf.MoveTowards(steerSmoothed, target, buttonSteerSpeed * Time.unscaledDeltaTime);
        }
        Steer = steerSmoothed;
    }

    float ReadTilt()
    {
        // Mode landscape: miring kiri/kanan terbaca di sumbu Y akselerometer.
        // Kalau arah terbalik di HP Anda, ubah tanda minus.
#if ENABLE_INPUT_SYSTEM
        if (Accelerometer.current != null) return -Accelerometer.current.acceleration.ReadValue().y;
        return 0f;
#else
        return -Input.acceleration.y;
#endif
    }

    // ---------- FPS ----------
    void UpdateFps()
    {
        fpsTimer += Time.unscaledDeltaTime;
        fpsFrames++;
        float inst = 1f / Mathf.Max(Time.unscaledDeltaTime, 0.0001f);
        if (inst < fpsMin) fpsMin = inst;
        if (fpsTimer >= 0.5f)
        {
            fpsShown = fpsFrames / fpsTimer;
            fpsTimer = 0f; fpsFrames = 0;
        }
    }

    void LateUpdate() { if (fpsTimer == 0f) fpsMin = 999f; }

    void OnGUI()
    {
        float sc = Mathf.Max(1f, Screen.height / 720f);       // skala supaya teks terbaca di layar HP
        GUI.matrix = Matrix4x4.Scale(new Vector3(sc, sc, 1f));
        if (fpsStyle == null)
        {
            fpsStyle = new GUIStyle(GUI.skin.label) { fontSize = 36, fontStyle = FontStyle.Bold };
            fpsStyle.normal.textColor = Color.yellow;
        }
        GUI.Label(new Rect(20, 170, 600, 60), $"FPS {fpsShown:0}  (terendah {fpsMin:0})", fpsStyle);
    }
}
