using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using Unity.Netcode;

public class ArcadeMonster : NetworkBehaviour
{
    internal static readonly HashSet<ArcadeMonster> SpawnedMonsters = new();
    internal static int PopulationLimit => ArcadePlayer.SpawnedPlayers.Count == 0 ? 0 : 6;

    [Header("Monster Properties")]
    [SerializeField] private float speed = 5f;
    private const float DetectionRange = 10f;
    private const float ChaseDuration = 8f;
    private const float PatrolSpeedFactor = 0.65f;
    
    [Header("Monster Camera")]
    [SerializeField] private Camera monsterCamera;
    
    [Header("Arcade Map")]
    [SerializeField] private Transform arcadeMap;
    
    [Header("Other Variables")]
    private ArcadeGameManager gameManager;

    private NavMeshAgent monsterAgent;

    private ArcadePlayer targetPlayer;

    private NavMeshPath route;
    private Vector3 lastTargetPosition;
    private Vector3 retreatDirection;
    private Vector3 lastPosition;
    private float nextProgressCheck;
    private float nextDecision;
    private float chaseUntil;
    private float despawnAt;

    private void Awake()
    {
        monsterAgent = GetComponent<NavMeshAgent>();

        // The NavMeshAgent moves the ghost; contact must not push the player.
        GetComponent<Rigidbody>().useGravity = false;
        GetComponent<BoxCollider>().isTrigger = true;

        monsterAgent.enabled = false;

        monsterCamera.enabled = false;
    }

    public override void OnNetworkSpawn()
    {
        SpawnedMonsters.Add(this);
        if (!IsServer)
        {
            return;
        }

        gameManager = FindAnyObjectByType<ArcadeGameManager>();
        despawnAt = Time.time + Random.Range(25f, 30f);
        route = new NavMeshPath();
        lastPosition = transform.position;
        nextProgressCheck = Time.time + 1.25f;

        // Match the baked clearance and contact box, not the width of the ghost sprite.
        GetComponent<Rigidbody>().isKinematic = true;
        monsterAgent.radius = 0.5f;
        monsterAgent.avoidancePriority = 40 + (int)(NetworkObjectId % 20);
        monsterAgent.angularSpeed = 360f;
        monsterAgent.acceleration = 16f;
        monsterAgent.speed = speed * PatrolSpeedFactor;
        monsterAgent.enabled = true;
    }

    public override void OnNetworkDespawn()
    {
        SpawnedMonsters.Remove(this);
        StopPursuit();
    }

    private void Update()
    {
        if (!IsServer || !IsSpawned)
        {
            return;
        }

        if (gameManager == null || gameManager.GameEnded || Time.time >= despawnAt ||
            !monsterAgent.isOnNavMesh || (targetPlayer == null && SpawnedMonsters.Count > PopulationLimit))
        {
            NetworkObject.Despawn();
            return;
        }

        if (Time.time < nextDecision) return;
        nextDecision = Time.time + 0.15f;
        if (monsterAgent.isStopped == gameManager.GameStarted)
            monsterAgent.isStopped = !gameManager.GameStarted;
        if (!gameManager.GameStarted) return;

        bool stalled = false;
        if (Time.time >= nextProgressCheck)
        {
            stalled = (transform.position - lastPosition).sqrMagnitude < 0.25f;
            lastPosition = transform.position;
            nextProgressCheck = Time.time + 1.25f;
        }

        bool onRoute = monsterAgent.hasPath && monsterAgent.pathStatus == NavMeshPathStatus.PathComplete;
        if (targetPlayer != null)
        {
            if (!stalled && HasPursuitSlot() && CanContinuePursuit())
            {
                Vector3 position = targetPlayer.transform.position;
                if (onRoute && (position - lastTargetPosition).sqrMagnitude < 0.16f) return;
                if (TrySetRoute(position))
                {
                    lastTargetPosition = position;
                    return;
                }
            }
            StopPursuit();
        }
        else
        {
            ArcadePlayer player = HasPursuitSlot() ? FindNearestPlayer() : null;
            if (player != null && TrySetRoute(player.transform.position))
            {
                targetPlayer = player;
                player.SetPursuer(this);
                lastTargetPosition = player.transform.position;
                monsterAgent.speed = speed;
                chaseUntil = Time.time + ChaseDuration;
                return;
            }
            if (!stalled && onRoute && monsterAgent.remainingDistance > 0.6f) return;
        }

        Patrol();
    }

