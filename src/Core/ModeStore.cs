using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace CombatOnlyGamemodes.Core;

// Compiled into the unit tests too: no Godot, game or loader types in this file.

/// <summary>
/// The game mode of every character the mod has seen, kept in one human-readable JSON file in the mod's folder.
/// The game has no game modes of its own (the save header always says "Test"), so this file is the only record.
///
/// Rules:
/// - When in doubt a character is Standard and not dead: unknown keys, key 0, unreadable entries and a corrupt file
///   all read as Standard. A death mark only counts for a HardcoreCombatOnly character.
/// - The file is read again before every query and every change (two copies of the game can run at once), and a
///   change is written to a temporary file that then replaces the real one, under a lock file shared by both copies.
/// - A file that cannot be parsed is renamed to modes.json.corrupt-&lt;utc time&gt; and the store starts empty.
/// - Nothing here throws into the caller except <see cref="MarkDead"/> on a character that is not Hardcore.
///   Input/output problems are logged; a change that could not be written stays in memory only until the next read.
/// </summary>
public sealed class ModeStore
{
    const int FormatVersion = 1;

    sealed class Entry
    {
        public GameMode Mode;
        public string Name = "";
        public List<Guid> Saves = new();
        public bool Dead;
        public string? DeathReason;
        public DateTime? DiedUtc;
        /// <summary>How often MarkDead was called again after the first death, and the latest such call.</summary>
        public int SeenAfterDeath;
        public DateTime? LastSeenAfterDeathUtc;
        public string? LastSeenAfterDeathReason;
    }

    /// <summary>How young a character may be (by its creation date) to count as just created.</summary>
    public static readonly TimeSpan NewCharacterMaxAge = TimeSpan.FromMinutes(5);
    /// <summary>How far in the future a creation date may lie (clock differences) and still count as just created.</summary>
    public static readonly TimeSpan NewCharacterMaxFuture = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Whether an opened character is one that was just created: its save is not on disk yet, its creation date
    /// (<paramref name="characterKey"/>, UTC ticks) is non-zero and within the last <see cref="NewCharacterMaxAge"/>
    /// (at most <see cref="NewCharacterMaxFuture"/> ahead), and the store does not know it yet. When in doubt: not new.
    /// </summary>
    public static bool IsNewCharacter(bool hasSaveInActiveId, long characterKey, bool knownCharacter, DateTime utcNow)
    {
        if (hasSaveInActiveId || knownCharacter || characterKey <= 0 || characterKey > DateTime.MaxValue.Ticks) return false;
        TimeSpan age = new DateTime(utcNow.Ticks, DateTimeKind.Utc) - new DateTime(characterKey, DateTimeKind.Utc);
        return age <= NewCharacterMaxAge && age >= -NewCharacterMaxFuture;
    }

    /// <summary>True when the store has an entry for the character (of any mode). False for key 0.</summary>
    public bool IsKnown(long characterKey)
    {
        if (characterKey == 0) return false;
        lock (_gate)
        {
            Reload();
            return _characters.ContainsKey(characterKey);
        }
    }

    readonly string _path;
    readonly Action<string>? _log;
    readonly object _gate = new();
    Dictionary<long, Entry> _characters = new();
    /// <summary>Set when a corrupt file could not be moved aside: writing would destroy it, so nothing is written.</summary>
    bool _writeBlocked;

    public ModeStore(string filePath, Action<string>? log = null)
    {
        _path = filePath;
        _log = log;
        lock (_gate) Reload();
    }

    /// <summary>The character's mode; Standard when the character is unknown or the key is 0.</summary>
    public GameMode GetMode(long characterKey)
    {
        if (characterKey == 0) return GameMode.Standard;
        lock (_gate)
        {
            Reload();
            return _characters.TryGetValue(characterKey, out Entry? e) ? e.Mode : GameMode.Standard;
        }
    }

    /// <summary>Records a character's mode (made at character creation). Ignored for key 0.</summary>
    public void SetMode(long characterKey, GameMode mode, string characterName, Guid saveId)
    {
        if (characterKey == 0)
        {
            Log($"SetMode ignored: the character has no creation date (mode {mode}, name '{characterName}').");
            return;
        }
        lock (_gate)
        {
            Change($"set character {characterKey} to {mode}", () =>
            {
                if (!_characters.TryGetValue(characterKey, out Entry? e)) _characters[characterKey] = e = new Entry();
                e.Mode = mode;
                e.Name = characterName ?? "";
                if (saveId != Guid.Empty && !e.Saves.Contains(saveId)) e.Saves.Add(saveId);
                return true;
            });
        }
    }

    /// <summary>Adds a save id to a known character. Does nothing for unknown characters or ids already known.</summary>
    public void RememberSave(long characterKey, Guid saveId)
    {
        if (characterKey == 0 || saveId == Guid.Empty) return;
        lock (_gate)
        {
            Reload();
            if (!_characters.TryGetValue(characterKey, out Entry? known) || known.Saves.Contains(saveId)) return;
            Change($"remember save {saveId} for character {characterKey}", () =>
            {
                if (!_characters.TryGetValue(characterKey, out Entry? e) || e.Saves.Contains(saveId)) return false;
                e.Saves.Add(saveId);
                return true;
            });
        }
    }

