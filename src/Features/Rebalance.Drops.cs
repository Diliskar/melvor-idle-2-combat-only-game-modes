using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.CombatAreas;
using GamesByMalcs.Melvor2.Components.CombatLoot;
using GamesByMalcs.Melvor2.Data.DropTables;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Random;

namespace CombatOnlyGameModes.Features;

/// <summary>
/// The added drops: all added drops of one enemy are one added drop table on it (a <see cref="RebalancePool"/>), rolled
/// with the sum of their chances and then picking one item by weight, so each item keeps exactly its chance per kill,
/// one kill gives at most one of them, and the enemy's own tables are never changed. The loot roll and both drop
/// views loop over every table (decomp GamesByMalcs.Melvor2.Components.CombatLoot\CombatLootComponent.cs:94,
/// Components.CombatAreas\EnemyOptionsPanel.cs:418, Components.CombatLoot\CombatDropsContainer.cs:83); a table rolls
/// its chance, then one item by weight (decomp GamesByMalcs.Melvor2.Data.DropTables\ItemDropTableChance.cs:74-85,
/// GamesByMalcs.Melvor2.Random\WeightedTable.cs:72-79).
/// A dungeon's pool goes the same way on its completion reward, the same drops type, rolled once per completion by
/// the same method (decomp Components.CombatAreas\Dungeon.cs:52 Rewards, Components.CombatLoot\
/// CombatLootComponent.cs:66-70) and shown by the rewards view (Components.CombatLoot\ViewDungeonRewardsModal.cs:45).
/// Enemies give no loot inside a dungeon (Dungeon.cs:30), so the reward is the only place for a dungeon drop.
/// </summary>
public sealed partial class Rebalance
{
    // Looked up once per game run; null = the drops sub-step is disabled.
    // decomp GamesByMalcs.Melvor2.Components.CombatLoot\CombatDrops.cs:67 (private List<ItemDropTableChance> _itemTables)
    static PrivateField<CombatDrops, List<ItemDropTableChance>>? s_itemTables;
    static string? s_itemTablesMissing;
    static bool s_dropsLookedUp;

    /// <summary>
    /// The tables this feature added, and for which pool (compared by reference). Keyed weakly by the table object, so the game data of a
    /// closed character is not kept alive; a second Start on the same data finds its own tables and adds nothing.
    /// </summary>
    static readonly ConditionalWeakTable<ItemDropTableChance, RebalancePool> s_addedTables = new();

    /// <summary>True for a table this feature added (the item browser marks its drops).</summary>
    internal static bool IsAddedTable(ItemDropTableChance table) => s_addedTables.TryGetValue(table, out _);

    /// <summary>What one pass of <see cref="AddDrops"/> did to a game's data.</summary>
    sealed class DropsOutcome
    {
        /// <summary>The status line when the whole step was disabled (nothing added); null otherwise.</summary>
        public string? Disabled { get; init; }
        /// <summary>Counted in drops (items), not tables.</summary>
        public int Added { get; set; }
        /// <summary>Counted in drops (items), not tables.</summary>
        public int AlreadyThere { get; set; }
        public List<(string Label, string Reason)> Skipped { get; } = new();
    }

    /// <summary>
    /// The first-frame drops step: adds the drops (or finds them in place) and reports. Drops the early step added to
    /// this same game before the offline progress (<see cref="TakeEarlyAdded"/>) count as added here, not as
    /// already in place, and one line says whether the offline progress at load had them.
    /// </summary>
    void ApplyDrops(GameSession session, IReadOnlyList<RebalancePool> pools)
    {
        DropsOutcome outcome = AddDrops(session.Game, pools, session.Log);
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
    /// Adds one table per pool to <paramref name="game"/>'s data, or finds it already there; never twice. Logs each
    /// skipped drop to <paramref name="log"/> and reports nothing itself. A failing pool skips all its drops; the
    /// callers still catch anything else.
    /// </summary>
    DropsOutcome AddDrops(Game game, IReadOnlyList<RebalancePool> pools, Action<string> log)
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
            log($"{Name}: reading the Enemy and Dungeon registries failed: {e}");
            return new DropsOutcome { Disabled = $"drops DISABLED, could not read the enemies and dungeons to check for shared drops: {e.Message}" };
        }

