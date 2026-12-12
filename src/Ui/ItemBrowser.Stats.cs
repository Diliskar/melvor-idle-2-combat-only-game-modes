using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GamesByMalcs.Melvor2.Components.CombatEffects;
using GamesByMalcs.Melvor2.Components.CombatFood;
using GamesByMalcs.Melvor2.Components.CombatStats;
using GamesByMalcs.Melvor2.Components.Equipment;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Modifiers;
using GamesByMalcs.Melvor2.ScalingFactors;
using Godot;

namespace CombatOnlyGameModes.Ui;

// What equipping or eating the selected item does, in the game's own words where it has them.
public sealed partial class ItemBrowser
{
    /// <summary>Adds the stats card; nothing for an item without stats. A failure costs the card, not the item's sources.</summary>
    void AddStats(BrowserItem item)
    {
        VBoxContainer lines = Column(2);
        try { StatLines(lines, item); }
        catch (Exception e)
        {
            _services.Log($"Item browser: the stats of {item.Item.Id} could not be read completely (game was updated?): {e}");
            lines.AddChild(Text("Not all stats could be read, see MelvorModLoader.log.", Red));
        }
        if (lines.GetChildCount() == 0)
        {
            lines.Free();
            return;
        }
        _detail.AddChild(Card(lines));
    }

    void StatLines(VBoxContainer lines, BrowserItem item)
    {
        if (item.Item.Capabilities.TryGet(out WeaponCapability? weapon))
        {
            string text = weapon.Type.DisplayName.Text + ", " + string.Join("/", weapon.Type.Stances.Select(s => s.DisplayName.Text));
            if (weapon.Elements.Count > 0) text += "  -  " + string.Join("/", weapon.Elements.Select(e => e.DisplayName.Text));
            if (weapon.RequiredAmmoType is { } ammo) text += "  -  uses " + ammo.DisplayName.Text;
            lines.AddChild(Text(text));
        }
        if (item.Item.Capabilities.TryGet(out EquipmentCapability? equipment))
        {
            if (equipment.AmmoType is { } ammo) lines.AddChild(Text("Ammo type: " + ammo.DisplayName.Text));
            if (equipment.OccupiesSlots is { Count: > 0 } slots)
                lines.AddChild(Text("Also takes the slot: " + string.Join(", ", slots.Select(s => s.FitsType.DisplayName.Text))));
            CombatStatLines(lines, equipment.Stats);
            if (equipment.Bonuses is { } bonuses) ModifierLines(lines, bonuses, "");
            if (equipment.Attacks is { Count: > 0 } attacks)
                lines.AddChild(Text("Special attacks: " + string.Join(", ", attacks.Select(a => $"{a.Attack.DisplayName.Text} ({Percent(a.Chance)})"))));
            if (equipment.ConsumesOn is { Count: > 0 }) lines.AddChild(Text("Is used up in combat", Muted));
            if (_session!.Combat.Equipment.TryGetSetBonusesForItem(item.Item, out List<EquipmentSetBonus>? sets))
                foreach (EquipmentSetBonus set in sets)
                {
                    lines.AddChild(Text($"Set: {set.DisplayName.Text} ({string.Join(", ", set.Items.Select(i => i.DisplayName.GetPluralText(1)))})", Muted));
                    foreach (SetBonusModifiers bonus in set.Bonuses) ModifierLines(lines, bonus.Modifiers, $"{bonus.ItemCount} pieces: ");
                }
        }
        if (item.Item.Capabilities.TryGet(out FoodCapability? food))
        {
            lines.AddChild(Text($"Heals {Number(food.BaseHealing)} HP"));
            if (food.Bonuses is { } bonuses) ModifierLines(lines, bonuses.Modifiers, $"{bonuses.Component.Entity.DisplayName.Text}: ");
        }
    }

    /// <summary>One line per kind of stat ("Melee Defence: Stab +11   Slash +12"), in the game's display order.</summary>
    static void CombatStatLines(VBoxContainer lines, CombatStatValues stats)
    {
        foreach (DamageTypeStatValue power in stats.PowerRatings)
            lines.AddChild(Text($"Power rating: {Number(power.Value)} ({power.DamageType.DisplayName.Text})"));
        foreach (DamageTypeStatValue protection in stats.ProtectionRatings)
            lines.AddChild(Text($"Protection rating: {Number(protection.Value)} ({protection.DamageType.DisplayName.Text})"));
        foreach (IGrouping<CombatStatCategory, CombatStatValue> group in stats.Stats.Where(s => s.Value != 0)
            .OrderBy(s => s.Stat.DisplayPriority).GroupBy(s => s.Stat.Category))
            lines.AddChild(Text(group.Key.DisplayName.Text + ":  " + string.Join("   ", group.Select(StatText))));
    }

    static string StatText(CombatStatValue value)
    {
        string name = (value.Stat.DisplayNameShort ?? value.Stat.DisplayName).Text;
        // the attack interval is in milliseconds (ViewEnemyStatsPanel.SetEnemy divides it by 1000)
        if (value.Stat.Id == "MelvorBase:AttackInterval") return $"{name} {(value.Value / 1000).ToString("0.0#", CultureInfo.CurrentCulture)} s";
        return $"{name} {value.Value.ToString(value.Stat.IsPercent ? "+0.#%;-0.#%" : "+#,0.#;-#,0.#", CultureInfo.CurrentCulture)}";
    }

    /// <summary>
    /// The bonuses, each with its condition and scaling. The game's texts do not say whom a bonus applies to; its own view
    /// puts those on the enemy under a heading of their own (ModifierValuesView.cs:97-193), here they start with "Enemy".
    /// </summary>
    static void ModifierLines(VBoxContainer lines, ModifierValues values, string prefix)
    {
        foreach (IModifierValue value in values.Global.Cast<IModifierValue>().Concat(values.Component))
            lines.AddChild(Text(prefix + Target(value.IsEnemy) + ItemBrowserNeeds.Plain(value.GetDescription(1.0)) + When(value.Condition, value.Scaling), Green));
        foreach (CombatEffectModifierValue value in values.CombatEffect)
            // decomp GamesByMalcs.Melvor2.Components.CombatEffects\CombatEffectModifierValue.cs:86-93
            lines.AddChild(Text(prefix + Target(value.IsEnemy) + ItemBrowserNeeds.Plain(value.Modifier.Trigger.Description + " "
                + value.Modifier.Effect.GetDescription(value.Modifier.AppliesTo, value.Chance)) + When(value.Condition, value.Scaling), Green));
    }

    static string Target(bool enemy) => enemy ? "Enemy: " : "";

    static string When(Condition? condition, ScalingFactor? scaling) =>
        (scaling == null ? "" : " " + ItemBrowserNeeds.Plain(scaling.PerDescription))
        + (condition == null ? "" : $" (if: {ItemBrowserNeeds.Describe(condition)})");
}
