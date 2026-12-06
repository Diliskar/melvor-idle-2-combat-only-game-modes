using CombatOnlyGamemodes.Core;

namespace CombatOnlyGamemodes.Features;

/// <summary>Locks every non-combat skill. STUB: filled in by a later unit.</summary>
public sealed class SkillLock : IFeature
{
    public string Name => "SkillLock";

    public bool AppliesTo(GameMode mode) => mode.IsCombatOnly();

    public void Start(GameSession session) => session.Report(Name, "not implemented yet");

    public void Stop(GameSession session) { }
}
