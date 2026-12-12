using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2.Components.CombatAreas;
using GamesByMalcs.Melvor2.Components.Equipment;
using GamesByMalcs.Melvor2.Components.ItemUpgrading;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Data.Recipes;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Bank;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Settings;
using Godot;

namespace CombatOnlyGameModes.Ui;

// The right half of the item browser: one item, where it comes from and, for an upgrade, where its ingredients come from.
public sealed partial class ItemBrowser
{
    /// <summary>How many sources of an upgrade's ingredient are shown before a link to the ingredient itself.</summary>
    const int IngredientSources = 3;

    void ClearDetail()
    {
        foreach (Node old in _detail.GetChildren())
        {
            _detail.RemoveChild(old);
            old.QueueFree();
        }
    }

    /// <summary>Shows the selected item. One that cannot be shown costs its own page, not the browser.</summary>
    void ShowDetail()
    {
        _back.Disabled = _history.Count == 0;
        ClearDetail();
        if (_data == null) return;
        try { FillDetail(); }
        catch (Exception e)
        {
            _services.Log($"Item browser: {_selected?.Item.Id} could not be shown (game was updated?): {e}");
            ClearDetail();
            _detail.AddChild(Text("This item could not be shown, see MelvorModLoader.log.", Red));
        }
    }

    void FillDetail()
    {
        if (_selected is not { } item)
        {
            _detail.AddChild(Text("No item matches.", Muted));
            return;
        }

        bool obtainable = _data!.Obtainable(item, WithRebalance);
        _detail.AddChild(WithPicture(item.Item.Icon, 64, Head(item, obtainable)));
        AddStats(item);
        _detail.AddChild(new HSeparator());

        IReadOnlyList<ItemSource> sources = _data.Sources(item, WithRebalance, alsoBlocked: ShowUnobtainable || !obtainable);
        foreach (ItemSource source in sources) _detail.AddChild(SourceCard(source, wanted: 1));
        if (sources.Count == 0) _detail.AddChild(Text("No enemy, dungeon, chest, shop purchase, quest or upgrade gives this item.", Muted));

        Contents(item);
        Links("Needed to upgrade", item.UsedFor);
    }

    VBoxContainer Head(BrowserItem item, bool obtainable)
    {
        VBoxContainer head = Column(2);
        head.AddChild(Text(item.Name, Gold, 20));
        head.AddChild(Text($"{item.Category.Label()}  -  {Number(InBank(item))} in the bank", Muted));
        if (item.Item.Capabilities.TryGet(out EquipmentCapability? equipment) && equipment.Requirements is { Conditions.Count: > 0 } needs)
            head.AddChild(Text("To equip: " + ItemBrowserNeeds.Describe(needs, onlyUnmet: false), needs.AreMet ? Muted : Red));

        if (!obtainable)
        {
            head.AddChild(Text(!WithRebalance && _data!.Obtainable(item, rebalance: true)
                ? "Only obtainable with the Rebalance drops." : "Not obtainable by combat alone.", Red));
            string makers = string.Join(", ", _data!.NonCombatMakers(item));
            if (makers != "") head.AddChild(Text("Comes from: " + makers, Muted));
        }
        else if (WithRebalance && !_data!.Obtainable(item, rebalance: false))
            head.AddChild(Text("Obtainable thanks to the Rebalance drops.", Green));
        return head;
    }