    /// <summary>True only for a HardcoreCombatOnly character that was marked dead.</summary>
    public bool IsDead(long characterKey)
    {
        if (characterKey == 0) return false;
        lock (_gate)
        {
            Reload();
            return _characters.TryGetValue(characterKey, out Entry? e) && CountsAsDead(e);
        }
    }

    /// <summary>
    /// Marks a HardcoreCombatOnly character dead. Throws <see cref="InvalidOperationException"/> for any other
    /// character (unknown, key 0, Standard, Combat Only): save files are deleted on the strength of this list.
    /// </summary>
    public void MarkDead(long characterKey, string reason)
    {
        lock (_gate)
        {
            Reload();
            GameMode mode = characterKey != 0 && _characters.TryGetValue(characterKey, out Entry? known) ? known.Mode : GameMode.Standard;
            if (!mode.IsHardcore())
                throw new InvalidOperationException($"Character {characterKey} is {mode.DisplayName()}, not Hardcore Combat Only: it cannot be marked dead.");
            Change($"mark character {characterKey} dead", () =>
            {
                // read again inside the lock file: the other copy of the game may have changed the entry
                if (!_characters.TryGetValue(characterKey, out Entry? e) || !e.Mode.IsHardcore())
                {
                    Log($"Character {characterKey} stopped being Hardcore Combat Only while it was marked dead; it is not marked.");
                    return false;
                }
                DateTime now = DateTime.UtcNow;
                if (e.Dead)
                {
                    // marked again (the dead character was opened again, e.g. from a cloud copy): the first
                    // reason and time stay, only the latest attempt is noted
                    e.DeathReason ??= reason;
                    e.DiedUtc ??= now;
                    e.SeenAfterDeath++;
                    e.LastSeenAfterDeathUtc = now;
                    e.LastSeenAfterDeathReason = reason;
                    return true;
                }
                e.Dead = true;
                e.DeathReason = reason;
                e.DiedUtc ??= now;
                return true;
            });
        }
    }

    /// <summary>The keys of every HardcoreCombatOnly character marked dead.</summary>
    public IReadOnlyCollection<long> DeadCharacters
    {
        get
        {
            lock (_gate)
            {
                Reload();
                return _characters.Where(kv => CountsAsDead(kv.Value)).Select(kv => kv.Key).ToArray();
            }
        }
    }

    /// <summary>The save ids seen for a character (empty when unknown).</summary>
    public IReadOnlyCollection<Guid> GetSaveIds(long characterKey)
    {
        if (characterKey == 0) return Array.Empty<Guid>();
        lock (_gate)
        {
            Reload();
            return _characters.TryGetValue(characterKey, out Entry? e) ? e.Saves.ToArray() : Array.Empty<Guid>();
        }
    }

    /// <summary>The character a save id belongs to. False when unknown, or when several characters claim it.</summary>
    public bool TryGetCharacterBySave(Guid saveId, out long characterKey)
    {
        characterKey = 0;
        if (saveId == Guid.Empty) return false;
        lock (_gate)
        {
            Reload();
            long[] owners = _characters.Where(kv => kv.Value.Saves.Contains(saveId)).Select(kv => kv.Key).ToArray();
            if (owners.Length > 1) Log($"Save {saveId} is listed for {owners.Length} characters; it is treated as unknown.");
            if (owners.Length != 1) return false;
            characterKey = owners[0];
            return true;
        }
    }

    static bool CountsAsDead(Entry e) => e.Dead && e.Mode.IsHardcore();

    // ---- file handling (all callers hold _gate) ----

    /// <summary>Under the lock file: read the file again, apply the change, write the file.</summary>
    void Change(string what, Func<bool> mutate)
    {
        using FileStream? fileLock = AcquireFileLock();
        bool fresh = Reload();
        bool changed = mutate();
        if (!changed) return;
        if (fileLock == null || !fresh || _writeBlocked)
        {
            Log($"Could not {what} on disk ({(fileLock == null ? "the store is locked by another copy of the game" : !fresh ? "the file could not be read" : "a corrupt file could not be moved aside")}); "
                + "the change is kept in memory only.");
            return;
        }
        Write();
    }

    FileStream? AcquireFileLock()
    {
        string lockPath = _path + ".lock";
        for (int attempt = 0; attempt < 80; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (Exception) { /* held by the other copy of the game: wait a little */ }
            Thread.Sleep(25);
        }
        return null;
    }

    /// <summary>Loads the file into memory. False when it could not be read (the old contents are kept then).</summary>
    bool Reload()
    {
        byte[] bytes;
        try
        {
            if (!File.Exists(_path))
            {
                _characters = new();
                return true;
            }
            bytes = File.ReadAllBytes(_path);
        }
        catch (Exception e)
        {
            Log($"Could not read {_path}: {e.Message}");
            return false;
        }

        try
        {
            _characters = Parse(bytes);
            _writeBlocked = false;
            return true;
        }
        catch (Exception e)   // anything the parser rejects means the file is not ours to trust
        {
            Quarantine(e.Message);
            _characters = new();
            return true;
        }
    }

