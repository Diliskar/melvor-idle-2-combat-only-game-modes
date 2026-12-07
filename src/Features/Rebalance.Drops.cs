using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.CombatLoot;
using GamesByMalcs.Melvor2.Data.DropTables;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Random;

namespace CombatOnlyGameModes.Features;

/// <summary>
/// The added drops: each one is a separate drop table on the enemy with one item in it, so it is its own roll and the
/// enemy's existing drop chances do not change. The loot roll and both drop views loop over every table
/// (decomp GamesByMalcs.Melvor2.Components.CombatLoot\CombatLootComponent.cs:94,
/// Components.CombatAreas\EnemyOptionsPanel.cs:418, Components.CombatLoot\CombatDropsContainer.cs:83).
/// </summary>
public sealed partial class Rebalance
{
    // Looked up once per game run; null = the drops sub-step is disabled.
    // decomp GamesByMalcs.Melvor2.Components.CombatLoot\CombatDrops.cs:67 (private List<ItemDropTableChance> _itemTables)
    static PrivateField<CombatDrops, List<ItemDropTableChance>>? s_itemTables;
    static string? s_itemTablesMissing;
    static bool s_dropsLookedUp;

    /// <summary>
    /// The tables this feature added, and for which entry. Keyed weakly by the table object, so the game data of a
    /// closed character is not kept alive; a second Start on the same data finds its own tables and adds nothing.
    /// </summary>
    static readonly ConditionalWeakTable<ItemDropTableChance, RebalanceDrop> s_addedTables = new();

    /// <summary>What one pass of <see cref="AddDrops"/> did to a game's data.</summary>
    sealed class DropsOutcome
    {
        /// <summary>The status line when the whole step was disabled (nothing added); null otherwise.</summary>
        public string? Disabled { get; init; }
        public int Added { get; set; }
        public int AlreadyThere { get; set; }
        public List<(string Label, string Reason)> Skipped { get; } = new();
    }

    /// <summary>
    /// The first-frame drops step: adds the drops (or finds them in place) and reports. Drops the early step added to
    /// this same game before the offline progress (<see cref="TakeEarlyAdded"/>) count as added here, not as
    /// already in place, and one line says whether the offline progress at load had them.
    /// </summary>
    void ApplyDrops(GameSession session, IReadOnlyList<RebalanceDrop> drops)
    {
        DropsOutcome outcome = AddDrops(session.Game, drops, session.Log);
        if (outcome.Disabled is not null)
        {
            session.Report(Name, outcome.Disabled);
            return;
        }

        int early = Math.Min(TakeEarlyAdded(session.Game), outcome.AlreadyThere);
        session.Report(Name, Summary(outcome.Added + early, "drops added", outcome.AlreadyThere - early, outcome.Skipped));
        session.Report(Name, early > 0
            ? "drops in place before the offline progress at load"
            : "drops in place from the first frame on, not in the offline progress at load");
    }

    /// <summary>
    /// Adds the drops to <paramref name="game"/>'s data, or finds them already there; never twice. Logs each skipped
    /// drop to <paramref name="log"/> and reports nothing itself. A failing drop becomes a skip; the callers still
    /// catch anything else.
    /// </summary>
    DropsOutcome AddDrops(Game game, IReadOnlyList<RebalanceDrop> drops, Action<string> log)
    {
        if (!s_dropsLookedUp)
        {
            s_itemTables = PrivateField<CombatDrops, List<ItemDropTableChance>>.Find("_itemTables", out s_itemTablesMissing);
            s_dropsLookedUp = true;
        }
        if (s_itemTables is null)
            return new DropsOutcome { Disabled = $"drops DISABLED, game member missing: {s_itemTablesMissing}. {GameUpdated}" };

        HashSet<CombatDrops> shared;
        try { shared = SharedDrops(game); }
        catch (Exception e)   // without the scan a shared drops object could not be told apart: add nothing
        {
            log($"{Name}: reading the Enemy registry failed: {e}");
            return new DropsOutcome { Disabled = $"drops DISABLED, could not read the enemies to check for shared drops: {e.Message}" };
        }

        var outcome = new DropsOutcome();
        int added = 0, alreadyThere = 0;
        foreach (RebalanceDrop drop in drops)
        {
            string label = $"{drop.EnemyId} -> {drop.ItemId}";
            string? reason;
            try { reason = AddDrop(game, drop, shared, ref added, ref alreadyThere); }
            catch (Exception e) { reason = $"failed: {e}"; }
            if (reason is null) continue;
            outcome.Skipped.Add((label, reason));
            log($"{Name}: drop {label} skipped: {reason}");
        }
        outcome.Added = added;
        outcome.AlreadyThere = alreadyThere;
        return outcome;
    }

