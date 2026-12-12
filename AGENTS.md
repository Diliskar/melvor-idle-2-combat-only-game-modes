# AGENTS.md

Guidance for AI agents (and humans) working on **Combat Only Game Modes**, a mod for Melvor Idle 2.
`README.md` describes the mod for readers; this file is the working rules.

## What this is

One C# DLL (`CombatOnlyGameModes.dll`, .NET 10) loaded into the game by the unofficial
[Melvor Mod Loader](https://github.com/falorfrozen-cmd/MelvorModLoader). It adds a "Game mode" choice to the
new-character screen:

- **Standard**: the normal game.
- **Combat Only**: the 17 non-combat skills are locked and hidden, requirements that depend on them are relaxed,
  and a new character starts with 30 Shrimp and 1 Stone Sword in the bank.
- **Hardcore Combat Only**: Combat Only plus permadeath. On death the save, its rolling backups and its cloud
  copies are deleted through the game's own save system. Deaths during offline progress count.

The game (Godot 4 + C#) has no mod API and no working game-mode system of its own. The loader does **not** patch
methods: there is no Harmony. Everything is done by calling public game members, subscribing to C# events,
touching the Godot scene tree, and reading private members by reflection.

## Layout

| Path | Purpose |
|:--|:--|
| `src/Mod.cs` | `IMod` entry point; registers the features in order: RequirementRelaxer, Rebalance, SkillLock, StartingItems, Permadeath |
| `src/Core/GameMode.cs` | The mode enum and helpers. Pure (no Godot/game types) |
| `src/Core/ModeStore.cs` | `modes.json`: character → mode, save ids, death mark, Rebalance switch. Pure; unit-tested |
| `src/Core/SessionWatcher.cs` | Detects a character opening/closing (`Main.StateChanged`), resolves its mode, runs the features |
| `src/Core/GameSession.cs`, `IFeature.cs`, `ModServices.cs` | The contract every feature is written against |
| `src/Core/CharacterKeyReader.cs` | Reads a character's key (`MelvorBase:CharacterCreationDate`); used by SessionWatcher and the early Rebalance step |
| `src/Core/Reflect.cs` | Reflection helpers that fail with a clear "game was updated?" error |
| `src/Core/ConditionGroupSurgery.cs` | Replaces one condition inside a `ConditionGroup`, or appends an AND condition to it, keeping the group object and a listening group consistent. Used by RequirementRelaxer, Rebalance and SkillLock |
| `src/Core/RebalanceTable.cs` | The Rebalance drops and bank-slot moves as data, with `Validate()`. Pure; unit-tested |
| `src/Core/ItemCategory.cs` | The item browser's item types and how an item is sorted into one; the enemy evasion formula. Pure; unit-tested |
| `src/Core/ObtainRules.cs` | What can be obtained from what (`Need`, `ObtainRules.Solve`), with and without Rebalance. Pure; unit-tested |
| `src/Ui/ItemBrowser*.cs` | The item browser in the loader's Mods menu: window and list, `.Detail` (sources, upgrades, chests), `.Stats`; `ItemBrowserData` reads the game's items and sources, `ItemBrowserNeeds` turns the game's requirements into `Need`s |
| `src/Ui/ModePicker.cs` | The "Game mode" row and the "Rebalance" tick box on the new-character screen |
| `src/Ui/SaveListLabels.cs` | Adds " - CO" / " - HCCO" after the game's mode text in the main menu's character and backup lists |
| `src/Ui/StatusWindow.cs` | The status window in the loader's Mods menu (F1), with the Rebalance button for the open character |
| `src/Features/SkillLock*.cs` | XP off, actions stopped, passive ticking frozen, sidebar entries hidden, shop categories of non-combat skills hidden, bank-slot purchases that still need a non-combat skill hidden, pages unlocked |
| `src/Features/RequirementRelaxer*.cs` | Relaxes non-combat requirements; writes `relaxed-requirements.txt` |
| `src/Features/Rebalance*.cs` | The optional per-character "Rebalance" switch (read from `ModeStore`): adds the enemy and dungeon-reward drops and re-points the bank-slot requirements of `RebalanceTable`; the drops already when the game screen enters the tree, before the offline progress at load (`Rebalance.Early.cs`) |
| `src/Features/StartingItems.cs` | The starting kit (keep the picker text in `ModePicker.cs` in step with it) |
| `src/Features/Permadeath*.cs` | Death detection, the guarded delete, the main-menu sweep, the death notice |
| `tests/CombatOnlyGameModes.Tests` | xunit tests of `GameMode.cs`, `ModeStore.cs`, `RebalanceTable.cs`, `ItemCategory.cs` and `ObtainRules.cs` (linked source files) |

## Build, test, package

```powershell
dotnet build CombatOnlyGameModes.csproj -c Release    # -> bin\Release\CombatOnlyGameModes.dll, 0 warnings expected
dotnet test tests\CombatOnlyGameModes.Tests           # all must pass
.\package.ps1                                         # -> dist\CombatOnlyGameModes-<version>.zip (DLL + README.md only)
.\deploy.ps1                                          # copies only the DLL into <game>\mods\CombatOnlyGameModes\
```

- The build needs the game and an installed loader for reference DLLs. If the game is not in the default Steam
  path, copy `Local.props.example` to `Local.props` (untracked) and set `GameDir`.
- `TreatWarningsAsErrors` and nullable are on. No NuGet packages in the mod project.
- The game locks the mod DLL while it runs: close the game before `deploy.ps1`.
- The build never writes into the game folder; only `deploy.ps1` does.

## Rules that must not be broken

### Threads
- Godot nodes, game state, the save APIs and the destructive paths of the store: **main thread only**.
- The game computes offline progress on a worker thread while the scene tree is paused. Game events (a death, an
  action starting) can fire there: such handlers may only set flags. Real work happens in a `session.Frame`
  handler, which is never raised during offline progress.
- Features start on the first frame after a character opens, not at detection time.
- One deliberate, narrow exception: the drops of Rebalance (`Rebalance.Early.cs`). `Main.LoadNextState`
  (decompiled `Main.cs:1060-1074`) adds the `GameView` to the tree (`:70`) and right after that starts the offline
  progress at load (`OnEntry`, `:72`, `:280-284`, `:497-504`), before `StateChanged` tells the mod about the
  character (`:1071`). So a `SceneTree.NodeAdded` handler adds them, for the `GameView` only, on the main thread,
  inside that `AddChild`. It touches game data only (no scene access beyond reading the view's `Game`, no store
  write, nothing on the permadeath path), catches everything, and on any doubt does nothing: the drops then come
  on the first frame as for every other feature. The first-frame step finds them in place and never adds twice.

### Private game members
- Reach them only through `Reflect` or a local helper, and put the decompiled `file:line` they rely on in a
  comment next to each use.
- Fail closed: a missing member disables that one sub-step, is reported in the status window, and never crashes
  the game or the other features. On the permadeath path a missing member means **nothing is deleted**.

### Permadeath (this code deletes real save files)
- `GuardedDelete` in `Permadeath.Deletion.cs` is the **only** place that may call a delete API. It trusts no
  caller and re-checks everything against `modes.json` read from disk.
- A save is deleted only if its id is not empty, the store is readable, the character is Hardcore Combat Only
  and durably marked dead, and the id is recorded under **exactly that one character**.
- `MarkDead` comes before any delete. If it throws or returns false, nothing happens.
- Never `DeleteSaveWithIdAsync(..., backup: true)` (it writes a new backup first). Never delete save files with
  `System.IO`; only the game's own save sources delete.
- Nothing destructive for Standard or Combat Only characters, unknown characters (key 0), an unreadable or
  corrupt `modes.json`, or a closed session. When in doubt a character is Standard and alive.
- Any change here needs an independent review of the whole delete path, and a dry-run test in the game first
  (an empty `permadeath.dryrun` file in the mod folder makes a death log what it would delete and delete nothing).
- The dry run is a developer tool, not a feature of the mod: it is not mentioned in `README.md` and must not be
  offered to players as a safety net. Only the exact file name counts, and Explorer with hidden extensions
  creates `permadeath.dryrun.txt`, which is ignored without a hint. Before a destructive test, check that the
  status window says `DRY RUN` and not `armed`.

### The mode store
- A character is keyed by its creation date (`MelvorBase:CharacterCreationDate`, stored inside the save), not by
  save id, so copies and restored backups share a character's mode and fate.
- `modes.json` is the only record of each character's mode and Rebalance switch. Its JSON keys (including
  `"rebalance"`), the file names in the mod folder (`modes.json`, `modes.json.lock`, `relaxed-requirements.txt`)
  and the folder/DLL name `CombatOnlyGameModes` are permanent once released: changing them orphans players'
  characters.
- A write that did not reach the disk is rolled back and reported to the caller. A session never runs in a mode
  that is not on disk.
- `ModeStore.cs`, `GameMode.cs`, `RebalanceTable.cs`, `ItemCategory.cs` and `ObtainRules.cs` must stay free of Godot,
  game and loader types so the tests can link them.
  New pure logic gets unit tests.

### Players' saves
- Never write into the game's save folder, and never restore a save by copying files there: with Steam cloud
  sync on, the game deletes local save files the cloud does not know at its next start. The supported way to put
  a save back is the game's own **Import** button (the import string is the Base64 of the save file's bytes).
