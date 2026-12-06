COMBAT ONLY GAME MODES 0.1.0 - a mod for Melvor Idle 2
Unofficial; not affiliated with Games by Malcs or Jagex.

WHAT IT DOES
Adds a game mode choice when you create a character. The mode is set at creation and cannot be changed later;
characters made before the mod was installed are Standard.
- Standard: the normal game.
- Combat Only: only the 8 combat skills (Attack, Strength, Defence, Hitpoints, Ranged, Magic, Prayer, Slayer)
  can be trained. The 17 other skills are locked and hidden: they give no XP and cannot be started.
  Requirements that need a non-combat skill are relaxed (121 of them, on items, equipment slots, combat, slayer
  and dark areas, dungeons, enemies, prayers and one spellbook). Combat skill requirements stay as they are, and
  Shop purchase requirements are NOT changed (see REBALANCE for the one exception). A new character starts with
  30 Shrimp and 1 Stone Sword in the bank, and the Combat, Bank, Shop, Quests and Completion Log pages are
  unlocked from the start.
- Hardcore Combat Only: Combat Only with permadeath. When the character dies, its save is deleted and you are
  sent back to the main menu with a notice. Read WARNINGS below first.

REQUIREMENTS
Melvor Idle 2 on Windows, with Melvor Mod Loader 0.2.0 or newer installed.
Tested with game 0.11.8-alpha.1 and Melvor Mod Loader 0.3.1.

INSTALL
Extract the zip into the game folder, so that this file exists:
  <game folder>\mods\CombatOnlyGameModes\CombatOnlyGameModes.dll

PICKING A MODE
On the new-character screen, first select the game's own mode panel. A "Game mode" row then appears above the
Begin button: choose Standard, Combat Only or Hardcore Combat Only, then begin.
In the main menu's character list a modded character shows " - CO" or " - HCCO" after the game's mode text.
A character the mod has not seen yet, and every Standard character, shows the game's text unchanged.

STATUS WINDOW
Press F1 for the loader's Mods menu and open Combat Only Game Modes. It shows the open character's mode and
what each part of the mod did.

REBALANCE (OPTIONAL, ON BY DEFAULT)
Rebalance gives a Combat Only or Hardcore Combat Only character extra drops and bank slots. It is set for each
character. When you create one, "Rebalance" under the "Game mode" row is already ticked; untick it to play
without. Later, the
status window (F1) has a "Rebalance" button for the open character that turns it on or off; a change applies
when the character is opened again. The status window shows "on" or "off" under "Rebalance". Standard
characters never get it.
Added drops (each is its own roll, so the enemy's usual drops keep their chances):
- Red Dragonhide Leather: Red Dragon, 8.2%, 1-2
- Dawnsteel Bar: Sand Nomad, Sand Nomad Trapper, Sand Nomad Warrior, Sand Nomad Mage, 6%, 1-3
- Adamantite Bar: Gas Ball, 6%, 1-3
- Reinforced String: Murkwood Spider, Trapper, Spinner, Broodlings and Weaver, 10%, 3-5
- Steel Gloves: Murkwood Trapper, 5.53%, 1
- Caribou Leather: Nightwing, 17%, 2-3
- Dragon Lantern (Lit): Green Dragon, Blue Dragon, Red Dragon, 20%, 25-50
Bank slots: the three bank-slot purchases (level 20, 50, 85) of eight skills need the same level in a combat
skill instead, same price: Woodcutting -> Attack, Firemaking -> Strength, Fishing -> Defence, Cooking ->
Hitpoints, Mining -> Ranged, Smithing -> Magic, Crafting -> Prayer, Fletching -> Slayer. All other Shop
requirements stay as they are, and Agility stays locked.
Turning it off keeps bank slots already bought and items already dropped; only new ones stop.
The extra drops come while the character is open, including the catch-up the game runs when the character
stayed open (after the PC slept, for example). The progress for the time the game was closed, worked out when
you open the character, uses the game's normal drops: the mod is not active yet at that moment.
Tested in the game: the switch, the bank-slot change and that added drops work. The drop rates themselves are
first values and may change.

=============================== WARNINGS ===============================
- Hardcore Combat Only PERMANENTLY deletes the character's save, its backups and its cloud copies when the
  character dies. Deaths during offline progress count. There is no way back.
- A copied or restored Hardcore save is the same character and shares its fate: if the character is dead, the
  copy is deleted too.
- Back up any saves you care about before playing with this mod.
- modes.json in the mod folder is the only record of each character's mode and Rebalance switch. Deleting it,
  or the mod folder, makes every character Standard.
========================================================================

UNINSTALL
Delete the folder <game folder>\mods\CombatOnlyGameModes. Characters made with the mod then open as Standard
characters: every skill can be trained, requirements are the game's own again and there is no permadeath.
What they already have (levels, items, unlocked pages) stays in their saves.

KNOWN LIMITS
- Stonehopper Cave stays locked (it needs the Gas Mask, which can only be crafted), and so do areas that need a
  quest step.
- A few prayers and areas gated by Astrology show a "0 / 0" progress bar.
- Game updates can break parts of the mod; those parts switch themselves off and say so in the status window.
- Windows only (the mod loader is Windows-only).

BUG REPORTS: please include MelvorModLoader.log from the game folder.
CREDITS: built on the Melvor Mod Loader by falorfrozen.
LICENCE: MIT.
