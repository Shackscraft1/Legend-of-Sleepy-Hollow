using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Netcode;
using Unity.Networking.Transport.Relay;
using UnityEngine;

public sealed partial class OverworldSessionHandoff
{
    const byte SplitHostRequest = 8;
    const byte SplitCodeMessage = 9;
    TaskCompletionSource<string> _splitOffer;
    ulong _requestedSplitHost;
    int _candidateTravelId;
    RelayServerData? _candidateRelay;
    PlayerRosterEntry[] _splitBaseline;
    RelaySessionRoom.RoundResult _finishedLeg;
    RelaySessionRoom.RoundResult _finishedSecondLeg;
    bool _secondLeg;
    bool _resultPublished;
    double _nextSplitPoll;
    double _secondHostMissingSince;
    double _nextSecondHeartbeat;
    string _secondHostPulse;

    static bool HasSplitRoute(RelaySessionRoom.Route route) =>
        route?.split?.members is { Length: > 0 } && !string.IsNullOrEmpty(route.split.relay);

    bool HasSplit => HasSplitRoute(_route);
    internal bool IsSplitRound => HasSplit;

    bool IsSecondSeat(Guid identity) =>
        HasSplit && Array.IndexOf(_route.split.members, identity.ToString("N")) >= 0;

    bool CanJoinSplitLeg(Guid identity) => !HasSplit ||
        _playerIdentities.ContainsKey(identity) && IsSecondSeat(identity) == _secondLeg;

    static int SecondGroup(List<PlayerRosterEntry> guests, int teamDifference, out int secondSize)
    {
        // Keep the original host in group one. Pick the least lopsided pairing,
        // preserving roster order to break a tie. At most seven bits to try.
        int total = guests.Count + 1;
        secondSize = total == 5 ? 2 : total - PlayerRoster.MaxMinigamePlayers;
        int bestMask = 0, bestImbalance = int.MaxValue;
        for (int mask = 1; mask < 1 << guests.Count; mask++)
        {
            int size = 0, difference = 0;
            for (int i = 0; i < guests.Count; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                size++;
                difference += guests[i].Team == GameTeam.Mortal ? 1 : -1;
            }
            if (size != secondSize) continue;
            int imbalance = Math.Abs(difference) + Math.Abs(teamDifference - difference);
            if (imbalance >= bestImbalance) continue;
            bestMask = mask;
            bestImbalance = imbalance;
        }
        return bestMask;
    }

    async Task<RelaySessionRoom.SplitRound> RequestSplit(NetworkManager owner, TravelState state)
    {
        PlayerRosterEntry[] roster = PlayerRoster.Local.Snapshot();
        var guests = new List<PlayerRosterEntry>(PlayerRoster.MaxPlayers - 1);
        int teamDifference = 0;
        foreach (PlayerRosterEntry row in roster)
        {
            if (!owner.ConnectedClients.ContainsKey(row.ClientId)) continue;
            if (!_connectionIdentities.ContainsKey(row.ClientId))
                throw new InvalidOperationException("A party seat is not ready. Wait for every player to join.");
            teamDifference += row.Team == GameTeam.Mortal ? 1 : -1;
            if (row.ClientId != owner.LocalClientId) guests.Add(row);
        }
        int total = guests.Count + 1;
        if (total != owner.ConnectedClientsIds.Count || total <= PlayerRoster.MaxMinigamePlayers)
            throw new InvalidOperationException("The party changed while preparing the two groups. Vote again.");
        int bestMask = SecondGroup(guests, teamDifference, out int secondSize);
        var members = new string[secondSize];
        int index = 0;
        for (int i = 0; i < guests.Count; i++)
        {
            if ((bestMask & (1 << i)) == 0) continue;
            ulong client = guests[i].ClientId;
            if (index == 0) _requestedSplitHost = client;
            members[index++] = _connectionIdentities[client].ToString("N");
        }

        var offer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _splitOffer = offer;
        SendSignal(_requestedSplitHost, SplitHostRequest, state.id);
        try
        {
            if (await Task.WhenAny(offer.Task, Task.Delay(12000)) != offer.Task ||
                string.IsNullOrWhiteSpace(await offer.Task))
                throw new InvalidOperationException("The second group could not start its Relay connection. Vote again.");
            if (owner != _manager || !owner.IsListening || total != owner.ConnectedClientsIds.Count)
                throw new InvalidOperationException("The party changed while preparing the second group. Vote again.");
            foreach (string member in members)
                if (!_connectionIdentities.ContainsValue(Guid.ParseExact(member, "N")))
                    throw new InvalidOperationException("A second-group player left before travel. Vote again.");
            return new RelaySessionRoom.SplitRound { leader = members[0], members = members, relay = await offer.Task };
        }
        finally
        {
            if (_splitOffer == offer) _splitOffer = null;
        }
    }

