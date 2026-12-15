using UnityEngine;

[RequireComponent(typeof(BoxCollider))]
public sealed class SpringCheckpoint : MonoBehaviour
{
    SpringPlayerSpawnPositionHandler _spawns;
    int _order;

    internal void Initialize(SpringPlayerSpawnPositionHandler spawns, int order)
    {
        _spawns = spawns;
        _order = order;
    }

    void OnTriggerEnter(Collider other)
    {
        var player = other.GetComponentInParent<SpringPlayerMovementInput>();
        if (player != null && player.IsServer && player.IsSpawned && !player.HasFinished)
            _spawns.ReachCheckpoint(player.OwnerClientId, _order, transform.position);
    }
}