    /// <summary>
    /// The drops objects that more than one enemy of the registry uses (the shared placeholder among them, if any
    /// enemy has it). Adding a table to one of them would add it to every enemy that shares it.
    /// </summary>
    static HashSet<CombatDrops> SharedDrops(Game game)
    {
        var seen = new HashSet<CombatDrops>(ReferenceEqualityComparer.Instance);
        var shared = new HashSet<CombatDrops>(ReferenceEqualityComparer.Instance);
        // decomp GamesByMalcs.Melvor2.Data\DataManager.cs:202-205; Enemy.cs:171 (Drops)
        foreach (Enemy enemy in game.Data.GetDataRegistryOutput<Enemy>().GetAllObjects())
        {
            CombatDrops? drops = enemy.Drops;
            if (drops is not null && !seen.Add(drops)) shared.Add(drops);
        }
        return shared;
    }

    /// <summary>Null when the drop was added or is already there; otherwise why it was skipped (nothing changed).</summary>
    static string? AddDrop(Game game, RebalanceDrop drop, HashSet<CombatDrops> shared, ref int added, ref int alreadyThere)
    {
        // decomp GamesByMalcs.Melvor2.Data\DataManager.cs:197-200
        if (!game.Data.TryGetObject<Enemy>(drop.EnemyId, out Enemy? enemy)) return Missing("enemy");
        if (!game.Data.TryGetObject<Item>(drop.ItemId, out Item? item)) return Missing("item");

        // decomp GamesByMalcs.Melvor2.Entities.Combat\Enemy.cs:171
        CombatDrops? enemyDrops = enemy.Drops;
        if (enemyDrops is null) return "the enemy has no drops object";
        // decomp GamesByMalcs.Melvor2.Components.CombatLoot\CombatDrops.cs:71: one instance shared by every object
        // without drops of its own. Adding to it would add the drop to all of them.
        if (ReferenceEquals(enemyDrops, CombatDrops.Placeholder)) return "the enemy uses the shared placeholder drops";
        if (shared.Contains(enemyDrops)) return "the enemy shares its drops object with another enemy";

        // decomp GamesByMalcs.Melvor2.Components.CombatLoot\CombatDrops.cs:67 (_itemTables); :91 the public ItemTables
        // is _itemTables.AsReadOnly(), a live wrapper of the same list, so what is added here is rolled and shown.
        List<ItemDropTableChance> tables = s_itemTables!.Read(enemyDrops);
        foreach (ItemDropTableChance existing in tables)
        {
            if (s_addedTables.TryGetValue(existing, out RebalanceDrop? mine) && mine == drop)
            {
                alreadyThere++;
                return null;
            }
        }

        // decomp GamesByMalcs.Melvor2.Data.DropTables\WeightedItemDrop.cs:88, GamesByMalcs.Melvor2.Random\
        // WeightedTable.cs:23, GamesByMalcs.Melvor2.Data.DropTables\ItemDropTableChance.cs:102 (public constructors;
        // the chance must be 0..1, :65, which RebalanceTable.Validate already checked).
        var table = new ItemDropTableChance(drop.Chance,
            new WeightedTable<WeightedItemDrop>([new WeightedItemDrop(1, item, drop.MinQuantity, drop.MaxQuantity)]));
        tables.Add(table);
        s_addedTables.AddOrUpdate(table, drop);
        added++;
        return null;
    }

    /// <summary>
    /// A private instance field of a game type, found by name and checked for its exact type, in the style of
    /// <see cref="ConditionGroupSurgery"/>. Each use names the decompiled file and line it relies on.
    /// </summary>
    sealed class PrivateField<TOwner, TField> where TOwner : class where TField : class
    {
        readonly FieldInfo _field;
        readonly string _member;

        PrivateField(FieldInfo field, string member)
        {
            _field = field;
            _member = member;
        }

        /// <summary>Null when the field is not there or has another type; <paramref name="missing"/> then names it.</summary>
        public static PrivateField<TOwner, TField>? Find(string name, out string? missing)
        {
            string member = $"{typeof(TOwner).Name}.{name}";
            FieldInfo? field = typeof(TOwner).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field is null || field.FieldType != typeof(TField))
            {
                missing = member;
                return null;
            }
            missing = null;
            return new PrivateField<TOwner, TField>(field, member);
        }

        /// <summary>The field's value; a null value throws the same clear error as a missing member.</summary>
        public TField Read(TOwner target) =>
            _field.GetValue(target) as TField
            ?? throw new GameMemberMissingException(_member, "its value is null");
    }
}
