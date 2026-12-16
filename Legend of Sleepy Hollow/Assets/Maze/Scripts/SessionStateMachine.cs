using System.Collections;
using Unity.Netcode;
using UnityEngine;

public enum SessionPhase
{
    Lobby,
    Countdown,
    Playing,
    GameOver,
}

public class SessionStateMachine : NetworkBehaviour
{
    [SerializeField, Min(1)]
    float GameOverDurationSeconds = 5f;

    [SerializeField, Min(0.25f)]
    float countdownSeconds = 3f;
    [SerializeField]
    MazeCurseView _localView;

    readonly PointScoring _scoring = new();
    CornerVisual[] _cornerVisuals;

    internal MazeCurseView LocalView => _localView;
    internal event System.Action<SessionPhase> PhaseChanged;


    public SessionPhase CurrentPhase => _phase.Value;
    public int RequiredReadyPlayers => PlayerRoster.Local?.ClaimedPlayerCount() ?? 0;
    public float CountdownRemaining => _countdownRemaining.Value;
    public int ReadyPlayerCount => CountReadyPlayers();
    public bool CanStart =>
        _phase.Value == SessionPhase.Lobby
        && HasHostAndClient
        && CohortReady
        && PlayerRoster.Local != null
        && RequiredReadyPlayers > 0
        && CountReadyPlayers() >= RequiredReadyPlayers;

