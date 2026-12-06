using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CombatOnlyGameModes.Core;

// Compiled into the unit tests too: no Godot, game or loader types in this file.

/// <summary>One added drop roll: its own table on the enemy, so the enemy's existing drop chances do not change.</summary>
public sealed record RebalanceDrop(string EnemyId, string ItemId, double Chance, int MinQuantity, int MaxQuantity);

/// <summary>
/// A bank-slot purchase whose non-combat <c>Level</c> requirement moves to a combat skill.
/// <paramref name="LevelOverride"/> null = the purchase keeps the level it has.
/// </summary>
public sealed record RebalanceBankMove(string PurchaseId, string CombatSkillId, int? LevelOverride);

/// <summary>
/// The "Rebalance" switch as data: the drops and bank-slot moves the owner approved, plus the test-mode additions.
/// The numbers are the owner's decisions (PLAN-rebalance.md); change them only with the owner. Ids are the game's
/// full ids (<c>MelvorBase:RedDragon</c>). A table is immutable once built.
/// </summary>
public sealed class RebalanceTable
{
    const string P = "MelvorBase:";

    /// <summary>Copies its inputs. Never throws on bad data; <see cref="Validate"/> reports it.</summary>
    public RebalanceTable(IEnumerable<RebalanceDrop> drops, IEnumerable<RebalanceBankMove> bankMoves)
    {
        Drops = Array.AsReadOnly(drops.ToArray());
        BankMoves = Array.AsReadOnly(bankMoves.ToArray());
    }

    public IReadOnlyList<RebalanceDrop> Drops { get; }
    public IReadOnlyList<RebalanceBankMove> BankMoves { get; }

    /// <summary>The non-combat skill whose bank-slot purchases move, and the combat skill they move to.</summary>
    static readonly (string Skill, string CombatSkill)[] s_bankSkillMap =
    {
        ("Woodcutting", "Attack"),
        ("Firemaking", "Strength"),
        ("Fishing", "Defence"),
        ("Cooking", "Hitpoints"),
        ("Mining", "Ranged"),
        ("Smithing", "Magic"),
        ("Crafting", "Prayer"),
        ("Fletching", "Slayer"),
    };

    /// <summary>The owner's table: 16 drops on 14 enemies, 24 bank-slot moves, no level overrides.</summary>
    public static RebalanceTable Real { get; } = new(
        new[]
        {
            Drop("RedDragon", "RedDragonhideLeather", 0.082, 1, 2),

            Drop("SandNomad", "DawnsteelBar", 0.06, 1, 3),
            Drop("SandNomadTrapper", "DawnsteelBar", 0.06, 1, 3),
            Drop("SandNomadWarrior", "DawnsteelBar", 0.06, 1, 3),
            Drop("SandNomadMage", "DawnsteelBar", 0.06, 1, 3),

            Drop("GasBall", "AdamantiteBar", 0.06, 1, 3),

            Drop("MurkwoodSpider", "ReinforcedString", 0.10, 3, 5),
            Drop("MurkwoodTrapper", "ReinforcedString", 0.10, 3, 5),
            Drop("MurkwoodSpinner", "ReinforcedString", 0.10, 3, 5),
            Drop("MurkwoodBroodlings", "ReinforcedString", 0.10, 3, 5),
            Drop("MurkwoodWeaver", "ReinforcedString", 0.10, 3, 5),

            Drop("MurkwoodTrapper", "SteelGloves", 0.0553, 1, 1),

            Drop("Nightwing", "CaribouLeather", 0.17, 2, 3),

            Drop("GreenDragon", "DragonLanternLit", 0.20, 25, 50),
            Drop("BlueDragon", "DragonLanternLit", 0.20, 25, 50),
            Drop("RedDragon", "DragonLanternLit", 0.20, 25, 50),
        },
        s_bankSkillMap.SelectMany(m => new[] { 1, 2, 3 }.Select(tier => Move(m.Skill, tier, m.CombatSkill, null))));

    /// <summary>
    /// Test mode (<c>rebalance.test</c>): two extra rolls on the Golbin and level 2 on the eight tier-1 purchases,
    /// so both a multi-roll enemy and a condition swap can be seen working on a new character.
    /// </summary>
    public static RebalanceTable TestAdditions { get; } = new(
        new[]
        {
            Drop("Golbin", "DawnsteelBar", 1.0, 50, 50),
            Drop("Golbin", "SteelGloves", 0.5, 1, 1),
        },
        s_bankSkillMap.Select(m => Move(m.Skill, 1, m.CombatSkill, 2)));