        var outcome = new DropsOutcome();
        foreach (RebalancePool pool in pools)
        {
            var skipped = new List<(RebalanceDrop Drop, string Reason)>();
            int added = 0, alreadyThere = 0;
            try { AddPool(game, pool, shared, skipped, ref added, ref alreadyThere); }
            catch (Exception e)
            {
                // The table is added last, so a throw means nothing of this pool was added (or counted).
                added = alreadyThere = 0;
                skipped.Clear();
                foreach (RebalancePoolEntry entry in pool.Entries) skipped.Add((entry.Drop, $"failed: {e}"));
            }
            outcome.Added += added;
            outcome.AlreadyThere += alreadyThere;
            foreach ((RebalanceDrop drop, string reason) in skipped)
            {
                string label = $"{drop.SourceId} -> {drop.ItemId}";
                outcome.Skipped.Add((label, reason));
                log($"{Name}: drop {label} skipped: {reason}");
            }
        }
        return outcome;
    }

    /// <summary>
    /// The drops objects that more than one enemy or dungeon of the registries uses, as an enemy's drops or a dungeon's
    /// rewards (the shared placeholder among them, if any two have it). Adding a table to one of them would add it to
    /// every enemy and dungeon that shares it.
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
        // decomp GamesByMalcs.Melvor2.Data\DataManager.cs:202-205; Data\ObjectDatabase.cs:152 (Dungeon has its own
        // registry); Components.CombatAreas\Dungeon.cs:52 (Rewards)
        foreach (Dungeon dungeon in game.Data.GetDataRegistryOutput<Dungeon>().GetAllObjects())
        {
            CombatDrops? rewards = dungeon.Rewards;
            if (rewards is not null && !seen.Add(rewards)) shared.Add(rewards);
        }
        return shared;
    }

    /// <summary>
    /// Adds the pool's table, or finds it already there. Each drop that cannot be added goes to
    /// <paramref name="skipped"/> with its reason; the others are counted in <paramref name="added"/> or
    /// <paramref name="alreadyThere"/>. The game data is changed only by the last step, the add of the table.
    /// </summary>
    static void AddPool(Game game, RebalancePool pool, HashSet<CombatDrops> shared,
        List<(RebalanceDrop Drop, string Reason)> skipped, ref int added, ref int alreadyThere)
    {
        string? reason = SourceDrops(game, pool, shared, out CombatDrops? sourceDrops);
        if (reason is not null)
        {
            foreach (RebalancePoolEntry entry in pool.Entries) skipped.Add((entry.Drop, reason));
            return;
        }

        // An item that is not in the game data is left out; the others keep their own weight, so their chance.
        var resolved = new List<(RebalancePoolEntry Entry, Item Item)>();
        foreach (RebalancePoolEntry entry in pool.Entries)
        {
            // decomp GamesByMalcs.Melvor2.Data\DataManager.cs:197-200
            if (game.Data.TryGetObject<Item>(entry.Drop.ItemId, out Item? item)) resolved.Add((entry, item));
            else skipped.Add((entry.Drop, Missing("item")));
        }
        if (resolved.Count == 0) return;

        // decomp GamesByMalcs.Melvor2.Components.CombatLoot\CombatDrops.cs:67 (_itemTables); :91 the public ItemTables
        // is _itemTables.AsReadOnly(), a live wrapper of the same list, so what is added here is rolled and shown.
        List<ItemDropTableChance> tables = s_itemTables!.Read(sourceDrops!);
        foreach (ItemDropTableChance existing in tables)
        {
            if (s_addedTables.TryGetValue(existing, out RebalancePool? mine) && ReferenceEquals(mine, pool))
            {
                alreadyThere += resolved.Count;
                return;
            }
        }

        // decomp GamesByMalcs.Melvor2.Data.DropTables\WeightedItemDrop.cs:88 (int weight), GamesByMalcs.Melvor2.Random\
        // WeightedTable.cs:23 (rolls prng.Next(TotalWeight), :72-79), GamesByMalcs.Melvor2.Data.DropTables\
        // ItemDropTableChance.cs:102 (public constructors; the chance must be 0..1, :65: RebalanceTable.Validate
        // checked that each chance is in range and that a source's chances add up to at most 100%).
        var items = new List<WeightedItemDrop>();
        foreach ((RebalancePoolEntry entry, Item item) in resolved)
            items.Add(new WeightedItemDrop(entry.Weight, item, entry.Drop.MinQuantity, entry.Drop.MaxQuantity));
        double chance = RebalanceTable.PoolChance(resolved.Select(r => r.Entry));
        var table = new ItemDropTableChance(chance, new WeightedTable<WeightedItemDrop>(items));
        s_addedTables.AddOrUpdate(table, pool);
        tables.Add(table);
        added += resolved.Count;
    }

    /// <summary>
    /// Null when the pool's source exists and has a drops object of its own (<paramref name="sourceDrops"/>: an
    /// enemy's drops or a dungeon's completion rewards); otherwise why none of its drops can be added.
    /// </summary>
    static string? SourceDrops(Game game, RebalancePool pool, HashSet<CombatDrops> shared, out CombatDrops? sourceDrops)
    {
        sourceDrops = null;
        CombatDrops? drops;
        string kind;
        if (pool.Source == RebalanceSource.Dungeon)
        {
            kind = "dungeon";
            // decomp GamesByMalcs.Melvor2.Data\DataManager.cs:197-200; Data\ObjectDatabase.cs:152 (Dungeon registry)
            if (!game.Data.TryGetObject<Dungeon>(pool.SourceId, out Dungeon? dungeon)) return Missing("dungeon");
            // decomp GamesByMalcs.Melvor2.Components.CombatAreas\Dungeon.cs:52
            drops = dungeon.Rewards;
            if (drops is null) return "the dungeon has no rewards object";
        }
        else
        {
            kind = "enemy";
            // decomp GamesByMalcs.Melvor2.Data\DataManager.cs:197-200
            if (!game.Data.TryGetObject<Enemy>(pool.SourceId, out Enemy? enemy)) return Missing("enemy");
            // decomp GamesByMalcs.Melvor2.Entities.Combat\Enemy.cs:171
            drops = enemy.Drops;
            if (drops is null) return "the enemy has no drops object";
        }

        // decomp GamesByMalcs.Melvor2.Components.CombatLoot\CombatDrops.cs:71: one instance shared by every object
        // without drops of its own. Adding to it would add the drop to all of them.
        if (ReferenceEquals(drops, CombatDrops.Placeholder)) return $"the {kind} uses the shared placeholder drops";
        if (shared.Contains(drops)) return $"the {kind} shares its drops object with another enemy or dungeon";
        sourceDrops = drops;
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
