using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

public class PlaneController : NetworkBehaviour
{
    [SerializeField] Rigidbody rb;

    [Header("Forward speed")]
    [SerializeField] Vector3 speed = new Vector3(10f, 0f, 0f);
    [SerializeField] Vector3 topSpeed = new Vector3(20f, 0f, 0f);
    [SerializeField, Min(0f)] float throttleAcceleration = 10f;
    [SerializeField, Min(0f)] float brakeAcceleration = 15f;
    [SerializeField, Min(0f)] float horizontalAcceleration = 100f;

    [Header("Steering")]
    [SerializeField, Min(0f)] float turnSpeedDegreesPerSecond = 120f;
    [SerializeField, Min(0f)] float pitchSpeedDegreesPerSecond = 60f;
    [SerializeField, Range(0f, 85f)] float maximumPitchDegrees = 45f;
    [SerializeField, Range(0f, 80f)] float maximumBankDegrees = 35f;
    [SerializeField, Min(0f)] float bankResponseDegreesPerSecond = 120f;

    [Header("Altitude")]
    [SerializeField, Min(0f)] float verticalAcceleration = 12f;
    [SerializeField, Min(0f)] float maximumVerticalSpeed = 12f;

    const byte Climb = 1, Dive = 2, Left = 4, Right = 8, Boost = 16, Brake = 32;
    internal const int Racing = -1;

    readonly NetworkVariable<int> result = new(Racing);
    RacingGameManager racingGameManager;
    RaceCourse course;
    AudioSource engine;
    Quaternion startingRotation;
    float yawDegrees;
    float pitchDegrees;
    float bankDegrees;
    float verticalVelocity;
    float forwardSpeed;
    byte input;
    byte lastSentInput;
    bool engineRunning;

    internal Vector3 Position => rb.position;
    internal bool IsRacing => course != null && result.Value == Racing;

    void Awake()
    {
        if (rb == null)
            rb = GetComponent<Rigidbody>();
        engine = GetComponent<AudioSource>();
    }

    public override void OnNetworkSpawn()
    {
        racingGameManager = RacingGameManager.Active;
        startingRotation = rb.rotation;
        forwardSpeed = Mathf.Max(0f, speed.x);
        input = lastSentInput = 0;
        if (IsOwner)
        {
            racingGameManager.SetLocalPlane(this);
            result.OnValueChanged += OnResultChanged;
            if (result.Value != Racing)
                racingGameManager.ShowResult(this, result.Value);
        }
    }

    public override void OnNetworkDespawn()
    {
        result.OnValueChanged -= OnResultChanged;
        if (racingGameManager != null)
            racingGameManager.RemoveLocalPlane(this);
        if (engine != null)
            engine.Stop();
        engineRunning = false;
        course = null;
    }

    internal void EnterRace(RaceCourse activeCourse) => course = activeCourse;

    internal void SetResult(int score)
    {
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.constraints = RigidbodyConstraints.FreezeAll;
        GetComponent<BoxCollider>().enabled = false;
        result.Value = score;
    }

    void OnResultChanged(int _, int score) => racingGameManager.ShowResult(this, score);

    void Update()
    {
        if (!IsSpawned)
            return;

        bool flying = racingGameManager.IsRaceStarted && result.Value == Racing;
        if (engine != null && flying != engineRunning)
        {
            engineRunning = flying;
            if (flying)
                engine.Play();
            else
                engine.Stop();
        }

        if (!IsOwner || !flying)
            return;

        byte controls = 0;
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            if (keyboard.wKey.isPressed) controls |= Climb;
            if (keyboard.sKey.isPressed) controls |= Dive;
            if (keyboard.aKey.isPressed) controls |= Left;
            if (keyboard.dKey.isPressed) controls |= Right;
            if (keyboard.spaceKey.isPressed) controls |= Boost;
            if (keyboard.bKey.isPressed) controls |= Brake;
        }

        if (controls == lastSentInput)
            return;
        lastSentInput = controls;
        if (IsServer)
            input = controls;
        else
            SetControlInputRpc(controls);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    void SetControlInputRpc(byte controls)
    {
        if (IsRacing)
            input = controls;
    }

    void FixedUpdate()
    {
        if (!IsSpawned || !IsServer || !IsRacing || !racingGameManager.IsRaceStarted)
            return;

        float dt = Time.fixedDeltaTime;
        int pitchInput = ((input & Climb) != 0 ? 1 : 0) - ((input & Dive) != 0 ? 1 : 0);
        int turnInput = ((input & Right) != 0 ? 1 : 0) - ((input & Left) != 0 ? 1 : 0);
        yawDegrees = Mathf.Repeat(yawDegrees + turnInput * turnSpeedDegreesPerSecond * dt, 360f);
        pitchDegrees = Mathf.Clamp(pitchDegrees + pitchInput * pitchSpeedDegreesPerSecond * dt,
            -maximumPitchDegrees, maximumPitchDegrees);
        bankDegrees = Mathf.MoveTowards(bankDegrees, -turnInput * maximumBankDegrees,
            bankResponseDegreesPerSecond * dt);

        // The plane model's nose points along local +X.
        Quaternion targetRotation = startingRotation
            * Quaternion.AngleAxis(yawDegrees, Vector3.up)
            * Quaternion.AngleAxis(pitchDegrees, Vector3.forward)
            * Quaternion.AngleAxis(bankDegrees, Vector3.right);
        rb.angularVelocity = Vector3.zero;
        rb.MoveRotation(targetRotation);

        verticalVelocity = Mathf.Clamp(verticalVelocity + pitchInput * verticalAcceleration * dt,
            -maximumVerticalSpeed, maximumVerticalSpeed);
        float cruise = Mathf.Max(0f, speed.x);
        float targetSpeed = (input & (Boost | Brake)) == Boost ? Mathf.Max(cruise, topSpeed.x) : cruise;
        float acceleration = targetSpeed > forwardSpeed ? throttleAcceleration : brakeAcceleration;
        forwardSpeed = Mathf.MoveTowards(forwardSpeed, targetSpeed, acceleration * dt);

        Vector3 heading = targetRotation * Vector3.right;
        heading.y = 0f;
        Vector3 velocity = rb.linearVelocity;
        velocity.y = 0f;
        velocity = Vector3.MoveTowards(velocity, heading.normalized * forwardSpeed, horizontalAcceleration * dt);
        velocity.y = verticalVelocity;

        Vector3 position = course.Constrain(rb.position);
        if (position != rb.position)
            rb.position = position;
        Vector3 predicted = position + velocity * dt;
        Vector3 bounded = course.Constrain(predicted);
        if (bounded.y != predicted.y)
            verticalVelocity = 0f;
        rb.linearVelocity = (bounded - position) / dt;
    }

    void OnCollisionEnter(Collision collision) => StopClimbAtSurface(collision);
    void OnCollisionStay(Collision collision) => StopClimbAtSurface(collision);

    void StopClimbAtSurface(Collision collision)
    {
        // Do not carry a climb/dive through a solid ceiling panel or the ground.
        if (!IsServer || !IsRacing || verticalVelocity == 0f)
            return;
        for (int i = 0; i < collision.contactCount; i++)
        {
            if (collision.GetContact(i).normal.y * Mathf.Sign(verticalVelocity) < -0.5f)
            {
                verticalVelocity = 0f;
                return;
            }
        }
    }
}