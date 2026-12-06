using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.GameMenus;

namespace CombatOnlyGamemodes.Core;

/// <summary>
/// One open character, from the moment it is opened until it is closed. Made by <see cref="SessionWatcher"/>;
/// features get it in Start and Stop and must not keep it after Stop.
/// </summary>
public sealed class GameSession
{
    /// <summary>How many lines of each feature the status window keeps.</summary>
    const int LinesPerFeature = 8;

    readonly List<Action> _frameHandlers = new();
    readonly List<(string Feature, List<string> Lines)> _reports = new();
    IReadOnlyList<GameEntity>? _nonCombatSkills;

    internal GameSession(ModServices services, Game game, GameView view, CombatEntity combat, Guid saveId,
        long characterKey, string characterName, GameMode mode, bool isNewSave)
    {
        Services = services;
        Game = game;
        View = view;
        Combat = combat;
        SaveId = saveId;
        CharacterKey = characterKey;
        CharacterName = characterName;
        Mode = mode;
        IsNewSave = isNewSave;
        IsActive = true;
    }

    public ModServices Services { get; }
    public Game Game { get; }
    public GameView View { get; }
    public CombatEntity Combat { get; }
    /// <summary>The save slot's id (Guid.Empty if the game's private member could not be read).</summary>
    public Guid SaveId { get; }
    /// <summary>The character's creation date in UTC ticks; 0 = unknown (always Standard).</summary>
    public long CharacterKey { get; }
    public string CharacterName { get; }
    public GameMode Mode { get; }
    /// <summary>True when the save did not exist on disk yet when the character was opened (a new character).</summary>
    public bool IsNewSave { get; }
    /// <summary>False once the character was closed.</summary>
    public bool IsActive { get; private set; }

    /// <summary>
    /// Main thread, once per rendered frame while <see cref="IsActive"/> and not computing offline progress.
    /// A handler that throws is removed and logged. All handlers are dropped when the session ends.
    /// </summary>
    public event Action Frame
    {
        add { if (IsActive) _frameHandlers.Add(value); }
        remove => _frameHandlers.Remove(value);
    }

    /// <summary>True for the 8 combat skills (the keys of Combat.CombatExperienceComponents).</summary>
    public bool IsCombatSkill(GameEntity entity) => Combat.CombatExperienceComponents.ContainsKey(entity);

    /// <summary>Game.LeveledEntities that are not combat skills.</summary>
    public IReadOnlyList<GameEntity> NonCombatSkills =>
        _nonCombatSkills ??= Game.LeveledEntities.OfType<GameEntity>().Where(e => !IsCombatSkill(e)).ToArray();

    public void Log(string message) => Services.Log(message);

    /// <summary>A line for the status window (under the feature's name) and the log. Any thread.</summary>
    public void Report(string feature, string line)
    {
        Services.Log($"{feature}: {line}");
        lock (_reports)
        {
            int i = _reports.FindIndex(r => r.Feature == feature);
            if (i < 0) _reports.Add((feature, new List<string>()));
            List<string> lines = _reports[i < 0 ? _reports.Count - 1 : i].Lines;
            lines.Add(line);
            if (lines.Count > LinesPerFeature) lines.RemoveAt(0);
        }
    }

    /// <summary>The reported lines, by feature in the order they first reported, oldest line first.</summary>
    internal IReadOnlyList<(string Feature, IReadOnlyList<string> Lines)> Reports
    {
        get
        {
            lock (_reports)
                return _reports.Select(r => (r.Feature, (IReadOnlyList<string>)r.Lines.ToArray())).ToArray();
        }
    }

    internal void RaiseFrame()
    {
        if (!IsActive || _frameHandlers.Count == 0) return;
        foreach (Action handler in _frameHandlers.ToArray())
        {
            if (!IsActive) return;
            try { handler(); }
            catch (Exception e)
            {
                _frameHandlers.Remove(handler);
                string owner = handler.Method.DeclaringType?.Name ?? "?";
                Report("Session", $"a frame handler of {owner} threw and was removed: {e.Message}");
                Services.Log($"Frame handler {owner}.{handler.Method.Name} threw and was removed: {e}");
            }
        }
    }

    internal void End()
    {
        IsActive = false;
        _frameHandlers.Clear();
    }
}
