using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using CombatOnlyGameModes.Core;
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

    void ApplyDrops(GameSession session, IReadOnlyList<RebalanceDrop> drops)
    {
        if (!s_dropsLookedUp)
        {
            s_itemTables = PrivateField<CombatDrops, List<ItemDropTableChance>>.Find("_itemTables", out s_itemTablesMissing);
            s_dropsLookedUp = true;
        }
        if (s_itemTables is null)
        {
            session.Report(Name, $"drops DISABLED, game member missing: {s_itemTablesMissing}. {GameUpdated}");
            return;
        }

        HashSet<CombatDrops> shared;
        try { shared = SharedDrops(session); }
        catch (Exception e)   // without the scan a shared drops object could not be told apart: add nothing
        {
            session.Report(Name, $"drops DISABLED, could not read the enemies to check for shared drops: {e.Message}");
            session.Log($"{Name}: reading the Enemy registry failed: {e}");
            return;
        }

        int added = 0, alreadyThere = 0;
        var skipped = new List<(string Label, string Reason)>();
        foreach (RebalanceDrop drop in drops)
        {
            string label = $"{drop.EnemyId} -> {drop.ItemId}";
            string? reason;
            try { reason = AddDrop(session, drop, shared, ref added, ref alreadyThere); }
            catch (Exception e) { reason = $"failed: {e}"; }
            if (reason is null) continue;
            skipped.Add((label, reason));
            session.Log($"{Name}: drop {label} skipped: {reason}");
        }
        session.Report(Name, Summary(added, "drops added", alreadyThere, skipped));
    }

    /// <summary>
    /// The drops objects that more than one enemy of the registry uses (the shared placeholder among them, if any
    /// enemy has it). Adding a table to one of them would add it to every enemy that shares it.
    /// </summary>
    static HashSet<CombatDrops> SharedDrops(GameSession session)
    {
        var seen = new HashSet<CombatDrops>(ReferenceEqualityComparer.Instance);
        var shared = new HashSet<CombatDrops>(ReferenceEqualityComparer.Instance);
        // decomp GamesByMalcs.Melvor2.Data\DataManager.cs:202-205; Enemy.cs:171 (Drops)
        foreach (Enemy enemy in session.Game.Data.GetDataRegistryOutput<Enemy>().GetAllObjects())
        {
            CombatDrops? drops = enemy.Drops;
            if (drops is not null && !seen.Add(drops)) shared.Add(drops);
        }
        return shared;
    }

    /// <summary>Null when the drop was added or is already there; otherwise why it was skipped (nothing changed).</summary>
    string? AddDrop(GameSession session, RebalanceDrop drop, HashSet<CombatDrops> shared, ref int added, ref int alreadyThere)
    {
        // decomp GamesByMalcs.Melvor2.Data\DataManager.cs:197-200
        if (!session.Game.Data.TryGetObject<Enemy>(drop.EnemyId, out Enemy? enemy)) return Missing("enemy");
        if (!session.Game.Data.TryGetObject<Item>(drop.ItemId, out Item? item)) return Missing("item");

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
