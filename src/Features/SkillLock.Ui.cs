using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.GameMenus;
using GamesByMalcs.Melvor2.GameMenus.Pages;
using GamesByMalcs.Melvor2.GameMenus.Sidebar;
using GamesByMalcs.Melvor2.GameMenus.SidebarLegacy;
using Godot;

namespace CombatOnlyGameModes.Features;

// The UI half of SkillLock: the onboarding flag and header, both sidebars, and the current page.
public sealed partial class SkillLock
{
    const string CombatPageId = "MelvorBase:Combat";
    const int PageCheckFrames = 10;
    const int SidebarCheckFrames = 60;
    static readonly StringName s_update = "Update";

    readonly Intervention _pageSwitches = new();
    readonly Intervention _sidebarHides = new();
    (string Name, Dictionary<IGameEntity, SidebarOptionContainer> Options)[] _sidebars = [];
    EntityPage? _combatPage;
    bool _pageBroken;
    bool _sidebarBroken;

    void ResetUi()
    {
        _pageSwitches.Reset();
        _sidebarHides.Reset();
        _sidebars = [];
        _combatPage = null;
        _pageBroken = false;
        _sidebarBroken = false;
    }

    void StartUi(GameSession session)
    {
        Try("unlocking pages", () => session.Report(Name, UnlockPages(session)));

        _sidebarBroken = !Try("hiding sidebar skills", () =>
        {
            _sidebars = FindSidebars(session.View);
            session.Report(Name, "hidden: " + string.Join(", ", _sidebars.Select(s => Describe(HideSkills(s.Options), s.Name))));
        });

        Try("hiding shop categories", () => session.Report(Name, HideShopCategories(session)));
        Try("hiding bank slot purchases", () => session.Report(Name, HideBankSlotPurchases(session)));

        _pageBroken = !Try("leaving skill pages", () =>
        {
            if (!session.Game.Data.TryGetObject<EntityPage>(CombatPageId, out _combatPage))
                throw new GameMemberMissingException($"page {CombatPageId}", "not in the game data");
            if (LeaveSkillPage(session.View) is { } left) session.Report(Name, $"switched from the {left} page to Combat");
        });
    }

    void FrameUi(int frame)
    {
        GameSession session = _session!;
        if (!_pageBroken && frame % PageCheckFrames == 0)
            Guard(ref _pageBroken, "leaving skill pages", () =>
            {
                if (LeaveSkillPage(session.View) is { } left) _pageSwitches.Add(left);
            });
        // the sidebars are built once when the game screen is bound (GameView.cs:535-541) and a setting change only swaps
        // which one is visible (GameView.cs:701-710); this cheap re-check catches anything the game shows again
        if (!_sidebarBroken && frame % SidebarCheckFrames == 0)
            Guard(ref _sidebarBroken, "hiding sidebar skills", () =>
            {
                foreach (var (name, options) in _sidebars)
                    if (HideSkills(options) is var n && n.Entries + n.Categories > 0) _sidebarHides.Add(name, n.Entries + n.Categories);
            });
        _pageSwitches.ReportIfDue(session, Name, last => $"switched from the {last} page to Combat");
        _sidebarHides.ReportIfDue(session, Name, last => $"hid sidebar entries shown again in the {last} sidebar");
    }

    // ---- onboarding / header ----

    /// <summary>
    /// Combat, Bank, Shop and Quests are locked behind skilling in vanilla; with OnboardingSkipped every navigation button
    /// counts as unlocked (PageNavigationButton.cs:235-242), as the game's own "skip onboarding" button does (GameView.cs:329).
    /// The header buttons are bound to the game (GameHeader.cs:321-331) and re-evaluate on OnboardingSkippedChanged
    /// (PageNavigationButton.cs:143-150, 220-223); any still disabled is refreshed through its Godot-registered Update.
    /// </summary>
    string UnlockPages(GameSession session)
    {
        bool wasSet = session.Game.OnboardingSkipped;
        if (!wasSet) session.Game.OnboardingSkipped = true;   // saved with the character (Game.cs:264)

        int total = 0, enabled = 0, refreshed = 0;
        foreach (BasePageNavigationButton button in Descendants<BasePageNavigationButton>(session.View.Header))
        {
            // PageNavigationButton<T>.NavigationOption is protected (PageNavigationButton.cs:79)
            if (ReadPrivate<PageNavigationOption>(button, "NavigationOption")?.Page == null) continue;   // "Skills" has no page
            total++;
            if (button.Disabled)
            {
                button.Call(s_update);   // PageNavigationButton.cs:209-214, registered at :289
                refreshed++;
            }
            if (!button.Disabled) enabled++;
        }
        return $"onboarding flag {(wasSet ? "was already set" : "set (it is saved with the character)")}; "
            + $"header: {enabled}/{total} page buttons enabled" + (refreshed > 0 ? $", {refreshed} needed a refresh" : "");
    }

