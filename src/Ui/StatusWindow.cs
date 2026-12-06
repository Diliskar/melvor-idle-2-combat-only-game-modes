using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using CombatOnlyGameModes.Core;
using Godot;
using MelvorModLoader;

namespace CombatOnlyGameModes.Ui;

/// <summary>
/// "Combat Only Game Modes" in the loader's Mods menu: the open character's mode and what each feature reported, and
/// for a combat-only character a button that switches its Rebalance (applies the next time it is opened).
/// Built the first time it is opened, refreshed twice a second while visible.
/// </summary>
public sealed class StatusWindow
{
    static readonly Color Gold = new(0.93f, 0.75f, 0.35f);

    readonly ModServices _services;
    readonly SessionWatcher _watcher;
    ModWindow _window = null!;
    CanvasLayer? _layer;
    Label _character = null!;
    Control _rebalanceRow = null!;
    Button _rebalanceButton = null!;
    Label _rebalanceNote = null!;
    Label _reports = null!;
    Label _footer = null!;
    int _frame;
    /// <summary>The session whose stored Rebalance value <see cref="_rebalanceOn"/> holds; null when none was read.</summary>
    GameSession? _rebalanceFor;
    bool _rebalanceOn;
    /// <summary>The stored value when the window first saw <see cref="_rebalanceFor"/>: the one that session runs with.</summary>
    bool _rebalanceAtOpen;
    bool _rebalanceFailed;
    bool _rebalanceStale;

    public StatusWindow(ModServices services, SessionWatcher watcher)
    {
        _services = services;
        _watcher = watcher;
    }

    public void Attach()
    {
        _window = _services.Ctx.AddWindow("Combat Only Game Modes", Toggle);
        _services.Ctx.Frame += OnFrame;
    }

    void OnFrame()
    {
        if (_layer is not { Visible: true } || ++_frame % 30 != 0) return;
        try { Refresh(); }
        catch (Exception e) { _services.Log("Status window: " + e); }
    }

    void Toggle()
    {
        if (_layer is { Visible: true })
        {
            _layer.Visible = false;
            return;
        }
        if (_layer == null) Build();
        _rebalanceStale = true;   // the stored value is read again each time the window is opened
        _rebalanceFailed = false;
        Refresh();
        _layer!.Visible = true;
    }

    void Build()
    {
        _layer = new CanvasLayer { Layer = 110, Visible = false, Name = "CombatOnlyGameModesStatus" };
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(center);

        var panel = new PanelContainer { CustomMinimumSize = new Vector2(460, 0) };
        var frame = new StyleBoxFlat { BgColor = new Color(0.08f, 0.09f, 0.11f, 0.97f), BorderColor = Gold };
        frame.SetBorderWidthAll(1);
        frame.SetCornerRadiusAll(8);
        frame.SetContentMarginAll(16);
        panel.AddThemeStyleboxOverride("panel", frame);
        center.AddChild(panel);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 8);
        panel.AddChild(column);

        var title = new Label { Text = $"COMBAT ONLY GAME MODES {Mod.Version}" };
        title.AddThemeFontSizeOverride("font_size", 20);
        title.AddThemeColorOverride("font_color", Gold);
        column.AddChild(title);

        _character = new Label();
        column.AddChild(_character);

