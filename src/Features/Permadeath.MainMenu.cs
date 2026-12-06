using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.MainMenu;
using GamesByMalcs.Melvor2.Saves;
using Godot;
using MelvorModLoader;
using Environment = System.Environment;

namespace CombatOnlyGameModes.Features;

// The main menu: deleting again what came back of a dead character, and telling the player what happened.
public sealed partial class Permadeath
{
    /// <summary>When the save list is checked after the main menu opens. Main loads it before the menu shows
    /// (MainMenuState.OnLoad, Main.cs:613-625); the later checks catch a cloud write that was still on its way.</summary>
    static readonly long[] MenuCheckDelaysMs = [0, 3_000, 10_000];
    /// <summary>Frames on the main menu before the death notice shows (the loading screen goes away first).</summary>
    const int NoticeDelayFrames = 3;
    /// <summary>How long a delete may run before the sweeps stop waiting for it.</summary>
    const long MenuOpPatienceMs = 60_000;

    /// <summary>What the player is told on the main menu. UndeletableSave/Why: the save was left alone (one-owner rule).</summary>
    sealed record Notice(string CharacterName, string Reason, bool DryRun, bool Incomplete, Guid? UndeletableSave, string? UndeletableWhy);

    /// <summary>Deletes started from the main menu (and left over from a closed character) whose end is not logged yet.</summary>
    readonly List<DeleteOp> _menuOps = new();
    /// <summary>Save ids of dead characters that failed the one-owner rule: logged once, left alone until the game restarts.</summary>
    readonly HashSet<Guid> _ownershipReported = new();
    /// <summary>Set while sweeps are skipped because modes.json cannot be read (logged once per such stretch).</summary>
    bool _sweepBlockedLogged;
    ModServices? _services;
    Main? _main;
    Notice? _notice;
    long _menuOpenedMs;
    int _menuFrames;
    int _menuChecksDone = MenuCheckDelaysMs.Length;
    bool _sweepDue;
    /// <summary>Backups were deleted (when a character died or by a sweep): the lists are read again before the next sweep.</summary>
    bool _refreshBackups;
    Task? _backupRefresh;
    long _backupRefreshStartedMs;
    /// <summary>Set by SaveManager's save events on any thread; read and cleared on the main thread.</summary>
    int _savesChanged;

    public void OnMainMenu(ModServices services)
    {
        EnsureMenuHooks(services);
        _menuOpenedMs = Environment.TickCount64;
        _menuFrames = 0;
        _menuChecksDone = 0;   // the first check runs on the next frame, once Main has finished showing the menu
    }

    /// <summary>For as long as the game runs: they are not about one character, so Stop leaves them alone.</summary>
    void EnsureMenuHooks(ModServices services)
    {
        if (_services != null) return;
        _services = services;
        services.Ctx.Frame += OnMenuFrame;
        // public static events, raised from AddOrUpdateStoredSave (decomp Saves\SaveManager.cs:121-123, 803-814) on
        // whatever thread a save source reports on: a cloud save written after the list was loaded shows up here
        SaveManager.SaveAdded += OnStoredSavesChanged;
        SaveManager.SaveChanged += OnStoredSavesChanged;
    }

    void OnStoredSavesChanged(object? sender, StoredSavesChangedEventArgs e) => Interlocked.Exchange(ref _savesChanged, 1);

    void OnMenuFrame()
    {
        ModServices? services = _services;
        if (services == null) return;
        try
        {
            PumpMenuOps(services);
            bool savesChanged = Interlocked.Exchange(ref _savesChanged, 0) != 0;   // dropped outside the main menu
            if (!IsOnMainMenu(services)) return;
            _menuFrames++;

            if (_notice is { } notice && _menuFrames >= NoticeDelayFrames)
            {
                _notice = null;
                ShowNotice(services, notice);
            }

            if (savesChanged) _sweepDue = true;
            long since = Environment.TickCount64 - _menuOpenedMs;
            while (_menuChecksDone < MenuCheckDelaysMs.Length && since >= MenuCheckDelaysMs[_menuChecksDone])
            {
                _menuChecksDone++;
                _sweepDue = true;
            }
            // one thing at a time, and never while a save is being opened (the menu sets the id first: MainMenuView.cs:250-254)
            if (_menuOps.Count > 0 || SaveManager.HasActiveSaveId || IsRefreshingBackups(services)) return;
            if (_refreshBackups)
            {
                // deleted backups are still in the game's lists: read them again, and sweep only once that is done,
                // so a sweep never decides from the old lists
                _refreshBackups = false;
                _backupRefreshStartedMs = Environment.TickCount64;
                _backupRefresh = RefreshBackupLists(services);
                return;
            }
            if (_sweepDue)
            {
                _sweepDue = false;
                Sweep(services);
            }
        }
        catch (Exception e) { services.Log("Permadeath (main menu): " + e); }   // never let the loader drop the handler
    }

