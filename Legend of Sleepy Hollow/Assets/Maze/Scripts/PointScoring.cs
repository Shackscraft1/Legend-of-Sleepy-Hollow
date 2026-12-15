using System.Collections.Generic;

internal sealed class PointScoring
{
    internal const int PointsPerCorner = 25;
    internal const int FinishPoints = 100;
    readonly Dictionary<int, int> _bestByPlayerId = new(PlayerRoster.MaxPlayers);

    internal void Reset() => _bestByPlayerId.Clear();

    internal void Record(int playerId, int points)
    {
        if (!_bestByPlayerId.TryGetValue(playerId, out int previous) || points > previous)
            _bestByPlayerId[playerId] = points;
    }

    internal void AwardMatchPoints()
    {
        foreach (var result in _bestByPlayerId)
            PlayerRoster.AddPoints(result.Key, result.Value);
    }
}
