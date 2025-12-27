using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(Rigidbody))]
public class KartController : MonoBehaviour
{
    [Header("Config Asset")]
    [SerializeField] private KartConfig defaultConfig;

    [Header("Wheel Transforms")]
    [SerializeField] private Transform frontLeftWheel;
    [SerializeField] private Transform frontRightWheel;
    [SerializeField] private Transform rearLeftWheel;
    [SerializeField] private Transform rearRightWheel;

    [Header("Engine Link")]
    [SerializeField] private KartEngine engine;
    [SerializeField] private KartAero aero;
    [SerializeField] private CarSuspension suspension;

    [Header("Input")]
    [SerializeField] private InputActionAsset playerInput;

    // Internal parameters
    private Rigidbody rb;
    private float gravity = 9.81f;
    private float mass;
    private float frontAxisShare = 0.5f;

    private float frictionCoeff;
    private float frontStiffness;
    private float rearStiffness;
    private float rollResist;
    private float maxSteer;
    private float gearRatio;
    private float wheelRadius;
    private float drivetrainEff = 0.9f;

    // States
    private float throttleInput;
    private float steerInput;
    private bool isHandbrake;
    private InputAction moveAction;
    private InputAction brakeAction;

    private float flNormal, frNormal, rlNormal, rrNormal;
    private Quaternion flInitRot, frInitRot;

    // Telemetry
    private float telemetryRearFxSum;
    private float telemetryFrontFySum;
    private float telemetryFLSlip, telemetryFRSlip, telemetryRLSlip, telemetryRRSlip;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();

        var map = playerInput.FindActionMap("Kart");
        moveAction = map.FindAction("Move");
        brakeAction = map.FindAction("Brake");

        if (frontLeftWheel) flInitRot = frontLeftWheel.localRotation;
        if (frontRightWheel) frInitRot = frontRightWheel.localRotation;

