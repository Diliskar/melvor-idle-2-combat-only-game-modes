using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace CombatOnlyGameModes.Core;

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
///   Input/output problems are logged. A change returns whether it is on disk; one that could not be written is
///   undone in memory too, so memory never holds what the disk does not.
/// - While the file exists but cannot be read, the queries that can lead to deleting a save (IsDead,
///   DeadCharacters, GetSaveIds, TryGetCharacterBySave) answer false/empty; GetMode and IsKnown answer from the last
///   successful read; <see cref="IsReadable"/> tells which case it is.
/// - The per-character Rebalance flag only counts for a combat-only character and plays no part in any of the queries
///   above; GetRebalance answers from the last successful read like GetMode.
/// </summary>
public sealed class ModeStore
{
    const int FormatVersion = 1;

    sealed class Entry
    {
        public GameMode Mode;
        public string Name = "";
        public List<Guid> Saves = new();
        /// <summary>Whether the Rebalance switch is on for this character. Only counts for a combat-only character.</summary>
        public bool Rebalance;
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

    /// <summary>
    /// True when the store has an entry for the character (of any mode). False for key 0. When the file exists but
    /// cannot be read right now, answers from the last successful read.
    /// </summary>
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
    /// <summary>What the file said at the last successful read or write. Never holds a change that is not on disk.</summary>
    Dictionary<long, Entry> _characters = new();
    /// <summary>Set when a corrupt file could not be moved aside: writing would destroy it, so nothing is written.</summary>
    bool _writeBlocked;
    /// <summary>Set when the file exists but the last attempt to read it failed (locked, no access...).</summary>
    bool _readFailed;

    public ModeStore(string filePath, Action<string>? log = null)
    {
        _path = filePath;
        _log = log;
        lock (_gate) Reload();
    }

    /// <summary>
    /// Whether the file can be read right now (a missing file counts as readable: it means "no characters"). Lets a
    /// caller tell "not dead" apart from "the store cannot say": the destructive queries answer false/empty then.
    /// </summary>
    public bool IsReadable
    {
        get
        {
            lock (_gate) return Reload();
        }
    }

    /// <summary>
    /// The character's mode; Standard when the character is unknown or the key is 0. When the file exists but
    /// cannot be read right now, answers from the last successful read (a passing lock must not make a Hardcore
    /// character Standard in the middle of a session).
    /// </summary>
    public GameMode GetMode(long characterKey)
    {
        if (characterKey == 0) return GameMode.Standard;
        lock (_gate)
        {
            Reload();
            return _characters.TryGetValue(characterKey, out Entry? e) ? e.Mode : GameMode.Standard;
        }
    }

    /// <summary>
    /// Records a character's mode, name and save id. Ignored for key 0 (returns false). True when the change is on
    /// disk; false (logged, nothing changed in memory either) when it could not be written. Leaves the Rebalance flag
    /// as it is.
    /// </summary>
    public bool SetMode(long characterKey, GameMode mode, string characterName, Guid saveId) =>
        RecordMode(characterKey, mode, characterName, saveId, rebalance: null);

    /// <summary>
    /// Records a new character's mode, name, save id and Rebalance choice in one write, so the choice cannot be lost
    /// between two writes. Does what the four-argument SetMode does and sets the Rebalance flag to
    /// <paramref name="rebalance"/> for a Combat Only or Hardcore Combat Only character, to false for any other mode.
    /// Ignored for key 0 (returns false). True when the change is on disk; false (logged, nothing changed in memory
    /// either) when it could not be written.
    /// </summary>
    public bool SetMode(long characterKey, GameMode mode, string characterName, Guid saveId, bool rebalance) =>
        RecordMode(characterKey, mode, characterName, saveId, rebalance);

