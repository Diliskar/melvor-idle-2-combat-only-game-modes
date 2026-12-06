using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using CombatOnlyGameModes.Core;
using Godot;
using MelvorModLoader;

namespace CombatOnlyGameModes.Ui;

/// <summary>
/// "Combat Only Game Modes" in the loader's Mods menu: the open character's mode and what each feature reported.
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
    Label _reports = null!;
    Label _footer = null!;
    int _frame;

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
}
