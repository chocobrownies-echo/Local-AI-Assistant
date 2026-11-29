using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
#endif

/// <summary>
/// Pengganti FollowCamera dengan 4 posisi kamera:
/// 1 = Jauh (default, gaya FollowCamera), 2 = Dekat, 3 = Atas (hood terlihat), 4 = Hood.
/// Tempel di Main Camera, lalu NONAKTIFKAN script FollowCamera lama.
/// Ganti kamera: tombol C (siklus), tombol 1-4 (langsung), atau tombol KAMERA di layar.
/// </summary>
[RequireComponent(typeof(Camera))]
public class CameraSwitcher : MonoBehaviour
{
    [System.Serializable]
    public class CamPreset
    {
        public string name = "Kamera";
        [Tooltip("true = menempel kaku di mobil (ikut miring/goyang body). false = kamera mengejar dari belakang dengan halus.")]
        public bool rigid;
        [Tooltip("Posisi kamera relatif terhadap mobil (X kanan, Y atas, Z depan).")]
        public Vector3 offset;
        [Tooltip("Hanya mode mengejar: titik yang dilihat kamera, relatif terhadap mobil.")]
        public Vector3 lookAtOffset = new Vector3(0, 1f, 4f);
        [Tooltip("Hanya mode kaku: kemiringan kamera ke bawah (derajat).")]
        public float pitch;
        public float fov = 65f;
        [Tooltip("Mode mengejar: kecepatan kamera mengikuti posisi. Makin besar makin kaku.")]
        public float posSmooth = 8f;
        [Tooltip("Kecepatan kamera mengikuti arah mobil. Makin besar makin kaku.")]
        public float rotSmooth = 6f;
    }

    [Header("Target")]
    public Transform target;              // dikosongkan = dicari otomatis dari CarController

    [Header("Pengaturan")]
    public int startIndex = 0;            // 0 = Jauh
    public float transitionTime = 0.35f;  // lama perpindahan halus antar kamera
    public bool showButton = true;        // tombol KAMERA di layar
    public bool showButtonInEditor = true;

    [Header("Posisi kamera (atur sesuai ukuran mobil Anda)")]
    public CamPreset[] presets =
    {
        new CamPreset { name = "Jauh",
            rigid = false, offset = new Vector3(0, 3.2f, -8.0f), lookAtOffset = new Vector3(0, 1.0f, 4f),
            fov = 65f, posSmooth = 8f, rotSmooth = 6f },

        new CamPreset { name = "Dekat",
            rigid = false, offset = new Vector3(0, 1.9f, -4.8f), lookAtOffset = new Vector3(0, 0.9f, 3f),
            fov = 70f, posSmooth = 12f, rotSmooth = 8f },

        new CamPreset { name = "Atas (lihat hood)",
            rigid = true, offset = new Vector3(0, 1.45f, -0.6f), pitch = 6f,
            fov = 75f, rotSmooth = 20f },

        new CamPreset { name = "Hood",
            rigid = true, offset = new Vector3(0, 0.95f, 1.4f), pitch = 2f,
            fov = 80f, rotSmooth = 20f },
    };

    Camera cam;
    int index;
    float smoothYaw;
    Vector3 smoothPos;
    Quaternion smoothRot;

    // transisi
    float transT = 1f;
    Vector3 fromPos; Quaternion fromRot; float fromFov;

    // toast nama kamera
    float toastUntil;
    GUIStyle toastStyle;
    Text buttonLabel;

    void Start()
    {
        cam = GetComponent<Camera>();

        if (target == null)
        {
            var car = FindAnyObjectByType<CarController>();
            if (car != null) target = car.transform;
        }
        if (target == null)
        {
            Debug.LogWarning("CameraSwitcher: Target belum diisi dan CarController tidak ditemukan.");
            enabled = false;
            return;
        }
        if (presets == null || presets.Length == 0) { enabled = false; return; }

        smoothYaw = target.eulerAngles.y;
        smoothPos = transform.position;
        smoothRot = transform.rotation;

        if (showButton && (Application.isMobilePlatform || showButtonInEditor)) BuildButton();

        SetMode(Mathf.Clamp(startIndex, 0, presets.Length - 1), true);
    }

    // ---------- Ganti kamera ----------
    public void NextCamera() { SetMode((index + 1) % presets.Length, false); }

    public void SetMode(int i, bool instant)
    {
        index = i;
        smoothPos = transform.position;
        smoothRot = transform.rotation;
        fromPos = transform.position;
        fromRot = transform.rotation;
        fromFov = cam.fieldOfView;
        transT = instant ? 1f : 0f;

        if (instant) cam.fieldOfView = presets[index].fov;
        else toastUntil = Time.unscaledTime + 1.5f;
        if (buttonLabel != null) buttonLabel.text = "KAMERA " + (index + 1);
    }

