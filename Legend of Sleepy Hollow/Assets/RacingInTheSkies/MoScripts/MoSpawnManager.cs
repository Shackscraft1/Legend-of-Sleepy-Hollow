using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class MoSpawnManager : MonoBehaviour
{
    public Transform spawnpoint1;
    public Transform spawnpoint2;
    public Transform spawnpoint3;
    public Transform spawnpoint4;

    readonly Dictionary<ulong, int> clientSlots = new(PlayerRoster.MaxMinigamePlayers);
    readonly bool[] occupiedSlots = new bool[PlayerRoster.MaxMinigamePlayers];
    Transform[] spawnPoints;

    [SerializeField]
    NetworkManager networkManager;

    void Awake()
    {
        if (networkManager == null)
            networkManager = FindFirstObjectByType<NetworkManager>();

        spawnPoints = new[] { spawnpoint1, spawnpoint2, spawnpoint3, spawnpoint4 };
    }

    void OnEnable()
    {
        if (networkManager != null)
            networkManager.OnClientDisconnectCallback += HandleClientDisconnected;
    }

    void OnDisable()
    {
        if (networkManager != null)
            networkManager.OnClientDisconnectCallback -= HandleClientDisconnected;
    }

    internal bool TryGetSpawnPosition(ulong clientId, out Vector3 position)
    {
        if (!clientSlots.TryGetValue(clientId, out int slot))
        {
            slot = System.Array.IndexOf(occupiedSlots, false);
            if (slot < 0)
            {
                position = default;
                return false;
            }

            clientSlots.Add(clientId, slot);
            occupiedSlots[slot] = true;
        }

        position = spawnPoints[slot].position;
        return true;
    }

    internal void ReleaseSlot(ulong clientId)
    {
        if (clientSlots.Remove(clientId, out int slot))
            occupiedSlots[slot] = false;
    }

    void HandleClientDisconnected(ulong clientId)
    {
        if (clientId == NetworkManager.ServerClientId)
        {
            clientSlots.Clear();
            System.Array.Clear(occupiedSlots, 0, occupiedSlots.Length);
        }
        else
            ReleaseSlot(clientId);
    }
}
