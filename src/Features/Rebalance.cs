using System;
using System.Collections.Generic;
using System.Linq;
using CombatOnlyGameModes.Core;

namespace CombatOnlyGameModes.Features;

/// <summary>
/// The "Rebalance" switch, set per character (<see cref="ModeStore.GetRebalance"/>: the tick box on the new-character
/// screen or the button in the status window): a combat-only character with it on gets the added enemy drops and the
/// re-pointed bank-slot requirements of <see cref="RebalanceTable"/>. With it off nothing in the game data is touched.
/// It is read once when the character opens, so a change applies the next time the character is opened.
///
/// Runs after the RequirementRelaxer, which does not visit shop purchases (RelaxShopRequirements is false). A missing
/// enemy, item, purchase, skill or game member skips that one entry or sub-step and is reported; nothing throws out
/// of Start. Each character gets freshly parsed data, so nothing needs undoing in Stop; applying twice to the same
/// data objects changes nothing.
///
/// The drops alone are also added earlier, when the game screen enters the tree, so the offline progress worked out
/// at load has them (Rebalance.Early.cs); Start then finds them in place.
/// </summary>
public sealed partial class Rebalance : IFeature
{
    /// <summary>How many skipped ids a status line names; the log has all of them.</summary>
    const int ShownSkips = 3;

    /// <summary>
    /// Ends every line about a game member or id that is not there, so the log can be searched for it (AGENTS.md,
    /// "Verifying a change").
    /// </summary>
    const string GameUpdated = "The game was updated?";

    /// <summary>A skip because an id from the table is not in the game data; the reason ends with <see cref="GameUpdated"/>.</summary>
    static string Missing(string what) => $"no such {what}. {GameUpdated}";

    static bool IsMissing(string reason) => reason.EndsWith(GameUpdated, StringComparison.Ordinal);

    public string Name => "Rebalance";

    public bool AppliesTo(GameMode mode) => mode.IsCombatOnly();

    public void Start(GameSession session)
    {
        try { Apply(session); }
        catch (Exception e)   // every step catches its own failures; this is the last line of defence
        {
            session.Report(Name, $"FAILED (see log): {e.Message}");
            session.Log($"{Name}: failed: {e}");
        }
    }

    public void Stop(GameSession session) { }

    void Apply(GameSession session)
    {
        // read once per opened character, from modes.json on disk
        if (!session.Services.Store.GetRebalance(session.CharacterKey))
        {
            session.Report(Name, "off");
            session.Report(Name, "to turn it on, use the Rebalance button in this window and reopen the character");
            return;
        }

        session.Report(Name, "on");

        RebalanceTable table = RebalanceTable.Real;
        IReadOnlyList<string> problems = table.Validate();
        if (problems.Count > 0)
        {
            session.Report(Name, $"table INVALID, nothing applied: {problems.Count} problem(s), first: {problems[0]}");
            foreach (string problem in problems) session.Log($"{Name}: table problem: {problem}");
            return;
        }

        // Separate, so one sub-step failing never stops the other.
        Step(session, "drops", () => ApplyDrops(session, table.Pools));
        Step(session, "bank slots", () => ApplyBankMoves(session, table.BankMoves));
    }

    void Step(GameSession session, string what, Action step)
    {
        try { step(); }
        catch (Exception e)
        {
            session.Report(Name, $"{what} FAILED (see log): {e.Message}");
            session.Log($"{Name}: {what} failed: {e}");
        }
    }

    /// <summary>
    /// "N {what}" plus "already in place" and the skipped entries, shortened; every skip is in the log already. Ends
    /// with <see cref="GameUpdated"/> when an entry was skipped because an id is not in the game data.
    /// </summary>
    static string Summary(int done, string what, int alreadyThere, IReadOnlyList<(string Label, string Reason)> skipped)
    {
        string line = $"{done} {what}";
        if (alreadyThere > 0) line += $" ({alreadyThere} already in place)";
        if (skipped.Count == 0) return line + ", nothing skipped";
        string shown = string.Join(", ", skipped.Take(ShownSkips).Select(s => s.Label));
        if (skipped.Count > ShownSkips) shown += $", +{skipped.Count - ShownSkips} more (see log)";
        line += $", {skipped.Count} skipped: {shown}";
        return skipped.Any(s => IsMissing(s.Reason)) ? $"{line}. {GameUpdated}" : line;
    }
}
