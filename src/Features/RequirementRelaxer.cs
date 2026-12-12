using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2.Components.CombatAreas;
using GamesByMalcs.Melvor2.Components.Equipment;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Components.Loadouts;
using GamesByMalcs.Melvor2.Components.MagicSpells;
using GamesByMalcs.Melvor2.Components.Prayers;
using GamesByMalcs.Melvor2.Components.SlayerTasks;
using GamesByMalcs.Melvor2.Components.Toolbelt;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Astrology.Statistics;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Quests;
using GamesByMalcs.Melvor2.Entities.Shop;

namespace CombatOnlyGameModes.Features;

/// <summary>
/// Makes every requirement that needs a non-combat skill pass, on the things combat uses: items (equipment and
/// toolbelt), equipment slots, combat areas and dungeons, enemies, prayers, spellbooks and spells, slayer masters
/// and their block slots, loadout slots. Combat-skill requirements and everything else stay as the game defines them.
///
/// Relaxed: Level and AgilityTechniqueLevel on a non-combat skill (threshold lowered to 1), AstrologyEventStatistic
/// (count lowered to 0), and QuestComplete (main quests past MQ1 need non-combat skills; the condition is swapped for
/// an always-met one inside its group). Which conditions match is read from the live objects: the condition's type
/// and its skill entity / statistic's entity / quest. Each character gets freshly parsed data, so nothing needs undoing.
/// </summary>
public sealed partial class RequirementRelaxer : IFeature
{
    /// <summary>
    /// User decision: the Shop stays exactly as the game defines it for now. While false, shop purchases and shop
    /// categories are not even visited.
    /// </summary>
    const bool RelaxShopRequirements = false;

    /// <summary>QuestComplete on these quests is kept: they need only combat.</summary>
    static readonly HashSet<string> s_combatOnlyQuests = new(StringComparer.Ordinal) { "MelvorBase:MQ1" };

    /// <summary>A quest a combat-only character completes itself, so a requirement on it is not waived (the item browser asks too).</summary>
    internal static bool IsCombatOnlyQuest(string questId) => s_combatOnlyQuests.Contains(questId);

    const string ListFileName = "relaxed-requirements.txt";
    const int SkillLevel = 1;
    const int TechniqueLevel = 1;
    const double EventCount = 0;

    const string Level = "Level";
    const string Technique = "AgilityTechnique";
    const string AstrologyEvent = "AstrologyEvent";
    const string QuestComplete = "QuestComplete";
    static readonly string[] s_types = [Level, Technique, AstrologyEvent, QuestComplete];

    // Reflection lookups are made once per game run; a missing member disables only its condition type.
    static Thresholds? s_thresholds;
    static ConditionGroupSurgery? s_surgery;
    static string? s_surgeryMissing;
    static bool s_lookedUp;

    public string Name => "Requirements";

    public bool AppliesTo(GameMode mode) => mode.IsCombatOnly();

    public void Start(GameSession session)
    {
        if (!s_lookedUp)
        {
            s_thresholds = Thresholds.Find();
            s_surgery = ConditionGroupSurgery.Find(out s_surgeryMissing);
            s_lookedUp = true;
        }
        var pass = new Pass(session, s_thresholds!, s_surgery, s_surgeryMissing);
        pass.VisitAll();
        pass.ReportAndWrite(Name);
    }

    public void Stop(GameSession session) { }

    sealed record Owner(string Kind, string ReportKind, string Id, string Holder, ConditionGroup Group, bool CanSwap);

    sealed record Relaxed(Owner Owner, string Type, string Subject, string From, string To);

    /// <summary>One pass over the data of one character.</summary>
    sealed class Pass
    {
        readonly GameSession _session;
        readonly Thresholds _thresholds;
        readonly ConditionGroupSurgery? _surgery;
        readonly Dictionary<string, string> _disabled = new();
        readonly HashSet<IGameEntity> _nonCombat;
        readonly HashSet<ConditionGroup> _seenGroups = new(ReferenceEqualityComparer.Instance);
        readonly HashSet<Condition> _seenThresholds = new(ReferenceEqualityComparer.Instance);
        readonly List<Relaxed> _relaxed = new();
        readonly List<string> _kept = new();
        readonly List<string> _failed = new();
        readonly Dictionary<string, int> _disabledHits = new();
        int _nullGroups;

