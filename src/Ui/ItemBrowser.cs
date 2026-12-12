using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using CombatOnlyGameModes.Core;
using Godot;
using MelvorModLoader;

namespace CombatOnlyGameModes.Ui;

/// <summary>
/// "Combat Only Item Browser" in the loader's Mods menu: the items a character that only fights can get, with search, a
/// type filter and a switch that lists the items that cannot be had too on the left, and the selected item's stats
/// (ItemBrowser.Stats.cs), sources, upgrade ingredients and enemies on the right (ItemBrowser.Detail.cs). The drops of
/// Rebalance count when the open character has them. Read-only. The data is read when the window is first opened for a
/// character and dropped when that character is closed.
/// </summary>
public sealed partial class ItemBrowser
{
    const string Title = "Combat Only Item Browser";
    const int AllTypes = -1;
    static readonly Color Gold = new(0.93f, 0.75f, 0.35f);
    static readonly Color Muted = new(1, 1, 1, 0.65f);
    static readonly Color Red = new(0.95f, 0.5f, 0.45f);
    static readonly Color Green = new(0.55f, 0.85f, 0.5f);

    readonly ModServices _services;
    readonly SessionWatcher _watcher;
    ModWindow _window = null!;
    CanvasLayer? _layer;
    PanelContainer _panel = null!;
    LineEdit _search = null!;
    OptionButton _type = null!;
    Button _unobtainable = null!;
    Button _back = null!;
    ItemList _list = null!;
    Label _count = null!;
    ScrollContainer _detailScroll = null!;
    VBoxContainer _detail = null!;
    Label _footer = null!;
    bool _escapeWasDown;

    /// <summary>The character <see cref="_data"/> was read for.</summary>
    GameSession? _session;
    ItemBrowserData? _data;
    /// <summary>The rows of <see cref="_list"/>, in order.</summary>
    readonly List<BrowserItem> _shown = new();
    BrowserItem? _selected;
    /// <summary>The items left by following a link, for the Back button.</summary>
    readonly Stack<BrowserItem> _history = new();

    /// <summary>The open character has the drops of Rebalance, so they count.</summary>
    bool WithRebalance => _data is { CharacterHasRebalance: true };
    /// <summary>Also show what cannot be had by combat.</summary>
    bool ShowUnobtainable => _unobtainable.ButtonPressed;

    public ItemBrowser(ModServices services, SessionWatcher watcher)
    {
        _services = services;
        _watcher = watcher;
    }

    public void Attach()
    {
        _window = _services.Ctx.AddWindow(Title, Toggle);
        _services.Ctx.Frame += OnFrame;
    }

    void OnFrame()
    {
        try
        {
            // the character was closed or another one opened: its game data must not be kept alive or shown
            if (_session != null && !ReferenceEquals(_session, _watcher.Current)) Close(forget: true);
            bool escape = Input.IsKeyPressed(Key.Escape);
            if (escape && !_escapeWasDown && _layer is { Visible: true }) Close(forget: false);
            _escapeWasDown = escape;
        }
        catch (Exception e) { _services.Log("Item browser: " + e); }
    }

    void Toggle()
    {
        if (_layer is { Visible: true })
        {
            Close(forget: false);
            return;
        }
        if (GameAccess.IsComputingOffline) return;
        if (_layer == null) Build();
        Fit();
        _layer!.Visible = true;
        Load();
        _search.GrabFocus();
    }

    void Close(bool forget)
    {
        if (_layer != null) _layer.Visible = false;
        if (forget) Forget();
    }

    /// <summary>Drops everything that belongs to a character, so its game data is not kept alive.</summary>
    void Forget()
    {
        _session = null;
        _data = null;
        _selected = null;
        _shown.Clear();
        _history.Clear();
        if (_layer == null) return;
        _list.Clear();
        ClearDetail();
    }

