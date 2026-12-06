using System;
using System.Collections.Generic;
using System.Linq;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Shop;

namespace CombatOnlyGameModes.Features;

/// <summary>
/// The re-pointed bank slots: a purchase's one Level requirement on a non-combat skill is replaced by a Level
/// requirement on a combat skill (same level unless the table overrides it, same IsOr). LevelCondition's skill is
/// get-only, so the condition object is replaced inside its group, which the shop checks when buying
/// (decomp GamesByMalcs.Melvor2.Components.Shop\ShopComponent.cs:447-449) and the shop panel binds
/// (Entities.Shop\ShopPurchaseView.cs:195-200).
/// </summary>
public sealed partial class Rebalance
{
    // Looked up once per game run; null = the bank-slot sub-step is disabled.
    static ConditionGroupSurgery? s_surgery;
    static string? s_surgeryMissing;
    static bool s_bankLookedUp;

    void ApplyBankMoves(GameSession session, IReadOnlyList<RebalanceBankMove> moves)
    {
        if (!s_bankLookedUp)
        {
            s_surgery = ConditionGroupSurgery.Find(out s_surgeryMissing);
            s_bankLookedUp = true;
        }
        if (s_surgery is null)
        {
            session.Report(Name, $"bank slots DISABLED, game members missing: {s_surgeryMissing}. {GameUpdated}");
            return;
        }

        // decomp GamesByMalcs.Melvor2.Entities.Combat\CombatEntity.cs:175 (the 8 combat skills and their components)
        var combatSkills = new Dictionary<string, ExperienceComponent>(StringComparer.Ordinal);
        foreach ((GameEntity skill, ExperienceComponent component) in session.Combat.CombatExperienceComponents)
            combatSkills[skill.Id] = component;
        var nonCombat = new HashSet<IGameEntity>(session.NonCombatSkills, ReferenceEqualityComparer.Instance);

        int moved = 0, alreadyThere = 0;
        var skipped = new List<(string Label, string Reason)>();
        foreach (RebalanceBankMove move in moves)
        {
            string? reason;
            try { reason = Move(session, move, combatSkills, nonCombat, ref moved, ref alreadyThere); }
            catch (Exception e) { reason = $"failed: {e}"; }
            if (reason is null) continue;
            skipped.Add((move.PurchaseId, reason));
            session.Log($"{Name}: bank slot {move.PurchaseId} -> {move.CombatSkillId} skipped: {reason}");
        }
        session.Report(Name, Summary(moved, "bank slots re-pointed", alreadyThere, skipped));
    }

    /// <summary>Null when the requirement was moved or is already where it should be; otherwise why not (nothing changed).</summary>
    string? Move(GameSession session, RebalanceBankMove move, Dictionary<string, ExperienceComponent> combatSkills,
        HashSet<IGameEntity> nonCombat, ref int moved, ref int alreadyThere)
    {
        // decomp GamesByMalcs.Melvor2.Data\DataManager.cs:197-200
        if (!session.Game.Data.TryGetObject<ShopPurchase>(move.PurchaseId, out ShopPurchase? purchase)) return Missing("purchase");
        if (!combatSkills.TryGetValue(move.CombatSkillId, out ExperienceComponent? component)) return Missing("combat skill");

        // decomp GamesByMalcs.Melvor2.Entities.Shop\ShopPurchase.cs:47-48, 118-127: lazy, null if the lazy pass did not run.
        ConditionGroup? group = purchase.Requirements;
        if (group is null) return "its requirements are not loaded";

        LevelCondition[] levels = group.Conditions.OfType<LevelCondition>().ToArray();
        LevelCondition[] onNonCombat = levels.Where(l => l.Component?.Entity is { } e && nonCombat.Contains(e)).ToArray();
        LevelCondition[] onTarget = levels.Where(l => l.Component?.Entity?.Id == move.CombatSkillId).ToArray();

        // Already moved (a second Start on the same data): the level is the override, or with no override any level,
        // because the original level was kept when it was moved.
        if (onNonCombat.Length == 0 && onTarget.Length == 1)
        {
            if (move.LevelOverride is not int wanted || onTarget[0].Level == wanted)
            {
                alreadyThere++;
                return null;
            }
            return $"already on {move.CombatSkillId}, but at level {onTarget[0].Level} instead of {wanted}";
        }
        if (onNonCombat.Length != 1)
            return $"{onNonCombat.Length} level requirements on a non-combat skill, expected exactly 1";

        LevelCondition original = onNonCombat[0];
        // decomp GamesByMalcs.Melvor2.Components.Experience\LevelCondition.cs:154 (public constructor)
        var replacement = new LevelCondition(move.LevelOverride ?? original.Level, component, original.IsOr);
        string? error = s_surgery!.Replace(group, original, replacement);
        if (error is not null) return error;
        moved++;
        session.Log($"{Name}: bank slot {move.PurchaseId}: level {original.Level} {original.Component?.Entity?.Id}" +
            $" -> level {replacement.Level} {move.CombatSkillId}");
        return null;
    }
}
