using System;
using System.Collections.Generic;

namespace CombatOnlyGameModes.Core;

/// <summary>The item types of the item browser's filter, in the order they are shown.</summary>
public enum ItemCategory
{
    Food,
    MeleeWeapon,
    RangedWeapon,
    MagicWeapon,
    Ammo,
    MeleeArmour,
    RangedArmour,
    MagicArmour,
    /// <summary>Equipment that asks for no combat-style level: most amulets, rings and capes.</summary>
    OtherEquipment,
    Toolbelt,
    Chest,
    Other,
}

/// <summary>What the item browser needs to know about an item to sort it into a category. Ids are the game's ("MelvorBase:Ranged").</summary>
public sealed record ItemTraits
{
    /// <summary>The combat style of the weapon's first stance; null when the item is not a weapon.</summary>
    public string? WeaponStyleId { get; init; }
    public bool IsEquipment { get; init; }
    public bool IsAmmo { get; init; }
    public bool IsFood { get; init; }
    public bool IsToolbelt { get; init; }
    public bool IsOpenable { get; init; }
    /// <summary>The skills whose level is needed to equip the item.</summary>
    public IReadOnlyCollection<string> EquipSkillIds { get; init; } = Array.Empty<string>();
}

public static class ItemCategories
{
    const string P = "MelvorBase:";

    /// <summary>
    /// The game has no "melee armour" label, so armour is sorted by the level it asks for: Ranged, then Magic (both
    /// usually ask for Defence too), then Attack, Strength or Defence.
    /// </summary>
    public static ItemCategory Classify(ItemTraits item)
    {
        switch (item.WeaponStyleId)
        {
            case P + "Melee": return ItemCategory.MeleeWeapon;
            case P + "Ranged": return ItemCategory.RangedWeapon;
            case P + "Magic": return ItemCategory.MagicWeapon;
        }
        if (item.IsAmmo) return ItemCategory.Ammo;
        if (item.IsEquipment)
        {
            if (Needs(item, "Ranged")) return ItemCategory.RangedArmour;
            if (Needs(item, "Magic")) return ItemCategory.MagicArmour;
            if (Needs(item, "Attack") || Needs(item, "Strength") || Needs(item, "Defence")) return ItemCategory.MeleeArmour;
            return ItemCategory.OtherEquipment;
        }
        if (item.IsFood) return ItemCategory.Food;
        if (item.IsToolbelt) return ItemCategory.Toolbelt;
        return item.IsOpenable ? ItemCategory.Chest : ItemCategory.Other;
    }

    static bool Needs(ItemTraits item, string skill)
    {
        foreach (string id in item.EquipSkillIds)
            if (id == P + skill) return true;
        return false;
    }

    public static string Label(this ItemCategory category) => category switch
    {
        ItemCategory.Food => "Food",
        ItemCategory.MeleeWeapon => "Melee weapons",
        ItemCategory.RangedWeapon => "Ranged weapons",
        ItemCategory.MagicWeapon => "Magic weapons",
        ItemCategory.Ammo => "Ammo",
        ItemCategory.MeleeArmour => "Melee armour",
        ItemCategory.RangedArmour => "Ranged armour",
        ItemCategory.MagicArmour => "Magic armour",
        ItemCategory.OtherEquipment => "Equipment for any style",
        ItemCategory.Toolbelt => "Toolbelt",
        ItemCategory.Chest => "Chests",
        _ => "Materials and other",
    };
}

public static class EnemyRatings
{
    /// <summary>An enemy's evasion rating before passives. decomp GamesByMalcs.Melvor2.Components.Characters\CharacterStats.cs:405-411</summary>
    public static int Evasion(double level, double defenceBonus) => (int)Math.Floor((level + 9.0) * (defenceBonus + 64.0));
}
