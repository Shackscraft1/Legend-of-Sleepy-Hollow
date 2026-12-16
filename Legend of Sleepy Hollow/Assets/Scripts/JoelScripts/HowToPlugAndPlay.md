# Hooking Your Minigame Into the Session

## 1. Start a session

1. Open `Assets/Scenes/OverworldJ.unity` and press Play.
2. To play across computers, host with Relay, then share the private room code from the corner panel. The other players enter it in their corner panel and join. Use the same build on each computer.
3. To test on one computer, use the direct host and join controls. You can also open a supported minigame scene directly and use the same corner panel.

Relay supports up to eight players in the overworld. Direct host/join supports four. Parties of five, six, seven, or eight split into groups of **3+2**, **4+2**, **4+3**, or **4+4**, respectively, for the same chosen minigame. The second group hosts its own Relay allocation. Both groups return to the original overworld together before the next cabin vote.

Relay uses the Unity Cloud project linked in Project Settings. That project needs Lobby, Relay, and anonymous Authentication. If a join reports an SSL failure, check the Player log for the failing service, then check that computer's clock, trusted certificates, and proxy or VPN. The game does not bypass certificate validation.

On openSUSE, an editor log that says it cannot read `/etc/ssl/certs/ca-certificates.crt` is an OS trust-store path issue. Point that compatibility filename at openSUSE's maintained `/etc/ssl/ca-bundle.pem` through the system CA update hook. Do not disable TLS verification or unlink the Unity Cloud project.

If the Relay host leaves or drops unexpectedly, the oldest eligible guest takes over. Other guests reconnect automatically. A regular minigame in progress restarts; losing the party host during a split cancels that round and restores its starting scores. Use the new host's room code for new players.

In the overworld, each player enters a cabin and casts a vote. Ties are picked randomly from the cabins with the most votes. Once everyone is ready, a three-second countdown starts before travel. Play ends when every cabin is completed.

Pogo Park uses the main course with two checkpoints. Opening lava, falls and saw hits send you back to the latest checkpoint or start. Later ceiling spikes restore downward gravity. In 3AM Arcade, a capture freezes movement for three seconds, then returns you to spawn with a ten-second shield.

### Already have your own Unity Netcode connection?

Before starting it:

1. Add `GameSessionManager` to your existing NetworkManager object, if absent.
2. Assign that NetworkManager to its **Network Manager** field.
3. Assign `Assets/Overworld/Prefabs/GameSession.prefab` to **Game Session Prefab**.
4. Register that prefab in your manager's **Network Prefabs** list on all builds.

Use the corner host/join controls in supported minigames. `GameSessionManager` listens to those connections and creates the roster.
This setup is for Unity Netcode, not a different networking library.

## 2. Read the players

Inside one of your methods:

```csharp
if (PlayerRoster.Local == null) return;

foreach (var player in PlayerRoster.Local.Snapshot())
{
    if (player.ClientId == PlayerRoster.UnclaimedClientId) continue;
    Debug.Log($"{player.PlayerId}: {player.Username}, {player.Team}, {player.Points}");
}
```

This gives you the connected players. It does not create their characters.
You still handle your own spawning, movement, and game rules.

## 3. Match a character to its data

Inside that character's `NetworkBehaviour`:

```csharp
var player = PlayerRoster.Local?.FindByClientId(OwnerClientId);

if (player.HasValue)
    Debug.Log(player.Value.PlayerId);
```

Match by the character's owner, not its name. If you spawn your own networked
characters, the server gives each one ownership matching that player's `ClientId`.

## 4. Give points

Only the server reports a round score. Use the stable roster player ID, not a network client ID. The same whole-number score drives both the private display and the final award:

```csharp
PlayerRoster.Local.ReportRound(playerId, points);              // Preview, not credited.
PlayerRoster.Local.ReportRound(playerId, points, final: true); // Credit once.
```

Pass `PlayerRoster.RoundStat.Machines`, `Fires` or `Corners` and the player's count for non-race rounds. Each player sees their own progress. Arcade counts finished machines they helped repair; the score also includes their share of unfinished work. Fire and multiplayer repair scores are projections until the timer or round ends.

Each player earns **0–100 raw points per round**. A race finisher earns 100; a DNF earns the rounded percentage reached, capped at 99. Maze awards 25 per corner. Kitchen Fighters and multiplayer 3AM Arcade compare fires extinguished or repair work with the best performance in that group: 8 out of 10 earns 80, ties earn equal points, and no work earns zero. Solo Arcade measures progress against all machines.

The overworld balances Mortals and Ghosts before voting. If the party is odd, the smaller team's contributions count twice toward **team totals only**. The handoff applies this bonus once, after combining the groups. Do not multiply personal scores.

The roster carries these scores back to the overworld automatically.

## 5. Return from the minigame

Call this once when your round is over:

```csharp
PlayerRoster.ReturnToOverworld();
```

The server moves the group back. The destination keeps its own NetworkManager and player prefab; don't manually start a second session during travel. Player identities, teams, scores, and completed cabins are restored in the next scene.

## Using different networking? Use PlayerInfoBridge

Think of the bridge as a local list your game can read. Your existing
networking still connects the computers and sends the messages.

1. Drag `Assets/Overworld/Prefabs/PlayerInfoBridge.prefab` into your scene.
2. Keep your existing connection code. The bridge starts no connection.
3. When your network code receives player data, turn it into `PlayerInfo` values.
4. Give that list to the bridge on Unity's main thread:

```csharp
PlayerInfoBridge.Local.Publish(receivedPlayers);
```

`receivedPlayers` is your received `PlayerInfo[]`. Each entry has `PlayerId`,
`Username`, `Team`, and `Points`. Keep the same `PlayerId` on your own character
so you know which entry belongs to it.

Once the bridge exists and has data, your other scripts read it:

```csharp
foreach (var player in PlayerInfoBridge.Local.Players)
    Debug.Log($"{player.Username}: {player.Points}");
```

Publish again whenever your networking receives a changed list. Do this on
each computer that needs the data; publishing does not send a network message.

If the shared roster already exists, the bridge copies it automatically.
That copy includes empty seats and has no `ClientId`; it is not a spawn list.

The bridge does not send scores back to the overworld. Use the shared session and report scores on its host with `PlayerRoster.Local.ReportRound`.