        if (defaultConfig != null) ApplyKartConfig(defaultConfig);
        else Debug.LogError("Assign a KartConfig asset!");
    }

    public void ApplyKartConfig(KartConfig config)
    {
        rb.mass = config.mass;
        mass = config.mass;
        frictionCoeff = config.frictionCoefficient;
        frontStiffness = config.frontLateralStiffness;
        rearStiffness = config.rearLateralStiffness;
        rollResist = config.rollingResistance;
        maxSteer = config.maxSteerAngle;
        gearRatio = config.gearRatio;
        wheelRadius = config.wheelRadius;

        if (engine != null) engine.ApplyConfig(config);

        ComputeStaticWheelLoad();
    }

    private void ComputeStaticWheelLoad()
    {
        float totalWeight = mass * gravity;
        float frontWeight = totalWeight * frontAxisShare;
        float rearWeight = totalWeight * (1f - frontAxisShare);

        flNormal = frontWeight * 0.5f;
        frNormal = frontWeight * 0.5f;
        rlNormal = rearWeight * 0.5f;
        rrNormal = rearWeight * 0.5f;
    }

    private void OnEnable()
    {
        playerInput.Enable();
        if (moveAction != null) moveAction.Enable();
        if (brakeAction != null) brakeAction.Enable();
    }

    private void OnDisable() => playerInput.Disable();

    private void Update()
    {
        Vector2 move = moveAction.ReadValue<Vector2>();
        steerInput = Mathf.Clamp(move.x, -1f, 1f);
        throttleInput = Mathf.Clamp(move.y, -1f, 1f);
        isHandbrake = brakeAction != null && brakeAction.IsPressed();

        RotateFrontWheels();
    }

    private void RotateFrontWheels()
    {
        float angle = maxSteer * steerInput;
        Quaternion rot = Quaternion.Euler(0, angle, 0);
        if (frontLeftWheel) frontLeftWheel.localRotation = flInitRot * rot;
        if (frontRightWheel) frontRightWheel.localRotation = frInitRot * rot;
    }

    private void FixedUpdate()
    {
        telemetryRearFxSum = 0f;
        telemetryFrontFySum = 0f;

        float speed = Vector3.Dot(rb.linearVelocity, transform.forward);

        // Engine
        float engineInput = Mathf.Abs(throttleInput);
        float torque = engine.Simulate(engineInput, speed, Time.fixedDeltaTime);

        // Total force
        float totalDriveForce = (torque * gearRatio * drivetrainEff) / wheelRadius;

        // Direction (forward/backward)
        float direction = throttleInput >= 0 ? 1f : -1f;

        // Force per wheel
        float forcePerRearWheel = (totalDriveForce * direction) * 0.5f;

        // Calls
        ApplyWheelForce(frontLeftWheel, flNormal, isSteer: true, driveForce: 0f, stiffness: frontStiffness, ref telemetryFLSlip);
        ApplyWheelForce(frontRightWheel, frNormal, isSteer: true, driveForce: 0f, stiffness: frontStiffness, ref telemetryFRSlip);

        ApplyWheelForce(rearLeftWheel, rlNormal, isSteer: false, driveForce: forcePerRearWheel, stiffness: rearStiffness, ref telemetryRLSlip);
        ApplyWheelForce(rearRightWheel, rrNormal, isSteer: false, driveForce: forcePerRearWheel, stiffness: rearStiffness, ref telemetryRRSlip);
    }

    void ApplyWheelForce(Transform wheel, float N, bool isSteer, float driveForce, float stiffness, ref float outSlip)
    {
        if (!wheel) return;

        Vector3 wPos = wheel.position;
        Vector3 wFwd = wheel.forward;
        Vector3 wRight = wheel.right;
        Vector3 vel = rb.GetPointVelocity(wPos);

        float vLong = Vector3.Dot(vel, wFwd);
        float vLat = Vector3.Dot(vel, wRight);

        outSlip = vLat;

        float Fx = 0f;
        float Fy = 0f;

        if (driveForce > 0 && vLong > 25f)
            Fx += 0;
        else
            Fx += driveForce;

        Fx -= rollResist * vLong;

        float currentStiffness = stiffness;
        if (!isSteer && isHandbrake)
        {
            currentStiffness = 0f; // Ca = 0
            Fx *= 0.5f;
        }

        Fy = -currentStiffness * vLat;

        float limit = frictionCoeff * N;
        float len = Mathf.Sqrt(Fx * Fx + Fy * Fy);
        if (len > limit && len > 0.001f)
        {
            float scale = limit / len;
            Fx *= scale;
            Fy *= scale;
        }

        if (!isSteer) telemetryRearFxSum += Fx;
        else telemetryFrontFySum += Fy;

        Vector3 finalForce = wFwd * Fx + wRight * Fy;
        rb.AddForceAtPosition(finalForce, wPos, ForceMode.Force);
    }

    private GUIStyle labelStyle, valueStyle, headerStyle, sectionStyle;
    private bool guiInit = false;
    private Texture2D bgTexture;

    private void InitGui()
    {
        bgTexture = new Texture2D(1, 1);
        bgTexture.SetPixel(0, 0, new Color(0, 0, 0, 0.75f));
        bgTexture.Apply();

        headerStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 16,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter
        };
        headerStyle.normal.textColor = Color.white;

        sectionStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold,
            margin = new RectOffset(0, 0, 10, 2)
        };
        sectionStyle.normal.textColor = new Color(1f, 0.8f, 0.2f);

        labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 12 };
        labelStyle.normal.textColor = new Color(0.8f, 0.8f, 0.8f);

        valueStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleRight
        };
        valueStyle.normal.textColor = Color.cyan;

        guiInit = true;
    }

    private void OnGUI()
    {
        if (!guiInit) InitGui();

        // Draw background
        Rect panelRect = new Rect(20, 20, 260, 850);
        GUI.DrawTexture(panelRect, bgTexture);

        GUILayout.BeginArea(new Rect(panelRect.x + 10, panelRect.y + 10, panelRect.width - 20, panelRect.height - 20));

        // -- ENGINE --
        GUILayout.Label("ENGINE & SPEED", sectionStyle);
        float vKmh = rb.linearVelocity.magnitude * 3.6f;
        DrawDataRow("Speed", $"{vKmh:F1} km/h");
        DrawDataRow("RPM", $"{engine.CurrentRpm:F0}");
        DrawDataRow("Torque", $"{engine.CurrentTorque:F1} Nm");

        // -- INPUT --
        GUILayout.Label("INPUTS", sectionStyle);
        DrawDataRow("Throttle", $"{throttleInput:F2}");
        DrawDataRow("Steer", $"{steerInput:F2}");
        DrawDataRow("Handbrake", isHandbrake ? "ON" : "OFF", isHandbrake ? Color.red : Color.gray);

        // -- FORCES --
        GUILayout.Label("AXLE FORCES", sectionStyle);
        DrawDataRow("Rear Long.", $"{telemetryRearFxSum:F0} N");
        DrawDataRow("Front Lat.", $"{telemetryFrontFySum:F0} N");

        // -- SLIP --
        GUILayout.Label("TIRE SLIP", sectionStyle);
        DrawSlipRow("Front (L | R)", telemetryFLSlip, telemetryFRSlip);
        DrawSlipRow("Rear (L | R)", telemetryRLSlip, telemetryRRSlip);

        GUILayout.Label("2. AERODYNAMICS", sectionStyle);
        if (aero)
        {
            DrawDataRow("Drag Force", $"{aero.CurrentDrag:F0} N");
            DrawDataRow("Downforce", $"{aero.CurrentDownforce:F0} N");
            DrawDataRow("Wing Angle", $"{aero.CurrentWingAngle:F1} deg");

            Color drsColor = aero.IsDRSOpen ? Color.green : Color.gray;
            DrawDataRow("DRS Status", aero.IsDRSOpen ? "OPEN" : "CLOSED", drsColor);
        }
        else GUILayout.Label("No KartAero script!");

        // --- 4. SUSPENSION FORCES ---
        GUILayout.Label("3. SUSPENSION FORCES (N)", sectionStyle);
        if (suspension)
        {
            DrawDataRow("FL Force", $"{suspension.ForceFL:F0}");
            DrawDataRow("FR Force", $"{suspension.ForceFR:F0}");
            DrawDataRow("RL Force", $"{suspension.ForceRL:F0}");
            DrawDataRow("RR Force", $"{suspension.ForceRR:F0}");

            // --- 5. GROUND CLEARANCE ---
            GUILayout.Label("4. GROUND CLEARANCE (m)", sectionStyle);
            DrawDataRow("FL Dist", $"{suspension.HitDistFL:F3}");
            DrawDataRow("FR Dist", $"{suspension.HitDistFR:F3}");

            // --- 6. SPRING COMPRESSION ---
            GUILayout.Label("5. COMPRESSION (m)", sectionStyle);
            DrawDataRow("FL Comp", $"{suspension.CompressionFL:F3}");
            DrawDataRow("FR Comp", $"{suspension.CompressionFR:F3}");
        }
        else GUILayout.Label("No CarSuspension script!");

        GUILayout.EndArea();
    }

    private void DrawDataRow(string label, string value, Color? overrideColor = null)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, labelStyle);

        GUIStyle currentStyle = valueStyle;
        if (overrideColor.HasValue)
        {
            currentStyle = new GUIStyle(valueStyle);
            currentStyle.normal.textColor = overrideColor.Value;
        }

        GUILayout.Label(value, currentStyle);
        GUILayout.EndHorizontal();
    }

    private void DrawSlipRow(string label, float slipL, float slipR)
    {
        GUILayout.Label(label, labelStyle);
        GUILayout.BeginHorizontal();

        // Left
        var styleL = new GUIStyle(valueStyle);
        styleL.alignment = TextAnchor.MiddleLeft;
        styleL.normal.textColor = Mathf.Abs(slipL) > 2f ? Color.red : Color.cyan;
        GUILayout.Label($"{slipL:F2}", styleL, GUILayout.Width(60));

        GUILayout.FlexibleSpace();

        // Right
        var styleR = new GUIStyle(valueStyle);
        styleR.normal.textColor = Mathf.Abs(slipR) > 2f ? Color.red : Color.cyan;
        GUILayout.Label($"{slipR:F2}", styleR, GUILayout.Width(60));

        GUILayout.EndHorizontal();
    }
}