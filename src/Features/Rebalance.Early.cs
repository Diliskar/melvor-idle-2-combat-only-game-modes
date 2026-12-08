using System;
using System.Runtime.CompilerServices;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.GameMenus;
using Godot;

namespace CombatOnlyGameModes.Features;

/// <summary>
/// The early drops step: the added drops go into the game data before the offline progress that is worked out when a
/// character is opened. <c>Main.LoadNextState</c> (decomp GamesByMalcs.Melvor2\Main.cs:1060-1074) loads the save and
/// binds the <see cref="GameView"/> on a worker thread (Main.cs:299-375), then on the main thread
/// <c>ApplicationState.Entry</c> adds the view to the tree (Main.cs:70) and only then runs <c>OnEntry</c>
/// (Main.cs:72), which starts the offline ticks (Main.cs:280-284, 497-504); the character itself is noticed later, at
/// <c>Main.StateChanged</c> (Main.cs:1071). The scene tree raises NodeAdded for the view inside that AddChild, so
/// this handler runs between the save load and the offline ticks.
///
/// Data only (no scene access beyond reading the view's game, no store write) and fail-closed: anything unexpected
/// means no early drops, and the character gets them from the first frame on as before. The first-frame step
/// (<see cref="ApplyDrops"/>) then finds them in place and counts them as added.
/// </summary>
public sealed partial class Rebalance
{
    /// <summary>
    /// How many drops the early step added to a game's data; keyed weakly so the data of a closed character is not
    /// kept alive. Main thread only.
    /// </summary>
    sealed class EarlyDrops(int added)
    {
        public int Added { get; } = added;
        /// <summary>Set once the first-frame step counted them, so a later Start on the same data reports "already in place".</summary>
        public bool Taken { get; set; }
    }

    static readonly ConditionalWeakTable<Game, EarlyDrops> s_earlyDrops = new();

    ModServices? _earlyServices;
    bool _earlyUnavailableLogged;

    /// <summary>Main thread, once at load: listens for the game screen entering the tree.</summary>
    public void AttachEarly(ModServices services)
    {
        _earlyServices = services;
        services.Ctx.Tree.NodeAdded += OnNodeAdded;
    }

    /// <summary>Raised for every node entering the tree: anything but the game screen costs one type test.</summary>
    void OnNodeAdded(Node node)
    {
        if (node is not GameView view) return;
        ModServices services = _earlyServices!;
        try { AddEarly(services, view); }
        catch (Exception e)   // nothing may reach the game's AddChild; the drops then come on the first frame
        {
            services.Log($"{Name}: adding the drops before the offline progress failed, they come on the first frame: {e}");
        }
    }

    void AddEarly(ModServices services, GameView view)
    {
        if (OS.GetThreadCallerId() != OS.GetMainThreadId()) return;

        Game? game;
        // decomp GamesByMalcs.Melvor2.GameMenus\GameView.cs:211 (private Game? Game), set by Bind at :535-538 during load
        try { game = Reflect.Get<GameView, Game?>(view, "Game"); }
        catch (GameMemberMissingException e)
        {
            EarlyUnavailable(services, e.Message);
            return;
        }
        if (game is null)
        {
            EarlyUnavailable(services, "the game screen has no game yet");
            return;
        }
        // a view added to the tree again: the first pass decided for this game already
        if (s_earlyDrops.TryGetValue(game, out _)) return;

        // new, Standard, unknown (key 0) and Rebalance-off characters: false, nothing early
        if (!CharacterKeyReader.TryRead(game, out long key, out _) || key == 0) return;
        if (!services.Store.GetRebalance(key)) return;

        RebalanceTable table = RebalanceTable.Real;
        // an invalid table is reported by the first-frame step
        if (table.Validate().Count > 0) return;

        DropsOutcome outcome = AddDrops(game, table.Pools, services.Log);
        string name = game.CharacterName;
        if (outcome.Disabled is not null)
        {
            services.Log($"{Name}: no drops before the offline progress ('{name}'): {outcome.Disabled}");
            return;
        }
        s_earlyDrops.AddOrUpdate(game, new EarlyDrops(outcome.Added));
        services.Log($"{Name}: {Summary(outcome.Added, "drops added before the offline progress", outcome.AlreadyThere, outcome.Skipped)} ('{name}')");
    }

    void EarlyUnavailable(ModServices services, string why)
    {
        if (_earlyUnavailableLogged) return;
        _earlyUnavailableLogged = true;
        services.Log($"{Name}: the drops cannot be added before the offline progress ({why}); they come on the first frame.");
    }

    /// <summary>The drops the early step added to this game, once; 0 afterwards and when it added none.</summary>
    static int TakeEarlyAdded(Game game)
    {
        if (!s_earlyDrops.TryGetValue(game, out EarlyDrops? early) || early.Taken) return 0;
        early.Taken = true;
        return early.Added;
    }
}
