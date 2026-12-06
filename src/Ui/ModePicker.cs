using System;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2.MainMenu;
using Godot;
using MelvorModLoader;

namespace CombatOnlyGameModes.Ui;

/// <summary>
/// Adds a "Game mode" row (Standard / Combat Only / Hardcore Combat Only and a short description) to the game's
/// new-character screen, above its Begin button, with a "Rebalance" tick box shown while a combat-only mode is
/// selected, and turns the choice into a <see cref="PendingNewSave"/> when the screen asks for the new save. The game's own selection (its gamemode panels, SelectedGamemodeId) is left alone.
/// </summary>
public sealed class ModePicker
{
    static readonly Color WarningTint = new(1f, 0.55f, 0.45f);

    readonly ModServices _services;
    GamemodeSelectionView? _view;
    GamemodeSelectionView? _subscribed;
    GamemodeSelectionView? _gaveUpOn;
    Control? _namePanel;
    VBoxContainer? _box;
    Button[] _buttons = Array.Empty<Button>();
    Label? _description;
    CheckBox? _rebalance;
    Label? _rebalanceNote;
    GameMode _selected;
    bool _wasVisible;

    public ModePicker(ModServices services) => _services = services;

    public void Attach()
    {
        // the screen is built with each main menu: catch it as it enters the tree instead of searching for it
        _services.Ctx.Tree.NodeAdded += OnNodeAdded;
        _services.Ctx.Frame += OnFrame;
        // and the one already in the tree, should the mod be attached after the main menu was built
        try
        {
            if (GameAccess.FindNode<GamemodeSelectionView>() is { } existing) OnNodeAdded(existing);
        }
        catch (Exception e) { _services.Log("Mode picker: looking for an open new-character screen failed: " + e.Message); }
    }

    void OnNodeAdded(Node node)
    {
        // only kept here; everything else happens in Frame
        if (node is GamemodeSelectionView view && !ReferenceEquals(view, _view))
        {
            Forget();
            _view = view;
        }
    }

    void OnFrame()
    {
        if (_view == null) return;
        try
        {
            if (!GodotObject.IsInstanceValid(_view))
            {
                Forget();
                return;
            }
            if (!_view.IsNodeReady()) return;
            bool open = _view.IsVisibleInTree();

            if (!ReferenceEquals(_subscribed, _view))
            {
                _view.NewSaveRequested += OnNewSaveRequested;
                _subscribed = _view;
            }
            if (_box == null && open && !ReferenceEquals(_gaveUpOn, _view)) Build(_view);
            if (_box == null || !GodotObject.IsInstanceValid(_box)) return;

            if (open && !_wasVisible) Select(GameMode.Standard);   // Standard every time the screen opens
            _wasVisible = open;
            // shown together with the character-name part, i.e. once one of the game's gamemode panels was selected
            if (_namePanel != null && GodotObject.IsInstanceValid(_namePanel)) _box.Visible = _namePanel.Visible;
        }
        catch (Exception e)
        {
            _services.Log("Mode picker: " + e);
            _gaveUpOn = _view;
            if (_box != null && GodotObject.IsInstanceValid(_box)) _box.QueueFree();
            _box = null;
        }
    }

    void Forget()
    {
        _view = null;
        _subscribed = null;
        _namePanel = null;
        _box = null;
        _buttons = Array.Empty<Button>();
        _description = null;
        _rebalance = null;
        _rebalanceNote = null;
        _wasVisible = false;
    }

    void Build(GamemodeSelectionView view)
    {
        // Private exported nodes of the screen (decomp GamesByMalcs.Melvor2.MainMenu\GamemodeSelectionView.cs:64 and :74).
        _namePanel = Reflect.Get<GamemodeSelectionView, MarginContainer>(view, "CharacterNamePanel");
        Button begin = Reflect.Get<GamemodeSelectionView, Button>(view, "BeginButton");

        var box = new VBoxContainer { Name = "CombatOnlyGameModesPicker" };
        var row = new HBoxContainer();
        row.AddChild(new Label { Text = "Game mode", VerticalAlignment = VerticalAlignment.Center });
        var group = new ButtonGroup();
        var modes = new[] { GameMode.Standard, GameMode.CombatOnly, GameMode.HardcoreCombatOnly };
        _buttons = new Button[modes.Length];
        for (int i = 0; i < modes.Length; i++)
        {
            GameMode mode = modes[i];
            var button = new Button
            {
                Text = mode.DisplayName(), ToggleMode = true, ButtonGroup = group,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            };
            button.Pressed += () => Select(mode);
            _buttons[i] = button;
            row.AddChild(button);
        }
        box.AddChild(row);
        _description = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        box.AddChild(_description);
        BuildRebalance(box);

        // Above the Begin button when it sits in a column; otherwise right under the character-name part.
        if (begin.GetParent() is VBoxContainer column)
        {
            column.AddChild(box);
            column.MoveChild(box, begin.GetIndex());
            _services.Log($"Mode picker placed above the Begin button (in {column.Name}).");
        }
        else if (_namePanel.GetParent() is VBoxContainer outer)
        {
            outer.AddChild(box);
            outer.MoveChild(box, _namePanel.GetIndex() + 1);
            _services.Log($"Mode picker placed under the character-name panel (in {outer.Name}).");
        }
        else
        {
            box.QueueFree();
            _gaveUpOn = view;
            _services.Log($"Mode picker: the new-character screen has an unexpected layout (Begin button in a {begin.GetParent()?.GetType().Name}, "
                + $"name panel in a {_namePanel.GetParent()?.GetType().Name}). No mode can be chosen; new characters are Standard. The game was updated?");
            return;
        }
        _box = box;
        _wasVisible = false;
    }

