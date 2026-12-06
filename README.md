# Combat Only Gamemodes

A mod for **Melvor Idle 2** (tested with 0.11.8-alpha.1) that adds two game modes, chosen when a character is
created:

| Mode | What it means |
|:--|:--|
| **Standard** | The normal game. The default. |
| **Combat Only** | Only the eight combat skills (Attack, Strength, Defence, Hitpoints, Ranged, Magic, Prayer, Slayer) can be trained. Every other skill is locked, requirements that need other skills are relaxed, and the character starts with a few extra items. |
| **Hardcore Combat Only** | Combat Only with permadeath: when the character dies, **its save file is permanently deleted**. |

The mode is picked with a "Game mode" row on the new-character screen, shown once one of the game's gamemode
panels is selected. It is set at creation and cannot be changed later.

> Status: this is the skeleton. Mode selection, mode storage and the status window work; skill locking,
> requirement relaxing, starting items and permadeath are stubs that only report "not implemented yet".

## How it works

The game has no game modes of its own (its gamemode picker has one entry and every save says "Test"), so the mod
keeps the mode itself, in `modes.json` next to the mod's DLL. A character is recognised by its creation date,
which the game stores inside the save: a copied save or a restored backup keeps its mode. Characters the mod does
not know, and anything it cannot read, count as Standard. If `modes.json` is damaged it is renamed to
`modes.json.corrupt-<time>` and every character counts as Standard until it is restored.

Do not delete or edit `modes.json` unless you mean to: it is the only record of which characters are Combat Only
or Hardcore.

The **Combat Only Gamemodes** window (from the loader's Mods menu, F1) shows the open character's mode, save id,
character key and what each part of the mod reported. Everything is also written to `MelvorModLoader.log`.

## Install

Needs the [Melvor Mod Loader](https://github.com/falorfrozen-cmd/MelvorModLoader). Put `CombatOnlyGamemodes.dll`
into `<game folder>\mods\CombatOnlyGamemodes\`.

## Build

.NET SDK 10 is needed.

```powershell
dotnet build CombatOnlyGamemodes.csproj -c Release           # -> bin\Release\CombatOnlyGamemodes.dll
dotnet test tests\CombatOnlyGamemodes.Tests                  # unit tests of the mode store
.\deploy.ps1                                                  # copies the DLL into the game's mods folder
```

The build compiles against the game's `GamesByMalcs.Melvor2.dll` and `GodotSharp.dll` and against
`MelvorModLoader.dll`. Where they are found:

| Property | Default | Override |
|:--|:--|:--|
| `GameDir` | `E:\Steam\steamapps\common\Melvor Idle 2` | `-p:GameDir="D:\SteamLibrary\steamapps\common\Melvor Idle 2"` |
| `LoaderDir` | `..\build\loader-out` (a built loader next to this repo) | `-p:LoaderDir="<folder with MelvorModLoader.dll>"` |

The build writes only into this repository. `deploy.ps1 [-GameDir <path>]` copies only the DLL and never touches
`modes.json` in the game's mods folder.

## Limitations

- Only characters created with the mod installed have a mode. Existing characters stay Standard.
- Characters whose save has no creation date (unlikely, but possible with very old saves) are always Standard.
- The mod relies on a few private parts of the game (the active save id and the new-character screen's layout).
  A game update can break them; the mod then logs what is missing and new characters are Standard.
- Running two copies of the game at once is supported for `modes.json`, but not for the same character.

## Credits

Built on the Melvor Mod Loader by **falorfrozen**, whose modding kit and documentation this mod follows (window
style and conventions from its ExampleMod). No loader files are included in this repository.
