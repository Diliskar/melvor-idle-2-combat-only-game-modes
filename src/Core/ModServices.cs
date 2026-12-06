using System;
using MelvorModLoader;

namespace CombatOnlyGameModes.Core;

/// <summary>The mode (and Rebalance tick) chosen on the new-character screen, kept until the next character is opened.</summary>
public sealed class PendingNewSave
{
    public GameMode Mode { get; init; }
    /// <summary>The "Rebalance" tick box; only ever true together with a combat-only mode.</summary>
    public bool Rebalance { get; init; }
    public string CharacterName { get; init; } = "";
    public DateTime RequestedUtc { get; init; }
}

/// <summary>What every part of the mod shares, for as long as the game runs.</summary>
public sealed class ModServices
{
    public ModContext Ctx { get; }
    public ModeStore Store { get; }

    /// <summary>Set by the mode picker when a new character is begun; read and cleared when the next character opens. Main thread only.</summary>
    public PendingNewSave? PendingNewSave { get; set; }

    public ModServices(ModContext ctx, ModeStore store)
    {
        Ctx = ctx;
        Store = store;
    }

    public void Log(string message) => Ctx.Log(message);
}
