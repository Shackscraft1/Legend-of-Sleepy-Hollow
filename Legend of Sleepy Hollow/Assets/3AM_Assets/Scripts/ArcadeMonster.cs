using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using Unity.Netcode;

public class ArcadeMonster : NetworkBehaviour
{
    internal static readonly HashSet<ArcadeMonster> SpawnedMonsters = new();

    [Header("Monster Properties")]
    [SerializeField] private float speed = 5f;
    private float detectionRange = 10f;
    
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

        monsterAgent.enabled = true;

        monsterAgent.speed = speed;

        ChangeDirection();
    }

    public override void OnNetworkDespawn()
    {
        SpawnedMonsters.Remove(this);
    }

    private void Update()
    {
        if (!IsServer || !IsSpawned)
        {
            return;
        }

        if (!monsterAgent.isOnNavMesh)
        {
            return;
        }

        if (!gameManager.GameStarted || gameManager.GameEnded)
        {
            monsterAgent.isStopped = true;

            return;
        }

        monsterAgent.isStopped = false;

        if (targetPlayer != null && !targetPlayer.CanBeCaught)
        {
            targetPlayer = null;

            ChangeDirection();
        }

        if (targetPlayer == null)
        {
            FindNearestPlayer();
        }

        if (targetPlayer != null)
        {
            ChasePlayer();
        }
        else
        {
            Roam();
        }
    }

    private void FindNearestPlayer()
    {
        float closestDistance = detectionRange * detectionRange;

        foreach (ArcadePlayer player in ArcadePlayer.SpawnedPlayers)
        {
            if (!player.CanBeCaught)
            {
                continue;
            }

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
        Vector3 playerPosition = player.transform.position + Vector3.up;

        Vector3 cameraView = monsterCamera.WorldToViewportPoint(playerPosition);

        if (cameraView.z <= 0f || cameraView.x < 0f || cameraView.x > 1f || cameraView.y < 0f || cameraView.y > 1f)
        {
            return false;
        }

        Vector3 direction = playerPosition - monsterCamera.transform.position;

        if (Physics.Raycast(monsterCamera.transform.position, direction.normalized, out RaycastHit hit, direction.magnitude, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            ArcadePlayer detectedPlayer = hit.collider.GetComponentInParent<ArcadePlayer>();

            return detectedPlayer == player;
        }

        return false;
    }

    private void ChasePlayer()
    {
        if (Time.time < nextChaseUpdate)
        {
            return;
        }
        nextChaseUpdate = Time.time + 0.15f;

        if (NavMesh.SamplePosition(targetPlayer.transform.position, out NavMeshHit hit, 3f, monsterAgent.areaMask))
        {
            monsterAgent.SetDestination(hit.position);
        }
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

    private void OnTriggerEnter(Collider other)
    {
        if (!IsServer || !IsSpawned || !gameManager.GameStarted || gameManager.GameEnded)
        {
            return;
        }

        ArcadePlayer player = other.GetComponentInParent<ArcadePlayer>();

        // Contact only counts after this monster has spotted and pursued the player.
        if (player != null && player == targetPlayer && player.CanBeCaught)
        {
            player.ActivateShield();
            targetPlayer = null;
            ChangeDirection();
        }
    }
}