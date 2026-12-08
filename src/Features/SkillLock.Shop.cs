using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Shop;
using Godot;

namespace CombatOnlyGameModes.Features;

// The shop half of SkillLock: the Shop's categories of non-combat skills are hidden through the game's own display requirements.
public sealed partial class SkillLock
{
    /// <summary>
    /// Gives every shop category of a non-combat skill a display requirement that is never met. The category buttons are
    /// built anew each time the Shop page opens (ShopCategorySelect.cs:142-153, GameView.cs:712-724) and hide themselves
    /// while it is not met (ShopCategoryButton.cs:151-158, 201-204), so a data change holds for the whole session.
    /// Shop requirements are not touched. A category with display requirements of its own is left alone.
    /// </summary>
    string HideShopCategories(GameSession session)
    {
        // ShopCategory.DisplayRequirements has a private setter (ShopCategory.cs:29-30); in 0.11.8-alpha.1 it is null for
        // every skill category
        PropertyInfo property = typeof(ShopCategory).GetProperty("DisplayRequirements", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new GameMemberMissingException("ShopCategory.DisplayRequirements", "no such property");
        if (property.PropertyType != typeof(ConditionGroup))
            throw new GameMemberMissingException("ShopCategory.DisplayRequirements", $"it is a {property.PropertyType.Name}, expected ConditionGroup");
        MethodInfo setter = property.GetSetMethod(nonPublic: true)
            ?? throw new GameMemberMissingException("ShopCategory.DisplayRequirements", "it has no setter");

        int hidden = 0;
        var skipped = new List<string>();
        // ShopCategory.Skill: the skill the category belongs to (ShopCategory.cs:33); null for Bank Slots, Quests, Materials, Combat
        foreach (ShopCategory category in session.Game.Data.GetDataRegistryOutput<ShopCategory>().GetAllObjects())
        {
            if (category.Skill is not GameEntity skill || !_locked.Contains(skill)) continue;
            ConditionGroup? current = category.DisplayRequirements;
            if (current == null)
            {
                setter.Invoke(category, [new ConditionGroup(new Condition[] { new HiddenCondition() })]);
                hidden++;
            }
            else if (current.Conditions.OfType<HiddenCondition>().Any())
                hidden++;   // already hidden in this session
            else
                // a button on screen may be subscribed to that group (ShopCategoryButton.cs:125-149), so it is not replaced
                skipped.Add(category.Id);
        }

        // buttons already on screen were bound while the group was still null; Update re-reads it (ShopCategoryButton.cs:151-158)
        int refreshed = 0;
        foreach (ShopCategoryButton button in Descendants<ShopCategoryButton>(session.View))
        {
            if (!GodotObject.IsInstanceValid(button)) continue;
            bool wasVisible = button.Visible;
            button.Update();
            if (wasVisible && !button.Visible) refreshed++;
        }

        string line = hidden + skipped.Count == 0
            ? "hidden: no shop categories of non-combat skills found (the shop data changed?)"
            : $"hidden: {hidden} shop categories of non-combat skills";
        if (refreshed > 0) line += $", {refreshed} buttons on screen refreshed";
        if (skipped.Count > 0)
            line += $"; left visible, they have display requirements of their own (The game was updated?): {string.Join(", ", skipped)}";
        return line;
    }

    /// <summary>
    /// The display requirement of a hidden shop category: never met, never changes. Its text is never shown, because the
    /// category's button is hidden while it is not met.
    /// </summary>
    sealed class HiddenCondition : Condition
    {
        public HiddenCondition() : base(isOr: false) { }

        public override bool IsMet => false;

        public override double ProgressPercent => 0.0;

        // Never raised: the state never changes. Adding and removing handlers is a no-op.
        public override event EventHandler<ConditionMetEventArgs>? Met { add { } remove { } }

        public override event EventHandler? Progressed { add { } remove { } }

        protected override string GetDescriptionText() => "Not available in combat-only modes";
    }
}
