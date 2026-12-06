using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using CombatOnlyGamemodes.Core;
using GamesByMalcs.Melvor2.Saves;
using Godot;
using Environment = System.Environment;

namespace CombatOnlyGamemodes.Features;

// Deleting: the one guarded method that deletes anything, and what it needs.
public sealed partial class Permadeath
{
    /// <summary>In the mod folder: while it exists nothing is marked dead or deleted, only logged.</summary>
    const string DryRunMarker = "permadeath.dryrun";

    /// <summary>
    /// One delete and the claim it is made under: the open session (its own save), or a character the store says is
    /// dead (one of its saves). <see cref="GuardedDelete"/> checks the claim again; callers are not trusted.
    /// </summary>
    readonly record struct DeleteRequest(Guid SaveId, SourcedBackupSave? Backup, GameSession? Session, long DeadCharacterKey)
    {
        public static DeleteRequest ForSession(GameSession session, SourcedBackupSave? backup = null) =>
            new(session.SaveId, backup, session, 0);

        public static DeleteRequest ForDeadCharacter(long characterKey, Guid saveId, SourcedBackupSave? backup = null) =>
            new(saveId, backup, null, characterKey);
    }

    /// <summary>A delete that was asked for: refused, failed at once, or running/finished in the game.</summary>
    sealed class DeleteOp
    {
        DeleteOp(string what, Task? task, string? problem)
        {
            What = what;
            Task = task;
            Problem = problem;
        }

        public string What { get; }
        public long StartedMs { get; } = Environment.TickCount64;
        /// <summary>The game's delete; null when nothing was started.</summary>
        public Task? Task { get; }
        /// <summary>Why nothing was started.</summary>
        public string? Problem { get; }
        public bool IsDone => Task == null || Task.IsCompleted;
        /// <summary>True once its outcome was logged.</summary>
        public bool Logged { get; set; }

        public static DeleteOp Refused(string what, string why) => new(what, null, "refused, nothing deleted: " + why);
        public static DeleteOp Failed(string what, Exception e) => new(what, null, "failed: " + Describe(e));
        public static DeleteOp Started(string what, Task task) => new(what, task, null);

        /// <summary>What went wrong; empty when it was deleted.</summary>
        public List<string> Problems()
        {
            if (Problem != null) return [Problem];
            if (Task == null || !Task.IsCompleted) return ["still running"];
            if (Task.IsCanceled) return ["cancelled"];
            if (Task.IsFaulted) return Task.Exception!.InnerExceptions.Select(e => "failed: " + Describe(e)).ToList();
            // SaveManager.DeleteSaveWithIdAsync reports each source's failure in its result (SaveManager.cs:390-441)
            if (Task is Task<List<SaveException>> save) return save.Result.Select(e => "failed: " + Describe(e)).ToList();
            return [];
        }

        static string Describe(Exception e) =>
            $"{e.GetType().Name}: {e.Message}" + (e.InnerException != null ? $" ({e.InnerException.Message})" : "");
    }