    /// <param name="wanted">How many of the item are needed: the card says how many kills that takes on average.</param>
    Control SourceCard(ItemSource source, int wanted)
    {
        VBoxContainer lines = Column(2);
        (string title, string per, string many, Texture2D? picture) = source.Kind switch
        {
            SourceKind.Enemy => ($"{source.Enemy!.DisplayName.Text} ({string.Join(", ", ShownAreas(source).Select(a => a.DisplayName.Text))})", "per kill", "kills", Picture(source.Enemy)),
            SourceKind.Dungeon => (source.Areas[0].DisplayName.Text + " (dungeon reward)", "per completion", "completions", Picture((Dungeon)source.Areas[0])),
            SourceKind.Chest => (source.Chest!.Name, "per opening", "openings", source.Chest.Item.Icon),
            SourceKind.Upgrade => ("Upgrade", "", "", null),
            SourceKind.Shop => ("Shop: " + source.Purchase!.DisplayName.Text, "", "", null),
            SourceKind.Quest => ("Quest: " + source.Quest!.DisplayName.Text, "", "", null),
            _ => ("Starting items of the combat-only modes", "", "", (Texture2D?)null),
        };
        if (source.Chest != null) lines.AddChild(Link(source.Chest, source.Chest.Name));
        else lines.AddChild(Text(title, size: 16));

        IReadOnlyList<string> missing = _data!.Result(WithRebalance).Missing(source.Need);
        if (missing.Count > 0) lines.AddChild(Text("Out of reach, needs: " + string.Join(", ", missing), Red));

        foreach (ItemRoll roll in ItemBrowserData.Rolls(source, WithRebalance))
            if (per != "")
                lines.AddChild(Text($"{Percent(roll.Chance)} {per}, {Quantity(roll)}{(roll.FromRebalance ? "  (Rebalance)" : "")}", Gold));
            else if (roll.Max > 1 || source.Kind != SourceKind.Upgrade)
                lines.AddChild(Text($"Gives {Quantity(roll)}", Gold));
        double expected = ItemBrowserData.Expected(source, WithRebalance);
        if (per != "" && expected > 0 && (wanted > 1 || expected < 1))
            lines.AddChild(Text($"About {Number((long)Math.Ceiling(wanted / expected - 1e-9))} {many} for {Number(wanted)}", Muted));

        switch (source.Kind)
        {
            case SourceKind.Enemy: EnemyLines(lines, source); break;
            case SourceKind.Dungeon: DungeonLines(lines, (Dungeon)source.Areas[0]); break;
            case SourceKind.Chest: ChestLines(lines, source.Chest!); break;
            case SourceKind.Upgrade: UpgradeLines(lines, source.Upgrade!); break;
            case SourceKind.Shop:
                lines.AddChild(Text("Costs " + Price(source.Purchase!.Costs)));
                if (source.Purchase.DefaultBuyLimit > 0) lines.AddChild(Text($"Can be bought {Number(source.Purchase.DefaultBuyLimit)} times", Muted));
                break;
        }
        return Card(picture == null ? lines : WithPicture(picture, 64, lines));
    }

    void EnemyLines(VBoxContainer lines, ItemSource source)
    {
        Enemy enemy = source.Enemy!;
        lines.AddChild(Text($"Combat level {Number(enemy.CombatLevel)}  -  {Number(enemy.BaseMaxHitpoints)} HP  -  "
            + string.Join(", ", enemy.AvailableStyles.Select(s => s.DisplayName.Text))));
        // the areas are in the title; a line of their own only for what can keep the character from fighting there
        IReadOnlyList<BaseCombatArea> areas = ShownAreas(source);
        foreach (BaseCombatArea area in areas)
        {
            string obstacles = string.Join(", ", Obstacles(area));
            if (obstacles != "") lines.AddChild(Text((areas.Count > 1 ? area.DisplayName.Text + ": " : "") + obstacles, Muted));
        }
        foreach (var (style, ratings) in ItemBrowserData.Evasion(_session!.Combat, enemy))
            lines.AddChild(Text($"Evasion, {style.DisplayName.Text}:  "
                + string.Join("   ", ratings.Select(r => $"{r.Stance.DisplayName.Text} {Number(r.Rating)}")), Muted));
    }

    /// <summary>Only the areas that can be entered, unless there are none or everything is asked for.</summary>
    IReadOnlyList<BaseCombatArea> ShownAreas(ItemSource source)
    {
        BaseCombatArea[] open = source.Areas.Where(a => _data!.Open(a, WithRebalance)).ToArray();
        return open.Length == 0 || ShowUnobtainable ? source.Areas : open;
    }

    static void DungeonLines(VBoxContainer lines, Dungeon dungeon)
    {
        lines.AddChild(Text(AreaFacts(dungeon), Muted));
        Enemy[] enemies = dungeon.Enemies.SelectMany(w => w.Enemies.Items).Select(e => e.Enemy).Distinct().ToArray();
        if (enemies.Length == 0) return;
        lines.AddChild(Text($"{Number(dungeon.EnemyCount)} enemies, {Number((long)ItemBrowserData.Hitpoints(dungeon))} HP in all, up to combat level "
            + Number(enemies.Max(e => e.CombatLevel))));
        lines.AddChild(Text(string.Join(", ", enemies.Select(e =>
            $"{e.DisplayName.Text} ({Number(e.CombatLevel)}, {string.Join("/", e.AvailableStyles.Select(s => s.DisplayName.Text))})")), Muted));
    }

