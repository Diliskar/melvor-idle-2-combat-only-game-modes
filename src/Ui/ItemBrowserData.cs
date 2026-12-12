using System;
using System.Collections.Generic;
using System.Linq;
using CombatOnlyGameModes.Core;
using CombatOnlyGameModes.Features;
using GamesByMalcs.Melvor2.Components.CombatAreas;
using GamesByMalcs.Melvor2.Components.CombatFood;
using GamesByMalcs.Melvor2.Components.CombatLoot;
using GamesByMalcs.Melvor2.Components.Equipment;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Components.ItemUpgrading;
using GamesByMalcs.Melvor2.Components.SlayerTasks;
using GamesByMalcs.Melvor2.Components.Toolbelt;
using GamesByMalcs.Melvor2.Data.DropTables;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Quests;
using GamesByMalcs.Melvor2.Entities.Shop;
using GamesByMalcs.Melvor2.Random;

namespace CombatOnlyGameModes.Ui;

/// <summary>In the order the sources of an item are shown; drops and chests are sorted among themselves by yield.</summary>
enum SourceKind { Upgrade, Enemy, Dungeon, Chest, Shop, Quest, StartingKit }

/// <summary>One way an item comes out of a source: the chance per kill, completion or opening, and the quantity.</summary>
sealed record ItemRoll(double Chance, int Min, int Max, bool FromRebalance)
{
    public double Expected => Chance * (Min + Max) / 2.0;
}

sealed class ItemSource
{
    public required SourceKind Kind { get; init; }
    /// <summary>What it takes to use this source at all.</summary>
    public required Need Need { get; init; }
    public List<ItemRoll> Rolls { get; } = new();

    public Enemy? Enemy { get; init; }
    /// <summary>Where the enemy gives loot; for a dungeon's reward, the dungeon.</summary>
    public IReadOnlyList<BaseCombatArea> Areas { get; init; } = [];
    public BrowserItem? Chest { get; init; }
    public ItemUpgrade? Upgrade { get; init; }
    public ShopPurchase? Purchase { get; init; }
    public Quest? Quest { get; init; }
}

sealed class BrowserItem
{
    public required Item Item { get; init; }
    public required string Name { get; init; }
    public required ItemCategory Category { get; init; }
    public List<ItemSource> Sources { get; } = new();
    /// <summary>The upgrades this item is an ingredient of.</summary>
    public List<BrowserItem> UsedFor { get; } = new();
    /// <summary>What opening it gives: each item with its source (this chest), which holds the chances and quantities.</summary>
    public List<(BrowserItem Item, ItemSource Source)> Contents { get; } = new();
}

/// <summary>
/// Every item of the open character's game with all its sources outside the non-combat skills, read through public game
/// members only, and which of them a character that only fights can get, with and without the drops of Rebalance.
/// Nothing is changed. The Rebalance drops come from the mod's own table, so both answers are there whatever the open
/// character's switch says.
/// </summary>
sealed class ItemBrowserData
{
    readonly GameSession _session;
    readonly ItemBrowserNeeds _needs;
    readonly ObtainRules _rules = new();
    readonly Dictionary<Item, BrowserItem> _byItem = new();
    readonly Dictionary<BaseCombatArea, Need> _areaNeeds = new();
    readonly Dictionary<Enemy, List<BaseCombatArea>> _lootAreas = new();
    readonly ObtainResult _with, _without;

    public IReadOnlyList<BrowserItem> Items { get; }
    /// <summary>The open character's game has the Rebalance drops.</summary>
    public bool CharacterHasRebalance { get; private set; }