        public Pass(GameSession session, Thresholds thresholds, ConditionGroupSurgery? surgery, string? surgeryMissing)
        {
            _session = session;
            _thresholds = thresholds;
            _surgery = surgery;
            _nonCombat = new HashSet<IGameEntity>(session.NonCombatSkills, ReferenceEqualityComparer.Instance);
            if (thresholds.LevelMissing is { } level) _disabled[Level] = level;
            if (thresholds.TechniqueMissing is { } technique) _disabled[Technique] = technique;
            if (thresholds.EventMissing is { } astrologyEvent) _disabled[AstrologyEvent] = astrologyEvent;
            if (surgery is null) _disabled[QuestComplete] = surgeryMissing ?? "?";
            foreach ((string type, string missing) in _disabled)
                session.Log($"Requirements: {type} requirements are not relaxed, game members missing: {missing}");
        }

        public void VisitAll()
        {
            DataManager data = _session.Game.Data;

            // Equipment and toolbelt capability groups can be written by the game (EquipmentCapability.cs:281,
            // ToolbeltCapability.cs:176), so no mod condition type is ever put into them (canSwap false).
            foreach (Item item in All<Item>(data))
            {
                if (item.Capabilities.TryGet(out EquipmentCapability? equipment))
                    Visit("item equipment", "items", item.Id, "Equipment.Requirements", equipment.Requirements, false);
                if (item.Capabilities.TryGet(out ToolbeltCapability? toolbelt))
                    Visit("item toolbelt", "items", item.Id, "Toolbelt.Requirements", toolbelt.Requirements, false);
            }

            foreach (EquipmentSlot slot in All<EquipmentSlot>(data))
                Visit("equipment slot", "equipment slots", slot.Id, "UnlockRequirements", slot.UnlockRequirements, true);

            // The BaseCombatArea registry also holds every CombatArea and Dungeon (ObjectDatabase.cs:148-152). The
            // requirement groups are lazy (BaseCombatArea.cs:49-53, 118-127): null until the data's lazy pass ran.
            foreach (BaseCombatArea area in All<BaseCombatArea>(data))
            {
                (string kind, string reportKind) = AreaKind(area);
                Visit(kind, reportKind, area.Id, "UnlockRequirements", area.UnlockRequirements, true);
                Visit(kind, reportKind, area.Id, "DisplayRequirements", area.DisplayRequirements, true);
            }

            // Lazy and nullable (Enemy.cs:186-189, 299-310).
            foreach (Enemy enemy in All<Enemy>(data))
            {
                Visit("enemy", "enemies", enemy.Id, "Requirements", enemy.Requirements, true);
                Visit("enemy", "enemies", enemy.Id, "DisplayRequirements", enemy.DisplayRequirements, true);
            }

            foreach (Prayer prayer in All<Prayer>(data))
                Visit("prayer", "prayers", prayer.Id, "UnlockRequirements", prayer.UnlockRequirements, true);

            foreach (SpellBook book in All<SpellBook>(data))
                Visit("spellbook", "spellbooks", book.Id, "Requirements", book.Requirements, true);

            // Spells and imbuements (ObjectDatabase.cs:174-176).
            foreach (BaseMagicSpell spell in All<BaseMagicSpell>(data))
                Visit("spell", "spells", spell.Id, "UnlockRequirements", spell.UnlockRequirements, true);

            foreach (SlayerMaster master in All<SlayerMaster>(data))
            {
                Visit("slayer master", "slayer", master.Id, "UnlockRequirements", master.UnlockRequirements, true);
                // Block slot groups can be written by the game (EnemyBlockSlot.cs:108): canSwap false.
                foreach (EnemyBlockSlot slot in master.BlockSlots ?? Enumerable.Empty<EnemyBlockSlot>())
                    Visit("slayer block slot", "slayer", $"{master.Id}/{slot.Id}", "UnlockRequirements", slot.UnlockRequirements, false);
            }

            foreach (LoadoutSlot slot in All<LoadoutSlot>(data))
                Visit("loadout slot", "loadout slots", slot.Id, "UnlockRequirements", slot.UnlockRequirements, true);

#pragma warning disable CS0162 // Unreachable while RelaxShopRequirements is false, which is the point.
            if (RelaxShopRequirements)
            {
                foreach (ShopCategory category in All<ShopCategory>(data))
                {
                    Visit("shop category", "shop", category.Id, "Requirements", category.Requirements, true);
                    Visit("shop category", "shop", category.Id, "DisplayRequirements", category.DisplayRequirements, true);
                }
                foreach (ShopPurchase purchase in All<ShopPurchase>(data))
                {
                    Visit("shop purchase", "shop", purchase.Id, "Requirements", purchase.Requirements, true);
                    Visit("shop purchase", "shop", purchase.Id, "DisplayRequirements", purchase.DisplayRequirements, true);
                }
            }
#pragma warning restore CS0162
        }

