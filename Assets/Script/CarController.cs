using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(Rigidbody))]
public class CarController : MonoBehaviour
{
    public enum DrivetrainType { FWD, RWD, AWD }

    [Header("Drivetrain")]
    [Tooltip("FWD = front wheels driven, RWD = rear wheels driven, AWD = all four (2002 Acura RSX Type-S is FWD)")]
    public DrivetrainType drivetrain = DrivetrainType.FWD;

    [Header("Wheels (order: FL, FR, RL, RR)")]
    public Transform[] wheels = new Transform[4];
    public float wheelRadius = 0.3f;

    [Header("Wheel visuals (optional - auto-uses each wheel's first child)")]
    public Transform[] wheelVisuals = new Transform[4];

    [Header("Handling style")]
    [Tooltip("1 = Arcade, 0 = Simulation (the previous behaviour). Values in between blend the two.")]
    [Range(0f, 1f)] public float arcade = 1f;
    public float arcadeGripBoost = 1.35f;        // extra cornering grip (acceleration and braking are unchanged)
    public float arcadeMaxLateralAccel = 11f;    // m/s^2 the steering is limited to (about 1.1 g)
    public float arcadeMinSteer = 2.5f;          // smallest steering lock at very high speed (degrees)
    public float arcadeSteerSpeed = 8f;          // how quickly the steering reacts
    public float arcadeYawAssist = 5f;           // how strongly the car is helped to rotate the way you steer
    public float arcadeDownforce = 1.5f;         // extra grip at high speed

    [Header("Suspension")]
    public float restLength = 0.35f;
    public float springStrength = 30000f;   // N per meter of compression
    public float damper = 2500f;            // N per m/s

    [Header("Tires")]
    public float frontGrip = 0.9f;          // friction coefficient (about 1.0 = 1g)
    public float rearGrip = 1.0f;           // a bit higher than front = mild understeer
    // Grip drops as the tire slides. X = slip (0..1), Y = grip multiplier.
    public AnimationCurve gripCurve = AnimationCurve.Linear(0f, 1f, 1f, 0.55f);
    [Range(0.3f, 1f)]
    public float tractionShare = 0.8f;      // max share of tire grip that drive/brake may use

    [Header("Engine")]
    public float idleRPM = 900f;
    public float launchRPM = 4000f;         // clutch slip: engine revs here when pulling away
    public float upshiftRPM = 7900f;        // auto upshift point at full throttle (K20A2 pulls to 8000)
    public float downshiftRPM = 3500f;
    public float redlineRPM = 8100f;        // HUD turns red
    public float maxRPM = 8600f;            // rev limiter
    public AnimationCurve torqueCurve = MakeTorqueCurve();   // X = rpm, Y = Nm
    public float engineBrakeTorque = 60f;   // Nm, slows the car when you lift off
    public float driveEfficiency = 0.85f;

    [Header("Gearbox")]
    public bool automatic = true;           // press M in play mode to switch
    public float[] gearRatios = { 3.27f, 1.88f, 1.33f, 1.07f, 0.85f, 0.66f };   // 2002 RSX Type-S 6MT
    public float reverseRatio = 3.2f;
    public float finalDrive = 4.77f;
    public float shiftTime = 0.2f;          // seconds with no power while shifting

    [Header("Brakes & resistance")]
    public float brakeForce = 15000f;       // total N across all 4 wheels
    public float handbrakeForce = 18000f;   // total N across the rear wheels
    [Range(0.1f, 1f)] public float arcadeHandbrakeForce = 0.35f;
    [Range(0.1f, 1f)] public float arcadeHandbrakeGrip = 0.78f;
    [Range(0.1f, 1f)] public float simulationHandbrakeGrip = 0.35f;
    public float rollingResistance = 3f;    // per wheel
    public float airDrag = 0.4f;

    [Header("Steering (Simulation values)")]
    public float topSpeed = 55f;            // m/s, used to reduce steering at speed
    public float steerAngleLowSpeed = 32f;  // degrees at standstill
    public float steerAngleHighSpeed = 12f;  // degrees at top speed
    public float steerSpeed = 4f;           // how fast the input eases toward the key press

