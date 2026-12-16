using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.SceneManagement;

/*
 * PlayerRoster is the shared player list every minigame plugs into. It lives on
 * the GameSession object, is moved to DontDestroyOnLoad, and follows the session
 * into every minigame scene. The server owns it; the whole list is replicated.
 *
 * Minigame devs: call AddLocalPoints / SubmitLocalResult from your score code,
 * and GoTo / ReturnToOverworld when the round needs a different scene.
 */

public class PlayerRoster : NetworkBehaviour
{
    public static PlayerRoster Local { get; private set; }

    // Host IS client id 0, so empty seats need their own marker.
    public const ulong UnclaimedClientId = ulong.MaxValue;
    public const byte UnclaimedColorIndex = byte.MaxValue;
    const int MaxTeamColors = 64;

    public static EventHandler<PlayerRosterUpdatedArgs> PlayerRosterUpdated;

    public class PlayerRosterUpdatedArgs : EventArgs
    {
        public int playerCount;
    }

    [Serializable]
    public class DefaultPlayerRow
    {
        public string username;
        public GameTeam team;
        public int points;
    }

    [Header("Rows seeded the first time the host starts (editable in the inspector)")]
    [SerializeField]
    List<DefaultPlayerRow> _defaultRoster = new();

    [Header("Unique player colors per team (up to 64 each)")]
    [SerializeField]
    Color[] _mortalColors = Array.Empty<Color>();

    [SerializeField]
    Color[] _ghostColors = Array.Empty<Color>();
    bool UsesTeamColors => _mortalColors.Length > 0 || _ghostColors.Length > 0;

    public const string OverworldScene = "OverworldJ";
    public const int MaxPlayers = 8;
    internal const int MaxMinigamePlayers = 4;

    // True while the session is sitting in the overworld scene.
    public static bool InOverworld => SceneManager.GetActiveScene().name == OverworldScene;

    // Only one trip at a time. Reset every time this object spawns.
    bool _tripUnderway;
    bool _hasLanded;
    GameTeam _landedTeam;
    readonly NetworkList<FixedString64Bytes> _completedCabins = new();
    public static event Action CabinProgressChanged;
    readonly NetworkVariable<uint> _matchRestart = new();
    bool _matchComplete;

    internal bool HasPlayedMinigame => _completedCabins.Count != 0;
    internal bool IsMatchComplete => InOverworld && _matchComplete;

    internal bool CanSetUsername =>
        IsSpawned
        && InOverworld
        && !HasPlayedMinigame
        && NetworkManager.IsListening
        && !NetworkManager.ShutdownInProgress
        && OverworldSessionHandoff.Local
            is not { IsTravelling: true }
                and not { IsRecoveryBlocking: true };

    internal bool CanSwitchTeams => CanSetUsername && _cabinVotes.Count == 0 && _cabinDecision.Value.Cabin.IsEmpty;

    internal int ClaimedPlayerCount()
    {
        int count = 0;
        foreach (PlayerRosterEntry row in _roster.Value.Rows)
            if (row.ClientId != UnclaimedClientId)
                count++;
        return count;
    }

    internal void RestartCompletedMatch()
    {
        if (
            !IsServer
            || !IsSpawned
            || NetworkManager.ShutdownInProgress
            || !IsMatchComplete
            || OverworldSessionHandoff.Local
                is { IsTravelling: true }
                    or { IsRecoveryBlocking: true }
        )
            return;

        Commit(rows =>
        {
            for (int i = 0; i < rows.Count; i++)
            {
                PlayerRosterEntry row = rows[i];
                row.Points = row.MortalPoints = row.GhostPoints = row.RoundStartPoints = 0;
                row.UnderdogBonus = false;
                rows[i] = row;
            }
        });
        _cabinVotes.Clear();
        _cabinVoteRound.Value++;
        _cabinDecision.Value = default;
        _cabinVotesDirty = false;
        _completedCabins.Clear();
        _matchRestart.Value++;
    }

    void HandleMatchRestarted(uint previous, uint current) => LandLocalPlayer();

    public bool HasCompletedCabin(string sceneName)
    {
        for (int i = 0; i < _completedCabins.Count; i++)
            if (_completedCabins[i].Equals(sceneName))
                return true;
        return false;
    }

    void HandleCabinProgressChanged(NetworkListEvent<FixedString64Bytes> change) =>
        RefreshCabinProgress();

    void RefreshCabinProgress()
    {
        _matchComplete =
            HasPlayedMinigame
            && InOverworld
            && CabinMinigame.AllEligibleCabinsRuined(this, SceneManager.GetActiveScene());
        CabinProgressChanged?.Invoke();
    }

    struct CabinBallot : INetworkSerializable, IEquatable<CabinBallot>
    {
        public ulong Voter;
        public FixedString64Bytes Cabin;

        public bool Equals(CabinBallot other) => Voter == other.Voter && Cabin.Equals(other.Cabin);

        public void NetworkSerialize<T>(BufferSerializer<T> serializer)
            where T : IReaderWriter
        {
            serializer.SerializeValue(ref Voter);
            serializer.SerializeValue(ref Cabin);
        }
    }

    struct CabinDecision : INetworkSerializable, IEquatable<CabinDecision>
    {
        public FixedString64Bytes Cabin;

        // Zero with a cabin means the countdown finished and the handoff may run.
        public double TravelAt;

