# Bonk Book

Keeps score of every knockout and elimination in Super Battle Golf: who you bonk the most, who keeps bonking you, and who's bonking whom across the whole lobby.

## Features

- **Stats menu (press K)**, drawn in the game's own scoreboard style:
  - **Lobby tab:** a grid of everyone in your lobby showing who knocked out / eliminated whom, with heatmap shading.
  - **Rivals tab:** your record against every player you've met: KOs both ways, net, eliminations, and holes and matches played together. Searchable and sortable, with **Nemesis**, **Favourite victim** and **Closest rivalry** cards.
  - Your totals on the side: KOs dealt and received, K/D, eliminations, holes and matches played.
  - Three ranges: **this match**, **this session** and **all time**.
- **"vs You" column on the Tab scoreboard:** your knockouts against each player at a glance.
- **All-time stats are saved** on your PC and, by default, in Steam Cloud, so they follow you between PCs.

## Good to know

- **Client-side only:** other players don't need the mod, and it works whether you host or join.
- It counts what the game's kill feed reports, with the game's own rules: no teammate knockouts, nothing on the driving range.
- **Settings** live in `BepInEx\config\com.matias.sbg.bonkbook.cfg` (or the config editor in your mod manager):
  - `ToggleKey` (default `K`)
  - `GridShading` (default on)
  - `SteamCloud` (default on)
- **To reset your all-time stats,** close the game and delete `BepInEx\config\com.matias.sbg.bonkbook.stats.json`. Keep the `.cfg` file.

## Install

Install it with a mod manager such as Gale or r2modman; BepInEx is installed for you.

Manual install: install BepInExPack for Super Battle Golf, run the game once, then put `BonkBook.dll` in `BepInEx\plugins\`.

## Links

Source code, full documentation and issues: https://github.com/matugol/bonk-book
