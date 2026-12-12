using System;
using CombatOnlyGameModes.Core;
using Xunit;

namespace CombatOnlyGameModes.Tests;

public class ItemCategoryTests
{
    static string[] Ids(params string[] skills) => Array.ConvertAll(skills, s => "MelvorBase:" + s);

    [Theory]
    [InlineData("Melee", ItemCategory.MeleeWeapon)]
    [InlineData("Ranged", ItemCategory.RangedWeapon)]
    [InlineData("Magic", ItemCategory.MagicWeapon)]
    public void A_weapon_goes_by_its_style_not_its_requirements(string style, ItemCategory expected) =>
        Assert.Equal(expected, ItemCategories.Classify(new ItemTraits
        { WeaponStyleId = "MelvorBase:" + style, IsEquipment = true, EquipSkillIds = Ids("Defence") }));

    [Theory]
    [InlineData(ItemCategory.RangedArmour, "Defence", "Ranged")]   // Chainmail Cowl: Ranged 40, Defence 30
    [InlineData(ItemCategory.MagicArmour, "Defence", "Magic")]
    [InlineData(ItemCategory.MeleeArmour, "Defence")]
    [InlineData(ItemCategory.MeleeArmour, "Strength")]
    [InlineData(ItemCategory.OtherEquipment, "Slayer")]
    [InlineData(ItemCategory.OtherEquipment)]
    public void Armour_goes_by_the_level_it_asks_for(ItemCategory expected, params string[] skills) =>
        Assert.Equal(expected, ItemCategories.Classify(new ItemTraits { IsEquipment = true, EquipSkillIds = Ids(skills) }));

    [Fact]
    public void The_other_kinds()
    {
        Assert.Equal(ItemCategory.Ammo, ItemCategories.Classify(new ItemTraits { IsEquipment = true, IsAmmo = true, EquipSkillIds = Ids("Ranged") }));
        Assert.Equal(ItemCategory.Food, ItemCategories.Classify(new ItemTraits { IsFood = true }));
        Assert.Equal(ItemCategory.Toolbelt, ItemCategories.Classify(new ItemTraits { IsToolbelt = true }));
        Assert.Equal(ItemCategory.Chest, ItemCategories.Classify(new ItemTraits { IsOpenable = true }));
        Assert.Equal(ItemCategory.Other, ItemCategories.Classify(new ItemTraits()));
    }

    [Fact]
    public void Every_category_has_its_own_label()
    {
        var labels = Array.ConvertAll(Enum.GetValues<ItemCategory>(), c => c.Label());
        Assert.Equal(labels.Length, new System.Collections.Generic.HashSet<string>(labels).Count);
    }

    [Fact]
    public void Evasion_of_Nightwing_against_stab() => Assert.Equal(13485, EnemyRatings.Evasion(78, 91));   // (78 + 9) * (91 + 64)
}