    void CancelSplitRequest()
    {
        _splitOffer?.TrySetResult(null);
        _splitOffer = null;
    }

    async void AllocateSecondLeg(int id)
    {
        NetworkManager owner = _manager;
        _candidateTravelId = id;
        _candidateRelay = null;
        string code = "";
        try
        {
            await SignInToRelay();
            var relay = await AllocateRelay(PlayerRoster.MaxMinigamePlayers);
            if (this == null || owner != _manager || id != _candidateTravelId) return;
            _candidateRelay = relay.data;
            code = relay.code;
        }
        catch (Exception error)
        {
            if (this != null && owner == _manager)
                ReportFailure(RelaySessionRoom.Failure("Starting the second Relay group", error));
        }
        if (this == null || owner != _manager || !owner.IsConnectedClient || id != _candidateTravelId) return;
        using var message = new FastBufferWriter(1 + sizeof(int) + FastBufferWriter.GetWriteSize(code), Allocator.Temp);
        message.WriteValueSafe(SplitCodeMessage);
        message.WriteValueSafe(id);
        message.WriteValueSafe(code);
        owner.CustomMessagingManager.SendNamedMessage(MessageName, NetworkManager.ServerClientId, message, NetworkDelivery.ReliableSequenced);
    }

    void ReadSplitCode(ulong sender, FastBufferReader reader)
    {
        if (_splitOffer == null || _preparing == null || sender != _requestedSplitHost ||
            !reader.TryBeginRead(sizeof(int))) return;
        reader.ReadValueSafe(out int id);
        if (id != _preparing.id) return;
        reader.ReadValueSafe(out string code);
        _splitOffer.TrySetResult(code);
    }

    void ConfigureSplitLeg(CommitSnapshot snapshot, TravelState state)
    {
        if (!HasSplitRoute(snapshot.route))
        {
            if (HasSplit && snapshot.route?.scene == PlayerRoster.OverworldScene && _ownsRoom)
                ReserveSecondSeats();
            ResetSplit();
            return;
        }

        _splitBaseline = snapshot.players;
        RelaySessionRoom.SplitRound split = snapshot.route.split;
        string me = _identity.ToString("N");
        _secondLeg = Array.IndexOf(split.members, me) >= 0;
        if (!_secondLeg) return;
        _host = me == split.leader;
        state.relayJoinCode = split.relay;
        if (_host)
        {
            _nextRelayData = _candidateTravelId == state.id ? _candidateRelay : null;
            foreach (string member in split.members)
                if (member != me) _returning.Add(Guid.ParseExact(member, "N"));
        }
        _candidateRelay = null;
    }

    void ReserveSecondSeats()
    {
        foreach (string member in _route.split.members)
            _returning.Add(Guid.ParseExact(member, "N"));
    }

    PlayerRosterEntry[] PlayersForLeg(PlayerRosterEntry[] players)
    {
        if (!HasSplit) return players;
        var local = new List<PlayerRosterEntry>(PlayerRoster.MaxMinigamePlayers);
        foreach (PlayerRosterEntry row in players)
            foreach (var identity in _playerIdentities)
            {
                if (identity.Value != row.PlayerId) continue;
                if (IsSecondSeat(identity.Key) == _secondLeg &&
                    (_splitBaseline == null || Array.Exists(_splitBaseline, original =>
                        original.PlayerId == row.PlayerId && original.ClientId != PlayerRoster.UnclaimedClientId)))
                    local.Add(row);
                break;
            }
        return local.ToArray();
    }

    bool TryFinishSplit()
    {
        if (_finishedLeg == null)
        {
            PlayerRosterEntry[] rows = PlayerRoster.Local.Snapshot();
            var awards = new RelaySessionRoom.RoundAward[rows.Length];
            for (int i = 0; i < rows.Length; i++)
                awards[i] = new RelaySessionRoom.RoundAward
                {
                    player = rows[i].PlayerId,
                    points = Math.Clamp(rows[i].Points - rows[i].RoundStartPoints, 0, 100),
                };
            _finishedLeg = new RelaySessionRoom.RoundResult { version = _route.version, awards = awards };
        }
        if (!_secondLeg && _finishedSecondLeg != null) return true;
        _status = "Your group finished. Waiting for the other group…";
        Cursor.lockState = UnityEngine.CursorLockMode.None;
        Cursor.visible = true;
        PublishState();
        return false;
    }