    /// <summary>Where the chest itself comes from, one line per source.</summary>
    void ChestLines(VBoxContainer lines, BrowserItem chest)
    {
        foreach (ItemSource source in _data!.Sources(chest, WithRebalance, alsoBlocked: false).Take(IngredientSources))
        {
            string? from = source.Kind switch
            {
                SourceKind.Enemy => $"{source.Enemy!.DisplayName.Text}, combat level {Number(source.Enemy.CombatLevel)}, {Number(source.Enemy.BaseMaxHitpoints)} HP",
                SourceKind.Dungeon => $"{source.Areas[0].DisplayName.Text} (dungeon reward), {AreaFacts(source.Areas[0])}",
                SourceKind.Chest => source.Chest!.Name,
                SourceKind.Shop => "the shop",
                SourceKind.Quest => source.Quest!.DisplayName.Text,
                _ => null,
            };
            if (from != null)
                lines.AddChild(Text($"From {from}: {string.Join(", ", ItemBrowserData.Rolls(source, WithRebalance).Select(r => $"{Percent(r.Chance)}, {Quantity(r)}"))}", Muted));
        }
    }

    /// <summary>The upgrade's ingredients, each with what the bank holds and its best sources.</summary>
    void UpgradeLines(VBoxContainer lines, ItemUpgrade upgrade)
    {
        if (upgrade.Costs.Currencies.Count > 0)
            lines.AddChild(Text("Costs " + string.Join(", ", upgrade.Costs.Currencies.Select(c => $"{Number(c.Quantity)} {c.Currency.DisplayName.Text}"))));
        foreach (ItemQuantity cost in upgrade.Costs.Items)
        {
            BrowserItem ingredient = _data!.Find(cost.Item);
            int have = InBank(ingredient);
            VBoxContainer head = Column(0);
            head.AddChild(Link(ingredient, $"{Number(cost.Quantity)} x {ingredient.Name}"));
            head.AddChild(Text($"{Number(have)} in the bank", have >= cost.Quantity ? Green : Muted));
            lines.AddChild(new HSeparator());
            lines.AddChild(WithPicture(ingredient.Item.Icon, 40, head));

            if (!_data.Obtainable(ingredient, WithRebalance))
            {
                string makers = string.Join(", ", _data.NonCombatMakers(ingredient));
                lines.AddChild(Text("Not obtainable by combat alone." + (makers == "" ? "" : $" Comes from: {makers}"), Red));
                continue;
            }
            IReadOnlyList<ItemSource> sources = _data.Sources(ingredient, WithRebalance, alsoBlocked: false);
            foreach (ItemSource source in sources.Take(IngredientSources))
                // an ingredient that is an upgrade itself is not unfolded here, so a circle in the data cannot run on
                lines.AddChild(source.Kind == SourceKind.Upgrade
                    ? Link(ingredient, "Made by an upgrade: show its ingredients")
                    : SourceCard(source, cost.Quantity));
            if (sources.Count > IngredientSources)
                lines.AddChild(Link(ingredient, $"{sources.Count - IngredientSources} more sources of {ingredient.Name}"));
        }
    }

