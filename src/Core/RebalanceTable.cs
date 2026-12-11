using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CombatOnlyGameModes.Core;

// Compiled into the unit tests too: no Godot, game or loader types in this file.

/// <summary>Where an added drop goes: an enemy's loot (rolled per kill) or a dungeon's completion reward (per completion).</summary>
public enum RebalanceSource { Enemy, Dungeon }

/// <summary>
/// One added drop: the chance per roll (per kill of the enemy, or per completion of the dungeon) that its source
/// drops this item. <paramref name="SourceId"/> is the enemy's or the dungeon's id, by <paramref name="Source"/>. All
/// added drops of one source share one added table (<see cref="RebalancePool"/>), so its existing drop chances do not
/// change.
/// </summary>
public sealed record RebalanceDrop(string SourceId, string ItemId, double Chance, int MinQuantity, int MaxQuantity,
    RebalanceSource Source = RebalanceSource.Enemy);

/// <summary>A drop inside its source's pool, with its weight: its chance in millionths (<see cref="RebalanceTable.WeightScale"/>).</summary>
public sealed record RebalancePoolEntry(RebalanceDrop Drop, int Weight);

/// <summary>
/// All added drops of one source (an enemy or a dungeon) as one drop table: rolled with <see cref="Chance"/> (the sum
/// of the drops' chances), then one item picked by weight, so each item keeps exactly its own chance per roll and one
/// kill or completion gives at most one of them.
/// </summary>
public sealed class RebalancePool
{
    internal RebalancePool(RebalanceSource source, string sourceId, IReadOnlyList<RebalancePoolEntry> entries)
    {
        Source = source;
        SourceId = sourceId;
        Entries = entries;
    }

    public RebalanceSource Source { get; }

    /// <summary>The enemy's or the dungeon's id, by <see cref="Source"/>.</summary>
    public string SourceId { get; }

    /// <summary>The source's drops, in table order.</summary>
    public IReadOnlyList<RebalancePoolEntry> Entries { get; }

    /// <summary>The chance per roll (kill or completion) that the pool gives an item: the sum of its weights over the scale.</summary>
    public double Chance => RebalanceTable.PoolChance(Entries);
}

/// <summary>A bank-slot purchase whose non-combat <c>Level</c> requirement moves to a combat skill, at the same level.</summary>
public sealed record RebalanceBankMove(string PurchaseId, string CombatSkillId);

/// <summary>
/// The "Rebalance" switch as data: the drops and bank-slot moves the owner approved, and the drops grouped into one
/// pool per enemy or dungeon (<see cref="Pools"/>). The numbers are the owner's decisions (PLAN-rebalance.md); change them only
/// with the owner. Ids are the game's full ids (<c>MelvorBase:RedDragon</c>). A table is immutable once built.
/// </summary>
public sealed class RebalanceTable
{
    const string P = "MelvorBase:";

    /// <summary>A drop's weight in its pool is its chance times this, as a whole number: chances are in millionths.</summary>
    public const int WeightScale = 1_000_000;

    /// <summary>How far a chance times <see cref="WeightScale"/> may be from a whole number (floating-point noise).</summary>
    const double WeightTolerance = 1e-6;

    /// <summary>Copies its inputs. Never throws on bad data; <see cref="Validate"/> reports it.</summary>
    public RebalanceTable(IEnumerable<RebalanceDrop> drops, IEnumerable<RebalanceBankMove> bankMoves)
    {
        Drops = Array.AsReadOnly(drops.ToArray());
        BankMoves = Array.AsReadOnly(bankMoves.ToArray());
        Pools = Array.AsReadOnly(BuildPools(Drops));
    }

    public IReadOnlyList<RebalanceDrop> Drops { get; }
    public IReadOnlyList<RebalanceBankMove> BankMoves { get; }

    /// <summary>
    /// One pool per distinct source (kind and id: an enemy and a dungeon with the same id are two pools), in order of
    /// first appearance in <see cref="Drops"/>, entries in table order. Built once: the same instances for the
    /// table's whole life (the feature recognises its pools by reference).
    /// </summary>
    public IReadOnlyList<RebalancePool> Pools { get; }

    /// <summary>The chance per roll of a set of entries: the sum of their weights over <see cref="WeightScale"/>.</summary>
    public static double PoolChance(IEnumerable<RebalancePoolEntry> entries) =>
        entries.Sum(e => (long)e.Weight) / (double)WeightScale;

    /// <summary>A drop's weight: its chance in millionths, or 0 for a chance that is not above 0 and at most 1.</summary>
    static int WeightOf(double chance) =>
        InRange(chance) ? (int)Math.Round(chance * WeightScale, MidpointRounding.AwayFromZero) : 0;

    static bool InRange(double chance) => chance > 0 && chance <= 1; // also rejects NaN

    static RebalancePool[] BuildPools(IReadOnlyList<RebalanceDrop> drops)
    {
        var bySource = new Dictionary<(RebalanceSource, string), List<RebalancePoolEntry>>();
        var order = new List<(RebalanceSource Source, string Id)>();
        foreach (RebalanceDrop d in drops)
        {
            if (d is null) continue; // a null row is not a drop; the constructor never throws
            var source = (d.Source, d.SourceId ?? "");
            if (!bySource.TryGetValue(source, out List<RebalancePoolEntry>? entries))
            {
                entries = new List<RebalancePoolEntry>();
                bySource.Add(source, entries);
                order.Add(source);
            }
            entries.Add(new RebalancePoolEntry(d, WeightOf(d.Chance)));
        }
        return order.Select(s => new RebalancePool(s.Source, s.Id, Array.AsReadOnly(bySource[s].ToArray()))).ToArray();
    }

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

