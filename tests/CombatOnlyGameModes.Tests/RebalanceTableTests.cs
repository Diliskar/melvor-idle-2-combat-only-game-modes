using System;
using System.Collections.Generic;
using System.Linq;
using CombatOnlyGameModes.Core;
using Xunit;

namespace CombatOnlyGameModes.Tests;

public sealed class RebalanceTableTests
{
    const string P = "MelvorBase:";

    static readonly string[] CombatSkills =
        { "Attack", "Strength", "Defence", "Hitpoints", "Ranged", "Magic", "Prayer", "Slayer" };

    static RebalanceDrop GoodDrop(string enemy = "MelvorBase:A", string item = "MelvorBase:X") =>
        new(enemy, item, 0.5, 1, 2);

    static RebalanceBankMove GoodMove(string purchase = "MelvorBase:BankSpaceA1") =>
        new(purchase, "MelvorBase:Attack");

    static IReadOnlyList<string> ValidateDrops(params RebalanceDrop[] drops) =>
        new RebalanceTable(drops, Array.Empty<RebalanceBankMove>()).Validate();

    static IReadOnlyList<string> ValidateMoves(params RebalanceBankMove[] moves) =>
        new RebalanceTable(Array.Empty<RebalanceDrop>(), moves).Validate();

    /// <summary>Asserts that exactly these enemies drop the item, each with the owner's chance and range.</summary>
    static void AssertDropRow(string item, double chance, int min, int max, params string[] enemies) =>
        AssertRows(RebalanceSource.Enemy, item, chance, min, max, enemies);

    /// <summary>Asserts that exactly these dungeons give the item on completion, each with this chance and range.</summary>
    static void AssertDungeonDropRow(string item, double chance, int min, int max, params string[] dungeons) =>
        AssertRows(RebalanceSource.Dungeon, item, chance, min, max, dungeons);

    static void AssertRows(RebalanceSource source, string item, double chance, int min, int max, string[] sources)
    {
        List<RebalanceDrop> rows = RebalanceTable.Real.Drops
            .Where(d => d.Source == source && d.ItemId == P + item).ToList();

        Assert.Equal(sources.Select(e => P + e).OrderBy(e => e, StringComparer.Ordinal),
            rows.Select(d => d.SourceId).OrderBy(e => e, StringComparer.Ordinal));
        Assert.All(rows, d =>
        {
            Assert.Equal(chance, d.Chance);
            Assert.Equal(min, d.MinQuantity);
            Assert.Equal(max, d.MaxQuantity);
        });
    }

    [Fact]
    public void Real_Has39DropsAnd24BankMoves_AndValidatesClean()
    {
        Assert.Equal(39, RebalanceTable.Real.Drops.Count);
        Assert.Equal(24, RebalanceTable.Real.BankMoves.Count);
        Assert.Empty(RebalanceTable.Real.Validate());
    }

