# TWD Local Coop

A **local co-op (couch co-op)** mod for *The Walking Dead: Streets of Survival* (PC). A second player joins on the same PC with their own controller and character.

> **Status:** early prototype (v0.3). Expect bugs.
> Unofficial fan mod. It is not affiliated with or endorsed by Odaclick, Trailmark Games, Skybound or AMC.

## Features

- **Drop-in Player 2.** During a level, press **Start** on the second controller to pause, then pick **Join as Player 2** and choose P2's character: that controller becomes P2's. Pick **Leave co-op** in the same menu to remove P2. Playing solo and switching to a controller never adds P2 by accident; you can also hide the option (Settings > CO-OP > Player 2 can join).
- **Character choice.** P2 picks a character, and a skin, on the game's own character selection screen. Only characters unlocked in your save are offered, never the same character as P1.
- **Real combat.** Enemies see, hear and attack P2. P2 takes damage, rolls, uses melee and shoots.
- **Interaction and loot.** P2 opens doors, searches containers and picks up items. A "P2: pick up / search / use" prompt shows above P2's head.
  - **Weapons** (ranged and melee) go to P2's own inventory.
  - **Medkits** are a shared pool. The game keeps a single counter in the save, and either player can pick them up or use them.
  - **Keys, lore, knowledge and progression items** go to the save and count for both players.
- **Separate health.** P2 has their own health, and nothing about P2 is written to your save file.
- **Gear that lasts.** P2 keeps weapons and ammo across areas and checkpoints of a mission, and starts each mission with the default loadout, just like P1. They are stored in the mod's own file (`BepInEx/config/twd.localcoop.p2gear.slot<N>.txt`).
- **Shared camera.** The camera follows the midpoint between both players. It opens up when they separate, to keep both on screen. If they still get too far apart to fit, P2 is teleported back next to P1.
- **Number locks and dialogues.** A number lock opened by P2 is operated by P2 while P1 keeps playing, and either player can advance dialogues.
- **Find yourself.** The game's "find player" arrow (R3) works for P2 too, pointing at P2's own character.
- **Downed, not dead.** A player who runs out of health falls down instead of dying, as long as the partner is still standing. It's game over only when both players are down. What happens next depends on the `DownedMode` setting:
  - **Revive** (default): the partner holds **Interact** next to the downed player for 3 seconds.
  - **Checkpoint**: the downed player stays out until the next checkpoint or the end of the level. Either player can trigger checkpoints.
  - **AutoRespawn**: the downed player gets back up by themselves after a few seconds.

  In every mode, reaching a checkpoint revives any downed player. Downed players are invulnerable and ignored by enemies, and the camera follows whoever is still standing.
- **Optional friendly fire** (off by default). When on, melee, explosions and stray bullets can hurt your partner (half damage by default). Aim assist never locks on to the partner.
- **Cutscenes and level changes.** P2 is frozen during cutscenes and re-spawned automatically on level change.

## Controls

| Key | Action |
|---|---|
| **Start** → *Join as Player 2* / *Leave co-op* | Add or remove Player 2 (pause menu) |
| **Start** (P2's controller) | Pause; both players can use the pause menu |

**Controllers:**
- With **two controllers**, P2 gets the last one connected.
- With **one controller**, P2 gets it and P1 plays on keyboard and mouse.

## Installation

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (`BepInEx_win_x64_5.4.23.x.zip`). Extract it into the game folder, next to `TWD.exe`.
2. Run the game once and close it. This lets BepInEx create its folders.
3. Copy `TWDLocalCoop.dll` to `<game>/BepInEx/plugins/TWDLocalCoop/`.

## Configuration

The main options are also in the game's own **Settings** menu, in a **CO-OP** section at the bottom: downed mode, friendly fire, friendly fire damage and the P2 health bar. Changes there are saved to the .cfg right away.

`<game>/BepInEx/config/twd.localcoop.cfg` is created on first run. It holds:
- the key bindings
- the downed mode (`Revive`, `Checkpoint` or `AutoRespawn`)
- revive time, range and health
- the auto-respawn delay
- friendly fire on/off and its damage multiplier
- the leash distance
- the camera weight and how much it can open up
- the P2 HUD toggle

## Known limitations

- Only P1 can open the journal (missions, key items, lore, combos and skills). Everything in it is shared or belongs to P1.
- Quick-time events and tutorial prompts are answered by P1.
- P2 prompts use the game's own HUD pieces (interaction icon, progress ring, floating text).

## Building from source

Requirements:
- the [.NET SDK](https://dotnet.microsoft.com/download) (6 or newer)
- a copy of the game with BepInEx 5 installed

1. Copy `GameDir.props.example` to `GameDir.props` and set your game install folder. You can set the `TWD_GAME_DIR` environment variable instead.
2. Build:
   ```powershell
   dotnet build src -c Release
   ```

The build references the game's own assemblies from your install and copies the plugin into `<game>/BepInEx/plugins/TWDLocalCoop/`. No game files are included in this repository.

## Troubleshooting

When something breaks, open an issue and attach both logs:
- `<game>/BepInEx/LogOutput.log`: patches applied, the Rewired controller diagnostics, and P2 spawns.
- `%USERPROFILE%\AppData\LocalLow\Odaclick\TWD\Player.log`: Unity exceptions.

## How it works

The game is built in Unity (Mono), so the mod is a BepInEx plugin that uses Harmony patches.

P2 is spawned from the character prefab in the game's "actor" mode, the mode the game uses for characters in cutscenes. Actor mode already keeps a character out of the save, the HUD and the camera. The mod then re-enables what actor mode turns off and P2 needs:
- input
- taking damage
- being detected by enemies
- interaction

Some systems the game ties to the save are redirected for P2:
- health
- weapon loot
- loadout flags

| File | Purpose |
|---|---|
| `src/Plugin.cs` | Entry point and config |
| `src/CoopManager.cs` | P2 spawn, shared camera, leash, death, cutscenes, pause, on-screen messages |
| `src/P2NumberLock.cs` | Number locks opened by P2 are operated by P2 |
| `src/P2Dialogue.cs` | P2 can advance dialogues |
| `src/P2Gear.cs` | Keeps P2's weapons across areas and checkpoints |
| `src/SharedZoom.cs` | Opens the camera up when the players separate |
| `src/P2FindPlayer.cs` | The game's "find player" arrow (R3) for P2 |
| `src/P2Hud.cs` | P2's HUD: copies of the game's health and weapons HUD, stacked next to P1's |
| `src/CoopInput.cs` | Assigns a Rewired controller to P2 |
| `src/Patches.cs` | `isActor` transpilers, P2 health outside the save, P2 game-over bypass |
| `src/InteractionPatches.cs` | P2 interaction target selection, weapon loot, loadout flags, shared medkits |
| `src/DownedSystem.cs` | Downed state, revive, checkpoint and auto-respawn modes, "everyone down" game over |
| `src/FriendlyFirePatches.cs` | Optional friendly fire between P1 and P2 |
| `src/CharacterPicker.cs` | P2 character selection built from the game's selection screen |
| `src/PauseMenuPatches.cs` | Join as Player 2 / Leave co-op in the pause menu |
| `src/SettingsMenuPatches.cs` | CO-OP section in the game's settings menu |
| `src/UIPatches.cs` | Button glyphs follow P1's controller only |
| `src/DownedPatches.cs` | Makes downed players untouchable, checkpoint revive hook, P2 checkpoint triggering |
