using CombatOnlyGamemodes.Core;

namespace CombatOnlyGamemodes.Features;

/// <summary>Relaxes requirements that need non-combat skills. STUB: filled in by a later unit.</summary>
public sealed class RequirementRelaxer : IFeature
{
    public string Name => "RequirementRelaxer";

    public bool AppliesTo(GameMode mode) => mode.IsCombatOnly();

    public void Start(GameSession session) => session.Report(Name, "not implemented yet");

    public void Stop(GameSession session) { }
}