        IEnumerable<T> All<T>(DataManager data) where T : INamespacedObject
        {
            try { return data.GetDataRegistryOutput<T>().GetAllObjects().ToArray(); }
            catch (Exception e)
            {
                _failed.Add($"{typeof(T).Name} registry: {e.Message}");
                _session.Log($"Requirements: could not read the {typeof(T).Name} registry: {e}");
                return Array.Empty<T>();
            }
        }

        static (string Kind, string ReportKind) AreaKind(BaseCombatArea area)
        {
            bool dungeon = area is Dungeon;
            string kind = area.Category?.LocalId switch
            {
                "SlayerZones" => "slayer area",
                "DarkAreas" => "dark area",
                "Quests" => dungeon ? "quest dungeon" : "quest area",
                _ => dungeon ? "dungeon" : "combat area",
            };
            return (kind, dungeon ? "dungeons" : "combat areas");
        }

        /// <param name="canSwap">False for groups the game can serialize: no mod condition type is put into them.</param>
        void Visit(string kind, string reportKind, string id, string holder, ConditionGroup? group, bool canSwap)
        {
            // Lazy groups are null if the data's lazy pass did not reach them, optional ones when absent: nothing to relax.
            if (group is null)
            {
                _nullGroups++;
                return;
            }
            if (!_seenGroups.Add(group)) return;
            var owner = new Owner(kind, reportKind, id, holder, group, canSwap);
            // A copy: a QuestComplete swap replaces entries of the group's list while this loops.
            foreach (Condition condition in owner.Group.Conditions.ToArray())
            {
                try { Relax(owner, condition); }
                catch (Exception e)
                {
                    _failed.Add($"{owner.Kind} {owner.Id} {condition.GetType().Name}: {e.Message}");
                    _session.Log($"Requirements: {owner.Kind} {owner.Id} {owner.Holder} {condition.GetType().Name} failed: {e}");
                }
            }
        }

        /// <summary>
        /// Only these four types are ever changed. Every other condition (QuestStepActive, EquipmentItemEquipped,
        /// ToolbeltItemEquipped, ShopPurchase, the Enemy/Dungeon/SlayerMaster statistics, CharacterUsingCombatStyle,
        /// DemoLocked, MasteryGuildRank, ...) falls through untouched.
        /// </summary>
        void Relax(Owner owner, Condition condition)
        {
            switch (condition)
            {
                case LevelCondition level:
                {
                    IGameEntity? skill = level.Component?.Entity;
                    if (!IsNonCombatSkill(skill) || !_seenThresholds.Add(level) || IsDisabled(Level)) return;
                    int from = level.Level;
                    _thresholds.SetLevel(level, SkillLevel);
                    _relaxed.Add(new Relaxed(owner, Level, skill!.Id, $"{from}", $"{SkillLevel}"));
                    return;
                }
                case AgilityTechniqueLevelCondition technique:
                {
                    IGameEntity? skill = technique.Component?.Entity;
                    if (!IsNonCombatSkill(skill) || !_seenThresholds.Add(technique) || IsDisabled(Technique)) return;
                    int from = technique.Level;
                    _thresholds.SetTechniqueLevel(technique, TechniqueLevel);
                    _relaxed.Add(new Relaxed(owner, Technique, $"{skill!.Id} {technique.Technique?.Id}", $"{from}", $"{TechniqueLevel}"));
                    return;
                }
                case AstrologyEventStatisticCondition statistic:
                {
                    // The statistic's component is the Astrology action, so its entity is the skill.
                    IGameEntity? skill = statistic.Statistic?.Component?.Entity;
                    if (!IsNonCombatSkill(skill) || !_seenThresholds.Add(statistic) || IsDisabled(AstrologyEvent)) return;
                    double from = statistic.Value;
                    _thresholds.SetEventCount(statistic, EventCount);
                    _relaxed.Add(new Relaxed(owner, AstrologyEvent,
                        $"{skill!.Id} {statistic.Statistic?.Id} {statistic.Event?.Id}", $"{from}", $"{EventCount}"));
                    return;
                }
                case QuestCompleteCondition quest:
                {
                    string questId = quest.Quest?.Id ?? "?";
                    if (s_combatOnlyQuests.Contains(questId))
                    {
                        _kept.Add($"{owner.Kind}\t{owner.Id}\t{owner.Holder}\t{QuestComplete}\t{questId}\tkept (combat-only quest)");
                        return;
                    }
                    if (!owner.CanSwap)
                    {
                        _kept.Add($"{owner.Kind}\t{owner.Id}\t{owner.Holder}\t{QuestComplete}\t{questId}\tkept (the game can serialize this group)");
                        return;
                    }
                    if (IsDisabled(QuestComplete)) return;
                    string? error = _surgery!.Replace(owner.Group, quest, new WaivedCondition(quest));
                    if (error is not null)
                    {
                        _failed.Add($"{owner.Kind} {owner.Id} {QuestComplete} {questId}: {error}");
                        return;
                    }
                    _relaxed.Add(new Relaxed(owner, QuestComplete, questId, "required", "waived"));
                    return;
                }
            }
        }

