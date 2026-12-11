using System;
using System.Collections.Generic;
using System.Reflection;
using GamesByMalcs.Melvor2.Conditions;

namespace CombatOnlyGameModes.Core;

/// <summary>
/// Replaces one condition inside a ConditionGroup by another, keeping the group object (UI views hold it and
/// unsubscribe from whatever group they find later, decomp GamesByMalcs.Melvor2.Components.ItemEquipping\
/// EquipItemOptions.cs:277-284) and keeping a group that is already listening consistent.
///
/// ConditionGroup (decomp GamesByMalcs.Melvor2.Conditions\ConditionGroup.cs) keeps the conditions three times:
/// <c>_conditions</c> (:18, what <c>Conditions</c> and the views show), <c>_andConditions</c> (:20) and
/// <c>_orConditions</c> (:22, OrConditionGroups each with their own <c>_conditions</c>, OrConditionGroup.cs:15),
/// all built once in the constructor (:80-115). While something listens to AllMet (<c>_isListening</c>, :16) the
/// group has ConditionMetHandler (:152) subscribed to every AND member's Met and every OR group's AnyMet
/// (:117-133) and counts met members in <c>_metCount</c> (:24); OrConditionGroup does the same one level down
/// (OrConditionGroup.cs:13, :17, :75-87, :102-118).
///
/// For a listening owner the swap therefore: unsubscribes the owner's handler from the original (otherwise a
/// later Met from the original, e.g. the quest being claimed, would be counted on top and break the count),
/// puts the replacement in the list, subscribes the handler to it (for a replacement that can change, such as a
/// LevelCondition, this is what lets the group hear it become met; for one that never changes, such as
/// WaivedCondition, it only keeps OnEventUnsubscribed symmetric), recomputes <c>_metCount</c> with the owner's own
/// ComputeMetCount (ConditionGroup.cs:170, OrConditionGroup.cs:120) and, if AllMet / AnyMet flipped, raises it through the private event's backing field
/// (ConditionGroup.cs:78, OrConditionGroup.cs:67). An OR group raising AnyMet reaches the outer group's
/// ConditionMetHandler, which updates its own count and raises AllMet the normal way.
///
/// <see cref="Add"/> appends one AND condition the same way, keeping the group object as well (a shop row unsubscribes
/// from whatever group the purchase holds later, Entities.Shop\ShopPurchaseView.cs:314-330): at the end of
/// <c>_conditions</c> and of <c>_andConditions</c>, which is exactly what the constructor builds for an AND condition
/// that comes last (:98-109; the member before it keeps its place, since only a following IsOr member changes that).
/// For a listening group it subscribes the handler to the new condition, recomputes <c>_metCount</c> and raises AllMet
/// if it flipped.
/// </summary>
internal sealed class ConditionGroupSurgery
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    readonly FieldInfo _groupAll;
    readonly FieldInfo _groupAnds;
    readonly FieldInfo _groupOrs;
    readonly FieldInfo _orMembers;
    readonly Listener _group;
    readonly Listener _or;

    ConditionGroupSurgery(FieldInfo groupAll, FieldInfo groupAnds, FieldInfo groupOrs, FieldInfo orMembers, Listener group, Listener or)
    {
        _groupAll = groupAll;
        _groupAnds = groupAnds;
        _groupOrs = groupOrs;
        _orMembers = orMembers;
        _group = group;
        _or = or;
    }

    /// <summary>Null when a member is missing; <paramref name="missing"/> then names every missing member.</summary>
    public static ConditionGroupSurgery? Find(out string? missing)
    {
        var problems = new List<string>();
        FieldInfo? groupAll = FindField<ConditionGroup, List<Condition>>("_conditions", problems);
        FieldInfo? groupAnds = FindField<ConditionGroup, List<ICondition>>("_andConditions", problems);
        FieldInfo? groupOrs = FindField<ConditionGroup, List<OrConditionGroup>>("_orConditions", problems);
        FieldInfo? orMembers = FindField<OrConditionGroup, List<ICondition>>("_conditions", problems);
        Listener? group = Listener.Find<ConditionGroup>("InternalAllMet", problems);
        Listener? or = Listener.Find<OrConditionGroup>("InternalAnyMet", problems);
        if (groupAll is null || groupAnds is null || groupOrs is null || orMembers is null || group is null || or is null)
        {
            missing = string.Join(", ", problems);
            return null;
        }
        missing = null;
        return new ConditionGroupSurgery(groupAll, groupAnds, groupOrs, orMembers, group, or);
    }

    /// <summary>Puts <paramref name="replacement"/> where <paramref name="original"/> is. Null on success, else why not (nothing changed).</summary>
    public string? Replace(ConditionGroup group, Condition original, Condition replacement)
    {
        var all = (List<Condition>)_groupAll.GetValue(group)!;
        int allAt = IndexOf(all, original);
        if (allAt < 0) return "not in the group's conditions";

        var ands = (List<ICondition>)_groupAnds.GetValue(group)!;
        int andAt = IndexOf(ands, original);
        OrConditionGroup? orGroup = null;
        List<ICondition>? orList = null;
        int orAt = -1;
        if (andAt < 0)
        {
            foreach (OrConditionGroup candidate in (List<OrConditionGroup>)_groupOrs.GetValue(group)!)
            {
                var members = (List<ICondition>)_orMembers.GetValue(candidate)!;
                int at = IndexOf(members, original);
                if (at < 0) continue;
                orGroup = candidate;
                orList = members;
                orAt = at;
                break;
            }
            if (orGroup is null) return "in neither the AND list nor an OR group of the group";
        }

        // The shown list first, so a handler of the events raised below already sees the replacement.
        all[allAt] = replacement;
        if (andAt >= 0)
            _group.Swap(group, ands, andAt, original, replacement, () => group.AreMet);
        else
            _or.Swap(orGroup!, orList!, orAt, original, replacement, () => orGroup!.AreAnyMet);
        return null;
    }

    /// <summary>Appends <paramref name="condition"/> as an AND condition. Null on success, else why not (nothing changed).</summary>
    public string? Add(ConditionGroup group, Condition condition)
    {
        if (condition.IsOr) return "an OR condition cannot be appended";
        // one static empty group shared by unrelated data (ConditionGroup.cs:26)
        if (ReferenceEquals(group, ConditionGroup.Placeholder)) return "the group is the game's shared placeholder";
        var all = (List<Condition>)_groupAll.GetValue(group)!;
        if (IndexOf(all, condition) >= 0) return "already in the group's conditions";
        var ands = (List<ICondition>)_groupAnds.GetValue(group)!;

        // The shown list first, as in Replace; AreMet reads only _andConditions / _orConditions (ConditionGroup.cs:28, 56).
        all.Add(condition);
        _group.Append(group, ands, condition, () => group.AreMet);
        return null;
    }

    static int IndexOf<T>(List<T> list, object item) where T : class
    {
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], item)) return i;
        return -1;
    }

    static FieldInfo? FindField<TOwner, TField>(string name, List<string> problems)
    {
        FieldInfo? field = typeof(TOwner).GetField(name, Private);
        if (field is not null && field.FieldType == typeof(TField)) return field;
        problems.Add($"{typeof(TOwner).Name}.{name}");
        return null;
    }

    /// <summary>The listening machinery ConditionGroup and OrConditionGroup share (same member names in both).</summary>
    sealed class Listener
    {
        readonly FieldInfo _isListening;
        readonly FieldInfo _metCount;
        readonly FieldInfo _event;
        readonly MethodInfo _handler;
        readonly MethodInfo _computeMetCount;

        Listener(FieldInfo isListening, FieldInfo metCount, FieldInfo @event, MethodInfo handler, MethodInfo computeMetCount)
        {
            _isListening = isListening;
            _metCount = metCount;
            _event = @event;
            _handler = handler;
            _computeMetCount = computeMetCount;
        }

        public static Listener? Find<TOwner>(string eventField, List<string> problems)
        {
            FieldInfo? isListening = FindField<TOwner, bool>("_isListening", problems);
            FieldInfo? metCount = FindField<TOwner, int>("_metCount", problems);
            // A field-like event's backing field has the event's name.
            FieldInfo? @event = FindField<TOwner, EventHandler<ConditionMetEventArgs>>(eventField, problems);
            MethodInfo? handler = typeof(TOwner).GetMethod("ConditionMetHandler", Private, [typeof(object), typeof(ConditionMetEventArgs)]);
            if (handler is null || handler.ReturnType != typeof(void))
            {
                problems.Add($"{typeof(TOwner).Name}.ConditionMetHandler");
                handler = null;
            }
            MethodInfo? compute = typeof(TOwner).GetMethod("ComputeMetCount", Private, Type.EmptyTypes);
            if (compute is null || compute.ReturnType != typeof(int))
            {
                problems.Add($"{typeof(TOwner).Name}.ComputeMetCount");
                compute = null;
            }
            return isListening is null || metCount is null || @event is null || handler is null || compute is null
                ? null
                : new Listener(isListening, metCount, @event, handler, compute);
        }

        public void Swap(object owner, List<ICondition> members, int index, Condition original, Condition replacement,
            Func<bool> satisfied)
        {
            if (!(bool)_isListening.GetValue(owner)!)
            {
                // Not listening: MetCount / AreMet are computed from the lists on every read.
                members[index] = replacement;
                return;
            }
            bool was = satisfied();
            EventHandler<ConditionMetEventArgs> handler = Handler(owner);
            original.Met -= handler;
            members[index] = replacement;
            replacement.Met += handler;
            Recount(owner, was, satisfied);
        }

        public void Append(object owner, List<ICondition> members, Condition condition, Func<bool> satisfied)
        {
            if (!(bool)_isListening.GetValue(owner)!)
            {
                // Not listening: OnEventSubscribe will subscribe to it and count it like every other member (:117-133).
                members.Add(condition);
                return;
            }
            bool was = satisfied();
            // subscribed so that OnEventUnsubscribed (:135-150), which unsubscribes from every member, stays symmetric
            condition.Met += Handler(owner);
            members.Add(condition);
            Recount(owner, was, satisfied);
        }

        EventHandler<ConditionMetEventArgs> Handler(object owner) => (EventHandler<ConditionMetEventArgs>)Delegate.CreateDelegate(
            typeof(EventHandler<ConditionMetEventArgs>), owner, _handler);

        /// <summary>Recomputes the owner's count and raises its event if the state differs from <paramref name="was"/>.</summary>
        void Recount(object owner, bool was, Func<bool> satisfied)
        {
            _metCount.SetValue(owner, (int)_computeMetCount.Invoke(owner, null)!);
            bool now = satisfied();
            if (now != was)
                ((EventHandler<ConditionMetEventArgs>?)_event.GetValue(owner))?.Invoke(owner, new ConditionMetEventArgs(now));
        }
    }
}