    readonly NetworkVariable<SessionPhase> _phase = new(
        SessionPhase.Lobby,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    readonly NetworkVariable<float> _countdownRemaining = new(
        0f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    readonly NetworkVariable<ulong> _winnerClientId = new(
        ulong.MaxValue,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    readonly NetworkList<ulong> _readyClientIds = new();

    string _lastBlockedReason = "Waiting for ready players.";
    Coroutine _returnToOverworldCoroutine;
    public ulong WinnerClientId => _winnerClientId.Value;

    bool CohortReady => OverworldSessionHandoff.Local is not { IsRoundReady: false };

    void Awake()
    {
        _cornerVisuals = FindObjectsByType<CornerVisual>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
    }

    internal void MarkLocalCorner(int cornerIndex)
    {
        foreach (CornerVisual corner in _cornerVisuals)
        {
            if (corner.Index == cornerIndex && corner.SetReached())
                SoundManager.PlayCornerReached();
        }
    }

    public override void OnNetworkSpawn()
    {
        if (_phase.Value == SessionPhase.Lobby)
            Debug.Log(
                $"[SessionState] Spawned | phase={_phase.Value} | isServer={IsServer} | isClient={IsClient}"
            );

        _phase.OnValueChanged += HandlePhaseChanged;

        if (!IsServer || NetworkManager == null)
            return;

        _phase.Value = SessionPhase.Lobby;
        _countdownRemaining.Value = 0f;
        _winnerClientId.Value = ulong.MaxValue;
        _readyClientIds.Clear();
        _lastBlockedReason = "Waiting for ready players.";
        NetworkManager.OnConnectionEvent += HandleConnectionEvent;
    }

    public override void OnNetworkDespawn()
    {
        if (_returnToOverworldCoroutine != null)
        {
            StopCoroutine(_returnToOverworldCoroutine);
            _returnToOverworldCoroutine = null;
        }

        _phase.OnValueChanged -= HandlePhaseChanged;
        ResetCornerVisuals();

        if (IsServer && NetworkManager != null)
            NetworkManager.OnConnectionEvent -= HandleConnectionEvent;
    }

    void Update()
    {
        if (!IsServer)
            return;

        if (_phase.Value == SessionPhase.Lobby && CanStart)
        {
            TryStartCountdown("all required players are ready");
            return;
        }

        if (_phase.Value == SessionPhase.Countdown)
        {
            if (
                PlayerRoster.Local == null
                || !CohortReady
                || RequiredReadyPlayers <= 0
                || CountReadyPlayers() < RequiredReadyPlayers
            )
            {
                ChangePhase(
                    SessionPhase.Lobby,
                    "countdown cancelled because not enough ready players remain"
                );
                return;
            }

            _countdownRemaining.Value -= Time.deltaTime;
            if (_countdownRemaining.Value <= 0f)
                ChangePhase(SessionPhase.Playing, "countdown finished");
        }
    }

    public void RequestReady()
    {
        if (!IsSpawned || _phase.Value != SessionPhase.Lobby)
        {
            Reject("ready request ignored because the session is not spawned or is not in the lobby");
            return;
        }

        if (IsServer)
        {
            SetPlayerReady(NetworkManager.LocalClientId);
            return;
        }

        RequestReadyRpc();
    }

    internal void RecordProgress(ulong clientId, int points)
    {
        if (!IsServer || _phase.Value != SessionPhase.Playing)
            return;

        PlayerRosterEntry? player = PlayerRoster.Local?.FindByClientId(clientId);
        if (!player.HasValue)
            return;

        _scoring.Record(player.Value.PlayerId, points);
        if (points == PointScoring.FinishPoints)
        {
            _winnerClientId.Value = clientId;
            ChangePhase(SessionPhase.GameOver, "all corners reached");
            _scoring.AwardMatchPoints();
        }
    }

    public void RequestReturnToLobby()
    {
        if (IsServer)
        {
            TryReturnToLobby("local server reset");
            return;
        }

        RequestReturnToLobbyRpc();
    }

    [Rpc(SendTo.Server)]
    void RequestReadyRpc(RpcParams rpcParams = default)
    {
        SetPlayerReady(rpcParams.Receive.SenderClientId);
    }

    void SetPlayerReady(ulong clientId)
    {
        if (_phase.Value != SessionPhase.Lobby || NetworkManager == null)
            return;

        if (
            !NetworkManager.ConnectedClients.TryGetValue(clientId, out NetworkClient client)
            || client.PlayerObject == null
            || !client.PlayerObject.IsSpawned
        )
        {
            Reject($"ready request rejected from client {clientId}; player is not connected");
            return;
        }

        if (_readyClientIds.Contains(clientId))
            return;

        _readyClientIds.Add(clientId);
    }

    [Rpc(SendTo.Server)]
    void RequestReturnToLobbyRpc(RpcParams rpcParams = default)
    {
        TryReturnToLobby($"client reset request from {rpcParams.Receive.SenderClientId}");
    }

    void TryStartCountdown(string reason)
    {
        if (_phase.Value != SessionPhase.Lobby)
        {
            Reject($"start rejected from {reason}; phase is {_phase.Value}");
            return;
        }

        _winnerClientId.Value = ulong.MaxValue;

        if (!HasHostAndClient)
        {
            Reject($"start rejected from {reason}; waiting for the host connection");
            return;
        }

        if (PlayerRoster.Local == null)
        {
            Reject($"start rejected from {reason}; waiting for the player roster");
            return;
        }

        int readyPlayers = CountReadyPlayers();
        int requiredReadyPlayers = RequiredReadyPlayers;
        if (requiredReadyPlayers <= 0)
        {
            Reject($"start rejected from {reason}; no players are claimed in the roster");
            return;
        }

        if (readyPlayers < requiredReadyPlayers)
        {
            Reject(
                $"start rejected from {reason}; readyPlayers={readyPlayers}, "
                    + $"requiredReadyPlayers={requiredReadyPlayers}"
            );
            return;
        }

        _scoring.Reset();
        PlayerRoster.Local.ResetScores();
        foreach (ulong clientId in NetworkManager.ConnectedClientsIds)
            if (PlayerRoster.Local.FindByClientId(clientId) is { } player)
                _scoring.Record(player.PlayerId, 0);
        _countdownRemaining.Value = countdownSeconds;
        ChangePhase(SessionPhase.Countdown, reason);
    }

    bool HasHostAndClient =>
        NetworkManager != null
        && NetworkManager.IsHost
        && NetworkManager.ConnectedClientsIds.Count >= 1;

    void TryReturnToLobby(string reason)
    {
        if (_phase.Value != SessionPhase.GameOver)
        {
            Reject($"lobby reset rejected from {reason}; phase is {_phase.Value}");
            return;
        }

        _winnerClientId.Value = ulong.MaxValue;
        _readyClientIds.Clear();
        ChangePhase(SessionPhase.Lobby, reason);
    }

    void HandleConnectionEvent(NetworkManager networkManager, ConnectionEventData eventData)
    {
        if (!IsServer)
            return;

        if (eventData.EventType == ConnectionEvent.ClientDisconnected)
        {
            for (int i = _readyClientIds.Count - 1; i >= 0; i--)
            {
                if (_readyClientIds[i] == eventData.ClientId)
                    _readyClientIds.RemoveAt(i);
            }

            RecheckSessionCanContinue("client disconnected");
        }
    }

    void RecheckSessionCanContinue(string reason)
    {
        if (
            _phase.Value == SessionPhase.Lobby
            || _phase.Value == SessionPhase.Playing
            || _phase.Value == SessionPhase.GameOver
        )
            return;

        if (
            PlayerRoster.Local != null
            && CohortReady
            && RequiredReadyPlayers > 0
            && CountReadyPlayers() >= RequiredReadyPlayers
        )
            return;

        ChangePhase(SessionPhase.Lobby, reason);
    }

    void ChangePhase(SessionPhase nextPhase, string reason)
    {
        if (!IsServer)
            return;
        if (_phase.Value == nextPhase)
            return;

        SessionPhase previousPhase = _phase.Value;
        if (!IsValidTransition(previousPhase, nextPhase))
        {
            Reject($"invalid transition {previousPhase} -> {nextPhase} from {reason}");
            return;
        }

        _phase.Value = nextPhase;
        _lastBlockedReason = string.Empty;
        if (nextPhase == SessionPhase.Lobby)
            _lastBlockedReason = "Waiting for ready players.";

        Debug.Log($"[SessionState] {previousPhase} -> {nextPhase} | reason={reason}");

        if (_returnToOverworldCoroutine != null)
        {
            StopCoroutine(_returnToOverworldCoroutine);
            _returnToOverworldCoroutine = null;
        }

        if (nextPhase == SessionPhase.GameOver)
            _returnToOverworldCoroutine = StartCoroutine(ReturnToOverworldAfterGameOver());
    }

    IEnumerator ReturnToOverworldAfterGameOver()
    {
        yield return new WaitForSecondsRealtime(GameOverDurationSeconds);
        _returnToOverworldCoroutine = null;

        if (IsServer && IsSpawned && _phase.Value == SessionPhase.GameOver)
            PlayerRoster.ReturnToOverworld();
    }

    void Reject(string reason)
    {
        _lastBlockedReason = reason;
        Debug.LogWarning($"[SessionState] {reason}");
    }

    void HandlePhaseChanged(SessionPhase previousPhase, SessionPhase currentPhase)
    {
        Debug.Log($"[SessionState] Observed phase change {previousPhase} -> {currentPhase}");
        PhaseChanged?.Invoke(currentPhase);
        if (currentPhase == SessionPhase.Lobby)
            ResetCornerVisuals();

        if (currentPhase == SessionPhase.GameOver)
        {
            SoundManager.Instance?.StopBackgroundMusic();
            SoundManager.PlayWinner();
        }
    }

    void ResetCornerVisuals()
    {
        foreach (CornerVisual corner in _cornerVisuals)
            if (corner != null)
                corner.ResetReached();
    }

    int CountReadyPlayers()
    {
        PlayerRoster roster = PlayerRoster.Local;
        if (roster == null)
            return 0;

        int count = 0;
        foreach (ulong clientId in _readyClientIds)
        {
            if (roster.FindByClientId(clientId).HasValue)
                count++;
        }

        return count;
    }

    static bool IsValidTransition(SessionPhase current, SessionPhase next)
    {
        return current switch
        {
            SessionPhase.Lobby => next == SessionPhase.Countdown,
            SessionPhase.Countdown => next == SessionPhase.Playing || next == SessionPhase.Lobby,
            SessionPhase.Playing => next == SessionPhase.GameOver,
            SessionPhase.GameOver => next == SessionPhase.Lobby,
            _ => false,
        };
    }
}
