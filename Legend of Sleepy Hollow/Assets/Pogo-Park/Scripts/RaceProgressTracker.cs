using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Unity.Netcode;
using UnityEngine;

// Tracks player progress, leaderboard positions, and final points via multiple points in the map
public class RaceProgressTracker : MonoBehaviour
{
    [SerializeField] Transform _spawnPoint;
    [SerializeField] Transform _finishPoint;
    [SerializeField] SpringTimer _springTimer;
    [SerializeField] PointsEventScript _pointsEventScript;
    [SerializeField] List<Transform> _routeWaypoints = new();
    [SerializeField] bool _debugLogs;

    const float PrintIntervalSeconds = 1f;
    const float ProgressIntervalSeconds = 0.1f;

    float _nextPrintTime;
    float _nextProgressTime;
    int _finishedPlayers;

    readonly Dictionary<int, PlayerProgress> _roundPlayers = new();
    readonly Dictionary<ulong, string> _fallbackNames = new();
    readonly List<PlayerProgress> _rankedPlayers = new();
    Vector2[] _routePoints = System.Array.Empty<Vector2>();
    float[] _routeDistances = System.Array.Empty<float>();
    float _routeLength;
    (Vector2[] points, float[] distances, float length) _primaryRoute;
    (Vector2[] points, float[] distances, float length) _straightRoute;

