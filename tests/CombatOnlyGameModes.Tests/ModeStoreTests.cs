using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CombatOnlyGameModes.Core;
using Xunit;

namespace CombatOnlyGameModes.Tests;

public sealed class ModeStoreTests : IDisposable
{
    const long Alice = 638_700_000_000_000_001;
    const long Bob = 638_700_000_000_000_002;

    readonly string _dir = Path.Combine(Path.GetTempPath(), "CombatOnlyGameModes.Tests", Guid.NewGuid().ToString("N"));
    readonly List<string> _log = new();

    public ModeStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    string FilePath => Path.Combine(_dir, "modes.json");

    ModeStore NewStore() => new(FilePath, _log.Add);

    [Fact]
    public void GetMode_UnknownCharacter_ReturnsStandard()
    {
        Assert.Equal(GameMode.Standard, NewStore().GetMode(Alice));
    }

    [Fact]
    public void GetMode_KeyZero_ReturnsStandard_EvenIfStored()
    {
        ModeStore store = NewStore();
        store.SetMode(0, GameMode.HardcoreCombatOnly, "Nobody", Guid.NewGuid());

        Assert.Equal(GameMode.Standard, store.GetMode(0));
        Assert.Equal(GameMode.Standard, NewStore().GetMode(0));
        Assert.False(File.Exists(FilePath) && File.ReadAllText(FilePath).Contains("Nobody"));
    }

    [Fact]
    public void SetMode_PersistsAcrossInstances()
    {
        NewStore().SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid());

