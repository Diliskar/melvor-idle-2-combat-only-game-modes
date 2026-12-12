using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using CombatOnlyGameModes.Core;
using CombatOnlyGameModes.Features;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.Characters.Conditions;
using GamesByMalcs.Melvor2.Components.CombatAreas;
using GamesByMalcs.Melvor2.Components.CombatAreas.Goals;
using GamesByMalcs.Melvor2.Components.Equipment.Conditions;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Components.MasteryGuild;
using GamesByMalcs.Melvor2.Components.Shop;
using GamesByMalcs.Melvor2.Components.SlayerTasks;
using GamesByMalcs.Melvor2.Components.Toolbelt.Conditions;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Data.Recipes;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Astrology.Statistics;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Combat.Goals;
using GamesByMalcs.Melvor2.Entities.Combat.Statistics;
using GamesByMalcs.Melvor2.Entities.Quests;
using GamesByMalcs.Melvor2.Entities.Shop;
using GamesByMalcs.Melvor2.Entities.Slayer.Statistics;
using GamesByMalcs.Melvor2.Goals;

namespace CombatOnlyGameModes.Ui;

/// <summary>
/// Turns the game's requirements into <see cref="Need"/>s: what a character that trains only combat skills can ever
/// meet, not what the open character meets today. A combat level counts as reachable whatever its height.
/// </summary>
sealed partial class ItemBrowserNeeds
{
    const string CombatId = "MelvorBase:Combat";

    readonly GameSession _session;

    public ItemBrowserNeeds(GameSession session) => _session = session;

    public static ObtainNode Node(Item item) => new(NodeKind.Item, item.Id);
    public static ObtainNode Node(BaseCombatArea area) => new(area is Dungeon ? NodeKind.Dungeon : NodeKind.Area, area.Id);
    public static ObtainNode Node(Enemy enemy) => new(NodeKind.Enemy, enemy.Id);
    public static ObtainNode Node(ShopPurchase purchase) => new(NodeKind.Purchase, purchase.Id);
    public static ObtainNode Node(SlayerMaster master) => new(NodeKind.SlayerMaster, master.Id);
    /// <summary>The quest has come to this step; the step after the last one means the quest is complete.</summary>
    public static ObtainNode Node(Quest quest, int step) => new(NodeKind.QuestStep, $"{quest.Id}#{step}");

    public static Need Has(Item item) => Need.Has(Node(item), () => item.DisplayName.GetPluralText(1));

    public static Need Costs(RecipeIngredients? costs) => costs is null ? Need.None : Need.All(costs.Items.Select(i => Has(i.Item)));

    /// <param name="relaxed">
    /// The requirement is of a kind the mod relaxes for combat-only characters (areas, enemies, Slayer masters): its
    /// non-combat parts count as met, also when the open character is a Standard one, where nothing was relaxed.
    /// </param>
    public Need Group(ConditionGroup? group, bool relaxed)
    {
        if (group is null) return Need.None;
        return Need.All(Alternatives(group).Select(a => a.Count == 1 ? Single(a[0], relaxed) : Need.Any(a.Select(c => Single(c, relaxed)))));
    }

    /// <summary>
    /// The group's parts, all of which are needed; of a part with several conditions one is enough. An "or" condition
    /// joins the one before it. decomp GamesByMalcs.Melvor2.Conditions\ConditionGroup.cs:78-113
    /// </summary>
    static List<List<Condition>> Alternatives(ConditionGroup group)
    {
        var parts = new List<List<Condition>>();
        foreach (Condition condition in group.Conditions)
            if (condition.IsOr && parts.Count > 0) parts[^1].Add(condition);
            else parts.Add([condition]);
        return parts;
    }

    /// <summary>The group's requirements as one text; with <paramref name="onlyUnmet"/> those the open character does not meet today.</summary>
    public static string Describe(ConditionGroup group, bool onlyUnmet) => string.Join(", ", Alternatives(group)
        .Where(a => !onlyUnmet || !a.Any(c => c.IsMet)).Select(a => string.Join(" or ", a.Select(Describe))));

    Need Single(Condition condition, bool relaxed)
    {
        Func<string> label = () => Describe(condition);
        Need If(bool met) => met ? Need.None : Need.Never(label);
        switch (condition)
        {
            case LevelCondition level: return If(relaxed || level.Level <= 1 || IsCombatSkill(level.Component?.Entity));
            case AgilityTechniqueLevelCondition or AstrologyEventStatisticCondition: return If(relaxed);
            case MasteryGuildRankCondition rank: return If(IsCombatSkill(rank.Component?.Entity));
            case UsingCombatStyleCondition: return Need.None;
            case QuestCompleteCondition quest:
                return relaxed && !RequirementRelaxer.IsCombatOnlyQuest(quest.Quest.Id)
                    ? Need.None
                    : Need.Has(Node(quest.Quest, quest.Quest.Steps.Count), label);
            case QuestActiveStepCondition step: return Need.Has(Node(step.Quest, step.Step), label);
            case ShopPurchaseCondition purchase: return Need.Has(Node(purchase.ShopPurchase), label);
            case DungeonStatisticCondition dungeon: return Need.Has(Node(dungeon.Dungeon), label);
            case EnemyStatisticCondition enemy: return Need.Has(Node(enemy.Enemy), label);
            case SlayerMasterStatisticCondition master: return Need.Has(Node(master.Master), label);
            case ItemEquippedCondition equipped: return Need.Has(Node(equipped.Item), label);
            case ToolbeltItemEquippedCondition toolbelt: return Need.Has(Node(toolbelt.Item), label);
            // the mod's own conditions (always or never met), DemoLocked, and kinds no area or item used when this was written
            default: return If(condition.IsMet);
        }
    }

    /// <summary>One quest task. Goals of other kinds than these need a non-combat skill.</summary>
    public Need Task(QuestTask task) =>
        Need.All(task.Goals.Select(Goal).Append(Costs(task.Costs)).Append(Group(task.ConditionGoals, relaxed: false)));

    static Need Goal(Goal goal) => goal switch
    {
        KillEnemyGoal { Enemy: { } enemy } => Need.Has(Node(enemy), () => enemy.DisplayName.Text),
        KillEnemyGoal => Need.None,
        CompleteDungeonGoal { Dungeon: { } dungeon } => Need.Has(Node(dungeon), () => dungeon.DisplayName.Text),
        CompleteDungeonGoal => Need.None,
        GainItemGoal gain when gain.Component?.Entity?.Id == CombatId => Has(gain.Item),
        _ => Need.Never(() => "a quest task that is not combat"),
    };

    bool IsCombatSkill(IGameEntity? entity) => entity is GameEntity skill && _session.IsCombatSkill(skill);

    /// <summary>The game's own translated text of a requirement, without its formatting and pictures.</summary>
    public static string Describe(Condition condition) => Plain(condition.GetDescription(centered: false, coloured: false));

    /// <summary>A text of the game without its BBCode.</summary>
    public static string Plain(string text) => Tags().Replace(Pictures().Replace(text, ""), "").Trim();

    [GeneratedRegex(@"\[img[^\]]*\].*?\[/img\]", RegexOptions.Singleline)]
    private static partial Regex Pictures();

    [GeneratedRegex(@"\[/?[a-z_]+[^\]]*\]")]
    private static partial Regex Tags();
}
