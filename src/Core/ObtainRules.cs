using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatOnlyGameModes.Core;

// Compiled into the unit tests too: no Godot, game or loader types in this file.

/// <summary>The kinds of things a combat-only character can or cannot get to.</summary>
public enum NodeKind { Item, Area, Enemy, Dungeon, Purchase, QuestStep, SlayerMaster }

public readonly record struct ObtainNode(NodeKind Kind, string Id);

/// <summary>What has to be true for something to be obtainable. The text is only asked for when it is shown.</summary>
public abstract class Need
{
    public static Need None { get; } = new AllOf([]);
    public static Need All(IEnumerable<Need> parts) => new AllOf(parts.ToArray());
    public static Need All(params Need[] parts) => new AllOf(parts);
    /// <summary>At least one of them; with no parts it is never met.</summary>
    public static Need Any(IEnumerable<Need> parts) => new AnyOf(parts.ToArray());
    public static Need Any(params Need[] parts) => new AnyOf(parts);
    public static Need Never(Func<string> label) => new Leaf(null, label);
    public static Need Has(ObtainNode node, Func<string> label) => new Leaf(node, label);

    internal abstract bool Met(IReadOnlySet<ObtainNode> reached);
    /// <summary>The texts of what is missing; nothing when the need is met.</summary>
    internal abstract IEnumerable<string> Missing(IReadOnlySet<ObtainNode> reached);

    sealed class Leaf(ObtainNode? node, Func<string> label) : Need
    {
        internal override bool Met(IReadOnlySet<ObtainNode> reached) => node is { } n && reached.Contains(n);
        internal override IEnumerable<string> Missing(IReadOnlySet<ObtainNode> reached) => Met(reached) ? [] : [label()];
    }

    sealed class AllOf(Need[] parts) : Need
    {
        internal override bool Met(IReadOnlySet<ObtainNode> reached)
        {
            foreach (Need part in parts)
                if (!part.Met(reached)) return false;
            return true;
        }

        internal override IEnumerable<string> Missing(IReadOnlySet<ObtainNode> reached) =>
            parts.SelectMany(p => p.Missing(reached)).Distinct();
    }

    sealed class AnyOf(Need[] parts) : Need
    {
        internal override bool Met(IReadOnlySet<ObtainNode> reached)
        {
            foreach (Need part in parts)
                if (part.Met(reached)) return true;
            return false;
        }

        internal override IEnumerable<string> Missing(IReadOnlySet<ObtainNode> reached) => Met(reached) || parts.Length == 0
            ? []
            : [string.Join(" or ", parts.Select(p => string.Join(" and ", p.Missing(reached))).Distinct())];
    }
}

/// <summary>What <see cref="ObtainRules.Solve"/> found to be obtainable.</summary>
public sealed class ObtainResult
{
    readonly HashSet<ObtainNode> _reached;
    internal ObtainResult(HashSet<ObtainNode> reached) => _reached = reached;

    public bool Contains(ObtainNode node) => _reached.Contains(node);
    public bool Met(Need need) => need.Met(_reached);
    public IReadOnlyList<string> Missing(Need need) => need.Missing(_reached).ToArray();
    public int Count(NodeKind kind) => _reached.Count(n => n.Kind == kind);
}

/// <summary>
/// The ways to get to each thing. Something is obtainable when the need of one of its rules is met; a circle of things
/// that only need each other is not.
/// </summary>
public sealed class ObtainRules
{
    readonly List<(ObtainNode Target, Need Need, bool RebalanceOnly)> _rules = new();

    /// <param name="rebalanceOnly">The way exists only with the drops of Rebalance.</param>
    public void Add(ObtainNode target, Need need, bool rebalanceOnly = false) => _rules.Add((target, need, rebalanceOnly));

    public ObtainResult Solve(bool withRebalance)
    {
        var reached = new HashSet<ObtainNode>();
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach ((ObtainNode target, Need need, bool rebalanceOnly) in _rules)
            {
                if ((rebalanceOnly && !withRebalance) || reached.Contains(target) || !need.Met(reached)) continue;
                reached.Add(target);
                changed = true;
            }
        }
        return new ObtainResult(reached);
    }
}
