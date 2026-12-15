using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Netcode.Components;

// Owner input with server-authoritative tilt and spring launches
public class SpringPlayerMovementInput : NetworkBehaviour
{
    [SerializeField] Rigidbody _body;
    [SerializeField] Collider _springOriginCollider;
    SpringTimer _springTimer;
    NetworkTransform _networkTransform;
    FallRespawnTrigger _boardLimits;
    Collider[] _playerColliders;
    readonly RaycastHit[] _groundHits = new RaycastHit[16];
    float _fullChargeLaunchSpeed;

    [Header("Tilt")]
    [SerializeField] float _turnSpeedDegreesPerSecond = 270f;
    float _maximumTiltDegrees = 60f;
    float _uprightRecoverySpeedDegreesPerSecond = 180f;
    float _uprightRecoveryDistance = 2f;

    [Header("Air Gravity")]
    [SerializeField, Min(1f)] float _risingGravityMultiplier = 3f;
    [SerializeField, Min(1f)] float _fallingGravityMultiplier = 5f;

    [Header("Ground Contact")]
    [SerializeField, Min(0f)] float _groundedTangentialDamping = 8f;

    [Header("Spring")]
    float _postLaunchGroundPause = 0.5f;
    [SerializeField] FloatSpring _springSettings = new FloatSpring();
    [SerializeField, Min(0.05f)] float _secondsToFullCharge = 0.6f;
    [SerializeField, Min(0f)] float _maximumCompressionMeters = 5f;
    [SerializeField] float _minimumChargeSeconds = 0.05f;
    float _minimumGroundNormalDot = 0.5f;

    float _turnInput;
    bool _spaceHeld;
    float _sentTurnInput;
    bool _sentSpaceHeld;
    bool _spaceWasHeld;
    float _tilt;
    float _chargeTime;
    float _lastSupportTime = float.NegativeInfinity;
    Rigidbody _lastSupportBody;
    float _groundResponsePausedUntil;
    float _lastLaunchSpeed;
    float _lastLaunchTime;
    Vector3 _lastLaunchDirection;
    int _launchSequence;
    bool _chargeLoopAudioActive;
    bool _groundedStateInitialized;
    bool _wasGrounded;
    bool _suppressLandingAudioUntilGrounded;
    bool _bodyGravityInverted;

