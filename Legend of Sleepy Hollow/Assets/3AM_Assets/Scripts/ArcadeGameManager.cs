using UnityEngine;
using Unity.Netcode;
using System.Collections;
using System.Collections.Generic;
using TMPro;

public class ArcadeGameManager : NetworkBehaviour
{
    [Header("Network Buttons UI")]
    [SerializeField] private GameObject networkButtonsUI;

    [Header("Default UI")]
    [SerializeField] private GameObject defaultUI;
    [SerializeField] private TextMeshProUGUI gameTimerTMP;
    [SerializeField] private TextMeshProUGUI repairedMachinesTMP;

    [Header("Spectator Camera")]
    [SerializeField] private GameObject spectateCamera;

    [Header("Notifications")]
    [SerializeField] private TextMeshProUGUI gameWonTMP;
    [SerializeField] private TextMeshProUGUI gameLoseTMP;
    [SerializeField] private TextMeshProUGUI shieldNotice;

    [Header("Game Properties")]
    public int requiredPlayers = 1;
    public const float GameDuration = 180f;

    [Header("Arcade Player Prefabs")]
    [SerializeField] private GameObject mortalPrefab;
    [SerializeField] private GameObject ghostPrefab;

    [Header("Arcade Spawn Points")]
    [SerializeField] private Transform mortalSpawnPoint;
    [SerializeField] private Transform ghostSpawnPoint;

    [Header("Game Audio")]
    [SerializeField] private AudioSource arcadeMusic;
    [SerializeField] private AudioSource winTheme;
    [SerializeField] private AudioSource loseTheme;

    [Header("Overworld Return Properties")]
    [SerializeField] private float returnDelay = 5f;

    [Header("Other Variables")]
    private bool endThemePlayed = false;
    private int displayedSeconds = -1;
    private int displayedMachines = -1;
    private int displayedTotalMachines = -1;
    private float remainingTime;
    private int displayedShieldSeconds;
    private int displayedRecoverySeconds;
    private bool localPlayerSpawned = false;
    private bool returningToOverworld = false;

    private HashSet<ulong> spawnedPlayers = new HashSet<ulong>();
    private readonly Dictionary<int, float> repairShares = new();
    private readonly Dictionary<int, int> repaired = new();
    private float nextScoreUpdate;
    internal ArcadeMachine[] Machines { get; private set; }

    private NetworkVariable<int> totalMachines = new NetworkVariable<int>(0);
    private NetworkVariable<int> fixedMachines = new NetworkVariable<int>(0);

    private NetworkVariable<float> gameTimer = new NetworkVariable<float>(GameDuration);

    private NetworkVariable<bool> gameStarted = new NetworkVariable<bool>(false);
    private NetworkVariable<bool> gameEnded = new NetworkVariable<bool>(false);
    private NetworkVariable<bool> gameWon = new NetworkVariable<bool>(false);

    public bool GameStarted => gameStarted.Value;
    public bool GameEnded => gameEnded.Value;
    public bool GameWon => gameWon.Value;

    private void Awake()
    {
        Machines = FindObjectsByType<ArcadeMachine>(FindObjectsSortMode.None);
        networkButtonsUI.SetActive(false);
        defaultUI.SetActive(false);
        spectateCamera.SetActive(false);

        gameWonTMP.gameObject.SetActive(false);
        gameLoseTMP.gameObject.SetActive(false);
        shieldNotice.gameObject.SetActive(false);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        if (IsServer)
        {
            gameTimer.Value = GameDuration;
            remainingTime = GameDuration;

            totalMachines.Value = Machines.Length;
        }
    }

    public override void OnNetworkDespawn()
    {
        StopAllCoroutines();

        spawnedPlayers.Clear();
        repairShares.Clear();

        localPlayerSpawned = false;
        returningToOverworld = false;
        UpdateShieldNotice(0);
        endThemePlayed = false;

        base.OnNetworkDespawn();
    }

