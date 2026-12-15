using UnityEngine;

[RequireComponent(typeof(BoxCollider))]
public class FallRespawnTrigger : MonoBehaviour
{
    [SerializeField] SpringPlayerSpawnPositionHandler _spawnPositionHandler;
    Bounds _boardBounds;
    internal Bounds BoardBounds => _boardBounds;
    internal void SetBoardBounds(Bounds bounds) => _boardBounds = bounds;
    internal bool TryGetCheckpoint(ulong clientId, out Vector3 position)
    {
        position = default;
        return _spawnPositionHandler != null && _spawnPositionHandler.TryGetCheckpoint(clientId, out position);
    }

    void Awake()
    {
        BoxCollider volume = GetComponent<BoxCollider>();
        _boardBounds = volume.bounds;
        // This volume is an out-of-bounds fallback, not a physics obstacle.
        volume.enabled = false;

        if (_spawnPositionHandler == null)
            _spawnPositionHandler =
                FindFirstObjectByType<SpringPlayerSpawnPositionHandler>();

        if (_spawnPositionHandler == null)
        {
            Debug.LogError(
                "FallRespawnTrigger needs a SpringPlayerSpawnPositionHandler in the scene.",
                this);

            enabled = false;
        }
    }

    internal bool TryRespawnOutside(SpringPlayerMovementInput player)
    {
        if (!isActiveAndEnabled || _boardBounds.Contains(player.Body.worldCenterOfMass))
            return false;

        return _spawnPositionHandler.TryGetRespawnPosition(player.OwnerClientId, out Vector3 position) &&
            player.RespawnFromFall(position, player.Body.position);
    }
}