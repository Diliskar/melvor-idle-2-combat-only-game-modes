using System;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Statistics;

namespace CombatOnlyGameModes.Core;

/// <summary>
/// Reads a character's key: the CharacterCreationDate statistic (UTC ticks, stamped when the save is created and kept
/// in it). Shared by <see cref="SessionWatcher"/> and the early Rebalance step; each caller reports the outcome its own way.
/// </summary>
public static class CharacterKeyReader
{
    public const string StatisticId = "MelvorBase:CharacterCreationDate";

    /// <summary>
    /// False when the statistic is not in the game data. True otherwise, with <paramref name="key"/> 0 when the value
    /// is not a usable date (<paramref name="raw"/> then holds it). Throws when the game data cannot be read.
    /// </summary>
    public static bool TryRead(Game game, out long key, out double raw)
    {
        key = 0;
        raw = 0;
        if (!game.Data.TryGetObject<SimpleStatistic>(StatisticId, out SimpleStatistic? stat)) return false;
        raw = stat.Value;
        if (raw >= 1 && raw <= DateTime.MaxValue.Ticks) key = (long)raw;
        return true;
    }
}
