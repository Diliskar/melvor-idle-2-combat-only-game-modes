using CombatOnlyGameModes.Core;
using Xunit;

namespace CombatOnlyGameModes.Tests;

public class ObtainRulesTests
{
    static ObtainNode Item(string id) => new(NodeKind.Item, id);
    static Need HasItem(string id) => Need.Has(Item(id), () => id);

    [Fact]
    public void A_chain_is_followed_whatever_the_order_of_the_rules()
    {
        var rules = new ObtainRules();
        rules.Add(Item("upgraded"), Need.All(HasItem("cowl"), HasItem("bar")));
        rules.Add(Item("bar"), HasItem("chest"));
        rules.Add(Item("chest"), Need.None);
        rules.Add(Item("cowl"), Need.None);
        Assert.True(rules.Solve(false).Contains(Item("upgraded")));
    }

    [Fact]
    public void A_circle_is_not_obtainable()
    {
        var rules = new ObtainRules();
        rules.Add(Item("a"), HasItem("b"));
        rules.Add(Item("b"), HasItem("a"));
        Assert.Equal(0, rules.Solve(true).Count(NodeKind.Item));
    }

    [Fact]
    public void A_rebalance_way_counts_only_with_rebalance_and_carries_on_down_the_chain()
    {
        var rules = new ObtainRules();
        rules.Add(Item("cowl"), Need.None, rebalanceOnly: true);
        rules.Add(Item("upgraded"), HasItem("cowl"));
        Assert.False(rules.Solve(false).Contains(Item("upgraded")));
        Assert.True(rules.Solve(true).Contains(Item("upgraded")));
    }

    [Fact]
    public void One_open_way_is_enough()
    {
        var rules = new ObtainRules();
        rules.Add(Item("a"), Need.Never(() => "locked"));
        rules.Add(Item("a"), Need.None);
        Assert.True(rules.Solve(false).Contains(Item("a")));
    }

    [Fact]
    public void Missing_names_only_what_is_missing()
    {
        var rules = new ObtainRules();
        rules.Add(Item("have"), Need.None);
        ObtainResult result = rules.Solve(false);
        Need need = Need.All(
            HasItem("have"),
            HasItem("steel"),
            Need.Any(HasItem("x"), Need.All(HasItem("y"), HasItem("z"))),
            Need.Any(HasItem("w"), HasItem("have")),
            HasItem("steel"));
        Assert.False(result.Met(need));
        Assert.Equal(["steel", "x or y and z"], result.Missing(need));
        Assert.Empty(result.Missing(HasItem("have")));
    }

    [Fact]
    public void Any_of_nothing_is_never_met() => Assert.False(new ObtainRules().Solve(false).Met(Need.Any()));
}
