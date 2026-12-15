using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Networking.Transport.Relay;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed partial class OverworldSessionHandoff : MonoBehaviour
{
    public enum SessionDriver { NetworkManager, SessionManager, Maze, Basic, Buttons }

    [Serializable]
    public struct Destination
    {
        public string scene;
        public SessionDriver driver;
        public string hostButtonPath;
        public string clientButtonPath;
        public GameObject playerPrefab;
    }

    [Serializable]
    sealed class TravelState
    {
        public int id;
        public string scene;
        public string relayJoinCode;
        public RelaySessionRoom.SplitRound split;
    }

    [SerializeField] Destination[] _destinations;
    [SerializeField] GameObject _sessionPrefab;
    [SerializeField] GameObject _hudPrefab;

    const string MessageName = "Overworld.SessionHandoff";
    const byte Prepare = 0;
    const byte Ready = 1;
    const byte Request = 2;
    const byte Cancel = 3;
    const byte Commit = 4;
    const byte SnapshotReady = 7;
    const int RelayMaxConnections = PlayerRoster.MaxPlayers; // One spare remote connection for a capacity rejection.
    const string SessionFull = "This session is full. Use Relay to host up to eight players.";
    const string SeatsReserved = "Open seats are reserved for players reconnecting.";
    const string AlreadyConnected = "This player is already connected.";
    const string IncompatiblePlayer = "This player is using an incompatible game build.";
    const string KitchenScene = "Kitchen Fighters";
    const string PogoScene = "PogoParkTestingScene";
    const string RelayProtocol = "dtls";
    public static OverworldSessionHandoff Local { get; private set; }
    public static event Action<SessionManager.SessionChangedArgs> StateChanged;
    internal static event Action<string> TravelCommitted;
    public NetworkManager Manager => _manager;
    public bool IsTravelling => _preparing != null || _pending != null;
    public bool IsRoundReady => _manager is { IsConnectedClient: true, ShutdownInProgress: false } &&
        !IsTravelling && !IsRecoveryBlocking;
    internal int LegCapacity => _room != null && PlayerRoster.InOverworld
        ? PlayerRoster.MaxPlayers : PlayerRoster.MaxMinigamePlayers;
    public bool IsStarting => _configuring || _recovering || _ending ||
        _manager != null && _manager.IsListening && !_manager.IsConnectedClient;
    public string RelayJoinCode => _manager != null && _manager.IsHost && _manager.IsConnectedClient
        ? _room?.Code : null;
    public SessionManager.SessionChangedArgs State => new()
    {
        status = IsTravelling ? "Travelling..." : _status ?? (IsStarting ? "Connecting..." :
            _manager != null && _manager.IsConnectedClient
                ? _manager.IsHost ? "Connected: Host" : "Connected: Client" : "Disconnected"),
        connected = _manager != null && _manager.IsConnectedClient,
        connecting = IsTravelling || IsStarting,
    };

    Guid _identity = Guid.NewGuid();
    readonly Dictionary<ulong, Guid> _connectionIdentities = new();
    readonly Dictionary<Guid, int> _playerIdentities = new();
    readonly HashSet<ulong> _waiting = new();
    readonly List<CameraLockLook> _pausedKitchenLooks = new();
    NetworkManager _manager;
    UnityTransport _transport;
    SessionDriver _driver;
    Button _hostButton;
    Button _clientButton;
    Action<NetworkManager.ConnectionApprovalRequest, NetworkManager.ConnectionApprovalResponse> _nativeApproval;
    bool _approveAll;
    bool _host;
    bool _quitting;
    bool _loading;
    bool _committed;
    bool _configuring;
    bool _cancelStarting;
    bool _joining;
    string _status;
    string _relayJoinCode;
    int _travelId;
    UnityTransport.ConnectionAddressData _directConnection;
    RelayServerData? _nextRelayData;
    string _cabin;
    PlayerRosterEntry[] _players;
    string[] _completed = Array.Empty<string>();
    CommitSnapshot _stagedTravel;
    TravelState _preparing;
    TravelState _pending;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetState()
    {
        Local = null;
        StateChanged = null;
        TravelCommitted = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Bootstrap()
    {
        var prefab = Resources.Load<OverworldSessionHandoff>(nameof(OverworldSessionHandoff));
        if (prefab != null) Instantiate(prefab);
    }

    void Awake()
    {
        if (Local != null) { Destroy(gameObject); return; }
        Local = this;
        DontDestroyOnLoad(gameObject);
        SceneManager.sceneLoaded += HandleSceneLoaded;
        PlayerRoster.PlayerRosterUpdated += CacheRoster;
        PlayerRoster.CabinProgressChanged += CacheCompletedCabins;
    }

    void Start()
    {
        // The Editor can enter Play Mode without a single-mode sceneLoaded event.
        if (_manager == null)
            HandleSceneLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
    }

    void OnApplicationQuit() => _quitting = true;

    void OnDestroy()
    {
        if (Local != this) return;
        PlayerRoster.PlayerRosterUpdated -= CacheRoster;
        PlayerRoster.CabinProgressChanged -= CacheCompletedCabins;
        Unbind();
        SceneManager.sceneLoaded -= HandleSceneLoaded;
        Local = null;
    }

    public bool Handles(string scene)
    {
        if (scene == PlayerRoster.OverworldScene) return true;
        foreach (Destination destination in _destinations)
            if (destination.scene == scene) return true;
        return false;
    }

    Destination FindDestination(string scene)
    {
        foreach (Destination destination in _destinations)
            if (destination.scene == scene) return destination;
        throw new InvalidOperationException("No overworld session route for " + scene);
    }

    void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode != LoadSceneMode.Single || !Handles(scene.name)) return;
        // NetworkManager leaves the scene for DontDestroyOnLoad during Awake.
        NetworkManager owner = NetworkManager.Singleton;
        if (owner == null) throw new InvalidOperationException(scene.name + " has no native NetworkManager.");
        _hostButton = null;
        _clientButton = null;
        _driver = SessionDriver.SessionManager;
        if (scene.name != PlayerRoster.OverworldScene)
        {
            Destination destination = FindDestination(scene.name);
            _driver = destination.driver;
            GameObject player = destination.playerPrefab;
            if (player != null)
            {
                owner.NetworkConfig.PlayerPrefab = player;
                bool registered = false;
                foreach (NetworkPrefab prefab in owner.NetworkConfig.Prefabs.Prefabs)
                    if (prefab.Prefab == player) { registered = true; break; }
                if (!registered) owner.AddNetworkPrefab(player);
            }
            if (destination.driver == SessionDriver.Buttons)
            {
                _hostButton = GameObject.Find(destination.hostButtonPath).GetComponent<Button>();
                _clientButton = GameObject.Find(destination.clientButtonPath).GetComponent<Button>();
            }
        }
        else
        {
            // A minigame can unload its camera without resetting the global cursor.
            // Disable a surviving lock immediately; Destroy is deferred to frame end.
            foreach (CameraMouseLock cameraLock in FindObjectsByType<CameraMouseLock>(
                FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                cameraLock.enabled = false;
                Destroy(cameraLock);
            }
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        Bind(owner);
        _pausedKitchenLooks.Clear();
        if (!owner.IsConnectedClient) PauseKitchenLooks();
        if (scene.name != PlayerRoster.OverworldScene)
        {
            SessionHud.SuppressLegacyConnections(scene);
            EnsureCornerHud(scene);
        }
        if (_pending?.scene == scene.name) StartCoroutine(StartDestination(scene));
        PublishState();
    }

    void EnsureCornerHud(Scene scene)
    {
        foreach (SessionHud hud in FindObjectsByType<SessionHud>(FindObjectsSortMode.None))
            if (hud.isActiveAndEnabled && hud.gameObject.scene == scene) return;

        bool needsEventSystem = EventSystem.current == null;
        GameObject controls = Instantiate(_hudPrefab);
        controls.GetComponentInChildren<EventSystem>(true).gameObject.SetActive(needsEventSystem);
    }

    void Bind(NetworkManager owner)
    {
        if (_manager == owner) return;
        Unbind();
        _manager = owner;
        _transport = (UnityTransport)owner.NetworkConfig.NetworkTransport;
        // Scene sync and the return snapshot can arrive in the same burst as
        // gameplay packets. The stock 128-slot queue dropped packets with three peers.
        _transport.MaxPacketQueueSize = Math.Max(_transport.MaxPacketQueueSize, 512);
        _connectionIdentities.Clear();
        _approveAll = !owner.NetworkConfig.ConnectionApproval;
        owner.NetworkConfig.ConnectionApproval = true;
        owner.NetworkConfig.ConnectionData = _identity.ToByteArray();
        bool registered = false;
        foreach (NetworkPrefab prefab in owner.NetworkConfig.Prefabs.Prefabs)
            if (prefab.Prefab == _sessionPrefab) { registered = true; break; }
        if (!registered) owner.AddNetworkPrefab(_sessionPrefab);
        _nativeApproval = owner.ConnectionApprovalCallback;
        owner.ConnectionApprovalCallback = ObserveApproval;
        owner.OnClientConnectedCallback += HandleConnected;
        owner.OnClientDisconnectCallback += HandleDisconnected;
        owner.OnClientStopped += HandleStopped;
        owner.OnClientStarted += HandleClientStarted;
        owner.OnServerStarted += HandleServerStarted;
        owner.OnTransportFailure += HandleTransportFailure;
        owner.OnPreShutdown += PauseKitchenLooks;
    }

    void Unbind()
    {
        if (_manager == null) return;
        _manager.CustomMessagingManager?.UnregisterNamedMessageHandler(MessageName);
        if (_manager.ConnectionApprovalCallback == ObserveApproval) _manager.ConnectionApprovalCallback = _nativeApproval;
        _nativeApproval = null;
        _manager.OnClientConnectedCallback -= HandleConnected;
        _manager.OnClientDisconnectCallback -= HandleDisconnected;
        _manager.OnClientStopped -= HandleStopped;
        _manager.OnClientStarted -= HandleClientStarted;
        _manager.OnServerStarted -= HandleServerStarted;
        _manager.OnTransportFailure -= HandleTransportFailure;
        _manager.OnPreShutdown -= PauseKitchenLooks;
        _manager = null;
        _transport = null;
    }

    void ObserveApproval(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
    {
        ulong clientId = request.ClientNetworkId;
        if (_pending != null || _ending || _manager.ShutdownInProgress)
        {
            response.Reason = "The host is closing this connection.";
            return;
        }
        if (request.Payload == null || request.Payload.Length != 16)
        {
            response.Reason = IncompatiblePlayer;
            return;
        }

        Guid identity = new(request.Payload);
        if (identity == Guid.Empty)
        {
            response.Reason = IncompatiblePlayer;
            return;
        }
        if (!CanJoinSplitLeg(identity))
        {
            response.Reason = SeatsReserved;
            return;
        }
        int occupied = _manager.ConnectedClientsIds.Count;
        int reserved = _returning.Count;
        foreach (var connection in _connectionIdentities)
        {
            // NGO batches approvals; accepted requests can take a slot before they
            // appear in ConnectedClients. Rejected or timed-out IDs take none.
            bool connected = _manager.ConnectedClients.ContainsKey(connection.Key);
            if (!connected && !_manager.PendingClients.ContainsKey(connection.Key)) continue;
            if (connection.Value == identity)
            {
                response.Reason = AlreadyConnected;
                return;
            }
            if (!connected) ++occupied;
            if (_returning.Contains(connection.Value)) --reserved;
        }
        if (clientId != NetworkManager.ServerClientId)
        {
            if (occupied >= LegCapacity)
            {
                response.Reason = SessionFull;
                return;
            }
            if (!_returning.Contains(identity) && occupied + reserved >= LegCapacity)
            {
                response.Reason = SeatsReserved;
                return;
            }
        }

        _connectionIdentities[clientId] = identity; // Native approval may claim the roster seat.
        try
        {
            if (_nativeApproval != null) _nativeApproval(request, response);
            else if (_approveAll)
            {
                response.Approved = true;
                response.CreatePlayerObject = _manager.NetworkConfig.PlayerPrefab != null;
            }
        }
        finally
        {
            if (!response.Approved && !response.Pending && clientId != NetworkManager.ServerClientId)
                _connectionIdentities.Remove(clientId);
        }
    }

    public bool TryGetPlayerId(ulong clientId, out int playerId)
    {
        if (_connectionIdentities.TryGetValue(clientId, out Guid identity) &&
            _playerIdentities.TryGetValue(identity, out playerId)) return true;
        playerId = -1;
        return false;
    }

    public void RememberPlayer(ulong clientId, int playerId)
    {
        if (!_connectionIdentities.TryGetValue(clientId, out Guid identity)) return;
        Guid previous = identity;
        foreach (KeyValuePair<Guid, int> player in _playerIdentities)
        {
            if (player.Value != playerId) continue;
            previous = player.Key;
            break;
        }
        if (previous != identity) _playerIdentities.Remove(previous);
        _playerIdentities[identity] = playerId;
        if (_room == null) return;
        if (previous != identity) _joinOrder.Remove(previous);
        if (!_joinOrder.Contains(identity)) _joinOrder.Add(identity);
        _checkpointDirty = true;
    }

    public void RestoreRoster(PlayerRoster roster)
    {
        if (_players != null) roster.RestoreSession(PlayersForLeg(_players), _completed);
    }

    void HandleServerStarted()
    {
        _manager.CustomMessagingManager.RegisterNamedMessageHandler(MessageName, Receive);
        StartCoroutine(EnsureRoster(_manager));
    }

    void HandleClientStarted()
    {
        if (!_manager.IsServer) _manager.CustomMessagingManager.RegisterNamedMessageHandler(MessageName, Receive);
        PublishState();
    }

    IEnumerator EnsureRoster(NetworkManager owner)
    {
        yield return null;
        if (_manager == owner && owner != null && owner.IsServer && PlayerRoster.Local == null)
            Instantiate(_sessionPrefab).GetComponent<NetworkObject>().Spawn();
    }

    void HandleConnected(ulong clientId)
    {
        if (_manager.IsServer)
        {
            if (_connectionIdentities.TryGetValue(clientId, out Guid identity)) _returning.Remove(identity);
            if (clientId == _manager.LocalClientId && _returning.Count > 0) _returnDeadline = Now + 20;
            else if (_returning.Count == 0) _returnDeadline = 0;
            if (_room != null)
            {
                _checkpointDirty = true;
                // NGO's roster connection event follows this one. Establish the
                // seat first so the just-connected guest can recover immediately.
                if (PlayerRoster.Local is { IsSpawned: true } roster && roster.ServerEnsureEntry(clientId))
                    SendPartyCheckpoint();
            }
        }
        if (clientId == _manager.LocalClientId)
        {
            ResetRecoveryAttempt();
            _joining = false;
            _status = null;
        }
        PublishState();
    }

    void HandleDisconnected(ulong clientId)
    {
        if (clientId == _manager.LocalClientId) PauseKitchenLooks();
        if (_connectionIdentities.Remove(clientId)) _checkpointDirty = true;
        if (_manager.IsServer && _waiting.Remove(clientId)) StopWhenReady();
        PublishState();
    }

    void ShutdownNative(NetworkManager owner)
    {
        PauseKitchenLooks();
        owner.Shutdown();
    }

    void PauseKitchenLooks()
    {
        if (SceneManager.GetActiveScene().name != KitchenScene) return;
        foreach (CameraLockLook look in FindObjectsByType<CameraLockLook>(
            FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (!look.enabled) continue;
            look.enabled = false;
            _pausedKitchenLooks.Add(look);
        }
    }

    void ResumeSpawnedKitchenLooks()
    {
        if (!_manager.IsConnectedClient || _manager.ShutdownInProgress) return;
        for (int i = _pausedKitchenLooks.Count - 1; i >= 0; --i)
        {
            CameraLockLook look = _pausedKitchenLooks[i];
            if (look != null)
            {
                if (!look.IsSpawned || look.NetworkManager != _manager) continue;
                look.enabled = true;
            }
            _pausedKitchenLooks.RemoveAt(i);
        }
    }

    void StopPogoSpawnRecentering()
    {
        if (SceneManager.GetActiveScene().name == PogoScene &&
            FindFirstObjectByType<SpringPlayerSpawnPositionHandler>() is { } spawns)
            spawns.enabled = false;
    }

    public void Travel(string scene)
    {
        // Pogo's native return can replace its players even when a guest has
        // already requested travel. Do not recenter replacement Overworld avatars.
        if (_manager is { IsServer: true } && scene == PlayerRoster.OverworldScene &&
            _manager.NetworkConfig.PlayerPrefab is { } prefab && !prefab.GetComponent<SpringPlayerMovementInput>())
            StopPogoSpawnRecentering();

        if (_manager == null || !_manager.IsConnectedClient || _manager.ShutdownInProgress ||
            IsTravelling || IsRecoveryBlocking || !Handles(scene)) return;
        if (_manager.IsServer) BeginTravel(scene);
        else if (!HasSplit && !PlayerRoster.InOverworld && scene == PlayerRoster.OverworldScene)
            SendSignal(NetworkManager.ServerClientId, Request);
    }

    bool IsAuthorizedDestination(string scene) => PlayerRoster.Local is { IsSpawned: true } roster &&
        (PlayerRoster.InOverworld ? roster.CanTravelToVotedCabin(scene) : scene == PlayerRoster.OverworldScene);

    async void BeginTravel(string scene)
    {
        if (!_manager.IsServer || _manager.ShutdownInProgress || IsTravelling || IsRecoveryBlocking ||
            !IsAuthorizedDestination(scene)) return;
        if (!Loader.CanLoad(scene))
        {
            FailTravel(scene, $"Cannot load {scene}.");
            return;
        }

        if (scene == PlayerRoster.OverworldScene && HasSplit && !TryFinishSplit()) return;

        NetworkManager owner = _manager;
        var state = new TravelState { id = ++_travelId, scene = scene };
        if (!string.IsNullOrEmpty(_relayJoinCode))
        {
            // Preserve the live session until the replacement allocation and code are ready.
            _preparing = state;
            PublishState();
            string step = "Signing in to Unity Authentication (player-auth.services.api.unity.com)";
            try
            {
                await SignInToRelay();
                if (this == null || _preparing != state) return;
                step = "Preparing Relay travel (relay-allocations.services.api.unity.com)";
                if (PlayerRoster.InOverworld && owner.ConnectedClientsIds.Count > PlayerRoster.MaxMinigamePlayers)
                {
                    state.split = await RequestSplit(owner, state);
                    if (this == null || _preparing != state) return;
                }
                var nextRelay = await AllocateRelay();
                if (this == null || _preparing != state) return;
                _nextRelayData = nextRelay.data;
                state.relayJoinCode = nextRelay.code;
            }
            catch (Exception error)
            {
                if (this != null && _preparing == state)
                {
                    _preparing = null;
                    FailTravel(scene, RelaySessionRoom.Failure(step, error));
                }
                return;
            }
            _preparing = null;
            if (owner != _manager || !owner.IsListening || owner.ShutdownInProgress || !IsAuthorizedDestination(scene))
            {
                CancelSplitRequest();
                _nextRelayData = null;
                if (owner == _manager && owner.IsListening && !owner.ShutdownInProgress)
                    FailTravel(scene, "The cabin vote no longer authorizes travel.");
                else PublishState();
                return;
            }
        }

        _waiting.Clear();
        foreach (ulong clientId in owner.ConnectedClientsIds)
            if (clientId != owner.LocalClientId) _waiting.Add(clientId);
        PrepareLocal(state);
        if (_waiting.Count == 0)
        {
            StopWhenReady();
            return;
        }

        string json = JsonUtility.ToJson(state);
        using var writer = new FastBufferWriter(sizeof(byte) + FastBufferWriter.GetWriteSize(json), Allocator.Temp);
        writer.WriteValueSafe(Prepare);
        writer.WriteValueSafe(json);
        foreach (ulong clientId in _waiting)
            owner.CustomMessagingManager.SendNamedMessage(MessageName, clientId, writer, NetworkDelivery.ReliableSequenced);
        StartCoroutine(WaitForReady(owner, state, null));
    }

    IEnumerator WaitForReady(NetworkManager owner, TravelState state, CommitSnapshot snapshot)
    {
        yield return new WaitForSecondsRealtime(12);
        if (_manager != owner || _pending != state || _stagedTravel != snapshot || _committed ||
            _waiting.Count == 0 || !owner.IsListening || owner.ShutdownInProgress) yield break;

        foreach (ulong clientId in owner.ConnectedClientsIds)
            if (clientId != owner.LocalClientId) SendSignal(clientId, Cancel, state.id);
        string peers = string.Join(", ", _waiting);
        string step = snapshot == null ? "travel preparation" : "progress snapshot";
        _waiting.Clear();
        _pending = null;
        _stagedTravel = null;
        CancelSplitRequest();
        _nextRelayData = null;
        FailTravel(state.scene, $"Travel cancelled: no {step} acknowledgement from peer(s) {peers}. Check their connection and Player log.");
    }

    void FailTravel(string scene, string status)
    {
        PlayerRoster.Local?.CancelVotedCabinTravel(scene);
        ReportFailure(status);
    }

    void PrepareLocal(TravelState state)
    {
        _pending = state;
        _status = null;
        _host = _manager.IsServer;
        _directConnection = _transport.ConnectionData;
        Time.timeScale = 1f;
        PublishState();
    }

    void StopWhenReady()
    {
        if (!_manager.IsServer || _pending == null || _waiting.Count != 0 || _manager.ShutdownInProgress) return;
        if (_committed)
        {
            ShutdownNative(_manager);
            return;
        }

        if (_stagedTravel == null)
        {
            StagePreparedTravel();
            return;
        }
        if (_room != null)
        {
            if (!_roomBusy) CommitRelayTravel(_stagedTravel);
            return;
        }
        CommitPreparedTravel(_stagedTravel);
    }

    void StagePreparedTravel()
    {
        string scene = _pending.scene;
        string currentScene = SceneManager.GetActiveScene().name;
        bool departing = currentScene == PlayerRoster.OverworldScene && scene != PlayerRoster.OverworldScene;
        bool returning = currentScene == _cabin && scene == PlayerRoster.OverworldScene;
        PlayerRoster roster = PlayerRoster.Local;
        PlayerRosterEntry[] players = roster.Snapshot();
        string[] completed = roster.CompletedScenes();
        if (returning)
        {
            // Netcode removes the peer before notifying us, but PlayerRoster
            // releases its seat in the later connection event.
            var connected = _manager.ConnectedClients;
            for (int i = 0; i < players.Length; i++)
                if (!connected.ContainsKey(players[i].ClientId))
                    players[i].ClientId = PlayerRoster.UnclaimedClientId;
            if (HasSplit) players = MergeSplitAwards(players);
        }
        if (departing || returning) PlayerRoster.PrepareRoundSnapshot(players, returning);
        if (returning) completed = CompleteCurrentCabin(completed);
        RelaySessionRoom.Route route = _room != null ? NewRoute(scene, _pending.relayJoinCode) : null;
        if (route != null)
        {
            route.completed = completed;
            route.split = _pending.split;
        }
        var snapshot = new CommitSnapshot { id = _pending.id, route = route, players = players, completed = completed };
        _stagedTravel = snapshot;
        if (_manager.ConnectedClientsIds.Count <= (_manager.IsHost ? 1 : 0))
        {
            StopWhenReady();
            return;
        }
        // The Lobby route is the commit record. Give every remaining peer the
        // corresponding progress before publishing it, even if Commit is lost.
        using var message = JsonMessage(StageSnapshotMessage, snapshot);
        foreach (ulong clientId in _manager.ConnectedClientsIds)
        {
            if (clientId == _manager.LocalClientId) continue;
            _waiting.Add(clientId);
            _manager.CustomMessagingManager.SendNamedMessage(MessageName, clientId, message, NetworkDelivery.ReliableFragmentedSequenced);
        }
        StartCoroutine(WaitForReady(_manager, _pending, snapshot));
    }

    void CommitPreparedTravel(CommitSnapshot snapshot)
    {
        StopPogoSpawnRecentering();
        ConfigureSplitLeg(snapshot, _pending);
        _players = snapshot.players;
        _completed = snapshot.completed;
        if (snapshot.route != null) ApplyRoute(snapshot.route);
        else _cabin = _pending.scene == PlayerRoster.OverworldScene ? null : _pending.scene;
        _stagedTravel = null;
        _committed = true;
        _returnDeadline = 0;
        if (_manager.ConnectedClientsIds.Count <= (_manager.IsHost ? 1 : 0))
        {
            ShutdownNative(_manager);
            return;
        }
        using var message = SignalMessage(Commit, _pending.id);
        foreach (ulong clientId in _manager.ConnectedClientsIds)
        {
            if (clientId == _manager.LocalClientId) continue;
            _waiting.Add(clientId);
            if (_connectionIdentities.TryGetValue(clientId, out Guid identity) && !IsSecondSeat(identity))
                _returning.Add(identity);
            _manager.CustomMessagingManager.SendNamedMessage(MessageName, clientId, message, NetworkDelivery.ReliableSequenced);
        }
        StartCoroutine(FinishCommittedTravel(_manager, _pending));
    }

    IEnumerator FinishCommittedTravel(NetworkManager owner, TravelState state)
    {
        // A committed peer leaves after receiving Commit. Do not let a lost peer hold the host indefinitely.
        yield return new WaitForSecondsRealtime(5);
        if (_manager == owner && _pending == state && owner.IsListening && !owner.ShutdownInProgress)
            ShutdownNative(owner);
    }

    void HandleStopped(bool wasHost)
    {
        // StartClient/StartHost can synchronously shut down before returning false.
        // ConfigureAndStart reports that failure and owns the single retry.
        if (_quitting || _configuring) return;
        string reason = _manager.DisconnectReason;
        if (_committed)
        {
            if (!_loading) StartCoroutine(LoadDestination(announceTravel: true));
        }
        else if (_secondLeg && !_explicitStop)
        {
            ClearNativeLeg();
            _joining = false;
            if (wasHost && _finishedLeg == null)
                _finishedLeg = new RelaySessionRoom.RoundResult
                    { version = _route.version, awards = Array.Empty<RelaySessionRoom.RoundAward>() };
            _status = "Group connection closed. Waiting for the party to reunite…";
        }
        else if (!wasHost && !_explicitStop && CanRecover && !IsAdmissionRejection(reason))
        {
            ClearNativeLeg();
            // Netcode supplies a disconnect reason for transport loss too. The
            // private room, not this diagnostic string, records an explicit end.
            if (!_recovering || Now < _recoveryDeadline)
                BeginRecovery(_joining ? _status : reason);
            else FailRecovery(_status ?? "No replacement host could be reached.");
        }
        else
        {
            if (!string.IsNullOrEmpty(reason)) _status = reason;
            else if (_joining) _status ??= _room == null ? "Could not connect to the host."
                : "Relay allocation joined, but the DTLS game connection to the host failed. Check UDP access and the Player log.";
            _joining = false;
            ClearNativeLeg();
            bool closeRoom = wasHost && _explicitStop && _ownsRoom && _route?.ended == true;
            ReleaseRoom(closeRoom, preserveRoute: wasHost && !closeRoom);
            ClearPartyState();
        }
        PublishState();
    }

    IEnumerator LoadDestination(bool announceTravel)
    {
        _loading = true;
        // Let the old manager finish invoking all of its stop handlers.
        yield return null;
        string scene = _pending.scene;
        if (announceTravel && SceneManager.GetActiveScene().name != scene) TravelCommitted?.Invoke(scene);
        NetworkManager old = _manager;
        Unbind();
        foreach (GameObject root in SceneManager.GetActiveScene().GetRootGameObjects())
            root.SetActive(false);
        foreach (GameSessionManager bootstrap in FindObjectsByType<GameSessionManager>(FindObjectsSortMode.None))
            Destroy(bootstrap.gameObject);
        foreach (SessionManager session in FindObjectsByType<SessionManager>(FindObjectsSortMode.None))
            Destroy(session.gameObject);
        Destroy(old.gameObject);
        // Complete transport disposal and deferred destruction before native scene Awake runs.
        yield return null;
        Loader.Load(scene);
    }

    IEnumerator StartDestination(Scene scene)
    {
        yield return null;
        while (Loader.IsPreparing(scene) && SceneManager.GetActiveScene() == scene)
            yield return null;
        if (SceneManager.GetActiveScene() != scene || _pending?.scene != scene.name)
            yield break;

        string code = _pending.relayJoinCode;
        RelayServerData? relay = _nextRelayData;
        _nextRelayData = null;
        _pending = null;
        _waiting.Clear();
        _committed = false;
        _loading = false;
        if (relay.HasValue && !_ownsRoom && !_secondLeg)
        {
            ReleaseRoom(false, preserveRoute: true);
            ClearPartyState();
            PublishState();
            yield break;
        }
        // UTP retries connection requests while the host is still loading; do not rejoin the allocation.
        ConfigureAndStart(_host, !string.IsNullOrEmpty(code), code, relay);
        if (_secondLeg) _nextSplitPoll = Now;
    }

    void ClearNativeLeg()
    {
        _preparing = null;
        _pending = null;
        _waiting.Clear();
        _nextRelayData = null;
        _relayJoinCode = null;
        _connectionIdentities.Clear();
    }

    public void StartDebugSession(bool host, bool useRelay, string joinCode)
    {
        if (_manager == null || _manager.IsListening || _manager.ShutdownInProgress || IsTravelling || IsStarting) return;
        string code = host || !useRelay ? null : joinCode?.Trim().ToUpperInvariant();
        if (useRelay && !host && string.IsNullOrEmpty(code))
        {
            _status = "Enter the host's session code.";
            PublishState();
            return;
        }
        if (host || !useRelay) ClearPartyState();
        _directConnection = _transport.ConnectionData;
        _explicitStop = false;
        ConfigureAndStart(host, useRelay, code);
    }

    async void ConfigureAndStart(bool host, bool useRelay, string code, RelayServerData? relay = null)
    {
        NetworkManager owner = _manager;
        string step = "Starting the native game connection";
        bool startingNative = false;
        if (!_recovering) _status = null;
        _configuring = true;
        PublishState();
        try
        {
            if (useRelay)
            {
                await _roomDeparture;
                if (!CanStart(owner)) return;
                step = "Initializing Unity Gaming Services";
                if (UnityServices.State != ServicesInitializationState.Initialized)
                    await UnityServices.InitializeAsync();
                if (!CanStart(owner)) return;
                step = "Signing in to Unity Authentication (player-auth.services.api.unity.com)";
                await SignInToRelay();
                if (!CanStart(owner)) return;

                if (_room == null)
                {
                    if (host)
                    {
                        step = "Creating a Relay allocation (relay-allocations.services.api.unity.com)";
                        var allocation = await AllocateRelay();
                        if (!CanStart(owner)) return;
                        relay = allocation.data;
                        code = allocation.code;
                        ApplyRoute(NewRoute(SceneManager.GetActiveScene().name, code));
                        step = "Creating a private Lobby (lobby.services.api.unity.com)";
                        RelaySessionRoom room = await RelaySessionRoom.Create(_identity.ToString("N"), _route);
                        if (!CanStart(owner)) { _roomDeparture = LeaveRoom(room, true); return; }
                        AdoptRoom(room, true);
                    }
                    else
                    {
                        step = "Joining the private Lobby (lobby.services.api.unity.com)";
                        var joined = await RelaySessionRoom.Join(_identity.ToString("N"), code, false);
                        if (!CanStart(owner))
                        {
                            _roomDeparture = LeaveRoom(joined.room);
                            return;
                        }
                        AdoptRoom(joined.room, false);
                        if (HasSplitRoute(joined.route))
                            throw new InvalidOperationException("Both groups are still playing. Join when they return to the overworld.");
                        if (joined.route == null || joined.route.ended)
                            throw new InvalidOperationException("The host has ended this session.");
                        RelaySessionRoom.Route route = await FollowReplacement(joined.route);
                        if (!CanStart(owner)) return;
                        ApplyRoute(route);
                        code = route.relay;
                        if (route.scene != SceneManager.GetActiveScene().name)
                        {
                            ReconnectNative(route, false);
                            return;
                        }
                    }
                }

                if (!host)
                {
                    step = "Joining the Relay allocation (relay-allocations.services.api.unity.com)";
                    var allocation = await RelayService.Instance.JoinAllocationAsync(code);
                    relay = AllocationUtils.ToRelayServerData(allocation, RelayProtocol);
                }
            }
            if (!CanStart(owner)) return;

            if (relay.HasValue) _transport.SetRelayServerData(relay.Value);
            else _transport.SetConnectionData(_directConnection.Address, _directConnection.Port, "0.0.0.0");
            _relayJoinCode = code;
            _joining = !host;
            if (useRelay && !host) StartCoroutine(LimitRelayConnect(owner, code));
            step = useRelay ? "Starting the Relay DTLS game connection" : "Starting the direct game connection";
            startingNative = true;
            string nativeStatus = StartNativeSession(host);
            if (!owner.IsListening)
            {
                StartFailed(_status ?? nativeStatus ?? (host ? "Could not start host." : "Could not start client."), host);
            }
        }
        catch (Exception error) when (!startingNative)
        {
            if (this != null && !_cancelStarting && _manager == owner)
            {
                StartFailed(RelaySessionRoom.Failure(step, error), host);
            }
        }
        finally
        {
            if (this != null)
            {
                _configuring = false;
                if (_cancelStarting)
                {
                    _status = null;
                    ReleaseRoom(false);
                    ClearPartyState();
                }
                _cancelStarting = false;
                PublishState();
            }
        }
    }

    bool CanStart(NetworkManager owner) =>
        this != null && !_quitting && !_cancelStarting && owner != null && _manager == owner;

    static async Task SignInToRelay()
    {
        if (!AuthenticationService.Instance.IsAuthorized)
            await AuthenticationService.Instance.SignInAnonymouslyAsync();
    }

    static async Task<(RelayServerData data, string code)> AllocateRelay(int capacity = RelayMaxConnections)
    {
        var allocation = await RelayService.Instance.CreateAllocationAsync(capacity);
        string code = await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId);
        return (AllocationUtils.ToRelayServerData(allocation, RelayProtocol), code);
    }

    string StartNativeSession(bool host)
    {
        switch (_driver)
        {
            case SessionDriver.SessionManager:
                if (host) SessionManager.Local.StartHost(); else SessionManager.Local.StartClient();
                return SessionManager.Local.State.status;
            case SessionDriver.Maze:
                var maze = FindFirstObjectByType<MazeSessionManager>();
                if (host) maze.StartHost(); else maze.StartClient();
                return maze.State.status;
            case SessionDriver.Basic:
                var basic = FindFirstObjectByType<BasicSessionManager>();
                if (host) basic.StartHost(); else basic.StartClient();
                break;
            case SessionDriver.Buttons:
                (host ? _hostButton : _clientButton).onClick.Invoke();
                break;
            default:
                if (host) _manager.StartHost(); else _manager.StartClient();
                break;
        }
        return null;
    }

    public void Disconnect()
    {
        if (IsTravelling || _manager == null || _ending) return;
        _explicitStop = true;
        if (_recovering)
        {
            _recovering = false;
            _cancelStarting = _configuring;
            _joining = false;
            _status = null;
            if (_manager.IsListening) ShutdownNative(_manager);
            ReleaseRoom(false);
            ClearPartyState();
        }
        else if (_configuring)
        {
            _cancelStarting = true;
            _status = "Cancelling...";
        }
        else if (_manager.IsListening && _manager.IsServer && _ownsRoom) LeaveRelaySession();
        else if (_manager.IsListening)
        {
            _joining = false;
            _status = null;
            ShutdownNative(_manager);
        }
        PublishState();
    }

    void HandleTransportFailure()
    {
        PauseKitchenLooks();
        ReportFailure(string.IsNullOrEmpty(_relayJoinCode)
            ? "Connection failed." : "Relay DTLS transport failed. Check UDP access to the Relay endpoint and the Player log.");
    }

    static bool IsAdmissionRejection(string reason) =>
        reason is SessionFull or SeatsReserved or AlreadyConnected or IncompatiblePlayer;

    void ReportFailure(string status)
    {
        _status = status;
        Debug.LogWarning(status, this);
        PublishState();
    }

    void Receive(ulong sender, FastBufferReader reader)
    {
        if (!reader.TryBeginRead(1)) return;
        reader.ReadValueSafe(out byte kind);
        if (_manager.IsServer)
        {
            if (kind == SplitCodeMessage) ReadSplitCode(sender, reader);
            if (kind == (_stagedTravel == null ? Ready : SnapshotReady) && _pending != null &&
                !_committed && reader.TryBeginRead(sizeof(int)))
            {
                reader.ReadValueSafe(out int id);
                if (id == _pending.id && _waiting.Remove(sender)) StopWhenReady();
            }
            else if (kind == Request && !HasSplit && !PlayerRoster.InOverworld && _manager.ConnectedClients.ContainsKey(sender))
                BeginTravel(PlayerRoster.OverworldScene);
            return;
        }

        if (sender != NetworkManager.ServerClientId) return;
        if (kind == SplitHostRequest && _room != null && PlayerRoster.InOverworld && reader.TryBeginRead(sizeof(int)))
        {
            reader.ReadValueSafe(out int id);
            AllocateSecondLeg(id);
            return;
        }
        if (kind == Prepare && _pending == null)
        {
            reader.ReadValueSafe(out string text);
            TravelState state = JsonUtility.FromJson<TravelState>(text);
            if (state == null) return;
            if (!Handles(state.scene) || !Loader.CanLoad(state.scene) ||
                string.IsNullOrEmpty(state.relayJoinCode) != string.IsNullOrEmpty(_relayJoinCode))
            {
                Debug.LogWarning($"Cannot prepare travel to '{state.scene}': check the session type and game build.", this);
                return;
            }
            _stagedTravel = null;
            PrepareLocal(state);
            SendSignal(sender, Ready, state.id);
        }
        else if (kind == CheckpointMessage && _room != null)
        {
            reader.ReadValueSafe(out string json);
            AcceptCheckpoint(JsonUtility.FromJson<PartyCheckpoint>(json));
        }
        else if (kind == StageSnapshotMessage && _pending != null && !_committed && _stagedTravel == null)
        {
            reader.ReadValueSafe(out string json);
            CommitSnapshot snapshot = JsonUtility.FromJson<CommitSnapshot>(json);
            if (snapshot == null || snapshot.id != _pending.id) return;
            if (snapshot.route?.version == 0 && string.IsNullOrEmpty(snapshot.route.owner))
            {
                // JsonUtility materializes a null inline Route as an object with default fields.
                snapshot.route = null;
            }
            bool validRoute = _room == null ? snapshot.route == null :
                snapshot.route != null && snapshot.route.owner == _route.owner &&
                snapshot.route.version == _route.version + 1 && snapshot.route.scene == _pending.scene &&
                snapshot.route.relay == _pending.relayJoinCode;
            if (!validRoute)
            {
                Debug.LogWarning($"Cannot stage progress for '{_pending.scene}': the snapshot does not match the current session route.", this);
                return;
            }
            _stagedTravel = snapshot;
            SendSignal(sender, SnapshotReady, snapshot.id);
        }
        else if ((kind == Cancel || kind == Commit) && _pending != null &&
            !_committed && reader.TryBeginRead(sizeof(int)))
        {
            reader.ReadValueSafe(out int id);
            if (id != _pending.id) return;
            if (kind == Commit && _stagedTravel != null)
            {
                _players = _stagedTravel.players;
                _completed = _stagedTravel.completed;
                ConfigureSplitLeg(_stagedTravel, _pending);
                if (_stagedTravel.route != null) ApplyRoute(_stagedTravel.route);
                else _cabin = _pending.scene == PlayerRoster.OverworldScene ? null : _pending.scene;
                _stagedTravel = null;
                _committed = true;
                ShutdownNative(_manager);
            }
            else if (kind == Cancel)
            {
                _pending = null;
                _stagedTravel = null;
                ReportFailure("The host cancelled travel.");
            }
        }
    }

    void SendSignal(ulong recipient, byte kind, int id = 0)
    {
        using var writer = SignalMessage(kind, id);
        _manager.CustomMessagingManager.SendNamedMessage(MessageName, recipient, writer, NetworkDelivery.ReliableSequenced);
    }

    static FastBufferWriter SignalMessage(byte kind, int id)
    {
        var writer = new FastBufferWriter(sizeof(byte) + sizeof(int), Allocator.Temp);
        writer.WriteValueSafe(kind);
        if (kind != Request) writer.WriteValueSafe(id);
        return writer;
    }

    void PublishState() => StateChanged?.Invoke(State);
}
