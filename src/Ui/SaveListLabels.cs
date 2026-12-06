using System;
using System.Collections.Generic;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2.MainMenu;
using GamesByMalcs.Melvor2.Saves;
using Godot;
using Environment = System.Environment;

namespace CombatOnlyGameModes.Ui;

/// <summary>
/// Adds the mod's mode after the game's mode text in the main menu's character and backup lists:
/// "Standard mode - CO" for Combat Only, "Standard mode - HCCO" for Hardcore Combat Only. Standard and unknown
/// characters keep the game's own text. Only reads the mode store; never writes anything.
/// </summary>
public sealed class SaveListLabels
{
    const long RefreshMs = 500;

    sealed class Tracked
    {
        public Label? Label;
        /// <summary>The label's text as the game set it; null until the view was first looked at.</summary>
        public string? GameText;
        /// <summary>The last text the mod wrote into the label; null while the mod has not written to it.</summary>
        public string? Written;
    }

    readonly ModServices _services;
    readonly Dictionary<SaveInfoView, Tracked> _views = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<Guid, GameMode> _modes = new();
    readonly List<SaveInfoView> _gone = new();
    bool _cacheStale;
    bool _disabled;
    long _nextRefreshMs;

    public SaveListLabels(ModServices services) => _services = services;

    public void Attach()
    {
        _services.Ctx.Tree.NodeAdded += OnNodeAdded;
        _services.Ctx.Frame += OnFrame;
        // and the lists already in the tree, should the mod be attached after the main menu was built (once, at attach)
        try { Collect(_services.Ctx.Tree.Root); }
        catch (Exception e) { _services.Log("Save list labels: looking for an open character list failed: " + e.Message); }
    }

    void Collect(Node node)
    {
        if (node is SaveInfoView view) OnNodeAdded(view);
        foreach (Node child in node.GetChildren()) Collect(child);
    }

    void OnNodeAdded(Node node)
    {
        // only kept here; everything else happens in Frame
        if (_disabled || node is not SaveInfoView view) return;
        if (!_views.ContainsKey(view)) _views[view] = new Tracked();
        // the list is rebuilt after a character was created, closed or deleted: look every save id up again
        _cacheStale = true;
    }

    void OnFrame()
    {
        if (_disabled || _views.Count == 0) return;
        long now = Environment.TickCount64;
        if (now < _nextRefreshMs) return;
        _nextRefreshMs = now + RefreshMs;
        try
        {
            if (_cacheStale)
            {
                _modes.Clear();
                _cacheStale = false;
            }
            _gone.Clear();
            foreach ((SaveInfoView view, Tracked tracked) in _views)
            {
                if (!GodotObject.IsInstanceValid(view)) { _gone.Add(view); continue; }
                if (!view.IsNodeReady() || !view.IsInsideTree()) continue;
                Update(view, tracked);
            }
            foreach (SaveInfoView view in _gone) _views.Remove(view);
        }
        catch (GameMemberMissingException e)
        {
            Disable($"Save list labels: {e.Member} is missing or has another type; the character list shows the game's own "
                + "mode text. The game was updated?");
        }
        catch (Exception e)
        {
            Disable("Save list labels: " + e + Environment.NewLine
                + "Save list labels are off for this run; the character list shows the game's own mode text.");
        }
    }

    void Update(SaveInfoView view, Tracked tracked)
    {
        if (tracked.Label == null)
        {
            // Private exported node of the list entry; no game code sets its text (decomp GamesByMalcs.Melvor2.MainMenu\SaveInfoView.cs:88).
            tracked.Label = Reflect.Get<SaveInfoView, Label?>(view, "GamemodeName")
                ?? throw new GameMemberMissingException($"{typeof(SaveInfoView).FullName}.GamemodeName", "it is not set");
        }
        Label label = tracked.Label;
        if (!GodotObject.IsInstanceValid(label)) return;

        // The game's own text: taken before the mod first writes, and again only if something other than the mod changed it.
        string current = label.Text;
        if (tracked.GameText == null || current != tracked.Written) tracked.GameText = current;

        // Set by SetHeader, possibly again for the same view when the list refreshes (decomp GamesByMalcs.Melvor2.MainMenu\SaveInfoView.cs:130, 156-161).
        SaveHeader? header = Reflect.Get<SaveInfoView, SaveHeader?>(view, "Header");
        // IsCorrupt and UUID are public (decomp GamesByMalcs.Melvor2.Saves\SaveHeader.cs:8, :12).
        GameMode mode = header == null || header.IsCorrupt ? GameMode.Standard : ModeOf(header.UUID);
        string suffix = mode.ShortLabel();
        // Tr: the label may be auto-translated (Text then holds the source text) or hold the final text already.
        string wanted = suffix.Length == 0 ? tracked.GameText : label.Tr(tracked.GameText) + " - " + suffix;
        if (current == wanted) return;
        label.Text = wanted;
        tracked.Written = wanted;
    }

    /// <summary>The mode of the character a save belongs to; Standard when unknown. Asks the store once per save id.</summary>
    GameMode ModeOf(Guid saveId)
    {
        if (_modes.TryGetValue(saveId, out GameMode cached)) return cached;
        GameMode mode = _services.Store.TryGetCharacterBySave(saveId, out long key) ? _services.Store.GetMode(key) : GameMode.Standard;
        _modes[saveId] = mode;
        return mode;
    }

    /// <summary>Stops for the rest of the game run and puts the game's text back where the mod had changed it.</summary>
    void Disable(string message)
    {
        _disabled = true;
        _services.Log(message);
        try
        {
            foreach (Tracked tracked in _views.Values)
            {
                if (tracked.Label == null || tracked.GameText == null || tracked.Written == null) continue;
                if (GodotObject.IsInstanceValid(tracked.Label) && tracked.Label.Text == tracked.Written) tracked.Label.Text = tracked.GameText;
            }
        }
        catch (Exception e) { _services.Log("Save list labels: putting the game's text back failed: " + e.Message); }
        _views.Clear();
        _modes.Clear();
    }
}