    static readonly RebalanceTable s_effectiveTest = MergeAdditions(Real, TestAdditions);

    /// <summary>
    /// The table to apply: <see cref="Real"/>, or in test mode the real drops followed by the test drops, and the
    /// real bank moves with each move the test table also names replaced by the test's version (same order).
    /// </summary>
    public static RebalanceTable Effective(bool testMode) => testMode ? s_effectiveTest : Real;

    /// <summary>Empty when the table is fine; otherwise one readable line per problem.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();

        var seenDrops = new HashSet<(string, string)>();
        for (int i = 0; i < Drops.Count; i++)
        {
            RebalanceDrop d = Drops[i];
            string at = $"drop {i} ({d.EnemyId} -> {d.ItemId})";
            if (string.IsNullOrWhiteSpace(d.EnemyId)) problems.Add($"{at}: empty enemy id");
            if (string.IsNullOrWhiteSpace(d.ItemId)) problems.Add($"{at}: empty item id");
            if (!(d.Chance > 0 && d.Chance <= 1)) // also rejects NaN
                problems.Add($"{at}: chance {d.Chance.ToString(CultureInfo.InvariantCulture)} is not above 0 and at most 1");
            if (d.MinQuantity < 1) problems.Add($"{at}: min quantity {d.MinQuantity} is below 1");
            if (d.MinQuantity > d.MaxQuantity)
                problems.Add($"{at}: min quantity {d.MinQuantity} is above max quantity {d.MaxQuantity}");
            if (!seenDrops.Add((d.EnemyId ?? "", d.ItemId ?? "")))
                problems.Add($"{at}: the same item is already dropped by this enemy");
        }

        var seenPurchases = new HashSet<string>();
        for (int i = 0; i < BankMoves.Count; i++)
        {
            RebalanceBankMove m = BankMoves[i];
            string at = $"bank move {i} ({m.PurchaseId} -> {m.CombatSkillId})";
            if (string.IsNullOrWhiteSpace(m.PurchaseId)) problems.Add($"{at}: empty purchase id");
            if (string.IsNullOrWhiteSpace(m.CombatSkillId)) problems.Add($"{at}: empty combat skill id");
            if (m.LevelOverride is int level && level < 1) problems.Add($"{at}: level override {level} is below 1");
            if (!seenPurchases.Add(m.PurchaseId ?? ""))
                problems.Add($"{at}: the same purchase is already moved");
        }

        return problems;
    }

    /// <summary>
    /// <paramref name="baseTable"/> with <paramref name="additions"/> on top: the base drops followed by the added
    /// drops; the base bank moves in their order, each one the additions also name replaced in place by the added
    /// version, then the added moves for purchases the base does not name, in the additions' order. Nothing is
    /// dropped: an addition that names a purchase twice puts both moves in the result, so <see cref="Validate"/>
    /// reports the duplicate instead of one of them silently winning. Used by <see cref="Effective"/>.
    /// </summary>
    public static RebalanceTable MergeAdditions(RebalanceTable baseTable, RebalanceTable additions)
    {
        var added = new Dictionary<string, List<RebalanceBankMove>>();
        foreach (RebalanceBankMove m in additions.BankMoves)
        {
            string id = m.PurchaseId ?? "";
            if (!added.TryGetValue(id, out List<RebalanceBankMove>? list)) added[id] = list = new List<RebalanceBankMove>();
            list.Add(m);
        }

        var moves = new List<RebalanceBankMove>();
        foreach (RebalanceBankMove m in baseTable.BankMoves)
        {
            if (added.Remove(m.PurchaseId ?? "", out List<RebalanceBankMove>? replacements)) moves.AddRange(replacements);
            else moves.Add(m);
        }
        // Added moves on purchases the base does not name (none in the test table today) go after the base ones.
        moves.AddRange(additions.BankMoves.Where(m => added.ContainsKey(m.PurchaseId ?? "")));

        return new RebalanceTable(baseTable.Drops.Concat(additions.Drops), moves);
    }

    static RebalanceDrop Drop(string enemy, string item, double chance, int min, int max) =>
        new(P + enemy, P + item, chance, min, max);

    static RebalanceBankMove Move(string skill, int tier, string combatSkill, int? levelOverride) =>
        new(P + "BankSpace" + skill + tier.ToString(CultureInfo.InvariantCulture), P + combatSkill, levelOverride);
}
