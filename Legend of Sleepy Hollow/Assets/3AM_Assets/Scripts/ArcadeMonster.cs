using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using Unity.Netcode;

public class ArcadeMonster : NetworkBehaviour
{
    internal static readonly HashSet<ArcadeMonster> SpawnedMonsters = new();
    internal static int PopulationLimit => Mathf.Min(2 * ArcadePlayer.SpawnedPlayers.Count, 6);

    [Header("Monster Properties")]
    [SerializeField] private float speed = 5f;
    private const float DetectionRange = 10f;
    private const float ChaseDuration = 8f;
    private const float Lifetime = 25f;
    
    [Header("Monster Camera")]
    [SerializeField] private Camera monsterCamera;
    
    [Header("Arcade Map")]
    [SerializeField] private Transform arcadeMap;
    
    [Header("Other Variables")]
    private ArcadeGameManager gameManager;

    private NavMeshAgent monsterAgent;

    private ArcadePlayer targetPlayer;

    private float changeDirectionTimer = 3f;
    private float nextChaseUpdate;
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
        despawnAt = Time.time + Lifetime;

        monsterAgent.enabled = true;

        monsterAgent.speed = speed;

        ChangeDirection();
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

        if (!gameManager.GameStarted)
        {
            monsterAgent.isStopped = true;

            return;
        }

        monsterAgent.isStopped = false;

        if (Time.time >= nextChaseUpdate)
        {
            nextChaseUpdate = Time.time + 0.15f;
            UpdatePursuit();
        }

        if (targetPlayer == null)
        {
            Roam();
        }
    }

    private void UpdatePursuit()
    {
        if (targetPlayer == null)
        {
            FindNearestPlayer();
            if (targetPlayer == null) return;

            targetPlayer.SetPursuer(this);
            chaseUntil = Time.time + ChaseDuration;
        }
        else if (!CanContinuePursuit())
        {
            StopPursuit();
            return;
        }

        if (!NavMesh.SamplePosition(targetPlayer.transform.position, out NavMeshHit hit, 3f, monsterAgent.areaMask) ||
            !monsterAgent.SetDestination(hit.position))
        {
            StopPursuit();
        }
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

        targetPlayer.SetPursuer(null);
        targetPlayer = null;
        if (monsterAgent.isOnNavMesh) monsterAgent.ResetPath();
        changeDirectionTimer = 0f;
    }

    private void FindNearestPlayer()
    {
        float closestDistance = DetectionRange * DetectionRange;

        foreach (ArcadePlayer player in ArcadePlayer.SpawnedPlayers)
        {
            float distance = (transform.position - player.transform.position).sqrMagnitude;

            if (distance < closestDistance && CanSeePlayer(player))
            {
                closestDistance = distance;

                targetPlayer = player;
            }
        }
    }

    private bool CanSeePlayer(ArcadePlayer player)
    {
        if (!player.CanBePursuedBy(this)) return false;

        Vector3 cameraView = monsterCamera.WorldToViewportPoint(player.transform.position);

        if (cameraView.z <= 0f || cameraView.x < 0f || cameraView.x > 1f || cameraView.y < 0f || cameraView.y > 1f)
        {
            return false;
        }

        return HasLineOfSight(player);
    }

    private bool HasLineOfSight(ArcadePlayer player)
    {
        // Both actor roots are at torso height. A camera-to-head ray clears the arcade tables.
        return !Physics.Linecast(transform.position, player.transform.position, out RaycastHit hit,
                   Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
               hit.collider.GetComponentInParent<ArcadePlayer>() == player;
    }

    private void Roam()
    {
        changeDirectionTimer -= Time.deltaTime;

        if (changeDirectionTimer <= 0f || (!monsterAgent.pathPending && monsterAgent.remainingDistance <= 0.5f))
        {
            ChangeDirection();
        }
    }

    private void ChangeDirection()
    {
        if (!monsterAgent.isOnNavMesh)
        {
            return;
        }

        float randomX = Random.Range(-15f, 15f);
        float randomZ = Random.Range(-15f, 15f);

        Vector3 randomPosition = transform.position + new Vector3(randomX, 0f, randomZ);

        if (NavMesh.SamplePosition(randomPosition, out NavMeshHit hit, 10f, monsterAgent.areaMask))
        {
            monsterAgent.SetDestination(hit.position);
        }

        changeDirectionTimer = 3f;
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