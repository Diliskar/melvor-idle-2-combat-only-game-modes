using CombatOnlyGamemodes.Core;

namespace CombatOnlyGamemodes.Features;

/// <summary>Gives a new combat-only character its starting items. STUB: filled in by a later unit.</summary>
public sealed class StartingItems : IFeature
{
    public string Name => "StartingItems";

    public bool AppliesTo(GameMode mode) => mode.IsCombatOnly();

    public void Start(GameSession session) => session.Report(Name, "not implemented yet");

    public void Stop(GameSession session) { }
}