    // ---- state ----
    Rigidbody rb;
    float throttleInput, steerTarget, steerInput, handbrakeInput;
    bool shiftUpRequest, shiftDownRequest;
    bool resetRequest, flipRequest;

    int currentGear = 1;                    // -1 = reverse, 1..N = forward
    float shiftTimer;
    float rpm, displayRpm;
    float fSpeed;                           // speed along the car's forward axis (m/s)
    float driveForcePerWheel;               // signed, rear wheels
    float wheelbase = 2.6f;

    Vector3 startPos;
    Quaternion startRot;

    // wheel visuals
    Vector3[] basePos;
    Quaternion[] baseRot;
    float[] spinAngle, spinRate, suspLen;

    static AnimationCurve MakeTorqueCurve()
    {
        // K20A2 2.0L i-VTEC: ~194 Nm at 7000 rpm, 200 hp at 8000 rpm.
        var c = new AnimationCurve(
            new Keyframe(0f, 90f),
            new Keyframe(1000f, 140f),
            new Keyframe(2000f, 168f),
            new Keyframe(3500f, 180f),
            new Keyframe(5000f, 190f),
            new Keyframe(7000f, 194f),   // peak torque
            new Keyframe(8000f, 185f),
            new Keyframe(8600f, 150f));
        for (int i = 0; i < c.length; i++) c.SmoothTangents(i, 0f);
        return c;
    }

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        rb.centerOfMass = new Vector3(0f, -0.35f, 0f);  // low center of mass = stable

        startPos = transform.position;                  // R puts the car back here
        startRot = transform.rotation;

        if (wheels.Length >= 3 && wheels[0] != null && wheels[2] != null)
            wheelbase = Mathf.Max(0.5f, Mathf.Abs(wheels[0].localPosition.z - wheels[2].localPosition.z));

        int n = wheels.Length;
        basePos = new Vector3[n];
        baseRot = new Quaternion[n];
        spinAngle = new float[n];
        spinRate = new float[n];
        suspLen = new float[n];

