using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Statistics;
using GamesByMalcs.Melvor2.Core;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.GameMenus;
using GamesByMalcs.Melvor2.Saves;
using Godot;
using MelvorModLoader;
using Environment = System.Environment;

namespace CombatOnlyGameModes.Features;

/// <summary>
/// Hardcore Combat Only: when the character dies its save is deleted everywhere the game keeps it (local file and
/// its Steam cloud copy, Melvor cloud, rolling backups) and the player is put back on the main menu without the game
/// saving again. The death is written to modes.json first, so a copy that survives (a save copy, a backup, a cloud
/// copy coming back) is caught again when it is opened and on every main menu (Permadeath.MainMenu.cs).
///
/// A death is noticed four ways, any one is enough: at Start the store's death mark and the save's death count (a
/// death during the offline progress at load happens before Start); while running the combat death event and the
/// death count. Those handlers can run on the offline-progress thread, so they only note the death; everything
/// else happens once per session in a Frame handler (main thread, game idle).
///
/// Every delete goes through <see cref="GuardedDelete"/> (Permadeath.Deletion.cs), which checks on its own that the
/// save belongs to a Hardcore character that died. A file named permadeath.dryrun in the mod folder makes the whole
/// feature harmless: it logs what it would delete, deletes nothing and marks nothing.
/// </summary>
public sealed partial class Permadeath : IFeature
{
    const string DeathsStatisticId = "MelvorBase:CombatPlayerDeaths";
    /// <summary>How long the deletes may take before the player is sent to the main menu anyway (the rest is retried there).</summary>
    const long DeleteTimeoutMs = 30_000;
    /// <summary>How long to wait for the main menu before asking again, and how many times to ask.</summary>
    const long LeaveRetryMs = 2_000;
    const int LeaveAttempts = 5;

    enum Phase { Off, Armed, Started, DeletingSave, DeletingBackups, Leaving }

    enum DeathSignal { None, CombatEvent, DeathCount, CountAtStart, MarkedDead }

    /// <summary>One death being carried out.</summary>
    sealed class KillRun
    {
        public required string CharacterName;
        public required string Reason;
        public required Guid SaveId;
        public required bool DryRun;
        public required SourcedBackupSave[] Backups;
        public required MethodInfo Leave;
        public DeleteOp? SaveOp;
        public readonly List<DeleteOp> BackupOps = new();
        public readonly List<string> Problems = new();
        public long DeadlineMs;
        public long LeaveAskedMs;
        public int LeaveAttempts;
        public bool GaveUp;
        /// <summary>Set when the save is left alone (one-owner rule): why, in the player's words.</summary>
        public string? Undeletable;
    }

    // Written by the death handlers on any thread, read by the Frame handler; all under _deathGate.
    readonly object _deathGate = new();
    DeathSignal _signal;
    Enemy? _killer;
    double _deathCount;

    // Main thread, for the open character.
    GameSession? _session;
    CombatActionComponent? _action;
    SimpleStatistic? _deaths;
    Phase _phase;
    KillRun? _run;

    public string Name => "Permadeath";

    public bool AppliesTo(GameMode mode) => mode.IsHardcore();

    public void Start(GameSession session)
    {
        EnsureMenuHooks(session.Services);
        _session = session;
        _run = null;
        lock (_deathGate)
        {
            _signal = DeathSignal.None;
            _killer = null;
            _deathCount = 0;
        }
        _phase = Phase.Armed;

        session.Report(Name, IsDryRun(session.Services)
            ? $"DRY RUN ({DryRunMarker} found): a death is logged and ends the session, nothing is deleted"
            : "armed: if this character dies, its save is deleted");
        if (session.SaveId == Guid.Empty)
            session.Report(Name, "the save id could not be read: a death will be reported, nothing can be deleted");

        // (c) while running. Subscribed before the checks below, so no death can fall between them.
        _action = session.Combat.Action;
        _action.PlayerDied += OnPlayerDied;   // decomp Entities.Combat\CombatActionComponent.cs:101, raised at :510
        if (session.Game.Data.TryGetObject<SimpleStatistic>(DeathsStatisticId, out SimpleStatistic? deaths))
        {
            _deaths = deaths;
            // +1 on every Player.Died (Entities.Combat.Statistics\PlayerDeathsStatistic.cs:26-32, ValueStatistic.cs:35-58)
            deaths.ValueChanged += OnDeathCountChanged;
        }
        else
        {
            session.Report(Name, $"the statistic {DeathsStatisticId} was not found (game updated?): only the combat death event is watched");
        }

        // (a) killed before: this save came back through a copy, a backup or the cloud
        if (session.Services.Store.IsDead(session.CharacterKey))
            Note(DeathSignal.MarkedDead, null, 0);
        // (b) died before Start (offline progress at load, or while the mod was not loaded); the mod creates every
        // Hardcore character itself, so its count starts at 0
        else if (_deaths is { Value: > 0.0 } counted)
            Note(DeathSignal.CountAtStart, null, counted.Value);

        session.Frame += OnFrame;
    }