    /// <summary>True while a backup-list refresh runs (waited for at most <see cref="MenuOpPatienceMs"/>).</summary>
    bool IsRefreshingBackups(ModServices services)
    {
        if (_backupRefresh == null) return false;
        if (!_backupRefresh.IsCompleted)
        {
            if (Environment.TickCount64 - _backupRefreshStartedMs <= MenuOpPatienceMs) return true;
            services.Log($"Permadeath: reloading the backup lists did not finish in {MenuOpPatienceMs / 1000} s; no longer waited for.");
        }
        _backupRefresh = null;
        return false;
    }

    bool IsOnMainMenu(ModServices services)
    {
        if (_main == null || !GodotObject.IsInstanceValid(_main))
            _main = services.Ctx.Tree.CurrentScene as Main ?? GameAccess.FindNode<Main>();
        // Main.State is public; it still says MainMenu while the next state loads (Main.cs:831-846, 1060-1074)
        return _main?.State?.Mode == ApplicationMode.MainMenu;
    }

    // ---- 3. deleting again ----

    void Sweep(ModServices services)
    {
        ModeStore store = services.Store;
        // while modes.json cannot be read the store answers "no dead characters": no sweep this round, one log line
        if (!store.IsReadable)
        {
            if (!_sweepBlockedLogged) services.Log("Permadeath: modes.json cannot be read right now; the main-menu check is skipped until it can (nothing is deleted meanwhile).");
            _sweepBlockedLogged = true;
            return;
        }
        _sweepBlockedLogged = false;
        bool dryRun = IsDryRun(services);
        foreach (long key in store.DeadCharacters)
            foreach (Guid id in store.GetSaveIds(key))
                SweepSave(services, key, id, dryRun);
    }

    /// <summary>One save id of a dead character: deleted again, with its backups, if the game still knows it.</summary>
    void SweepSave(ModServices services, long key, Guid id, bool dryRun)
    {
        SaveManager.StoredSaves.TryGetValue(id, out StoredSaves? stored);   // SaveManager.cs:73, 297-300
        bool known = stored is { HasSave: true };
        SourcedBackupSave[] backups = BackupsOf(id);
        if (!known && backups.Length == 0) return;   // nothing of it left: the usual case

        // I1, one owner: a save id listed under more than one character is never touched (GuardedDelete checks it too).
        // Logged once per game run and not asked about again (the store logs each time it is asked).
        if (_ownershipReported.Contains(id)) return;
        Ownership ownership = CheckOwnership(services.Store, id, key, out long otherKey);
        if (ownership == Ownership.Unreadable) return;   // no verdict: the next sweep asks again
        if (ownership != Ownership.Sole)
        {
            _ownershipReported.Add(id);
            services.Log($"Permadeath: dead character {key}: {DescribeOwnership(ownership, id, otherKey)} — not deleted; "
                + "the player has to delete it on the main menu. Not checked again until the game restarts.");
            return;
        }

        // I6: read what the game knows of the save first. A corrupt one is left alone and reported. The character
        // name is only logged: it can be changed, so it decides nothing.
        var holders = new List<string>();
        foreach ((ISaveSource source, IStoredSave save) in stored?.Saves ?? new Dictionary<ISaveSource, IStoredSave>())
        {
            SaveHeader header = save.Header;
            if (header.IsCorrupt)
            {
                services.Log($"Permadeath: save {id} of dead character {key} is corrupt in {SourceName(source)}: left alone, nothing of it deleted.");
                return;
            }
            holders.Add($"'{header.CharacterName}' in {SourceName(source)}");
        }
        SourcedBackupSave[] readable = backups.Where(b => !b.Header.IsCorrupt).ToArray();
        foreach (SourcedBackupSave corrupt in backups.Where(b => b.Header.IsCorrupt))
            services.Log($"Permadeath: {DescribeBackup(corrupt)} of dead character {key} is corrupt: left alone.");

        // fail closed: a game member missing means nothing of this save is deleted
        try { foreach (SourcedBackupSave backup in readable) BackupDeleteMethod(backup.Source); }
        catch (GameMemberMissingException e)
        {
            services.Log($"Permadeath: save {id} of dead character {key} is still there, but nothing is deleted: {e.Message}");
            return;
        }

        services.Log($"Permadeath: dead character {key} still has save {id} ({(known ? string.Join(", ", holders) : "no save, only backups")}; "
            + $"{readable.Length} backups){(dryRun ? ": DRY RUN, would delete:" : ": deleting it again.")}");
        if (dryRun)
        {
            if (known) services.Log($"Permadeath: DRY RUN: would delete {DescribeSave(id)}");
            foreach (SourcedBackupSave backup in readable) services.Log($"Permadeath: DRY RUN: would delete {DescribeBackup(backup)}");
            return;
        }

        if (known) _menuOps.Add(GuardedDelete(services, DeleteRequest.ForDeadCharacter(key, id)));
        foreach (SourcedBackupSave backup in readable)
            _menuOps.Add(GuardedDelete(services, DeleteRequest.ForDeadCharacter(key, id, backup)));
        _refreshBackups |= readable.Length > 0;
        PumpMenuOps(services);   // the local ones are done already
    }

