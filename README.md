# Combat Only Game Modes

An unofficial mod for **Melvor Idle 2** that adds two game modes, chosen when a character is created. It is a
single C# DLL loaded by the [Melvor Mod Loader](https://github.com/falorfrozen-cmd/MelvorModLoader).

Version 0.1.3, tested with game 0.11.8-alpha.1 and Melvor Mod Loader 0.3.1. Needs loader 0.2.0 or newer (the
status window uses `ModContext.AddWindow`). Windows only, like the loader. Not affiliated with Games by Malcs or
Jagex.

| Mode | What it means |
|:--|:--|
| **Standard** | The normal game. The default. |
| **Combat Only** | Only the eight combat skills (Attack, Strength, Defence, Hitpoints, Ranged, Magic, Prayer, Slayer) can be trained. The other skills are locked and hidden, requirements that need them are relaxed, and a new character starts with 30 Shrimp and a Stone Sword. |
| **Hardcore Combat Only** | Combat Only with permadeath: when the character dies, **its save, its backups and its cloud copies are deleted**. |

The mode is picked with a "Game mode" row on the new-character screen. The row appears above the Begin button
once one of the game's own mode panels is selected. The mode is set at creation and cannot be changed later.

## Warnings

- **Hardcore Combat Only permanently deletes the character's save, its backups and its cloud copies when the
  character dies.** Deaths during offline progress count. There is no way back.
- A copied or restored Hardcore save is the same character and shares its fate: if the character is dead, the
  copy is deleted too.
- Back up any saves you care about before playing with this mod.
- `modes.json` in the mod folder is the only record of each character's mode and Rebalance switch. Deleting it,
  or the mod folder, makes every character Standard.

## Features

Each feature runs only while a character of a mode it applies to is open. Its label is what the status window
and the log show.

- **Skill lock** (Combat Only, Hardcore): the non-combat skills give no XP, their actions are stopped as soon as
  they start, passive skills (Farming, Ranching) do not tick, the skills are hidden in both sidebars, their
  categories in the Shop are hidden, so are the bank-slot purchases that still need a non-combat skill level (unless
  already bought), and an open skill page is swapped for the Combat page. The game's onboarding flag is set, so the Combat, Bank, Shop, Quests
  and Completion Log pages are unlocked from the start (this flag is saved with the character).
- **Requirements** (Combat Only, Hardcore): every requirement that needs a non-combat skill is made to pass on the
  things combat uses: items and equipment slots, combat, slayer and dark areas, dungeons, enemies, prayers,
  spellbooks and spells, slayer masters and loadout slots. Level requirements on non-combat skills drop to 1,
  Astrology event counts drop to 0, and "complete quest" conditions on main quests after the first are swapped for
  an always-met condition. In 0.11.8-alpha.1 this relaxes 121 requirements. Combat-skill requirements are kept,
  and **Shop requirements are deliberately left unchanged** (hiding the non-combat Shop categories and bank-slot
  purchases changes no requirement; the optional Rebalance switch moves some bank-slot
  requirements, see below). The full list is written to `relaxed-requirements.txt` in the mod folder each time a
  character opens. Nothing is saved: every opened character gets freshly loaded game data.
