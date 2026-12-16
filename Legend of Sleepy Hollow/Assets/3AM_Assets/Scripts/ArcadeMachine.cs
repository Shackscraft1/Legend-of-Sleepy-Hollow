using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using Unity.Netcode;

public class ArcadeMachine : NetworkBehaviour
{
    [Header("ArcadeMachine Properties")]
    [SerializeField] private Transform monsterSpawnPoint;
    [SerializeField] private GameObject monster;

    private NetworkVariable<bool> machineFixed = new NetworkVariable<bool>(false);

    public bool AlreadyFixed => machineFixed.Value;

    [Header("Arcade Models")]
    [SerializeField] private GameObject inactiveArcade;
    [SerializeField] private GameObject activeArcade;

    [Header("Repair Properties")]
    internal const float RequiredRepair = 5f;
    private const float RepairAmount = 0.2f;
    private const float MinimumRepairTime = 5f;
    private const float StallDelay = 0.5f;
    private const float RepairReduction = 0.1f;
    private float lastRepairPress;
    private float repairStartTime;
    private readonly Dictionary<int, float> repairContributions = new();
    private readonly List<int> contributingPlayerIds = new();
    private float progressAtLastPress;

    private NetworkVariable<float> repairProgress = new NetworkVariable<float>(0f);
    private readonly NetworkVariable<bool> repairStalled = new(false);

    public float RepairProgress => repairProgress.Value;
    internal bool RepairStalled => repairStalled.Value;

    [Header("Monster Spawn Properties")]
    public float spawnTimer = 30f;
    private const float SpawnClearance = 5f;
    private NetworkObject activeMonster;

    [Header("Arcade Machine Audio")]
    [SerializeField] private AudioSource fixedSound;

    [Header("Other Variables")]
    private ArcadeGameManager gameManager;

    public override void OnNetworkSpawn()
    {
        machineFixed.OnValueChanged += UpdateArcadeModels;
        machineFixed.OnValueChanged += PlayFixedSound;

        UpdateArcadeModels(false, machineFixed.Value);

        if (!IsServer)
        {
            return;
        }

        gameManager = FindAnyObjectByType<ArcadeGameManager>();
    }

    public override void OnNetworkDespawn()
    {
        machineFixed.OnValueChanged -= UpdateArcadeModels;
        machineFixed.OnValueChanged -= PlayFixedSound;
        repairContributions.Clear();
        contributingPlayerIds.Clear();
        progressAtLastPress = 0f;
    }

    private void Update()
    {
        if (!IsServer || !IsSpawned || gameManager == null)
        {
            return;
        }

        if (!gameManager.GameStarted || gameManager.GameEnded || AlreadyFixed)
        {
            return;
        }

        if (repairProgress.Value > 0f && Time.time - lastRepairPress > StallDelay)
        {
            repairProgress.Value = Mathf.Max(0f, repairProgress.Value - RepairReduction * Time.deltaTime);
            repairStalled.Value = repairProgress.Value > 0f;
        }

        spawnTimer -= Time.deltaTime;

        if (spawnTimer <= 0f)
        {
            // Keep the scene's opening waves, but don't lose an entire wave to a full room.
            spawnTimer = SpawnMonster() ? 30f : Random.Range(1f, 3f);
        }
    }

    public bool SpawnMonster()
    {
        if (!IsServer || !IsSpawned || AlreadyFixed || gameManager == null || !gameManager.GameStarted || gameManager.GameEnded || monster == null || monsterSpawnPoint == null)
        {
            return false;
        }
        if (activeMonster != null && activeMonster.IsSpawned) return false;
        if (ArcadeMonster.SpawnedMonsters.Count >= ArcadeMonster.PopulationLimit) return false;

        Vector3 floor = monsterSpawnPoint.position;
        floor.y = transform.position.y;
        NavMeshAgent agent = monster.GetComponent<NavMeshAgent>();
        if (!NavMesh.SamplePosition(floor, out NavMeshHit hit, 1.5f, agent.areaMask)) return false;
        Vector3 spawnPosition = hit.position + Vector3.up * agent.baseOffset;

        foreach (ArcadePlayer player in ArcadePlayer.SpawnedPlayers)
        {
            if ((player.transform.position - spawnPosition).sqrMagnitude < SpawnClearance * SpawnClearance)
                return false;
        }

        activeMonster = Instantiate(monster, spawnPosition, monsterSpawnPoint.rotation).GetComponent<NetworkObject>();
        activeMonster.Spawn(destroyWithScene: true);

        return true;
    }

    public void RepairMachine(ulong clientId)
    {
        if (!IsServer || AlreadyFixed)
        {
            return;
        }

        if (gameManager == null || !gameManager.GameStarted || gameManager.GameEnded)
        {
            return;
        }

        var player = PlayerRoster.Local?.FindByClientId(clientId);
        if (!player.HasValue)
        {
            return;
        }

        float progress = repairProgress.Value;
        if (progress <= 0f)
        {
            repairStartTime = Time.time;
        }
        lastRepairPress = Time.time;
        repairStalled.Value = false;

        // Pace visible, credited work itself instead of filling the bar before a machine can finish.
        float elapsed = Time.time - repairStartTime;
        float limit = Mathf.Lerp(RepairAmount, RequiredRepair, elapsed / MinimumRepairTime);
        float newProgress = Mathf.Min(progress + RepairAmount, limit);
        if (elapsed >= MinimumRepairTime && Mathf.Approximately(newProgress, RequiredRepair))
        {
            newProgress = RequiredRepair;
        }

        if (progress <= 0f)
        {
            repairContributions.Clear();
            contributingPlayerIds.Clear();
        }
        else if (progress < progressAtLastPress)
        {
            // Decay removes the same fraction of each player's surviving progress.
            float remainingFraction = progress / progressAtLastPress;
            foreach (int id in contributingPlayerIds)
            {
                repairContributions[id] *= remainingFraction;
            }
        }

        int playerId = player.Value.PlayerId;
        if (!repairContributions.TryGetValue(playerId, out float contributed))
        {
            contributingPlayerIds.Add(playerId);
        }
        repairContributions[playerId] = contributed + (newProgress - progress);
        progressAtLastPress = newProgress;
        repairProgress.Value = newProgress;

        if (newProgress >= RequiredRepair)
        {
            machineFixed.Value = true;
            if (activeMonster != null && activeMonster.IsSpawned) activeMonster.Despawn();
            gameManager.RecordMachineRepair();
        }
    }

    internal void AddRepairShares(Dictionary<int, float> shares, Dictionary<int, int> repaired)
    {
        if (repairProgress.Value <= 0f || progressAtLastPress <= 0f) return;
        float scale = repairProgress.Value / (progressAtLastPress * RequiredRepair);
        foreach (var contribution in repairContributions)
        {
            shares.TryGetValue(contribution.Key, out float previous);
            shares[contribution.Key] = previous + contribution.Value * scale;
            if (AlreadyFixed && contribution.Value > 0f)
            {
                repaired.TryGetValue(contribution.Key, out int count);
                repaired[contribution.Key] = count + 1;
            }
        }
    }

    private void UpdateArcadeModels(bool oldValue, bool newValue)
    {
        if (inactiveArcade != null)
        {
            inactiveArcade.SetActive(!newValue);
        }

        if (activeArcade != null)
        {
            activeArcade.SetActive(newValue);
        }
    }

    private void PlayFixedSound(bool previousValue, bool newValue)
    {
        if (!previousValue && newValue && fixedSound != null)
        {
            fixedSound.Play();
        }
    }
}