    public void Stop(GameSession session)
    {
        if (_action != null) _action.PlayerDied -= OnPlayerDied;
        if (_deaths != null) _deaths.ValueChanged -= OnDeathCountChanged;
        session.Frame -= OnFrame;
        if (_run != null && _phase is Phase.DeletingSave or Phase.DeletingBackups)
        {
            // closed under the deletes (the game was quit?): keep logging what they did; the main menu does the rest
            session.Log($"{Name}: the character was closed while its save was being deleted; whatever is left is deleted from the main menu.");
            if (_run.SaveOp != null) _menuOps.Add(_run.SaveOp);
            _menuOps.AddRange(_run.BackupOps);
        }
        _action = null;
        _deaths = null;
        _session = null;
        _run = null;
        _phase = Phase.Off;
        // _notice is kept on purpose: OnMainMenu shows it
    }

    // ---- noticing a death: any thread, nothing but fields ----

    void OnPlayerDied(object? sender, PlayerDiedEventArgs e) =>
        // the enemy is still set here: TryStop comes after the event (CombatActionComponent.cs:510-511)
        Note(DeathSignal.CombatEvent, (sender as CombatActionComponent)?.Enemy.Enemy, 0);

    void OnDeathCountChanged(object? sender, ValueChangedEventArgs<double> e)
    {
        if (e.NewValue > e.OldValue) Note(DeathSignal.DeathCount, _action?.Enemy.Enemy, e.NewValue);
    }

    void Note(DeathSignal signal, Enemy? killer, double count)
    {
        lock (_deathGate)
        {
            if (_signal != DeathSignal.None) return;   // the first signal tells the story; one death is enough
            _signal = signal;
            _killer = killer;
            _deathCount = count;
        }
    }

    // ---- carrying it out: main thread ----

    void OnFrame()
    {
        GameSession? session = _session;
        if (session == null) return;
        try
        {
            switch (_phase)
            {
                case Phase.Armed:
                    DeathSignal signal;
                    Enemy? killer;
                    double count;
                    lock (_deathGate)
                    {
                        signal = _signal;
                        killer = _killer;
                        count = _deathCount;
                    }
                    if (signal != DeathSignal.None) BeginKill(session, DescribeDeath(signal, killer, count));
                    break;
                case Phase.DeletingSave or Phase.DeletingBackups:
                    PumpDeletes(session, _run!);
                    break;
                case Phase.Leaving:
                    PumpLeave(session, _run!);
                    break;
            }
        }
        catch (Exception e)   // kept here rather than letting the session drop the handler: the character must still be left
        {
            session.Log($"{Name}: {e}");
            if (_run is { } run && _phase != Phase.Leaving)
            {
                // the save can no longer be written (StopSaving ran when the run was made): leave anyway
                run.Problems.Add("error: " + e.Message);
                session.Report(Name, $"ERROR while carrying out the death ({e.Message}); leaving for the main menu");
                StartLeaving(session, run);
            }
            else if (_run == null)
            {
                _phase = Phase.Started;
                session.Report(Name, $"ERROR before anything was deleted: {e.Message}");
            }
        }
    }

