using System;
using System.Collections.Generic;
using System.Linq;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Entities;
using Godot;
using Environment = System.Environment;

namespace CombatOnlyGameModes.Features;

/// <summary>
/// Combat-only modes: every non-combat skill gives no XP and cannot run (its actions are stopped, Farming and
/// Ranching do not tick), it is hidden in both sidebars and in the Shop's categories, bank-slot purchases that still
/// need it are hidden in the Shop (unless bought), and its page is swapped for the Combat page; the onboarding flag is set so Combat, Bank, Shop, Quests and Completion Log open without their skilling
/// requirements.
/// Stop undoes nothing: every opened character gets a fresh Game and UI, and the XP and ticking switches are not saved.
/// </summary>
public sealed partial class SkillLock : IFeature
{
    /// <summary>A burst of the same intervention becomes one status line per this many milliseconds.</summary>
    const long ReportEveryMs = 5000;

    readonly Intervention _stops = new();
    HashSet<GameEntity> _locked = new();
    ActionComponent[] _lockedActions = [];
    GameSession? _session;
    int _mainThreadId;
    bool _running;
    bool _sweepScheduled;
    bool _sweepBroken;
    int _frame;

    public string Name => "Skill lock";

    public bool AppliesTo(GameMode mode) => mode.IsCombatOnly();

    public void Start(GameSession session)
    {
        _session = session;
        _mainThreadId = Environment.CurrentManagedThreadId;   // Start runs on the main thread
        _locked = session.NonCombatSkills.Where(e => e != session.Combat && !session.IsCombatSkill(e)).ToHashSet();
        // every action component of a locked skill, found the way ActiveActionManager finds them (ActiveActionManager.cs:39-53)
        _lockedActions = _locked.SelectMany(e => e.Components.Values.OfType<ActionComponent>()).ToArray();
        _sweepScheduled = false;
        _sweepBroken = false;
        _frame = 0;
        _stops.Reset();
        ResetUi();
        _running = true;

        int xp = 0, stopped = 0, frozen = 0;
        bool xpOk = Try("XP lock", () => xp = DisableXp());
        bool stopOk = Try("stopping actions", () => stopped = StopLockedActions(report: false));
        bool frozenOk = Try("freezing passive skills", () => frozen = FreezePassives());
        session.Report(Name, $"XP gain off for {(xpOk ? xp : "?")}/{_locked.Count} non-combat skills, "
            + $"{(stopOk ? stopped : "?")} actions stopped at start, {(frozenOk ? frozen : "?")} passive components frozen");

        StartUi(session);

        session.Game.ActionManager.ActionStarted += OnActionStarted;
        session.Frame += OnFrame;
    }

    public void Stop(GameSession session)
    {
        _running = false;
        session.Game.ActionManager.ActionStarted -= OnActionStarted;
        session.Frame -= OnFrame;
        _session = null;
        _lockedActions = [];
        ResetUi();
    }

    // ---- skills ----

    int DisableXp()
    {
        int done = 0;
        foreach (GameEntity entity in _locked)
        {
            if (entity is not ILeveledEntity<ExperienceComponent> leveled) continue;
            // not saved (ExperienceComponent.cs:50-53 sets BaseExperience.DisableXpGain), so it is set every session;
            // every XP grant goes through BaseExperience.AddRawXp, which adds nothing while it is set (BaseExperience.cs:116-124)
            leveled.Experience.ToggleXpGain(false);
            done++;
        }
        return done;
    }

    int FreezePassives()
    {
        int done = 0;
        // Farming (Passive, GrainMill) and Ranching (Passive): PassiveComponent.Tick does nothing while DisableTicking
        // is set (PassiveComponent.cs:13, 19-26), the switch the debug menu uses (DebugMenu.cs:665-675)
        foreach (GameEntity entity in _locked)
            foreach (PassiveComponent passive in entity.Components.Values.OfType<PassiveComponent>())
            {
                passive.DisableTicking = true;
                done++;
            }
        return done;
    }