    // Keep part of each wave patrolling even when several players are in sight.
    private bool HasPursuitSlot()
    {
        int slots = (SpawnedMonsters.Count + 1) / 2;
        foreach (ArcadeMonster ghost in SpawnedMonsters)
        {
            if (ghost != this && ghost.targetPlayer != null && --slots == 0) return false;
        }
        return true;
    }

    private bool CanContinuePursuit()
    {
        return Time.time < chaseUntil && Time.time < despawnAt && targetPlayer.CanBePursuedBy(this) &&
            (targetPlayer.transform.position - transform.position).sqrMagnitude <= DetectionRange * DetectionRange &&
            HasLineOfSight(targetPlayer);
    }

    internal void StopPursuit()
    {
        if (targetPlayer == null) return;

        retreatDirection = transform.position - targetPlayer.transform.position;
        retreatDirection.y = 0f;
        targetPlayer.SetPursuer(null);
        targetPlayer = null;
        if (monsterAgent.isOnNavMesh) monsterAgent.ResetPath();
        monsterAgent.speed = speed * PatrolSpeedFactor;
    }

    private ArcadePlayer FindNearestPlayer()
    {
        ArcadePlayer nearest = null;
        float closestDistance = DetectionRange * DetectionRange;

        foreach (ArcadePlayer player in ArcadePlayer.SpawnedPlayers)
        {
            Vector3 offset = player.transform.position - transform.position;
            float distance = offset.sqrMagnitude;
            if (distance >= closestDistance || !player.CanBePursuedBy(this)) continue;

            // Fixed sight cone, independent of the host's screen aspect ratio.
            if (Vector3.Dot(transform.forward, offset.normalized) < 0.6f || !HasLineOfSight(player)) continue;
            closestDistance = distance;
            nearest = player;
        }
        return nearest;
    }

    private bool HasLineOfSight(ArcadePlayer player)
    {
        // Both actor roots are at torso height. A camera-to-head ray clears the arcade tables.
        return !Physics.Linecast(transform.position, player.transform.position, out RaycastHit hit,
                   Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
               hit.collider.GetComponentInParent<ArcadePlayer>() == player;
    }

    private bool TrySetRoute(Vector3 point)
    {
        // Sample at floor level so a cabinet or tabletop cannot steal the destination.
        point.y = transform.position.y - monsterAgent.baseOffset;
        return NavMesh.SamplePosition(point, out NavMeshHit hit, 1.25f, monsterAgent.areaMask) &&
               monsterAgent.CalculatePath(hit.position, route) &&
               route.status == NavMeshPathStatus.PathComplete && monsterAgent.SetPath(route);
    }

    private void Patrol()
    {
        Vector3 heading = retreatDirection.sqrMagnitude > 0.01f ? retreatDirection.normalized : transform.forward;
        retreatDirection = Vector3.zero;
        for (int i = 0; i < 6; i++)
        {
            // Prefer a forward leg (away from a lost player), then widen out of dead ends.
            float angle = i < 3 ? Random.Range(-65f, 65f) : Random.Range(-180f, 180f);
            Vector3 direction = Quaternion.Euler(0f, angle, 0f) * heading;
            if (TrySetRoute(transform.position + direction * Random.Range(6f, 13f))) return;
        }
    }

    private void OnTriggerStay(Collider other)
    {
        if (!IsServer || !IsSpawned || targetPlayer == null || !gameManager.GameStarted || gameManager.GameEnded)
        {
            return;
        }

        ArcadePlayer player = other.GetComponentInParent<ArcadePlayer>();

        if (player != targetPlayer) return;

        // Physics can run between sight checks. Never catch through cover or after a chase expires.
        if (CanContinuePursuit()) player.TryCatch();
        StopPursuit();
    }
}