using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

// The script that reads springPlayerPosition and spawns them in a set position
// Works with springPlayerSpawnPositioNHandler
public class SpringPlayerSpawnPositionHandler : MonoBehaviour
{
    [SerializeField] NetworkManager _networkManager;
    [SerializeField] Transform _spawnPoint;
    [SerializeField, Min(0f)] float _spacing = 2f;

    const int SpawnPointCount = 4;

    readonly Dictionary<ulong, SpringPlayerPosition> _clientSlots = new();
    readonly Dictionary<int, (int order, Vector3 position)> _checkpoints = new(SpawnPointCount);
    readonly Dictionary<ulong, (int order, Vector3 position)> _directCheckpoints = new(SpawnPointCount);
    Vector3? _courseStart;
    bool _spawnLocked;
    int _nextSlotIndex = 1;
    bool _isSubscribed;

    void Awake()
    {
        if (_networkManager == null)
            _networkManager = NetworkManager.Singleton;

        AssignSlot(NetworkManager.ServerClientId, SpringPlayerPosition.Player1);
        _nextSlotIndex = 1;
    }

    void OnEnable()
    {
        SubscribeToNetworkManager();
    }

    void Start()
    {
        SubscribeToNetworkManager();
    }

    void SubscribeToNetworkManager()
    {
        if (_isSubscribed)
            return;

        if (_networkManager == null)
            _networkManager = NetworkManager.Singleton;

        if (_networkManager != null)
        {
            _networkManager.OnClientDisconnectCallback += HandleClientDisconnected;
            _isSubscribed = true;
        }
    }

    void OnDisable()
    {
        if (_networkManager != null && _isSubscribed)
            _networkManager.OnClientDisconnectCallback -= HandleClientDisconnected;
        _isSubscribed = false;
    }

    public bool TryGetSpawnPosition(ulong clientId, out Vector3 position)
    {
        if (!_clientSlots.TryGetValue(clientId, out SpringPlayerPosition slot))
        {
            if (clientId == NetworkManager.ServerClientId)
            {
                slot = SpringPlayerPosition.Player1;
            }
            else
            {
                slot = (SpringPlayerPosition)_nextSlotIndex;
                _nextSlotIndex = (_nextSlotIndex + 1) % SpawnPointCount;
            }

            AssignSlot(clientId, slot);
        }

        if (!TryGetCheckpoint(clientId, out position))
            position = GetCenteredSpawnPosition(slot);
        RecenterSpawnedPlayers();
        return true;
    }

    Vector3 GetCenteredSpawnPosition(SpringPlayerPosition slot)
    {
        HashSet<SpringPlayerPosition> activeSlots = new(_clientSlots.Values);
        int rank = 0;
        foreach (SpringPlayerPosition activeSlot in activeSlots)
        {
            if ((int)activeSlot < (int)slot)
                rank++;
        }

        float centeredOffset = rank - (activeSlots.Count - 1) * 0.5f;
        Vector3 origin = _courseStart ?? (_spawnPoint != null ? _spawnPoint.position : Vector3.zero);
        return origin + Vector3.right * (centeredOffset * _spacing);
    }

    void RecenterSpawnedPlayers()
    {
        if (_networkManager == null || !_networkManager.IsServer || _networkManager.SpawnManager == null)
            return;
        if (_spawnLocked)
            return;

        foreach (NetworkObject player in _networkManager.SpawnManager.SpawnedObjectsList)
        {
            if (player == null || !player.IsPlayerObject ||
                !_clientSlots.TryGetValue(player.OwnerClientId, out SpringPlayerPosition slot))
                continue;

            Vector3 position = player.transform.position;
            position.x = GetCenteredSpawnPosition(slot).x;

            NetworkTransform networkTransform = player.GetComponent<NetworkTransform>();
            if (networkTransform != null)
            {
                networkTransform.Teleport(position, player.transform.rotation, player.transform.localScale);
            }
            else
            {
                Rigidbody body = player.GetComponent<Rigidbody>();
                if (body != null)
                    body.position = position;
                else
                    player.transform.position = position;
            }
        }
    }

    void AssignSlot(ulong clientId, SpringPlayerPosition slot)
    {
        _clientSlots[clientId] = slot;
    }

    void HandleClientDisconnected(ulong clientId)
    {
        _directCheckpoints.Remove(clientId);
        if (clientId == NetworkManager.ServerClientId)
        {
            _clientSlots.Clear();
            _directCheckpoints.Clear();
            _nextSlotIndex = 1;
            AssignSlot(NetworkManager.ServerClientId, SpringPlayerPosition.Player1);
            return;
        }

        if (_clientSlots.Remove(clientId))
            RecenterSpawnedPlayers();
    }

    internal void SelectStart(Vector3? start)
    {
        _spawnLocked = false;
        _courseStart = start;
        _checkpoints.Clear();
        _directCheckpoints.Clear();
    }

    internal void LockSpawns() => _spawnLocked = true;

    bool IsDirectSession => OverworldSessionHandoff.Local is not { } handoff || handoff.Manager != _networkManager;

    internal void ReachCheckpoint(ulong clientId, int order, Vector3 position)
    {
        if (PlayerRoster.Local is { } roster)
        {
            var seat = roster.FindByClientId(clientId);
            if (seat.HasValue && (!_checkpoints.TryGetValue(seat.Value.PlayerId, out var saved) || order > saved.order))
                _checkpoints[seat.Value.PlayerId] = (order, position);
        }
        else if (IsDirectSession &&
                 (!_directCheckpoints.TryGetValue(clientId, out var direct) || order > direct.order))
        {
            _directCheckpoints[clientId] = (order, position);
        }
    }

    internal bool TryGetCheckpoint(ulong clientId, out Vector3 position)
    {
        if (PlayerRoster.Local is { } roster)
        {
            var seat = roster.FindByClientId(clientId);
            if (seat.HasValue && _checkpoints.TryGetValue(seat.Value.PlayerId, out var saved))
            {
                position = saved.position;
                return true;
            }
        }
        else if (IsDirectSession && _directCheckpoints.TryGetValue(clientId, out var direct))
        {
            position = direct.position;
            return true;
        }
        position = default;
        return false;
    }

    public bool TryGetRespawnPosition(ulong clientId, out Vector3 position)
    {
        if (TryGetCheckpoint(clientId, out position)) return true;
        if (_clientSlots.TryGetValue(clientId, out SpringPlayerPosition slot))
        {
            position = GetCenteredSpawnPosition(slot);
            return true;
        }

        position = default;
        return false;
    }
}