    void Quarantine(string why)
    {
        string target = $"{_path}.corrupt-{DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture)}";
        try
        {
            File.Move(_path, target);
            _writeBlocked = false;
            Log($"{_path} could not be read ({why}). It was renamed to {Path.GetFileName(target)}; every character now counts as Standard.");
        }
        catch (Exception e)
        {
            _writeBlocked = true;
            Log($"{_path} could not be read ({why}) and could not be renamed ({e.Message}). Every character counts as Standard and nothing is written until it is fixed.");
        }
    }

    Dictionary<long, Entry> Parse(byte[] bytes)
    {
        var result = new Dictionary<long, Entry>();
        using JsonDocument doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("characters", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
            throw new FormatException("expected an object with a \"characters\" list");

        foreach (JsonElement item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("key", out JsonElement keyElement)
                || keyElement.ValueKind != JsonValueKind.Number || !keyElement.TryGetInt64(out long key) || key == 0)
            {
                Log("An entry without a valid \"key\" was skipped.");
                continue;
            }
            var entry = new Entry
            {
                Mode = ParseMode(item, key),
                Name = GetString(item, "name") ?? "",
                Dead = item.TryGetProperty("dead", out JsonElement dead) && dead.ValueKind == JsonValueKind.True,
                DeathReason = GetString(item, "deathReason"),
                DiedUtc = GetUtc(item, "diedUtc"),
                SeenAfterDeath = item.TryGetProperty("seenAfterDeath", out JsonElement seen) && seen.ValueKind == JsonValueKind.Number
                    && seen.TryGetInt32(out int count) && count > 0 ? count : 0,
                LastSeenAfterDeathUtc = GetUtc(item, "lastSeenAfterDeathUtc"),
                LastSeenAfterDeathReason = GetString(item, "lastSeenAfterDeathReason"),
            };
            if (item.TryGetProperty("saves", out JsonElement saves) && saves.ValueKind == JsonValueKind.Array)
                foreach (JsonElement s in saves.EnumerateArray())
                    if (s.ValueKind == JsonValueKind.String && Guid.TryParse(s.GetString(), out Guid id) && id != Guid.Empty && !entry.Saves.Contains(id))
                        entry.Saves.Add(id);
            result[key] = entry;
        }
        return result;
    }

    GameMode ParseMode(JsonElement item, long key)
    {
        string? text = GetString(item, "mode");
        // names only: Enum.TryParse would also take "2" or "1, 2"
        foreach (GameMode m in Enum.GetValues<GameMode>())
            if (string.Equals(text, m.ToString(), StringComparison.Ordinal)) return m;
        Log($"Character {key} has an unknown mode '{text}'; it counts as Standard.");
        return GameMode.Standard;
    }

    static string? GetString(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static DateTime? GetUtc(JsonElement item, string name) =>
        GetString(item, name) is { } text && DateTime.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime utc) ? utc : null;

    void Write()
    {
        string tmp = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
                    WriteJson(json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, _path, overwrite: true);   // MoveFileEx with replace: the real file is either old or new, never half written
        }
        catch (Exception e)
        {
            Log($"Could not write {_path}: {e.Message}");
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (Exception) { /* a stray .tmp file is harmless */ }
        }
    }

    void WriteJson(Utf8JsonWriter json)
    {
        json.WriteStartObject();
        json.WriteNumber("format", FormatVersion);
        json.WriteString("note", "Written by the Combat Only Gamemodes mod. key = the character's creation date (UTC ticks).");
        json.WriteStartArray("characters");
        foreach (var (key, e) in _characters.OrderBy(kv => kv.Key))
        {
            json.WriteStartObject();
            json.WriteNumber("key", key);
            if (key > 0 && key <= DateTime.MaxValue.Ticks)
                json.WriteString("createdUtc", new DateTime(key, DateTimeKind.Utc).ToString("u", CultureInfo.InvariantCulture));   // for people reading the file
            json.WriteString("name", e.Name);
            json.WriteString("mode", e.Mode.ToString());
            json.WriteStartArray("saves");
            foreach (Guid id in e.Saves) json.WriteStringValue(id.ToString("D"));
            json.WriteEndArray();
            json.WriteBoolean("dead", e.Dead);
            if (e.DeathReason != null) json.WriteString("deathReason", e.DeathReason);
            if (e.DiedUtc is { } died) json.WriteString("diedUtc", died.ToString("o", CultureInfo.InvariantCulture));
            if (e.SeenAfterDeath > 0) json.WriteNumber("seenAfterDeath", e.SeenAfterDeath);
            if (e.LastSeenAfterDeathUtc is { } seen) json.WriteString("lastSeenAfterDeathUtc", seen.ToString("o", CultureInfo.InvariantCulture));
            if (e.LastSeenAfterDeathReason != null) json.WriteString("lastSeenAfterDeathReason", e.LastSeenAfterDeathReason);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }

    void Log(string message)
    {
        try { _log?.Invoke("ModeStore: " + message); }
        catch (Exception) { /* a broken logger must not break the store */ }
    }
}
