using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

public class MazePlayerController : NetworkBehaviour
{
    [SerializeField]
    CharacterController _characterController;

    [SerializeField]
    InputActionReference _moveAction;

    [SerializeField]
    float _movementSpeed = 4f;

    readonly NetworkVariable<Vector3> _spawnPosition = new(
        readPerm: NetworkVariableReadPermission.Everyone,
        writePerm: NetworkVariableWritePermission.Server
    );

    float _verticalSpeed;
    int _startingCorner = -1;
    CornerProgress _localProgress;
    CornerProgress _serverProgress;
    bool _hasRoundView;
    SpawnManager _spawnManager;
    SessionStateMachine _sessionStateMachine;

    struct CornerProgress
    {
        int _visitedMask;
        internal int Points { get; private set; }

        internal bool Visit(int startingCorner, int cornerIndex)
        {
            int bit = 1 << cornerIndex;
            if ((_visitedMask & bit) != 0 || (cornerIndex == startingCorner && Points != 75))
                return false;

            _visitedMask |= bit;
            Points += PointScoring.PointsPerCorner;
            return true;
        }
    }

    public override void OnNetworkSpawn()
    {
        _sessionStateMachine = FindFirstObjectByType<SessionStateMachine>();
        _spawnManager = FindFirstObjectByType<SpawnManager>();
        if (IsServer)
            _spawnPosition.Value = transform.position;

        _spawnPosition.OnValueChanged += HandleSpawnPositionChanged;
        ApplySpawnPosition(_spawnPosition.Value);
        _characterController.enabled = IsOwner;
        if (IsOwner)
            _moveAction.action.Enable();

        if (_sessionStateMachine != null && (IsServer || IsOwner))
        {
            _sessionStateMachine.PhaseChanged += HandlePhaseChanged;
            HandlePhaseChanged(_sessionStateMachine.CurrentPhase);
        }
    }

    public override void OnNetworkDespawn()
    {
        _spawnPosition.OnValueChanged -= HandleSpawnPositionChanged;
        if (_sessionStateMachine != null)
        {
            _sessionStateMachine.PhaseChanged -= HandlePhaseChanged;
            if (IsOwner)
                _sessionStateMachine.LocalView?.ResetView();
        }
        _hasRoundView = false;
        _localProgress = default;
        _serverProgress = default;
    }

    void HandleSpawnPositionChanged(Vector3 previous, Vector3 current)
    {
        if (IsOwner)
            ApplySpawnPosition(current);
    }

    void ApplySpawnPosition(Vector3 position)
    {
        bool wasEnabled = _characterController.enabled;
        _characterController.enabled = false;
        transform.SetPositionAndRotation(position, Quaternion.identity);
        _characterController.enabled = wasEnabled;
        if ((IsOwner || IsServer) && _spawnManager != null)
            _startingCorner = _spawnManager.GetSpawnIndex(position);
    }

    void HandlePhaseChanged(SessionPhase phase)
    {
        if (phase == SessionPhase.Lobby)
        {
            _localProgress = default;
            _serverProgress = default;
            _verticalSpeed = -2f;
            _hasRoundView = false;
            if (IsOwner)
            {
                ApplySpawnPosition(_spawnPosition.Value);
                _sessionStateMachine.LocalView?.ResetView();
            }
        }
        else if ((phase == SessionPhase.Countdown || phase == SessionPhase.Playing)
            && IsOwner && !_hasRoundView && _startingCorner >= 0)
        {
            _sessionStateMachine.LocalView?.BeginRound(_startingCorner);
            _hasRoundView = true;
        }
    }

    void Update()
    {
        if (!IsSpawned || !IsOwner || _sessionStateMachine == null
            || _sessionStateMachine.CurrentPhase != SessionPhase.Playing)
            return;

        Vector2 input = _moveAction.action.ReadValue<Vector2>();
        MazeCurseView view = _sessionStateMachine.LocalView;
        Vector3 direction = view != null ? view.ToWorldMotion(input) : new Vector3(input.x, 0f, input.y);
        Vector3 motion = Vector3.ClampMagnitude(direction, 1f) * _movementSpeed;

        if (_characterController.isGrounded && _verticalSpeed < 0f)
            _verticalSpeed = -2f;
        _verticalSpeed += Physics.gravity.y * Time.deltaTime;
        motion.y = _verticalSpeed;
        _characterController.Move(motion * Time.deltaTime);

        Vector3 facingDirection = _characterController.velocity;
        facingDirection.y = 0f;
        if (facingDirection.sqrMagnitude > 0.0001f)
        {
            Quaternion targetRotation = Quaternion.LookRotation(facingDirection);
            transform.rotation = Quaternion.Slerp(
                transform.rotation,
                targetRotation,
                Time.deltaTime * 10f
            );
        }
    }

    [Rpc(SendTo.Server)]
    public void ReportCornerServerRpc(int cornerIndex, RpcParams rpcParams = default)
    {
        if (!IsServer || rpcParams.Receive.SenderClientId != OwnerClientId
            || _sessionStateMachine == null || _sessionStateMachine.CurrentPhase != SessionPhase.Playing
            || _startingCorner < 0 || cornerIndex < 0 || cornerIndex >= 4)
            return;

        if (_serverProgress.Visit(_startingCorner, cornerIndex))
            _sessionStateMachine.RecordProgress(OwnerClientId, _serverProgress.Points);
    }

    public void HandleLocalCornerReached(int cornerIndex)
    {
        if (!IsOwner || _startingCorner < 0 || cornerIndex < 0 || cornerIndex >= 4
            || _sessionStateMachine == null || _sessionStateMachine.CurrentPhase != SessionPhase.Playing
            || !_localProgress.Visit(_startingCorner, cornerIndex))
            return;

        _sessionStateMachine.MarkLocalCorner(cornerIndex);
        ReportCornerServerRpc(cornerIndex);
    }
}
