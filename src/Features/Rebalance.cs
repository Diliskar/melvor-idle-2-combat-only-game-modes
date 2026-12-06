using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CombatOnlyGameModes.Core;

namespace CombatOnlyGameModes.Features;

/// <summary>
/// The "Rebalance" switch, set per character (<see cref="ModeStore.GetRebalance"/>: the tick box on the new-character
/// screen or the button in the status window): a combat-only character with it on gets the added enemy drops and the
/// re-pointed bank-slot requirements of <see cref="RebalanceTable"/>. With it off nothing in the game data is touched.
/// It is read once when the character opens, so a change applies the next time the character is opened.
/// <c>rebalance.test</c> in the mod folder (honoured only for a character whose Rebalance is on) is a developer tool
/// that adds the test table on top.
///
/// Runs after the RequirementRelaxer, which does not visit shop purchases (RelaxShopRequirements is false). A missing
/// enemy, item, purchase, skill or game member skips that one entry or sub-step and is reported; nothing throws out
/// of Start. Each character gets freshly parsed data, so nothing needs undoing in Stop; applying twice to the same
/// data objects changes nothing.
/// </summary>
public sealed partial class Rebalance : IFeature
{
    const string TestMarker = "rebalance.test";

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

        string folder = session.Services.Ctx.Directory;
        bool testMode = File.Exists(Path.Combine(folder, TestMarker));
        session.Report(Name, testMode ? $"on, TEST MODE ({TestMarker} found)" : "on");
        if (!testMode && NearMissLine(session, folder, TestMarker) is { } testNearMiss)
            session.Report(Name, testNearMiss);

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

    /// <summary>
    /// When the marker is missing but a file named like it with something after it is there (Explorer hiding a
    /// ".txt" extension makes <c>rebalance.test.txt</c>), a line saying so; else null. Only the exact name counts:
    /// the file names are permanent. Never throws: a folder that cannot be listed gives null.
    /// </summary>
    string? NearMissLine(GameSession session, string folder, string marker)
    {
        try
        {
            string? found = Directory.EnumerateFiles(folder, marker + ".*")
                .Select(Path.GetFileName)
                .FirstOrDefault(n => n is not null && !string.Equals(n, marker, StringComparison.OrdinalIgnoreCase));
            if (found is null) return null;
            return $"found {found}: the file must be named exactly {marker}" +
                $" (Windows may be hiding a {Path.GetExtension(found)} extension)";
        }
        catch (Exception e)
        {
            session.Log($"{Name}: could not list {folder} to look for a misnamed {marker}: {e}");
            return null;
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