    PlayerRosterEntry[] MergeSplitAwards(PlayerRosterEntry[] primary)
    {
        var combined = (PlayerRosterEntry[])_splitBaseline.Clone();
        for (int i = 0; i < combined.Length; i++)
        {
            PlayerRosterEntry row = combined[i];
            foreach (PlayerRosterEntry current in primary)
                if (current.PlayerId == row.PlayerId) { row = current; break; }
            foreach (string member in _route.split.members)
            {
                if (!_playerIdentities.TryGetValue(Guid.ParseExact(member, "N"), out int player) || player != row.PlayerId) continue;
                foreach (RelaySessionRoom.RoundAward award in _finishedSecondLeg.awards)
                    if (award.player == player) { row.AddPoints(Math.Clamp(award.points, 0, 100)); break; }
                row.ClientId = PlayerRoster.UnclaimedClientId;
                break;
            }
            combined[i] = row;
        }
        return combined;
    }

    void PollSplitWhenDue()
    {
        if (_room == null || !HasSplit || _roomBusy || IsTravelling || _recovering || _ending ||
            Now < _nextSplitPoll || !(_secondLeg || _ownsRoom && _finishedLeg != null)) return;
        _nextSplitPoll = Now + PollMilliseconds / 1000d;
        PollSplitRoom(_room, _route);
    }

    async void PollSplitRoom(RelaySessionRoom room, RelaySessionRoom.Route round)
    {
        _roomBusy = true;
        try
        {
            var lobby = await room.Read();
            if (this == null || room != _room || !SameRoute(round, _route) || IsTravelling) return;
            var head = RelaySessionRoom.Head(lobby);
            if (_secondLeg)
            {
                if (head != null && head.version > round.version && !HasSplitRoute(head))
                {
                    if (head.ended) { FailRecovery("The party host ended the session."); return; }
                    head = await FollowReplacement(head);
                    if (head == null || this == null || IsTravelling) return;
                    JoinReunitedParty(head);
                    return;
                }
                if (_identity.ToString("N") != round.split.leader || !SameRoute(head, round)) return;
                if (_finishedLeg != null && !_resultPublished)
                    _resultPublished = await room.RecordResult(lobby, _finishedLeg);
                else if (Now >= _nextSecondHeartbeat)
                {
                    _nextSecondHeartbeat = Now + 8;
                    await room.Renew(lobby);
                }
                return;
            }
            _finishedSecondLeg = RelaySessionRoom.SplitResult(lobby, round.split.leader, round.version);
            string pulse = RelaySessionRoom.Pulse(lobby, round.split.leader);
            if (_secondHostMissingSince == 0 || pulse != _secondHostPulse)
            {
                _secondHostMissingSince = Now;
                _secondHostPulse = pulse;
            }
            if (_finishedSecondLeg == null && Now - _secondHostMissingSince >= RecoverySeconds)
                _finishedSecondLeg = new RelaySessionRoom.RoundResult
                    { version = round.version, awards = Array.Empty<RelaySessionRoom.RoundAward>() };
            if (_finishedSecondLeg?.awards != null && _manager != null && _manager.IsServer)
                BeginTravel(PlayerRoster.OverworldScene);
        }
        catch (Exception error)
        {
            if (this != null && room == _room)
                ReportFailure(RelaySessionRoom.Failure("Waiting for the other group", error));
        }
        finally { _roomBusy = false; }
    }

    void JoinReunitedParty(RelaySessionRoom.Route route)
    {
        if (_manager == null) return;
        ResetSplit();
        if (!_manager.IsListening) { ReconnectNative(route, false); return; }
        _pending = new TravelState { id = ++_travelId, scene = route.scene, relayJoinCode = route.relay };
        ApplyRoute(route);
        _host = false;
        _committed = true;
        UnityEngine.Time.timeScale = 1f;
        ShutdownNative(_manager);
    }

    void ResetSplit()
    {
        CancelSplitRequest();
        _candidateRelay = null;
        _splitBaseline = null;
        _finishedLeg = null;
        _finishedSecondLeg = null;
        _secondLeg = false;
        _nextSecondHeartbeat = 0;
        _secondHostPulse = null;
        _resultPublished = false;
        _nextSplitPoll = 0;
        _secondHostMissingSince = 0;
    }
}
