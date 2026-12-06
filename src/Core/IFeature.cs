namespace CombatOnlyGamemodes.Core;

/// <summary>
/// One part of the mod that runs while a character is open. <see cref="SessionWatcher"/> calls every method on the
/// main thread and catches what they throw: a feature that throws is logged, reported in the status window and
/// skipped for the rest of the session.
/// </summary>
public interface IFeature
{
    string Name { get; }

    /// <summary>Whether the feature runs for a character of this mode. Features that do not apply are not started.</summary>
    bool AppliesTo(GameMode mode);

    /// <summary>Main thread, save loaded, game idle (not computing offline progress).</summary>
    void Start(GameSession session);

    /// <summary>Main thread, when the character is closed. Must unsubscribe everything Start subscribed.</summary>
    void Stop(GameSession session);

    /// <summary>Main thread, each time the main menu becomes active.</summary>
    void OnMainMenu(ModServices services) { }
}