    public ItemBrowserData(GameSession session)
    {
        _session = session;
        _needs = new ItemBrowserNeeds(session);

        foreach (Item item in session.Game.Data.GetDataRegistryOutput<Item>().GetAllObjects())
            _byItem[item] = new BrowserItem
            {
                Item = item,
                Name = item.DisplayName.GetPluralText(1),
                Category = ItemCategories.Classify(Traits(item)),
            };

        ReadAreas();
        ReadDrops();
        ReadChests();
        ReadUpgrades();
        ReadShop();
        ReadQuests();
        ReadStartingKit();

        foreach (BrowserItem item in _byItem.Values)
            foreach (ItemSource source in item.Sources)
                _rules.Add(ItemBrowserNeeds.Node(item.Item), source.Need, source.Rolls.Count > 0 && source.Rolls.All(r => r.FromRebalance));
        _with = _rules.Solve(withRebalance: true);
        _without = _rules.Solve(withRebalance: false);

        Items = _byItem.Values.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public ObtainResult Result(bool rebalance) => rebalance ? _with : _without;

    public BrowserItem Find(Item item) => _byItem[item];

    public bool Obtainable(BrowserItem item, bool rebalance) => Result(rebalance).Contains(ItemBrowserNeeds.Node(item.Item));

    /// <summary>The area can be entered by a character that only fights (for a dungeon: entered, not necessarily completed).</summary>
    public bool Open(BaseCombatArea area, bool rebalance) => _areaNeeds.TryGetValue(area, out Need? need) && Result(rebalance).Met(need);

    public static IEnumerable<ItemRoll> Rolls(ItemSource source, bool rebalance) => source.Rolls.Where(r => rebalance || !r.FromRebalance);

    public static double Expected(ItemSource source, bool rebalance) => Rolls(source, rebalance).Sum(r => r.Expected);

    /// <summary>
    /// The item's sources, usable ones first, then by kind; enemies, dungeons and chests together, the most items per
    /// enemy HP first.
    /// </summary>
    public IReadOnlyList<ItemSource> Sources(BrowserItem item, bool rebalance, bool alsoBlocked)
    {
        ObtainResult result = Result(rebalance);
        return item.Sources
            .Where(s => Rolls(s, rebalance).Any())
            .Select(s => (Source: s, Usable: result.Met(s.Need)))
            .Where(s => s.Usable || alsoBlocked)
            .OrderByDescending(s => s.Usable)
            .ThenBy(s => s.Source.Kind is SourceKind.Dungeon or SourceKind.Chest ? SourceKind.Enemy : s.Source.Kind)
            .ThenByDescending(s => Yield(s.Source, rebalance, depth: 0))
            .Select(s => s.Source)
            .ToArray();
    }

    /// <summary>Items per enemy HP fought through; 0 for what is not fought for.</summary>
    double Yield(ItemSource source, bool rebalance, int depth)
    {
        double expected = Expected(source, rebalance);
        switch (source.Kind)
        {
            case SourceKind.Enemy: return expected / Math.Max(1, source.Enemy!.BaseMaxHitpoints);
            case SourceKind.Dungeon: return expected / Math.Max(1, Hitpoints((Dungeon)source.Areas[0]));
            case SourceKind.Chest when depth < 3:
                ObtainResult result = Result(rebalance);
                return expected * source.Chest!.Sources.Where(s => result.Met(s.Need))
                    .Select(s => Yield(s, rebalance, depth + 1)).DefaultIfEmpty(0).Max();
            default: return 0;
        }
    }

    /// <summary>The HP of all enemies of one run, on average where a wave is picked at random.</summary>
    public static double Hitpoints(Dungeon dungeon) => dungeon.Enemies.Sum(wave => wave.Enemies.TotalWeight <= 0 ? 0
        : wave.Count * wave.Enemies.Items.Sum(e => (double)e.Weight / wave.Enemies.TotalWeight * e.Enemy.BaseMaxHitpoints));

    /// <summary>The non-combat skills that make or find the item, by the game's own bank tags.</summary>
    public IEnumerable<string> NonCombatMakers(BrowserItem item)
    {
        foreach (ItemBankTag tag in item.Item.BankTags)
            if (tag.IsProduct && _session.NonCombatSkills.Any(s => s.LocalId == tag.BankTag.LocalId))
                yield return tag.BankTag.DisplayName.Text;
    }

    // ---------------------------------------------------------------- reading the game data

    void ReadAreas()
    {
        var enemyAreas = new Dictionary<Enemy, List<BaseCombatArea>>();
        static void Add(Dictionary<Enemy, List<BaseCombatArea>> map, Enemy enemy, BaseCombatArea area)
        {
            if (!map.TryGetValue(enemy, out List<BaseCombatArea>? areas)) map[enemy] = areas = new List<BaseCombatArea>();
            if (!areas.Contains(area)) areas.Add(area);
        }

        // decomp GamesByMalcs.Melvor2.Entities.Combat\CombatEntityConfig.cs:93: the areas the game really uses; the
        // registries also hold unused ones
        foreach (BaseCombatArea area in _session.Combat.Config.Areas)
        {
            _areaNeeds[area] = Need.All(_needs.Group(area.UnlockRequirements, relaxed: true), _needs.Group(area.DisplayRequirements, relaxed: true));
            foreach (Enemy enemy in EnemiesOf(area))
            {
                Add(enemyAreas, enemy, area);
                if (area.EnemiesDropLoot) Add(_lootAreas, enemy, area);   // false for a dungeon (Dungeon.cs:30)
            }
        }
        foreach ((Enemy enemy, List<BaseCombatArea> areas) in enemyAreas)
            _rules.Add(ItemBrowserNeeds.Node(enemy), EnemyNeed(enemy, areas));
        foreach (BaseCombatArea area in _areaNeeds.Keys)
            _rules.Add(ItemBrowserNeeds.Node(area), area is Dungeon dungeon ? DungeonNeed(dungeon) : _areaNeeds[area]);
        foreach (SlayerMaster master in _session.Game.Data.GetDataRegistryOutput<SlayerMaster>().GetAllObjects())
            _rules.Add(ItemBrowserNeeds.Node(master), Need.All(_needs.Group(master.UnlockRequirements, relaxed: true),
                Need.Any(master.Areas.Where(_areaNeeds.ContainsKey).Select(a => _areaNeeds[a]))));
    }

    static IEnumerable<Enemy> EnemiesOf(BaseCombatArea area) => area switch
    {
        Dungeon dungeon => dungeon.Enemies.SelectMany(wave => wave.Enemies.Items).Select(e => e.Enemy).Distinct(),
        CombatArea open => open.Enemies,
        _ => [],
    };

    Need EnemyNeed(Enemy enemy, IEnumerable<BaseCombatArea> areas) => Need.All(
        _needs.Group(enemy.Requirements, relaxed: true), _needs.Group(enemy.DisplayRequirements, relaxed: true),
        Need.Any(areas.Select(a => _areaNeeds[a])));

    /// <summary>The dungeon can be entered and every enemy in it fought.</summary>
    Need DungeonNeed(Dungeon dungeon) => Need.All(EnemiesOf(dungeon)
        .Select(e => Need.Has(ItemBrowserNeeds.Node(e), () => e.DisplayName.Text)).Prepend(_areaNeeds[dungeon]));

    void ReadDrops()
    {
        ILookup<(RebalanceSource, string), RebalanceDrop> added = RebalanceTable.Real.Drops.ToLookup(d => (d.Source, d.SourceId));
        foreach ((Enemy enemy, List<BaseCombatArea> areas) in _lootAreas)
        {
            Need need = EnemyNeed(enemy, areas);
            AddDrops(enemy.Drops, added[(RebalanceSource.Enemy, enemy.Id)],
                () => new ItemSource { Kind = SourceKind.Enemy, Need = need, Enemy = enemy, Areas = areas });
        }
        foreach (Dungeon dungeon in _areaNeeds.Keys.OfType<Dungeon>())
        {
            Need need = DungeonNeed(dungeon);
            AddDrops(dungeon.Rewards, added[(RebalanceSource.Dungeon, dungeon.Id)],
                () => new ItemSource { Kind = SourceKind.Dungeon, Need = need, Areas = [dungeon] });
        }
    }

    /// <summary>
    /// Adds one source per item in <paramref name="drops"/>; each table rolls on its own (CombatLootComponent.cs:94). A
    /// table Rebalance put into the game is passed over: those drops come from the mod's table, also when they are off.
    /// </summary>
    void AddDrops(CombatDrops? drops, IEnumerable<RebalanceDrop> added, Func<ItemSource> newSource)
    {
        var sources = new Dictionary<Item, ItemSource>();
        void Add(Item item, ItemRoll roll)
        {
            if (!sources.TryGetValue(item, out ItemSource? source))
            {
                sources[item] = source = newSource();
                _byItem[item].Sources.Add(source);
            }
            source.Rolls.Add(roll);
        }

        if (drops is not null)
        {
            foreach (ItemQuantityRange drop in drops.FixedItems) Add(drop.Item, new ItemRoll(1, drop.MinQuantity, drop.MaxQuantity, false));
            foreach (ItemDropTableChance table in drops.ItemTables)
            {
                if (Rebalance.IsAddedTable(table)) CharacterHasRebalance = true;
                else
                    foreach ((WeightedItemDrop drop, double share) in Shares(table.Table))
                        Add(drop.Item, new ItemRoll(table.Chance * share, drop.MinQuantity, drop.MaxQuantity, false));
            }
        }
        foreach (RebalanceDrop drop in added)
            if (_session.Game.Data.TryGetObject<Item>(drop.ItemId, out Item? item) && _byItem.ContainsKey(item))
                Add(item, new ItemRoll(drop.Chance, drop.MinQuantity, drop.MaxQuantity, true));
    }

    static IEnumerable<(WeightedItemDrop Drop, double Share)> Shares(IReadOnlyWeightedTable<WeightedItemDrop> table) =>
        table.TotalWeight <= 0 ? [] : table.Items.Select(d => (d, (double)d.Weight / table.TotalWeight));

    void ReadChests()
    {
        foreach (BrowserItem chest in _byItem.Values)
        {
            if (!chest.Item.Capabilities.TryGet(out OpenableCapability? openable)) continue;
            Need need = Need.All(ItemBrowserNeeds.Has(chest.Item), _needs.Group(openable.Requirements, relaxed: false));
            var sources = new Dictionary<Item, ItemSource>();
            void Add(Item item, ItemRoll roll)
            {
                if (!sources.TryGetValue(item, out ItemSource? source))
                {
                    sources[item] = source = new ItemSource { Kind = SourceKind.Chest, Need = need, Chest = chest };
                    _byItem[item].Sources.Add(source);
                    chest.Contents.Add((_byItem[item], source));
                }
                source.Rolls.Add(roll);
            }
            foreach (ItemQuantity always in openable.AlwaysDrops) Add(always.Item, new ItemRoll(1, always.Quantity, always.Quantity, false));
            foreach ((WeightedItemDrop drop, double share) in Shares(openable.DropTable))
                Add(drop.Item, new ItemRoll(share, drop.MinQuantity, drop.MaxQuantity, false));
        }
    }

    void ReadUpgrades()
    {
        foreach (ItemUpgrade upgrade in _session.Game.Data.GetDataRegistryOutput<ItemUpgrade>().GetAllObjects())
        {
            BrowserItem made = _byItem[upgrade.UpgradedItem];
            Fixed(made, upgrade.QuantityPerUpgrade, new ItemSource
            {
                Kind = SourceKind.Upgrade,
                Upgrade = upgrade,
                Need = Need.All(_needs.Group(upgrade.Requirements, relaxed: false), _needs.Group(upgrade.DisplayRequirements, relaxed: false),
                    ItemBrowserNeeds.Costs(upgrade.Costs)),
            });
            foreach (ItemQuantity cost in upgrade.Costs.Items)
                if (!_byItem[cost.Item].UsedFor.Contains(made)) _byItem[cost.Item].UsedFor.Add(made);
        }
    }

    void ReadShop()
    {
        if (!TryGetEntity("MelvorBase:Shop", out ShopEntity? shop)) return;
        foreach (ShopPurchase purchase in shop!.Config.Purchases)
        {
            Need need = Need.All(
                _needs.Group(purchase.Requirements, relaxed: false), _needs.Group(purchase.DisplayRequirements, relaxed: false),
                _needs.Group(purchase.Category.Requirements, relaxed: false), _needs.Group(purchase.Category.DisplayRequirements, relaxed: false),
                ItemBrowserNeeds.Costs(purchase.Costs));
            _rules.Add(ItemBrowserNeeds.Node(purchase), need);
            foreach (ItemQuantity item in purchase.Provides.Items)
                Fixed(_byItem[item.Item], item.Quantity, new ItemSource { Kind = SourceKind.Shop, Need = need, Purchase = purchase });
        }
    }

    void ReadQuests()
    {
        if (!TryGetEntity("MelvorBase:Quests", out QuestsEntity? quests)) return;
        foreach (Quest quest in quests!.Config.Quests)
        {
            Func<string> label = () => quest.DisplayName.Text;
            _rules.Add(ItemBrowserNeeds.Node(quest, 0), _needs.Group(quest.Requirements, relaxed: false));
            for (int i = 0; i < quest.Steps.Count; i++)
                _rules.Add(ItemBrowserNeeds.Node(quest, i + 1),
                    Need.All(quest.Steps[i].TasksInOrder.Select(_needs.Task).Prepend(Need.Has(ItemBrowserNeeds.Node(quest, i), label))));
            Need complete = Need.Has(ItemBrowserNeeds.Node(quest, quest.Steps.Count), label);
            foreach (ItemQuantity item in quest.Rewards.Items)
                Fixed(_byItem[item.Item], item.Quantity, new ItemSource { Kind = SourceKind.Quest, Need = complete, Quest = quest });
        }
    }

    void ReadStartingKit()
    {
        foreach ((string id, int quantity) in StartingItems.Kit)
            if (_session.Game.Data.TryGetObject<Item>(id, out Item? item) && _byItem.TryGetValue(item, out BrowserItem? entry))
                Fixed(entry, quantity, new ItemSource { Kind = SourceKind.StartingKit, Need = Need.None });
    }

    static void Fixed(BrowserItem item, int quantity, ItemSource source)
    {
        source.Rolls.Add(new ItemRoll(1, quantity, quantity, false));
        item.Sources.Add(source);
    }

    bool TryGetEntity<T>(string id, out T? entity) where T : GameEntity
    {
        entity = _session.Game.Entities.TryGetObjectById(id, out GameEntity? found) ? found as T : null;
        if (entity is null) _session.Log($"Item browser: the entity {id} was not found, its items are missing. The game was updated?");
        return entity is not null;
    }

    static ItemTraits Traits(Item item)
    {
        item.Capabilities.TryGet(out EquipmentCapability? equipment);
        item.Capabilities.TryGet(out WeaponCapability? weapon);
        return new ItemTraits
        {
            WeaponStyleId = weapon?.Type.Stances.FirstOrDefault()?.CombatStyle.Id,
            IsEquipment = equipment is not null,
            IsAmmo = equipment?.Type.Id == "MelvorBase:Ammo",
            IsFood = item.Capabilities.Contains<FoodCapability>(),
            IsToolbelt = item.Capabilities.Contains<ToolbeltCapability>(),
            IsOpenable = item.Capabilities.Contains<OpenableCapability>(),
            EquipSkillIds = equipment?.Requirements?.Conditions.OfType<LevelCondition>()
                .Select(l => l.Component?.Entity?.Id).OfType<string>().ToArray() ?? [],
        };
    }

    /// <summary>
    /// The enemy's evasion rating per attack stance, grouped by combat style in the game's own order. Base values: the
    /// enemy's passives are not counted.
    /// </summary>
    public static IEnumerable<(CombatStyle Style, IReadOnlyList<(AttackStance Stance, int Rating)> Ratings)> Evasion(CombatEntity combat, Enemy enemy)
    {
        foreach (IGrouping<CombatStyle, AttackStance> group in combat.Config.AttackStances.GroupBy(s => s.CombatStyle))
        {
            // decomp CombatLevelRatio.cs:79-87 (ComputeLevel), with the enemy's fixed levels; a missing level counts as 1
            double level = group.Key.EvasionLevels.Sum(r => r.Ratio * enemy.Levels.GetValueOrDefault(r.Level, 1));
            yield return (group.Key, group.Select(s => (s, EnemyRatings.Evasion(level, enemy.Stats.GetCombatStatTotal(s.EvasionStat)))).ToArray());
        }
    }
}
