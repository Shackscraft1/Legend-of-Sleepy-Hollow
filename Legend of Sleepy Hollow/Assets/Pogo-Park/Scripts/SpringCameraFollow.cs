using Unity.Cinemachine;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

public class SpringCameraFollow : MonoBehaviour
{
    [SerializeField] CinemachineCamera _cinemachineCamera;
    [SerializeField] CinemachineTargetGroup _targetGroup;
    [SerializeField] Transform _startTarget;
    [SerializeField, Min(0.1f)] float _playerRadius = 2.5f;

    CinemachineGroupFraming _groupFraming;
    bool _showAllPlayers;

    void Awake()
    {
        if (_cinemachineCamera == null)
            _cinemachineCamera = GetComponent<CinemachineCamera>();

        if (_targetGroup == null)
            _targetGroup = GetComponent<CinemachineTargetGroup>();

        if (_targetGroup == null)
        {
            Debug.LogError("SpringCameraFollow needs a Cinemachine Target Group.", this);
            enabled = false;
            return;
        }

        if (_cinemachineCamera == null)
        {
            Debug.LogError("SpringCameraFollow needs a Cinemachine Camera.", this);
            enabled = false;
            return;
        }

        _targetGroup.Targets.Clear();

        _groupFraming = _cinemachineCamera.GetComponent<CinemachineGroupFraming>();
        SetTarget(_startTarget, false);
    }

    void Update()
    {
        NetworkManager manager = NetworkManager.Singleton;
        NetworkSpawnManager spawnManager = manager != null && manager.IsListening
            ? manager.SpawnManager
            : null;
        NetworkObject localPlayer = spawnManager?.GetLocalPlayerObject();
        Transform ownedTarget = localPlayer != null && localPlayer.IsSpawned &&
            localPlayer.IsOwner && localPlayer.TryGetComponent<SpringPlayerMovementInput>(out _)
            ? localPlayer.transform
            : null;

        if (Keyboard.current?.zKey.wasPressedThisFrame == true && ownedTarget != null)
            _showAllPlayers = !_showAllPlayers;

        if (!_showAllPlayers || ownedTarget == null)
        {
            SetTarget(ownedTarget != null ? ownedTarget : _startTarget, false);
            return;
        }

        // Only build the group in the explicitly selected overview mode.
        int count = 0;
        foreach (NetworkObject player in spawnManager.SpawnedObjectsList)
        {
            if (player == null || !player.IsPlayerObject ||
                !player.TryGetComponent<SpringPlayerMovementInput>(out _))
                continue;

            if (count == _targetGroup.Targets.Count)
                _targetGroup.AddMember(player.transform, 1f, _playerRadius);
            else
                _targetGroup.Targets[count].Object = player.transform;
            count++;
        }

        if (count < _targetGroup.Targets.Count)
            _targetGroup.Targets.RemoveRange(count, _targetGroup.Targets.Count - count);

        SetTarget(_targetGroup.transform, true);
    }

    void SetTarget(Transform target, bool frameGroup)
    {
        if (_targetGroup.enabled != frameGroup)
            _targetGroup.enabled = frameGroup;
        if (_groupFraming != null && _groupFraming.enabled != frameGroup)
            _groupFraming.enabled = frameGroup;

        if (_cinemachineCamera.Follow == target)
            return;

        _cinemachineCamera.Follow = target;
        _cinemachineCamera.PreviousStateIsValid = false;
    }
}
