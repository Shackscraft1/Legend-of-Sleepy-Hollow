using UnityEngine;

[RequireComponent(typeof(BoxCollider))]
public sealed class SpringLavaHazard : MonoBehaviour
{
    [SerializeField] SpringPlayerSpawnPositionHandler spawns;

    void OnTriggerEnter(Collider other)
    {
        var player = other.GetComponentInParent<SpringPlayerMovementInput>();
        if (player != null && player.IsServer && player.IsSpawned && !player.HasFinished &&
            spawns.TryGetRespawnPosition(player.OwnerClientId, out Vector3 position))
        {
            player.RespawnFromFall(position, other.bounds.center);
        }
    }
}