    void ReadInput()
    {
#if ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        if (kb == null) return;
        if (kb.cKey.wasPressedThisFrame) NextCamera();
        if (kb.digit1Key.wasPressedThisFrame && presets.Length > 0) SetMode(0, false);
        if (kb.digit2Key.wasPressedThisFrame && presets.Length > 1) SetMode(1, false);
        if (kb.digit3Key.wasPressedThisFrame && presets.Length > 2) SetMode(2, false);
        if (kb.digit4Key.wasPressedThisFrame && presets.Length > 3) SetMode(3, false);
#else
        if (Input.GetKeyDown(KeyCode.C)) NextCamera();
        if (Input.GetKeyDown(KeyCode.Alpha1) && presets.Length > 0) SetMode(0, false);
        if (Input.GetKeyDown(KeyCode.Alpha2) && presets.Length > 1) SetMode(1, false);
        if (Input.GetKeyDown(KeyCode.Alpha3) && presets.Length > 2) SetMode(2, false);
        if (Input.GetKeyDown(KeyCode.Alpha4) && presets.Length > 3) SetMode(3, false);
#endif
    }

    // ---------- Gerakan kamera ----------
    void LateUpdate()
    {
        if (target == null) return;
        ReadInput();

        var p = presets[index];
        float dt = Time.deltaTime;

        // arah (yaw) mobil yang dihaluskan, dipakai kamera mode mengejar
        smoothYaw = Mathf.LerpAngle(smoothYaw, target.eulerAngles.y, 1f - Mathf.Exp(-p.rotSmooth * dt));

        Vector3 desPos;
        Quaternion desRot;

        if (p.rigid)
        {
            // menempel di mobil (hood / atas) — rotation only, TANPA scale,
            // supaya offset tetap dalam meter dunia walau root mobil berskala besar
            desPos = target.position + target.rotation * p.offset;
            Quaternion raw = target.rotation * Quaternion.Euler(p.pitch, 0f, 0f);
            smoothRot = Quaternion.Slerp(smoothRot, raw, 1f - Exp(p.rotSmooth, dt));
            desRot = smoothRot;
        }
        else
        {
            // mengejar dari belakang (jauh / dekat)
            Quaternion yawRot = Quaternion.Euler(0f, smoothYaw, 0f);
            Vector3 wanted = target.position + yawRot * p.offset;
            smoothPos = Vector3.Lerp(smoothPos, wanted, 1f - Exp(p.posSmooth, dt));
            desPos = smoothPos;
            Vector3 lookPoint = target.position + yawRot * p.lookAtOffset;
            Vector3 dir = lookPoint - desPos;
            desRot = dir.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(dir, Vector3.up) : transform.rotation;
        }

        // perpindahan halus saat ganti kamera
        float fov = p.fov;
        if (transT < 1f)
        {
            transT += dt / Mathf.Max(transitionTime, 0.01f);
            float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(transT));
            desPos = Vector3.Lerp(fromPos, desPos, k);
            desRot = Quaternion.Slerp(fromRot, desRot, k);
            fov = Mathf.Lerp(fromFov, p.fov, k);
        }

        transform.SetPositionAndRotation(desPos, desRot);
        cam.fieldOfView = fov;
    }

    static float Exp(float speed, float dt) { return Mathf.Exp(-speed * dt); }

    // ---------- UI ----------
    void BuildButton()
    {
        if (FindAnyObjectByType<EventSystem>() == null)
        {
            var es = new GameObject("EventSystem");
            es.AddComponent<EventSystem>();
#if ENABLE_INPUT_SYSTEM
            var module = es.AddComponent<InputSystemUIInputModule>();
            module.AssignDefaultActions();
#else
            es.AddComponent<StandaloneInputModule>();
#endif
        }

        var canvasGo = new GameObject("CameraSwitcherCanvas");
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;
        canvasGo.AddComponent<GraphicRaycaster>();

        var go = new GameObject("KameraButton");
        go.transform.SetParent(canvasGo.transform, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = new Vector2(1, 1);   // kanan atas, di kiri tombol RESET
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = new Vector2(-370, -90);
        rt.sizeDelta = new Vector2(220, 90);
        var img = go.AddComponent<Image>();
        img.color = new Color(0.2f, 0.6f, 0.7f, 0.65f);
        var btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        btn.onClick.AddListener(NextCamera);

        var tgo = new GameObject("Label");
        tgo.transform.SetParent(go.transform, false);
        var trt = tgo.AddComponent<RectTransform>();
        trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one;
        trt.offsetMin = trt.offsetMax = Vector2.zero;
        buttonLabel = tgo.AddComponent<Text>();
        buttonLabel.text = "KAMERA";
        buttonLabel.alignment = TextAnchor.MiddleCenter;
        buttonLabel.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        buttonLabel.fontSize = 36;
        buttonLabel.color = Color.white;
        buttonLabel.raycastTarget = false;
    }

    void OnGUI()
    {
        if (Time.unscaledTime > toastUntil || presets == null) return;
        if (toastStyle == null)
        {
            toastStyle = new GUIStyle(GUI.skin.label) { fontSize = 40, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            toastStyle.normal.textColor = Color.white;
        }
        float sc = Mathf.Max(1f, Screen.height / 720f);
        GUI.matrix = Matrix4x4.Scale(new Vector3(sc, sc, 1f));
        GUI.Label(new Rect(Screen.width / sc / 2f - 400, 120, 800, 70), presets[index].name, toastStyle);
    }
}
