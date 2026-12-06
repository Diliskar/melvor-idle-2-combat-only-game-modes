using System;
using System.Collections.Generic;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Statistics;
using GamesByMalcs.Melvor2.Core;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.GameMenus;
using GamesByMalcs.Melvor2.Saves;
using Godot;
using MelvorModLoader;

namespace CombatOnlyGamemodes.Core;

/// <summary>
/// Notices a character being opened and closed, works out its mode and runs the features for it.
///
/// Hook: the game's public <c>Main.StateChanged</c> (decomp Main.cs:831-852), the same one the game's own
/// PresenceManager uses. <c>Main.LoadNextState</c> (Main.cs:1060-1074) raises it on the main thread after the new
/// state's Entry: for a character that is after the save was loaded or created on the loading thread
/// (Main.cs:299-375) and after the game screen joined the tree (Main.cs:64-74), but before the game's first save, so
/// <c>SaveManager.HasSaveInActiveId</c> is still false for a new character (together with a fresh creation date and
/// an unknown key, see <see cref="ModeStore.IsNewCharacter"/>). Entry may already have started offline
/// progress on a worker thread (Main.cs:273-285, 497-517), so only cheap reads happen at that moment; the features
/// are started on the next <c>ctx.Frame</c>, which the loader does not raise while offline progress runs.
/// </summary>
public sealed class SessionWatcher
{
    static readonly TimeSpan PendingMaxAge = TimeSpan.FromMinutes(5);
    const string CharacterCreationDateId = "MelvorBase:CharacterCreationDate";
    const string CombatEntityId = "MelvorBase:Combat";

    readonly ModServices _services;
    readonly IReadOnlyList<IFeature> _features;
    readonly List<IFeature> _started = new();
    readonly List<string> _problems = new();
    readonly object _deferredGate = new();
    (IApplicationState? Old, IApplicationState New)? _deferred;
    Main? _main;
    GameSession? _session;
    bool _startPending;
    int _frame;
    bool _mainMissingLogged;

    public SessionWatcher(ModServices services, IReadOnlyList<IFeature> features)
    {
        _services = services;
        _features = features;
    }

    /// <summary>The open character, or null on the main menu.</summary>
    public GameSession? Current => _session is { IsActive: true } ? _session : null;

    /// <summary>Errors outside a session (main menu calls, the hook itself), newest last.</summary>
    public IReadOnlyList<string> Problems => _problems;

    public void Attach()
    {
        _services.Ctx.Frame += OnFrame;
        TryFindMain();
    }

    // ---- hook ----

    void TryFindMain()
    {
        try
        {
            _main = _services.Ctx.Tree.CurrentScene as Main ?? GameAccess.FindNode<Main>();
            if (_main == null)
            {
                if (_frame > 600 && !_mainMissingLogged)
                {
                    _mainMissingLogged = true;
                    Problem("The game's Main node was not found: characters are not detected. The game was updated?");
                }
                return;
            }
            _main.StateChanged += OnStateChanged;
            _services.Log($"Watching characters through Main.StateChanged (state now: {_main.State?.Mode}).");
            if (_main.State is { } state) HandleState(null, state, late: true);
        }
        catch (Exception e) { Problem("Could not hook the game's state changes: " + e); }
    }

    void OnStateChanged(object? sender, ValueChangedEventArgs<IApplicationState> e)
    {
        // Main.LoadNextState continues on the main thread; should that ever change, only note it here.
        if (OS.GetThreadCallerId() != OS.GetMainThreadId())
        {
            lock (_deferredGate) _deferred = (e.OldValue, e.NewValue);
            return;
        }
        try { HandleState(e.OldValue, e.NewValue, late: false); }
        catch (Exception ex) { Problem("Handling a state change failed: " + ex); }
    }

    void OnFrame()
    {
        try
        {
            _frame++;
            if (_main == null && _frame % 30 == 0) TryFindMain();

            (IApplicationState? Old, IApplicationState New)? deferred;
            lock (_deferredGate) { deferred = _deferred; _deferred = null; }
            if (deferred is { } d) HandleState(d.Old, d.New, late: true);

            if (_session == null) return;
            if (!GodotObject.IsInstanceValid(_session.View) || !_session.View.IsInsideTree())
            {
                Close("the game screen is gone");
                return;
            }
            if (_startPending)
            {
                _startPending = false;
                StartFeatures();
            }
            _session?.RaiseFrame();
        }
        catch (Exception e) { Problem("Frame: " + e); }   // never let the loader switch the whole mod off
    }

    void HandleState(IApplicationState? old, IApplicationState now, bool late)
    {
        if (_session != null && !(now is IGameState g && ReferenceEquals(g.Game, _session.Game)))
            Close($"the game went to {now.Mode}");
        if (now is IGameState game)
        {
            if (_session == null) Open(game.Game, late);
        }
        else if (now.Mode == ApplicationMode.MainMenu)
        {
            foreach (IFeature feature in _features)
            {
                try { feature.OnMainMenu(_services); }
                catch (Exception e) { Problem($"{feature.Name}.OnMainMenu failed: {e}"); }
            }
        }
    }

    // ---- open / close ----