    void BeginKill(GameSession session, string reason)
    {
        _phase = Phase.Started;   // I5: whatever happens below, this session never begins a second time
        ModeStore store = session.Services.Store;
        session.Report(Name, $"{session.CharacterName} died. {reason}");

        // I2: everything that made this feature start, read again now
        if (CheckSession(session) is { } refusal)
        {
            Abort(session, refusal);
            return;
        }
        // Everything below decides from modes.json; while it cannot be read nothing happens (GetMode in CheckSession
        // answers from the last good read, the other queries fail closed).
        if (!store.IsReadable)
        {
            Abort(session, "modes.json cannot be read right now", TriedAgain);
            return;
        }

        // Fail closed: every private game member the sequence needs is found before anything is changed.
        MethodInfo leave;
        try { leave = ModeChangeRequestMethod(); }
        catch (Exception e)
        {
            Abort(session, e.Message);
            return;
        }

        // I1, one owner: the save must be recorded under this character alone, or it is not deleted. It normally is,
        // from before Start (SessionWatcher.Open: SetMode / RememberSave).
        Ownership ownership = CheckOwnership(store, session.SaveId, session.CharacterKey, out long otherKey);
        if (ownership != Ownership.Sole)
        {
            string problem = DescribeOwnership(ownership, session.SaveId, otherKey);
            // Already dead on disk (IsDead is false while the file cannot be read): its save cannot be deleted
            // safely, but the character must not stay playable either. Nothing is deleted; the game leaves without
            // saving and the player is asked to delete the save.
            if (ownership != Ownership.Unreadable && store.IsDead(session.CharacterKey))
            {
                LeaveUndeletable(session, reason, leave, ownership, problem);
                return;
            }
            // a first death: nothing happens (no mark, no delete, no leaving)
            Abort(session, problem, ownership == Ownership.Unreadable ? TriedAgain : null);
            return;
        }

        SourcedBackupSave[] backups;
        try
        {
            backups = BackupsOf(session.SaveId);
            foreach (SourcedBackupSave backup in backups) BackupDeleteMethod(backup.Source);
        }
        catch (Exception e)
        {
            Abort(session, e.Message);
            return;
        }

        bool dryRun = IsDryRun(session.Services);
        if (!dryRun)
        {
            // a. The death mark first, on disk: should anything below fail or the game be killed, opening any copy of
            // this character again, and every main menu, finish the job. No durable death record, no delete:
            // I3: MarkDead throws for a character that is not Hardcore Combat Only, and returns false when the mark
            // could not be written; either way nothing at all happens.
            bool marked;
            try { marked = store.MarkDead(session.CharacterKey, reason); }
            catch (Exception e)
            {
                Abort(session, $"INCONSISTENT: the mode store refused to mark this character dead ({e.Message})");
                return;
            }
            if (!marked)
            {
                Abort(session, "could not write the death to modes.json", TriedAgain);
                return;
            }
            if (!store.IsDead(session.CharacterKey))
            {
                Abort(session, "the death mark is not in modes.json after writing it (see the log)", TriedAgain);
                return;
            }
        }

        var run = new KillRun
        {
            CharacterName = session.CharacterName, Reason = reason, SaveId = session.SaveId, DryRun = dryRun,
            Backups = backups, Leave = leave,
        };
        _run = run;

        // b. From here on the game cannot write this save any more.
        StopSaving(session);

        if (dryRun)
        {
            LogWouldDelete(session, run);
            StartLeaving(session, run);
            return;
        }

        // c. The save in every source that holds it, then (PumpDeletes) its rolling backups.
        run.DeadlineMs = Environment.TickCount64 + DeleteTimeoutMs;
        run.SaveOp = GuardedDelete(session.Services, DeleteRequest.ForSession(session));
        _phase = Phase.DeletingSave;
        PumpDeletes(session, run);   // a save held only locally is gone already
    }

    /// <summary>I2 at the moment of the death: null while everything still says Hardcore Combat Only.</summary>
    static string? CheckSession(GameSession session)
    {
        if (!session.IsActive) return "the character is already closed";
        if (!session.Mode.IsHardcore()) return $"the character is {session.Mode.DisplayName()}";
        if (session.CharacterKey == 0) return "the character has no creation date";
        if (session.SaveId == Guid.Empty) return "the save id is unknown (game updated?)";
        GameMode stored = session.Services.Store.GetMode(session.CharacterKey);
        return stored.IsHardcore() ? null : $"modes.json now says {stored.DisplayName()}";
    }

    /// <summary>Why an abort is not final: the death count is in the save (the autosave was left running) or the mark is.</summary>
    const string TriedAgain = "it will be tried again when the character is opened next";

    /// <summary>Nothing was changed: no mark, no delete, no leaving, the autosave untouched.</summary>
    void Abort(GameSession session, string why, string? then = null)
    {
        _phase = Phase.Started;
        session.Report(Name, $"NOT CARRIED OUT: {why} — nothing was deleted{(then != null ? "; " + then : "")}.");
    }

