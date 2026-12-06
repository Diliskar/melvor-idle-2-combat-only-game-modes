using CombatOnlyGamemodes.Core;

namespace CombatOnlyGamemodes.Features;

/// <summary>Deletes a Hardcore character's save when it dies. STUB: filled in by a later unit.</summary>
public sealed class Permadeath : IFeature
{
    public string Name => "Permadeath";

    public bool AppliesTo(GameMode mode) => mode.IsHardcore();

    public void Start(GameSession session) => session.Report(Name, "not implemented yet");

    public void Stop(GameSession session) { }
}
