# Bonk Book

A Super Battle Golf mod that keeps score of who knocked out whom.

![Lobby tab: who knocked out whom, all time](https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/lobby.png)

<p><a href="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/rivals.png"><img src="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/thumb-rivals.png" width="33.33%" alt="Rivals tab: your nemesis, favourite victim and closest rivalry"></a><a href="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/scoreboard.png"><img src="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/thumb-scoreboard.png" width="33.33%" alt="Tab scoreboard with the Taken and vs You columns"></a><a href="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/lobby-session-kos.png"><img src="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/thumb-lobby-session-kos.png" width="33.33%" alt="Lobby tab: this session, knockouts only"></a></p>

## Features

- **Lobby tab:** a grid of everyone in your lobby, showing who knocked out whom the most.
- **Rivals tab:** your record against everyone you have played with.
- Both tabs switch between this match, this session and all time.
- **New scoreboard columns:**
  - <img src="https://raw.githubusercontent.com/matugol/bonk-book/main/assets/taken.png" width="20" alt="dizzy stars icon"> **Knockouts received:** how many times each player got knocked out this match.
  - <img src="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/icon-knockout.png" width="20" alt="knockout icon"> **vs You:** how often you knocked out each player, and they you.

## Install

**With a mod manager (recommended):** install [Bonk Book from Thunderstore](https://thunderstore.io/c/super-battle-golf/p/matugol/BonkBook/) with [Gale](https://github.com/Kesomannen/gale) or [r2modman](https://github.com/ebkr/r2modmanPlus). Start the game from the mod manager.

## Controls and settings

- **Tap K** to open the menu, tap it again (or **Esc**) to close it.
- **Hold K** to peek: the menu shows while you hold the key and you can keep playing (move, look, swing). Let go to close it.
- **Tab** switches between the Lobby and Rivals tabs while the menu is shown. The game's own Tab scoreboard stays closed meanwhile.
- Settings are in `<game folder>\BepInEx\config\com.matugol.sbg.bonkbook.cfg` (created on the first start):

| Setting | Default | |
|---|---|---|
| `[General] ToggleKey` | `K` | Any Unity Input System key name (`F8`, `F9`, ...), or `None`. |
| `[Scoreboard] Enabled` | `true` | The two extra columns on the Tab scoreboard. |
| `[Storage] SteamCloud` | `true` | Also keep your stats in Steam Cloud. |

## Your stats

All-time stats are saved in `stats.json` in the game's own data folder, `%USERPROFILE%\AppData\LocalLow\Brimstone\Super Battle Golf\BonkBook\`, so mod manager profiles share them and "reset config" or a shared profile doesn't touch them. Bonk Book also keeps a copy in your Steam Cloud, so your stats follow you to another PC. Stats from older versions (in `BepInEx\config`) are moved there on the first start.

**To reset:** close the game and delete `stats.json` in that folder. Leave the other files there: `cloud-synced` tells Bonk Book the stats were reset on purpose, so the cloud copy is replaced instead of restored. The old copy is kept as a `.bak` file next to the stats.

## Compatibility

Client-side: only you need the mod. It works whether you host or join, and other players don't need it or see anything.
