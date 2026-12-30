# Walk With Me

A **local co-op (couch co-op)** mod for *The Walking Dead: Streets of Survival* (PC). A second player joins on the same PC with their own controller and character. Playing alone? The AI can be your partner.

**[Watch the trailer](https://www.youtube.com/watch?v=2z1hRJDzYL4)**

> Unofficial fan mod. It is not affiliated with or endorsed by Odaclick, Trailmark Games, Skybound or AMC.

![Rick and Michonne fighting walkers together](docs/screenshots/01-katana.png)

| | |
|---|---|
| ![Rick and Daryl in the sewers](docs/screenshots/03-sewer-fight.png) | ![Reviving Player 2](docs/screenshots/04-revive.png) |
| ![Adding Player 2](docs/screenshots/07-press-any-button.png) | ![Player 2 picks a character](docs/screenshots/08-character-select.png) |

## Features

- **Drop-in Player 2.** During a level, pause and pick **Add Player 2**, choose a friend or the AI, and the character. A friend presses any button on the controller they will use. **Remove Player 2** is in the same menu. You can hide the option if you play solo (Settings > CO-OP > Player 2 can join).
- **AI partner.** Playing alone? Choose **AI Partner** and the game plays P2. It follows you, fights, dodges, sneaks when you sneak, and revives you.
  - It saves bullets for enemies that shoot from a distance or that it can't reach, and never uses the last medkit.
  - Doors, items and number locks are left to you.
- **Character choice.** P2 picks a character, and a skin, on the game's own character selection screen. Only characters unlocked in your save are offered, never the same character as P1.
- **Real combat.** Enemies see, hear and attack P2. P2 takes damage, rolls, uses melee and shoots.
- **Interaction and loot.** P2 opens doors, searches containers and picks up items. The game's own interaction icon shows what P2 can use.
  - **Weapons** (ranged and melee) go to P2's own inventory.
  - **Medkits** are a shared pool. The game keeps a single counter in the save, and either player can pick them up or use them.
  - **Keys, lore, knowledge and progression items** go to the save and count for both players.
- **Separate health.** P2 has their own health, and nothing about P2 is written to your save file.
- **Gear that lasts.** P2 keeps weapons and ammo across areas and checkpoints of a mission, and starts each mission with the default loadout, just like P1. They are stored in the mod's own file (`BepInEx/config/gfooky.walkwithme.p2gear.slot<N>.txt`).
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

## Installation

**Everything included** (recommended)
1. Download `WalkWithMe-<version>-full.zip` from the [releases](../../releases). It includes BepInEx 5, the mod loader.
2. Extract it into the game folder, next to `TWD.exe`. On Steam: right-click the game > Manage > Browse local files.
3. Start the game.

**If you already use BepInEx 5**, extract `WalkWithMe-<version>-plugin.zip` into the game folder instead.

**To uninstall**, delete `BepInEx/plugins/WalkWithMe`.

## How to play

1. Start a level and pause.
2. Pick **Add Player 2**.
3. Choose who plays: **A Friend** or **AI Partner**.
4. For a friend, press any button on their controller.
5. Choose Player 2's character.

To play with a friend, you need at least one controller. The AI needs none. With one, the other player uses keyboard and mouse. With two, each player has their own.

Either player can pause, and both can use the pause menu.

## Configuration

The main options are also in the game's own **Settings** menu, in a **CO-OP** section at the bottom: whether Player 2 can join, downed mode, friendly fire and its damage, and the P2 HUD. Changes there are saved to the .cfg right away.

`<game>/BepInEx/config/gfooky.walkwithme.cfg` is created on first run. It holds:
- whether the pause menu offers Add Player 2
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
- The AI partner does not pick up items or open doors.

## Building from source

Requirements:
- the [.NET SDK](https://dotnet.microsoft.com/download) (6 or newer)
- a copy of the game with BepInEx 5 installed

1. Copy `GameDir.props.example` to `GameDir.props` and set your game install folder. You can set the `TWD_GAME_DIR` environment variable instead.
2. Build:
   ```powershell
   dotnet build src -c Release
   ```

The build references the game's own assemblies from your install and copies the plugin into `<game>/BepInEx/plugins/WalkWithMe/`. No game files are included in this repository.

To create the release zips in `dist/`:
```powershell
powershell -ExecutionPolicy Bypass -File packaging/package.ps1
```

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
| `src/P2Brain.cs` | The AI partner: decides what P2 does and presses the buttons |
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
| `src/PauseMenuPatches.cs` | Add / Remove Player 2 in the pause menu |
| `src/PartnerPrompt.cs` | "Who plays Player 2?": a friend or the AI |
| `src/JoinPrompt.cs` | "Press any button on Player 2's controller" |
| `src/GameHud.cs` | P2 interaction icon, downed labels, revive ring and messages |
| `src/SettingsMenuPatches.cs` | CO-OP section in the game's settings menu |
| `src/UIPatches.cs` | Button glyphs follow P1's controller only |
| `src/DownedPatches.cs` | Makes downed players untouchable, checkpoint revive hook, P2 checkpoint triggering |

## License

[MIT](LICENSE). The full package also includes BepInEx (LGPL-2.1), see [the notices](packaging/THIRD-PARTY-NOTICES.txt).
