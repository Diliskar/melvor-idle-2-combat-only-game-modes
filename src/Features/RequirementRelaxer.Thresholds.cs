using System;
using System.Collections.Generic;
using System.Reflection;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Astrology.Statistics;

namespace CombatOnlyGameModes.Features;

public sealed partial class RequirementRelaxer
{
    /// <summary>
    /// Lowers the threshold of a threshold condition and makes it re-check itself.
    ///
    /// The three condition types keep their threshold in an auto-property with a private setter, set only by their
    /// constructors, and compare against it in CheckIfMet. They all derive from <c>EventCondition&lt;T&gt;</c>, which
    /// caches the result in <c>_isMet</c> once something listens to <c>Met</c> (decomp
    /// GamesByMalcs.Melvor2.Conditions\EventCondition.cs:12-28, 115-123). Its protected <c>UpdateIsMet()</c>
    /// (EventCondition.cs:101-113) recomputes the cache and raises <c>Met</c> when the result changed, so a listening
    /// ConditionGroup / OrConditionGroup counts it through its own ConditionMetHandler (ConditionGroup.cs:152-168,
    /// OrConditionGroup.cs:102-118) and raises AllMet for the UI. A condition nobody listens to recomputes on every
    /// read. Either way no list of a group is touched.
    /// </summary>
    sealed class Thresholds
    {
        const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        Thresholds(
            Action<LevelCondition, int>? setLevel, MethodInfo? levelUpdate, string? levelMissing,
            Action<AgilityTechniqueLevelCondition, int>? setTechnique, MethodInfo? techniqueUpdate, string? techniqueMissing,
            Action<AstrologyEventStatisticCondition, double>? setEventCount, MethodInfo? eventUpdate, string? eventMissing)
        {
            _setLevel = setLevel;
            _levelUpdate = levelUpdate;
            LevelMissing = levelMissing;
            _setTechnique = setTechnique;
            _techniqueUpdate = techniqueUpdate;
            TechniqueMissing = techniqueMissing;
            _setEventCount = setEventCount;
            _eventUpdate = eventUpdate;
            EventMissing = eventMissing;
        }

        readonly Action<LevelCondition, int>? _setLevel;
        readonly MethodInfo? _levelUpdate;
        readonly Action<AgilityTechniqueLevelCondition, int>? _setTechnique;
        readonly MethodInfo? _techniqueUpdate;
        readonly Action<AstrologyEventStatisticCondition, double>? _setEventCount;
        readonly MethodInfo? _eventUpdate;

        /// <summary>The game members missing for each type, or null when the type can be relaxed.</summary>
        public string? LevelMissing { get; }
        public string? TechniqueMissing { get; }
        public string? EventMissing { get; }

        public static Thresholds Find() => new(
            // LevelCondition.Level { get; private set; } (decomp GamesByMalcs.Melvor2.Components.Experience\LevelCondition.cs:83),
            // met when Component.Level >= Level (LevelCondition.cs:103-106).
            FindSetter<LevelCondition, int>("Level", out string? levelSetterMissing),
            FindUpdateIsMet(typeof(LevelCondition), out string? levelUpdateMissing),
            Join(levelSetterMissing, levelUpdateMissing),
            // AgilityTechniqueLevelCondition.Level { get; private set; } (decomp GamesByMalcs.Melvor2.Entities.Agility\
            // AgilityTechniqueLevelCondition.cs:77), met when the technique's Experience.Level >= Level (:89-92).
            FindSetter<AgilityTechniqueLevelCondition, int>("Level", out string? techniqueSetterMissing),
            FindUpdateIsMet(typeof(AgilityTechniqueLevelCondition), out string? techniqueUpdateMissing),
            Join(techniqueSetterMissing, techniqueUpdateMissing),
            // AstrologyEventStatisticCondition.Value { get; private set; } (decomp GamesByMalcs.Melvor2.Entities.Astrology.
            // Statistics\AstrologyEventStatisticCondition.cs:66) is StatValue (:74); met when the statistic's value for
            // the event >= StatValue (GamesByMalcs.Melvor2.Components.Statistics\DictionaryStatisticCondition.cs:52-55).
            FindSetter<AstrologyEventStatisticCondition, double>("Value", out string? eventSetterMissing),
            FindUpdateIsMet(typeof(AstrologyEventStatisticCondition), out string? eventUpdateMissing),
            Join(eventSetterMissing, eventUpdateMissing));

        public void SetLevel(LevelCondition condition, int level)
        {
            _setLevel!(condition, level);
            _levelUpdate!.Invoke(condition, null);
        }

        public void SetTechniqueLevel(AgilityTechniqueLevelCondition condition, int level)
        {
            _setTechnique!(condition, level);
            _techniqueUpdate!.Invoke(condition, null);
        }

        public void SetEventCount(AstrologyEventStatisticCondition condition, double count)
        {
            _setEventCount!(condition, count);
            _eventUpdate!.Invoke(condition, null);
        }

        static Action<TCondition, TValue>? FindSetter<TCondition, TValue>(string property, out string? missing)
        {
            PropertyInfo? info = typeof(TCondition).GetProperty(property, Instance);
            MethodInfo? setter = info?.GetSetMethod(nonPublic: true);
            if (info is null || setter is null || info.PropertyType != typeof(TValue))
            {
                missing = $"{typeof(TCondition).Name}.{property} (setter of type {typeof(TValue).Name})";
                return null;
            }
            missing = null;
            return setter.CreateDelegate<Action<TCondition, TValue>>();
        }

        /// <summary>
        /// EventCondition&lt;T&gt;.UpdateIsMet() of the closed base type. [UnsafeAccessor] does not search base types,
        /// so this walks them with plain reflection.
        /// </summary>
        static MethodInfo? FindUpdateIsMet(Type conditionType, out string? missing)
        {
            for (Type? type = conditionType; type is not null; type = type.BaseType)
            {
                if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(EventCondition<>)) continue;
                MethodInfo? method = type.GetMethod("UpdateIsMet", Instance, Type.EmptyTypes);
                missing = method is null ? $"{type.Name}.UpdateIsMet() for {conditionType.Name}" : null;
                return method;
            }
            missing = $"EventCondition<T> base of {conditionType.Name}";
            return null;
        }

        static string? Join(params string?[] parts)
        {
            var found = new List<string>();
            foreach (string? part in parts)
                if (part is not null) found.Add(part);
            return found.Count == 0 ? null : string.Join(", ", found);
        }
    }
}
