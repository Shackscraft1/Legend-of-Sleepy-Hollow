using System.Collections;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.InputSystem;

public class SkyboundPlayerController : NetworkBehaviour
{
    [SerializeField] CharacterController _characterController;
    [SerializeField] Transform _presentation;
    NetworkTransform _networkTransform;
    Vector3 _previousPosition;
    Quaternion _previousRotation;
    [SerializeField] float _movementSpeed = 4f;
    [SerializeField] float _rotationSpeed = 10f;
    [SerializeField] float _bounceDamping = 2f;
    [SerializeField] float _jumpSpeed = 7f;
    [SerializeField] float _jumpBufferTime = 0.15f;
    [SerializeField] float _lungeHorizontalSpeed = 13.5f;
    [SerializeField] float _lungeVerticalBoost = 4.2f;
    [SerializeField] float _lungeDamping = 3.2f;
    float _verticalSpeed;
    float _jumpBufferTimer;
    bool _hasAirLunged;
    bool _isRespawning;
    bool _checkpointReached;
    Vector3 _bounceVelocity;
    Vector3 _lungeVelocity;
    Transform _cameraTransform;
    SkyboundPlayerCameraController _cameraControls;

    [Header("Player Sounds")]
    [SerializeField] AudioClip jump;

    [Header("Player Characters")]
    [SerializeField] private GameObject mortalPrefab;
    [SerializeField] private GameObject ghostPrefab;

