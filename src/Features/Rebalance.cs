using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CombatOnlyGameModes.Core;

namespace CombatOnlyGameModes.Features;

/// <summary>
/// The "Rebalance" switch: with an empty file <c>rebalance.enabled</c> in the mod folder, combat-only characters get
/// the added enemy drops and the re-pointed bank-slot requirements of <see cref="RebalanceTable"/>. Without the file
/// nothing in the game data is touched. <c>rebalance.test</c> (honoured only together with <c>rebalance.enabled</c>)
/// is a developer tool that adds the test table on top.
///
/// Runs after the RequirementRelaxer, which does not visit shop purchases (RelaxShopRequirements is false). A missing
/// enemy, item, purchase, skill or game member skips that one entry or sub-step and is reported; nothing throws out
/// of Start. Each character gets freshly parsed data, so nothing needs undoing in Stop; applying twice to the same
/// data objects changes nothing.
/// </summary>
public sealed partial class Rebalance : IFeature
{
    const string EnabledMarker = "rebalance.enabled";
    const string TestMarker = "rebalance.test";

    /// <summary>How many skipped ids a status line names; the log has all of them.</summary>
    const int ShownSkips = 3;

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
        string folder = session.Services.Ctx.Directory;
        if (!File.Exists(Path.Combine(folder, EnabledMarker)))
        {
            session.Report(Name, "off");
            session.Report(Name, $"to turn it on, create an empty file {EnabledMarker} in the mod folder and reopen the character");
            return;
        }

        bool testMode = File.Exists(Path.Combine(folder, TestMarker));
        session.Report(Name, testMode ? $"on, TEST MODE ({TestMarker} found)" : "on");

        RebalanceTable table = RebalanceTable.Effective(testMode);
        IReadOnlyList<string> problems = table.Validate();
        if (problems.Count > 0)
        {
            session.Report(Name, $"table INVALID, nothing applied: {problems.Count} problem(s), first: {problems[0]}");
            foreach (string problem in problems) session.Log($"{Name}: table problem: {problem}");
            return;
        }

        // Separate, so one sub-step failing never stops the other.
        Step(session, "drops", () => ApplyDrops(session, table.Drops));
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

    /// <summary>"N {what}" plus "already in place" and the skipped entries, shortened; every skip is in the log already.</summary>
    static string Summary(int done, string what, int alreadyThere, IReadOnlyList<string> skipped)
    {
        string line = $"{done} {what}";
        if (alreadyThere > 0) line += $" ({alreadyThere} already in place)";
        if (skipped.Count == 0) return line + ", nothing skipped";
        string shown = string.Join(", ", skipped.Take(ShownSkips));
        if (skipped.Count > ShownSkips) shown += $", +{skipped.Count - ShownSkips} more (see log)";
        return line + $", {skipped.Count} skipped: {shown}";
    }
}
