using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Netcode;
using Unity.Networking.Transport.Relay;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed partial class OverworldSessionHandoff
{
    const byte CheckpointMessage = 5;
    const byte StageSnapshotMessage = 6;
    const int PollMilliseconds = 1250; // Lobby allows one Get per player per second.
    // A single SDK HTTP timeout (10 seconds) must leave time for the next renewal.
    const double OwnerLeaseSeconds = 24;
    const double ElectionSeconds = OwnerLeaseSeconds + 2;
    const double RecoverySeconds = 70;
    const string LobbyEndpoint = "lobby.services.api.unity.com";

    [Serializable]
    sealed class PartySeat
    {
        public string identity;
        public int player;
        public bool active;
    }

    [Serializable]
    sealed class PartyCheckpoint
    {
        public int version;
        public string owner;
        public bool departing;
        public PartySeat[] seats;
        public PlayerRosterEntry[] players;
        public string[] completed;
    }

    [Serializable]
    sealed class CommitSnapshot
    {
        public int id;
        public RelaySessionRoom.Route route;
        public PlayerRosterEntry[] players;
        public string[] completed;
    }

    readonly List<Guid> _joinOrder = new();
    readonly HashSet<Guid> _returning = new();
    PartyCheckpoint _checkpoint;
    RelaySessionRoom _room;
    Task _roomDeparture = Task.CompletedTask;
    RelaySessionRoom.Route _route;
    bool _ownsRoom;
    bool _roomBusy;
    bool _checkpointDirty;
    bool _explicitStop;
    bool _ending;
    bool _recovering;
    double _lastLease;
    double _nextLease;
    double _nextHeartbeat;
    double _recoveryDeadline;
    double _returnDeadline;
    string _leaseError;

    int _retriedVersion;
    string _recoveryError;

    static double Now => Time.realtimeSinceStartupAsDouble;
    bool CanRecover => _room != null && _route != null && _checkpoint != null && _players != null &&
        _playerIdentities.ContainsKey(_identity);
    internal bool IsRecoveryBlocking => _recovering || _ending || _returning.Count > 0;

    internal bool CanClaimPlayerId(ulong clientId, int playerId)
    {
        if (!_playerIdentities.ContainsValue(playerId)) return true;
        return TryGetPlayerId(clientId, out int preferredId) && preferredId == playerId;
    }

    void LateUpdate()
    {
        if (_pausedKitchenLooks.Count > 0 && _manager != null) ResumeSpawnedKitchenLooks();
        if (_returning.Count > 0 && _returnDeadline != 0 && Now >= _returnDeadline)
        {
            _returning.Clear();
            _returnDeadline = 0;
            _checkpointDirty = true;
        }
        if (_room == null) return;
        if (_manager != null && _manager.ShutdownInProgress) return;
        if (_ownsRoom)
        {
            if (Now - _lastLease >= OwnerLeaseSeconds)
            {
                LoseAuthority(_leaseError ?? "Lost the Lobby lease; the session will look for a new host.");
                return;
            }
            if (!_roomBusy && Now >= _nextLease) RefreshOwnerLease(_room);
        }
        if (_checkpointDirty && !_committed && _manager != null && _manager.IsServer &&
            _manager.IsListening && !_manager.ShutdownInProgress && PlayerRoster.Local != null)
            SendPartyCheckpoint();
        PollSplitWhenDue();
    }

    void CacheRoster(object sender, PlayerRoster.PlayerRosterUpdatedArgs args)
    {
        if (!_committed && _room != null && _manager != null && !_manager.IsServer &&
            PlayerRoster.Local is { IsSpawned: true } roster)
            _players = roster.Snapshot();
    }

    void CacheCompletedCabins()
    {
        if (!_committed && _room != null && _manager != null && !_manager.IsServer &&
            PlayerRoster.Local is { IsSpawned: true } roster)
            _completed = roster.CompletedScenes();
    }

    void SendPartyCheckpoint()
    {
        _checkpointDirty = false;
        if (_manager.ConnectedClientsIds.Count <= (_manager.IsHost ? 1 : 0)) return;
        var seats = new PartySeat[_joinOrder.Count];
        for (int i = 0; i < seats.Length; i++)
        {
            Guid identity = _joinOrder[i];
            seats[i] = new PartySeat
            {
                identity = identity.ToString("N"),
                player = _playerIdentities[identity],
                active = _connectionIdentities.ContainsValue(identity) || _returning.Contains(identity),
            };
        }
        var checkpoint = new PartyCheckpoint
        {
            version = _route.version, owner = _route.owner, departing = _route.departing, seats = seats,
        };
        if (PlayerRoster.Local is { IsSpawned: true } roster)
        {
            checkpoint.players = roster.Snapshot();
            checkpoint.completed = roster.CompletedScenes();
        }
        using var writer = JsonMessage(CheckpointMessage, checkpoint);
        foreach (ulong clientId in _manager.ConnectedClientsIds)
            if (clientId != _manager.LocalClientId)
                _manager.CustomMessagingManager.SendNamedMessage(MessageName, clientId, writer, NetworkDelivery.ReliableFragmentedSequenced);
    }

    void AcceptCheckpoint(PartyCheckpoint checkpoint)
    {
        if (_committed || _route == null || checkpoint?.seats == null || checkpoint.version != _route.version ||
            checkpoint.owner != _route.owner || CheckpointMatchesRoute() && _checkpoint.departing && !checkpoint.departing) return;
        _checkpoint = checkpoint;
        _joinOrder.Clear();
        _playerIdentities.Clear();
        foreach (PartySeat seat in checkpoint.seats)
        {
            Guid identity = Guid.ParseExact(seat.identity, "N");
            _joinOrder.Add(identity);
            _playerIdentities.Add(identity, seat.player);
        }
        // The first seat checkpoint can reach us before the roster delta that
        // added our seat. Use its baseline until NGO catches up.
        int playerId = _playerIdentities.TryGetValue(_identity, out int ownSeat) ? ownSeat : -1;
        if (checkpoint.departing || _players == null || playerId >= 0 && !HasSnapshotSeat(playerId))
        {
            _players = checkpoint.players ?? _players;
            _completed = checkpoint.completed ?? _completed;
        }
    }

    bool HasSnapshotSeat(int playerId)
    {
        foreach (PlayerRosterEntry player in _players)
            if (player.PlayerId == playerId) return true;
        return false;
    }

    static FastBufferWriter JsonMessage(byte kind, object payload)
    {
        string text = JsonUtility.ToJson(payload);
        var writer = new FastBufferWriter(sizeof(byte) + FastBufferWriter.GetWriteSize(text), Allocator.Temp);
        writer.WriteValueSafe(kind);
        writer.WriteValueSafe(text);
        return writer;
    }

    void AdoptRoom(RelaySessionRoom room, bool owner)
    {
        if (_identity != room.PartyIdentity)
        {
            _identity = room.PartyIdentity;
            _manager.NetworkConfig.ConnectionData = _identity.ToByteArray();
        }
        _room = room;
        _ownsRoom = owner;
        _lastLease = Now;
        _nextLease = Now + (owner ? 1.25 : 0);
        _nextHeartbeat = Now;
        _leaseError = null;
    }

    void ApplyRoute(RelaySessionRoom.Route route)
    {
        _route = route;
        _cabin = route.cabin;
        _completed = route.completed ?? Array.Empty<string>();
    }

    bool CheckpointMatchesRoute() =>
        _checkpoint != null && _route != null && _checkpoint.version == _route.version && _checkpoint.owner == _route.owner;

    string[] CompleteCurrentCabin(string[] completed)
    {
        if (string.IsNullOrEmpty(_cabin) || Array.IndexOf(completed, _cabin) >= 0) return completed;
        Array.Resize(ref completed, completed.Length + 1);
        completed[^1] = _cabin;
        return completed;
    }

    RelaySessionRoom.Route NewRoute(string scene, string relay) => new()
    {
        version = (_route?.version ?? 0) + 1,
        owner = _identity.ToString("N"),
        scene = scene,
        relay = relay,
        cabin = scene == PlayerRoster.OverworldScene ? null : scene,
        completed = _completed,
    };

    static bool SameRoute(RelaySessionRoom.Route a, RelaySessionRoom.Route b) =>
        a != null && b != null && a.version == b.version && a.owner == b.owner;

    async void RefreshOwnerLease(RelaySessionRoom room)
    {
        _roomBusy = true;
        double heartbeatStarted = Now;
        _nextLease = heartbeatStarted + 4;
        try
        {
            await SignInToRelay();
            Lobby lobby = await room.Read();
            if (this == null || _room != room || !_ownsRoom) return;
            if (!SameRoute(RelaySessionRoom.Head(lobby), _route))
            {
                LoseAuthority("This Relay host no longer owns the session.");
                return;
            }
            if (await room.Renew(lobby) && this != null && _room == room)
            {
                _lastLease = heartbeatStarted;
                _leaseError = null;
            }
            else _nextLease = Now + 1.25;
        }
        catch (Exception error)
        {
            _leaseError = RelaySessionRoom.Failure($"Renewing the Lobby host lease ({LobbyEndpoint})", error);
        }
        finally
        {
            _roomBusy = false;
            if (this != null && _room == room && _ownsRoom)
            {
                if (Now >= _nextHeartbeat) KeepLobbyActive(room);
                if (_manager != null && _manager.IsListening && !_ending) StopWhenReady();
            }
        }
    }

    async void KeepLobbyActive(RelaySessionRoom room)
    {
        _nextHeartbeat = Now + 15;
        try { await room.Heartbeat(); }
        catch (Exception error)
        {
            if (this != null && _room == room)
                Debug.LogWarning(RelaySessionRoom.Failure($"Keeping the private Lobby active ({LobbyEndpoint})", error), this);
        }
    }

    void LoseAuthority(string status)
    {
        _ownsRoom = false;
        ReportFailure(status);
        if (_manager != null && _manager.IsListening) ShutdownNative(_manager);
        else if (!_loading) { ReleaseRoom(false, preserveRoute: true); ClearPartyState(); }
    }

    async void CommitRelayTravel(CommitSnapshot snapshot)
    {
        TravelState pending = _pending;
        RelaySessionRoom room = _room;
        _roomBusy = true;
        double commitStarted = Now;
        try
        {
            await Task.Delay(PollMilliseconds);
            if (this == null || _room != room || _pending != pending || !_ownsRoom ||
                !_manager.IsListening || _manager.ShutdownInProgress) return;
            await PublishAsOwner(room, snapshot.route);
        }
        catch (Exception error)
        {
            // An unacknowledged HTTPS write might have committed. Let guests read
            // the durable head instead of sending Cancel for a possible commit.
            if (this != null && _room == room)
                LoseAuthority(RelaySessionRoom.Failure($"Committing Relay travel ({LobbyEndpoint})", error));
            return;
        }
        finally { _roomBusy = false; }
        if (this != null && _room == room && _pending == pending && _manager.IsListening && !_manager.ShutdownInProgress)
        {
            _lastLease = commitStarted;
            _nextLease = Now + 1.25;
            CommitPreparedTravel(snapshot);
        }
    }

    async Task PublishAsOwner(RelaySessionRoom room, RelaySessionRoom.Route target)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Lobby lobby = await room.Read();
                if (this == null || _room != room || !_ownsRoom) throw new InvalidOperationException("The Lobby host lease expired.");
                RelaySessionRoom.Route head = RelaySessionRoom.Head(lobby);
                if (SameRoute(head, target) && head.ended == target.ended && head.departing == target.departing) return;
                if (!SameRoute(head, _route)) break;
                if (await room.Publish(lobby, target)) return;
            }
            catch (LobbyServiceException error) when (attempt < 2 && RelaySessionRoom.IsTransient(error))
            {
                // Read back the fenced route before retrying a write with no response.
            }
            await Task.Delay(PollMilliseconds);
        }
        throw new InvalidOperationException("Could not confirm ownership of the current Lobby route.");
    }

    async void LeaveRelaySession()
    {
        RelaySessionRoom room = _room;
        _ending = true;
        _status = "Leaving the Relay session...";
        PublishState();
        RelaySessionRoom.Route departure;
        bool hasGuests;
        try
        {
            while (_roomBusy && this != null && _room == room) await Task.Delay(50);
            if (this == null || _room != room || !_manager.IsListening || _manager.ShutdownInProgress) return;
            _roomBusy = true;
            hasGuests = _manager.ConnectedClientsIds.Count > 1 || _returning.Count > 0;
            departure = NewRoute(_route.scene, hasGuests ? _route.relay : null);
            if (hasGuests)
            {
                departure.version = _route.version;
                departure.cabin = _route.cabin;
                departure.departing = true;
                departure.completed = PlayerRoster.Local != null ? PlayerRoster.Local.CompletedScenes() : _completed;
                _status = "Transferring the Relay host...";
                PublishState();
            }
            else departure.ended = true;
            await Task.Delay(PollMilliseconds);
            await PublishAsOwner(room, departure);
            if (this == null || _room != room || !_manager.IsListening || _manager.ShutdownInProgress) return;
        }
        catch (Exception error)
        {
            if (this != null && _room == room)
            {
                // If publishing failed, the guests can still use the existing host-loss election.
                LoseAuthority(RelaySessionRoom.Failure($"Transferring or closing the Relay room ({LobbyEndpoint})", error));
            }
            return;
        }
        finally
        {
            _roomBusy = _ending = false;
            if (this != null) PublishState();
        }
        // Keep a departure route visible to the remaining guests. Only a
        // confirmed explicit End may delete the Lobby on native shutdown.
        _route = departure;
        if (hasGuests) SendPartyCheckpoint();
        _status = null;
        ShutdownNative(_manager);
    }

    void BeginRecovery(string detail = null)
    {
        if (CheckpointMatchesRoute() && _checkpoint.departing && _checkpoint.players != null)
        {
            _players = _checkpoint.players;
            _completed = _checkpoint.completed ?? _completed;
        }
        _recovering = true;
        _joining = false;
        if (_recoveryDeadline == 0) _recoveryDeadline = Now + RecoverySeconds;
        if (detail != null) _recoveryError = detail;
        _status = "Host connection lost; looking for the oldest reconnecting guest...";
        PublishState();
        RecoverRelaySession(_room);
    }

    async void RecoverRelaySession(RelaySessionRoom room)
    {
        string pulse = null;
        bool seenPulse = false;
        double quietSince = Now;
        bool ready = false;
        string election = null;
        string identity = _identity.ToString("N");
        string step = "Signing in to Unity Authentication (player-auth.services.api.unity.com)";
        double deadline = _recoveryDeadline;
        try
        {
            await SignInToRelay();
            int transientFailures = 0;
            while (RecoveringIn(room) && Now < deadline)
            {
                step = $"Checking the private Lobby ({LobbyEndpoint})";
                Lobby lobby;
                try
                {
                    lobby = await room.Read();
                    transientFailures = 0;
                }
                catch (LobbyServiceException error) when (RelaySessionRoom.IsTransient(error) && ++transientFailures < 3)
                {
                    _recoveryError = RelaySessionRoom.Failure(step, error);
                    await Task.Delay(PollMilliseconds);
                    continue;
                }
                if (!RecoveringIn(room)) return;
                RelaySessionRoom.Route head = RelaySessionRoom.Head(lobby);
                if (head != null && head.version > _route.version)
                {
                    if (head.ended) { FailRecovery("The host ended the session."); return; }
                    step = $"Joining the replacement Lobby ({LobbyEndpoint})";
                    RelaySessionRoom.Route route = await FollowReplacement(head);
                    if (route != null && this != null && _recovering && _recoveryDeadline == deadline)
                        ReconnectNative(route, false);
                    return;
                }
                bool departing = SameRoute(head, _route) && head.departing;
                string observed = RelaySessionRoom.Pulse(lobby, _route.owner);
                if (!departing && seenPulse && observed != null && observed != pulse && _retriedVersion != _route.version)
                {
                    _retriedVersion = _route.version;
                    _status = "The current host is still active; retrying the game connection...";
                    ReconnectNative(_route, false);
                    return;
                }
                if (!seenPulse || observed != pulse)
                {
                    seenPulse = true;
                    pulse = observed;
                    quietSince = Now;
                    // A guest may have retried after an earlier local outage.
                    // Readiness for that earlier host pulse must not elect it.
                    election = $"{_route.owner}:{_route.version}:{pulse}";
                    ready = false;
                }
                if (!ready)
                {
                    step = $"Registering for host recovery ({LobbyEndpoint})";
                    ready = await room.Ready(lobby, election);
                    await Task.Delay(PollMilliseconds);
                    continue;
                }
                bool requireReady = Now - quietSince >= (departing ? 8 : ElectionSeconds + 8);
                if ((departing || Now - quietSince >= ElectionSeconds) && Candidate(lobby, election, requireReady) == identity)
                {
                    _status = "Promoting this player to host...";
                    if (departing && head.completed != null && !(CheckpointMatchesRoute() && _checkpoint.departing))
                        _completed = head.completed;
                    PublishState();
                    step = "Allocating replacement Relay (relay-allocations.services.api.unity.com)";
                    var allocation = await AllocateRelay();
                    if (!RecoveringIn(room)) return;
                    if (Now >= deadline) break;
                    RelaySessionRoom.Route next = NewRoute(_route.scene, allocation.code);
                    if (HasSplit)
                    {
                        // A coordinator loss cancels the unfinished round, not the party.
                        // Keep the last complete score baseline and rendezvous everyone again.
                        next.scene = PlayerRoster.OverworldScene;
                        next.cabin = null;
                    }
                    step = $"Creating the replacement Lobby ({LobbyEndpoint})";
                    RelaySessionRoom replacement = await RelaySessionRoom.Create(identity, next);
                    bool promoted = false;
                    bool announced = false;
                    try
                    {
                        if (!RecoveringIn(room)) return;
                        step = $"Publishing host recovery ({LobbyEndpoint})";
                        await Task.Delay(PollMilliseconds);
                        if (!RecoveringIn(room)) return;
                        lobby = await room.Read();
                        if (!RecoveringIn(room)) return;
                        if (Now >= deadline) break;
                        head = RelaySessionRoom.Head(lobby);
                        if ((head == null || head.version <= _route.version) &&
                            RelaySessionRoom.Pulse(lobby, _route.owner) == pulse &&
                            Candidate(lobby, election, requireReady) == identity)
                        {
                            next.nextRoom = replacement.Id;
                            announced = true;
                            try { promoted = await room.Publish(lobby, next); }
                            catch (LobbyServiceException)
                            {
                                // A lost HTTPS response does not prove that the redirect was rejected.
                                await Task.Delay(PollMilliseconds);
                                Lobby confirmation = await room.Read();
                                RelaySessionRoom.Route published = RelaySessionRoom.Head(confirmation);
                                promoted = SameRoute(published, next) && published.nextRoom == replacement.Id;
                                if (!promoted) throw;
                            }
                            announced = promoted;
                        }
                    }
                    finally { if (!announced) _ = LeaveRoom(replacement, true); }
                    if (promoted && RecoveringIn(room))
                    {
                        // Leave the old room's redirect in place for slower guests.
                        _ = LeaveRoom(room, delayMilliseconds: 95000);
                        next.nextRoom = null;
                        AdoptRoom(replacement, true);
                        foreach (PartySeat seat in _checkpoint.seats)
                            if (seat.active && seat.identity != identity && seat.identity != _route.owner)
                                _returning.Add(Guid.ParseExact(seat.identity, "N"));
                        if (HasSplit)
                        {
                            _players = _splitBaseline;
                            ReserveSecondSeats();
                            ResetSplit();
                        }
                        ReconnectNative(next, true, allocation.data);
                        return;
                    }
                }
                await Task.Delay(PollMilliseconds);
            }
            if (RecoveringIn(room)) FailRecovery(_recoveryError ?? "No replacement host could be reached. Start or join a new session.");
        }
        catch (LobbyServiceException error) when (error.Reason is LobbyExceptionReason.LobbyNotFound or LobbyExceptionReason.EntityNotFound)
        {
            if (this != null && _recovering && _recoveryDeadline == deadline)
                FailRecovery("The host ended the session or the private Lobby expired.");
        }
        catch (Exception error)
        {
            if (this != null && _recovering && _recoveryDeadline == deadline)
                FailRecovery(RelaySessionRoom.Failure(step, error));
        }
    }

    bool RecoveringIn(RelaySessionRoom room) => this != null && !_quitting && _recovering && _room == room;

    string Candidate(Lobby lobby, string election, bool requireReady)
    {
        foreach (PartySeat seat in _checkpoint.seats)
            if (seat.active && seat.identity != _route.owner &&
                (!HasSplit || Array.IndexOf(_route.split.members, seat.identity) < 0) &&
                RelaySessionRoom.Eligible(lobby, seat.identity, election, requireReady))
                return seat.identity;
        return null;
    }

    async Task<RelaySessionRoom.Route> FollowReplacement(RelaySessionRoom.Route route)
    {
        for (int redirects = 0; route != null && !string.IsNullOrEmpty(route.nextRoom) && redirects < 4; redirects++)
        {
            RelaySessionRoom previous = _room;
            var joined = await RelaySessionRoom.Join(_identity.ToString("N"), route.nextRoom, true);
            if (this == null || _room != previous || _explicitStop)
            {
                _roomDeparture = LeaveRoom(joined.room);
                return null;
            }
            AdoptRoom(joined.room, false);
            _ = LeaveRoom(previous);
            route = joined.route;
        }
        if (route == null || route.ended) throw new InvalidOperationException("The host ended the session.");
        if (!string.IsNullOrEmpty(route.nextRoom)) throw new InvalidOperationException("This invitation is out of date. Use the current host's code.");
        return route;
    }

    void ReconnectNative(RelaySessionRoom.Route route, bool host, RelayServerData? relay = null)
    {
        if (!Handles(route.scene) || !Loader.CanLoad(route.scene))
        {
            FailRecovery($"Cannot load the session scene '{route.scene}'. Check that all players are using the same build.");
            return;
        }
        bool stagedTravelCommitted = SameRoute(_stagedTravel?.route, route) && _stagedTravel.route.relay == route.relay;
        if (stagedTravelCommitted)
        {
            _players = _stagedTravel.players;
            _completed = _stagedTravel.completed;
        }
        else if (_route == null || _route.scene != route.scene)
            _completed = route.completed ?? Array.Empty<string>();
        if (!SameRoute(_route, route)) _stagedTravel = null;
        // Same-scene retries and migrations use the latest replicated progress,
        // not the completed list recorded when this native leg first started.
        _route = route;
        _cabin = route.cabin;
        _host = host;
        _nextRelayData = relay;
        _pending = new TravelState { id = ++_travelId, scene = route.scene, relayJoinCode = route.relay };
        _committed = true;
        Time.timeScale = 1f;
        StartCoroutine(LoadDestination(announceTravel: stagedTravelCommitted));
    }

    IEnumerator LimitRelayConnect(NetworkManager owner, string code)
    {
        yield return new WaitForSecondsRealtime(15);
        if (_manager != owner || !_joining || !owner.IsListening || owner.IsConnectedClient || code != _relayJoinCode) yield break;
        _status = "Relay allocation joined, but the DTLS game connection timed out. Check UDP access and the Player log.";
        ShutdownNative(owner);
    }

    void StartFailed(string status, bool host)
    {
        _joining = false;
        ClearNativeLeg();
        if (_secondLeg && !_explicitStop && _room != null && HasSplit)
        {
            if (host)
                _finishedLeg = new RelaySessionRoom.RoundResult
                    { version = _route.version, awards = Array.Empty<RelaySessionRoom.RoundAward>() };
            ReportFailure(status + " Waiting for the party to reunite.");
            return;
        }
        if (!host && CanRecover && !_explicitStop && !RelaySessionRoom.IsTlsFailure(status) &&
            (Now < _recoveryDeadline || _recoveryDeadline == 0))
        {
            BeginRecovery(status);
        }
        else FailRecovery(status);
    }

    void FailRecovery(string status)
    {
        ReleaseRoom(_ownsRoom && _checkpoint == null, preserveRoute: _ownsRoom && _checkpoint != null);
        ClearPartyState();
        ReportFailure(status);
    }

    void ResetRecoveryAttempt()
    {
        _recoveryDeadline = 0;
        _retriedVersion = 0;
        _recoveryError = null;
        _recovering = false;
    }

    void ClearPartyState()
    {
        ResetSplit();
        _stagedTravel = null;
        _route = null;
        _checkpoint = null;
        _players = null;
        _completed = Array.Empty<string>();
        _cabin = null;
        ResetRecoveryAttempt();
        _returnDeadline = 0;
        _checkpointDirty = false;
        _playerIdentities.Clear();
        _joinOrder.Clear();
        _returning.Clear();
    }

    void ReleaseRoom(bool close, bool preserveRoute = false)
    {
        RelaySessionRoom room = _room;
        _room = null;
        _ownsRoom = false;
        if (room != null && !preserveRoute) _roomDeparture = LeaveRoom(room, close);
    }

    static async Task LeaveRoom(RelaySessionRoom room, bool close = false, int delayMilliseconds = 0)
    {
        if (delayMilliseconds != 0) await Task.Delay(delayMilliseconds);
        try { await room.Leave(close); }
        catch (Exception error)
        {
            Debug.LogWarning(RelaySessionRoom.Failure($"Leaving a private Lobby ({LobbyEndpoint})", error));
        }
    }
}