    /// <summary>
    /// THE ONLY PLACE IN THE MOD THAT DELETES ANYTHING: a save through SaveManager.DeleteSaveWithIdAsync, a rolling
    /// backup through its save source's protected delete. It trusts no caller: every rule is checked here, at the
    /// moment of the delete, against modes.json read again from disk.
    ///   I1  The id is not Guid.Empty, and either
    ///       - it is the SaveId of the open session, the session is active, Hardcore Combat Only, has a character key,
    ///         and the store says now that this character is Hardcore Combat Only and marked dead (MarkDead comes
    ///         before any delete; see BeginKill), or
    ///       - the store lists it among the saves of a character it says is dead (IsDead is only ever true for a
    ///         Hardcore Combat Only character);
    ///       and, for both: modes.json lists the id under exactly one character, the one claimed
    ///       (ModeStore.TryGetCharacterBySave is false when several characters list it). A save listed under two
    ///       characters (a hand-edited or damaged file; one of them may be Standard) or under another character is
    ///       never deleted. SessionWatcher records the open save under its character before Start
    ///       (SessionWatcher.Open: SetMode for a new character, RememberSave for a known one); when that write did not
    ///       reach the disk, this fails closed.
    ///   I2  Hence nothing for Standard or Combat Only, for an unknown character (key 0 or not in the store), while
    ///       modes.json cannot be read (refused outright; its delete queries also answer not dead / empty then), or
    ///       for a closed session.
    ///   I4  The save is deleted with backup: false (true would first write a NEW backup of it), and no file is ever
    ///       deleted with System.IO: only the game's own save sources delete.
    ///   And: main thread only (the save sources raise events the main menu's nodes handle), never in dry run, and a
    ///   backup only while the game still lists it for this id and its source is active (logged in).
    /// A refusal deletes nothing; it comes back as the operation's problem.
    /// </summary>
    DeleteOp GuardedDelete(ModServices services, DeleteRequest request)
    {
        Guid id = request.SaveId;
        SourcedBackupSave? backup = request.Backup;
        string what = backup != null ? DescribeBackup(backup) : DescribeSave(id);
        DeleteOp Refuse(string why) => DeleteOp.Refused(what, why);

        if (OS.GetThreadCallerId() != OS.GetMainThreadId()) return Refuse("not on the main thread");
        if (id == Guid.Empty) return Refuse("no save id");
        if (IsDryRun(services)) return Refuse($"dry run ({DryRunMarker} exists)");

        ModeStore store = services.Store;
        // the queries below fail closed on an unreadable file; this says so instead of a misleading reason
        if (!store.IsReadable) return Refuse("modes.json cannot be read right now");
        long claimedKey;
        if (request.Session is { } session)
        {
            claimedKey = session.CharacterKey;
            if (!session.IsActive) return Refuse("the character is closed");
            if (!session.Mode.IsHardcore() || claimedKey == 0) return Refuse("the character is not Hardcore Combat Only");
            if (session.SaveId != id) return Refuse("it is not the open character's save");
            if (!store.GetMode(claimedKey).IsHardcore()) return Refuse("modes.json does not say Hardcore Combat Only");
            if (!store.IsDead(claimedKey)) return Refuse("the character is not marked dead");
        }
        else
        {
            claimedKey = request.DeadCharacterKey;
            if (claimedKey == 0 || !store.IsDead(claimedKey)) return Refuse("the character is not marked dead");
            if (!store.GetSaveIds(claimedKey).Contains(id)) return Refuse("it is not one of the dead character's saves");
        }
        // I1, one owner, for both claims: exactly one character lists this save in modes.json, and it is the claimed one
        if (!store.TryGetCharacterBySave(id, out long owner) || owner != claimedKey)
            return Refuse($"save {id} is recorded for more than one character or for a different character — not deleted");

        try
        {
            if (backup == null)
                // I4: backup: false. Deletes in every active source that holds the id (SaveManager.cs:390-441).
                return DeleteOp.Started(what, SaveManager.DeleteSaveWithIdAsync(id, backup: false));

            if (backup.Id != id) return Refuse("the backup belongs to another save");
            if (!backup.Source.IsActive) return Refuse($"{SourceName(backup.Source)} is not active (logged out?)");
            if (!IsStillListed(backup)) return Refuse("the game no longer lists this backup");
            MethodInfo delete = BackupDeleteMethod(backup.Source);
            object? result = delete.Invoke(backup.Source, [id, backup.Number]);
            return DeleteOp.Started(what, result as Task ?? Task.CompletedTask);
        }
        catch (Exception e)
        {
            return DeleteOp.Failed(what, e is TargetInvocationException { InnerException: { } inner } ? inner : e);
        }
    }

