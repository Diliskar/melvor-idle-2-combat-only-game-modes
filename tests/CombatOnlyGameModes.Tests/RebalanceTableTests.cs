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
        new(purchase, "MelvorBase:Attack", null);

    static IReadOnlyList<string> ValidateDrops(params RebalanceDrop[] drops) =>
        new RebalanceTable(drops, Array.Empty<RebalanceBankMove>()).Validate();

    static IReadOnlyList<string> ValidateMoves(params RebalanceBankMove[] moves) =>
        new RebalanceTable(Array.Empty<RebalanceDrop>(), moves).Validate();

    /// <summary>Asserts that exactly these enemies drop the item, each with the owner's chance and range.</summary>
    static void AssertDropRow(string item, double chance, int min, int max, params string[] enemies)
    {
        List<RebalanceDrop> rows = RebalanceTable.Real.Drops.Where(d => d.ItemId == P + item).ToList();

        Assert.Equal(enemies.Select(e => P + e).OrderBy(e => e, StringComparer.Ordinal),
            rows.Select(d => d.EnemyId).OrderBy(e => e, StringComparer.Ordinal));
        Assert.All(rows, d =>
        {
            Assert.Equal(chance, d.Chance);
            Assert.Equal(min, d.MinQuantity);
            Assert.Equal(max, d.MaxQuantity);
        });
    }

    [Fact]
    public void Real_Has16DropsAnd24BankMoves_AndValidatesClean()
    {
        Assert.Equal(16, RebalanceTable.Real.Drops.Count);
        Assert.Equal(24, RebalanceTable.Real.BankMoves.Count);
        Assert.Empty(RebalanceTable.Real.Validate());
    }

    [Fact]
    public void Real_Has14DistinctEnemies()
    {
        Assert.Equal(14, RebalanceTable.Real.Drops.Select(d => d.EnemyId).Distinct().Count());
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AllChances_AboveZeroAndAtMostOne(bool test)
    {
        RebalanceTable table = test ? RebalanceTable.TestAdditions : RebalanceTable.Real;
        Assert.All(table.Drops, d => Assert.True(d.Chance > 0 && d.Chance <= 1, $"{d}"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AllQuantities_MinAtLeastOne_AndNotAboveMax(bool test)
    {
        RebalanceTable table = test ? RebalanceTable.TestAdditions : RebalanceTable.Real;
        Assert.All(table.Drops, d =>
        {
            Assert.True(d.MinQuantity >= 1, $"{d}");
            Assert.True(d.MinQuantity <= d.MaxQuantity, $"{d}");
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoEnemyHasTheSameItemTwice(bool testMode)
    {
        IReadOnlyList<RebalanceDrop> drops = RebalanceTable.Effective(testMode).Drops;
        Assert.Equal(drops.Count, drops.Select(d => (d.EnemyId, d.ItemId)).Distinct().Count());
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
    public void Real_HasNoLevelOverrides()
    {
        Assert.All(RebalanceTable.Real.BankMoves, m => Assert.Null(m.LevelOverride));
    }

    [Fact]
    public void TestAdditions_AreTheTwoGolbinRolls()
    {
        Assert.Equal(
            new[]
            {
                new RebalanceDrop(P + "Golbin", P + "DawnsteelBar", 1.0, 50, 50),
                new RebalanceDrop(P + "Golbin", P + "SteelGloves", 0.5, 1, 1),
            },
            RebalanceTable.TestAdditions.Drops);
    }

    [Fact]
    public void TestAdditions_AreLevel2OnTheEightTier1Purchases()
    {
        IReadOnlyList<RebalanceBankMove> moves = RebalanceTable.TestAdditions.BankMoves;

        Assert.Equal(8, moves.Count);
        Assert.All(moves, m =>
        {
            Assert.Equal(2, m.LevelOverride);
            Assert.EndsWith("1", m.PurchaseId);
            // Same purchase, same combat skill as the real table.
            Assert.Contains(new RebalanceBankMove(m.PurchaseId, m.CombatSkillId, null), RebalanceTable.Real.BankMoves);
        });
        Assert.Empty(RebalanceTable.TestAdditions.Validate());
    }

    [Fact]
    public void Effective_False_IsTheRealTable()
    {
        RebalanceTable t = RebalanceTable.Effective(false);
        Assert.Equal(RebalanceTable.Real.Drops, t.Drops);
        Assert.Equal(RebalanceTable.Real.BankMoves, t.BankMoves);
    }

    [Fact]
    public void Effective_True_Has18Drops_24Moves_Level2OnTier1Only_AndValidatesClean()
    {
        RebalanceTable t = RebalanceTable.Effective(true);

        Assert.Equal(18, t.Drops.Count);
        Assert.Equal(RebalanceTable.Real.Drops.Concat(RebalanceTable.TestAdditions.Drops), t.Drops);
        Assert.Equal(24, t.BankMoves.Count);

        List<RebalanceBankMove> overridden = t.BankMoves.Where(m => m.LevelOverride is not null).ToList();
        Assert.Equal(8, overridden.Count);
        Assert.All(overridden, m =>
        {
            Assert.Equal(2, m.LevelOverride);
            Assert.EndsWith("1", m.PurchaseId);
        });
        // Apart from the level override, the moves are the real ones.
        Assert.Equal(RebalanceTable.Real.BankMoves, t.BankMoves.Select(m => m with { LevelOverride = null }));
        Assert.Empty(t.Validate());
    }

    static RebalanceTable Moves(params RebalanceBankMove[] moves) => new(Array.Empty<RebalanceDrop>(), moves);

    [Fact]
    public void MergeAdditions_ReplacesAKnownPurchaseInPlace()
    {
        RebalanceTable merged = RebalanceTable.MergeAdditions(
            Moves(GoodMove("P:A"), GoodMove("P:B"), GoodMove("P:C")),
            Moves(GoodMove("P:B") with { LevelOverride = 2 }));

        Assert.Equal(new[] { GoodMove("P:A"), GoodMove("P:B") with { LevelOverride = 2 }, GoodMove("P:C") }, merged.BankMoves);
        Assert.Empty(merged.Validate());
    }

    [Fact]
    public void MergeAdditions_AppendsAnUnknownPurchaseAtTheEnd()
    {
        RebalanceTable merged = RebalanceTable.MergeAdditions(
            Moves(GoodMove("P:A"), GoodMove("P:B")),
            Moves(GoodMove("P:Z"), GoodMove("P:A") with { LevelOverride = 5 }));

        Assert.Equal(new[] { GoodMove("P:A") with { LevelOverride = 5 }, GoodMove("P:B"), GoodMove("P:Z") }, merged.BankMoves);
        Assert.Empty(merged.Validate());
    }

    [Fact]
    public void MergeAdditions_PutsAddedDropsAfterTheBaseDrops()
    {
        var baseTable = new RebalanceTable(new[] { GoodDrop(item: "P:X") }, Array.Empty<RebalanceBankMove>());
        var additions = new RebalanceTable(new[] { GoodDrop(item: "P:Y") }, Array.Empty<RebalanceBankMove>());

        Assert.Equal(new[] { GoodDrop(item: "P:X"), GoodDrop(item: "P:Y") },
            RebalanceTable.MergeAdditions(baseTable, additions).Drops);
    }

    [Theory]
    [InlineData("P:A")]   // a purchase the base names
    [InlineData("P:Z")]   // a purchase the base does not name
    public void MergeAdditions_KeepsAPurchaseTheAdditionsNameTwice_SoValidateReportsIt(string purchase)
    {
        RebalanceTable merged = RebalanceTable.MergeAdditions(
            Moves(GoodMove("P:A"), GoodMove("P:B")),
            Moves(GoodMove(purchase) with { LevelOverride = 2 }, GoodMove(purchase) with { LevelOverride = 3 }));

        Assert.Equal(2, merged.BankMoves.Count(m => m.PurchaseId == purchase));
        Assert.Contains(merged.Validate(), p => p.Contains("already moved"));
    }

    [Fact]
    public void Effective_True_IsTheRealTableMergedWithTheTestAdditions()
    {
        RebalanceTable merged = RebalanceTable.MergeAdditions(RebalanceTable.Real, RebalanceTable.TestAdditions);
        Assert.Equal(merged.Drops, RebalanceTable.Effective(true).Drops);
        Assert.Equal(merged.BankMoves, RebalanceTable.Effective(true).BankMoves);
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
    public void Validate_ReportsLevelOverrideBelowOne()
    {
        IReadOnlyList<string> problems = ValidateMoves(GoodMove() with { LevelOverride = 0 });
        Assert.Contains(problems, p => p.Contains("level override"));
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
}
