using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using Unity.Services.Relay;
using UnityEngine;
using LobbyPlayer = Unity.Services.Lobbies.Models.Player;

// This private Lobby survives a native NetworkManager/Relay leg. The app's active
// host need not have the Lobby host role to announce a replacement in its own data.
internal sealed class RelaySessionRoom
{
    const string Identity = "identity";
    const string RouteKey = "route";
    const string PulseKey = "pulse";
    const string RecoveringKey = "recovering";
    const string SplitResultKey = "splitResult";
    // Lobby is a rendezvous, not the four-player game. Leave space for members
    // whose previous native leg has not yet been cleaned up.
    const int RendezvousCapacity = 128;

    [Serializable]
    internal sealed class Route
    {
        public int version;
        public string owner;
        public string scene;
        public string relay;
        public string cabin;
        public string[] completed;
        public string nextRoom;
        public bool departing;
        public bool ended;
        public SplitRound split;
    }

    [Serializable]
    internal sealed class SplitRound
    {
        public string leader;
        public string relay;
        public string[] members;
    }

    [Serializable]
    internal struct RoundAward
    {
        public int player;
        public int points;
    }

    [Serializable]
    internal sealed class RoundResult
    {
        public int version;
        public RoundAward[] awards;
    }

    internal static RoundResult SplitResult(Lobby lobby, string leader, int version)
    {
        foreach (LobbyPlayer player in lobby.Players)
        {
            if (Value(player, Identity) != leader) continue;
            string json = Value(player, SplitResultKey);
            if (string.IsNullOrEmpty(json)) return null;
            RoundResult result = JsonUtility.FromJson<RoundResult>(json);
            return result != null && result.version == version ? result : null;
        }
        return null;
    }

    internal string Id { get; }
    internal string Code { get; }
    internal Guid PartyIdentity { get; }
    readonly string _player;
    static ILobbyService Service => LobbyService.Instance;

    RelaySessionRoom(Lobby lobby)
    {
        Id = lobby.Id;
        Code = lobby.LobbyCode;
        _player = AuthenticationService.Instance.PlayerId;
        LobbyPlayer member = lobby.Players.Find(player => player.Id == _player);
        if (member == null || !Guid.TryParseExact(Value(member, Identity), "N", out Guid partyIdentity))
            throw new InvalidOperationException("The private Lobby has no saved identity for this player.");
        PartyIdentity = partyIdentity;
    }

    static PlayerDataObject Data(string value) => new(PlayerDataObject.VisibilityOptions.Member, value);
    static LobbyPlayer Member(string identity, Route route = null)
    {
        var data = new Dictionary<string, PlayerDataObject> { [Identity] = Data(identity) };
        if (route != null) data[RouteKey] = Data(JsonUtility.ToJson(route));
        return new LobbyPlayer(data: data);
    }

    internal static async Task<RelaySessionRoom> Create(string identity, Route route)
    {
        Service.ConcurrencyControlEnabled = true;
        return new RelaySessionRoom(await Service.CreateLobbyAsync("Sleepy Hollow", RendezvousCapacity,
            new CreateLobbyOptions { IsPrivate = true, Player = Member(identity, route) }));
    }