    /// <summary>True only for an action of one of the 17 non-combat skills; combat's own action never is.</summary>
    bool IsLocked(ActionComponent action) => action.Entity != _session?.Combat && _locked.Contains(action.Entity);

    /// <summary>Main thread, game not computing offline progress. Stops every started action of a non-combat skill.</summary>
    int StopLockedActions(bool report)
    {
        int stopped = 0;
        foreach (ActionComponent action in _lockedActions)
        {
            if (!action.IsStarted || !IsLocked(action)) continue;
            // only this action: ActiveActionManager.TryStopActive would stop combat too (ActiveActionManager.cs:26-37);
            // force, because CanStop may refuse mid-action (ActionComponent.cs:100-112)
            action.TryStop(force: true);
            stopped++;
            if (report) _stops.Add(action.Entity.LocalId);
        }
        return stopped;
    }

    /// <summary>
    /// Raised inside ActionComponent.TryStart once the action has started (ActionComponent.cs:77-92 -> ActiveActionManager.cs:68-75):
    /// on the main thread for the player's clicks, on the game's worker thread during offline progress. A start
    /// cannot be refused, and stopping it in here would run the ActionStopped handlers before the remaining
    /// ActionStarted/Started handlers (sidebars, footer, trackers), which would then show a running action. So the stop
    /// is deferred to the end of the frame; off the main thread nothing is touched and the next frame's sweep stops it.
    /// </summary>
    void OnActionStarted(object? sender, ActionStartedEventArgs e)
    {
        if (!_running || !IsLocked(e.Action)) return;
        if (Environment.CurrentManagedThreadId != _mainThreadId || _sweepScheduled) return;
        _sweepScheduled = true;
        Callable.From(DeferredSweep).CallDeferred();
    }

    void DeferredSweep()
    {
        _sweepScheduled = false;
        // the loader's test for offline progress: the game pauses the tree while its worker thread ticks
        if (!_running || _sweepBroken || MelvorModLoader.GameAccess.IsComputingOffline) return;
        Guard(ref _sweepBroken, "stopping actions", () => StopLockedActions(report: true));
    }

    void OnFrame()
    {
        if (!_running || _session == null) return;
        _frame++;
        // a handful of bool reads; also catches what started during offline progress or slipped past the event
        if (!_sweepBroken) Guard(ref _sweepBroken, "stopping actions", () => StopLockedActions(report: true));
        FrameUi(_frame);
        _stops.ReportIfDue(_session, Name, last => $"stopped {last} action");
    }

    // ---- helpers ----

    /// <summary>Runs one start step; a failure (most likely a missing game member) is reported and skips only that step.</summary>
    bool Try(string step, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e)
        {
            _session!.Report(Name, $"{step} skipped: {e.Message}");
            _session.Log($"{Name}: {step} failed: {e}");
            return false;
        }
    }

    /// <summary>Runs one per-frame step; the first failure is reported and switches that step off for the session.</summary>
    void Guard(ref bool broken, string step, Action action)
    {
        try { action(); }
        catch (Exception e)
        {
            broken = true;
            _session?.Report(Name, $"{step} switched off: {e.Message}");
            _session?.Log($"{Name}: {step} failed: {e}");
        }
    }

    /// <summary>A counter for one kind of later intervention, reported at most every <see cref="ReportEveryMs"/>.</summary>
    sealed class Intervention
    {
        int _count;
        int _reported;
        long _reportedAt;
        string _last = "";

        public void Reset() => (_count, _reported, _reportedAt, _last) = (0, 0, 0, "");

        public void Add(string what, int n = 1)
        {
            _count += n;
            _last = what;
        }

        public void ReportIfDue(GameSession session, string feature, Func<string, string> line)
        {
            if (_count == _reported) return;
            long now = Environment.TickCount64;
            if (_reported > 0 && now - _reportedAt < ReportEveryMs) return;
            session.Report(feature, $"{line(_last)} ({_count} so far)");
            _reported = _count;
            _reportedAt = now;
        }
    }
}