        // Rebalance for the open combat-only character; shown by Refresh
        var rebalance = new VBoxContainer { Visible = false };
        _rebalanceButton = new Button { SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin };
        _rebalanceButton.Pressed += OnRebalancePressed;
        rebalance.AddChild(_rebalanceButton);
        _rebalanceNote = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, Modulate = new Color(1, 1, 1, 0.8f) };
        rebalance.AddChild(_rebalanceNote);
        column.AddChild(rebalance);
        _rebalanceRow = rebalance;
        column.AddChild(new HSeparator());

        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 220), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _reports = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(_reports);
        column.AddChild(scroll);

        var bottom = new HBoxContainer();
        _footer = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Modulate = new Color(1, 1, 1, 0.6f) };
        bottom.AddChild(_footer);
        var close = new Button { Text = "Close" };
        close.Pressed += () => _layer.Visible = false;
        bottom.AddChild(close);
        column.AddChild(bottom);

        _services.Ctx.Tree.Root.AddChild(_layer);
    }

    void Refresh()
    {
        GameSession? session = _watcher.Current;
        if (session == null)
        {
            _character.Text = "No character open";
        }
        else
        {
            string created = session.CharacterKey > 0 && session.CharacterKey <= DateTime.MaxValue.Ticks
                ? $" (created {new DateTime(session.CharacterKey, DateTimeKind.Utc).ToLocalTime().ToString("g", CultureInfo.CurrentCulture)})"
                : " (unknown: counts as Standard)";
            _character.Text = $"Character: {session.CharacterName}\n"
                + $"Mode: {session.Mode.DisplayName()}{(session.IsNewSave ? "  (new character)" : "")}\n"
                + $"Save id: {session.SaveId}\n"
                + $"Character key: {session.CharacterKey}{created}";
        }
        RefreshRebalance(session);

        var text = new StringBuilder();
        if (session != null)
            foreach (var (feature, lines) in session.Reports)
            {
                text.AppendLine(feature);
                foreach (string line in lines) text.Append("    ").AppendLine(line);
            }
        IReadOnlyList<string> problems = _watcher.Problems;
        if (problems.Count > 0)
        {
            text.AppendLine("Problems");
            foreach (string line in problems) text.Append("    ").AppendLine(line);
        }
        _reports.Text = text.Length == 0 ? (session == null ? "" : "Nothing reported yet.") : text.ToString().TrimEnd();
        _footer.Text = _window.KeyLabel == "" ? "Opens from the Mods menu" : $"{_window.KeyLabel} closes";
    }

    static bool CanRebalance(GameSession? session) => session != null && session.Mode.IsCombatOnly() && session.CharacterKey != 0;

    /// <summary>
    /// Shows the Rebalance row for an open combat-only character. The stored value is read from modes.json only when
    /// the window was opened or the open character changed, not on every refresh.
    /// </summary>
    void RefreshRebalance(GameSession? session)
    {
        if (!CanRebalance(session))
        {
            _rebalanceRow.Visible = false;
            _rebalanceFor = null;
            _rebalanceFailed = false;
            _rebalanceNote.Text = "";
            return;
        }
        if (!ReferenceEquals(session, _rebalanceFor))
        {
            // the switch changes only through this window, so the value read now is the one this session started with
            _rebalanceFor = session;
            _rebalanceOn = _services.Store.GetRebalance(session!.CharacterKey);
            _rebalanceAtOpen = _rebalanceOn;
            _rebalanceFailed = false;
            _rebalanceStale = false;
        }
        if (_rebalanceStale)
        {
            _rebalanceStale = false;
            _rebalanceOn = _services.Store.GetRebalance(session!.CharacterKey);
        }
        ShowRebalance();
        _rebalanceRow.Visible = true;
    }

    /// <summary>
    /// The button shows the stored value; the note says a change is pending while the stored value differs from the
    /// one the open session started with, or that the last press could not be saved.
    /// </summary>
    void ShowRebalance()
    {
        _rebalanceButton.Text = _rebalanceOn ? "Rebalance: on - turn off" : "Rebalance: off - turn on";
        _rebalanceNote.Text = _rebalanceFailed ? "Could not be saved, see MelvorModLoader.log."
            : _rebalanceOn != _rebalanceAtOpen ? "Applies the next time this character is opened."
            : "";
    }

    /// <summary>Main thread (a Godot Pressed handler): switches Rebalance for the open character in modes.json.</summary>
    void OnRebalancePressed()
    {
        try
        {
            GameSession? session = _watcher.Current;
            if (!CanRebalance(session) || !ReferenceEquals(session, _rebalanceFor))
            {
                Refresh();   // the open character changed since the row was shown: show the right one, change nothing
                return;
            }
            bool wanted = !_rebalanceOn;
            bool saved = _services.Store.SetRebalance(session!.CharacterKey, wanted);
            _rebalanceOn = _services.Store.GetRebalance(session.CharacterKey);
            _rebalanceStale = false;
            _rebalanceFailed = !saved;
            ShowRebalance();
            _services.Log(saved
                ? $"Status window: Rebalance turned {(wanted ? "on" : "off")} for '{session.CharacterName}'; applies the next time it is opened."
                : $"Status window: Rebalance could not be turned {(wanted ? "on" : "off")} for '{session.CharacterName}'.");
        }
        catch (Exception e) { _services.Log("Status window: switching Rebalance failed: " + e); }
    }
}