    internal static async Task<(RelaySessionRoom room, Route route)> Join(string identity, string code, bool byId)
    {
        Service.ConcurrencyControlEnabled = true;
        LobbyPlayer member = Member(identity);
        Lobby lobby;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                lobby = byId
                    ? await Service.JoinLobbyByIdAsync(code, new JoinLobbyByIdOptions { Player = member })
                    : await Service.JoinLobbyByCodeAsync(code, new JoinLobbyByCodeOptions { Player = member });
                break;
            }
            catch (LobbyServiceException error) when (error.Reason == LobbyExceptionReason.LobbyConflict)
            {
                lobby = await ReconnectMember(code, byId);
                if (lobby == null) throw;
                break;
            }
            catch (LobbyServiceException error) when (attempt == 0 && IsTransient(error))
            {
                // A timeout can arrive after the membership was written. The
                // same-code conflict path above recovers that membership.
                await Task.Delay(1250);
            }
        }
        if ((byId ? lobby.Id : lobby.LobbyCode) != code)
            throw new InvalidOperationException("Lobby join returned a different session. Use the current host's code.");
        return (new RelaySessionRoom(lobby), Head(lobby));
    }

    static async Task<Lobby> ReconnectMember(string code, bool byId)
    {
        List<string> joined = await Service.GetJoinedLobbiesAsync();
        if (byId) return joined.Contains(code) ? await Service.ReconnectToLobbyAsync(code) : null;

        // The conflict response does not identify the room. Match the exact
        // invitation, never whichever room happens to be listed first.
        for (int i = 0; i < joined.Count; i++)
        {
            if (i != 0) await Task.Delay(1250); // GetLobby is limited to one read per second.
            Lobby candidate;
            try { candidate = await Service.GetLobbyAsync(joined[i]); }
            catch (LobbyServiceException error) when (error.Reason is LobbyExceptionReason.LobbyNotFound
                or LobbyExceptionReason.EntityNotFound) { continue; }
            if (candidate.LobbyCode == code) return await Service.ReconnectToLobbyAsync(candidate.Id);
        }
        return null;
    }

    internal Task<Lobby> Read() => Service.GetLobbyAsync(Id);

    static string Value(LobbyPlayer player, string key) =>
        player.Data != null && player.Data.TryGetValue(key, out PlayerDataObject data) ? data.Value : null;

    internal static Route Head(Lobby lobby)
    {
        Route head = null;
        foreach (LobbyPlayer player in lobby.Players)
        {
            string json = Value(player, RouteKey);
            if (string.IsNullOrEmpty(json)) continue;
            Route route = JsonUtility.FromJson<Route>(json);
            if (route == null || route.owner != Value(player, Identity) || route.version <= 0) continue;
            if (head == null || route.version > head.version) head = route;
        }
        return head;
    }

    internal static string Pulse(Lobby lobby, string identity)
    {
        foreach (LobbyPlayer player in lobby.Players)
            if (Value(player, Identity) == identity) return Value(player, PulseKey);
        return null;
    }

    internal static bool Eligible(Lobby lobby, string identity, string election, bool requireReady)
    {
        foreach (LobbyPlayer player in lobby.Players)
            if (Value(player, Identity) == identity)
                return !requireReady || Value(player, RecoveringKey) == election;
        return false;
    }

    // The SDK uses If-Match from its most recent Read response. Do not interleave
    // a local Lobby read/write between selecting a head and starting this call.
    async Task<bool> Write(Lobby lobby, string key, string value)
    {
        LobbyPlayer member = lobby.Players.Find(player => player.Id == _player);
        if (member == null) throw new InvalidOperationException("This player is no longer a member of the private Lobby.");
        var data = new Dictionary<string, PlayerDataObject>(member.Data) { [key] = Data(value) };
        try
        {
            await Service.UpdatePlayerAsync(Id, _player, new UpdatePlayerOptions { Data = data });
            return true;
        }
        catch (LobbyServiceException error) when (IsConflict(error)) { return false; }
    }

    internal Task<bool> Publish(Lobby lobby, Route route) => Write(lobby, RouteKey, JsonUtility.ToJson(route));
    internal Task<bool> Renew(Lobby lobby) => Write(lobby, PulseKey, Guid.NewGuid().ToString("N"));
    internal Task<bool> Ready(Lobby lobby, string election) => Write(lobby, RecoveringKey, election);
    internal Task<bool> RecordResult(Lobby lobby, RoundResult result) =>
        Write(lobby, SplitResultKey, JsonUtility.ToJson(result));
    internal Task Heartbeat() => Service.SendHeartbeatPingAsync(Id);

    internal async Task Leave(bool close = false)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Lobby lobby = await Read();
                if (close && lobby.HostId == _player) await Service.DeleteLobbyAsync(Id);
                else await Service.RemovePlayerAsync(Id, _player);
                return;
            }
            catch (LobbyServiceException error) when (error.Reason is LobbyExceptionReason.LobbyNotFound or LobbyExceptionReason.PlayerNotFound or LobbyExceptionReason.EntityNotFound) { return; }
            catch (LobbyServiceException error) when (IsConflict(error) && attempt < 2) { await Task.Delay(1250); }
        }
    }

    static bool IsConflict(LobbyServiceException error) => error.Reason is LobbyExceptionReason.LobbyVersionDoesNotMatch or LobbyExceptionReason.PreconditionFailed;

    internal static bool IsTransient(LobbyServiceException error) =>
        error.Reason is LobbyExceptionReason.RateLimited or LobbyExceptionReason.RequestTimeOut
            or LobbyExceptionReason.ServiceUnavailable or LobbyExceptionReason.BadGateway or LobbyExceptionReason.GatewayTimeout ||
        (error.Reason == LobbyExceptionReason.NetworkError && error.Message.Contains("timeout", StringComparison.OrdinalIgnoreCase));

    internal static bool IsTlsFailure(string details) =>
        details.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
        details.Contains("certificate", StringComparison.OrdinalIgnoreCase) ||
        (details.Contains("TLS", StringComparison.OrdinalIgnoreCase) &&
            !details.Contains("DTLS", StringComparison.OrdinalIgnoreCase));

    internal static string Failure(string step, Exception error)
    {
        string details = error.Message;
        for (Exception inner = error.InnerException; inner != null; inner = inner.InnerException)
            if (!details.Contains(inner.Message, StringComparison.Ordinal)) details += $"; {inner.Message}";
        string reason = error switch
        {
            RelayServiceException relay => $" ({relay.Reason}, {relay.ErrorCode})",
            LobbyServiceException lobby => $" ({lobby.Reason}, {lobby.ErrorCode})",
            RequestFailedException request => $" ({request.ErrorCode})",
            _ => "",
        };
        string result = $"{step} failed{reason}: {details}";
        if (IsTlsFailure(details))
            result += " Check this computer’s clock and trusted certificates, and try a network without a TLS-inspecting proxy or VPN.";
        return result;
    }
}