    /// <summary>Both SetMode overloads; a null <paramref name="rebalance"/> leaves the flag as it is.</summary>
    bool RecordMode(long characterKey, GameMode mode, string characterName, Guid saveId, bool? rebalance)
    {
        if (characterKey == 0)
        {
            Log($"SetMode ignored: the character has no creation date (mode {mode}, name '{characterName}').");
            return false;
        }
        lock (_gate)
        {
            return Change($"set character {characterKey} to {mode}", () =>
            {
                if (!_characters.TryGetValue(characterKey, out Entry? e)) _characters[characterKey] = e = new Entry();
                e.Mode = mode;
                e.Name = characterName ?? "";
                if (saveId != Guid.Empty && !e.Saves.Contains(saveId)) e.Saves.Add(saveId);
                if (rebalance is { } on) e.Rebalance = on && mode.IsCombatOnly();
                return true;
            });
        }
    }

    /// <summary>
    /// Adds a save id to a known character. True when the id is on disk for that character now (also when it already
    /// was); false for unknown characters, key 0, an empty id, or when it could not be written.
    /// </summary>
    public bool RememberSave(long characterKey, Guid saveId)
    {
        if (characterKey == 0 || saveId == Guid.Empty) return false;
        lock (_gate)
        {
            if (!Reload() || !_characters.TryGetValue(characterKey, out Entry? known)) return false;
            if (known.Saves.Contains(saveId)) return true;
            return Change($"remember save {saveId} for character {characterKey}", () =>
            {
                if (!_characters.TryGetValue(characterKey, out Entry? e)) return false;
                if (e.Saves.Contains(saveId)) return null;
                e.Saves.Add(saveId);
                return true;
            });
        }
    }

    /// <summary>
    /// Whether the Rebalance switch is on for the character. False for key 0, unknown characters and characters that
    /// are not Combat Only or Hardcore Combat Only (whatever the file says). When the file exists but cannot be read
    /// right now, answers from the last successful read.
    /// </summary>
    public bool GetRebalance(long characterKey)
    {
        if (characterKey == 0) return false;
        lock (_gate)
        {
            Reload();
            return _characters.TryGetValue(characterKey, out Entry? e) && e.Mode.IsCombatOnly() && e.Rebalance;
        }
    }

    /// <summary>
    /// Turns the Rebalance switch on or off for a known combat-only character. True when the value is on disk for that
    /// character now (also when it already was); false (logged, nothing changed in memory either) for key 0, unknown
    /// characters, characters that are not Combat Only or Hardcore Combat Only, or when it could not be written.
    /// </summary>
    public bool SetRebalance(long characterKey, bool on)
    {
        if (characterKey == 0)
        {
            Log($"SetRebalance ignored: the character has no creation date (rebalance {on}).");
            return false;
        }
        lock (_gate)
        {
            return Change($"set rebalance {(on ? "on" : "off")} for character {characterKey}", () =>
            {
                // judged after the re-read inside the lock file: the other copy of the game may have changed the entry
                if (!_characters.TryGetValue(characterKey, out Entry? e) || !e.Mode.IsCombatOnly())
                {
                    GameMode mode = e?.Mode ?? GameMode.Standard;
                    Log($"Rebalance not set for character {characterKey}: it is {(e == null ? "unknown" : mode.DisplayName())}, not combat-only.");
                    return false;
                }
                if (e.Rebalance == on) return null;
                e.Rebalance = on;
                return true;
            });
        }
    }

    /// <summary>
    /// Updates a known character's name (the player may rename a character in the game). The name is only a label for
    /// people reading the file: nothing is decided by it, and nothing else in the entry changes. True when the name is
    /// on disk for that character now (also when it already was); false for unknown characters and key 0 (no entry
    /// is created), or (logged, nothing changed in memory either) when it could not be written.
    /// </summary>
    public bool SetName(long characterKey, string characterName)
    {
        if (characterKey == 0) return false;
        string name = characterName ?? "";
        lock (_gate)
        {
            if (!Reload() || !_characters.TryGetValue(characterKey, out Entry? known)) return false;
            if (known.Name == name) return true;
            return Change($"rename character {characterKey} to '{name}'", () =>
            {
                if (!_characters.TryGetValue(characterKey, out Entry? e)) return false;
                if (e.Name == name) return null;
                e.Name = name;
                return true;
            });
        }
    }