    internal enum Motion : byte { Idle, Walk, Jump, Lunge }
    readonly NetworkVariable<Motion> _motion = new(Motion.Idle,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    internal Motion CurrentMotion => _motion.Value;

    private void Awake()
    {
        mortalPrefab.SetActive(true);
        ghostPrefab.SetActive(false);
    }

    public override void OnNetworkSpawn()
    {
        _checkpointReached = false;
        _characterController.enabled = IsOwner;
        if (IsOwner)
        {
            _networkTransform = GetComponent<NetworkTransform>();
            _cameraControls = GetComponent<SkyboundPlayerCameraController>();
            Camera mainCamera = Camera.main;
            if (mainCamera != null) _cameraTransform = mainCamera.transform;
        }

        PlayerRoster.PlayerRosterUpdated += HandleRosterUpdated;
        ApplyPlayerPrefab();
    }

    protected override void OnNetworkPostSpawn()
    {
        // The owner-authoritative NetworkTransform spawns after this component.
        if (IsOwner) Respawn();
    }

    public override void OnNetworkDespawn()
    {
        StopAllCoroutines();
        _isRespawning = false;

        PlayerRoster.PlayerRosterUpdated -= HandleRosterUpdated;
    }

    private void HandleRosterUpdated(object sender, PlayerRoster.PlayerRosterUpdatedArgs args)
    {
        ApplyPlayerPrefab();
    }

    void ApplyPlayerPrefab()
    {
        if (PlayerRoster.Local == null)
        {
            return;
        }
        var entry = PlayerRoster.Local.FindByClientId(OwnerClientId);
        if(!entry.HasValue)
        {
            return;
        }
        var player = entry.Value;
        bool isGhost = player.Team == GameTeam.Ghost;
        if(mortalPrefab != null)
        {
            mortalPrefab.SetActive(!isGhost);
        }
        if(ghostPrefab != null)
        {
            ghostPrefab.SetActive(isGhost);
        }

    }


    public void Respawn()
    {
        if (!IsSpawned || !IsOwner || _isRespawning) return;

        _isRespawning = true;
        StartCoroutine(RespawnWhenMapReady());
    }

    private IEnumerator RespawnWhenMapReady()
    {
        // A respawn on the selected map needs no wait object or extra frame.
        while (SkyboundGamemanager.Instance == null || !SkyboundGamemanager.Instance.IsMapReady)
            yield return null;

        _verticalSpeed = 0f;
        _bounceVelocity = Vector3.zero;
        _lungeVelocity = Vector3.zero;
        _jumpBufferTimer = 0f;
        _hasAirLunged = false;
        _motion.Value = Motion.Idle;

        var manager = SkyboundGamemanager.Instance;
        Vector3 spawn = _checkpointReached ? manager.ActiveCourse.CheckpointSpawn : manager.GetRandomSpawnPosition();
        _characterController.enabled = false;
        _previousPosition = spawn;
        _previousRotation = transform.rotation;
        _networkTransform.Teleport(spawn, _previousRotation, transform.localScale);
        _presentation.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        _cameraControls.ResetFollow();
        _characterController.enabled = true;

        _isRespawning = false;
    }

    private bool CanDrive => SkyboundGamemanager.Instance != null &&
        SkyboundGamemanager.Instance.IsGameStarted && !_cameraControls.GameplayInputBlocked;

    void Update()
    {
        if (!IsSpawned || !IsOwner || _isRespawning) return;

        // Keep contacts and scoring on the fixed clock. Only the local rig and camera
        // interpolate here; remote rigs already follow NGO's interpolated transform.
        float t = (float)((Time.timeAsDouble - Time.fixedTimeAsDouble) / Time.fixedDeltaTime);
        _presentation.SetPositionAndRotation(
            Vector3.Lerp(_previousPosition, transform.position, t),
            Quaternion.Slerp(_previousRotation, transform.rotation, t));

        if (!CanDrive)
        {
            _jumpBufferTimer = 0f;
            return;
        }

        if (Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
        {
            if (!_characterController.isGrounded && !_hasAirLunged)
            {
                TriggerAirLunge();
            }
            else
            {
                _jumpBufferTimer = _jumpBufferTime;
            }
        }
        else if (_jumpBufferTimer > 0f)
        {
            _jumpBufferTimer -= Time.deltaTime;
        }
    }

    private void TriggerAirLunge()
    {
        _hasAirLunged = true;

        Vector3 lungeDir = ReadMoveDirection();
        if (lungeDir == Vector3.zero)
            lungeDir = transform.forward;
        else
            transform.rotation = Quaternion.LookRotation(lungeDir);

        _verticalSpeed = Mathf.Max(_verticalSpeed * 0.25f, _lungeVerticalBoost);
        _lungeVelocity = lungeDir * _lungeHorizontalSpeed;
        SkyboundSoundManager.instance.PlaySoundClip(jump, transform, 80f, 0.1f);
    }

    void FixedUpdate()
    {
        if (!IsSpawned || !IsOwner || _isRespawning) return;
        transform.GetPositionAndRotation(out _previousPosition, out _previousRotation);

        if (SkyboundGamemanager.Instance == null || !SkyboundGamemanager.Instance.IsGameStarted)
        {
            if (_characterController.isGrounded && _verticalSpeed < 0f)
            {
                _verticalSpeed = -2f;
                _hasAirLunged = false;
            }
            _verticalSpeed += Physics.gravity.y * Time.fixedDeltaTime;
            _characterController.Move(Vector3.up * _verticalSpeed * Time.fixedDeltaTime);
            _motion.Value = _characterController.isGrounded ? Motion.Idle : Motion.Jump;
            return;
        }

        if (_characterController.isGrounded)
        {
            _hasAirLunged = false;
            if (_verticalSpeed < 0f)
            {
                _verticalSpeed = -2f;
            }
        }

        bool canDrive = CanDrive;
        Vector3 moveDir = canDrive ? ReadMoveDirection() : Vector3.zero;
        Vector3 motion = moveDir * _movementSpeed;
        if (moveDir != Vector3.zero)
        {
            Quaternion targetRotation = Quaternion.LookRotation(moveDir);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, _rotationSpeed * Time.fixedDeltaTime);
        }

        if (canDrive && _characterController.isGrounded && _jumpBufferTimer > 0f)
        {
            _verticalSpeed = _jumpSpeed;
            _jumpBufferTimer = 0f;
            _hasAirLunged = false;
            SkyboundSoundManager.instance.PlaySoundClip(jump, transform, 80f, 0.1f);
        }

        _verticalSpeed += Physics.gravity.y * Time.fixedDeltaTime;
        motion.y = _verticalSpeed;
        _bounceVelocity = Vector3.Lerp(_bounceVelocity, Vector3.zero, _bounceDamping * Time.fixedDeltaTime);
        _lungeVelocity = Vector3.Lerp(_lungeVelocity, Vector3.zero, _lungeDamping * Time.fixedDeltaTime);
        Vector3 finalMotion = motion + _bounceVelocity + _lungeVelocity;
        _characterController.Move(finalMotion * Time.fixedDeltaTime);
        if (_characterController.isGrounded)
        {
            _hasAirLunged = false;
            Vector3 velocity = _characterController.velocity;
            velocity.y = 0f;
            _motion.Value = moveDir != Vector3.zero && velocity.sqrMagnitude > 0.04f ? Motion.Walk : Motion.Idle;
        }
        else
            _motion.Value = _hasAirLunged ? Motion.Lunge : Motion.Jump;

        SkyboundCourse course = SkyboundGamemanager.Instance.ActiveCourse;
        if (transform.position.y < course.FallHeight)
            Respawn();
        else if (!_checkpointReached && course.ContainsCheckpoint(transform.position))
            _checkpointReached = true;
    }

    private Vector3 ReadMoveDirection()
    {
        var keyboard = Keyboard.current;
        if (keyboard == null || _cameraTransform == null) return Vector3.zero;

        int x = (keyboard.dKey.isPressed ? 1 : 0) - (keyboard.aKey.isPressed ? 1 : 0);
        int z = (keyboard.wKey.isPressed ? 1 : 0) - (keyboard.sKey.isPressed ? 1 : 0);
        if (x == 0 && z == 0) return Vector3.zero;

        Vector3 forward = _cameraTransform.forward;
        Vector3 right = _cameraTransform.right;
        forward.y = right.y = 0f;
        return (forward.normalized * z + right.normalized * x).normalized;
    }

    public void Bounce(float force, Vector3 direction, float verticalMultiplier = 1.2f, float horizontalMultiplier = 0f)
    {
        Vector3 dir = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.up;
        _verticalSpeed = dir.y * force * verticalMultiplier;
        _bounceVelocity = new Vector3(dir.x, 0f, dir.z) * (force * horizontalMultiplier);
    }
}