    /// <summary>
    /// The owner's table: 39 drops (32 on 26 enemies, 7 on 2 dungeons; 28 pools), 24 bank-slot moves.
    /// </summary>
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

            Drop("GreenSlime", "IronShield", 0.014, 1, 1),
            Drop("Hobgolbin", "IronPlatebody", 0.003, 1, 1),
            Drop("Hobgolbin", "IronPlatelegs", 0.005, 1, 1),
            Drop("GolbinAmbusher", "IronGloves", 0.008, 1, 1),

            Drop("MindGolbin", "AirWand", 0.008, 1, 1),
            Drop("MindGolbin", "BasicWizardBottoms", 0.003, 1, 1),
            Drop("JackOLantern", "BasicWizardRobes", 0.004, 1, 1),
            Drop("BlueSlime", "AdeptWizardRobes", 0.004, 1, 1),
            Drop("BlueSlime", "EarthStaff", 0.0052, 1, 1),
            Drop("RainbowSlime", "MindRune", 0.072, 1, 80),
            Drop("RainbowSlime", "ChaosRune", 0.045, 1, 80),

            Drop("RedSlime", "LeatherBody", 0.004, 1, 1),
            Drop("GolbinScout", "LeatherChaps", 0.003, 1, 1),
            Drop("EvilPlant", "LeatherCowl", 0.003, 1, 1),
            Drop("BlackSlime", "HardLeatherBody", 0.004, 1, 1),

            // Food: Herring heals 63.
            Drop("MangroveStrider", "Herring", 0.40, 2, 4),

            // Chances per completion of the dungeon, not per kill.
            DungeonDrop("HarvestFarm", "AdeptWizardHat", 0.125, 1, 1),
            DungeonDrop("HarvestFarm", "AdeptWizardBoots", 0.075, 1, 1),
            DungeonDrop("HarvestFarm", "AdeptWizardBottoms", 0.05, 1, 1),
            DungeonDrop("HarvestFarm", "AdeptWizardRobes", 0.035, 1, 1),

            DungeonDrop("VenomPit", "ChainmailCowl", 0.10, 1, 1),
            DungeonDrop("VenomPit", "ChainmailShield", 0.075, 1, 1),
            DungeonDrop("VenomPit", "ChainmailChaps", 0.05, 1, 1),
        },
        s_bankSkillMap.SelectMany(m => new[] { 1, 2, 3 }.Select(tier => Move(m.Skill, tier, m.CombatSkill))));

    /// <summary>Empty when the table is fine; otherwise one readable line per problem.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();

        var seenDrops = new HashSet<(RebalanceSource, string, string)>();
        for (int i = 0; i < Drops.Count; i++)
        {
            RebalanceDrop d = Drops[i];
            string kind = KindOf(d.Source);
            string at = $"drop {i} ({d.SourceId} -> {d.ItemId})";
            if (string.IsNullOrWhiteSpace(d.SourceId)) problems.Add($"{at}: empty {kind} id");
            if (string.IsNullOrWhiteSpace(d.ItemId)) problems.Add($"{at}: empty item id");
            string chance = d.Chance.ToString(CultureInfo.InvariantCulture);
            if (!InRange(d.Chance))
                problems.Add($"{at}: chance {chance} is not above 0 and at most 1");
            else if (Math.Abs(d.Chance * WeightScale - Math.Round(d.Chance * WeightScale)) > WeightTolerance)
                problems.Add($"{at}: chance {chance} has more than six decimals");
            if (d.MinQuantity < 1) problems.Add($"{at}: min quantity {d.MinQuantity} is below 1");
            if (d.MinQuantity > d.MaxQuantity)
                problems.Add($"{at}: min quantity {d.MinQuantity} is above max quantity {d.MaxQuantity}");
            if (!seenDrops.Add((d.Source, d.SourceId ?? "", d.ItemId ?? "")))
                problems.Add($"{at}: the same item is already dropped by this {kind}");
        }

        // One pool rolls once and gives at most one item: its drops' chances cannot add up to more than 100%.
        foreach (RebalancePool pool in Pools)
        {
            long weights = pool.Entries.Where(e => InRange(e.Drop.Chance)).Sum(e => (long)e.Weight);
            if (weights > WeightScale)
                problems.Add($"{KindOf(pool.Source)} {pool.SourceId}: its drops add up to more than 100%");
        }

        var seenPurchases = new HashSet<string>();
        for (int i = 0; i < BankMoves.Count; i++)
        {
            RebalanceBankMove m = BankMoves[i];
            string at = $"bank move {i} ({m.PurchaseId} -> {m.CombatSkillId})";
            if (string.IsNullOrWhiteSpace(m.PurchaseId)) problems.Add($"{at}: empty purchase id");
            if (string.IsNullOrWhiteSpace(m.CombatSkillId)) problems.Add($"{at}: empty combat skill id");
            if (!seenPurchases.Add(m.PurchaseId ?? ""))
                problems.Add($"{at}: the same purchase is already moved");
        }

        return problems;
    }

    static RebalanceDrop Drop(string enemy, string item, double chance, int min, int max) =>
        new(P + enemy, P + item, chance, min, max);

    static RebalanceDrop DungeonDrop(string dungeon, string item, double chance, int min, int max) =>
        new(P + dungeon, P + item, chance, min, max, RebalanceSource.Dungeon);

    /// <summary>The word for a source kind in <see cref="Validate"/>'s lines.</summary>
    static string KindOf(RebalanceSource source) => source == RebalanceSource.Dungeon ? "dungeon" : "enemy";

    static RebalanceBankMove Move(string skill, int tier, string combatSkill) =>
        new(P + "BankSpace" + skill + tier.ToString(CultureInfo.InvariantCulture), P + combatSkill);
}