    private void Update()
    {
        if (!IsSpawned)
        {
            return;
        }

        if (IsServer && !gameEnded.Value)
        {
            SpawnArcadePlayers();

            if (!gameStarted.Value)
            {
                if (AllPlayersSpawned())
                {
                    gameStarted.Value = true;

                }
            }

            if (gameStarted.Value)
            {
                remainingTime = Mathf.Max(0f, remainingTime - Time.deltaTime);
                gameTimer.Value = Mathf.CeilToInt(remainingTime);
                if (remainingTime <= 0f)
                {
                    FinishRound(false);
                }
                else if (Time.time >= nextScoreUpdate)
                {
                    nextScoreUpdate = Time.time + 0.25f;
                    PublishScores(false);
                }
            }
        }

        UpdateLocalPlayerPresentation();

        GameEndAudio();

        UpdateGameUI();

        CheckReturnToOverworld();
    }

    private void SpawnArcadePlayers()
    {
        if (!IsServer || PlayerRoster.Local == null)
        {
            return;
        }

        foreach (ulong clientId in NetworkManager.Singleton.ConnectedClientsIds)
        {
            if (spawnedPlayers.Contains(clientId))
            {
                continue;
            }

            var playerEntry = PlayerRoster.Local.FindByClientId(clientId);

            if (!playerEntry.HasValue)
            {
                continue;
            }

            bool isMortal = playerEntry.Value.Team == GameTeam.Mortal;

            GameObject playerPrefab = isMortal ? mortalPrefab : ghostPrefab;

            Transform spawnPoint = isMortal ? mortalSpawnPoint : ghostSpawnPoint;


            NetworkObject oldPlayer = NetworkManager.Singleton.ConnectedClients[clientId].PlayerObject;

            if (oldPlayer != null && oldPlayer.IsSpawned)
            {
                oldPlayer.Despawn(true);
            }

            GameObject newPlayer = Instantiate(playerPrefab, spawnPoint.position, spawnPoint.rotation);

            newPlayer.GetComponent<NetworkObject>().SpawnAsPlayerObject(clientId, true);

            spawnedPlayers.Add(clientId);
        }
    }

    private bool AllPlayersSpawned()
    {
        if (OverworldSessionHandoff.Local is { } handoff &&
            handoff.Manager == NetworkManager && !handoff.IsRoundReady) return false;

        if (NetworkManager.Singleton.ConnectedClientsIds.Count < requiredPlayers)
        {
            return false;
        }

        foreach (ulong clientId in NetworkManager.Singleton.ConnectedClientsIds)
        {
            if (!spawnedPlayers.Contains(clientId))
            {
                return false;
            }

            NetworkObject player = NetworkManager.Singleton.ConnectedClients[clientId].PlayerObject;

            if (player == null || !player.IsSpawned)
            {
                return false;
            }
        }

        return true;
    }

    private void UpdateGameUI()
    {
        defaultUI.SetActive(gameStarted.Value || gameEnded.Value);

        int remainingSeconds = Mathf.FloorToInt(gameTimer.Value);
        if (remainingSeconds != displayedSeconds)
        {
            displayedSeconds = remainingSeconds;
            gameTimerTMP.text = $"{remainingSeconds / 60:00}:{remainingSeconds % 60:00}";
        }

        if (fixedMachines.Value != displayedMachines || totalMachines.Value != displayedTotalMachines)
        {
            displayedMachines = fixedMachines.Value;
            displayedTotalMachines = totalMachines.Value;
            repairedMachinesTMP.SetText("Machines Fixed: {0}/{1}", displayedMachines, displayedTotalMachines);
        }

        gameWonTMP.gameObject.SetActive(gameEnded.Value && gameWon.Value);

        gameLoseTMP.gameObject.SetActive(gameEnded.Value && !gameWon.Value);
    }