        /// <summary>A skill that is not a combat skill. Combat skills (and non-skill entities) are never relaxed.</summary>
        bool IsNonCombatSkill(IGameEntity? entity) =>
            entity is GameEntity skill && !_session.IsCombatSkill(skill) && _nonCombat.Contains(skill);

        bool IsDisabled(string type)
        {
            if (!_disabled.ContainsKey(type)) return false;
            _disabledHits[type] = _disabledHits.GetValueOrDefault(type) + 1;
            return true;
        }

        public void ReportAndWrite(string feature)
        {
            // One line per kind of owner that had something relaxed, in a fixed order.
            foreach (IGrouping<string, Relaxed> kind in _relaxed.GroupBy(r => r.Owner.ReportKind))
                _session.Report(feature, $"{kind.Key}: {Counts(kind)}");

            string? written = WriteList();
            var last = new StringBuilder($"total {_relaxed.Count} relaxed");
            if (_relaxed.Count > 0) last.Append($" ({Counts(_relaxed)})");
            if (_kept.Count > 0) last.Append($"; {_kept.Count} kept");
            foreach ((string type, string missing) in _disabled)
                last.Append($"; {type} DISABLED ({_disabledHits.GetValueOrDefault(type)} not relaxed), missing {missing}");
            if (_failed.Count > 0) last.Append($"; {_failed.Count} FAILED (see log), first: {_failed[0]}");
            if (written is not null) last.Append($"; {written}");
            _session.Report(feature, last.ToString());
            _session.Log($"Requirements: {_nullGroups} requirement groups were null (lazy/optional), skipped.");
        }

        static string Counts(IEnumerable<Relaxed> relaxed)
        {
            var byType = relaxed.GroupBy(r => r.Type).ToDictionary(g => g.Key, g => g.Count());
            return string.Join(", ", s_types.Where(byType.ContainsKey).Select(t => $"{t} {byType[t]}"));
        }

        /// <summary>Writes the full list next to the mod. Returns a problem for the status line, or null.</summary>
        string? WriteList()
        {
            var text = new StringBuilder();
            text.AppendLine($"# Combat Only Game Modes, relaxed requirements, {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC, mode {_session.Mode.DisplayName()}");
            text.AppendLine($"# {_relaxed.Count} relaxed ({Counts(_relaxed)})");
            text.AppendLine("# owner kind\towner id\tgroup\tcondition type\tskill or quest\told -> new");
            foreach (Relaxed r in _relaxed)
                text.AppendLine($"{r.Owner.Kind}\t{r.Owner.Id}\t{r.Owner.Holder}\t{r.Type}\t{r.Subject}\t{r.From} -> {r.To}");
            if (_kept.Count > 0)
            {
                text.AppendLine("# not relaxed:");
                foreach (string kept in _kept) text.AppendLine($"# {kept}");
            }
            foreach ((string type, string missing) in _disabled)
                text.AppendLine($"# {type} disabled ({_disabledHits.GetValueOrDefault(type)} conditions not relaxed), game members missing: {missing}");
            foreach (string failed in _failed) text.AppendLine($"# FAILED {failed}");

            string path = Path.Combine(_session.Services.Ctx.Directory, ListFileName);
            try
            {
                File.WriteAllText(path, text.ToString());
                return null;
            }
            catch (Exception e)
            {
                _session.Log($"Requirements: could not write {path}: {e}");
                return $"{ListFileName} not written: {e.Message}";
            }
        }
    }
}
