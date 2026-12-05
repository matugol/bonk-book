# Bonk Book

A Super Battle Golf mod that keeps score of who knocked out whom.

![Lobby tab: who knocked out whom, all time](https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/lobby.png)

<p><a href="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/rivals.png"><img src="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/thumb-rivals.png" width="33.33%" alt="Rivals tab: your nemesis, favourite victim and closest rivalry"></a><a href="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/scoreboard.png"><img src="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/thumb-scoreboard.png" width="33.33%" alt="Tab scoreboard with the Taken and vs You columns"></a><a href="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/lobby-session-kos.png"><img src="https://raw.githubusercontent.com/matugol/bonk-book/main/docs/screenshots/thumb-lobby-session-kos.png" width="33.33%" alt="Lobby tab: this session, knockouts only"></a></p>

## Features

- **Lobby tab:** a grid of everyone in your lobby, attacker by victim, with row and column totals. Show knockouts, eliminations or both. Cells are shaded by value, so the one-sided rivalries stand out.
- **Rivals tab:** your record against everyone you have played with (with their Steam profile picture): knockouts and eliminations both ways, net score, holes and matches played together. Searchable and sortable. Cards on top name your **Nemesis**, **Favourite victim** and **Closest rivalry**.
- **Three ranges:** this match, this session and all time.
- **Two columns on the game's Tab scoreboard:** **Taken**, how often each player got knocked out this match (the game only shows knockouts dealt), and **vs You**, how often you knocked out each player, and they you.
- Knockouts and eliminations follow the game's own rules: teammate knockouts and anything on the driving range don't count.
- The menu is built from the game's own UI pieces, so it looks like part of the game.

## Install

**With a mod manager (recommended):** install [Bonk Book from Thunderstore](https://thunderstore.io/c/super-battle-golf/p/matugol/BonkBook/) with [Gale](https://github.com/Kesomannen/gale) or [r2modman](https://github.com/ebkr/r2modmanPlus). BepInEx is installed for you. Start the game from the mod manager and press **K**.

**Manually:**

1. Install BepInExPack for Super Battle Golf (BepInEx 5, from Thunderstore) into the game folder, so that `BepInEx\` sits next to `Super Battle Golf.exe`. Start the game once, then close it.
2. Download `BonkBook.dll` from [GitHub Releases](https://github.com/matugol/bonk-book/releases).
3. Put it in `<game folder>\BepInEx\plugins\BonkBook\BonkBook.dll`.
4. Start the game and press **K**.

## Controls and settings

- **K** opens and closes the menu. **Esc** or the X also close it. The menu is mouse-only; K is ignored while you type in chat or a text field.
- Settings are in `<game folder>\BepInEx\config\com.matias.sbg.bonkbook.cfg` (created on the first start):

| Setting | Default | |
|---|---|---|
| `[General] ToggleKey` | `K` | Any Unity Input System key name (`F8`, `F9`, ...), or `None`. |
| `[Window] GridShading` | `true` | Heatmap shading in the Lobby grid (also a button in the menu). |
| `[Scoreboard] Enabled` | `true` | The "Taken" and "vs You" columns on the Tab scoreboard. |
| `[Scoreboard] Range` | `Match` | What "vs You" counts: `Match`, `Session` or `AllTime` ("Taken" is always this match). |
| `[Storage] SteamCloud` | `true` | Also keep your stats in Steam Cloud. |

## Your stats

All-time stats are saved in `<game folder>\BepInEx\config\com.matias.sbg.bonkbook.stats.json`. This match and this session are not saved.

With Steam Cloud on, a compressed copy is kept next to the game's own cloud saves (at most 256 KB, always leaving room for the game's saves). On start, the newer of the two copies is used, so your stats follow you to another PC.

**To reset:** close the game and delete the stats file. Keep the `.cfg` file: it tells Bonk Book the stats were reset on purpose, so the cloud copy is replaced instead of restored. The old copy is kept as a `.bak` file next to the stats.

## Compatibility

- Client-side: only you need the mod. It works whether you host or join, and other players don't need it or see anything.
- It reads the kill feed every player receives, so it also records knockouts between other players, but only while you are in the lobby.
- If a game update changes something the mod hooks into, that part switches off and `BepInEx\LogOutput.log` says so; the rest keeps working.

## More

How it works, every setting, the data format, the Debug build and building from source: [docs/DEVELOPMENT.md](https://github.com/matugol/bonk-book/blob/main/docs/DEVELOPMENT.md).

## License

MIT, see [LICENSE](https://github.com/matugol/bonk-book/blob/main/LICENSE).