    private void UpdateShieldNotice(int seconds, int recoverySeconds = 0)
    {
        if (seconds == displayedShieldSeconds && recoverySeconds == displayedRecoverySeconds)
        {
            return;
        }

        displayedShieldSeconds = seconds;
        displayedRecoverySeconds = recoverySeconds;
        if (recoverySeconds > 0)
        {
            shieldNotice.SetText("CAUGHT! RESPAWNING: {0}s", recoverySeconds);
        }
        else if (seconds > 0)
        {
            shieldNotice.SetText("SHIELD ACTIVE: {0}s", seconds);
        }

        shieldNotice.gameObject.SetActive(seconds > 0 || recoverySeconds > 0);
    }

    private void UpdateLocalPlayerPresentation()
    {
        if (!IsSpawned || !IsClient || !GameStarted)
        {
            spectateCamera.SetActive(false);
            UpdateShieldNotice(0);

            return;
        }

        var player = NetworkManager.LocalClient?.PlayerObject;
        if (player != null && player.IsSpawned && player.TryGetComponent(out ArcadePlayer arcadePlayer))
        {
            localPlayerSpawned = true;
            spectateCamera.SetActive(false);
            UpdateShieldNotice(GameEnded ? 0 : arcadePlayer.ShieldSecondsRemaining,
                GameEnded ? 0 : arcadePlayer.RecoverySecondsRemaining);
            return;
        }

        spectateCamera.SetActive(localPlayerSpawned);
        UpdateShieldNotice(0);
    }

    private void GameEndAudio()
    {
        if (!gameEnded.Value || endThemePlayed)
        {
            return;
        }

        endThemePlayed = true;

        arcadeMusic.Stop();

        if (gameWon.Value)
        {
            gameWonTMP.text = "WINNERS\nAll Arcade Machines FIXED!";
            gameWonTMP.fontSize = 100;
            winTheme.Play();
        }
        else
        {
            loseTheme.Play();
        }

        if (IsClient)
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
    }

    internal void RecordMachineRepair()
    {
        if (!IsServer || !GameStarted || GameEnded)
        {
            return;
        }

        fixedMachines.Value++;
        if (fixedMachines.Value >= totalMachines.Value)
        {
            FinishRound(true);
        }
    }

    private void FinishRound(bool won)
    {
        if (GameEnded)
        {
            return;
        }

        gameWon.Value = won;
        gameEnded.Value = true;
        PublishScores(true);
    }

    private void PublishScores(bool final)
    {

        if (totalMachines.Value == 0)
        {
            return;
        }

        repairShares.Clear();
        repaired.Clear();
        foreach (ulong clientId in spawnedPlayers)
            if (PlayerRoster.Local.FindByClientId(clientId) is { } player)
                repairShares[player.PlayerId] = 0f;
        foreach (ArcadeMachine machine in Machines)
            machine.AddRepairShares(repairShares, repaired);

        // Solo has a fixed objective. In a contest, compare surviving repair
        // work (including partial machines) with the best player's contribution.
        float target = totalMachines.Value;
        if (spawnedPlayers.Count > 1)
        {
            target = 0f;
            foreach (var contribution in repairShares)
                target = Mathf.Max(target, contribution.Value);
        }

        foreach (var contribution in repairShares)
        {
            int points = PlayerRoster.ProgressPoints(contribution.Value, target);
            repaired.TryGetValue(contribution.Key, out int count);
            PlayerRoster.Local.ReportRound(contribution.Key, points, PlayerRoster.RoundStat.Machines, count, final);
        }
    }

    private void CheckReturnToOverworld()
    {
        if (!IsSpawned || !IsServer || !gameEnded.Value || returningToOverworld)
        {
            return;
        }

        returningToOverworld = true;

        StartCoroutine(ReturnToOverworld());
    }

    private IEnumerator ReturnToOverworld()
    {
        yield return new WaitForSecondsRealtime(returnDelay);

        if (!IsSpawned || !IsServer)
        {
            yield break;
        }

        if (PlayerRoster.Local == null || !PlayerRoster.Local.IsSpawned)
        {

            returningToOverworld = false;

            yield break;
        }

        Time.timeScale = 1f;

        PlayerRoster.ReturnToOverworld();
    }
}