    /// <summary>
    /// The character is dead on disk, but its save fails the one-owner rule: e.g. its save slot was reused by the game
    /// for a fresh character (a backup picked after the main save was gone, Main.cs:362-366) and is now listed under
    /// two characters, and the dead character's data was brought back into it. It must not stay playable, yet its save
    /// cannot be deleted safely. Nothing is deleted and no delete is reachable from here: the run goes straight to
    /// Leaving. The game stops saving, leaves without saving, and the notice asks the player to delete the save.
    /// </summary>
    void LeaveUndeletable(GameSession session, string reason, MethodInfo leave, Ownership ownership, string problem)
    {
        var run = new KillRun
        {
            CharacterName = session.CharacterName, Reason = reason, SaveId = session.SaveId,
            DryRun = IsDryRun(session.Services), Backups = [], Leave = leave,
            Undeletable = PlayerWords(ownership),
        };
        _run = run;
        session.Report(Name, $"{session.CharacterName} is dead, but {problem}: nothing is deleted. Leaving without saving; "
            + "the player is asked to delete the save on the main menu.");
        StopSaving(session);
        StartLeaving(session, run);
    }

    /// <summary>
    /// Stops the game's ticking and autosaving (GameDriver.Unbind, GameDriver.cs:119-136, 152-189), then clears the
    /// active save id (SaveManager.ClearActiveSaveId, SaveManager.cs:193-198). Every way the game writes a save needs
    /// that id and throws without it (SaveManager.cs:200-233, Game.cs:426-452): an autosave timer or cloud save that
    /// still fires, the pause menu's Save or Main Menu, the save on quitting. The game calls both again when it leaves
    /// the character (Main.cs:287-297); both are no-ops the second time. Never throws: it runs again on every retry
    /// to leave, which must reach its limit whatever the game does.
    /// </summary>
    void StopSaving(GameSession session)
    {
        // without the driver the game ticks on and its autosave timer throws every 10 s; it still cannot write
        try
        {
            if (FindGameDriver(session.Services) is { } driver) driver.Unbind();
            else session.Report(Name, "the game's autosave driver was not found; the save is protected by the cleared save id alone");
        }
        catch (Exception e) { session.Report(Name, $"stopping the autosave failed ({e.Message}); the save is protected by the cleared save id alone"); }
        try { SaveManager.ClearActiveSaveId(); }
        catch (Exception e) { session.Report(Name, $"clearing the active save id failed ({e.Message}): the game may still save this character"); }
    }

    static GameDriver? FindGameDriver(ModServices services)
    {
        Main? main = services.Ctx.Tree.CurrentScene as Main ?? GameAccess.FindNode<Main>();
        if (main != null)
        {
            // Main.GameDriver is a private exported property (decomp GamesByMalcs.Melvor2\Main.cs:812-813)
            try { return Reflect.Get<Main, GameDriver>(main, "GameDriver"); }
            catch (GameMemberMissingException e) { services.Log($"Permadeath: {e.Message} Looking for the node instead."); }
        }
        return GameAccess.FindNode<GameDriver>();
    }

    void PumpDeletes(GameSession session, KillRun run)
    {
        ModServices services = session.Services;
        bool late = Environment.TickCount64 > run.DeadlineMs;
        if (_phase == Phase.DeletingSave)
        {
            if (!run.SaveOp!.IsDone && !late) return;
            LogOutcome(services, run.SaveOp, run.Problems);
            foreach (SourcedBackupSave backup in run.Backups)
                run.BackupOps.Add(GuardedDelete(services, DeleteRequest.ForSession(session, backup)));
            // the game's backup lists do not see these deletes: the main menu reads them again before its first sweep
            _refreshBackups |= run.Backups.Length > 0;
            _phase = Phase.DeletingBackups;
        }
        if (!late && run.BackupOps.Any(op => !op.IsDone)) return;
        foreach (DeleteOp op in run.BackupOps) LogOutcome(services, op, run.Problems);

        // whatever is still running is logged when it ends (Permadeath.MainMenu.cs)
        if (!run.SaveOp!.IsDone) _menuOps.Add(run.SaveOp);
        _menuOps.AddRange(run.BackupOps.Where(op => !op.IsDone));

        session.Report(Name, run.Problems.Count == 0
            ? $"deleted save {run.SaveId} and {run.Backups.Length} backups"
            : $"deleted with {run.Problems.Count} problems (see the log); the main menu tries again");
        StartLeaving(session, run);
    }