    NetworkVariable<bool> _gravityInverted = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    NetworkVariable<bool> _hasFinished = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    NetworkVariable<float> _finishTime = new NetworkVariable<float>(
        -1f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    NetworkVariable<float> _nextLaunchMultiplier = new NetworkVariable<float>(
        1f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public Rigidbody Body => _body;
    public Collider SpringOriginCollider => _springOriginCollider;
    public bool HasFinished => _hasFinished.Value;
    public float FinishTime => _finishTime.Value;
    public bool HasNextBounceBoost => _nextLaunchMultiplier.Value > 1f;
    public int LaunchSequence => _launchSequence;
    public bool IsGravityInverted => _gravityInverted.Value;

    Vector3 GravityDirection => _gravityInverted.Value ? Vector3.up : Vector3.down;

    public bool IsSpringOriginGrounded => SpringOriginGrounded;

    public bool IsSpringOriginGroundedOn(Rigidbody supportBody) =>
        supportBody != null && SpringOriginGrounded && _lastSupportBody == supportBody;

    public bool IsSpringOriginInContact =>
        Time.fixedTime - _lastSupportTime <= Time.fixedDeltaTime * 2.5f;

    public bool IsCharging => _spaceHeld && IsSpringOriginGrounded && _chargeTime > 0f;

    public float Charge01 => Mathf.Clamp01(_chargeTime / Mathf.Max(0.05f, _secondsToFullCharge));

    public float CompressionMeters => _maximumCompressionMeters * Charge01;

    public float LastLaunchSpeed => _lastLaunchSpeed;
    public float LastLaunchTime => _lastLaunchTime;
    public Vector3 LastLaunchDirection => _lastLaunchDirection;

    public override void OnNetworkSpawn()
    {
        _sentTurnInput = 0f;
        _sentSpaceHeld = false;
        _wasGrounded = IsSpringOriginGrounded;
        _groundedStateInitialized = true;
    }

    public override void OnNetworkDespawn()
    {
        SpringAudioManager.Instance?.StopChargeLoop(NetworkObjectId);
    }

    public bool MarkFinished()
    {
        if (!IsServer || !IsSpawned || _hasFinished.Value)
            return false;

        _hasFinished.Value = true;
        _springTimer?.PlayPlayerFinishedSound(transform.position);
        _turnInput = 0f;
        _spaceHeld = false;
        _spaceWasHeld = false;
        _chargeTime = 0f;
        _body.linearVelocity = Vector3.zero;
        _body.angularVelocity = Vector3.zero;

        return true;
    }

    public void SetFinishTime(float finishTime)
    {
        if (IsServer && IsSpawned && HasFinished)
            _finishTime.Value = Mathf.Max(0f, finishTime);
    }

    // Sets this player's gravity on the server. The setting remains until another zone changes it
    public void SetGravityInverted(bool inverted)
    {
        if (!IsServer || !IsSpawned || HasFinished || _gravityInverted.Value == inverted)
            return;

        _gravityInverted.Value = inverted;
        _lastSupportTime = float.NegativeInfinity;
        _lastSupportBody = null;
        _chargeTime = 0f;
        _spaceWasHeld = false;
        _groundResponsePausedUntil = Time.fixedTime;
        _suppressLandingAudioUntilGrounded = true;
        _groundedStateInitialized = true;
        _wasGrounded = false;
        SetChargeLoopAudio(false);
    }

    // Grants a boost for the player's next jump
    public void GrantNextBounceBoost(float multiplier)
    {
        if (!IsServer || !IsSpawned || HasFinished || HasNextBounceBoost)
            return;

        _nextLaunchMultiplier.Value = Mathf.Max(1f, multiplier);
    }

    bool SpringOriginGrounded => Time.fixedTime >= _groundResponsePausedUntil &&
        Time.fixedTime - _lastSupportTime <= Time.fixedDeltaTime * 2.5f;

    void Awake()
    {
        if (_body == null)
            _body = GetComponent<Rigidbody>();

        if (_body == null)
        {
            Debug.LogError("SpringPlayerMovementInput requires a Rigidbody on the prefab root.", this);

            enabled = false;
            return;
        }

        if (_springOriginCollider == null)
        {
            Transform origin = transform.Find("SpringOrigin");

            if (origin != null)
                _springOriginCollider = origin.GetComponent<Collider>();
        }

        _networkTransform = GetComponent<NetworkTransform>();
        _boardLimits = FindFirstObjectByType<FallRespawnTrigger>();
        _playerColliders = GetComponentsInChildren<Collider>();
        _fullChargeLaunchSpeed = CalculateFullChargeLaunchSpeed();
        _springTimer = FindFirstObjectByType<SpringTimer>();

        // Gravity is applied manually so each player can have an independent direction
        _body.useGravity = false;

        // Preserve side-view movement on the X/Y plane and allow rotation around Z
        _body.constraints &= ~RigidbodyConstraints.FreezeRotationZ;
        _body.constraints |= RigidbodyConstraints.FreezePositionZ | RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationY;
    }

    void Update()
    {
        if (!IsSpawned || !IsOwner || HasFinished || IsWaitingForStart)
            return;

        Keyboard keys = Keyboard.current;
        float turn = 0f;
        bool spaceHeld = false;

        if (keys != null)
        {
            if (keys.aKey.isPressed)
                turn += 1f;

            if (keys.dKey.isPressed)
                turn -= 1f;

            spaceHeld = keys.spaceKey.isPressed;
        }

        // Reliable changes avoid a dropped release while sending nothing for held or idle input.
        if (turn == _sentTurnInput && spaceHeld == _sentSpaceHeld)
            return;

        _sentTurnInput = turn;
        _sentSpaceHeld = spaceHeld;
        if (IsServer)
            SetInput(turn, spaceHeld);
        else
            SendInputRpc(turn, spaceHeld);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    void SendInputRpc(float turn, bool spaceHeld)
    {
        SetInput(turn, spaceHeld);
    }

    [Rpc(SendTo.ClientsAndHost)]
    void ChargeLoopAudioRpc(bool play)
    {
        SpringAudioManager.Instance?.SetChargeLoop(NetworkObjectId, transform, play);
    }

    [Rpc(SendTo.ClientsAndHost)]
    void JumpAudioRpc(bool powered, int clipIndex)
    {
        SpringAudioManager.Instance?.PlayJump(transform.position, powered, clipIndex);
    }

    [Rpc(SendTo.ClientsAndHost)]
    void LandAudioRpc(int clipIndex)
    {
        SpringAudioManager.Instance?.PlayLand(
            transform.position,
            clipIndex);
    }

    [Rpc(SendTo.ClientsAndHost)]
    void CollisionAudioRpc()
    {
        SpringAudioManager.Instance?.PlayCollision(transform.position);
    }

    void SetChargeLoopAudio(bool play)
    {
        if (!IsServer || !IsSpawned || _chargeLoopAudioActive == play)
            return;

        _chargeLoopAudioActive = play;
        ChargeLoopAudioRpc(play);
    }

    void UpdateLandingAudio(bool grounded)
    {
        if (_suppressLandingAudioUntilGrounded)
        {
            _wasGrounded = grounded;
            _groundedStateInitialized = true;

            if (grounded)
                _suppressLandingAudioUntilGrounded = false;

            return;
        }

        if (!_groundedStateInitialized)
        {
            _wasGrounded = grounded;
            _groundedStateInitialized = true;
        }
        else if (grounded && !_wasGrounded && _launchSequence > 0)
        {
            int clipIndex = SpringAudioManager.Instance != null ? SpringAudioManager.Instance.GetRandomLandingSoundIndex() : -1;

            LandAudioRpc(clipIndex);
        }

        _wasGrounded = grounded;
    }

    void SetInput(float turn, bool spaceHeld)
    {
        _turnInput = Mathf.Clamp(turn, -1f, 1f);
        _spaceHeld = spaceHeld;
    }

    void FixedUpdate()
    {
        if (!IsSpawned || !IsServer)
            return;

        if (!HasFinished && _boardLimits != null && _boardLimits.TryRespawnOutside(this))
            return;

        if (HasFinished)
        {
            SetChargeLoopAudio(false);
            _turnInput = 0f;
            _spaceHeld = false;
            _spaceWasHeld = false;
            _chargeTime = 0f;
            _tilt = Mathf.MoveTowardsAngle(
                _tilt,
                0f,
                _uprightRecoverySpeedDegreesPerSecond * Time.fixedDeltaTime);
            _body.MoveRotation(GetPlayerRotation());
            _body.linearVelocity = Vector3.zero;
            _body.angularVelocity = Vector3.zero;
            return;
        }

        if (IsWaitingForStart)
        {
            SetChargeLoopAudio(false);
            _turnInput = 0f;
            _spaceHeld = false;
            _spaceWasHeld = false;
            _chargeTime = 0f;
            _body.linearVelocity = Vector3.zero;
            _body.angularVelocity = Vector3.zero;
            return;
        }

        if (_bodyGravityInverted != _gravityInverted.Value)
            ApplyGravityOrientation();

        bool grounded = SpringOriginGrounded;

        UpdateLandingAudio(grounded);

        float normalizedTilt = Mathf.DeltaAngle(0f, _tilt);
        bool outsideSpringTilt = Mathf.Abs(normalizedTilt) > _maximumTiltDegrees;

        bool groundResponsePaused = Time.fixedTime < _groundResponsePausedUntil;
        bool recovering = !groundResponsePaused && outsideSpringTilt && (grounded || IsNearGround());

        if (!grounded)
        {
            float velocityAlongGravity = Vector3.Dot(_body.linearVelocity, GravityDirection);
            float gravityMultiplier = velocityAlongGravity < 0f
                ? _risingGravityMultiplier
                : _fallingGravityMultiplier;

            _body.AddForce(GravityDirection * Physics.gravity.magnitude * gravityMultiplier, ForceMode.Acceleration);
        }

        if (recovering)
        {
            float targetTilt = Mathf.Clamp(normalizedTilt, -_maximumTiltDegrees, _maximumTiltDegrees);

            _tilt = Mathf.MoveTowardsAngle(_tilt, targetTilt, _uprightRecoverySpeedDegreesPerSecond * Time.fixedDeltaTime);
        }
        else
        {
            // A and D still lean toward screen-left and screen-right when upside down.
            float turn = _gravityInverted.Value ? -_turnInput : _turnInput;
            _tilt += turn * _turnSpeedDegreesPerSecond * Time.fixedDeltaTime;

            if (grounded)
            {
                _tilt = Mathf.Clamp(Mathf.DeltaAngle(0f, _tilt), -_maximumTiltDegrees, _maximumTiltDegrees);
            }
            else
            {
                _tilt = Mathf.Repeat(_tilt + 180f, 360f) - 180f;
            }
        }

        _body.MoveRotation(GetPlayerRotation());

        if (grounded)
        {
            Vector3 gravityVelocity = GravityDirection * Vector3.Dot(_body.linearVelocity, GravityDirection);
            Vector3 tangentVelocity = _body.linearVelocity - gravityVelocity;
            tangentVelocity *= Mathf.Exp(-_groundedTangentialDamping * Time.fixedDeltaTime);
            _body.linearVelocity = tangentVelocity;
            _body.angularVelocity = Vector3.zero;
        }

        bool canSpring = grounded && Mathf.Abs(Mathf.DeltaAngle(0f, _tilt)) <= _maximumTiltDegrees + 0.1f;

        if (canSpring && _spaceHeld)
        {
            _chargeTime = Mathf.Min(_chargeTime + Time.fixedDeltaTime, Mathf.Max(0.05f, _secondsToFullCharge));
        }
        else if (!canSpring)
        {
            _chargeTime = 0f;
        }

        SetChargeLoopAudio(canSpring && _spaceHeld && _chargeTime > 0f);

        if (_spaceWasHeld && !_spaceHeld)
        {
            _lastLaunchSpeed = 0f;
            _lastLaunchDirection = Vector3.zero;

            if (canSpring && _chargeTime >= _minimumChargeSeconds)
                Launch();

            _chargeTime = 0f;
        }

        _spaceWasHeld = _spaceHeld;
    }

    Quaternion GetPlayerRotation()
    {
        float gravityRotation = _gravityInverted.Value ? 180f : 0f;
        return Quaternion.Euler(0f, 0f, _tilt + gravityRotation);
    }

    void ApplyGravityOrientation()
    {
        _bodyGravityInverted = _gravityInverted.Value;

        // A half-turn around the collider bounds midpoint preserves their XY footprint.
        // Rotating about the heavier upper body can push the spring tip through the floor or ceiling.
        Bounds footprint = _springOriginCollider.bounds;
        foreach (Collider collider in _playerColliders)
        {
            if (collider.enabled && !collider.isTrigger && collider.attachedRigidbody == _body)
                footprint.Encapsulate(collider.bounds);
        }

        Vector3 targetPosition = _body.position;
        targetPosition.x = 2f * footprint.center.x - targetPosition.x;
        targetPosition.y = 2f * footprint.center.y - targetPosition.y;
        TeleportBody(targetPosition, Quaternion.AngleAxis(180f, Vector3.forward) * _body.rotation);
    }

    void TeleportBody(Vector3 position, Quaternion rotation)
    {
        _body.position = position;
        _body.rotation = rotation;
        if (_networkTransform != null)
            _networkTransform.Teleport(position, rotation, transform.localScale);
    }

    bool IsWaitingForStart =>
        _springTimer != null && !_springTimer.GameplayStarted;

    bool IsNearGround()
    {
        int hitCount = Physics.RaycastNonAlloc(
            _body.worldCenterOfMass,
            GravityDirection,
            _groundHits,
            _uprightRecoveryDistance,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore);

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = _groundHits[i];
            if (hit.rigidbody == _body ||
                Vector3.Dot(hit.normal, -GravityDirection) < _minimumGroundNormalDot)
            {
                continue;
            }

            return true;
        }

        return false;
    }

    float CalculateFullChargeLaunchSpeed()
    {
        if (_springSettings.frequencyHz <= 0f || _maximumCompressionMeters <= 0f)
            return 0f;

        // The spring is linear: simulate full compression once and scale by charge at release.
        FloatSpring spring = new FloatSpring
        {
            equilibrium = _springSettings.equilibrium,
            frequencyHz = _springSettings.frequencyHz,
            dampingRatio = _springSettings.dampingRatio
        };

        spring.SetValue(spring.equilibrium - _maximumCompressionMeters);

        const float step = 1f / 120f;
        for (int i = 0; i < 720; i++)
        {
            spring.Advance(step);
            if (spring.Value >= spring.equilibrium)
                return Mathf.Max(0f, spring.Velocity);
        }

        return 0f;
    }

    void Launch()
    {
        float launchMultiplier = _nextLaunchMultiplier.Value;
        float launchSpeed = _fullChargeLaunchSpeed * Charge01 * launchMultiplier;
        _lastLaunchSpeed = launchSpeed;

        if (launchSpeed > 0f)
        {
            _lastLaunchDirection = GetPlayerRotation() * Vector3.up;
            _lastLaunchTime = Time.time;
            _launchSequence++;

            _body.linearVelocity = _lastLaunchDirection * launchSpeed;

            if (launchMultiplier > 1f)
            {
                GetComponent<BoostJumpTrailParticles>()?.BeginBoostedJump();
            }

            _groundResponsePausedUntil = Time.fixedTime + _postLaunchGroundPause;

            int jumpClipIndex = SpringAudioManager.Instance != null ? SpringAudioManager.Instance.GetRandomJumpSoundIndex() : -1;

            JumpAudioRpc(launchMultiplier > 1f, jumpClipIndex);

            if (launchMultiplier > 1f)
                _nextLaunchMultiplier.Value = 1f;
        }

        _lastSupportTime = float.NegativeInfinity;
    }

    void OnCollisionEnter(Collision collision)
    {
        CheckSpringOriginContact(collision);

        if (!IsServer ||
            !IsSpawned ||
            SpringAudioManager.Instance == null)
        {
            return;
        }

        SpringPlayerMovementInput otherPlayer = collision.collider.GetComponentInParent<SpringPlayerMovementInput>();

        if (otherPlayer == null || otherPlayer == this)
            return;

        NetworkObject otherNetworkObject = otherPlayer.GetComponent<NetworkObject>();

        if (otherNetworkObject == null)
            return;

        // Only the player with the lower ID reports the collision
        // preventing the same impact from playing twice
        if (NetworkObjectId > otherNetworkObject.NetworkObjectId)
            return;

        if (SpringAudioManager.Instance.IsCollisionLoudEnough(collision.relativeVelocity.magnitude))
        {
            CollisionAudioRpc();
        }
    }

    void OnCollisionStay(Collision collision)
    {
        CheckSpringOriginContact(collision);
    }

    void CheckSpringOriginContact(Collision collision)
    {
        if (!IsServer || !IsSpawned || _body == null)
            return;

        for (int i = 0; i < collision.contactCount; i++)
        {
            ContactPoint contact = collision.GetContact(i);
            Collider playerCollider = contact.thisCollider;

            if (playerCollider != null &&
                playerCollider.attachedRigidbody == _body &&
                Vector3.Dot(contact.normal, -GravityDirection) >= _minimumGroundNormalDot)
            {
                _lastSupportTime = Time.fixedTime;
                _lastSupportBody = contact.otherCollider != null
                    ? contact.otherCollider.attachedRigidbody
                    : null;
                return;
            }
        }
    }

    // Used by other hazard objects (such as the spinning saw blade obstacle) to respawn the player at a certain point
    public bool RespawnAt(Transform checkpoint)
    {
        if (!IsServer || !IsSpawned || HasFinished || checkpoint == null)
            return false;

        Respawn(_boardLimits != null && _boardLimits.TryGetCheckpoint(OwnerClientId, out Vector3 saved)
            ? saved : checkpoint.position);
        return true;
    }

    public bool RespawnFromFall(Vector3 position, Vector3 soundPosition)
    {
        if (!IsServer || !IsSpawned || HasFinished || _body == null)
            return false;

        Respawn(position);
        RespawnErrorAudioRpc(soundPosition);
        return true;
    }

    void Respawn(Vector3 position)
    {
        SetChargeLoopAudio(false);
        _spaceWasHeld = false;
        _chargeTime = 0f;
        _tilt = 0f;
        _gravityInverted.Value = false;
        _bodyGravityInverted = false;
        _lastSupportTime = float.NegativeInfinity;
        _lastSupportBody = null;
        _groundResponsePausedUntil = Time.fixedTime;
        _wasGrounded = false;
        _groundedStateInitialized = true;
        _suppressLandingAudioUntilGrounded = true;
        _lastLaunchSpeed = 0f;
        _lastLaunchDirection = Vector3.zero;
        _nextLaunchMultiplier.Value = 1f;

        _body.linearVelocity = Vector3.zero;
        _body.angularVelocity = Vector3.zero;
        TeleportBody(position, Quaternion.identity);
    }

    [Rpc(SendTo.ClientsAndHost)]
    void RespawnErrorAudioRpc(Vector3 position)
    {
        SpringAudioManager manager = SpringAudioManager.Instance;

        if (manager != null)
            manager.PlayError(position);
    }
}