        if (wheelVisuals == null || wheelVisuals.Length != n) wheelVisuals = new Transform[n];
        for (int i = 0; i < n; i++)
        {
            if (wheelVisuals[i] == null && wheels[i] != null && wheels[i].childCount > 0)
                wheelVisuals[i] = wheels[i].GetChild(0);
            if (wheelVisuals[i] != null)
            {
                basePos[i] = wheelVisuals[i].localPosition;
                baseRot[i] = wheelVisuals[i].localRotation;
            }
            suspLen[i] = restLength;
        }
    }

    float TotalRatio(int gear)
    {
        return gear < 0 ? -reverseRatio * finalDrive : gearRatios[gear - 1] * finalDrive;
    }

    void Update()
    {
        float t = 0f, s = 0f;
        float hb = 0f;

        var kb = Keyboard.current;
        if (kb != null)
        {
            t += (kb.wKey.isPressed || kb.upArrowKey.isPressed ? 1f : 0f)
               - (kb.sKey.isPressed || kb.downArrowKey.isPressed ? 1f : 0f);
            s += (kb.dKey.isPressed || kb.rightArrowKey.isPressed ? 1f : 0f)
               - (kb.aKey.isPressed || kb.leftArrowKey.isPressed ? 1f : 0f);
            if (kb.spaceKey.isPressed) hb = 1f;

            if (kb.eKey.wasPressedThisFrame) shiftUpRequest = true;
            if (kb.qKey.wasPressedThisFrame) shiftDownRequest = true;
            if (kb.mKey.wasPressedThisFrame) automatic = !automatic;
            if (kb.hKey.wasPressedThisFrame) arcade = arcade >= 0.5f ? 0f : 1f; // Toggle Handling Mode with H key
            if (kb.rKey.wasPressedThisFrame) resetRequest = true;   // back to the start line
            if (kb.tKey.wasPressedThisFrame) flipRequest = true;    // flip upright where you are
        }

        var pad = Gamepad.current;
        if (pad != null)
        {
            t += pad.rightTrigger.ReadValue() - pad.leftTrigger.ReadValue();
            s += pad.leftStick.x.ReadValue();
            if (pad.buttonEast.isPressed) hb = 1f;
            if (pad.rightShoulder.wasPressedThisFrame) shiftUpRequest = true;
            if (pad.leftShoulder.wasPressedThisFrame) shiftDownRequest = true;
            if (pad.selectButton.wasPressedThisFrame) resetRequest = true;
            if (pad.buttonNorth.wasPressedThisFrame) flipRequest = true;
        }

        // ---- Kontrol sentuh (MobileControls) ----
        // Tombol REM sama seperti tombol S: mengerem saat melaju, dan jadi mundur saat berhenti.
        if (MobileControls.Active)
        {
            t += MobileControls.Throttle - MobileControls.Brake;
            s += MobileControls.Steer;
            hb = Mathf.Max(hb, MobileControls.Handbrake);

            if (MobileControls.ConsumeShiftUp()) shiftUpRequest = true;
            if (MobileControls.ConsumeShiftDown()) shiftDownRequest = true;
            if (MobileControls.ConsumeReset()) resetRequest = true;
            if (MobileControls.ConsumeFlip()) flipRequest = true;
            if (MobileControls.ConsumeToggleAuto()) automatic = !automatic;
        }
        MobileControls.AutomaticDisplay = automatic;   // supaya label tombol AUTO/MANUAL sesuai

        throttleInput = Mathf.Clamp(t, -1f, 1f);
        steerTarget = Mathf.Clamp(s, -1f, 1f);
        handbrakeInput = Mathf.Clamp01(hb);

        float rate = Mathf.Lerp(steerSpeed, arcadeSteerSpeed, arcade);
        if (Mathf.Abs(steerTarget) < 0.01f) rate *= 1.5f;           // wheel returns to center faster
        steerInput = Mathf.MoveTowards(steerInput, steerTarget, rate * Time.deltaTime);
    }

    // ------------------------------------------------------------------
    //  Reset
    // ------------------------------------------------------------------
    void TeleportTo(Vector3 pos, Quaternion rot)
    {
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.position = pos;
        rb.rotation = rot;
        transform.SetPositionAndRotation(pos, rot);
        Physics.SyncTransforms();

        currentGear = 1;
        shiftTimer = 0f;
        steerInput = 0f;
        for (int i = 0; i < spinRate.Length; i++) spinRate[i] = 0f;
    }

    // ------------------------------------------------------------------
    //  Gearbox
    // ------------------------------------------------------------------
    void Shift(int dir)
    {
        int target = currentGear + dir;

        if (currentGear == 1 && dir < 0) target = Mathf.Abs(fSpeed) < 1f ? -1 : 1;  // reverse only when almost stopped
        else if (currentGear == -1 && dir > 0) target = 1;
        else if (currentGear == -1 && dir < 0) return;

        if (target == currentGear || target == 0 || target > gearRatios.Length) return;

        // manual mode: refuse a downshift that would over-rev the engine
        if (!automatic && dir < 0 && currentGear > 0 && target > 0 &&
            rpm * TotalRatio(target) / TotalRatio(currentGear) > maxRPM) return;

        currentGear = target;
        shiftTimer = shiftTime;
    }

    void HandleGears()
    {
        float absThrottle = Mathf.Abs(throttleInput);

        if (automatic)
        {
            // Pindah ke gigi Mundur / Maju saat hampir berhenti
            if (currentGear > 0 && throttleInput < -0.01f && fSpeed < 1f) currentGear = -1;
            else if (currentGear < 0 && throttleInput > 0.01f && fSpeed > -1f) currentGear = 1;
            else if (currentGear > 0 && shiftTimer <= 0f)
            {
                // UPSHIFT: saat menginjak gas maju
                float up = Mathf.Lerp(3500f, upshiftRPM, absThrottle);
                if (throttleInput > 0.1f && rpm > up && currentGear < gearRatios.Length)
                {
                    Shift(+1);
                }
                // DOWNSHIFT SAAT PENGEREMAN / BRAKING:
                // Jika sedang mengerem dari kecepatan tinggi, gearbox akan agresif turun gigi
                // secara berurutan (6 -> 5 -> 4 -> ...) selama RPM gigi bawah tidak melebihi batas aman.
                else if (throttleInput < -0.05f && fSpeed > 3f && currentGear > 1)
                {
                    float nextGearRpm = rpm * TotalRatio(currentGear - 1) / TotalRatio(currentGear);
                    // Turun gigi jika RPM di gigi bawah masih aman di bawah redline
                    if (nextGearRpm < upshiftRPM)
                    {
                        Shift(-1);
                    }
                }
                // DOWNSHIFT NORMAL (saat meluncur / coasting tanpa rem penuh)
                else if (rpm < downshiftRPM && currentGear > 1)
                {
                    Shift(-1);
                }
            }
        }
        else if (shiftTimer <= 0f)
        {
            if (shiftUpRequest) Shift(+1);
            else if (shiftDownRequest) Shift(-1);
        }

        shiftUpRequest = false;
        shiftDownRequest = false;
    }

    // ------------------------------------------------------------------
    //  Engine -> wheel force
    // ------------------------------------------------------------------
    void UpdatePowertrain()
    {
        // Engine speed follows wheel speed through the gears.
        float wheelRpm = Mathf.Abs(fSpeed) / wheelRadius * 9.5493f;    // m/s -> revolutions per minute
        rpm = Mathf.Max(idleRPM, wheelRpm * Mathf.Abs(TotalRatio(currentGear)));

        // Clutch slip when pulling away, so the engine can rev up in 1st/reverse.
        if (Mathf.Abs(currentGear) == 1 && Mathf.Abs(throttleInput) > 0.01f)
            rpm = Mathf.Max(rpm, Mathf.Lerp(idleRPM, launchRPM, Mathf.Abs(throttleInput)));

        bool driveDemand = (currentGear > 0 && throttleInput > 0.01f) ||
                           (currentGear < 0 && throttleInput < -0.01f);
        bool powerCut = shiftTimer > 0f || rpm >= maxRPM;   // shifting, or hitting the rev limiter

        float totalForce = 0f;
        if (driveDemand)
        {
            if (!powerCut)
            {
                float torque = torqueCurve.Evaluate(rpm) * Mathf.Abs(throttleInput);
                totalForce = torque * TotalRatio(currentGear) * driveEfficiency / wheelRadius;
            }
        }
        else if (Mathf.Abs(fSpeed) > 0.5f)
        {
            // Lifting off: engine braking, stronger at high rpm and in low gears.
            totalForce = -Mathf.Sign(fSpeed) * engineBrakeTorque * Mathf.Clamp01(rpm / maxRPM)
                         * Mathf.Abs(TotalRatio(currentGear)) * driveEfficiency / wheelRadius;
        }

        driveForcePerWheel = totalForce / (drivetrain == DrivetrainType.AWD ? 4f : 2f);   // split over the driven wheels
    }

    // ------------------------------------------------------------------
    //  Physics
    // ------------------------------------------------------------------
    void FixedUpdate()
    {
        if (resetRequest)
        {
            resetRequest = false;
            flipRequest = false;
            TeleportTo(startPos, startRot);
            return;
        }
        if (flipRequest)
        {
            flipRequest = false;
            float yaw = transform.eulerAngles.y;
            TeleportTo(transform.position + Vector3.up * 1.5f, Quaternion.Euler(0f, yaw, 0f));
            return;
        }

        fSpeed = Vector3.Dot(rb.linearVelocity, transform.forward);
        float absSpeed = Mathf.Abs(fSpeed);
        float speedPct = Mathf.Clamp01(absSpeed / topSpeed);

        // ---- steering angle ----
        // Simulation: full lock at standstill, small lock at top speed.
        float simAngle = Mathf.Lerp(steerAngleLowSpeed, steerAngleHighSpeed, speedPct);
        // Arcade: limit the lock to what the tires can actually use at this speed (about 1.5x the
        // angle needed for max cornering grip). Pressing full left/right never scrubs the front tires.
        float gripAngle = Mathf.Rad2Deg * Mathf.Atan(arcadeMaxLateralAccel * wheelbase / Mathf.Max(fSpeed * fSpeed, 1f)) * 1.5f;
        float arcadeAngle = Mathf.Clamp(gripAngle, arcadeMinSteer, steerAngleLowSpeed);
        float steerAngle = Mathf.Lerp(simAngle, arcadeAngle, arcade) * steerInput;

        float lateralBoost = Mathf.Lerp(1f, arcadeGripBoost, arcade);
        rb.angularDamping = Mathf.Lerp(0.5f, 1.0f, arcade);

        shiftTimer -= Time.fixedDeltaTime;
        HandleGears();
        UpdatePowertrain();

        // Air drag grows with the square of speed. Downforce adds tire load (= grip) at speed.
        float speed = rb.linearVelocity.magnitude;
        rb.AddForce(-rb.linearVelocity * (speed * airDrag));
        rb.AddForce(-transform.up * (speed * speed * arcadeDownforce * arcade));

        int groundedCount = 0;

        for (int i = 0; i < wheels.Length; i++)
        {
            Transform w = wheels[i];
            bool front = i < 2;
            // Which wheels receive engine power depends on the drivetrain layout.
            bool driven = drivetrain == DrivetrainType.FWD ? front
                        : drivetrain == DrivetrainType.RWD ? !front
                        : true;   // AWD

            // Reset every wheel each step, so stray rotations in the editor can't cause a sideways pull.
            w.localRotation = Quaternion.Euler(0f, front ? steerAngle : 0f, 0f);

            // Ray starts inside the body collider, so it only detects the ground below.
            if (!Physics.Raycast(w.position, -transform.up, out RaycastHit hit, restLength + wheelRadius))
            {
                suspLen[i] = restLength;
                spinRate[i] *= 0.98f;
                continue;
            }
            groundedCount++;

            Vector3 up = transform.up;
            Vector3 fwd = w.forward;
            Vector3 right = w.right;
            Vector3 vel = rb.GetPointVelocity(w.position);

            // ---------- Suspension (spring + damper) ----------
            float compression = (restLength + wheelRadius) - hit.distance;
            float springVel = Vector3.Dot(vel, up);
            float suspensionForce = Mathf.Max(0f, compression * springStrength - springVel * damper);
            rb.AddForceAtPosition(up * suspensionForce, w.position);
            suspLen[i] = Mathf.Max(0f, hit.distance - wheelRadius);

            // ---------- Tire grip (limited by how hard the wheel is pressed down) ----------
            float latVel = Vector3.Dot(vel, right);
            float fwdVel = Vector3.Dot(vel, fwd);
            spinRate[i] = fwdVel / wheelRadius * Mathf.Rad2Deg;

            float slip = Mathf.Abs(latVel) / (Mathf.Abs(fwdVel) + 1f);
            float slipGrip = gripCurve.Evaluate(Mathf.Clamp01(slip));
            slipGrip = Mathf.Lerp(slipGrip, 1f, arcade * 0.5f);              // arcade: grip fades less when sliding
            float handbrakeGrip = Mathf.Lerp(simulationHandbrakeGrip, arcadeHandbrakeGrip, arcade);
            float rearHandbrakeGrip = front ? 1f : Mathf.Lerp(1f, handbrakeGrip, handbrakeInput);
            float modeHandbrakeForce = handbrakeForce * Mathf.Lerp(1f, arcadeHandbrakeForce, arcade);
            float mu = (front ? frontGrip : rearGrip) * slipGrip;
            float fullFriction = mu * suspensionForce;   // more load = more grip (weight transfer!)

            // ---------- Longitudinal force: brake, drive, or coast ----------
            float longForce;
            bool braking = throttleInput * fSpeed < -1f;  // pressing the opposite way to travel

            if (!front && handbrakeInput > 0f)
                longForce = -Mathf.Clamp(fwdVel, -1f, 1f) * modeHandbrakeForce * handbrakeInput / 2f;
            else if (braking)
                longForce = -Mathf.Clamp(fwdVel, -1f, 1f) * brakeForce / 4f;
            else if (driven)
                longForce = driveForcePerWheel - fwdVel * rollingResistance;
            else
                longForce = -fwdVel * rollingResistance;

            float longCap = fullFriction * (!front && handbrakeInput > 0f ? 1f : tractionShare);
            longForce = Mathf.Clamp(longForce, -longCap, longCap);

            // ---------- Lateral force: whatever grip is left after drive/brake ----------
            // Arcade raises only the cornering grip, so acceleration and braking keep their feel.
            float usage = fullFriction > 0.01f ? Mathf.Abs(longForce) / fullFriction : 0f;
            float latLimit = fullFriction * lateralBoost * rearHandbrakeGrip
                           * Mathf.Sqrt(Mathf.Max(0f, 1f - usage * usage));
            float wantedLat = -latVel * (rb.mass / 4f) / Time.fixedDeltaTime;
            float latForce = Mathf.Clamp(wantedLat, -latLimit, latLimit);

            rb.AddForceAtPosition(fwd * longForce + right * latForce, w.position);
        }

        // ---------- Arcade yaw assist ----------
        // Helps the car rotate at the rate your steering asks for (and calms spins when you steer straight).
        if (arcade > 0.001f && groundedCount >= 3)
        {
            float desiredYaw = fSpeed * Mathf.Tan(steerAngle * Mathf.Deg2Rad) / wheelbase;
            float limit = arcadeMaxLateralAccel / Mathf.Max(absSpeed, 1f);
            desiredYaw = Mathf.Clamp(desiredYaw, -limit, limit);
            float yawRate = Vector3.Dot(rb.angularVelocity, transform.up);
            float fade = Mathf.Clamp01(absSpeed / 3f);                       // no assist when almost stopped
            float handbrakeAssist = Mathf.Lerp(1f, 0.3f, handbrakeInput);
            rb.AddTorque(transform.up * ((desiredYaw - yawRate) * arcadeYawAssist * arcade * fade * handbrakeAssist),
                         ForceMode.Acceleration);
        }
    }

    // ------------------------------------------------------------------
    //  Visuals
    // ------------------------------------------------------------------
    void LateUpdate()
    {
        displayRpm = Mathf.Lerp(displayRpm, rpm, 12f * Time.deltaTime);

        for (int i = 0; i < wheels.Length; i++)
        {
            Transform v = wheelVisuals[i];
            if (v == null) continue;

            spinAngle[i] = Mathf.Repeat(spinAngle[i] + spinRate[i] * Time.deltaTime, 360f);
            v.localPosition = new Vector3(basePos[i].x, -suspLen[i], basePos[i].z);
            v.localRotation = Quaternion.Euler(spinAngle[i], 0f, 0f) * baseRot[i];
        }
    }

    void OnGUI()
    {
        if (rb == null) return;

        // Skala HUD supaya terbaca di layar HP beresolusi tinggi
        float sc = Mathf.Max(1f, Screen.height / 720f);
        GUI.matrix = Matrix4x4.Scale(new Vector3(sc, sc, 1f));

        var style = new GUIStyle(GUI.skin.label) { fontSize = 28 };
        var small = new GUIStyle(GUI.skin.label) { fontSize = 18 };
        var buttonStyle = new GUIStyle(GUI.skin.button) { fontSize = 16 };

        string gear = currentGear < 0 ? "R" : currentGear.ToString();
        string mode = automatic ? "AUTO" : "MANUAL";
        string style2 = arcade >= 0.5f ? "ARCADE" : "SIM";

        GUI.Label(new Rect(20, 20, 700, 45),
            $"{rb.linearVelocity.magnitude * 3.6f:0} km/h    Gear {gear}    {displayRpm:0} rpm", style);

        // Interactive GUI Button to switch handling mode
        string targetMode = arcade >= 0.5f ? "Simulation" : "Arcade";
        if (GUI.Button(new Rect(20, 65, 170, 32), $"Mode: {targetMode}", buttonStyle))
        {
            arcade = arcade >= 0.5f ? 0f : 1f;
        }

        GUI.Label(new Rect(200, 60, 400, 45), $"{mode}   {style2}   {drivetrain}", style);

        float pct = Mathf.Clamp01(displayRpm / maxRPM);
        GUI.color = displayRpm > redlineRPM ? Color.red : Color.white;
        GUI.DrawTexture(new Rect(20, 110, 420f * pct, 16f), Texture2D.whiteTexture);
        GUI.color = Color.white;

        if (!MobileControls.Active)
            GUI.Label(new Rect(20, 135, 900, 30), "R reset    T flip    M auto/manual    H arcade/sim    Q/E shift    Space handbrake", small);
    }

    void OnDrawGizmosSelected()
    {
        if (wheels == null) return;
        Gizmos.color = Color.yellow;
        foreach (var w in wheels)
        {
            if (w == null) continue;
            Gizmos.DrawLine(w.position, w.position - transform.up * (restLength + wheelRadius));
        }
    }
}
