using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Components.Shop;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Shop;
using GamesByMalcs.Melvor2.GameMenus.Pages;
using Godot;

namespace CombatOnlyGameModes.Features;

// The shop half of SkillLock: the Shop's categories of non-combat skills, and the bank-slot purchases that still need one,
// are hidden through the game's own display requirements.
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

    const string BankSlotSubcategoryId = "MelvorBase:BankCapacity";
    const string ShopPageId = "MelvorBase:Shop";

    // Looked up once per game run; null = the bank-slot step is disabled.
    static ConditionGroupSurgery? s_surgery;
    static string? s_surgeryMissing;
    static bool s_surgeryLookedUp;

    /// <summary>
    /// Gives every bank-slot purchase whose purchase requirements still hold a Level requirement on a non-combat skill a
    /// display requirement that is never met, so its row hides itself. Runs after Rebalance (Mod.cs), so the purchases it
    /// re-pointed to combat skills no longer match. Purchases the character has bought, and the purchase requirements
    /// themselves, are left as they are. The DisplayRequirements group object is kept: a row and the category select
    /// subscribe to it and later unsubscribe from whatever group the purchase holds (ShopPurchaseView.cs:314-330,
    /// ShopCategorySelect.cs:176, 207). Rows already on screen need no refresh: for a listening group the AllMet
    /// raised by the surgery runs the row's UpdateVisibility (ShopPurchaseView.cs:499-513) and the category's recount
    /// (ShopCategorySelect.cs:219-225, 288-307); a group nobody listens to is read afresh (ConditionGroup.cs:28-40).
    /// </summary>
    string HideBankSlotPurchases(GameSession session)
    {
        if (!s_surgeryLookedUp)
        {
            s_surgery = ConditionGroupSurgery.Find(out s_surgeryMissing);
            s_surgeryLookedUp = true;
        }
        if (s_surgery is null)
            return $"bank slot purchases DISABLED, game members missing: {s_surgeryMissing}. The game was updated?";

        // The Shop page's entity binds its ShopView to ShopEntity.Shop (EntityPage.cs:21, ShopEntity.cs:27, 52-60,
        // ShopActiveView.cs:31-34); the skill entities get the same component (Game.cs:474-487)
        if (!session.Game.Data.TryGetObject<EntityPage>(ShopPageId, out EntityPage? page))
            throw new GameMemberMissingException($"page {ShopPageId}", "not in the game data");
        if (page.Entity is not ShopEntity shopEntity)
            throw new GameMemberMissingException($"page {ShopPageId}", $"its entity is a {page.Entity?.GetType().Name ?? "null"}, expected ShopEntity");
        ShopComponent shop = shopEntity.Shop
            ?? throw new GameMemberMissingException("ShopEntity.Shop", "it is null");

        int found = 0, hidden = 0, bought = 0;
        var skipped = new List<string>();
        foreach (ShopPurchase purchase in session.Game.Data.GetDataRegistryOutput<ShopPurchase>().GetAllObjects())
        {
            // ShopPurchase.Subcategory (ShopPurchase.cs:30-31)
            if (purchase.Subcategory?.Id != BankSlotSubcategoryId) continue;
            found++;
            // lazy, null if the lazy pass did not run (ShopPurchase.cs:47-51, 91-92, 118-127)
            ConditionGroup? requirements = purchase.Requirements;
            ConditionGroup? display = purchase.DisplayRequirements;
            if (requirements is null || display is null)
            {
                skipped.Add($"{purchase.Id} (requirements not loaded)");
                continue;
            }
            if (!requirements.Conditions.OfType<LevelCondition>().Any(l => l.Component?.Entity is GameEntity skill && _locked.Contains(skill)))
                continue;
            if (display.Conditions.OfType<HiddenCondition>().Any())
            {
                hidden++;   // already hidden in this session
                continue;
            }
            // ShopComponent.IsPurchased (ShopComponent.cs:378-385)
            if (shop.IsPurchased(purchase))
            {
                bought++;
                continue;
            }
            string? reason = s_surgery.Add(display, new HiddenCondition());
            if (reason is null)
            {
                hidden++;
                continue;
            }
            skipped.Add($"{purchase.Id} ({reason})");
            session.Log($"{Name}: bank slot purchase {purchase.Id} left visible: {reason}");
        }

        if (found == 0) return "hidden: no bank slot purchases found (the shop data changed?)";
        string line = $"hidden: {hidden} bank slot purchases that need a non-combat skill";
        if (bought > 0) line += $", {bought} already bought and left as they are";
        if (skipped.Count > 0) line += $"; left visible: {string.Join(", ", skipped)}";
        return line;
    }

    /// <summary>
    /// The display requirement of a hidden shop category or bank-slot purchase: never met, never changes. Its text is never
    /// shown, because the category's button or the purchase's row is hidden while it is not met.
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
