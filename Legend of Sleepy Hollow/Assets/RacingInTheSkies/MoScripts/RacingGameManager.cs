using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;

[DefaultExecutionOrder(-10)]
public class RacingGameManager : NetworkBehaviour
{
    enum Phase : byte { Waiting, Countdown, Racing, Results }

    [SerializeField] TMP_Text statusText;
    [SerializeField] CountdownToRace countdownToRace;
    [SerializeField] FinishLineTrigger finishLine;
    [SerializeField] RaceCourse course;
    [SerializeField, Min(1)] float raceDuration = 90f;
    [SerializeField, Min(1)] float returnDelay = 10f;

    sealed class Racer
    {
        public PlaneController Plane;
        public Vector3 LastPosition;
        public float BestProgress;
        public int LastPreview = -1;
        public int Score = PlaneController.Racing;
    }

    readonly Dictionary<int, Racer> racers = new(PlayerRoster.MaxPlayers);
    readonly NetworkVariable<Phase> phase = new();
    readonly NetworkVariable<double> deadline = new();
    readonly NetworkVariable<int> nonFinishers = new();
    Phase displayedPhase;
    int displayedSeconds = -1;
    bool refreshRacers;
    bool returning;
    bool courseStatusDisplayed;
    PlaneController localPlane;

    internal static RacingGameManager Active { get; private set; }
    internal bool IsRaceStarted => course.IsReady && phase.Value == Phase.Racing;

    void Awake()
    {
        Active = this;
    }

    public override void OnDestroy()
    {
        if (Active == this)
            Active = null;
        base.OnDestroy();
    }

    public override void OnNetworkSpawn()
    {
        displayedSeconds = -1;
        if (IsServer)
        {
            deadline.Value = 0;
            nonFinishers.Value = 0;
            phase.Value = Phase.Waiting;
            NetworkManager.OnClientConnectedCallback += OnConnected;
        }
    }

    public override void OnNetworkDespawn()
    {
        if (IsServer)
            NetworkManager.OnClientConnectedCallback -= OnConnected;
        racers.Clear();
        returning = false;
        countdownToRace.Stop();
        statusText.text = "Waiting for racers";
        finishLine.ShowResult(PlaneController.Racing);
    }

    internal void SetLocalPlane(PlaneController plane)
    {
        localPlane = plane;
    }

    internal void RemoveLocalPlane(PlaneController plane)
    {
        if (localPlane == plane)
            localPlane = null;
    }

    void OnConnected(ulong _) => refreshRacers = true;

    bool RoundReady()
    {
        var handoff = OverworldSessionHandoff.Local;
        return handoff == null || handoff.Manager != NetworkManager || handoff.IsRoundReady;
    }

    void Update()
    {
        if (!courseStatusDisplayed && course.PreparationFinished)
        {
            statusText.text = course.IsReady ? "Waiting for racers" : "Race course unavailable";
            courseStatusDisplayed = true;
        }
        if (!IsSpawned || !course.IsReady || Loader.IsPreparing(gameObject.scene))
            return;

        double now = NetworkManager.ServerTime.Time;
        if (IsServer && !NetworkManager.ShutdownInProgress)
        {
            if (phase.Value == Phase.Waiting && RoundReady() && NetworkManager.ConnectedClientsIds.Count > 0
                && PlayerRoster.Local is { IsSpawned: true })
            {
                SetPhase(Phase.Countdown, now + countdownToRace.Duration);
            }
            else if (phase.Value == Phase.Countdown)
            {
                if (!RoundReady())
                    SetPhase(Phase.Waiting, 0);
                else if (now >= deadline.Value && RegisterConnectedRacers())
                    SetPhase(Phase.Racing, now + raceDuration);
            }
            else if (phase.Value == Phase.Racing || phase.Value == Phase.Results)
            {
                if (refreshRacers)
                {
                    RegisterConnectedRacers();
                    refreshRacers = false;
                }

                if (phase.Value == Phase.Results && !returning && now >= deadline.Value && RoundReady())
                {
                    returning = true;
                    PlayerRoster.ReturnToOverworld();
                }
            }
        }

        if (IsClient)
            UpdateDisplay(now);
    }