- Never launch destructive tests against a real character. Use a throwaway character and the dry-run marker.

### Game and loader files
- Never commit game files, decompiled game code or extracted game data, and never copy loader files into this
  repository (the loader's licence forbids redistributing it). Citing type and member names is fine.
- The game's own identifiers that contain "Gamemode" (`GamemodeSelectionView`, `NewSaveConfig.GamemodeId`, ...)
  are not ours to rename.

## Design decisions already made (do not undo without the owner)

- Shop purchase requirements are **not** relaxed (`RelaxShopRequirements = false` in `RequirementRelaxer.cs`).
  The Shop page itself stays visible. The only change to shop requirements is the bank-slot part of the Rebalance
  switch below. Separately (owner's decision 2026-12-08), the shop categories that belong to a non-combat skill are
  hidden for Combat Only and Hardcore Combat Only characters, independent of Rebalance: Skill lock gives each a
  never-met display requirement. A category that already has display requirements of its own is left alone. In
  0.11.8-alpha.1 these are 17 categories with 359 purchases, of which a combat-only character could buy 4 (Wine
  and three Thieving distractions), none of use.
- Owner's decision 2026-12-11: for Combat Only and Hardcore Combat Only characters, Skill lock also hides every
  bank-slot purchase (subcategory `MelvorBase:BankCapacity`) whose purchase requirements still hold a `Level`
  requirement on a non-combat skill, with the same never-met display requirement, added to the purchase's existing
  display group. It is computed when Skill lock starts, which is after Rebalance, so the purchases Rebalance
  re-pointed to combat skills stay visible. In 0.11.8-alpha.1: Rebalance on hides 27, off hides all 51 skill-tier
  purchases; the 12 dungeon-gated ones and `BankSpaceAlpha` are never touched. A purchase the character has
  already bought is left as it is. Purchase requirements are not changed.
- Relaxed condition types: `Level`, `AgilityTechniqueLevel`, `AstrologyEventStatistic` on a non-combat skill
  (threshold lowered in place), and `QuestComplete` on regular areas and enemies except quest MQ1 (waived).
  Untouched: combat-skill requirements, `QuestStepActive`, item-equipped gates, shop purchases, `DemoLocked`.
- Still locked on purpose: Stonehopper Cave (Gas Mask is craft-only) and quest-step-only content.
- Offline deaths count for Hardcore.
- The mode picker is a row above the Begin button, shown after the game's own mode panel is selected.
- In the character list the mode is appended to the game's own mode text, which stays translated:
  `Tr(game's text) + " - CO"` for Combat Only, `+ " - HCCO"` for Hardcore Combat Only. Standard and unknown
  characters keep exactly the game's text. Rebalance is not shown there.
- Names: display name "Combat Only Game Modes"; status-window labels "Requirements", "Rebalance", "Skill lock",
  "Starting items", "Permadeath".
- The owner's answer to the shop balance is the **Rebalance** switch, set **per character**: a "Rebalance" tick
  box on the new-character screen (shown for Combat Only and Hardcore Combat Only) and a button in the status
  window (F1) for the open character. It is stored as the key `"rebalance"` (true/false) in the character's record
  in `modes.json`. The tick box is **ticked by default** (owner's decision); a record without the key reads as off,
  and so does a new character if the tick box could not be built. With it off nothing in the game data is
  touched. It is read when the character opens, so a change applies the next time the character is opened.
  On, Combat Only and Hardcore Combat Only characters get the drops and bank-slot moves of `RebalanceTable.cs`;
  the numbers there are the owner's and change only with the owner. Turning it off keeps slots already bought and
  items already dropped. (The earlier mod-folder file `rebalance.enabled` is gone; it was never released.)
  - Each enemy gets one added drop table holding all of its added drops, weighted so each item keeps exactly its
    chance per kill; one kill gives at most one added item. The game's own tables are never changed (owner's
    decision 2026-12-08: not merged into the game's own table), so existing drop chances do not change. A
    dungeon's completion reward can carry such a table too, rolled once per completion. Enemies give no loot
    inside a dungeon, so a drop added to an enemy never comes there.
  - Bank slots: the three tiers of 8 non-combat skills move to the 8 combat skills, level and price unchanged:
    Woodcutting → Attack, Firemaking → Strength, Fishing → Defence, Cooking → Hitpoints, Mining → Ranged,
    Smithing → Magic, Crafting → Prayer, Fletching → Slayer. The other 27 skill-gated bank-slot purchases stay
    locked and are hidden by Skill lock (see above).
  - `RelaxShopRequirements` stays `false`; the bank-slot moves are the only change to shop requirements. Agility stays locked,
    including its shop.
  - Mithril Bar and Elk Leather are deliberately left out (no combat source yet; on the owner's to-improve list).

- The item browser (owner's decisions, 2026-12-12) is for every user of the mod and read-only: no game data, save or
  `modes.json` writes, public game members only. It counts the Rebalance drops exactly when the open character's game has
  them, with no switch of its own; the only switch lists unobtainable items too. An enemy's card is headed "Harpy
  (Towering Divide)" without the difficulty. "Obtainable" means ever, for a character that trains only combat skills:
  requirements of areas, enemies and Slayer masters count as relaxed (`RequirementRelaxer` does the same to the game),
  those of the shop, upgrades and quests do not. Change the two together. In 0.11.8-alpha.1 a Combat Only character has
  588 obtainable items with Rebalance and 548 without (161 enemies, 29 areas, 12 dungeons); each opening logs the counts.

## Finding things out about the game

Nothing about the game's internals is documented; read the code and the data.

- Decompile `<game>\data_GamesByMalcs.Melvor2_windows_x86_64\GamesByMalcs.Melvor2.dll` with `ilspycmd -p -o <dir>`
  into a folder **outside** this repository and read it there.
- The game data (`Data/Packages/MelvorBase.json`: items, areas, requirements, shop) sits unencrypted in the PCK
  embedded in `Melvor2.exe`. Requirement conditions look like
  `{"Type":"MelvorBase:Level","Data":{"Component":{"Entity":"MelvorBase:Astrology",...},"Level":75,"IsOr":false}}`.
- Counts in the docs (121 relaxed requirements, 17 non-combat skills) are for game 0.11.8-alpha.1. Recount after
  a game update; the mod computes them at runtime.

## Verifying a change

1. Build with 0 warnings and run the tests.
2. For anything that touches game behaviour, run it in the game: the loader writes `MelvorModLoader.log` in the
   game folder (rewritten on every start), the status window shows what each feature did, and
   `relaxed-requirements.txt` in the mod folder lists every relaxed requirement.
3. A build that has not been run in the game is not verified, whatever the tests say. Say so plainly.
4. After a game update expect breakage: check the log for "game was updated?" lines first.

## Commits and publishing

- Small, descriptive commits. A `Co-Authored-By` trailer for AI assistance is fine; do not add session links.
- Do not push, create remote repositories, upload to Nexus Mods or otherwise publish anything unless the owner
  asks for it in that session.
- Version: `<Version>` in the csproj; the zip name, `README.md` and the Nexus file must carry the same number.
  Tested versions (game and loader) are stated in `README.md` and must be updated when re-tested. `README.md` is
  also the file players get in the zip (there is no separate `README.txt` any more), so it must stay readable
  for players and keep its Warnings section.