    // ---- sidebars ----

    static (string, Dictionary<IGameEntity, SidebarOptionContainer>)[] FindSidebars(GameView view)
    {
        // GameView.Sidebar / SidebarLegacy are private (GameView.cs:170, 173); each keeps its option containers by entity
        // in a private _options field (GameSidebar.cs:70, GameSidebarLegacy.cs:58), the same dictionary for the whole session
        GameSidebar sidebar = Reflect.Get<GameView, GameSidebar>(view, "Sidebar");
        GameSidebarLegacy legacy = Reflect.Get<GameView, GameSidebarLegacy>(view, "SidebarLegacy");
        return
        [
            ("new", ReadPrivate<Dictionary<IGameEntity, SidebarOptionContainer>>(sidebar, "_options")
                ?? throw new GameMemberMissingException("GameSidebar._options", "it is null")),
            ("legacy", ReadPrivate<Dictionary<IGameEntity, SidebarOptionContainer>>(legacy, "_options")
                ?? throw new GameMemberMissingException("GameSidebarLegacy._options", "it is null")),
        ];
    }

    /// <summary>
    /// Hides the option container of every non-combat skill (the game sets the visibility of the button inside it,
    /// never of the container), then every box left without a visible option: the legacy sidebar's NonCombat and
    /// Passive categories with their labels (GameSidebarLegacy.cs:168-193). Combat options are not touched.
    /// </summary>
    (int Entries, int Categories) HideSkills(Dictionary<IGameEntity, SidebarOptionContainer> options)
    {
        int entries = 0, categories = 0;
        var parents = new HashSet<Control>();
        foreach (var (entity, container) in options)
        {
            if (entity is not GameEntity skill || !_locked.Contains(skill) || !GodotObject.IsInstanceValid(container)) continue;
            if (container.Visible)
            {
                container.Visible = false;
                entries++;
            }
            if (container.GetParent() is Control parent) parents.Add(parent);
        }
        foreach (Control parent in parents)
        {
            if (!parent.Visible || parent.GetChildren().OfType<SidebarOptionContainer>().Any(c => c.Visible)) continue;
            parent.Visible = false;
            categories++;
        }
        return (entries, categories);
    }

    static string Describe((int Entries, int Categories) n, string sidebar) =>
        $"{n.Entries} entries" + (n.Categories > 0 ? $" and {n.Categories} emptied group{(n.Categories == 1 ? "" : "s")}" : "")
        + $" in the {sidebar} sidebar";

    // ---- current page ----

    /// <summary>Opens the Combat page when the current page shows a non-combat skill; returns that skill's id.</summary>
    string? LeaveSkillPage(GameView view)
    {
        // GameView.CurrentPage is private (GameView.cs:213); page ids equal entity ids (GameView.cs:372)
        var current = Reflect.Get<GameView, (GamePage Data, ActiveGamePage Active)?>(view, "CurrentPage");
        if (_combatPage == null || current?.Data is not EntityPage { Entity: GameEntity skill } || !_locked.Contains(skill))
            return null;
        view.SetCurrentPage(_combatPage);
        return skill.LocalId;
    }

    // ---- helpers ----

    static IEnumerable<T> Descendants<T>(Node root) where T : Node
    {
        foreach (Node child in root.GetChildren())
        {
            if (child is T hit) yield return hit;
            foreach (T deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    /// <summary>
    /// A private field or property of <paramref name="target"/>'s runtime type or one of its bases (Reflect only
    /// reads properties of a type known at compile time). Null when the member holds null.
    /// </summary>
    static T? ReadPrivate<T>(object target, string name) where T : class
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        for (Type? type = target.GetType(); type != null; type = type.BaseType)
        {
            object? value;
            if (type.GetField(name, flags) is { } field) value = field.GetValue(target);
            else if (type.GetProperty(name, flags) is { } property) value = property.GetValue(target);
            else continue;
            return value switch
            {
                null => null,
                T typed => typed,
                _ => throw new GameMemberMissingException($"{type.FullName}.{name}", $"it holds a {value.GetType().Name}, expected {typeof(T).Name}"),
            };
        }
        throw new GameMemberMissingException($"{target.GetType().FullName}.{name}", "no such field or property");
    }
}
