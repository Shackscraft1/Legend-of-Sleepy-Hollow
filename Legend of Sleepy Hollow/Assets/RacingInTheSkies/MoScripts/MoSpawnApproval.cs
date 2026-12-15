using System;
using Unity.Netcode;
using UnityEngine;

// Selects a registered plane prefab and leaves spawning to Netcode's approved connection flow.
[DefaultExecutionOrder(100)]
public class MoSpawnApproval : MonoBehaviour
{
    [SerializeField] private NetworkManager networkManager;
    [SerializeField] private MoSpawnManager moSpawnManager;

    [SerializeField] NetworkObject ghostPlanePrefab;
    [SerializeField] NetworkObject mortalPlanePrefab;
    
    private Action<NetworkManager.ConnectionApprovalRequest, NetworkManager.ConnectionApprovalResponse> _previousCallback;

    private Action<NetworkManager.ConnectionApprovalRequest, NetworkManager.ConnectionApprovalResponse> _ourCallback;

    private void Awake()
    {
        if (networkManager == null)
            networkManager = FindFirstObjectByType<NetworkManager>();

        if (moSpawnManager == null)
            moSpawnManager = FindFirstObjectByType<MoSpawnManager>();
    }

    private void OnEnable()
    {
        if (networkManager == null)
        {
            Debug.LogError("MoSpawnApproval needs a NetworkManager.", this);
            return;
        }

        _previousCallback = networkManager.ConnectionApprovalCallback;
        _ourCallback = ApproveConnection;
        networkManager.ConnectionApprovalCallback = _ourCallback;
    }

    private void OnDisable()
    {
        if (networkManager != null &&
            networkManager.ConnectionApprovalCallback == _ourCallback)
        {
            networkManager.ConnectionApprovalCallback = _previousCallback;
        }
    }

    private void ApproveConnection(
        NetworkManager.ConnectionApprovalRequest request,
        NetworkManager.ConnectionApprovalResponse response)
    {
        if (!moSpawnManager.TryGetSpawnPosition(request.ClientNetworkId, out Vector3 position))
        {
            response.Approved = false;
            response.Reason = "The sky race has no open lanes.";
            return;
        }

        _previousCallback?.Invoke(request, response);
        if (_previousCallback != null && (!response.Approved || response.Pending))
        {
            moSpawnManager.ReleaseSlot(request.ClientNetworkId);
            return;
        }

        var player = PlayerRoster.Local?.FindByClientId(request.ClientNetworkId);
        NetworkObject prefab = player.HasValue
            ? player.Value.Team == GameTeam.Ghost ? ghostPlanePrefab : mortalPlanePrefab
            : position.z > 0f ? ghostPlanePrefab : mortalPlanePrefab;
        response.Approved = true;
        response.CreatePlayerObject = true;
        response.PlayerPrefabHash = prefab.PrefabIdHash;
        response.Position = position;
        response.Rotation = Quaternion.identity;
    }
}