        public bool Equals(CabinDecision other) =>
            Cabin.Equals(other.Cabin) && TravelAt == other.TravelAt;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer)
            where T : IReaderWriter
        {
            serializer.SerializeValue(ref Cabin);
            serializer.SerializeValue(ref TravelAt);
        }
    }

    readonly NetworkList<CabinBallot> _cabinVotes = new();
    readonly NetworkVariable<CabinDecision> _cabinDecision = new();
    readonly NetworkVariable<uint> _cabinVoteRound = new();
    const int CabinCountdownDuration = 3;
    bool _cabinVotesDirty;
    internal static event Action CabinVotesChanged;

    void HandleCabinVotesChanged(NetworkListEvent<CabinBallot> change) =>
        CabinVotesChanged?.Invoke();

    internal int CountCabinVotes(FixedString64Bytes cabin)
    {
        int count = 0;
        for (int i = 0; i < _cabinVotes.Count; i++)
            if (_cabinVotes[i].Cabin.Equals(cabin))
                count++;
        return count;
    }

    int FindVote(ulong clientId)
    {
        for (int i = 0; i < _cabinVotes.Count; i++)
            if (_cabinVotes[i].Voter == clientId)
                return i;
        return -1;
    }

    static bool CabinVotingAvailable(OverworldSessionHandoff handoff) =>
        handoff != null && !handoff.IsTravelling && !handoff.IsRecoveryBlocking;

    bool CabinVoteOpen =>
        IsSpawned
        && InOverworld
        && !IsMatchComplete
        && _cabinDecision.Value.Cabin.IsEmpty
        && CabinVotingAvailable(OverworldSessionHandoff.Local);

    internal int CabinCountdownSeconds
    {
        get
        {
            double travelAt = _cabinDecision.Value.TravelAt;
            if (!IsSpawned || travelAt == 0)
                return 0;
            return Math.Clamp(
                (int)Math.Ceiling(travelAt - NetworkManager.ServerTime.Time),
                0,
                CabinCountdownDuration
            );
        }
    }

    internal CabinMinigame LocalVotingCabin(out bool voted)
    {
        voted = IsSpawned && FindVote(NetworkManager.LocalClientId) >= 0;
        if (voted || !CabinVoteOpen)
            return null;
        ulong clientId = NetworkManager.LocalClientId;
        NetworkObject mine = NetworkManager.LocalClient?.PlayerObject;
        PlayerRosterEntry? seat = FindByClientId(clientId);
        return mine != null && mine.IsSpawned && mine.IsOwner && seat.HasValue
            ? CabinMinigame.VotingCabinAt(mine.transform.position, seat.Value.Team)
            : null;
    }

    internal void VoteForCabin(CabinMinigame cabin)
    {
        if (cabin != null && LocalVotingCabin(out _) == cabin)
            CastCabinVoteRpc(cabin.SceneKey, _cabinVoteRound.Value);
    }

    [Rpc(SendTo.Server)]
    void CastCabinVoteRpc(FixedString64Bytes cabin, uint round, RpcParams rpcParams = default)
    {
        if (!CabinVoteOpen || cabin.IsEmpty || round != _cabinVoteRound.Value)
            return;
        ulong voter = rpcParams.Receive.SenderClientId;
        if (
            FindVote(voter) >= 0
            || !NetworkManager.ConnectedClients.TryGetValue(voter, out NetworkClient client)
        )
            return;

        NetworkObject player = client.PlayerObject;
        PlayerRosterEntry? seat = FindByClientId(voter);
        if (
            player == null
            || !player.IsSpawned
            || !seat.HasValue
            || CabinMinigame.VotingCabinAt(player.transform.position, seat.Value.Team, cabin)
                == null
        )
            return;

        _cabinVotes.Add(new CabinBallot { Voter = voter, Cabin = cabin });
        _cabinVotesDirty = true;
    }

    void Update()
    {
        if (!IsSpawned || !IsServer || NetworkManager.ShutdownInProgress)
            return;
        CabinDecision decision = _cabinDecision.Value;
        bool countingDown = decision.TravelAt != 0;
        if (!countingDown && (!_cabinVotesDirty || !decision.Cabin.IsEmpty))
            return;
        if (!InOverworld)
            return;

        OverworldSessionHandoff handoff = OverworldSessionHandoff.Local;
        if (!CabinVotingAvailable(handoff))
        {
            if (countingDown)
                _cabinDecision.Value = default;
            _cabinVotesDirty = true;
            return;
        }

        // Approved peers can start synchronizing before the connection event arrives.
        // The server removes departing peers' ballots in the connection event.
        if (_cabinVotes.Count == 0 || _cabinVotes.Count != NetworkManager.ConnectedClientsIds.Count)
        {
            if (countingDown)
                _cabinDecision.Value = default;
            _cabinVotesDirty = false;
            return;
        }

        double now = NetworkManager.ServerTime.Time;
        if (_cabinVotesDirty)
        {
            _cabinVotesDirty = false;
            FixedString64Bytes winner = PickWinningCabin();
            if (!winner.Equals(decision.Cabin))
            {
                decision = new CabinDecision
                {
                    Cabin = winner,
                    TravelAt = now + CabinCountdownDuration,
                };
                _cabinDecision.Value = decision;
            }
        }

        if (now < decision.TravelAt)
            return;
        decision.TravelAt = 0;
        _cabinDecision.Value = decision;
        handoff.Travel(decision.Cabin.ToString());
    }

    FixedString64Bytes PickWinningCabin()
    {
        FixedString64Bytes winner = default;
        int mostVotes = 0;
        int tied = 0;
        for (int i = 0; i < _cabinVotes.Count; i++)
        {
            FixedString64Bytes cabin = _cabinVotes[i].Cabin;
            int first = 0;
            while (first < i && !_cabinVotes[first].Cabin.Equals(cabin))
                first++;
            if (first != i)
                continue;

            int votes = CountCabinVotes(cabin);
            if (votes > mostVotes)
            {
                winner = cabin;
                mostVotes = votes;
                tied = 1;
            }
            // Give each distinct cabin at the highest count an equal chance.
            else if (votes == mostVotes && UnityEngine.Random.Range(0, ++tied) == 0)
                winner = cabin;
        }
        return winner;
    }

    internal bool CanTravelToVotedCabin(string scene)
    {
        CabinDecision decision = _cabinDecision.Value;
        return IsServer
            && IsSpawned
            && InOverworld
            && decision.TravelAt == 0
            && !decision.Cabin.IsEmpty
            && decision.Cabin.Equals(scene)
            && !HasCompletedCabin(scene);
    }

    internal void CancelVotedCabinTravel(string scene)
    {
        if (!CanTravelToVotedCabin(scene))
            return;
        _cabinVotes.Clear();
        _cabinVoteRound.Value++;
        _cabinDecision.Value = default;
    }

    // Fires on every machine when the session's scene trip is over, including a
    // trip where somebody took too long.
    public static EventHandler<SceneArrivedArgs> SceneArrived;

    public class SceneArrivedArgs : EventArgs
    {
        public string sceneName;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetTravelEvents()
    {
        SceneArrived = null;
        CabinProgressChanged = null;
        CabinVotesChanged = null;
    }

    [Serializable]
    class RosterRows : INetworkSerializable, IEquatable<RosterRows>
    {
        public List<PlayerRosterEntry> Rows = new();

        public bool Equals(RosterRows other) => other != null && Rows.SequenceEqual(other.Rows);

        public void NetworkSerialize<T>(BufferSerializer<T> serializer)
            where T : IReaderWriter
        {
            if (serializer.IsWriter)
            {
                FastBufferWriter writer = serializer.GetFastBufferWriter();
                writer.WriteValueSafe(Rows.Count);
                foreach (PlayerRosterEntry row in Rows)
                    writer.WriteValueSafe(row);
            }
            else
            {
                FastBufferReader reader = serializer.GetFastBufferReader();
                reader.ReadValueSafe(out int count);
                Rows.Clear();
                for (int i = 0; i < count; i++)
                {
                    reader.ReadValueSafe(out PlayerRosterEntry row);
                    Rows.Add(row);
                }
            }
        }
    }

    readonly NetworkVariable<RosterRows> _roster = new(
        new RosterRows(),
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // Snapshot for UI and minigame code.
    public PlayerRosterEntry[] Snapshot() => _roster.Value.Rows.ToArray();

    // Only convert measured work here. AddPoints already takes whole points.
    internal static int ProgressPoints(float earned, float target) =>
        target > 0f ? Mathf.RoundToInt(100f * Mathf.Clamp01(earned / target)) : 0;

    internal static int DnfPoints(float normalizedProgress) =>
        Math.Min(99, ProgressPoints(normalizedProgress, 1f));

    // Work on the travel snapshot. Recovery of an interrupted leg must not
    // change its baseline or apply that round's return bonus a second time.
    internal static void PrepareRoundSnapshot(PlayerRosterEntry[] players, bool returning)
    {
        if (returning)
        {
            for (int i = 0; i < players.Length; i++)
            {
                PlayerRosterEntry row = players[i];
                // Keep the player's raw result intact. Only the team receives
                // the extra copy, after both groups' results have been merged.
                int gain = Math.Clamp(row.Points - row.RoundStartPoints, 0, 100);
                if (row.UnderdogBonus) row.AddTeamPoints(gain);
                row.RoundStartPoints = row.Points;
                players[i] = row;
            }
            return;
        }

        int mortals = 0, ghosts = 0;
        foreach (PlayerRosterEntry row in players)
        {
            if (row.ClientId == UnclaimedClientId) continue;
            if (row.Team == GameTeam.Mortal) mortals++;
            else ghosts++;
        }
        for (int i = 0; i < players.Length; i++)
        {
            PlayerRosterEntry row = players[i];
            row.RoundStartPoints = row.Points;
            row.UnderdogBonus = row.ClientId != UnclaimedClientId && Math.Abs(mortals - ghosts) == 1
                && (row.Team == GameTeam.Mortal ? mortals < ghosts : ghosts < mortals);
            players[i] = row;
        }
    }

    public void GetTeamTotals(out long mortal, out long ghost)
    {
        mortal = 0;
        ghost = 0;
        foreach (PlayerRosterEntry entry in _roster.Value.Rows)
        {
            mortal += entry.MortalPoints;
            ghost += entry.GhostPoints;
        }
    }

    public string[] CompletedScenes()
    {
        var scenes = new string[_completedCabins.Count];
        for (int i = 0; i < scenes.Length; i++)
            scenes[i] = _completedCabins[i].ToString();
        return scenes;
    }

    public void RestoreSession(PlayerRosterEntry[] players, string[] completed)
    {
        if (!IsServer)
            return;
        var restored = new RosterRows();
        foreach (PlayerRosterEntry player in players)
        {
            PlayerRosterEntry entry = player;
            entry.ClientId = UnclaimedClientId;
            restored.Rows.Add(entry);
        }
        _roster.Value = restored;
        foreach (string scene in completed)
            _completedCabins.Add(new FixedString64Bytes(scene));
    }

    public Color GetPlayerColor(GameTeam team, byte colorIndex)
    {
        Color[] colors = ColorsFor(team);
        if (colors == null)
            throw new ArgumentOutOfRangeException(nameof(team));
        if (colorIndex >= Math.Min(colors.Length, MaxTeamColors))
            throw new ArgumentOutOfRangeException(nameof(colorIndex));
        return colors[colorIndex];
    }

    Color[] ColorsFor(GameTeam team) =>
        team switch
        {
            GameTeam.Mortal => _mortalColors,
            GameTeam.Ghost => _ghostColors,
            _ => null,
        };

    internal bool HasInitialPlayerColor()
    {
        foreach (DefaultPlayerRow seat in _defaultRoster)
        {
            Color[] colors = ColorsFor(seat.team);
            if (colors != null && colors.Length > 0)
                return true;
        }
        return _mortalColors.Length > 0;
    }

    // Approvals lease colors before clients finish connecting.
    bool TryFindAvailableColor(
        GameTeam team,
        out byte colorIndex,
        byte preferred = UnclaimedColorIndex
    )
    {
        colorIndex = UnclaimedColorIndex;
        Color[] colors = ColorsFor(team);
        if (colors == null)
            return false;

        int capacity = Math.Min(colors.Length, MaxTeamColors);
        ulong occupied = 0;
        foreach (PlayerRosterEntry entry in _roster.Value.Rows)
            if (
                entry.ClientId != UnclaimedClientId
                && entry.Team == team
                && entry.ColorIndex < capacity
            )
                occupied |= 1UL << entry.ColorIndex;
        if (preferred < capacity && (occupied & (1UL << preferred)) == 0)
        {
            colorIndex = preferred;
            return true;
        }

        for (byte index = 0; index < capacity; index++)
        {
            if ((occupied & (1UL << index)) != 0)
                continue;
            colorIndex = index;
            return true;
        }
        return false;
    }

    public int LocalPlayerId => FindByClientId(NetworkManager!.LocalClientId)?.PlayerId ?? -1;

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // One GameSession per machine. Only the server may remove a replicated
        // object; a client-side duplicate just steps aside and waits for the
        // server's despawn to reach it.
        if (Local != null && Local != this)
        {
            if (IsServer)
                Destroy(gameObject);
            return;
        }

        Local = this;
        DontDestroyOnLoad(gameObject);
        _roster.OnValueChanged += HandleRosterChanged;
        _completedCabins.OnListChanged += HandleCabinProgressChanged;
        _cabinVotes.OnListChanged += HandleCabinVotesChanged;
        _matchRestart.OnValueChanged += HandleMatchRestarted;
        _tripUnderway = false;
        _cabinVotesDirty = false;
        _hasLanded = false;

        // Connections keep being claimed and released even while the session is
        // sitting in a minigame scene, because this object is the one that stays.
        NetworkManager.OnConnectionEvent += HandleConnectionEvent;
        NetworkManager.SceneManager.OnLoadEventCompleted += HandleSceneTripFinished;
        NetworkManager.SceneManager.OnLoadComplete += HandleLocalArrival;
        NetworkManager.SceneManager.OnSynchronizeComplete += HandleLocalSync;

        if (IsServer)
        {
            OverworldSessionHandoff.Local?.RestoreRoster(this);
            SeedDefaults();
            if (IsHost && !EnsureEntry(NetworkManager.LocalClientId))
            {
                Debug.LogError("PlayerRoster: the host cannot acquire a team color.");
                NetworkManager.Shutdown();
                return;
            }
            foreach (ulong clientId in NetworkManager.ConnectedClientsIds)
                if (clientId != NetworkManager.LocalClientId && !EnsureEntry(clientId))
                    NetworkManager.DisconnectClient(clientId, SeatRejectionReason());
        }

        RaiseRosterChanged();
        RefreshCabinProgress();
        CabinVotesChanged?.Invoke();
    }

    void HandleConnectionEvent(NetworkManager networkManager, ConnectionEventData eventData)
    {
        if (!IsServer)
            return;

        switch (eventData.EventType)
        {
            case ConnectionEvent.ClientConnected:
                if (!EnsureEntry(eventData.ClientId))
                    NetworkManager.DisconnectClient(eventData.ClientId, SeatRejectionReason());
                _cabinVotesDirty = true;
                break;
            case ConnectionEvent.ClientDisconnected:
                ServerReleaseEntry(eventData.ClientId);
                int vote = FindVote(eventData.ClientId);
                if (vote >= 0)
                    _cabinVotes.RemoveAt(vote);
                _cabinVotesDirty = true;
                break;
        }
    }

    public override void OnNetworkDespawn()
    {
        _roster.OnValueChanged -= HandleRosterChanged;
        _completedCabins.OnListChanged -= HandleCabinProgressChanged;
        _cabinVotes.OnListChanged -= HandleCabinVotesChanged;
        _matchRestart.OnValueChanged -= HandleMatchRestarted;
        NetworkManager.OnConnectionEvent -= HandleConnectionEvent;
        NetworkManager.SceneManager.OnLoadEventCompleted -= HandleSceneTripFinished;
        NetworkManager.SceneManager.OnLoadComplete -= HandleLocalArrival;
        NetworkManager.SceneManager.OnSynchronizeComplete -= HandleLocalSync;
        _tripUnderway = false;
        _matchComplete = false;
        if (Local == this)
            Local = null;
        CabinProgressChanged?.Invoke();
        CabinVotesChanged?.Invoke();
        base.OnNetworkDespawn();
    }

    // Every server-side change mutates a copy and commits it once.
    void Commit(Action<List<PlayerRosterEntry>> change)
    {
        RosterRows rows = new();
        rows.Rows.AddRange(_roster.Value.Rows);
        change(rows.Rows);
        _roster.Value = rows;
    }

    void SeedDefaults()
    {
        if (_roster.Value.Rows.Count > 0)
            return;

        Commit(rows =>
        {
            for (int i = 0; i < _defaultRoster.Count; i++)
            {
                DefaultPlayerRow seat = _defaultRoster[i];
                var entry = new PlayerRosterEntry
                {
                    ClientId = UnclaimedClientId,
                    PlayerId = i,
                    Username = seat.username,
                    Team = seat.team,
                    ColorIndex = UnclaimedColorIndex,
                };
                entry.AddPoints(seat.points);
                rows.Add(entry);
            }
        });
    }

    // Connection plumbing: only the server may change seats.
    public bool ServerEnsureEntry(ulong clientId) => IsServer && EnsureEntry(clientId);

    int Capacity => OverworldSessionHandoff.Local?.LegCapacity ?? MaxMinigamePlayers;

    internal string SeatRejectionReason() =>
        ClaimedPlayerCount() >= Capacity ? $"This session is full ({Capacity} players)." : "No player color is available.";

    void ServerReleaseEntry(ulong clientId)
    {
        if (!IsServer || clientId == UnclaimedClientId)
            return;

        Commit(rows =>
        {
            int index = rows.FindIndex(e => e.ClientId == clientId);
            if (index < 0)
                return;
            PlayerRosterEntry entry = rows[index];
            entry.ClientId = UnclaimedClientId; // points and id stay; seat opens up for a reconnect
            entry.ColorIndex = UnclaimedColorIndex;
            rows[index] = entry;
            if (InOverworld && !NetworkManager.ShutdownInProgress &&
                OverworldSessionHandoff.Local?.IsTravelling != true) BalanceTeams(rows);
        });
    }

    bool EnsureEntry(ulong clientId)
    {
        if (!IsServer || clientId == UnclaimedClientId)
            return false;
        if (FindByClientId(clientId).HasValue)
            return true;
        if (ClaimedPlayerCount() >= Capacity)
            return false;

        int preferredId = -1;
        OverworldSessionHandoff handoff = OverworldSessionHandoff.Local;
        if (handoff != null)
            handoff.TryGetPlayerId(clientId, out preferredId);
        List<PlayerRosterEntry> current = _roster.Value.Rows;
        byte preferredMortal = UnclaimedColorIndex;
        byte preferredGhost = UnclaimedColorIndex;
        foreach (PlayerRosterEntry entry in current)
        {
            if (entry.PlayerId != preferredId)
                continue;
            if (entry.Team == GameTeam.Mortal)
                preferredMortal = entry.ColorIndex;
            else
                preferredGhost = entry.ColorIndex;
        }
        byte mortalColor = UnclaimedColorIndex;
        byte ghostColor = UnclaimedColorIndex;
        bool mortalAvailable =
            !UsesTeamColors
            || TryFindAvailableColor(GameTeam.Mortal, out mortalColor, preferredMortal);
        bool ghostAvailable =
            !UsesTeamColors
            || TryFindAvailableColor(GameTeam.Ghost, out ghostColor, preferredGhost);
        int seat = -1;
        for (int i = 0; i < current.Count; i++)
        {
            PlayerRosterEntry candidate = current[i];
            if (
                candidate.ClientId != UnclaimedClientId
                || preferredId >= 0 && candidate.PlayerId != preferredId
            )
                continue;
            if (preferredId < 0 && candidate.WasClaimed)
                continue;
            if (handoff != null && !handoff.CanClaimPlayerId(clientId, candidate.PlayerId))
                continue;
            if (
                !(candidate.Team == GameTeam.Mortal && mortalAvailable)
                && !(candidate.Team == GameTeam.Ghost && ghostAvailable)
            )
                continue;
            seat = i;
            break;
        }

        if (seat < 0 && (preferredId >= 0 || !mortalAvailable && !ghostAvailable))
            return false;
        TeamCounts(current, out int mortals, out int ghosts);
        GameTeam initialTeam = ghostAvailable && (!mortalAvailable || ghosts < mortals) ? GameTeam.Ghost : GameTeam.Mortal;
        int playerId = seat >= 0 ? current[seat].PlayerId : current.Count;
        Commit(rows =>
        {
            PlayerRosterEntry entry =
                seat >= 0
                    ? rows[seat]
                    : new PlayerRosterEntry
                    {
                        PlayerId = playerId,
                        Username = $"Player {clientId}",
                        Team = initialTeam,
                    };
            entry.ClientId = clientId;
            entry.WasClaimed = true;
            entry.ColorIndex = entry.Team == GameTeam.Mortal ? mortalColor : ghostColor;
            if (seat >= 0)
                rows[seat] = entry;
            else
                rows.Add(entry);
            if (InOverworld && preferredId < 0) BalanceTeams(rows);
        });
        handoff?.RememberPlayer(clientId, playerId);
        return true;
    }

    public PlayerRosterEntry? FindByClientId(ulong clientId)
    {
        if (clientId == UnclaimedClientId)
            return null;
        foreach (PlayerRosterEntry entry in _roster.Value.Rows)
            if (entry.ClientId == clientId)
                return entry;
        return null;
    }

    public PlayerRosterEntry? FindByPlayerId(int playerId)
    {
        foreach (PlayerRosterEntry entry in _roster.Value.Rows)
            if (entry.PlayerId == playerId)
                return entry;
        return null;
    }

    // ------------------------------------------------------------------
    // Minigame-facing API: points move through one server RPC so every
    // machine ends the round with the same numbers.
    // ------------------------------------------------------------------

    /// <summary>Add points to one player by their stable player id.</summary>
    public static void AddPoints(int playerId, int points)
    {
        // Only the server awards a result for an explicit player.
        if (Local != null && !Local.IsServer)
            return;
        SubmitLocalResult(playerId, points, GameTeam.Mortal, 0);
    }

    /// <summary>Add points for the local player only.</summary>
    public static void AddLocalPoints(int points) =>
        SubmitLocalResult(-1, points, GameTeam.Mortal, 0);

    // End-of-minigame submit: playerPoints land on the local player, teamPoints
    // on every entry of the local player's team. playerId -1 means "the local player".
    public static void SubmitLocalResult(
        int playerId,
        int playerPoints,
        GameTeam team,
        int teamPoints
    )
    {
        if (NetworkManager.Singleton is not { IsListening: true, ShutdownInProgress: false })
            return;
        PlayerRoster roster = Local;
        if (roster == null)
        {
            Debug.LogWarning("Result ignored: the session roster has not spawned.");
            return;
        }

        if (playerId < 0)
            playerId = roster.LocalPlayerId;
        if (playerId < 0 && teamPoints == 0)
        {
            Debug.LogWarning("SubmitLocalResult: not on roster yet.");
            return;
        }

        if (
            roster.IsSpawned
            && roster.NetworkManager.IsListening
            && !roster.NetworkManager.ShutdownInProgress
        )
            roster.SubmitResultServerRpc(playerId, playerPoints, team, teamPoints);
    }

    [Rpc(SendTo.Server)]
    void SubmitResultServerRpc(
        int playerId,
        int playerPoints,
        GameTeam team,
        int teamPoints,
        RpcParams rpcParams = default
    )
    {
        ulong sender = rpcParams.Receive.SenderClientId;
        if (sender != Unity.Netcode.NetworkManager.ServerClientId)
        {
            if (InOverworld || teamPoints != 0 || FindByClientId(sender)?.PlayerId != playerId)
                return;
        }

        Commit(rows =>
        {
            if (playerId >= 0)
            {
                int index = rows.FindIndex(e => e.PlayerId == playerId);
                if (index < 0)
                    Debug.LogWarning($"SubmitResult: no roster entry {playerId}.");
                else
                {
                    PlayerRosterEntry entry = rows[index];
                    entry.AddPoints(playerPoints);
                    rows[index] = entry;
                }
            }

            for (int i = 0; i < rows.Count; i++)
            {
                if (teamPoints == 0 || rows[i].Team != team)
                    continue;
                if (rows[i].ClientId == UnclaimedClientId)
                    continue; // empty seat scores nothing
                PlayerRosterEntry entry = rows[i];
                entry.AddPoints(teamPoints);
                rows[i] = entry;
            }
        });
    }

    // ------------------------------------------------------------------
    // Identity plumbing driven by PlayerIdentity / PlayerRosterSetup
    // ------------------------------------------------------------------

    public static void ServerSetUsername(ulong clientId, string username) =>
        Local?.ApplyUsername(clientId, username);

    public static void ServerSetTeam(int playerId, GameTeam team) =>
        Local?.ApplyTeam(playerId, team);

    void ApplyUsername(ulong clientId, string username)
    {
        if (
            !IsServer
            || !CanSetUsername
            || clientId == UnclaimedClientId
            || string.IsNullOrWhiteSpace(username)
        )
            return;

        Commit(rows =>
        {
            int index = rows.FindIndex(e => e.ClientId == clientId);
            if (index < 0)
                return;
            PlayerRosterEntry entry = rows[index];
            entry.Username = username.Trim();
            rows[index] = entry;
        });
    }

    void ApplyTeam(int playerId, GameTeam team)
    {
        if (!IsServer || !CanSwitchTeams || ColorsFor(team) == null)
            return;
        int index = _roster.Value.Rows.FindIndex(e => e.PlayerId == playerId);
        if (index < 0)
            return;
        PlayerRosterEntry entry = _roster.Value.Rows[index];
        if (entry.Team == team)
            return;
        TeamCounts(_roster.Value.Rows, out int mortals, out int ghosts);
        int targetSize = team == GameTeam.Mortal ? mortals : ghosts;
        int previousSize = entry.Team == GameTeam.Mortal ? mortals : ghosts;
        if (targetSize + 1 > previousSize)
            return;
        byte colorIndex = UnclaimedColorIndex;
        if (
            entry.ClientId != UnclaimedClientId
            && UsesTeamColors
            && !TryFindAvailableColor(team, out colorIndex)
        )
        {
            Debug.LogWarning(
                $"PlayerRoster: {team} has no available player color; team unchanged."
            );
            return;
        }

        entry.Team = team;
        entry.ColorIndex = colorIndex;
        Commit(rows => rows[index] = entry);
    }

    static void TeamCounts(List<PlayerRosterEntry> rows, out int mortals, out int ghosts)
    {
        mortals = ghosts = 0;
        foreach (PlayerRosterEntry row in rows)
        {
            if (row.ClientId == UnclaimedClientId) continue;
            if (row.Team == GameTeam.Mortal) mortals++;
            else ghosts++;
        }
    }

    void BalanceTeams(List<PlayerRosterEntry> rows)
    {
        TeamCounts(rows, out int mortals, out int ghosts);
        if (Math.Abs(mortals - ghosts) <= 1) return;
        GameTeam smaller = mortals < ghosts ? GameTeam.Mortal : GameTeam.Ghost;
        int moves = Math.Abs(mortals - ghosts) / 2;
        ulong colorsInUse = 0;
        int capacity = Math.Min(ColorsFor(smaller).Length, MaxTeamColors);
        foreach (PlayerRosterEntry row in rows)
            if (row.ClientId != UnclaimedClientId && row.Team == smaller && row.ColorIndex < capacity)
                colorsInUse |= 1UL << row.ColorIndex;

        // Move the newest seats first and keep every other team's assignment.
        for (int i = rows.Count - 1; i >= 0 && moves > 0; i--)
        {
            PlayerRosterEntry row = rows[i];
            if (row.ClientId == UnclaimedClientId || row.Team == smaller) continue;
            byte color = UnclaimedColorIndex;
            if (UsesTeamColors)
            {
                for (byte index = 0; index < capacity; index++)
                {
                    if ((colorsInUse & (1UL << index)) != 0) continue;
                    color = index;
                    colorsInUse |= 1UL << index;
                    break;
                }
                if (color == UnclaimedColorIndex) break;
            }
            row.Team = smaller;
            row.ColorIndex = color;
            rows[i] = row;
            moves--;
        }
        // Players moved to the other realm must cast a fresh cabin vote.
        for (int i = _cabinVotes.Count - 1; i >= 0; i--)
        {
            CabinBallot ballot = _cabinVotes[i];
            PlayerRosterEntry? before = FindByClientId(ballot.Voter);
            if (before.HasValue && rows.Exists(row => row.ClientId == ballot.Voter && row.Team != before.Value.Team))
                _cabinVotes.RemoveAt(i);
        }
    }

    // ------------------------------------------------------------------
    // Minigame-facing API: one call moves the whole session. The connection,
    // the seats, and the scores all ride along, there and back.
    // ------------------------------------------------------------------

    /// <summary>Send every connected player into the named scene.</summary>
    public static void GoTo(string sceneName)
    {
        NetworkManager manager = NetworkManager.Singleton;
        if (
            manager is not { IsListening: true, IsConnectedClient: true, ShutdownInProgress: false }
        )
            return;
        // Overworld exits are authorized only by the completed server ballot.
        if (InOverworld)
            return;

        OverworldSessionHandoff handoff = OverworldSessionHandoff.Local;
        if (handoff != null && handoff.Handles(sceneName))
        {
            handoff.Travel(sceneName);
            return;
        }

        PlayerRoster roster = Local;
        if (roster == null || !roster.IsSpawned)
        {
            Debug.LogError(
                "PlayerRoster.GoTo: there is no live GameSession object. Host or join a session first."
            );
            return;
        }

        if (!InBuildSettings(sceneName))
        {
            Debug.LogError(
                $"PlayerRoster.GoTo: nobody can load '{sceneName}' because it is not in File > Build Settings."
            );
            return;
        }

        if (manager.IsServer)
            roster.ServerMove(sceneName);
        else
            roster.RequestMoveServerRpc(sceneName);
    }

    /// <summary>End the minigame: everyone goes back to the overworld with their scores.</summary>
    public static void ReturnToOverworld() => GoTo(OverworldScene);

    static bool InBuildSettings(string sceneName)
    {
        for (int i = 0; i < SceneManager.sceneCountInBuildSettings; i++)
            if (
                System.IO.Path.GetFileNameWithoutExtension(SceneUtility.GetScenePathByBuildIndex(i))
                == sceneName
            )
                return true;
        return false;
    }

    // The server is the one that loads; Netcode repeats the trip on every
    // connected client, so nobody has to check who is hosting.
    void ServerMove(string sceneName)
    {
        if (InOverworld)
            return;

        OverworldSessionHandoff handoff = OverworldSessionHandoff.Local;
        if (handoff != null && handoff.Handles(sceneName))
        {
            handoff.Travel(sceneName);
            return;
        }

        if (!InBuildSettings(sceneName))
            return;

        if (_tripUnderway)
        {
            Debug.LogWarning(
                $"PlayerRoster.GoTo: a trip is already running, so '{sceneName}' was skipped."
            );
            return;
        }

        if (SceneManager.GetActiveScene().name == sceneName)
        {
            Debug.Log($"PlayerRoster.GoTo: everyone is already in '{sceneName}'.");
            return;
        }

        _tripUnderway = true;

        // A minigame that paused with Time.timeScale = 0 would stall the trip:
        // Netcode tracks it with ordinary frames.
        Time.timeScale = 1f;

        try
        {
            SceneEventProgressStatus status = NetworkManager.SceneManager.LoadScene(
                sceneName,
                LoadSceneMode.Single
            );
            if (status != SceneEventProgressStatus.Started)
            {
                _tripUnderway = false;
                Debug.LogError(
                    $"PlayerRoster.GoTo: the trip to '{sceneName}' did not start ({status}). One trip at a time, and the scene has to be in Build Settings."
                );
            }
        }
        catch (Exception e)
        {
            _tripUnderway = false;
            Debug.LogError($"PlayerRoster.GoTo: the trip to '{sceneName}' failed: {e.Message}");
        }
    }

    [Rpc(SendTo.Server)]
    void RequestMoveServerRpc(string sceneName) => ServerMove(sceneName);

    // This computer finished loading the scene, so it parks its own player right
    // away instead of waiting for the slowest computer.
    void HandleLocalArrival(ulong clientId, string sceneName, LoadSceneMode mode)
    {
        if (clientId != NetworkManager!.LocalClientId)
            return;

        Time.timeScale = 1f;

        if (sceneName == OverworldScene)
            LandLocalPlayer();
    }

    // A machine that joins a session already sitting in the overworld finishes
    // its first sync instead of a scene trip, so it lands here.
    void HandleLocalSync(ulong clientId)
    {
        if (clientId != NetworkManager!.LocalClientId)
            return;

        Time.timeScale = 1f;

        if (InOverworld)
            LandLocalPlayer();
    }

    // The whole group's trip is over. This is what a minigame waits on to start
    // its round. A trip where somebody took too long also counts as over, and
    // that machine is not always named in the log, so check for a missing player.
    void HandleSceneTripFinished(
        string sceneName,
        LoadSceneMode mode,
        List<ulong> clientsCompleted,
        List<ulong> clientsTimedOut
    )
    {
        _tripUnderway = false;

        if (clientsTimedOut.Count > 0)
            Debug.LogWarning(
                $"PlayerRoster: {clientsTimedOut.Count} player(s) did not confirm they reached '{sceneName}'."
            );

        WarnAboutSceneNetworkManager();

        SceneArrived?.Invoke(this, new SceneArrivedArgs { sceneName = sceneName });
    }

    // A minigame scene may carry its own NetworkManager. It is left alone,
    // because that scene belongs to another student, and it controls nothing
    // while this session is running.
    void WarnAboutSceneNetworkManager()
    {
        foreach (
            NetworkManager other in FindObjectsByType<NetworkManager>(
                FindObjectsInactive.Exclude,
                FindObjectsSortMode.None
            )
        )
        {
            if (other == NetworkManager)
                continue;

            Debug.LogWarning(
                $"PlayerRoster: '{other.gameObject.name}' came with the scene that just loaded. It is a second NetworkManager and it controls nothing while this session runs."
            );
        }
    }

    internal void LandLocalPlayer(NetworkObject mine = null)
    {
        if (!InOverworld || OverworldRealm.Local == null)
            return;
        mine ??= NetworkManager.LocalClient?.PlayerObject;
        if (mine == null || !mine.IsSpawned || !mine.IsOwner)
            return;

        PlayerRosterEntry? seat = FindByClientId(NetworkManager.LocalClientId);
        if (!seat.HasValue)
            return;

        int slot =
            seat.Value.ColorIndex == UnclaimedColorIndex
                ? seat.Value.PlayerId
                : seat.Value.ColorIndex;
        Vector3 landing = OverworldRealm.Local.GetArrival(seat.Value.Team, slot);
        NetworkTransform move = mine.GetComponent<NetworkTransform>();

        CharacterController controller = mine.GetComponent<CharacterController>();
        bool wasEnabled = controller != null && controller.enabled;
        if (controller != null)
            controller.enabled = false;
        if (move != null)
            move.Teleport(landing, Quaternion.identity, mine.transform.localScale);
        else
            mine.transform.SetPositionAndRotation(landing, Quaternion.identity);
        if (controller != null)
            controller.enabled = wasEnabled;
        mine.GetComponent<PlayerController>()?.ResetVerticalSpeed();
        _hasLanded = true;
        _landedTeam = seat.Value.Team;
    }

    void HandleRosterChanged(RosterRows previous, RosterRows next)
    {
        if (InOverworld)
        {
            PlayerRosterEntry? mine = FindByClientId(NetworkManager.LocalClientId);
            if (mine.HasValue && (!_hasLanded || mine.Value.Team != _landedTeam))
                LandLocalPlayer();
        }
        RaiseRosterChanged();
    }

    void RaiseRosterChanged() =>
        PlayerRosterUpdated?.Invoke(
            this,
            new PlayerRosterUpdatedArgs { playerCount = _roster.Value.Rows.Count }
        );
}