    /// <summary>
    /// The protected per-backup delete of a save source; there is no public one. Sync sources:
    /// BaseSyncSaveSource.DeleteBackupWithIdInternal(Guid, int) (decomp Saves\BaseSyncSaveSource.cs:162; local files
    /// through the save store, which also deletes the Steam cloud copy: LocalSaveSource.cs:489-493,
    /// LocalCloudSaveStore.cs:66-77). Async sources: BaseAsyncSaveSource.DeleteBackupWithIdInternalAsync(Guid, int)
    /// (Saves\BaseAsyncSaveSource.cs:160; Melvor cloud: Cloud\CloudSaveSource.cs:257-261). Neither updates the
    /// game's backup lists; the main menu reloads them.
    /// </summary>
    static MethodInfo BackupDeleteMethod(ISaveSource source)
    {
        Type type = source.GetType();
        (string name, Type returns) = source switch
        {
            ISyncSaveSource => ("DeleteBackupWithIdInternal", typeof(void)),
            IAsyncSaveSource => ("DeleteBackupWithIdInternalAsync", typeof(Task)),
            _ => throw new GameMemberMissingException($"{type.FullName}.DeleteBackupWithIdInternal", "the source is neither a sync nor an async save source"),
        };
        MethodInfo? method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            null, [typeof(Guid), typeof(int)], null);
        if (method == null || method.ReturnType != returns)
            throw new GameMemberMissingException($"{type.FullName}.{name}",
                method == null ? "no such method" : $"it returns {method.ReturnType.Name}, expected {returns.Name}");
        return method;
    }

    /// <summary>Every rolling backup the game lists for the id, with its source (SaveManager.cs:75, SourcedBackupSave.cs).</summary>
    static SourcedBackupSave[] BackupsOf(Guid id) =>
        SaveManager.BackupSaves.TryGetValue(id, out SourcedBackupSaves? list) ? list.Backups.ToArray() : [];

    static bool IsStillListed(SourcedBackupSave backup) =>
        SaveManager.BackupSaves.TryGetValue(backup.Id, out SourcedBackupSaves? list)
        && list.Backups.Any(b => ReferenceEquals(b.Source, backup.Source) && b.Number == backup.Number);

    /// <summary>How modes.json ties a save id to characters (the one-owner rule of I1).</summary>
    enum Ownership { Sole, Unreadable, OtherCharacter, Shared, NotRecorded }

    /// <summary>
    /// The one-owner rule of I1, checked early so a broken record is reported once, before anything happens.
    /// GuardedDelete checks it again on its own. An unreadable file is told apart from a broken record, because the
    /// store's fail-closed answers (TryGetCharacterBySave false, GetSaveIds empty) look like one.
    /// </summary>
    static Ownership CheckOwnership(ModeStore store, Guid id, long characterKey, out long otherKey)
    {
        otherKey = 0;
        if (!store.IsReadable) return Ownership.Unreadable;
        if (store.TryGetCharacterBySave(id, out long owner))
        {
            if (owner == characterKey) return Ownership.Sole;
            otherKey = owner;
            return Ownership.OtherCharacter;
        }
        if (!store.IsReadable) return Ownership.Unreadable;   // it may have become unreadable in between
        return store.GetSaveIds(characterKey).Contains(id) ? Ownership.Shared : Ownership.NotRecorded;
    }

    static string DescribeOwnership(Ownership ownership, Guid id, long otherKey) => ownership switch
    {
        Ownership.Sole => $"save {id} is recorded for this character alone",
        Ownership.Unreadable => "modes.json cannot be read right now",
        Ownership.OtherCharacter => $"save {id} is recorded for a different character ({otherKey}) in modes.json",
        Ownership.Shared => $"save {id} is recorded for more than one character in modes.json",
        _ => $"save {id} is not recorded for this character alone in modes.json",
    };

    /// <summary>For the notice: why the save was left alone.</summary>
    static string PlayerWords(Ownership ownership) => ownership switch
    {
        Ownership.OtherCharacter => "the mod's records give its save slot to another character",
        Ownership.Shared => "its save slot is shared with another character in the mod's records",
        _ => "the mod's records do not tie its save slot to this character alone",
    };

    static bool IsDryRun(ModServices services) => File.Exists(Path.Combine(services.Ctx.Directory, DryRunMarker));

    /// <summary>Logs how a delete ended (once) and adds its problems to <paramref name="problems"/>.</summary>
    static void LogOutcome(ModServices services, DeleteOp op, List<string>? problems)
    {
        List<string> outcome = op.Problems();
        op.Logged = op.IsDone;
        if (outcome.Count == 0) services.Log($"Permadeath: deleted {op.What}");
        foreach (string problem in outcome)
        {
            services.Log($"Permadeath: {op.What}: {problem}");
            problems?.Add($"{op.What}: {problem}");
        }
    }

    // ---- names for the log (main thread: the source names are translated) ----

    static string DescribeSave(Guid id) =>
        SaveManager.StoredSaves.TryGetValue(id, out StoredSaves? stored) && stored.HasSave
            ? $"save {id} (in {string.Join(", ", stored.Saves.Keys.Select(SourceName))})"
            : $"save {id} (not stored anywhere)";

    static string DescribeBackup(SourcedBackupSave backup) =>
        $"backup {backup.Number} of save {backup.Id} in {SourceName(backup.Source)}"
        + (backup.Source is LocalSaveSource ? $" (save_backups\\{backup.Id}_{backup.Number}.bak)" : "")   // LocalSaveSource.cs:438-446
        + $", made {backup.Header.Timestamp.ToLocalTime():g}";

    static string SourceName(ISaveSource source)
    {
        try { return source.DisplayName.Text; }
        catch (Exception) { return source.GetType().Name; }
    }
}