        Assert.Equal(GameMode.CombatOnly, NewStore().GetMode(Alice));
    }

    [Fact]
    public void MarkDead_StandardCharacter_Throws()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.Standard, "Alice", Guid.NewGuid());

        Assert.Throws<InvalidOperationException>(() => store.MarkDead(Alice, "test"));
        Assert.False(store.IsDead(Alice));
        Assert.Empty(store.DeadCharacters);
    }

    [Fact]
    public void MarkDead_CombatOnlyCharacter_Throws()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid());

        Assert.Throws<InvalidOperationException>(() => store.MarkDead(Alice, "test"));
        Assert.False(store.IsDead(Alice));
        Assert.Empty(store.DeadCharacters);
    }

    [Fact]
    public void MarkDead_UnknownCharacter_Throws()
    {
        ModeStore store = NewStore();

        Assert.Throws<InvalidOperationException>(() => store.MarkDead(Alice, "test"));
        Assert.Throws<InvalidOperationException>(() => store.MarkDead(0, "test"));
        Assert.Empty(store.DeadCharacters);
    }

    [Fact]
    public void MarkDead_HardcoreCharacter_PersistsAndIsDead()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", Guid.NewGuid());
        store.SetMode(Bob, GameMode.HardcoreCombatOnly, "Bob", Guid.NewGuid());

        store.MarkDead(Alice, "killed by a chicken");

        ModeStore reopened = NewStore();
        Assert.True(reopened.IsDead(Alice));
        Assert.False(reopened.IsDead(Bob));
        Assert.Equal(new[] { Alice }, reopened.DeadCharacters);
        Assert.Contains("killed by a chicken", File.ReadAllText(FilePath));
    }

    [Fact]
    public void CorruptFile_IsQuarantined_AndStoreStartsEmpty()
    {
        byte[] garbage = Encoding.UTF8.GetBytes("{ \"characters\": [ { \"key\": 1, \"mode\": \"HardcoreCombatOnly\", \"dead\": true ");
        File.WriteAllBytes(FilePath, garbage);

        ModeStore store = NewStore();

        Assert.Empty(store.DeadCharacters);
        Assert.False(store.IsDead(1));
        Assert.Equal(GameMode.Standard, store.GetMode(1));
        Assert.False(File.Exists(FilePath));
        string corrupt = Assert.Single(Directory.GetFiles(_dir, "modes.json.corrupt-*"));
        Assert.Equal(garbage, File.ReadAllBytes(corrupt));
        Assert.Contains(_log, line => line.Contains("corrupt-"));

        // the store is usable afterwards
        store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid());
        Assert.Equal(GameMode.CombatOnly, NewStore().GetMode(Alice));
    }

    [Fact]
    public void ConcurrentInstances_DoNotLoseEachOthersWrites()
    {
        ModeStore a = NewStore();
        ModeStore b = NewStore();   // both opened before either wrote

        a.SetMode(1, GameMode.CombatOnly, "One", Guid.NewGuid());
        b.SetMode(2, GameMode.HardcoreCombatOnly, "Two", Guid.NewGuid());

        ModeStore c = NewStore();
        Assert.Equal(GameMode.CombatOnly, c.GetMode(1));
        Assert.Equal(GameMode.HardcoreCombatOnly, c.GetMode(2));
        Assert.Equal(GameMode.HardcoreCombatOnly, a.GetMode(2));   // a sees b's write too
    }

    [Fact]
    public void RememberSave_And_TryGetCharacterBySave_RoundTrip()
    {
        Guid first = Guid.NewGuid(), copy = Guid.NewGuid(), stranger = Guid.NewGuid();
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.CombatOnly, "Alice", first);
        store.RememberSave(Alice, copy);
        store.RememberSave(Alice, copy);       // already known: no duplicate
        store.RememberSave(Bob, stranger);     // unknown character: ignored

        ModeStore reopened = NewStore();
        Assert.Equal(new[] { first, copy }, reopened.GetSaveIds(Alice).ToArray());
        Assert.True(reopened.TryGetCharacterBySave(copy, out long key));
        Assert.Equal(Alice, key);
        Assert.False(reopened.TryGetCharacterBySave(stranger, out _));
        Assert.False(reopened.TryGetCharacterBySave(Guid.Empty, out _));
        Assert.Empty(reopened.GetSaveIds(Bob));
    }

    [Fact]
    public void HandEditedDeathMark_OnNonHardcoreCharacter_DoesNotCount()
    {
        File.WriteAllText(FilePath, "{ \"characters\": [ { \"key\": 5, \"mode\": \"CombatOnly\", \"dead\": true }, { \"key\": 6, \"mode\": \"Weird\", \"dead\": true } ] }");

        ModeStore store = NewStore();

        Assert.Empty(store.DeadCharacters);
        Assert.False(store.IsDead(5));
        Assert.Equal(GameMode.Standard, store.GetMode(6));
    }

    [Fact]
    public void MarkDead_Twice_KeepsFirstReasonAndTime()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", Guid.NewGuid());
        store.MarkDead(Alice, "Killed by a chicken");
        string firstDied = DiedUtc();

        store.MarkDead(Alice, "Opened again after death");   // must not throw

        Assert.True(store.IsDead(Alice));
        string json = File.ReadAllText(FilePath);
        Assert.Contains("\"deathReason\": \"Killed by a chicken\"", json);
        Assert.Equal(firstDied, DiedUtc());
        Assert.Contains("\"lastSeenAfterDeathReason\": \"Opened again after death\"", json);
        Assert.Contains("\"seenAfterDeath\": 1", json);
    }

    [Fact]
    public void MarkDead_Twice_PersistsAcrossInstances()
    {
        NewStore().SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", Guid.NewGuid());
        NewStore().MarkDead(Alice, "Killed by a chicken");
        string firstDied = DiedUtc();

        NewStore().MarkDead(Alice, "Opened again after death");
        NewStore().MarkDead(Alice, "Opened once more");

        ModeStore reopened = NewStore();
        Assert.True(reopened.IsDead(Alice));
        Assert.Equal(new[] { Alice }, reopened.DeadCharacters);
        string json = File.ReadAllText(FilePath);
        Assert.Contains("\"deathReason\": \"Killed by a chicken\"", json);
        Assert.DoesNotContain("\"deathReason\": \"Opened", json);
        Assert.Equal(firstDied, DiedUtc());
        Assert.Contains("\"seenAfterDeath\": 2", json);
        Assert.Contains("\"lastSeenAfterDeathReason\": \"Opened once more\"", json);
    }

    string DiedUtc()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(FilePath));
        return doc.RootElement.GetProperty("characters")[0].GetProperty("diedUtc").GetString()!;
    }

    static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void IsNewCharacter_FreshSaveRecentUnknown_True()
    {
        Assert.True(ModeStore.IsNewCharacter(false, Now.AddSeconds(-20).Ticks, false, Now));
        Assert.True(ModeStore.IsNewCharacter(false, Now.AddMinutes(-4.9).Ticks, false, Now));
        Assert.True(ModeStore.IsNewCharacter(false, Now.AddSeconds(30).Ticks, false, Now));   // small clock difference
    }

    [Fact]
    public void IsNewCharacter_SaveAlreadyOnDisk_False()
    {
        Assert.False(ModeStore.IsNewCharacter(true, Now.AddSeconds(-20).Ticks, false, Now));
    }

    [Fact]
    public void IsNewCharacter_CreatedLongAgo_False()
    {
        // e.g. a backup loaded whose main save no longer exists: no save in the active id, but an old character
        Assert.False(ModeStore.IsNewCharacter(false, Now.AddDays(-3).Ticks, false, Now));
        Assert.False(ModeStore.IsNewCharacter(false, Now.AddMinutes(-5.1).Ticks, false, Now));
    }

    [Fact]
    public void IsNewCharacter_KeyZero_False()
    {
        Assert.False(ModeStore.IsNewCharacter(false, 0, false, Now));
        Assert.False(ModeStore.IsNewCharacter(false, -5, false, Now));
    }

    [Fact]
    public void IsNewCharacter_AlreadyKnownToStore_False()
    {
        Assert.False(ModeStore.IsNewCharacter(false, Now.AddSeconds(-20).Ticks, true, Now));

        ModeStore store = NewStore();
        Assert.False(store.IsKnown(Alice));
        store.SetMode(Alice, GameMode.Standard, "Alice", Guid.NewGuid());
        Assert.True(NewStore().IsKnown(Alice));
        Assert.False(store.IsKnown(0));
    }

    [Fact]
    public void IsNewCharacter_CreationDateInFuture_False()
    {
        Assert.False(ModeStore.IsNewCharacter(false, Now.AddMinutes(1.1).Ticks, false, Now));
        Assert.False(ModeStore.IsNewCharacter(false, Now.AddDays(2).Ticks, false, Now));
    }

    /// <summary>Holds modes.json open: FileShare.Read lets it be read but not replaced, FileShare.None blocks reading too.</summary>
    FileStream Hold(FileShare share) => new(FilePath, FileMode.Open, FileAccess.Read, share);

    [Fact]
    public void FileWithUtf8Bom_IsRead_NotQuarantined()
    {
        string json = $"{{ \"characters\": [ {{ \"key\": {Alice}, \"mode\": \"HardcoreCombatOnly\", \"dead\": true }} ] }}";
        File.WriteAllBytes(FilePath, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(json)).ToArray());

        ModeStore store = NewStore();

        Assert.Equal(GameMode.HardcoreCombatOnly, store.GetMode(Alice));
        Assert.True(store.IsDead(Alice));
        Assert.True(File.Exists(FilePath));
        Assert.Empty(Directory.GetFiles(_dir, "modes.json.corrupt-*"));
    }

    [Fact]
    public void MarkDead_ReturnsTrue_WhenPersisted()
    {
        ModeStore store = NewStore();
        Assert.True(store.SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", Guid.NewGuid()));

        Assert.True(store.MarkDead(Alice, "Killed by a chicken"));
        Assert.True(store.MarkDead(Alice, "Opened again after death"));   // already dead: still on disk
        Assert.True(NewStore().IsDead(Alice));
    }

    [Fact]
    public void MarkDead_WhenWriteFails_ReturnsFalse_AndIsDeadStaysFalse()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", Guid.NewGuid());

        using (Hold(FileShare.Read))   // readable, but cannot be replaced
        {
            Assert.False(store.MarkDead(Alice, "Killed by a chicken"));
            Assert.False(store.IsDead(Alice));
            Assert.Empty(store.DeadCharacters);
        }

        Assert.False(store.IsDead(Alice));
        Assert.False(NewStore().IsDead(Alice));
        Assert.DoesNotContain("chicken", File.ReadAllText(FilePath));
    }

    [Fact]
    public void SetMode_WhenWriteFails_ReturnsFalse_AndCharacterStaysUnknown()
    {
        ModeStore store = NewStore();
        store.SetMode(Bob, GameMode.CombatOnly, "Bob", Guid.NewGuid());

        using (Hold(FileShare.Read))
        {
            Assert.False(store.SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", Guid.NewGuid()));
            Assert.False(store.IsKnown(Alice));
            Assert.Equal(GameMode.Standard, store.GetMode(Alice));
            Assert.False(store.RememberSave(Bob, Guid.NewGuid()));
        }

        Assert.False(store.IsKnown(Alice));
        Assert.False(NewStore().IsKnown(Alice));
        Assert.Single(NewStore().GetSaveIds(Bob));
    }

    [Fact]
    public void IsDead_WhenFileUnreadable_ReturnsFalse_EvenIfMarkedDeadEarlier()
    {
        Guid save = Guid.NewGuid();
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", save);
        Assert.True(store.MarkDead(Alice, "Killed by a chicken"));

        using (Hold(FileShare.None))
        {
            Assert.False(store.IsReadable);
            Assert.False(store.IsDead(Alice));
            Assert.Empty(store.DeadCharacters);
            Assert.Empty(store.GetSaveIds(Alice));
            Assert.False(store.TryGetCharacterBySave(save, out _));
            Assert.Equal(GameMode.HardcoreCombatOnly, store.GetMode(Alice));   // from the last successful read
            Assert.True(store.IsKnown(Alice));
        }

        Assert.True(store.IsReadable);
        Assert.True(store.IsDead(Alice));
        Assert.True(store.TryGetCharacterBySave(save, out long key));
        Assert.Equal(Alice, key);
    }

    [Fact]
    public void WriteBlock_IsCleared_WhenCorruptFileIsDeleted()
    {
        File.WriteAllText(FilePath, "not json at all");
        ModeStore store;
        using (Hold(FileShare.Read))   // readable, so it is found corrupt, but it cannot be moved aside
        {
            store = NewStore();
            Assert.False(store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid()));
        }
        Assert.Equal("not json at all", File.ReadAllText(FilePath));   // the corrupt file was not overwritten

        File.Delete(FilePath);

        Assert.True(store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid()));
        Assert.Equal(GameMode.CombatOnly, NewStore().GetMode(Alice));
    }

    [Fact]
    public void LockFailure_NotASharingViolation_FailsFast()
    {
        var store = new ModeStore(Path.Combine(_dir, "missing-folder", "modes.json"), _log.Add);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.False(store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid()));

        Assert.True(watch.ElapsedMilliseconds < 500, $"took {watch.ElapsedMilliseconds} ms");
        Assert.False(store.IsKnown(Alice));
        Assert.Contains(_log, line => line.Contains("DirectoryNotFoundException"));
    }

    [Fact]
    public void SaveIdUnderTwoCharacters_TryGetCharacterBySave_False()
    {
        Guid shared = Guid.NewGuid();
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", shared);
        store.MarkDead(Alice, "Killed by a chicken");
        // the game reused the save id for a fresh character (a backup of a deleted save was picked)
        store.SetMode(Bob, GameMode.Standard, "Bob", shared);

        ModeStore reopened = NewStore();
        Assert.False(reopened.TryGetCharacterBySave(shared, out long key));
        Assert.Equal(0, key);
        Assert.True(reopened.IsDead(Alice));
        Assert.False(reopened.IsDead(Bob));
    }

    // ---- the per-character Rebalance flag ----

    [Theory]
    [InlineData(GameMode.CombatOnly)]
    [InlineData(GameMode.HardcoreCombatOnly)]
    [InlineData(GameMode.Standard)]
    public void Rebalance_NewCharacter_IsOff(GameMode mode)
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, mode, "Alice", Guid.NewGuid());

        Assert.False(store.GetRebalance(Alice));
        Assert.False(NewStore().GetRebalance(Alice));
        Assert.Contains("\"rebalance\": false", File.ReadAllText(FilePath));
    }

    [Theory]
    [InlineData(GameMode.CombatOnly)]
    [InlineData(GameMode.HardcoreCombatOnly)]
    public void SetRebalance_CombatOnlyCharacter_OnThenOff(GameMode mode)
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, mode, "Alice", Guid.NewGuid());

        Assert.True(store.SetRebalance(Alice, true));
        Assert.True(store.GetRebalance(Alice));
        Assert.True(NewStore().GetRebalance(Alice));

        Assert.True(store.SetRebalance(Alice, false));
        Assert.False(store.GetRebalance(Alice));
        Assert.False(NewStore().GetRebalance(Alice));
        Assert.Equal(mode, NewStore().GetMode(Alice));
    }

    [Fact]
    public void SetRebalance_SurvivesNewInstance()
    {
        NewStore().SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid());
        Assert.True(NewStore().SetRebalance(Alice, true));

        Assert.True(NewStore().GetRebalance(Alice));
    }

    [Fact]
    public void SetRebalance_SameValueAgain_ReturnsTrue()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid());

        Assert.True(store.SetRebalance(Alice, true));
        Assert.True(store.SetRebalance(Alice, true));
        Assert.True(store.GetRebalance(Alice));
        Assert.False(store.SetRebalance(Bob, false));   // unknown: refused even when the value would be the default
        Assert.True(store.SetRebalance(Alice, false));
        Assert.True(store.SetRebalance(Alice, false));
        Assert.False(NewStore().GetRebalance(Alice));
    }

    [Fact]
    public void SetRebalance_KeyZeroUnknownAndStandard_Refused_NothingChanged()
    {
        ModeStore store = NewStore();
        store.SetMode(Bob, GameMode.Standard, "Bob", Guid.NewGuid());
        string before = File.ReadAllText(FilePath);

        Assert.False(store.SetRebalance(0, true));
        Assert.False(store.SetRebalance(Alice, true));
        Assert.False(store.SetRebalance(Bob, true));

        Assert.False(store.GetRebalance(0));
        Assert.False(store.GetRebalance(Alice));
        Assert.False(store.GetRebalance(Bob));
        Assert.False(store.IsKnown(Alice));
        Assert.Equal(GameMode.Standard, store.GetMode(Bob));
        Assert.Equal(before, File.ReadAllText(FilePath));
        Assert.False(NewStore().GetRebalance(Bob));
    }

    [Fact]
    public void GetRebalance_HandWrittenOnStandardCharacter_False()
    {
        File.WriteAllText(FilePath, $"{{ \"characters\": [ {{ \"key\": {Alice}, \"mode\": \"Standard\", \"rebalance\": true }}, {{ \"key\": {Bob}, \"mode\": \"Weird\", \"rebalance\": true }} ] }}");

        ModeStore store = NewStore();

        Assert.False(store.GetRebalance(Alice));
        Assert.False(store.GetRebalance(Bob));
        Assert.False(store.SetRebalance(Alice, true));
    }

    [Fact]
    public void SetMode_And_RememberSave_KeepRebalance()
    {
        Guid first = Guid.NewGuid(), second = Guid.NewGuid(), third = Guid.NewGuid();
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.CombatOnly, "Alice", first);
        Assert.True(store.SetRebalance(Alice, true));

        Assert.True(store.SetMode(Alice, GameMode.CombatOnly, "Alice", second));   // same character, another save id
        Assert.True(store.GetRebalance(Alice));
        Assert.True(store.RememberSave(Alice, third));
        Assert.True(store.GetRebalance(Alice));

        ModeStore reopened = NewStore();
        Assert.True(reopened.GetRebalance(Alice));
        Assert.Equal(new[] { first, second, third }, reopened.GetSaveIds(Alice).ToArray());
    }

    [Fact]
    public void MarkDead_KeepsRebalance_AndDeathQueriesAnswerAsBefore()
    {
        Guid save = Guid.NewGuid();
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", save);
        store.SetMode(Bob, GameMode.HardcoreCombatOnly, "Bob", Guid.NewGuid());
        Assert.True(store.SetRebalance(Alice, true));

        Assert.True(store.MarkDead(Alice, "Killed by a chicken"));

        ModeStore reopened = NewStore();
        Assert.True(reopened.GetRebalance(Alice));
        Assert.True(reopened.IsDead(Alice));
        Assert.False(reopened.IsDead(Bob));
        Assert.Equal(new[] { Alice }, reopened.DeadCharacters);
        Assert.Equal(new[] { save }, reopened.GetSaveIds(Alice).ToArray());
        Assert.True(reopened.TryGetCharacterBySave(save, out long key));
        Assert.Equal(Alice, key);
    }

    [Fact]
    public void Rebalance_DoesNotChangeDeathQueries_ForLivingCharacter()
    {
        Guid save = Guid.NewGuid();
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", save);

        Assert.True(store.SetRebalance(Alice, true));

        Assert.False(store.IsDead(Alice));
        Assert.Empty(store.DeadCharacters);
        Assert.Equal(new[] { save }, store.GetSaveIds(Alice).ToArray());
    }

    [Fact]
    public void SetRebalance_WhenWriteFails_ReturnsFalse_AndFlagUnchanged()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid());

        using (Hold(FileShare.Read))   // readable, but cannot be replaced
        {
            Assert.False(store.SetRebalance(Alice, true));
            Assert.False(store.GetRebalance(Alice));
        }

        Assert.False(store.GetRebalance(Alice));
        Assert.False(NewStore().GetRebalance(Alice));
        Assert.DoesNotContain("\"rebalance\": true", File.ReadAllText(FilePath));

        // and the other way round: a flag that is on stays on
        Assert.True(store.SetRebalance(Alice, true));
        using (Hold(FileShare.Read))
        {
            Assert.False(store.SetRebalance(Alice, false));
            Assert.True(store.GetRebalance(Alice));
        }
        Assert.True(store.GetRebalance(Alice));
        Assert.True(NewStore().GetRebalance(Alice));
    }

    [Fact]
    public void SetRebalance_WhenWriteFails_RolledBackMemoryKeepsFlag()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid());
        Assert.True(store.SetRebalance(Alice, true));

        using (Hold(FileShare.Read))   // readable, but cannot be replaced: the change is rolled back in memory
            Assert.False(store.SetRebalance(Alice, false));

        // no store call in between: with the file unreadable the answer comes from the rolled-back memory
        using (Hold(FileShare.None))
            Assert.True(store.GetRebalance(Alice));
    }

    [Fact]
    public void OtherChange_WhenWriteFails_RolledBackMemoryKeepsFlag()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", Guid.NewGuid());
        Assert.True(store.SetRebalance(Alice, true));

        using (Hold(FileShare.Read))
            Assert.False(store.SetMode(Bob, GameMode.CombatOnly, "Bob", Guid.NewGuid()));

        using (Hold(FileShare.None))
            Assert.True(store.GetRebalance(Alice));
    }

    [Fact]
    public void GetRebalance_WhenFileUnreadable_AnswersFromLastRead()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid());
        Assert.True(store.SetRebalance(Alice, true));

        using (Hold(FileShare.None))
        {
            Assert.True(store.GetRebalance(Alice));
            Assert.False(store.SetRebalance(Alice, false));
        }

        Assert.True(store.GetRebalance(Alice));
    }

    [Theory]
    [InlineData("")]
    [InlineData(", \"rebalance\": false")]
    [InlineData(", \"rebalance\": \"yes\"")]
    [InlineData(", \"rebalance\": \"true\"")]
    [InlineData(", \"rebalance\": 1")]
    [InlineData(", \"rebalance\": null")]
    [InlineData(", \"rebalance\": [ true ]")]
    public void Rebalance_AnythingButJsonTrue_ReadsFalse_NotCorrupt(string property)
    {
        File.WriteAllText(FilePath, $"{{ \"characters\": [ {{ \"key\": {Alice}, \"mode\": \"CombatOnly\"{property} }} ] }}");

        ModeStore store = NewStore();

        Assert.False(store.GetRebalance(Alice));
        Assert.Equal(GameMode.CombatOnly, store.GetMode(Alice));
        Assert.True(File.Exists(FilePath));
        Assert.Empty(Directory.GetFiles(_dir, "modes.json.corrupt-*"));
    }

    [Fact]
    public void Rebalance_HandWrittenTrue_ReadsTrue()
    {
        File.WriteAllText(FilePath, $"{{ \"characters\": [ {{ \"key\": {Alice}, \"mode\": \"HardcoreCombatOnly\", \"rebalance\": true }} ] }}");

        Assert.True(NewStore().GetRebalance(Alice));
    }

    [Fact]
    public void SetRebalance_FileHoldsTrueForThatCharacter_FalseForAnother()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid());
        store.SetMode(Bob, GameMode.HardcoreCombatOnly, "Bob", Guid.NewGuid());

        Assert.True(store.SetRebalance(Alice, true));

        string json = File.ReadAllText(FilePath);
        Assert.Contains("\"rebalance\": true", json);
        Assert.Contains("\"rebalance\": false", json);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        foreach (System.Text.Json.JsonElement c in doc.RootElement.GetProperty("characters").EnumerateArray())
        {
            bool expected = c.GetProperty("key").GetInt64() == Alice;
            Assert.Equal(expected, c.GetProperty("rebalance").GetBoolean());
        }
    }

    // ---- SetMode with the Rebalance choice, in one write ----

    [Theory]
    [InlineData(GameMode.CombatOnly)]
    [InlineData(GameMode.HardcoreCombatOnly)]
    public void SetModeWithRebalance_On_RecordsModeAndFlagInOneWrite(GameMode mode)
    {
        Assert.True(NewStore().SetMode(Alice, mode, "Alice", Guid.NewGuid(), rebalance: true));

        // a new instance, no further call: both are on disk
        ModeStore reopened = NewStore();
        Assert.Equal(mode, reopened.GetMode(Alice));
        Assert.True(reopened.GetRebalance(Alice));
        Assert.Contains("\"rebalance\": true", File.ReadAllText(FilePath));
    }

    [Fact]
    public void SetModeWithRebalance_SameInstance_SeesModeAndFlag()
    {
        ModeStore store = NewStore();

        Assert.True(store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid(), rebalance: true));

        Assert.Equal(GameMode.CombatOnly, store.GetMode(Alice));
        Assert.True(store.GetRebalance(Alice));
    }

    [Theory]
    [InlineData(GameMode.CombatOnly)]
    [InlineData(GameMode.HardcoreCombatOnly)]
    public void SetModeWithRebalance_Off_FlagFalse(GameMode mode)
    {
        ModeStore store = NewStore();

        Assert.True(store.SetMode(Alice, mode, "Alice", Guid.NewGuid(), rebalance: false));

        Assert.Equal(mode, store.GetMode(Alice));
        Assert.False(store.GetRebalance(Alice));
        Assert.False(NewStore().GetRebalance(Alice));
        Assert.Contains("\"rebalance\": false", File.ReadAllText(FilePath));
    }

    [Fact]
    public void SetModeWithRebalance_Standard_RecordedWithFlagOff()
    {
        ModeStore store = NewStore();

        Assert.True(store.SetMode(Alice, GameMode.Standard, "Alice", Guid.NewGuid(), rebalance: true));

        Assert.True(NewStore().IsKnown(Alice));
        Assert.Equal(GameMode.Standard, NewStore().GetMode(Alice));
        Assert.False(store.GetRebalance(Alice));
        string json = File.ReadAllText(FilePath);
        Assert.Contains("\"rebalance\": false", json);
        Assert.DoesNotContain("\"rebalance\": true", json);
    }

    [Fact]
    public void SetModeWithRebalance_KeyZero_Refused_NothingRecorded()
    {
        ModeStore store = NewStore();

        Assert.False(store.SetMode(0, GameMode.CombatOnly, "Nobody", Guid.NewGuid(), rebalance: true));

        Assert.False(store.IsKnown(0));
        Assert.False(store.GetRebalance(0));
        Assert.False(File.Exists(FilePath) && File.ReadAllText(FilePath).Contains("Nobody"));
    }

    [Fact]
    public void SetModeWithRebalance_WhenWriteFails_ReturnsFalse_NeitherModeNorFlagRecorded()
    {
        ModeStore store = NewStore();
        store.SetMode(Bob, GameMode.CombatOnly, "Bob", Guid.NewGuid());

        using (Hold(FileShare.Read))   // readable, but cannot be replaced
        {
            Assert.False(store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid(), rebalance: true));
            Assert.False(store.IsKnown(Alice));
            Assert.False(store.GetRebalance(Alice));
        }

        Assert.False(store.IsKnown(Alice));
        Assert.False(store.GetRebalance(Alice));
        Assert.False(NewStore().IsKnown(Alice));
        Assert.False(NewStore().GetRebalance(Alice));
        Assert.DoesNotContain("Alice", File.ReadAllText(FilePath));
    }

    [Fact]
    public void SetModeWithRebalance_ExistingEntry_ExplicitOffTurnsFlagOff()
    {
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        ModeStore store = NewStore();
        Assert.True(store.SetMode(Alice, GameMode.CombatOnly, "Alice", first, rebalance: true));

        Assert.True(store.SetMode(Alice, GameMode.CombatOnly, "Alice", second));   // four arguments: flag kept
        Assert.True(NewStore().GetRebalance(Alice));

        Assert.True(store.SetMode(Alice, GameMode.CombatOnly, "Alice", second, rebalance: false));   // explicit value
        Assert.False(store.GetRebalance(Alice));
        Assert.False(NewStore().GetRebalance(Alice));
        Assert.Equal(new[] { first, second }, NewStore().GetSaveIds(Alice).ToArray());
    }

    [Fact]
    public void SetModeWithRebalance_DeathQueries_SameAsFourArgumentSetMode()
    {
        Guid aliceSave = Guid.NewGuid(), bobSave = Guid.NewGuid();
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", aliceSave, rebalance: true);
        store.SetMode(Bob, GameMode.HardcoreCombatOnly, "Bob", bobSave);

        ModeStore before = NewStore();
        Assert.False(before.IsDead(Alice));
        Assert.False(before.IsDead(Bob));
        Assert.Empty(before.DeadCharacters);

        Assert.True(store.MarkDead(Alice, "Killed by a chicken"));
        Assert.True(store.MarkDead(Bob, "Killed by a cow"));

        ModeStore reopened = NewStore();
        Assert.True(reopened.IsDead(Alice));
        Assert.True(reopened.IsDead(Bob));
        Assert.Equal(new[] { Alice, Bob }, reopened.DeadCharacters.OrderBy(k => k).ToArray());
        Assert.Equal(new[] { aliceSave }, reopened.GetSaveIds(Alice).ToArray());
        Assert.Equal(new[] { bobSave }, reopened.GetSaveIds(Bob).ToArray());
        Assert.True(reopened.TryGetCharacterBySave(aliceSave, out long aliceKey));
        Assert.Equal(Alice, aliceKey);
        Assert.True(reopened.TryGetCharacterBySave(bobSave, out long bobKey));
        Assert.Equal(Bob, bobKey);
        Assert.True(reopened.GetRebalance(Alice));
        Assert.False(reopened.GetRebalance(Bob));
    }

    // ---- renaming a character (the name is only a label) ----

    /// <summary>The "name" written in the file for a character.</summary>
    string StoredName(long key)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(FilePath));
        return doc.RootElement.GetProperty("characters").EnumerateArray()
            .Single(c => c.GetProperty("key").GetInt64() == key).GetProperty("name").GetString()!;
    }

    [Fact]
    public void SetName_ExistingCharacter_RenamesAndKeepsEverythingElse()
    {
        Guid save = Guid.NewGuid();
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.CombatOnly, "Insubordinate", save);
        store.SetMode(Bob, GameMode.CombatOnly, "Bob", Guid.NewGuid());
        Assert.True(store.SetRebalance(Alice, true));

        Assert.True(store.SetName(Alice, "Alice - CO"));

        Assert.Equal("Alice - CO", StoredName(Alice));
        Assert.Equal("Bob", StoredName(Bob));
        ModeStore reopened = NewStore();
        Assert.Equal(GameMode.CombatOnly, reopened.GetMode(Alice));
        Assert.True(reopened.GetRebalance(Alice));
        Assert.Equal(new[] { save }, reopened.GetSaveIds(Alice).ToArray());
        Assert.False(reopened.IsDead(Alice));
        Assert.DoesNotContain("Insubordinate", File.ReadAllText(FilePath));
    }

    [Fact]
    public void SetName_SameName_ReturnsTrue_AndWritesNothing()
    {
        // hand-written in a layout the store never writes: any rewrite would change the text
        string json = $"{{\"characters\":[{{\"key\":{Alice},\"name\":\"Alice\",\"mode\":\"CombatOnly\"}}]}}";
        File.WriteAllText(FilePath, json);
        ModeStore store = NewStore();

        Assert.True(store.SetName(Alice, "Alice"));

        Assert.Equal(json, File.ReadAllText(FilePath));
        Assert.False(File.Exists(FilePath + ".lock"));   // the usual case takes no lock file either
    }

    [Fact]
    public void SetName_KeyZeroAndUnknown_ReturnFalse_CreateNothing()
    {
        ModeStore store = NewStore();
        store.SetMode(Bob, GameMode.CombatOnly, "Bob", Guid.NewGuid());
        string before = File.ReadAllText(FilePath);

        Assert.False(store.SetName(0, "Nobody"));
        Assert.False(store.SetName(Alice, "Alice"));

        Assert.False(store.IsKnown(0));
        Assert.False(store.IsKnown(Alice));
        Assert.False(NewStore().IsKnown(Alice));
        Assert.Equal(before, File.ReadAllText(FilePath));
    }

    [Fact]
    public void SetName_DeadHardcoreCharacter_RenamedAndStaysDead()
    {
        Guid save = Guid.NewGuid();
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.HardcoreCombatOnly, "Alice", save);
        Assert.True(store.MarkDead(Alice, "Killed by a chicken"));
        string died = DiedUtc();

        Assert.True(store.SetName(Alice, "Alice - HCO"));

        ModeStore reopened = NewStore();
        Assert.Equal("Alice - HCO", StoredName(Alice));
        Assert.True(reopened.IsDead(Alice));
        Assert.Equal(new[] { Alice }, reopened.DeadCharacters);
        Assert.Equal(new[] { save }, reopened.GetSaveIds(Alice).ToArray());
        Assert.True(reopened.TryGetCharacterBySave(save, out long key));
        Assert.Equal(Alice, key);
        Assert.Contains("\"deathReason\": \"Killed by a chicken\"", File.ReadAllText(FilePath));
        Assert.Equal(died, DiedUtc());
    }

    [Fact]
    public void SetName_WhenWriteFails_ReturnsFalse_AndFileKeepsOldName()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid());

        using (Hold(FileShare.Read))   // readable, but cannot be replaced
            Assert.False(store.SetName(Alice, "Renamed"));

        Assert.Equal("Alice", StoredName(Alice));
        Assert.DoesNotContain("Renamed", File.ReadAllText(FilePath));
    }

    [Fact]
    public void SetName_Null_StoredAsEmpty()
    {
        ModeStore store = NewStore();
        store.SetMode(Alice, GameMode.CombatOnly, "Alice", Guid.NewGuid());

        Assert.True(store.SetName(Alice, null!));

        Assert.Equal("", StoredName(Alice));
        Assert.Equal(GameMode.CombatOnly, NewStore().GetMode(Alice));
    }

    [Fact]
    public void GameModeExtensions_Flags()
    {
        Assert.False(GameMode.Standard.IsCombatOnly());
        Assert.False(GameMode.Standard.IsHardcore());
        Assert.Equal("Standard", GameMode.Standard.DisplayName());

        Assert.True(GameMode.CombatOnly.IsCombatOnly());
        Assert.False(GameMode.CombatOnly.IsHardcore());
        Assert.Equal("Combat Only", GameMode.CombatOnly.DisplayName());

        Assert.True(GameMode.HardcoreCombatOnly.IsCombatOnly());
        Assert.True(GameMode.HardcoreCombatOnly.IsHardcore());
        Assert.Equal("Hardcore Combat Only", GameMode.HardcoreCombatOnly.DisplayName());
    }

    [Fact]
    public void GameModeExtensions_ShortLabel()
    {
        Assert.Equal("", GameMode.Standard.ShortLabel());
        Assert.Equal("CO", GameMode.CombatOnly.ShortLabel());
        Assert.Equal("HCCO", GameMode.HardcoreCombatOnly.ShortLabel());
    }
}