    void FixedUpdate()
    {
        if (!IsSpawned || !IsServer || !IsRaceStarted)
            return;

        double now = NetworkManager.ServerTime.Time;
        bool expired = now >= deadline.Value;
        bool racing = false;

        foreach (var entry in racers)
        {
            Racer racer = entry.Value;
            if (racer.Score != PlaneController.Racing || racer.Plane == null || !racer.Plane.IsSpawned)
                continue;

            Vector3 position = racer.Plane.Position;
            racer.BestProgress = Mathf.Max(racer.BestProgress, course.Progress(position.x));
            if (!expired && finishLine.CrossedForward(racer.LastPosition, position))
                SetResult(entry.Key, racer, 100);
            else
            {
                racing = true;
                int points = PlayerRoster.DnfPoints(racer.BestProgress);
                if (points != racer.LastPreview)
                {
                    racer.LastPreview = points;
                    PlayerRoster.Local.ReportRound(entry.Key, points);
                }
            }

            racer.LastPosition = position;
        }

        if (racing && !expired)
            return;

        int didNotFinish = 0;
        foreach (var entry in racers)
        {
            if (entry.Value.Score == PlaneController.Racing)
                SetResult(entry.Key, entry.Value, PlayerRoster.DnfPoints(entry.Value.BestProgress));
            if (entry.Value.Score < 100) didNotFinish++;
        }
        nonFinishers.Value = didNotFinish;

        SetPhase(Phase.Results, now + returnDelay);
    }

    bool RegisterConnectedRacers()
    {
        if (PlayerRoster.Local is not { IsSpawned: true } roster)
            return false;

        foreach (NetworkClient client in NetworkManager.ConnectedClientsList)
        {
            if (client.PlayerObject == null || !client.PlayerObject.TryGetComponent(out PlaneController plane))
                continue;

            PlayerRosterEntry? player = roster.FindByClientId(client.ClientId);
            if (!player.HasValue)
                continue;

            int playerId = player.Value.PlayerId;
            if (!racers.TryGetValue(playerId, out Racer racer))
            {
                if (phase.Value == Phase.Results)
                    continue;
                racer = new Racer();
                racers.Add(playerId, racer);
            }

            if (racer.Plane == plane)
                continue;

            racer.Plane = plane;
            racer.LastPosition = plane.Position;
            if (racer.Score == PlaneController.Racing)
                plane.EnterRace(course);
            else
                plane.SetResult(racer.Score);
        }

        return racers.Count > 0;
    }

    void SetResult(int playerId, Racer racer, int score)
    {
        racer.Score = score;
        if (racer.Plane != null && racer.Plane.IsSpawned)
            racer.Plane.SetResult(score);
        PlayerRoster.Local.ReportRound(playerId, score, final: true);
    }

    void SetPhase(Phase next, double endsAt)
    {
        deadline.Value = endsAt;
        if (next == Phase.Countdown)
            Debug.Log($"[RacePreparation] Countdown started (frame {Time.frameCount}).", this);
        phase.Value = next;
    }

    void UpdateDisplay(double now)
    {
        Phase current = phase.Value;
        int seconds = Mathf.Max(0, Mathf.CeilToInt((float)(deadline.Value - now)));
        if (current == displayedPhase && seconds == displayedSeconds)
            return;

        if (current != displayedPhase)
        {
            if (current == Phase.Countdown)
                countdownToRace.PlayCountdown();
            else if (current == Phase.Racing)
                countdownToRace.PlayGo();
            else
                countdownToRace.Stop();
        }

        displayedPhase = current;
        displayedSeconds = seconds;
        statusText.text = current switch
        {
            Phase.Countdown => $"Takeoff in {seconds}",
            Phase.Racing => $"Time left: {seconds / 60}:{seconds % 60:00}",
            Phase.Results when nonFinishers.Value > 0 =>
                $"{nonFinishers.Value} did not finish · Returning in {seconds}",
            Phase.Results => seconds > 0 ? $"Returning in {seconds}" : "Returning to Overworld",
            _ => "Waiting for racers",
        };
    }

    internal void ShowResult(PlaneController plane, int score)
    {
        if (plane == localPlane)
            finishLine.ShowResult(score);
    }
}