    /// <summary>
    /// True only for a HardcoreCombatOnly character that was marked dead. False when the file cannot be read right
    /// now (fails closed: nothing is deleted on the strength of an old read).
    /// </summary>
    public bool IsDead(long characterKey)
    {
        if (characterKey == 0) return false;
        lock (_gate)
        {
            return Reload() && _characters.TryGetValue(characterKey, out Entry? e) && CountsAsDead(e);
        }
    }

    /// <summary>
    /// Marks a HardcoreCombatOnly character dead. Throws <see cref="InvalidOperationException"/> for any other
    /// character (unknown, key 0, Standard, Combat Only; judged by the last successful read): save files are deleted
    /// on the strength of this list. Returns true when the mark is on disk (a character already dead keeps its first
    /// reason and time; the repeat is noted separately), false (logged, nothing changed in memory) when it could not
    /// be written or the character stopped being Hardcore meanwhile.
    /// </summary>
    public bool MarkDead(long characterKey, string reason)
    {
        lock (_gate)
        {
            Reload();
            GameMode mode = characterKey != 0 && _characters.TryGetValue(characterKey, out Entry? known) ? known.Mode : GameMode.Standard;
            if (!mode.IsHardcore())
                throw new InvalidOperationException($"Character {characterKey} is {mode.DisplayName()}, not Hardcore Combat Only: it cannot be marked dead.");
            return Change($"mark character {characterKey} dead", () =>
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

    /// <summary>The keys of every HardcoreCombatOnly character marked dead. Empty when the file cannot be read right now.</summary>
    public IReadOnlyCollection<long> DeadCharacters
    {
        get
        {
            lock (_gate)
            {
                if (!Reload()) return Array.Empty<long>();
                return _characters.Where(kv => CountsAsDead(kv.Value)).Select(kv => kv.Key).ToArray();
            }
        }
    }

    /// <summary>The save ids seen for a character. Empty when unknown, or when the file cannot be read right now.</summary>
    public IReadOnlyCollection<Guid> GetSaveIds(long characterKey)
    {
        if (characterKey == 0) return Array.Empty<Guid>();
        lock (_gate)
        {
            if (!Reload()) return Array.Empty<Guid>();
            return _characters.TryGetValue(characterKey, out Entry? e) ? e.Saves.ToArray() : Array.Empty<Guid>();
        }
    }

    /// <summary>
    /// The character a save id belongs to. False when unknown, when several characters claim it, or when the file
    /// cannot be read right now.
    /// </summary>
    public bool TryGetCharacterBySave(Guid saveId, out long characterKey)
    {
        characterKey = 0;
        if (saveId == Guid.Empty) return false;
        lock (_gate)
        {
            if (!Reload()) return false;
            long[] owners = _characters.Where(kv => kv.Value.Saves.Contains(saveId)).Select(kv => kv.Key).ToArray();
            if (owners.Length > 1) Log($"Save {saveId} is listed for {owners.Length} characters; it is treated as unknown.");
            if (owners.Length != 1) return false;
            characterKey = owners[0];
            return true;
        }
    }

    static bool CountsAsDead(Entry e) => e.Dead && e.Mode.IsHardcore();

    // ---- file handling (all callers hold _gate) ----

    /// <summary>
    /// Under the lock file: read the file again, apply the change, write the file. <paramref name="mutate"/> returns
    /// true when it changed something, null when there was nothing to change (already so), false when it refused.
    /// True when the result is on disk. On any failure the memory is put back to what the disk said.
    /// </summary>
    bool Change(string what, Func<bool?> mutate)
    {
        using FileStream? fileLock = AcquireFileLock(out string? lockProblem);
        if (fileLock == null)
        {
            Log($"Could not {what}: {lockProblem}. Nothing was changed.");
            return false;
        }
        if (!Reload())
        {
            Log($"Could not {what}: {_path} could not be read. Nothing was changed.");
            return false;
        }
        if (_writeBlocked)
        {
            Log($"Could not {what}: a corrupt {_path} could not be moved aside. Nothing was changed.");
            return false;
        }
        Dictionary<long, Entry> before = Copy(_characters);
        bool? changed = mutate();
        if (changed != true)
        {
            _characters = before;
            return changed == null;
        }
        if (Write()) return true;
        _characters = before;   // what the disk still says
        Log($"Could not {what}: the file could not be written. Nothing was changed.");
        return false;
    }

    static Dictionary<long, Entry> Copy(Dictionary<long, Entry> source) =>
        source.ToDictionary(kv => kv.Key, kv => new Entry
        {
            Mode = kv.Value.Mode, Name = kv.Value.Name, Saves = new List<Guid>(kv.Value.Saves), Rebalance = kv.Value.Rebalance, Dead = kv.Value.Dead,
            DeathReason = kv.Value.DeathReason, DiedUtc = kv.Value.DiedUtc, SeenAfterDeath = kv.Value.SeenAfterDeath,
            LastSeenAfterDeathUtc = kv.Value.LastSeenAfterDeathUtc, LastSeenAfterDeathReason = kv.Value.LastSeenAfterDeathReason,
        });

    /// <summary>
    /// The lock file shared by every copy of the game (modes.json.lock, left in place). Waits up to 2 s while the
    /// other copy holds it; any other problem (missing or read-only folder, no access) fails at once.
    /// </summary>
    FileStream? AcquireFileLock(out string? problem)
    {
        string lockPath = _path + ".lock";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                problem = null;
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
            }
            catch (IOException e) when (IsSharingViolation(e))
            {
                if (attempt >= 80)
                {
                    problem = "the store stayed locked by another copy of the game";
                    return null;
                }
            }
            catch (Exception e)
            {
                problem = $"the lock file {lockPath} cannot be opened ({e.GetType().Name}: {e.Message})";
                return null;
            }
            Thread.Sleep(25);
        }
    }

    static bool IsSharingViolation(IOException e) => (e.HResult & 0xFFFF) is 32 or 33;   // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION

    /// <summary>
    /// Loads the file into memory. False when the file exists but could not be read: the memory then keeps the last
    /// successful read and <see cref="_readFailed"/> is set.
    /// </summary>
    bool Reload()
    {
        byte[] bytes;
        try
        {
            if (!File.Exists(_path))
            {
                _characters = new();
                _writeBlocked = false;   // the corrupt file that could not be moved aside is gone
                _readFailed = false;
                return true;
            }
            bytes = File.ReadAllBytes(_path);
        }
        catch (Exception e)
        {
            if (!_readFailed) Log($"Could not read {_path}: {e.Message}");
            _readFailed = true;
            return false;
        }
        _readFailed = false;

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
        // a file saved by an editor may start with a UTF-8 byte order mark, which the JSON reader rejects
        ReadOnlyMemory<byte> json = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? bytes.AsMemory(3) : bytes;
        var result = new Dictionary<long, Entry>();
        using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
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
                Rebalance = item.TryGetProperty("rebalance", out JsonElement rebalance) && rebalance.ValueKind == JsonValueKind.True,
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

    /// <summary>True when the file on disk now holds <see cref="_characters"/>.</summary>
    bool Write()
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
            return true;
        }
        catch (Exception e)
        {
            Log($"Could not write {_path}: {e.Message}");
            return false;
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
        json.WriteString("note", "Written by the Combat Only Game Modes mod. key = the character's creation date (UTC ticks).");
        json.WriteStartArray("characters");
        foreach (var (key, e) in _characters.OrderBy(kv => kv.Key))
        {
            json.WriteStartObject();
            json.WriteNumber("key", key);
            if (key > 0 && key <= DateTime.MaxValue.Ticks)
                json.WriteString("createdUtc", new DateTime(key, DateTimeKind.Utc).ToString("u", CultureInfo.InvariantCulture));   // for people reading the file
            json.WriteString("name", e.Name);
            json.WriteString("mode", e.Mode.ToString());
            json.WriteBoolean("rebalance", e.Rebalance);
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