    /// <summary>What a chest gives, most likely first: picture, link, quantity and chance per opening.</summary>
    void Contents(BrowserItem chest)
    {
        if (chest.Contents.Count == 0) return;
        _detail.AddChild(Text("Contains", Gold));
        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 8);
        grid.AddThemeConstantOverride("v_separation", 8);
        foreach ((BrowserItem item, ItemSource source) in chest.Contents.OrderByDescending(c => c.Source.Rolls.Sum(r => r.Chance)).ThenBy(c => c.Item.Name))
        {
            VBoxContainer lines = Column(2);
            lines.AddChild(Link(item, item.Name));
            foreach (ItemRoll roll in source.Rolls) lines.AddChild(Text($"{Quantity(roll)}  -  {Percent(roll.Chance)}", Gold));
            grid.AddChild(Card(WithPicture(item.Item.Icon, 48, lines)));
        }
        _detail.AddChild(grid);
    }

    void Links(string title, IReadOnlyList<BrowserItem> items)
    {
        BrowserItem[] shown = items.Where(i => ShowUnobtainable || _data!.Obtainable(i, WithRebalance)).ToArray();
        if (shown.Length == 0) return;
        _detail.AddChild(Text(title, Gold));
        var row = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        foreach (BrowserItem item in shown) row.AddChild(Link(item, item.Name));
        _detail.AddChild(row);
    }

    static string AreaFacts(BaseCombatArea area) => string.Join(", ", Obstacles(area).Prepend(area.Difficulty.DisplayName.Text));

    /// <summary>The area's darkness and, when the open character cannot enter yet, what is missing today.</summary>
    static IEnumerable<string> Obstacles(BaseCombatArea area)
    {
        if (area.Darkness > 0) yield return $"darkness {area.Darkness}";
        ConditionGroup? unlock = area.UnlockRequirements;
        if (unlock is { AreMet: false })
            yield return "not unlocked yet: " + ItemBrowserNeeds.Describe(unlock, onlyUnmet: true);
    }

    int InBank(BrowserItem item) =>
        _session!.Game.Entities.TryGetObjectById("MelvorBase:Bank", out GameEntity? entity) && entity is BankEntity bank
            ? bank.Inventory.GetQuantity(item.Item) : 0;

    static string Price(RecipeIngredients costs)
    {
        string[] parts = costs.Currencies.Select(c => $"{Number(c.Quantity)} {c.Currency.DisplayName.Text}")
            .Concat(costs.Items.Select(i => $"{Number(i.Quantity)} x {i.Item.DisplayName.GetPluralText(i.Quantity)}")).ToArray();
        return parts.Length == 0 ? "nothing" : string.Join(", ", parts);
    }

    /// <summary>The enemy's picture, or the game's stand-in for a spider in its Arachnophobia Mode (SettingsIcon.cs:49, 94-104).</summary>
    static Texture2D? Picture(Enemy enemy)
    {
        const string standIn = "res://Assets/huhh.png";
        if (!enemy.IsScarySpider || !LocalSettingsManager.Settings.Interface.ArachnophobiaMode) return enemy.Sprite;
        return ResourceLoader.Exists(standIn) ? GD.Load<Texture2D>(standIn) : null;
    }

    /// <summary>The dungeon's last enemy: in 0.11.8-alpha.1 the dungeons themselves only have a "missing artwork" picture.</summary>
    static Texture2D? Picture(Dungeon dungeon) =>
        dungeon.Enemies.LastOrDefault()?.Enemies.Items.FirstOrDefault()?.Enemy is { } boss ? Picture(boss) : dungeon.Icon;

    // ---------------------------------------------------------------- small parts

    static string Number(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    static string Percent(double chance) =>
        (chance * 100).ToString(chance >= 0.01 ? "0.##" : "0.####", CultureInfo.CurrentCulture) + "%";

    static string Quantity(ItemRoll roll) =>
        "x" + (roll.Min == roll.Max ? Number(roll.Min) : $"{Number(roll.Min)} to {Number(roll.Max)}");

    /// <summary>A button that opens another item. Deferred: following it frees the button itself.</summary>
    Button Link(BrowserItem item, string text)
    {
        var button = new Button { Text = text, SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin };
        button.Pressed += () => Callable.From(() => Guarded(() =>
        {
            if (_data != null) Follow(item);   // null: the character was closed in the meantime
        })).CallDeferred();
        return button;
    }

    static PanelContainer Card(Control content)
    {
        var card = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var box = new StyleBoxFlat { BgColor = new Color(1, 1, 1, 0.05f) };
        box.SetCornerRadiusAll(6);
        box.SetContentMarginAll(10);
        card.AddThemeStyleboxOverride("panel", box);
        card.AddChild(content);
        return card;
    }

    static VBoxContainer Column(int separation)
    {
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", separation);
        return column;
    }

    static Label Text(string text, Color? color = null, int size = 0, bool wrap = true)
    {
        var label = new Label { Text = text };
        if (wrap)
        {
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        }
        if (color is { } c) label.AddThemeColorOverride("font_color", c);
        if (size > 0) label.AddThemeFontSizeOverride("font_size", size);
        return label;
    }

    static HBoxContainer WithPicture(Texture2D? picture, float size, Control content)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        row.AddChild(new TextureRect
        {
            Texture = picture,
            CustomMinimumSize = new Vector2(size, size),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = Control.SizeFlags.ShrinkBegin,
            TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps,
        });
        content.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(content);
        return row;
    }
}