    public struct PlayerProgress : INetworkSerializable
    {
        public ulong ClientId;
        public string PlayerName;
        public float Progress;
        public int Points;
        public int PlayerId;
        public bool HasFinished;
        public float FinishTime;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref ClientId);
            serializer.SerializeValue(ref PlayerName);
            serializer.SerializeValue(ref Progress);
            serializer.SerializeValue(ref Points);
            serializer.SerializeValue(ref PlayerId);
            serializer.SerializeValue(ref HasFinished);
            serializer.SerializeValue(ref FinishTime);
        }
    }

    public IReadOnlyList<PlayerProgress> RankedPlayers => _rankedPlayers;
    public bool RaceFinished => _springTimer != null && _springTimer.RoundResults != null;

    public void GetFinishCounts(out int totalPlayers, out int finishedPlayers)
    {
        IReadOnlyList<PlayerProgress> finalPlayers = _springTimer != null ? _springTimer.RoundResults : null;
        totalPlayers = finalPlayers?.Count ?? _rankedPlayers.Count;
        finishedPlayers = _finishedPlayers;

        if (finalPlayers == null)
            return;

        finishedPlayers = 0;
        for (int i = 0; i < finalPlayers.Count; i++)
        {
            if (finalPlayers[i].HasFinished)
                finishedPlayers++;
        }
    }

    public IReadOnlyList<PlayerProgress> FinalPlayers =>
        _springTimer != null ? _springTimer.RoundResults : null;

    void Awake()
    {
        if (_springTimer == null)
            _springTimer = FindFirstObjectByType<SpringTimer>();

        if (_pointsEventScript == null)
            _pointsEventScript = GetComponent<PointsEventScript>();

        if (_pointsEventScript == null)
            _pointsEventScript = FindFirstObjectByType<PointsEventScript>();

        _primaryRoute = BuildRoute();
        (_routePoints, _routeDistances, _routeLength) = _primaryRoute;
    }

    void OnEnable()
    {
        if (_springTimer != null)
            _springTimer.TimerExpired += HandleTimerExpired;
    }

    void OnDisable()
    {
        if (_springTimer != null)
            _springTimer.TimerExpired -= HandleTimerExpired;
    }

    void Update()
    {
        if (RaceFinished || _springTimer == null || _routeLength <= Mathf.Epsilon ||
            Time.unscaledTime < _nextProgressTime)
            return;

        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsListening || networkManager.SpawnManager == null)
            return;

        _nextProgressTime = Time.unscaledTime + ProgressIntervalSeconds;
        CapturePlayerProgress(networkManager);

        if (!networkManager.IsServer)
            return;

        if (_springTimer.GameplayStarted && _rankedPlayers.Count > 0 && _finishedPlayers == _rankedPlayers.Count)
        {
            FinishRace(networkManager, true);
            return;
        }

        if (_debugLogs && Time.time >= _nextPrintTime)
        {
            _nextPrintTime = Time.time + PrintIntervalSeconds;
            Debug.Log(BuildLiveLeaderboard(), this);
        }
    }

    public void RegisterPlayerFinished(SpringPlayerMovementInput player)
    {
        NetworkManager networkManager = NetworkManager.Singleton;

        if (RaceFinished ||
            _springTimer == null ||
            !_springTimer.GameplayStarted ||
            networkManager == null ||
            !networkManager.IsServer ||
            player == null)
        {
            return;
        }

        if (!player.MarkFinished())
            return;

        player.SetFinishTime(_springTimer.ElapsedTime);
        RememberRoundPlayer(ReadProgress(player));
        _nextProgressTime = 0f;
    }


    void CapturePlayerProgress(NetworkManager networkManager)
    {
        _rankedPlayers.Clear();
        _finishedPlayers = 0;

        foreach (NetworkObject networkObject in networkManager.SpawnManager.SpawnedObjectsList)
        {
            if (networkObject == null || !networkObject.IsPlayerObject ||
                !networkObject.TryGetComponent(out SpringPlayerMovementInput player))
                continue;

            PlayerProgress progress = ReadProgress(player);
            if (networkManager.IsServer)
                progress = RememberRoundPlayer(progress);

            _rankedPlayers.Add(progress);
            if (progress.HasFinished)
                _finishedPlayers++;
        }

        _rankedPlayers.Sort((a, b) =>
        {
            int progressOrder = b.Progress.CompareTo(a.Progress);
            return progressOrder != 0 ? progressOrder : a.ClientId.CompareTo(b.ClientId);
        });
    }

    PlayerProgress ReadProgress(SpringPlayerMovementInput player)
    {
        ulong clientId = player.OwnerClientId;
        PlayerRosterEntry? entry = PlayerRoster.Local != null ? PlayerRoster.Local.FindByClientId(clientId) : null;
        if (entry == null && !_fallbackNames.ContainsKey(clientId))
            _fallbackNames.Add(clientId, $"Player {clientId + 1}");

        return new PlayerProgress
        {
            ClientId = clientId,
            PlayerId = entry?.PlayerId ?? -1,
            PlayerName = entry.HasValue ? entry.Value.Username : _fallbackNames[clientId],
            Progress = player.HasFinished ? 100f : Mathf.Min(99f, GetRouteProgress(player.transform.position) * 100f),
            HasFinished = player.HasFinished,
            FinishTime = player.FinishTime
        };
    }

    PlayerProgress RememberRoundPlayer(PlayerProgress progress)
    {
        if (progress.PlayerId < 0)
            return progress;

        // Rejoining can give a seat a new network client id. Keep its first finish result.
        if (_roundPlayers.TryGetValue(progress.PlayerId, out PlayerProgress previous) && previous.HasFinished)
        {
            progress.Progress = previous.Progress;
            progress.HasFinished = previous.HasFinished;
            progress.FinishTime = previous.FinishTime;
        }

        _roundPlayers[progress.PlayerId] = progress;
        return progress;
    }

    void HandleTimerExpired()
    {
        NetworkManager networkManager = NetworkManager.Singleton;

        if (networkManager != null && networkManager.IsServer && networkManager.SpawnManager != null)
            FinishRace(networkManager, false);
    }

    void FinishRace(NetworkManager networkManager, bool allPlayersFinished)
    {
        if (RaceFinished)
            return;

        CapturePlayerProgress(networkManager);
        List<PlayerProgress> results = new(_roundPlayers.Values);
        foreach (PlayerProgress player in _rankedPlayers)
        {
            if (player.PlayerId < 0)
                results.Add(player);
        }

        bool anyPlayerFinished = false;
        for (int i = 0; i < results.Count; i++)
        {
            PlayerProgress player = results[i];
            anyPlayerFinished |= player.HasFinished;
            player.Points = _pointsEventScript != null
                ? _pointsEventScript.CalculatePoints(player.Progress)
                : Mathf.Clamp(Mathf.RoundToInt(player.Progress), 0, 100);

            if (player.PlayerId >= 0)
                PlayerRoster.AddPoints(player.PlayerId, player.Points);
            else
                Debug.LogWarning($"Pogo Park could not award points: client {player.ClientId} has no roster seat.", this);

            results[i] = player;
        }

        results.Sort(CompareFinalResults);
        _springTimer.PublishRoundResults(results.ToArray());

        if (allPlayersFinished)
            _springTimer.PlayVictorySound();
        else if (anyPlayerFinished)
            _springTimer.PlayRaceIncompleteSound();
        else
            _springTimer.PlayNoPlayersFinishedSound();

        if (_debugLogs)
            Debug.Log(BuildFinalResults(), this);
    }

    internal void PrepareStraightRoute(Vector3 start, Vector3 finish) => _straightRoute = BuildRoute(start, finish);

    internal void SelectRoute(bool straight)
    {
        _roundPlayers.Clear();
        _rankedPlayers.Clear();
        (_routePoints, _routeDistances, _routeLength) = straight ? _straightRoute : _primaryRoute;
    }

    (Vector2[] points, float[] distances, float length) BuildRoute(Vector3? start = null, Vector3? finish = null)
    {
        List<Vector2> points = new();

        if (start.HasValue)
            AddRoutePoint(points, start.Value);
        else if (_spawnPoint != null)
            AddRoutePoint(points, _spawnPoint.position);

        if (!start.HasValue && _routeWaypoints != null)
        {
            foreach (Transform waypoint in _routeWaypoints)
            {
                if (waypoint != null)
                    AddRoutePoint(points, waypoint.position);
            }
        }

        if (finish.HasValue)
            AddRoutePoint(points, finish.Value);
        else if (_finishPoint != null)
            AddRoutePoint(points, _finishPoint.position);

        Vector2[] routePoints = points.ToArray();
        float[] distances = new float[routePoints.Length];
        float length = 0f;
        for (int i = 1; i < routePoints.Length; i++)
        {
            length += Vector2.Distance(routePoints[i - 1], routePoints[i]);
            distances[i] = length;
        }

        if (length <= Mathf.Epsilon)
        {
            Debug.LogError(
                "RaceProgressTracker needs Spawn Point, Finish Point, and a route with non-zero length in the XY plane.",
                this);
        }
        return (routePoints, distances, length);
    }

    static void AddRoutePoint(List<Vector2> points, Vector3 position)
    {
        Vector2 point = new Vector2(position.x, position.y);

        if (points.Count == 0 ||
            (points[points.Count - 1] - point).sqrMagnitude > 0.0001f)
        {
            points.Add(point);
        }
    }

    float GetRouteProgress(Vector3 worldPosition)
    {
        if (_routePoints.Length < 2 || _routeLength <= Mathf.Epsilon)
            return 0f;

        Vector2 position = new Vector2(worldPosition.x, worldPosition.y);
        float closestDistanceSquared = float.PositiveInfinity;
        float distanceAlongRoute = 0f;

        for (int i = 0; i < _routePoints.Length - 1; i++)
        {
            Vector2 start = _routePoints[i];
            Vector2 segment = _routePoints[i + 1] - start;
            float segmentLengthSquared = segment.sqrMagnitude;

            if (segmentLengthSquared <= Mathf.Epsilon)
                continue;

            float t = Mathf.Clamp01(
                Vector2.Dot(position - start, segment) /
                segmentLengthSquared);

            Vector2 closestPoint = start + segment * t;
            float distanceSquared = (position - closestPoint).sqrMagnitude;

            if (distanceSquared >= closestDistanceSquared)
                continue;

            closestDistanceSquared = distanceSquared;
            float segmentLength = Mathf.Sqrt(segmentLengthSquared);
            distanceAlongRoute =
                _routeDistances[i] + t * segmentLength;
        }

        return Mathf.Clamp01(distanceAlongRoute / _routeLength);
    }

    void OnDrawGizmosSelected()
    {
        List<Vector3> points = new();

        if (_spawnPoint != null)
        {
            points.Add(new Vector3(
                _spawnPoint.position.x,
                _spawnPoint.position.y,
                0f));
        }

        if (_routeWaypoints != null)
        {
            foreach (Transform waypoint in _routeWaypoints)
            {
                if (waypoint != null)
                {
                    points.Add(new Vector3(
                        waypoint.position.x,
                        waypoint.position.y,
                        0f));
                }
            }
        }

        if (_finishPoint != null)
        {
            points.Add(new Vector3(
                _finishPoint.position.x,
                _finishPoint.position.y,
                0f));
        }

        Gizmos.color = Color.cyan;

        for (int i = 0; i < points.Count; i++)
        {
            Gizmos.DrawSphere(points[i], 0.45f);

            if (i + 1 < points.Count)
                Gizmos.DrawLine(points[i], points[i + 1]);
        }
    }


    string BuildLiveLeaderboard()
    {
        StringBuilder message = new StringBuilder();

        for (int i = 0; i < _rankedPlayers.Count; i++)
        {
            if (i > 0)
                message.Append(" - ");

            int place = i + 1;

            message.Append(place)
                .Append(GetPlaceSuffix(place))
                .Append(" Place: ")
                .Append(_rankedPlayers[i].PlayerName)
                .Append(" (")
                .Append(Mathf.RoundToInt(_rankedPlayers[i].Progress))
                .Append("%)");
        }

        return message.ToString();
    }

    string BuildFinalResults()
    {
        IReadOnlyList<PlayerProgress> players = FinalPlayers;

        StringBuilder message = new StringBuilder();

        for (int i = 0; i < players.Count; i++)
        {
            int place = i + 1;

            message.Append(place)
                .Append(GetPlaceSuffix(place))
                .Append(" Place: ")
                .Append(players[i].PlayerName)
                .Append(" (")
                .Append(Mathf.RoundToInt(players[i].Progress))
                .Append("%, ")
                .Append(players[i].Points)
                .Append(" points, ");

            if (players[i].HasFinished)
            {
                message.Append(
                    players[i].FinishTime.ToString(
                        "F3",
                        CultureInfo.InvariantCulture))
                    .Append('s');
            }
            else
            {
                message.Append("n/a");
            }

            message.AppendLine(")");
        }

        return message.ToString();
    }

    static int CompareFinalResults(PlayerProgress a, PlayerProgress b)
    {
        if (a.HasFinished && b.HasFinished)
        {
            int timeOrder = a.FinishTime.CompareTo(b.FinishTime);

            return timeOrder != 0
                ? timeOrder
                : a.ClientId.CompareTo(b.ClientId);
        }

        if (a.HasFinished)
            return -1;

        if (b.HasFinished)
            return 1;

        int progressOrder = b.Progress.CompareTo(a.Progress);

        return progressOrder != 0
            ? progressOrder
            : a.ClientId.CompareTo(b.ClientId);
    }

    static string GetPlaceSuffix(int place)
    {
        int lastTwoDigits = place % 100;

        if (lastTwoDigits >= 11 && lastTwoDigits <= 13)
            return "th";

        return (place % 10) switch
        {
            1 => "st",
            2 => "nd",
            3 => "rd",
            _ => "th"
        };
    }
}