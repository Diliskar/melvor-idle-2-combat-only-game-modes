namespace CombatOnlyGameModes.Core;

// Compiled into the unit tests too: no Godot, game or loader types in this file.

/// <summary>The mode a character was created with. The numbers are not stored anywhere; the names are (modes.json).</summary>
public enum GameMode
{
    Standard = 0,
    CombatOnly = 1,
    HardcoreCombatOnly = 2,
}

public static class GameModeExtensions
{
    /// <summary>True for both combat-only modes.</summary>
    public static bool IsCombatOnly(this GameMode m) => m is GameMode.CombatOnly or GameMode.HardcoreCombatOnly;

    /// <summary>True only for Hardcore Combat Only (permadeath).</summary>
    public static bool IsHardcore(this GameMode m) => m == GameMode.HardcoreCombatOnly;

    public static string DisplayName(this GameMode m) => m switch
    {
        GameMode.CombatOnly => "Combat Only",
        GameMode.HardcoreCombatOnly => "Hardcore Combat Only",
        _ => "Standard",
    };

    /// <summary>The tag shown after the game's mode text in the character list; empty for Standard (nothing is added).</summary>
    public static string ShortLabel(this GameMode m) => m switch
    {
        GameMode.CombatOnly => "CO",
        GameMode.HardcoreCombatOnly => "HCCO",
        _ => "",
    };
}
