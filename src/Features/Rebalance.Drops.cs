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
    static FieldInfo? s_itemTables;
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
            // decomp GamesByMalcs.Melvor2.Components.CombatLoot\CombatDrops.cs:67 (private List<ItemDropTableChance>
            // _itemTables); :91 the public ItemTables is _itemTables.AsReadOnly(), a live wrapper of the same list.
            FieldInfo? field = typeof(CombatDrops).GetField("_itemTables", BindingFlags.Instance | BindingFlags.NonPublic);
            s_itemTables = field is not null && field.FieldType == typeof(List<ItemDropTableChance>) ? field : null;
            s_dropsLookedUp = true;
        }
        if (s_itemTables is null)
        {
            session.Report(Name, "drops DISABLED, game member missing: CombatDrops._itemTables. The game was updated?");
            return;
        }

        int added = 0, alreadyThere = 0;
        var skipped = new List<string>();
        // Which enemy each drops object belongs to in this pass, to never add to an object two enemies share.
        var owners = new Dictionary<CombatDrops, string>(ReferenceEqualityComparer.Instance);
        foreach (RebalanceDrop drop in drops)
        {
            string label = $"{drop.EnemyId} -> {drop.ItemId}";
            string? reason;
            try { reason = AddDrop(session, drop, owners, ref added, ref alreadyThere); }
            catch (Exception e) { reason = $"failed: {e}"; }
            if (reason is null) continue;
            skipped.Add(label);
            session.Log($"{Name}: drop {label} skipped: {reason}");
        }
        session.Report(Name, Summary(added, "drops added", alreadyThere, skipped));
    }

    /// <summary>Null when the drop was added or is already there; otherwise why it was skipped (nothing changed).</summary>
    string? AddDrop(GameSession session, RebalanceDrop drop, Dictionary<CombatDrops, string> owners, ref int added, ref int alreadyThere)
    {
        // decomp GamesByMalcs.Melvor2.Data\DataManager.cs:197-200
        if (!session.Game.Data.TryGetObject<Enemy>(drop.EnemyId, out Enemy? enemy)) return "no such enemy";
        if (!session.Game.Data.TryGetObject<Item>(drop.ItemId, out Item? item)) return "no such item";

        // decomp GamesByMalcs.Melvor2.Entities.Combat\Enemy.cs:171
        CombatDrops? enemyDrops = enemy.Drops;
        if (enemyDrops is null) return "the enemy has no drops object";
        // decomp GamesByMalcs.Melvor2.Components.CombatLoot\CombatDrops.cs:71: one instance shared by every object
        // without drops of its own. Adding to it would add the drop to all of them.
        if (ReferenceEquals(enemyDrops, CombatDrops.Placeholder)) return "the enemy uses the shared placeholder drops";
        if (owners.TryGetValue(enemyDrops, out string? owner) && owner != drop.EnemyId)
            return $"the enemy shares its drops object with {owner}";
        owners[enemyDrops] = drop.EnemyId;

        var tables = (List<ItemDropTableChance>)s_itemTables!.GetValue(enemyDrops)!;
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
}