    void PumpMenuOps(ModServices services)
    {
        if (_menuOps.Count == 0) return;
        foreach (DeleteOp op in _menuOps.ToArray())
        {
            if (op.IsDone)
            {
                if (!op.Logged) LogOutcome(services, op, null);
                _menuOps.Remove(op);
            }
            else if (Environment.TickCount64 - op.StartedMs > MenuOpPatienceMs)
            {
                // a cloud call that never answers must not hold up every later sweep
                services.Log($"Permadeath: {op.What}: no answer after {MenuOpPatienceMs / 1000} s, no longer waited for; the next sweep checks again.");
                _menuOps.Remove(op);
            }
        }
    }

    /// <summary>
    /// The protected backup delete leaves the game's backup lists as they were, so the menu would still offer the
    /// deleted backups and a sweep would try them again. SaveManager.LoadBackupSavesAsync (public,
    /// Saves\SaveManager.cs:699-746) reads them again from every active source (the local one before it returns, the
    /// cloud one when its task ends); it only reads.
    /// </summary>
    static Task RefreshBackupLists(ModServices services)
    {
        Task<List<SaveException>> reload = SaveManager.LoadBackupSavesAsync();
        // the continuation only logs (the loader's log is thread-safe)
        reload.ContinueWith(t =>
        {
            if (t.IsFaulted) services.Log("Permadeath: reloading the backup lists failed: " + t.Exception!.GetBaseException().Message);
            else foreach (SaveException e in t.Result) services.Log("Permadeath: reloading the backup lists: " + e.Message);
        }, TaskScheduler.Default);
        return reload;
    }

    // ---- 2e. telling the player ----

    /// <summary>
    /// A plain AcceptDialog, put where the game puts its own "Delete Save?" dialog (MainMenu\SaveSelectPanel.cs:261-280)
    /// so it gets the game's theme. Not exclusive: the main menu stays usable behind it. Freed when closed, and with
    /// the main menu when that goes.
    /// </summary>
    static void ShowNotice(ModServices services, Notice notice)
    {
        string text = notice.UndeletableSave is { } slot
            ? $"{notice.CharacterName} has died. This Hardcore Combat Only character's save could not be removed "
              + $"automatically: {notice.UndeletableWhy} (save slot {slot}).\n\nPlease delete the save \"{notice.CharacterName}\" "
              + $"yourself here on the main menu.\n\n{notice.Reason}"
            : $"{notice.CharacterName} has died. This Hardcore Combat Only character's save has been deleted.\n\n{notice.Reason}";
        if (notice.DryRun) text += "\n\n(dry run — nothing was deleted)";
        else if (notice.Incomplete) text += "\n\nNot every copy could be deleted yet; the mod tries again each time the main menu opens. The log has the details.";

        var dialog = new AcceptDialog
        {
            Name = "CombatOnlyGameModesPermadeath",
            Title = "Hardcore Combat Only",
            DialogText = text,
            DialogAutowrap = true,
            Exclusive = false,
        };
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;   // also the window's close button
        Node parent = GameAccess.FindNode<SaveSelectPanel>() as Node ?? services.Ctx.Tree.Root;
        parent.AddChild(dialog);
        dialog.PopupCentered(new Vector2I(480, 0));
        services.Log($"Permadeath: told the player that {notice.CharacterName} died{(notice.DryRun ? " (dry run)" : "")}.");
    }
}
