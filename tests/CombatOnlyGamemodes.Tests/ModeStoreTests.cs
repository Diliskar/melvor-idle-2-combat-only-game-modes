using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CombatOnlyGamemodes.Core;
using Xunit;

namespace CombatOnlyGamemodes.Tests;

public sealed class ModeStoreTests : IDisposable
{
    const long Alice = 638_700_000_000_000_001;
    const long Bob = 638_700_000_000_000_002;

    readonly string _dir = Path.Combine(Path.GetTempPath(), "CombatOnlyGamemodes.Tests", Guid.NewGuid().ToString("N"));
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
}