    /// <summary>Reads the open character's data if that was not done yet, and fills the window.</summary>
    void Load()
    {
        ShowFooter();
        GameSession? session = _watcher.Current;
        if (session == null)
        {
            _count.Text = "";
            ClearDetail();
            _detail.AddChild(Text("Open a character first."));
            return;
        }
        if (_data != null)
        {
            ShowDetail();   // the amount in the bank may have changed
            return;
        }
        try
        {
            var watch = Stopwatch.StartNew();
            _data = new ItemBrowserData(session);
            _session = session;
            long read = watch.ElapsedMilliseconds;
            ShowFooter();
            FillList();
            _services.Log($"Item browser: {_data.Items.Count} items, {Counts(false)} without and {Counts(true)} with the Rebalance drops, "
                + $"read in {read} ms, listed in {watch.ElapsedMilliseconds - read} ms");
        }
        catch (Exception e)
        {
            _services.Log("Item browser: reading the game data failed (game was updated?): " + e);
            Forget();
            _detail.AddChild(Text("The game data could not be read, see MelvorModLoader.log."));
        }
    }

    string Counts(bool rebalance)
    {
        ObtainResult r = _data!.Result(rebalance);
        return $"{r.Count(NodeKind.Item)} obtainable ({r.Count(NodeKind.Enemy)} enemies, {r.Count(NodeKind.Area)} areas, "
            + $"{r.Count(NodeKind.Dungeon)} dungeons, {r.Count(NodeKind.Purchase)} purchases)";
    }

    // ---------------------------------------------------------------- the window

    void Build()
    {
        var layer = new CanvasLayer { Layer = 110, Visible = false, Name = "CombatOnlyItemBrowser" };
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        layer.AddChild(center);

        _panel = new PanelContainer();
        var frame = new StyleBoxFlat { BgColor = new Color(0.08f, 0.09f, 0.11f, 0.98f), BorderColor = Gold };
        frame.SetBorderWidthAll(1);
        frame.SetCornerRadiusAll(8);
        frame.SetContentMarginAll(16);
        _panel.AddThemeStyleboxOverride("panel", frame);
        center.AddChild(_panel);

        VBoxContainer column = Column(8);
        _panel.AddChild(column);

        var top = new HBoxContainer();
        Label title = Text(Title.ToUpperInvariant(), Gold, 20, wrap: false);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        top.AddChild(title);
        _back = new Button { Text = "Back", Disabled = true };
        _back.Pressed += () => Guarded(Back);
        top.AddChild(_back);
        var close = new Button { Text = "Close" };
        close.Pressed += () => Close(forget: false);
        top.AddChild(close);
        column.AddChild(top);

        var body = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 16);
        column.AddChild(body);