    [Fact]
    public void Real_Has26DistinctEnemies_AndTwoDungeons()
    {
        IReadOnlyList<RebalanceDrop> drops = RebalanceTable.Real.Drops;
        Assert.Equal(32, drops.Count(d => d.Source == RebalanceSource.Enemy));
        Assert.Equal(26, drops.Where(d => d.Source == RebalanceSource.Enemy).Select(d => d.SourceId).Distinct().Count());
        Assert.Equal(new[] { P + "HarvestFarm", P + "VenomPit" },
            drops.Where(d => d.Source == RebalanceSource.Dungeon).Select(d => d.SourceId).Distinct()
                .OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void Drop_RedDragonhideLeather_MatchesOwner() =>
        AssertDropRow("RedDragonhideLeather", 0.082, 1, 2, "RedDragon");

    [Fact]
    public void Drop_DawnsteelBar_MatchesOwner() =>
        AssertDropRow("DawnsteelBar", 0.06, 1, 3, "SandNomad", "SandNomadTrapper", "SandNomadWarrior", "SandNomadMage");

    [Fact]
    public void Drop_AdamantiteBar_MatchesOwner() =>
        AssertDropRow("AdamantiteBar", 0.06, 1, 3, "GasBall");

    [Fact]
    public void Drop_ReinforcedString_MatchesOwner() =>
        AssertDropRow("ReinforcedString", 0.10, 3, 5,
            "MurkwoodSpider", "MurkwoodTrapper", "MurkwoodSpinner", "MurkwoodBroodlings", "MurkwoodWeaver");

    [Fact]
    public void Drop_SteelGloves_MatchesOwner() =>
        AssertDropRow("SteelGloves", 0.0553, 1, 1, "MurkwoodTrapper");

    [Fact]
    public void Drop_CaribouLeather_MatchesOwner() =>
        AssertDropRow("CaribouLeather", 0.17, 2, 3, "Nightwing");

    [Fact]
    public void Drop_DragonLanternLit_MatchesOwner() =>
        AssertDropRow("DragonLanternLit", 0.20, 25, 50, "GreenDragon", "BlueDragon", "RedDragon");

    [Fact]
    public void Drop_IronShield_MatchesOwner() =>
        AssertDropRow("IronShield", 0.014, 1, 1, "GreenSlime");

    [Fact]
    public void Drop_IronPlatebody_MatchesOwner() =>
        AssertDropRow("IronPlatebody", 0.003, 1, 1, "Hobgolbin");

    [Fact]
    public void Drop_IronPlatelegs_MatchesOwner() =>
        AssertDropRow("IronPlatelegs", 0.005, 1, 1, "Hobgolbin");

    [Fact]
    public void Drop_IronGloves_MatchesOwner() =>
        AssertDropRow("IronGloves", 0.008, 1, 1, "GolbinAmbusher");

    [Fact]
    public void Drop_AirWand_MatchesOwner() =>
        AssertDropRow("AirWand", 0.008, 1, 1, "MindGolbin");

    [Fact]
    public void Drop_BasicWizardBottoms_MatchesOwner() =>
        AssertDropRow("BasicWizardBottoms", 0.003, 1, 1, "MindGolbin");

    [Fact]
    public void Drop_BasicWizardRobes_MatchesOwner() =>
        AssertDropRow("BasicWizardRobes", 0.004, 1, 1, "JackOLantern");

    [Fact]
    public void Drop_AdeptWizardRobes_MatchesOwner() =>
        AssertDropRow("AdeptWizardRobes", 0.004, 1, 1, "BlueSlime");

    [Fact]
    public void Drop_EarthStaff_MatchesOwner() =>
        AssertDropRow("EarthStaff", 0.0052, 1, 1, "BlueSlime");

    [Fact]
    public void Drop_MindRune_MatchesOwner() =>
        AssertDropRow("MindRune", 0.072, 1, 80, "RainbowSlime");

    [Fact]
    public void Drop_ChaosRune_MatchesOwner() =>
        AssertDropRow("ChaosRune", 0.045, 1, 80, "RainbowSlime");

    [Fact]
    public void Drop_LeatherBody_MatchesOwner() =>
        AssertDropRow("LeatherBody", 0.004, 1, 1, "RedSlime");

    [Fact]
    public void Drop_LeatherChaps_MatchesOwner() =>
        AssertDropRow("LeatherChaps", 0.003, 1, 1, "GolbinScout");

    [Fact]
    public void Drop_LeatherCowl_MatchesOwner() =>
        AssertDropRow("LeatherCowl", 0.003, 1, 1, "EvilPlant");

    [Fact]
    public void Drop_HardLeatherBody_MatchesOwner() =>
        AssertDropRow("HardLeatherBody", 0.004, 1, 1, "BlackSlime");

    [Fact]
    public void Drop_Herring_MatchesOwner() =>
        AssertDropRow("Herring", 0.40, 2, 4, "MangroveStrider");

    [Fact]
    public void AllChances_AboveZeroAndAtMostOne()
    {
        Assert.All(RebalanceTable.Real.Drops, d => Assert.True(d.Chance > 0 && d.Chance <= 1, $"{d}"));
    }

    [Fact]
    public void AllQuantities_MinAtLeastOne_AndNotAboveMax()
    {
        Assert.All(RebalanceTable.Real.Drops, d =>
        {
            Assert.True(d.MinQuantity >= 1, $"{d}");
            Assert.True(d.MinQuantity <= d.MaxQuantity, $"{d}");
        });
    }

    [Fact]
    public void NoEnemyHasTheSameItemTwice()
    {
        IReadOnlyList<RebalanceDrop> drops = RebalanceTable.Real.Drops;
        Assert.Equal(drops.Count, drops.Select(d => (d.Source, d.SourceId, d.ItemId)).Distinct().Count());
    }

    [Fact]
    public void BankMoves_UseExactlyTheEightCombatSkills_ThreePurchasesEach()
    {
        Dictionary<string, int> perSkill = RebalanceTable.Real.BankMoves
            .GroupBy(m => m.CombatSkillId).ToDictionary(g => g.Key, g => g.Count());

        Assert.Equal(CombatSkills.Select(s => P + s).OrderBy(s => s, StringComparer.Ordinal),
            perSkill.Keys.OrderBy(s => s, StringComparer.Ordinal));
        Assert.All(perSkill.Values, n => Assert.Equal(3, n));
        Assert.Equal(24, RebalanceTable.Real.BankMoves.Select(m => m.PurchaseId).Distinct().Count());
    }

    [Theory]
    [InlineData("Woodcutting", "Attack")]
    [InlineData("Firemaking", "Strength")]
    [InlineData("Fishing", "Defence")]
    [InlineData("Cooking", "Hitpoints")]
    [InlineData("Mining", "Ranged")]
    [InlineData("Smithing", "Magic")]
    [InlineData("Crafting", "Prayer")]
    [InlineData("Fletching", "Slayer")]
    public void BankMoves_MapSkillToApprovedCombatSkill(string skill, string combatSkill)
    {
        for (int tier = 1; tier <= 3; tier++)
        {
            RebalanceBankMove move = Assert.Single(RebalanceTable.Real.BankMoves,
                m => m.PurchaseId == $"{P}BankSpace{skill}{tier}");
            Assert.Equal(P + combatSkill, move.CombatSkillId);
        }
    }

    [Fact]
    public void StaticTables_CannotBeChangedByACaller()
    {
        Assert.Throws<NotSupportedException>(() =>
            ((IList<RebalanceDrop>)RebalanceTable.Real.Drops).Add(GoodDrop()));
        Assert.Throws<NotSupportedException>(() =>
            ((IList<RebalanceBankMove>)RebalanceTable.Real.BankMoves).Add(GoodMove()));
    }

    [Fact]
    public void Constructor_CopiesItsInputs()
    {
        var drops = new List<RebalanceDrop> { GoodDrop() };
        var moves = new List<RebalanceBankMove> { GoodMove() };
        var table = new RebalanceTable(drops, moves);

        drops.Add(GoodDrop(item: "MelvorBase:Y"));
        moves.Clear();

        Assert.Single(table.Drops);
        Assert.Single(table.BankMoves);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.1)]
    [InlineData(1.0001)]
    [InlineData(double.NaN)]
    public void Validate_ReportsBadChance(double chance)
    {
        IReadOnlyList<string> problems = ValidateDrops(GoodDrop() with { Chance = chance });
        Assert.Contains(problems, p => p.Contains("chance"));
    }

    [Fact]
    public void Validate_AcceptsChanceOfExactlyOne()
    {
        Assert.Empty(ValidateDrops(GoodDrop() with { Chance = 1.0 }));
    }

    [Fact]
    public void Validate_ReportsReversedQuantityRange()
    {
        IReadOnlyList<string> problems = ValidateDrops(GoodDrop() with { MinQuantity = 3, MaxQuantity = 2 });
        Assert.Contains(problems, p => p.Contains("above max quantity"));
    }

    [Fact]
    public void Validate_ReportsMinBelowOne()
    {
        IReadOnlyList<string> problems = ValidateDrops(GoodDrop() with { MinQuantity = 0 });
        Assert.Contains(problems, p => p.Contains("below 1"));
    }

    [Fact]
    public void Validate_ReportsDuplicateEnemyAndItem()
    {
        IReadOnlyList<string> problems = ValidateDrops(GoodDrop(), GoodDrop() with { Chance = 0.1 });
        Assert.Contains(problems, p => p.Contains("already dropped"));
    }

    [Fact]
    public void Validate_AllowsSameItemOnDifferentEnemies()
    {
        Assert.Empty(ValidateDrops(GoodDrop(enemy: "MelvorBase:A"), GoodDrop(enemy: "MelvorBase:B")));
    }

    [Fact]
    public void Validate_ReportsDuplicatePurchase()
    {
        IReadOnlyList<string> problems = ValidateMoves(GoodMove(), GoodMove() with { CombatSkillId = "MelvorBase:Magic" });
        Assert.Contains(problems, p => p.Contains("already moved"));
    }

    [Fact]
    public void Validate_ReportsEmptyIds()
    {
        Assert.Contains(ValidateDrops(GoodDrop(enemy: "")), p => p.Contains("empty enemy id"));
        Assert.Contains(ValidateDrops(GoodDrop(item: " ")), p => p.Contains("empty item id"));
        Assert.Contains(ValidateMoves(GoodMove(purchase: "")), p => p.Contains("empty purchase id"));
        Assert.Contains(ValidateMoves(GoodMove() with { CombatSkillId = "" }), p => p.Contains("empty combat skill id"));
    }

    [Fact]
    public void Validate_ReportsOneLinePerProblem()
    {
        IReadOnlyList<string> problems = ValidateDrops(new RebalanceDrop("", "", double.NaN, 0, -1));
        Assert.Equal(5, problems.Count);
    }

    static RebalancePool RealPool(string enemy, RebalanceSource source = RebalanceSource.Enemy) =>
        Assert.Single(RebalanceTable.Real.Pools, p => p.Source == source && p.SourceId == P + enemy);

    /// <summary>Asserts the pool's items and weights in table order, and its chance.</summary>
    static void AssertPool(string enemy, double chance, params (string Item, int Weight)[] entries)
    {
        RebalancePool pool = RealPool(enemy);
        Assert.Equal(entries.Select(e => (P + e.Item, e.Weight)), pool.Entries.Select(e => (e.Drop.ItemId, e.Weight)));
        Assert.Equal(chance, pool.Chance, 12);
    }

    [Fact]
    public void Real_Has28Pools_OnePerSource_InOrderOfFirstAppearance_LastTheTwoDungeons()
    {
        IReadOnlyList<RebalancePool> pools = RebalanceTable.Real.Pools;
        Assert.Equal(28, pools.Count);
        Assert.Equal(RebalanceTable.Real.Drops.Select(d => (d.Source, d.SourceId)).Distinct(),
            pools.Select(p => (p.Source, p.SourceId)));
        Assert.Equal((RebalanceSource.Enemy, P + "RedDragon"), (pools[0].Source, pools[0].SourceId));
        Assert.Equal((RebalanceSource.Dungeon, P + "HarvestFarm"), (pools[^2].Source, pools[^2].SourceId));
        Assert.Equal((RebalanceSource.Dungeon, P + "VenomPit"), (pools[^1].Source, pools[^1].SourceId));
    }

    [Fact]
    public void Real_Pools_HoldEveryDropOnce_InItsSourcesPool()
    {
        IReadOnlyList<RebalancePool> pools = RebalanceTable.Real.Pools;
        Assert.Equal(39, pools.Sum(p => p.Entries.Count));
        Assert.All(RebalanceTable.Real.Drops, d =>
        {
            RebalancePool pool = Assert.Single(pools, p => p.Entries.Any(e => ReferenceEquals(e.Drop, d)));
            Assert.Equal((d.Source, d.SourceId), (pool.Source, pool.SourceId));
            Assert.Single(pool.Entries, e => ReferenceEquals(e.Drop, d));
        });
    }

    [Fact]
    public void Real_Pools_AreTheSameInstancesOnEveryRead()
    {
        Assert.Same(RebalanceTable.Real.Pools, RebalanceTable.Real.Pools);
        Assert.Same(RebalanceTable.Real.Pools[0], RebalanceTable.Real.Pools[0]);
    }

    [Fact]
    public void Pool_MindGolbin() =>
        AssertPool("MindGolbin", 0.011, ("AirWand", 8000), ("BasicWizardBottoms", 3000));

    [Fact]
    public void Pool_RedDragon() =>
        AssertPool("RedDragon", 0.282, ("RedDragonhideLeather", 82000), ("DragonLanternLit", 200000));

    [Fact]
    public void Pool_BlueSlime() =>
        AssertPool("BlueSlime", 0.0092, ("AdeptWizardRobes", 4000), ("EarthStaff", 5200));

    [Fact]
    public void Pool_MurkwoodTrapper() =>
        AssertPool("MurkwoodTrapper", 0.1553, ("ReinforcedString", 100000), ("SteelGloves", 55300));

    [Fact]
    public void Pool_GreenSlime_HasOneEntry() =>
        AssertPool("GreenSlime", 0.014, ("IronShield", 14000));

    [Fact]
    public void Real_Pools_EveryItemKeepsExactlyItsChance()
    {
        Assert.All(RebalanceTable.Real.Pools, pool =>
        {
            int total = pool.Entries.Sum(e => e.Weight);
            Assert.All(pool.Entries, e =>
            {
                Assert.Equal(e.Drop.Chance, pool.Chance * e.Weight / total, 1e-12);
                Assert.Equal(e.Drop.Chance, e.Weight / (double)RebalanceTable.WeightScale, 1e-12);
            });
        });
    }

    [Fact]
    public void PoolChance_OfASubset_IsTheSumOfItsWeights()
    {
        RebalancePool pool = RealPool("RedDragon");
        Assert.Equal(0.2, RebalanceTable.PoolChance(pool.Entries.Skip(1)), 12);
        Assert.Equal(0.0, RebalanceTable.PoolChance(Array.Empty<RebalancePoolEntry>()));
    }

    [Fact]
    public void Validate_ReportsAnEnemyWhoseDropsAddUpToMoreThan100Percent()
    {
        IReadOnlyList<string> problems = ValidateDrops(
            GoodDrop() with { Chance = 0.6 }, GoodDrop(item: "MelvorBase:Y") with { Chance = 0.5 });
        string problem = Assert.Single(problems);
        Assert.Contains("MelvorBase:A", problem);
        Assert.Contains("100%", problem);
    }

    [Fact]
    public void Validate_AcceptsAnEnemyWhoseDropsAddUpToExactly100Percent()
    {
        Assert.Empty(ValidateDrops(GoodDrop(), GoodDrop(item: "MelvorBase:Y")));
    }

    [Fact]
    public void Validate_ReportsAChanceWithMoreThanSixDecimals()
    {
        string problem = Assert.Single(ValidateDrops(GoodDrop() with { Chance = 0.0000001 }));
        Assert.Contains("six decimals", problem);
    }

    [Theory]
    [InlineData(0.000001)]
    [InlineData(0.0553)]
    [InlineData(0.082)]
    public void Validate_AcceptsAChanceOfWholeMillionths(double chance)
    {
        Assert.Empty(ValidateDrops(GoodDrop() with { Chance = chance }));
    }

    [Fact]
    public void Constructor_AndPools_DoNotThrowOnBadRows()
    {
        var table = new RebalanceTable(
            new[]
            {
                new RebalanceDrop("MelvorBase:A", "MelvorBase:X", double.NaN, 1, 1),
                new RebalanceDrop("MelvorBase:A", "MelvorBase:Y", 2, 1, 1),
                new RebalanceDrop("MelvorBase:B", "MelvorBase:X", 0, 1, 1),
                new RebalanceDrop("", "", 0.5, 1, 1),
                new RebalanceDrop(null!, null!, 0.5, 1, 1),
            },
            Array.Empty<RebalanceBankMove>());

        IReadOnlyList<RebalancePool> pools = table.Pools;
        Assert.Equal(5, pools.Sum(p => p.Entries.Count));
        Assert.All(pools.SelectMany(p => p.Entries).Take(3), e => Assert.Equal(0, e.Weight));
        Assert.NotEmpty(table.Validate());
    }

    static RebalanceDrop GoodDungeonDrop(string dungeon = "MelvorBase:A", string item = "MelvorBase:X") =>
        new(dungeon, item, 0.5, 1, 2, RebalanceSource.Dungeon);

    [Fact]
    public void Drop_FiveArguments_IsAnEnemyDrop()
    {
        Assert.Equal(RebalanceSource.Enemy, new RebalanceDrop("MelvorBase:A", "MelvorBase:X", 0.5, 1, 1).Source);
    }

    [Theory]
    [InlineData("AdeptWizardHat", 0.125)]
    [InlineData("AdeptWizardBoots", 0.075)]
    [InlineData("AdeptWizardBottoms", 0.05)]
    [InlineData("AdeptWizardRobes", 0.035)]
    public void DungeonDrop_HarvestFarm_MatchesOwner(string item, double chance) =>
        AssertDungeonDropRow(item, chance, 1, 1, "HarvestFarm");

    [Fact]
    public void Pool_HarvestFarm_FourPiecesWeightedByTheOwnersChances()
    {
        RebalancePool pool = RealPool("HarvestFarm", RebalanceSource.Dungeon);
        Assert.Equal(
            new[] { "AdeptWizardHat", "AdeptWizardBoots", "AdeptWizardBottoms", "AdeptWizardRobes" }.Select(i => P + i),
            pool.Entries.Select(e => e.Drop.ItemId));
        Assert.Equal(new[] { 125000, 75000, 50000, 35000 }, pool.Entries.Select(e => e.Weight));
        Assert.All(pool.Entries, e =>
        {
            Assert.Equal(RebalanceSource.Dungeon, e.Drop.Source);
            Assert.Equal(1, e.Drop.MinQuantity);
            Assert.Equal(1, e.Drop.MaxQuantity);
        });
        Assert.Equal(0.285, pool.Chance, 12);
    }

    [Theory]
    [InlineData("ChainmailCowl", 0.10)]
    [InlineData("ChainmailShield", 0.075)]
    [InlineData("ChainmailChaps", 0.05)]
    public void DungeonDrop_VenomPit_MatchesOwner(string item, double chance) =>
        AssertDungeonDropRow(item, chance, 1, 1, "VenomPit");

    [Fact]
    public void Pool_VenomPit_IsTheLastPool_ThreePiecesWeightedByTheOwnersChances()
    {
        RebalancePool pool = RealPool("VenomPit", RebalanceSource.Dungeon);
        Assert.Same(RebalanceTable.Real.Pools[^1], pool);
        Assert.Equal(
            new[] { "ChainmailCowl", "ChainmailShield", "ChainmailChaps" }.Select(i => P + i),
            pool.Entries.Select(e => e.Drop.ItemId));
        Assert.Equal(new[] { 100000, 75000, 50000 }, pool.Entries.Select(e => e.Weight));
        Assert.All(pool.Entries, e =>
        {
            Assert.Equal(RebalanceSource.Dungeon, e.Drop.Source);
            Assert.Equal(1, e.Drop.MinQuantity);
            Assert.Equal(1, e.Drop.MaxQuantity);
        });
        Assert.Equal(0.225, pool.Chance, 12);
    }

    [Fact]
    public void Validate_AllowsTheSameIdAndItemOnAnEnemyAndADungeon_AsTwoPools()
    {
        var table = new RebalanceTable(
            new[] { GoodDrop() with { Chance = 0.6 }, GoodDungeonDrop() with { Chance = 0.6 } },
            Array.Empty<RebalanceBankMove>());
        Assert.Empty(table.Validate());
        Assert.Equal(2, table.Pools.Count);
        Assert.Equal(new[] { RebalanceSource.Enemy, RebalanceSource.Dungeon }, table.Pools.Select(p => p.Source));
    }

    [Fact]
    public void Validate_ReportsDuplicateDungeonAndItem()
    {
        string problem = Assert.Single(ValidateDrops(GoodDungeonDrop(), GoodDungeonDrop() with { Chance = 0.1 }));
        Assert.Contains("already dropped by this dungeon", problem);
    }

    [Fact]
    public void Validate_ReportsADungeonWhoseDropsAddUpToMoreThan100Percent()
    {
        string problem = Assert.Single(ValidateDrops(
            GoodDungeonDrop() with { Chance = 0.6 }, GoodDungeonDrop(item: "MelvorBase:Y") with { Chance = 0.5 }));
        Assert.Contains("dungeon", problem);
        Assert.Contains("MelvorBase:A", problem);
        Assert.Contains("100%", problem);
    }

    [Fact]
    public void Validate_ReportsAnEmptyDungeonId()
    {
        Assert.Contains(ValidateDrops(GoodDungeonDrop(dungeon: "")), p => p.Contains("empty dungeon id"));
    }
}
