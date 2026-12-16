using System.Collections;
using System.Collections.Generic;
using System.Text;
using TMPro;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

public class SkyboundGamemanager : NetworkBehaviour
{
    private enum Phase { Waiting, Countdown, Racing, Results, Returning }

    private sealed class Racer
    {
        public NetworkObject PlayerObject;
        public Transform Position;
        public PlayerRosterEntry Seat;
        public float Progress;
        public int FinishOrder;
        public int Points => FinishOrder != 0 ? 100 : PlayerRoster.DnfPoints(Progress);
    }

    public static SkyboundGamemanager Instance { get; private set; }
    internal bool IsGameStarted => raceActive.Value;
    internal bool IsMapReady => course != null;
    internal SkyboundCourse ActiveCourse => course;
    internal TextMeshProUGUI RankingsText => rankingsText;

    private const int RaceSeconds = 180;
    private const double ProgressSampleInterval = 0.2;
    [SerializeField] private ReturnToOverworld returnToOverworld;
    [SerializeField] private float returnToOverworldDelay = 10f;
    [SerializeField] private GameObject[] maps;
    [SerializeField] private SkyboundTimer timer;
    [SerializeField] private TextMeshProUGUI rankingsText;
    [SerializeField] private Material backdropMaterial;

    private readonly NetworkVariable<int> selectedMapIndex = new(-1);
    private readonly NetworkVariable<bool> raceActive = new(false);
    private readonly NetworkVariable<FixedString4096Bytes> rankings = new();
    private readonly Dictionary<int, Racer> racers = new();
    private SkyboundCourse[] courses;
    private int preparedCount;
    private SkyboundCourse course;
    private Phase phase;
    private int finishCount;
    private double deadline;
    private double nextSample;

    private void Awake()
    {
        if (Instance != null)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        courses = new SkyboundCourse[maps.Length];
        Loader.RegisterPreparation(this, () => (float)preparedCount / courses.Length);
    }

    private IEnumerator Start()
    {
        while (preparedCount < courses.Length)
        {
            SkyboundCourse next = maps[preparedCount].GetComponent<SkyboundCourse>();
            next.Initialize(backdropMaterial);
            courses[preparedCount++] = next;
            if (preparedCount < courses.Length) yield return null;
        }
        Debug.Log($"[SkyboundPreparation] {preparedCount} routes, checkpoints and backdrops ready (frame {Time.frameCount}).", this);
    }

    public override void OnDestroy()
    {
        if (Instance == this) Instance = null;
        base.OnDestroy();
    }

    public override void OnNetworkSpawn()
    {
        rankings.OnValueChanged += UpdateRankings;
        UpdateRankings(default, rankings.Value);
        if (!IsServer) return;

        phase = Phase.Waiting;
        finishCount = 0;
        nextSample = 0;
        racers.Clear();
        raceActive.Value = false;
        rankings.Value = default;
        timer.ShowRaceTime(RaceSeconds);
        selectedMapIndex.Value = Random.Range(0, maps.Length);
    }

    public override void OnNetworkDespawn()
    {
        rankings.OnValueChanged -= UpdateRankings;
        UpdateRankings(default, default);
        course = null;
        // In-scene NetworkObjects must be active when NGO scans the scene on the next host/join.
        foreach (GameObject map in maps)
            if (map != null) map.SetActive(true);
    }

    private void ApplyMapSelection(int mapIndex)
    {
        for (int i = 0; i < maps.Length; i++)
            maps[i].SetActive(i == mapIndex);

        course = courses[mapIndex];
    }

    private void Update()
    {
        if (!IsSpawned || preparedCount != courses.Length) return;
        // Do not deactivate either map underneath NGO's in-scene spawn pass.
        if (course == null && selectedMapIndex.Value >= 0)
            ApplyMapSelection(selectedMapIndex.Value);
        if (!IsServer || course == null) return;

        double now = Time.realtimeSinceStartupAsDouble;
        switch (phase)
        {
            case Phase.Waiting:
                if (now < nextSample) break;
                nextSample = now + ProgressSampleInterval;
                var handoff = OverworldSessionHandoff.Local;
                if (handoff != null && handoff.Manager == NetworkManager && !handoff.IsRoundReady) break;
                if (!CollectProgress(false, out _)) break;

                phase = Phase.Countdown;
                deadline = now + timer.CountdownSeconds;
                timer.ShowCountdown(Mathf.CeilToInt(timer.CountdownSeconds));
                break;
            case Phase.Countdown:
                if (now >= deadline)
                {
                    timer.ShowCountdown(0);
                    phase = Phase.Racing;
                    deadline = now + RaceSeconds;
                    nextSample = now;
                    raceActive.Value = true;
                }
                else
                    timer.ShowCountdown(SecondsLeft(now));
                break;
            case Phase.Racing:
                timer.ShowRaceTime(SecondsLeft(now));
                if (now >= deadline)
                {
                    CollectProgress(true, out _);
                    CompleteRace(now, true);
                }
                else if (now >= nextSample)
                {
                    nextSample = now + ProgressSampleInterval;
                    CollectProgress(true, out bool everyoneFinished);
                    if (everyoneFinished) CompleteRace(now, false);
                }
                break;
            case Phase.Results:
                if (now < deadline) break;
                phase = Phase.Returning;
                if (returnToOverworld != null)
                    returnToOverworld.ReturnToOverworldScene();
                else
                    PlayerRoster.ReturnToOverworld();
                break;
        }
    }