        VBoxContainer left = Column(6);
        left.CustomMinimumSize = new Vector2(320, 0);
        _search = new LineEdit { PlaceholderText = "Search items...", ClearButtonEnabled = true };
        _search.TextChanged += _ => Guarded(FillList);
        left.AddChild(_search);
        _type = new OptionButton();
        _type.AddItem("All types", AllTypes + 1);
        foreach (ItemCategory category in Enum.GetValues<ItemCategory>()) _type.AddItem(category.Label(), (int)category + 1);
        _type.ItemSelected += _ => Guarded(FillList);
        left.AddChild(_type);
        _unobtainable = new Button
        {
            ToggleMode = true,
            Alignment = HorizontalAlignment.Left,
            TooltipText = "Also lists the items and sources a character that only fights cannot get to, and what is missing.",
        };
        _unobtainable.Toggled += _ => Guarded(() =>
        {
            ShowSwitch();
            FillList();
            ShowDetail();
        });
        left.AddChild(_unobtainable);
        ShowSwitch();
        _list = new ItemList
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            FixedIconSize = new Vector2I(32, 32),
            TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps,
        };
        _list.ItemSelected += index => Guarded(() => Select((int)index));
        left.AddChild(_list);
        _count = Text("", Muted, 12, wrap: false);
        left.AddChild(_count);
        body.AddChild(left);

        _detailScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        _detail = Column(10);
        _detail.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _detailScroll.AddChild(_detail);
        body.AddChild(_detailScroll);

        _footer = Text("", Muted, 12);
        column.AddChild(_footer);

        _services.Ctx.Tree.Root.AddChild(layer);
        _layer = layer;   // last: a build that threw is tried again the next time
    }

    void ShowSwitch() => _unobtainable.Text = "Unobtainable items: " + (ShowUnobtainable ? "shown" : "hidden");

    void ShowFooter() =>
        _footer.Text = (_data == null ? "" : $"Rebalance drops: {(WithRebalance ? "included" : "not included")}, like your character. ")
            + "Chances and evasion are base values, without bonuses and passives. Best source first: most items per enemy HP."
            + (_window.KeyLabel == "" ? "" : $"  {_window.KeyLabel} closes.");

    /// <summary>The window's size for the current screen: never larger than it.</summary>
    void Fit()
    {
        Vector2 screen = _services.Ctx.Tree.Root.GetVisibleRect().Size;
        _panel.CustomMinimumSize = new Vector2(Math.Min(1100, screen.X - 60), Math.Min(760, screen.Y - 60));
        _panel.ResetSize();
    }

    /// <summary>A Godot signal handler: nothing thrown reaches the game, nothing runs during offline progress.</summary>
    void Guarded(Action action)
    {
        if (GameAccess.IsComputingOffline) return;
        try { action(); }
        catch (Exception e) { _services.Log("Item browser: " + e); }
    }

    // ---------------------------------------------------------------- the list

    /// <summary>Fills the list for the search, filter and switches.</summary>
    void FillList()
    {
        if (_data == null) return;
        string[] words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int type = _type.GetSelectedId() - 1;
        bool rebalance = WithRebalance;
        _shown.Clear();
        _list.Clear();
        int obtainable = 0;
        foreach (BrowserItem item in _data.Items)
        {
            bool can = _data.Obtainable(item, rebalance);
            // IgnoreCompletion marks the game's unused and internal items
            if (!can && (!ShowUnobtainable || item.Item.IgnoreCompletion)) continue;
            if (type != AllTypes && (int)item.Category != type) continue;
            if (!words.All(w => item.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase))) continue;
            int row = _list.AddItem(item.Name, item.Item.Icon);
            _shown.Add(item);
            if (can) obtainable++;
            else
            {
                _list.SetItemCustomFgColor(row, new Color(1, 1, 1, 0.4f));
                _list.SetItemIconModulate(row, new Color(1, 1, 1, 0.4f));
            }
        }
        _count.Text = ShowUnobtainable ? $"{_shown.Count} items, {obtainable} obtainable" : $"{_shown.Count} obtainable items";

        // the selected item stays selected while it is in the list; otherwise the first one is shown
        int index = _selected == null ? -1 : _shown.IndexOf(_selected);
        if (index >= 0) SelectRow(index);
        else if (_shown.Count > 0)
        {
            SelectRow(0);
            Open(_shown[0]);
        }
        else
        {
            _selected = null;
            ShowDetail();
        }
    }

    void SelectRow(int index)
    {
        _list.Select(index);
        _list.EnsureCurrentIsVisible();
    }

    /// <summary>A click in the list.</summary>
    void Select(int index)
    {
        if (index < 0 || index >= _shown.Count) return;
        _history.Clear();
        Open(_shown[index]);
    }

    void Open(BrowserItem item)
    {
        _selected = item;
        ShowDetail();
        _detailScroll.ScrollVertical = 0;
    }

    /// <summary>A link to another item, also one the search or filter hides at the moment.</summary>
    void Follow(BrowserItem item)
    {
        if (_selected != null && !ReferenceEquals(_selected, item)) _history.Push(_selected);
        Jump(item);
    }

    void Back()
    {
        if (_history.TryPop(out BrowserItem? item)) Jump(item);
    }

    void Jump(BrowserItem item)
    {
        Open(item);
        int index = _shown.IndexOf(item);
        if (index >= 0) SelectRow(index);
        else _list.DeselectAll();
    }
}