    void Open(Game game, bool late)
    {
        // a pending choice is used by this character or by none
        PendingNewSave? pending = _services.PendingNewSave;
        _services.PendingNewSave = null;

        if (!game.IsSaveLoaded)
        {
            Problem("A character was opened but its save did not load; the mod does nothing for it.");
            return;
        }
        GameView? view = GameAccess.FindGameView();
        if (view == null)
        {
            Problem("A character was opened but the game screen was not found; the mod does nothing for it.");
            return;
        }
        if (!game.Entities.TryGetObjectById(CombatEntityId, out GameEntity? entity) || entity is not CombatEntity combat)
        {
            Problem($"The entity {CombatEntityId} was not found. The game was updated? The mod does nothing for this character.");
            return;
        }

        Guid saveId = ReadActiveSaveId();
        // false from the game's first save on (about 10 s after load). With a backup picked whose main save is gone
        // it is false too, and the game then creates a fresh character instead of loading the backup (Main.cs:307-366).
        bool hasSaveInActiveId = SaveManager.HasSaveInActiveId;
        long key = ReadCharacterKey(game);
        bool known = _services.Store.IsKnown(key);
        DateTime now = DateTime.UtcNow;
        // noticed late, the save may have been written meanwhile: when in doubt the character is not new
        bool isNewSave = !late && ModeStore.IsNewCharacter(hasSaveInActiveId, key, known, now);
        string name = game.CharacterName;
        _services.Log($"New-character check: save on disk {hasSaveInActiveId}, created "
            + (key > 0 && key <= DateTime.MaxValue.Ticks ? $"{(now - new DateTime(key, DateTimeKind.Utc)).TotalSeconds:0} s ago" : "unknown")
            + $", known to the store {known}{(late ? ", noticed late" : "")} -> new {isNewSave}");

        GameMode mode;
        TimeSpan age = pending == null ? TimeSpan.Zero : DateTime.UtcNow - pending.RequestedUtc;
        if (isNewSave && pending != null && age >= TimeSpan.Zero && age < PendingMaxAge)
        {
            mode = key == 0 ? GameMode.Standard : pending.Mode;
            _services.Store.SetMode(key, pending.Mode, name, saveId);
        }
        else
        {
            if (pending != null)
                _services.Log($"The mode chosen on the new-character screen ({pending.Mode.DisplayName()}) was not used: "
                    + (isNewSave ? $"it was chosen {age.TotalMinutes:0.#} minutes ago." : "this character is not new."));
            mode = _services.Store.GetMode(key);
            _services.Store.RememberSave(key, saveId);
        }

        _session = new GameSession(_services, game, view, combat, saveId, key, name, mode, isNewSave);
        _started.Clear();
        _startPending = true;
        _services.Log($"Character opened: '{name}', mode {mode.DisplayName()}, save {saveId}, character key {key}, IsNewSave {isNewSave}"
            + (late ? " (noticed late: treated as not new)" : ""));
        if (key == 0) _session.Report("Session", "This character has no creation date: it counts as Standard.");
    }

    void StartFeatures()
    {
        GameSession session = _session!;
        foreach (IFeature feature in _features)
        {
            if (!session.IsActive) return;
            try
            {
                if (!feature.AppliesTo(session.Mode)) continue;
                feature.Start(session);
                _started.Add(feature);
            }
            catch (Exception e)
            {
                Fail(session, feature, "Start", e);
                // let it undo whatever it did before it threw
                try { feature.Stop(session); }
                catch (Exception stop) { _services.Log($"{feature.Name}.Stop after a failed Start also failed: {stop}"); }
            }
        }
    }

    void Close(string reason)
    {
        GameSession? session = _session;
        if (session == null) return;
        _startPending = false;
        for (int i = _started.Count - 1; i >= 0; i--)
        {
            try { _started[i].Stop(session); }
            catch (Exception e) { Fail(session, _started[i], "Stop", e); }
        }
        _started.Clear();
        session.End();
        _session = null;   // nothing of the old game is kept
        _services.Log($"Character closed ({reason}).");
    }

    void Fail(GameSession session, IFeature feature, string what, Exception e)
    {
        _services.Log($"{feature.Name}.{what} failed, the feature is off for this character: {e}");
        session.Report(feature.Name, $"ERROR in {what}: {e.Message} (switched off for this character)");
    }

    void Problem(string message)
    {
        _services.Log(message);
        _problems.Add(message);
        if (_problems.Count > 10) _problems.RemoveAt(0);
    }

    // ---- reads ----

    Guid ReadActiveSaveId()
    {
        try
        {
            // SaveManager.ActiveSaveId is a private static property (decomp GamesByMalcs.Melvor2.Saves\SaveManager.cs:91)
            return Reflect.GetStatic<Guid>(typeof(SaveManager), "ActiveSaveId");
        }
        catch (Exception e)
        {
            Problem("The save id could not be read: " + e.Message);
            return Guid.Empty;
        }
    }

    /// <summary>The CharacterCreationDate statistic (UTC ticks, stamped when the save is created and kept in it); 0 when missing.</summary>
    long ReadCharacterKey(Game game)
    {
        try
        {
            if (game.Data.TryGetObject<SimpleStatistic>(CharacterCreationDateId, out SimpleStatistic? stat))
            {
                double ticks = stat.Value;
                if (ticks >= 1 && ticks <= DateTime.MaxValue.Ticks) return (long)ticks;
                _services.Log($"{CharacterCreationDateId} holds {ticks}; the character counts as unknown.");
                return 0;
            }
            Problem($"The statistic {CharacterCreationDateId} was not found. The game was updated?");
        }
        catch (Exception e) { Problem($"The statistic {CharacterCreationDateId} could not be read: {e.Message}"); }
        return 0;
    }
}
