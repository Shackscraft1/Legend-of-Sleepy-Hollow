using System.Collections.Generic;
using UnityEngine;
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
    private float requiredRepair = 5f;
    private float repairAmount = 0.2f;
    private float repairReduction = 0.1f;
    private float lastRepairPress;
    private float repairStartTime;
    private readonly Dictionary<int, float> repairContributions = new();
    private readonly List<int> contributingPlayerIds = new();
    private float progressAtLastPress;

    private NetworkVariable<float> repairProgress = new NetworkVariable<float>(0f);

    public float RepairProgress => repairProgress.Value;

    [Header("Monster Spawn Properties")]
    public float spawnTimer = 30f;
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

        if (repairProgress.Value > 0f && Time.time - lastRepairPress > 0.5f)
        {
            repairProgress.Value = Mathf.Max(0f, repairProgress.Value - repairReduction * Time.deltaTime);
        }

        spawnTimer -= Time.deltaTime;

        if (spawnTimer <= 0f)
        {
            SpawnMonster();

            spawnTimer = 30f;
        }
    }

    public bool SpawnMonster()
    {
        if (!IsServer || !IsSpawned || AlreadyFixed || gameManager == null || !gameManager.GameStarted || gameManager.GameEnded || monster == null || monsterSpawnPoint == null)
        {
            return false;
        }
        if (activeMonster != null && activeMonster.IsSpawned) return false;

        activeMonster = Instantiate(monster, monsterSpawnPoint.position, monsterSpawnPoint.rotation).GetComponent<NetworkObject>();
        activeMonster.Spawn();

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

        if (repairProgress.Value <= 0f || Time.time - lastRepairPress > 0.5f)
        {
            repairStartTime = Time.time;
        }

        lastRepairPress = Time.time;

        float repairTime = Time.time - repairStartTime;
        float progress = repairProgress.Value;
        float limit = repairTime < 5f ? requiredRepair - 0.01f : requiredRepair;
        float newProgress = Mathf.Min(progress + repairAmount, limit);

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

        if (repairProgress.Value >= requiredRepair && repairTime >= 5f)
        {
            machineFixed.Value = true;
            gameManager.RecordMachineRepair(repairContributions, requiredRepair);
            repairContributions.Clear();
            contributingPlayerIds.Clear();
        }
    }

    internal void AddPartialRepairShares(Dictionary<int, float> shares)
    {
        if (AlreadyFixed || repairProgress.Value <= 0f || progressAtLastPress <= 0f) return;
        float scale = repairProgress.Value / (progressAtLastPress * requiredRepair);
        foreach (var contribution in repairContributions)
        {
            shares.TryGetValue(contribution.Key, out float previous);
            shares[contribution.Key] = previous + contribution.Value * scale;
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