- **Rebalance** (Combat Only, Hardcore; set per character, ticked by default at creation): extra enemy and dungeon-reward drops and bank-slot purchases tied to
  combat skills instead of non-combat ones. See [Rebalance](#rebalance-optional) below.
- **Starting items** (Combat Only, Hardcore): a new character gets 30 Shrimp and 1 Stone Sword in its bank, once,
  in its first session. They are added as a gift, not as found items, so they do not count in the Completion Log.
- **Permadeath** (Hardcore only): a death is noticed through the combat death event and the death statistic,
  including deaths during the offline progress computed when the character loads. The death is written to
  `modes.json` first; then the save is deleted everywhere the game keeps it (local file, cloud copies, rolling
  backups) through the game's own save system, and the player is sent to the main menu with a notice. On every
  main menu the mod checks again, so a dead character that comes back through a copy or a cloud restore is
  deleted again. Every delete checks on its own that the save belongs to a Hardcore character that died.
- **Character list** (main menu): a modded character shows " - CO" or " - HCCO" after the game's mode text
  ("Standard mode - CO"). Standard characters and characters the mod has not seen yet show the game's text.

- **Item browser** (every character): a window that shows which items can be had by combat alone and where they come
  from. See [Item browser](#item-browser) below.

## Item browser

Open it from the loader's Mods menu (F1): **Combat Only Item Browser**. It has no key of its own until you give it one
there. It only reads the game's data and changes nothing in the game or in a save.

- The list holds every item a character that trains only combat skills can get, with a search box and a filter by type
  (food, melee, ranged and magic weapons and armour, ammo and so on). "Unobtainable items: shown" adds the others, greyed
  out, with what is missing and the skills that normally make them.
- An item shows its stats, how many are in the bank, and its sources: enemies, dungeon rewards, chests, the Shop, quests
  and upgrades. Enemies show the drop chance, combat level, HP, combat style and evasion. The sources that give the most
  items per enemy HP come first, which is not always the easiest one for your level.
- An upgrade shows every ingredient, how many are in the bank, its best sources and about how many kills it takes. A
  chest shows what is in it. Ingredients, chests and upgrades are links; "Back" returns.
- The drops of Rebalance count when the open character has them.

"Can get" means at some point, with high enough combat levels, not today; an area that is not unlocked yet says what it
needs. Chances, evasion and the number of kills are base values, without bonuses and passives. On a Standard character
it shows what combat alone would give, without the Rebalance drops.

## Rebalance (optional)

Some things a Combat Only character needs can normally only be made with non-combat skills. The Rebalance switch
adds a combat source for some of them. It is set for each character and is on by default. When you create a
Combat Only or Hardcore Combat Only character, a "Rebalance" tick box appears under the "Game mode" row, already
ticked: untick it to play without. Later, the status window has a "Rebalance" button for the open character that
turns it on or off; a change applies when the character is opened again. It applies to Combat Only and Hardcore Combat Only
characters only; Standard characters never see it. The status window shows "on" or "off" under "Rebalance".

Added drops. An enemy's added drops are one extra roll next to its usual loot, so the usual drops keep their chances.
A dungeon's added drops work the same way: one extra roll per completed run, next to the dungeon's usual reward.
Each added item has the chance shown, and one kill gives at most one of that enemy's added items:

| Item | Dropped by | Chance | Quantity |
|:--|:--|:--|:--|
| Red Dragonhide Leather | Red Dragon | 8.2% | 1-2 |
| Dawnsteel Bar | Sand Nomad, Sand Nomad Trapper, Sand Nomad Warrior, Sand Nomad Mage | 6% | 1-3 |
| Adamantite Bar | Gas Ball | 6% | 1-3 |
| Reinforced String | Murkwood Spider, Murkwood Trapper, Murkwood Spinner, Murkwood Broodlings, Murkwood Weaver | 10% | 3-5 |
| Steel Gloves | Murkwood Trapper | 5.53% | 1 |
| Caribou Leather | Nightwing | 17% | 2-3 |
| Dragon Lantern (Lit) | Green Dragon, Blue Dragon, Red Dragon | 20% | 25-50 |
| Iron Shield | Green Slime | 1.4% | 1 |
| Iron Platebody | Hobgolbin | 0.3% | 1 |
| Iron Platelegs | Hobgolbin | 0.5% | 1 |
| Iron Gloves | Golbin Ambusher | 0.8% | 1 |
| Air Wand | Mind Golbin | 0.8% | 1 |
| Basic Wizard Bottoms | Mind Golbin | 0.3% | 1 |
| Basic Wizard Robe | Jack O Lantern | 0.4% | 1 |
| Adept Wizard Robe | Blue Slime | 0.4% | 1 |
| Earth Staff | Blue Slime | 0.52% | 1 |
| Mind Rune | Rainbow Slime | 7.2% | 1-80 |
| Chaos Rune | Rainbow Slime | 4.5% | 1-80 |
| Leather Body | Red Slime | 0.4% | 1 |
| Leather Chaps | Golbin Scout | 0.3% | 1 |
| Leather Cowl | Evil Plant | 0.3% | 1 |
| Hard Leather Body | Black Slime | 0.4% | 1 |
| Herring | Mangrove Strider | 40% | 2-4 |
| Adept Wizard Hat | Harvest Farm (dungeon reward) | 12.5% | 1 |
| Adept Wizard Boots | Harvest Farm (dungeon reward) | 7.5% | 1 |
| Adept Wizard Bottoms | Harvest Farm (dungeon reward) | 5% | 1 |
| Adept Wizard Robe | Harvest Farm (dungeon reward) | 3.5% | 1 |
| Chainmail Cowl | Venom Pit (dungeon reward) | 10% | 1 |
| Chainmail Shield | Venom Pit (dungeon reward) | 7.5% | 1 |
| Chainmail Chaps | Venom Pit (dungeon reward) | 5% | 1 |

Bank slots. The three bank-slot purchases of eight non-combat skills (level 20, 50 and 85) need the same level in a
combat skill instead; price and slots are unchanged. That makes 24 purchases, 600 slots:

| Bank slots of | Now need |
|:--|:--|
| Woodcutting | Attack |
| Firemaking | Strength |
| Fishing | Defence |
| Cooking | Hitpoints |
| Mining | Ranged |
| Smithing | Magic |
| Crafting | Prayer |
| Fletching | Slayer |

The other bank-slot purchases and every other Shop requirement stay as the game defines them, and Agility stays
locked. The bank-slot purchases that still need a non-combat skill are hidden in the Shop (see Skill lock); with
the switch off that is every one tied to a skill level. The mod saves only whether the switch is on (in `modes.json`); its changes to the game's drops and Shop
are made again each time a character is opened and are not saved. Turning the switch off keeps the bank slots
already bought and the items already dropped, but no new ones come. The extra drops are put in place while a
character loads, before the game works out the progress made while the game was closed, so they count for that
progress too, and for the catch-up the game runs while a character stays open (after the PC slept, for example).
The bank-slot change is applied once the character is open. Tested in the game: the switch, the bank-slot change,
the added drops, the progress for the time the game was closed (with the switch on and off) and the catch-up with
a character open. Not tried: a dungeon completed during the progress for the time the game was closed. The drop
rates themselves are first values and may change.

## How the mode is stored

The game has no game modes of its own (its mode picker has one entry and every save says "Test"), so the mod
keeps the mode itself, in `modes.json` in the mod's folder (`modes.json.lock` next to it is the lock file that
guards changes). A character is recognised by its creation date, which the game stores inside the save, so copies and
restored backups of a character share its mode and its fate. Characters the mod does not know, characters
without a creation date, and anything it cannot read count as Standard. A `modes.json` that cannot be parsed is
renamed to `modes.json.corrupt-<time>` and every character counts as Standard until it is restored. Two copies
of the game can share the file; they must not open the same character.

`modes.json` is the only record of which characters are Combat Only or Hardcore, and of which have Rebalance on:
deleting it, or the mod folder, makes every character Standard.

The **Combat Only Game Modes** window (loader's Mods menu, F1) shows the open character's mode, save id,
character key and what each feature reported, and for a Combat Only or Hardcore character the Rebalance button.
Everything is also written to `MelvorModLoader.log` in the game folder. The same menu has the
[item browser](#item-browser).

## Install

Extract the release zip into the game folder, so that `mods\CombatOnlyGameModes\CombatOnlyGameModes.dll` exists.
The zip also holds this file. To uninstall, delete `mods\CombatOnlyGameModes`; characters made with the mod then
open as Standard characters: every skill can be trained, requirements are the game's own again and there is no
permadeath. What they already have (levels, items, unlocked pages) stays in their saves.

For bug reports, please include `MelvorModLoader.log` from the game folder.

## Build

.NET SDK 10 is needed.

```powershell
dotnet build CombatOnlyGameModes.csproj -c Release    # -> bin\Release\CombatOnlyGameModes.dll
dotnet test tests\CombatOnlyGameModes.Tests           # unit tests of the pure parts
.\deploy.ps1                                          # copies the DLL into <game folder>\mods\CombatOnlyGameModes\
.\package.ps1                                         # builds Release and writes dist\CombatOnlyGameModes-<version>.zip
```

The build compiles against the game's `GamesByMalcs.Melvor2.dll` and `GodotSharp.dll` and against
`MelvorModLoader.dll`; none of them is copied to the output. Where they are found:

| Property | Default |
|:--|:--|
| `GameDir` | `C:\Program Files (x86)\Steam\steamapps\common\Melvor Idle 2` |
| `LoaderDir` | `$(GameDir)\data_MelvorModLoader_windows_x86_64` (the loader installed in the game folder) |

To use other paths, copy `Local.props.example` to `Local.props` (ignored by git) and set them there, or pass
`-p:GameDir=...` / `-p:LoaderDir=...` to `dotnet build`. `deploy.ps1 [-GameDir <path>]` uses the `GameDir` from
`Local.props` when there is one, copies only the DLL and never touches `modes.json` in the game's mods folder.
`package.ps1` (PowerShell 7) fails if the build fails, if the DLL's product version differs from the `<Version>`
in the csproj, or if the zip would hold anything but the DLL and `README.md`. Both build and packaging write
only inside this repository.

## Game updates

The mod relies on private parts of the game, read by reflection: the active save id, the layout of the
new-character screen, the internals of requirement conditions and condition groups, the enemies' drop tables,
the Shop's categories, the page and sidebars of the game view, the autosave driver, and the save sources' delete and main-menu methods.
Every use names the decompiled file and line it depends on. When a game update removes or changes one of them,
the part of the mod that needs it switches itself off and says so in the status window and the log: for example
new characters become Standard when the picker cannot be placed, a condition type stops being relaxed, or
Permadeath deletes nothing and tells the player. Check the status window after every game update.

## Limitations

- Only characters created with the mod installed have a mode. Existing characters stay Standard.
- Stonehopper Cave stays locked (it needs the Gas Mask, which can only be crafted), and so do areas that need a
  quest step.
- A few prayers and areas gated by Astrology show a "0 / 0" progress bar.
- Windows only (the loader is win-x64).

## Credits

Built on the Melvor Mod Loader by **falorfrozen**, whose modding kit and documentation this mod follows (window
style and conventions from its ExampleMod). No loader files are included in this repository.

## Licence

MIT, see [LICENSE](LICENSE). The licence covers this mod only, not the game or the Melvor Mod Loader.