    private int SecondsLeft(double now) => Mathf.CeilToInt(Mathf.Max(0f, (float)(deadline - now)));

    internal Vector3 GetRandomSpawnPosition() => course.SpawnPoints.GetRandomSpawnPosition();

    internal void RegisterFinish(SkyboundFinishLine finish, SkyboundPlayerController player)
    {
        if (!IsServer || phase != Phase.Racing || finish != course.Finish ||
            Time.realtimeSinceStartupAsDouble >= deadline || !player.IsSpawned) return;

        var seat = PlayerRoster.Local?.FindByClientId(player.OwnerClientId);
        if (!seat.HasValue) return;
        Racer racer = GetRacer(seat.Value);
        if (racer.FinishOrder == 0) racer.FinishOrder = ++finishCount;
        PlayerRoster.Local.ReportRound(racer.Seat.PlayerId, racer.Points);
    }

    private Racer GetRacer(PlayerRosterEntry seat)
    {
        if (!racers.TryGetValue(seat.PlayerId, out Racer racer))
        {
            racer = new Racer { Seat = seat };
            racers.Add(seat.PlayerId, racer);
        }
        return racer;
    }

    private bool CollectProgress(bool samplePositions, out bool everyoneFinished)
    {
        var roster = PlayerRoster.Local;
        var clients = NetworkManager.ConnectedClientsList;
        bool allPresent = roster != null && clients.Count > 0;
        everyoneFinished = allPresent;
        if (!allPresent) return false;

        // A departing peer keeps their existing Racer keyed by stable PlayerId.
        // Only current peers count toward the early "everyone finished" condition.
        for (int i = 0; i < clients.Count; i++)
        {
            var client = clients[i];
            var playerObject = client.PlayerObject;
            var seat = roster.FindByClientId(client.ClientId);
            if (!seat.HasValue || playerObject == null || !playerObject.IsSpawned)
            {
                allPresent = everyoneFinished = false;
                continue;
            }

            Racer racer = GetRacer(seat.Value);
            if (racer.PlayerObject != playerObject)
            {
                racer.PlayerObject = playerObject;
                var player = playerObject.GetComponentInChildren<SkyboundPlayerController>();
                racer.Position = player != null ? player.transform : null;
            }

            if (racer.Position == null) allPresent = false;
            if (racer.FinishOrder != 0) continue;
            everyoneFinished = false;
            if (samplePositions && racer.Position != null)
            {
                racer.Progress = Mathf.Max(racer.Progress, course.ProgressAt(racer.Position.position));
                PlayerRoster.Local.ReportRound(racer.Seat.PlayerId, racer.Points);
            }
        }
        return allPresent;
    }

    private void CompleteRace(double now, bool timedOut)
    {
        // Close the finish gate before awarding points or publishing results.
        phase = Phase.Results;
        deadline = now + returnToOverworldDelay;
        raceActive.Value = false;

        var results = new List<Racer>(racers.Values);
        results.Sort((a, b) =>
        {
            int placement = b.Points.CompareTo(a.Points);
            if (placement != 0) return placement;
            return a.FinishOrder != 0
                ? a.FinishOrder.CompareTo(b.FinishOrder)
                : a.Seat.PlayerId.CompareTo(b.Seat.PlayerId);
        });

        var text = new StringBuilder(timedOut ? "Time's up\n\n" : "Race finished\n\n");
        for (int i = 0; i < results.Count; i++)
        {
            Racer racer = results[i];
            int points = racer.Points;
            PlayerRoster.Local.ReportRound(racer.Seat.PlayerId, points, final: true);
            string name = string.IsNullOrWhiteSpace(racer.Seat.Username)
                ? $"Player {racer.Seat.PlayerId}" : racer.Seat.Username.Trim();
            if (name.Length > 32) name = name.Substring(0, 32);
            text.Append(i + 1).Append(". ").Append(name).Append(" [")
                .Append(racer.Seat.Team).Append("]  ").Append(points);
            if (racer.FinishOrder == 0) text.Append("  (DNF)");
            text.AppendLine();
        }
        rankings.Value = new FixedString4096Bytes(text.ToString().TrimEnd());
    }

    private void UpdateRankings(FixedString4096Bytes previous, FixedString4096Bytes current)
    {
        if (rankingsText == null) return;
        bool show = current.Length > 0;
        rankingsText.transform.parent.gameObject.SetActive(show);
        if (show) rankingsText.SetText(current.ToString());
    }
}