    void LogWouldDelete(GameSession session, KillRun run)
    {
        string sources = SaveManager.StoredSaves.TryGetValue(run.SaveId, out StoredSaves? stored) && stored.HasSave
            ? string.Join(", ", stored.Saves.Keys.Select(SourceName))
            : "nowhere (not saved yet)";
        session.Report(Name, $"DRY RUN: would delete save {run.SaveId}, held by {sources}, and {run.Backups.Length} backups (listed in the log)");
        session.Log($"{Name}: DRY RUN: would delete save {run.SaveId} from {sources}"
            + $" (local files saves\\save_{run.SaveId}.sav and saves\\save_{run.SaveId}.bak)");
        foreach (SourcedBackupSave backup in run.Backups)
            session.Log($"{Name}: DRY RUN: would delete {DescribeBackup(backup)}");
        session.Log($"{Name}: DRY RUN: nothing was marked dead or deleted; the autosave was stopped and the game leaves without saving.");
    }

    // ---- d. back to the main menu, without saving ----

    void StartLeaving(GameSession session, KillRun run)
    {
        _notice = new Notice(run.CharacterName, run.Reason, run.DryRun, run.Problems.Count > 0,
            run.Undeletable != null ? run.SaveId : null, run.Undeletable);
        _phase = Phase.Leaving;
        CountLeaveAttempt(run);
        AskForMainMenu(session, run);
    }

    void PumpLeave(GameSession session, KillRun run)
    {
        // the session ends (Stop) as soon as the game screen is gone
        if (run.GaveUp || Environment.TickCount64 - run.LeaveAskedMs < LeaveRetryMs) return;
        if (run.LeaveAttempts >= LeaveAttempts)
        {
            run.GaveUp = true;
            session.Report(Name, "the game did not go back to the main menu: please close the game (this character can no longer be saved)");
            return;
        }
        CountLeaveAttempt(run);   // first: whatever throws below, the next try waits and the limit above is reached
        StopSaving(session);      // offline progress in between binds the autosave driver again (Main.cs:519-528)
        AskForMainMenu(session, run);
    }

    static void CountLeaveAttempt(KillRun run)
    {
        run.LeaveAttempts++;
        run.LeaveAskedMs = Environment.TickCount64;
    }

    /// <summary>
    /// What the game's own "Exit without Saving" button does (GameMenus\GameView.cs:519-522): the view asks Main for
    /// the main menu, Main.LoadNextState (Main.cs:1011-1021, 1060-1074) leaves the character without saving. Main
    /// ignores the request while offline progress runs (Main.cs:264-271); PumpLeave asks again then.
    /// </summary>
    void AskForMainMenu(GameSession session, KillRun run)
    {
        GameView view = session.View;
        if (!GodotObject.IsInstanceValid(view) || !view.IsInsideTree() || view.IsQueuedForDeletion()) return;   // already leaving
        try
        {
            run.Leave.Invoke(view, [new ApplicationModeEventArgs(ApplicationMode.MainMenu)]);
            session.Log($"{Name}: asked the game for the main menu (attempt {run.LeaveAttempts}).");
        }
        catch (Exception e)
        {
            Exception inner = e is TargetInvocationException { InnerException: { } x } ? x : e;
            session.Report(Name, $"asking for the main menu failed: {inner.Message}");
        }
    }

    /// <summary>
    /// ApplicationView.OnModeChangeRequested, protected virtual (decomp GamesByMalcs.Melvor2\ApplicationView.cs:50-53):
    /// raises ModeChangeRequested, which Main handles (Main.cs:977, 1011-1021).
    /// </summary>
    static MethodInfo ModeChangeRequestMethod()
    {
        const string name = "OnModeChangeRequested";
        MethodInfo? method = typeof(ApplicationView).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic,
            null, [typeof(ApplicationModeEventArgs)], null);
        if (method == null || method.ReturnType != typeof(void))
            throw new GameMemberMissingException($"{typeof(ApplicationView).FullName}.{name}",
                method == null ? "no such method" : $"it returns {method.ReturnType.Name}");
        return method;
    }

    // ---- words ----

    static string DescribeDeath(DeathSignal signal, Enemy? killer, double count) => signal switch
    {
        DeathSignal.MarkedDead => "It had already died: this save came back through a copy, a backup or a cloud sync.",
        DeathSignal.CountAtStart => $"It died while the game was closed or catching up on offline progress ({count:0} death(s) in the save).",
        _ => killer != null ? $"Killed by {EnemyName(killer)}." : "Died in combat.",
    };

    static string EnemyName(Enemy enemy)
    {
        try { return enemy.DisplayName.Text; }   // TranslationServer: main thread (Localization\LocalizedString.cs:25)
        catch (Exception) { return enemy.Id; }
    }
}