    /// <summary>
    /// The "Rebalance" tick box and its note under the description. Wrapped on its own: if it fails, the mode row works
    /// as before and new characters get Rebalance off.
    /// </summary>
    void BuildRebalance(VBoxContainer box)
    {
        try
        {
            _rebalance = new CheckBox { Text = "Rebalance", Visible = false };
            box.AddChild(_rebalance);
            _rebalanceNote = new Label
            {
                Text = "Rebalance: some enemies also drop materials a combat-only character cannot make, and "
                    + $"{RebalanceTable.Real.BankMoves.Count} bank-slot upgrades ask for combat skills. "
                    + "Can be changed later in the mod's status window.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false,
            };
            box.AddChild(_rebalanceNote);
        }
        catch (Exception e)
        {
            _services.Log("Mode picker: the Rebalance tick box could not be built; new characters get Rebalance off: " + e);
            DropRebalance();
        }
    }

    void DropRebalance()
    {
        try
        {
            if (_rebalance != null && GodotObject.IsInstanceValid(_rebalance)) _rebalance.QueueFree();
            if (_rebalanceNote != null && GodotObject.IsInstanceValid(_rebalanceNote)) _rebalanceNote.QueueFree();
        }
        catch (Exception e) { _services.Log("Mode picker: removing the Rebalance tick box failed: " + e.Message); }
        _rebalance = null;
        _rebalanceNote = null;
    }

    void Select(GameMode mode)
    {
        _selected = mode;
        for (int i = 0; i < _buttons.Length; i++) _buttons[i].SetPressedNoSignal(i == (int)mode);
        if (_rebalance != null && GodotObject.IsInstanceValid(_rebalance))
        {
            try
            {
                bool combatOnly = mode.IsCombatOnly();
                // On by default: ticked each time the box appears (a combat-only mode chosen after Standard). The
                // player's choice is kept when switching between the two combat-only modes; Standard never carries a tick.
                if (!combatOnly) _rebalance.SetPressedNoSignal(false);
                else if (!_rebalance.Visible) _rebalance.SetPressedNoSignal(true);
                _rebalance.Visible = combatOnly;
                if (_rebalanceNote != null && GodotObject.IsInstanceValid(_rebalanceNote)) _rebalanceNote.Visible = combatOnly;
            }
            catch (Exception e)
            {
                _services.Log("Mode picker: the Rebalance tick box failed; new characters get Rebalance off: " + e);
                DropRebalance();
            }
        }
        if (_description == null) return;
        _description.Text = Describe(mode);
        if (mode.IsHardcore()) _description.AddThemeColorOverride("font_color", WarningTint);
        else _description.RemoveThemeColorOverride("font_color");
    }

    static string Describe(GameMode mode) => mode switch
    {
        // The starting items named here must be kept in step with StartingItems.Kit.
        GameMode.CombatOnly => "Only the combat skills can be trained; every other skill is locked. "
            + "Requirements that need other skills are relaxed, and you start with 30 Shrimp and a Stone Sword in the bank.",
        GameMode.HardcoreCombatOnly => "Combat Only with permadeath: when this character dies, its save file is "
            + "PERMANENTLY DELETED. There is no way back.",
        _ => "The normal game: every skill can be trained.",
    };

    void OnNewSaveRequested(object? sender, CreateSaveEventArgs e)
    {
        try
        {
            if (_box == null || !GodotObject.IsInstanceValid(_box))
            {
                _services.Log("A new character was begun without the mode picker; it will be Standard.");
                return;
            }
            string name = string.IsNullOrEmpty(e.Config.CharacterName) ? "Insubordinate" : e.Config.CharacterName;   // the game's default (Game.cs:229-232)
            bool combatOnly = _selected.IsCombatOnly();
            bool rebalance = combatOnly && _rebalance != null && GodotObject.IsInstanceValid(_rebalance) && _rebalance.ButtonPressed;
            _services.PendingNewSave = new PendingNewSave { Mode = _selected, Rebalance = rebalance, CharacterName = name, RequestedUtc = DateTime.UtcNow };
            _services.Log($"New character '{name}' begun as {_selected.DisplayName()}"
                + (combatOnly ? $", Rebalance {(rebalance ? "on" : "off")}." : "."));
        }
        catch (Exception ex) { _services.Log("Mode picker: recording the choice failed: " + ex); }
    }
}
