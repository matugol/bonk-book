# KnockoutStats

BepInEx 5 plugin for Super Battle Golf (Unity 6000.3, Mono) that tracks knockouts and eliminations: **yours** per opponent, and **lobby-wide** between any two players. Shown in an in-game menu (**K**) drawn in the game's own style, and as a "vs You" column on the game's Tab scoreboard. All-time stats are saved locally and, optionally, in Steam Cloud.

GUID: `com.matias.sbg.knockoutstats` · Version: 0.5.5

## What is tracked

Personal stats (events that involve you) and lobby-wide stats (events between two other players). Three ranges are kept:

- **This match**: the current course, from the first tee to the final results (the same scope as the game's Tab scoreboard knockouts; the game itself calls each *hole* a "match", this is the whole course). Not saved. Reset when a course starts; kept after it ends (e.g. back in the lobby) until the next course starts or you leave the lobby.
- **This session**: since the game was started (not saved).
- **All time**: saved to disk (and to Steam Cloud, see "Steam Cloud").

How a "match" is detected: prefixes on `CourseManager.UserCode_RpcInformStartingCourse` / `UserCode_RpcInformEndingCourse` (the client side of the RPCs the host sends to everyone, host included, when a course starts / ends), plus a per-frame state check: a course scene = `CourseManager` present and no `DrivingRangeManager` (the lobby is the driving range). Entering a course scene without a start RPC (joined mid-course) also starts a fresh match; being back on the driving range ends it; leaving the lobby (Mirror client no longer active) clears the match data. "This match" is selectable only while a course is being played.

| Stat | Meaning |
|---|---|
| KOs dealt / received | You knocked someone out / someone knocked you out. |
| K/D | KOs dealt ÷ KOs received; `∞` if you dealt some and received none, `-` if both are 0 (as on the game's scoreboard). |
| Self KOs | You were knocked out with nobody credited (environment, traffic, your own ball...). |
| Elims dealt / received | An elimination (fell off the map, water, out of bounds...) credited to you / to someone else when it was you. |
| Self elims | You were eliminated with nobody credited. |
| Holes played | The game calls each hole a "match"; counted once per hole when it reaches tee-off. |
| Holes / matches together | Per player: +1 hole when a hole you were counted in (Holes played) ends with them in the lobby (`MatchState.Ended`, every client), +1 match when a course you were playing ends with them in the lobby (`RpcInformEndingCourse`). So holes together never exceed Holes played. |

Plus a per-opponent table: *You KO'd them · They KO'd you · Net · You elim'd them · They elim'd you*.

**Lobby-wide.** Every client receives every kill-feed message, so knockouts and eliminations between two other players are recorded too: a knockout count and an elimination count per (attacker, victim) pair, plus the last known name of each player. Same filters as personal events (no teammate knockouts, nothing on the driving range, duplicates within 0.25 s ignored). Your own pairs are not stored twice: the Lobby tab takes them from your personal per-opponent stats, so all tabs always agree.

### Knockouts vs. eliminations

These are separate events in the game, so they are separate stats and never added together.

Example: Alice knocks you out and you then roll off the map.
- That counts as **one knockout** (Alice → you).
- Then, when you fall off, the game also records **one elimination**. If you fell off soon enough after Alice's hit (the game's own time window), the elimination is credited to Alice (Alice → you). If not, it counts as a self elimination.

The rules follow the game's own counters:
- Knockouts on teammates (Teams mode) are not counted, because the game does not count them either. Eliminations are counted for teammates too, again matching the game.
- Nothing is recorded on the driving range.

The mod reads the same kill-feed messages the game shows every player. It is a postfix on the four `InfoFeed` ClientRpc handlers, so it works the same whether you are the host or a client.

## Using it

- **K** shows or hides the stats menu; **Esc** or the red X also close it. You can change the key in the config (`[General] ToggleKey`).
  - Esc while the menu is open only closes the menu: the game's pause menu does not open and an open game menu does not go back (prefixes on `PauseMenu.Pause()` and `MenuNavigation.SendExitEvent()`, which is where the game handles Esc / gamepad B).
  - The key is ignored while you are typing: game text chat open (`TextChatUi.IsOpen` / the game's `TextChat` input mode), dev console open, a uGUI text field selected (TMP or legacy `InputField`, e.g. lobby name / player report), an IMGUI text field focused (`GUIUtility.keyboardControl`), or while you are rebinding a key in the game's controls menu.
  - At startup (once the game has loaded your key bindings, and again whenever bindings change) the plugin checks whether the toggle key is also bound to a game action, including your own rebinds, and logs a warning if it is. K is not bound by default.
- Layout (like the Tab scoreboard): on the left a "Your Score"-style panel with your totals (KOs dealt as the big number, then KOs received, knockout ratio, eliminations dealt/received, self KOs / self elims, holes played) and the range they are for; on the right a big panel with two coloured tabs, **Lobby** and **Rivals**, and one **range switch** at its top right: *This match | This session | All time*. Each tab has its own range; the left panel (and its caption, e.g. "dealt, all time") follows the active tab's range. "This match" is greyed out when no course is being played.
  - Default range on each open: Lobby = *This match* in a match, else *This session*; Rivals = *All time*. Once you pick one on a tab it is kept for that tab for the rest of the launch (not saved); switching tabs restores each tab's own pick. On any tab a picked *This match* shows *This session* while no match is active.
  - Default tab: Lobby on the first open after each game launch, then the last tab used.
- **Lobby tab**: a grid of the players currently in your lobby, rows = attacker, columns = victim (avatar + full name, shrunk to fit; the grid's corner reads "attacker \ victim"), for the selected range. Your row is highlighted. The grid is centred in the tab (the panel itself is the same size as on Rivals). Every lobby uses the same maximum size, rows 75 px and cells 145 px at 1080p (`GridRowMax` / `GridCellMax` in `NativeStatsMenu`; fonts and avatars scaled to match), which up to 7 players get in full. Larger lobbies shrink rows, cells, the name column and fonts as needed, so up to 16 players fit without scrolling; rows only scroll from 17 players.
  - Cell content switch *KOs | Elims | Both* (Both shows `k / e`; default *Both* on every launch, the choice is not saved).
  - **Heatmap**: cells are shaded by their value, relative to the biggest cell in the grid (cream → orange → deep red; 0 = no fill). Cell text colour is picked from the colour actually behind it (WCAG contrast at least 4.5:1: dark text on light shades, white on dark ones); zeros and the ` / ` are the same ink blended towards the background, kept at least 3.5:1. *Shading: On/Off* button, saved as `[Window] GridShading`. Diagonal cells (a player vs. themselves) are neutral and striped.
  - Hovering a cell highlights it, its mirror cell (the same two players the other way round) and the row/column headers.
  - Not in a lobby: "Not in a lobby — see Rivals for your record against everyone".
- **Rivals tab**: everyone you have played with in the selected range: avatar (if they are in your lobby), name, *You KO'd · KO'd you · Net (+/-, green/red) · You elim'd · Elim'd you · Holes · Matches* (holes / courses that ended with both of you in the lobby; players you only played with, without any KO or elimination, are listed too). Sorted by total interactions; click a column header to sort by it (again to reverse). A search box filters by name (while it has focus, K types instead of closing the menu).
  - Three cards on top: **Nemesis** (most KOs on you), **Favourite victim** (most KOs by you), **Closest rivalry** (highest score = balance × volume, balance = min/max of the two KO counts, volume = total / (total + 10): 103–99 ≈ 0.92 beats 7–8 ≈ 0.53, 5–5 = 0.50 and 1–2 ≈ 0.06; ties go to the larger total; needs at least 3 KOs between you and at least one each way). A card is hidden when nothing qualifies.
  - Each card shows its title, then one line with the avatar, the player and, on the right, a big knockout tally *YOU–THEM* (your KOs on them in green, theirs on you in red; both colours adjusted to read on the card). Nemesis shows their number larger, Favourite victim yours, Closest rivalry both the same size. Both numbers and the dash are centred on one line through the middle of the big digits (from the font's glyph metrics, not the baseline), and that line is also the centre of the avatar and of the name's cap height.
  - Large numbers (3-4 digits) shrink to fit everywhere: grid cells (text keeps 6 px padding inside each cell and shrinks its font down to 8 pt instead; Both uses a small gap instead of full spaces around `/` for big values; 10000+ is shown as `12.3k` / `123k`), card tallies, the side panel, the Rivals columns and the scoreboard's "vs You" column (which only auto-sizes for values of 100+, so normal values look exactly as before).
- **Resetting all-time stats:** there is no button for it. Close the game and delete the stats file (`<game>\BepInEx\config\com.matias.sbg.knockoutstats.stats.json`, see "Files"). With Steam Cloud on, the cloud copy follows: on the next start the old cloud copy is kept as a local backup and replaced by the fresh stats (see "Steam Cloud"). Keep the `.cfg` file: it remembers that this PC has synced, which is what tells a deliberate delete apart from a new PC.
- While the menu is open, the mouse cursor is unlocked and the game is put in the same input state as its own pause menu (no camera, movement or swings; voice chat keeps working). Both are restored when the menu closes, however it closes (K, Esc, X, scene change, match end). Configurable.
- Content is rebuilt only when the stats change, you switch tab/range/sort/cells, type in the search box, a match starts/ends, or the lobby's players change (checked once per second while open).
- The simple window has the same structure (tabs, range switch, cell switch, shading, search, cards as one line); no hover highlight there.

### How the menu gets the game's look

The menu is a uGUI canvas (Screen Space Overlay, sorting order 30000, 1920x1080 reference, match 0.5) on the plugin's own `DontDestroyOnLoad` object. It opens/closes with a short fade + scale. Its look is taken from the game at runtime, the first time you open it (and once more after the scoreboard has loaded, if it wasn't loaded yet):

- **Tab scoreboard** (`Scoreboard` singleton, or any loaded instance via `Resources.FindObjectsOfTypeAll`): the cream panel sprite, row colours (alternating + your yellow), fonts/colours/sizes of its labels, and copies of its "Your Score" side panel, a striped stat label pill ("Best Hole Score" style) and the round player avatar of a row. The side panel's avatar is re-checked every second on both tabs (large icon, else medium, else your lobby icon), so it never stays on the game's placeholder face.
- **Match setup tabs** (`MenuTabs`, any loaded instance, match setup preferred): copies of the coloured tab buttons; selected tab = same indicator, text colour and tilt as the game. As in the game's Match Setup menu, each tab shows a strip 0.20 x its width tall above the panel (label centred in it) and the rest is hidden behind the panel.
- A small **close button** from the game (a `Button` named "...close...", red X) if one is loaded.
- Without the scoreboard (e.g. at the main menu before you've been in a lobby): the most used game font plus drawn rounded panels/pills in the same colours. Once you've been in a lobby, the copied parts stay available back in the main menu.
- Copies are made under an inactive parent and stripped of every game script (localization, sounds, controller navigation...) before use, so they never run game logic.
- The log shows what was used: `Native stats menu built (theme quality N/2): ...`.
- If the menu can't be built (no game font loaded yet) or anything in it throws, it falls back to the **simple window** (logged once; for the rest of the session after an error). `[Window] Style = Simple` always uses the simple window: plain IMGUI, opaque dark, draggable, scales with the screen height (1080p = 1x) times `[Window] Scale`.
- Clicks and the mouse wheel go through the game's EventSystem (one is created only if none exists). If they don't arrive, the menu hit-tests its own buttons and scroll areas. The KOs / Elims / Both / Shading buttons run on mouse press, by the menu's own hit test, not through the EventSystem's click (the matching click is then ignored).

### Tab scoreboard column

A separate **"vs You"** column right of the knockouts column (before Ping). Each player's cell reads **`3 / 1`**: green = times **you KO'd them**, red = times **they KO'd you** (knockouts only; zeros in the normal grey; this match by default, see `[Scoreboard] Range`). Your own row is blank (in debug mode it shows a sample `3 / 1` so the column can be previewed solo).

- The cell is a copy of the row's own knockouts cell (medal hidden), inserted right after it in the row's stats layout group (postfix on `ScoreboardEntry.PopulateWith`, once per pooled row). The stats group is widened by one column and the row's name background shrunk by the same amount, so the other columns move left by one column, Ping stays where it was and nothing overlaps.
- The header: a new cell inserted after the knockouts icon of the header row (found by name, `Knockouts title`, else by position), holding a smaller copy of that icon with a small "vs You" label (styled like the header's "Ping" text) under it. The header row is right-aligned like the rows, so the items left of it move left by one column exactly like the row cells. After the first layout pass, the inserted cell is kept in step with the row cells.
- Text uses no special glyphs (no arrows), only digits, `/` and colour.
- If the scoreboard layout is not what the plugin expects, it logs one warning (`Scoreboard integration disabled for this session: ...`), undoes its changes and the scoreboard is left as is.

## Install (manual)

1. Download **BepInExPack** 5.4.23.x for Super Battle Golf (Thunderstore) and extract it into the game folder, so that `BepInEx\`, `winhttp.dll` and `doorstop_config.ini` sit next to `Super Battle Golf.exe`.
2. Run the game once so BepInEx creates its folders, then close it.
3. Copy `KnockoutStats.dll` to `<game>\BepInEx\plugins\KnockoutStats\`.
4. Launch the game. `<game>\BepInEx\LogOutput.log` should contain `Hooks active: Knockout, SelfKnockout, Elimination, SelfElimination, Scoreboard, CourseStart, CourseEnd, EscPause, EscMenuBack`, `Runner created` and `KnockoutStats 0.5.5 loaded. Stats file: <path>. Toggle window with K.` After the main menu loads: `Toggle key K is not bound to any game action ...` (or a warning if it is). The first time any kill-feed hook fires you also get `First feed event received (<hook> hook).`

Each recorded event is logged at Info level, e.g. `KO: You -> Bob [steam:7656...]`, `Elim: Alice -> You [...]`, `Lobby KO: Alice -> Bob [steam:... -> steam:...]`. Ignored events (teammates, duplicates, driving range) and ignored toggle-key presses (with the reason, e.g. `text chat open`) are logged at Debug level.

## Files

- **Config:** `<game>\BepInEx\config\com.matias.sbg.knockoutstats.cfg`
  - `[General] ToggleKey`: default `K`. A [`UnityEngine.InputSystem.Key`](https://docs.unity3d.com/Packages/com.unity.inputsystem@1.7/api/UnityEngine.InputSystem.Key.html) name (`K`, `F8`, `F9`, ...), or `None` to disable. The game uses the new Input System, so BepInEx's `KeyboardShortcut` (legacy input) is not used.
  - `[General] ToggleKeyMigrated`: internal. Configs from 0.1.x have `ToggleKey = F8` (the old default) saved in them. On the first start of 0.2.0, if `ToggleKey` is `F8` and this is `false`, it is changed to `K` (logged), and this is set to `true`. After that the plugin never changes `ToggleKey` again, so you can set `F8` back if you want it.
  - `[General] FreeCursorWhileOpen`: default `true`.
  - `[General] BlockGameInputWhileOpen`: default `true`. While the menu is open the game is in its pause-menu input mode (`InputMode.Paused`), so the camera doesn't move and clicks don't reach the game. Released when the menu closes (not if the game's own pause menu is open).
  - `[Window] Style`: `Native` (default) or `Simple`. Native = the menu in the game's style; Simple = the plain IMGUI window (also the automatic fallback). Can be changed while the game runs.
  - `[Window] X`, `Y`: simple window position (in unscaled units). Not used by the native menu (it is centred like the scoreboard).
  - `[Window] GridShading`: default `true`. Heatmap shading of the Lobby grid (also switchable in the menu).
  - `[Window] Scale`: default `1.0` (0.5 - 3). Simple window: multiplier on top of the automatic screen-height scaling. Native menu: size multiplier, clamped to 0.5 - 1.5 (it already scales with the screen).
  - `[Scoreboard] Enabled`: default `true`. Adds the "vs You" column to the Tab scoreboard. Read at startup.
  - `[Scoreboard] Range`: `Match` (default), `Session` or `AllTime`: which stats the column shows. Match = the current course (kept on the driving range afterwards until the next course).
  - `[Scoreboard] RangeMigrated`: internal. Configs from before 0.4.0 have `Range = Session` (the old default) saved; on the first start of 0.4.0 that is changed to `Match` once (logged). After that an explicitly chosen `Session` is left alone.
  - `[Storage] SteamCloud`: default `true`. Also keep the stats in Steam Cloud (see "Steam Cloud" below). Read at startup. Always off in debug mode.
  - `[Storage] CloudSyncedHere`: internal, set automatically after the first Steam Cloud sync on this PC. While it is `true`, a missing stats file counts as a reset (see "Steam Cloud").
  - `[Debug] EnableDebugKeys`: default `false`. See "Testing / debug mode".
- **Stats:** `<game>\BepInEx\config\com.matias.sbg.knockoutstats.stats.json` (all-time only)
  - JSON with `SchemaVersion` (3), `Totals`, `Opponents` (your stats per opponent incl. `HolesTogether` / `MatchesTogether`, keyed by `steam:<SteamID64>`, `eos:<EOS product user id>` or `name:<display name>`), `Pairs` (lobby-wide: `Attacker`, `Victim` keys, `Knockouts`, `Eliminations`; events involving you are not in here, they are in `Opponents`), `Names` (last known name per key used in `Pairs`) and `SteamIdByPuid` (aliases used to merge entries, applied to `Opponents` and `Pairs`).
  - **Upgrade from schema 2 (0.2.0-0.4.6):** read as-is, `HolesTogether` / `MatchesTogether` start at 0, re-saved as schema 3 a few seconds later (the old file is backed up first).
  - **Upgrade from 0.1.x (schema 1):** read as-is (nothing is lost), `Pairs` / `Names` start empty and holes / matches together at 0, re-saved as schema 3 a few seconds later (backed up first). Lobby-wide stats only exist from the upgrade on; the Lobby tab's rows/columns for **you** already include your older personal stats.
  - Saved at most every 5 s while something changed, at the end of each hole, and when the game quits. The save writes a temporary file and then replaces the old one.
  - If the file is corrupt or in an unknown format, it is moved to a backup (see below) and a fresh one is started (a warning is logged).
  - `LastSavedUtc` is the save timestamp used to pick the newer of the local and cloud copies.
- **Backups:** before anything other than a normal save overwrites the stats file (the Steam Cloud copy wins, a schema upgrade, an unreadable file), it is copied (an unreadable file is moved) to `<stats file>.<yyyyMMdd-HHmmss>.bak`, e.g. `com.matias.sbg.knockoutstats.stats.json.20261204-182233.bak`. The newest 5 are kept; older ones of this pattern are deleted (other `.bak` files, e.g. from older versions, are left alone). When a deleted stats file replaces the cloud copy (a reset), the old cloud copy is written to a backup with the same naming. Each backup is logged at Info level: `Backed up ... : <path>`. In debug mode the same happens for the debug stats file.

### Steam Cloud

With `[Storage] SteamCloud = true` (default) the stats are also stored through the game's Steam Cloud storage as `KnockoutStats.json.gz` (gzip-compressed compact JSON; the local file stays pretty-printed), next to the game's own cloud files (`Steam\userdata\<your id>\4069520\remote\`). No other cloud file is ever read or written.

- **Startup:** the log shows `Steam Cloud: enabled (waiting for Steam ...)` or `Steam Cloud: disabled (<reason>)`. The game starts Steam itself; once Steam is up, `Steam Cloud: available (quota: N KB free of M KB)` or `Steam Cloud: unavailable (<reason>)` (Steam not running, Steam Cloud off for your account or for the game, ...).
- **Sync once on start:** the local file (as it was loaded) and the cloud copy are compared by `LastSavedUtc`. The newer one wins:
  - Cloud newer: it is used and written to the local file (the old local file is backed up first, see "Backups"). Anything recorded in this launch before Steam came up is added on top.
  - Local newer, or no cloud copy yet: the local stats are uploaded.
  - Neither exists: a fresh start; the first save creates both.
  - **No local file, but this PC has synced before** (`[Storage] CloudSyncedHere = true`): you deleted the stats file to reset them. The cloud copy is saved as a local backup and replaced by the fresh stats. On a PC that never synced (a new PC, or the `.cfg` was deleted too) the cloud copy is restored instead.
  - A cloud copy written by a newer KnockoutStats (higher schema) is left untouched and the cloud is not used in that launch.
- **Saving:** every regular save (at most every 5 s while something changed) also writes the cloud copy, at most once per 5 s; a write held back by that limit is done on quit. Nothing is written to the cloud before the start-up sync.
- **Size guard:** the game's whole cloud quota is 1 MB, shared with its own saves. Our file is never larger than 256 KB, and is never written if that would leave less than 256 KB free for the game. If the stats don't fit, a **trimmed cloud copy** is synced (logged once): lobby pairs between other players go first (smallest, then oldest), then the opponents with the fewest interactions. Totals and aliases are always kept, and the local file stays complete. If not even that fits, nothing is written (logged once).
- **From 0.5.0:** 0.5.0 stored plain `KnockoutStats.json`. It is read once (if there is no `.gz` yet) and deleted after the first successful `.gz` write; only that file of ours is ever deleted.
- **Failures** (Steam not initialised, cloud disabled, low quota, failed write) are logged once; the stats keep being saved locally. Nothing blocks the game. A cloud copy that exists but cannot be read is left untouched and the cloud is not used in that launch.
- **Debug mode never touches the cloud** (the debug stats file stays local).
- **To check it:** after the first save of each launch the log shows `Steam Cloud: saved 'KnockoutStats.json.gz': <n> bytes compressed (<m> bytes of JSON)`, and `KnockoutStats.json.gz` appears in `Steam\userdata\<your id>\4069520\remote\` (Steam uploads it when the game closes, like the game's own saves).

## Testing / debug mode

For checking the bookkeeping and the window in a solo game (no second player needed):

1. Set `[Debug] EnableDebugKeys = true` in the config and start the game. The log shows `DEBUG MODE: using <...>\com.matias.sbg.knockoutstats.stats.debug.json`; the menu footer (or the simple window's title) shows `[DEBUG MODE]`, and your own scoreboard row shows a sample `3 / 1` in the "vs You" column.
2. Hold **Ctrl** and press:

| Keys | Injected event |
|---|---|
| Ctrl+F8 | Lobby knockout: DebugAlice -> DebugBob (neither is you) |
| Ctrl+F9 | Knockout: You -> DebugAlice |
| Ctrl+F10 | Knockout: DebugBob -> You |
| Ctrl+F11 | Elimination (attributed): DebugBob -> You |
| Ctrl+F12 | Self elimination |
| Ctrl+Alt+F7 | 16-player sample lobby: 15 fakes (DebugAlice ... DebugOtto, one with a very long name) + you, a mix of small (0-9) and large (100-9999) KOs/elims, four hot pairs, thousands of holes, and holes / matches together for each. |
| Ctrl+Shift+F7 | Sample lobby with 5 fake players (6 with you) and big numbers (roughly 100-9999 per cell, thousands of holes, 1234 self KOs / 567 self elims), plus Rivals-only opponents DebugCloseCall 103–99, DebugPunchingBag 2468–12, DebugBully 37–1890, DebugMarathon 9876–9512. Your own scoreboard row previews `1234 / 567` in the "vs You" column. Ctrl+F7 switches back to small numbers (the big values already added to Session / All time stay). |
| Ctrl+F7 | Typical sample lobby, cycling **3 → 6 → 8 players** (incl. you) on each press (the size is logged): DebugAlice, DebugBob, ... count as "in the lobby" for the Lobby grid, and a random set of KOs (mostly 0-15 per pair, one or two hot rivalries) and some eliminations is added to Session and All time and replaces This match. "This match" becomes selectable until a real course starts/ends. Press again for new match data. |
| Ctrl+F6 | Screenshot of the game's own frame (game UI and this menu included) to `<game>\BepInEx\KnockoutStats-screens\ss-<yyyyMMdd-HHmmss-fff>.png` (path logged). |

- Fake opponents are keyed `debug:<name>`. They are never really in your lobby: after Ctrl+F7 the sample players are listed in the Lobby grid; without it, debug mode lists every `debug:` player found in the selected range (and "You" even outside a lobby).
- Injected events (Ctrl+F8-F12) also count for This match while a match (or the Ctrl+F7 sample match) is active.
- In debug mode the menu logs, once, which non-interactive graphics it made click-through (`[DEBUG] Stats menu: made N non-interactive graphic(s) click-through ...`), and the first time the Lobby tab is fully shown it logs what the EventSystem hits at the centre of the KOs / Elims / Both / Shading buttons (plus one range button for reference), the click handler of the top hit and which button the fallback click would pick (`[DEBUG] Lobby controls raycast check ...`).
- Also in debug mode: every menu click logs `[DEBUG] Lobby control clicked: <button> (source: onClick|fallback) state before: ..., after: ...` (or `Menu button clicked`; a second report of the same click within 0.25 s logs `ignored`), each lobby rebuild logs `[DEBUG] Rebuilt lobby: mode=..., shading=...`, every menu button logs the pointer events it receives (`[DEBUG] Pointer down/up/click on ...`), a click the EventSystem did not deliver and that hits no button logs `[DEBUG] Pointer release at ...: no menu button there`, and the first click logs the cursor lock state and every pointer device (mouse, pen, touch) with its position (`[DEBUG] Pointer devices on first click ...`). Debug mode also logs where the game sees the mouse (`[DEBUG] Game mouse at ...`, at most twice a second), focus changes of the game window, and every press with the EventSystem hits, the selected object and the lobby control under it (`[DEBUG] Press seen at ...`). Outside debug mode too, more than 2 menu rebuilds in one second are logged (at most every 10 s).
- In debug mode, Ctrl+<toggle key> does not toggle the window (so Ctrl+F8 doesn't, if you set the toggle back to F8).
- In debug mode the first scoreboard refresh logs the row hierarchy (`[DEBUG] Scoreboard row hierarchy ...`: children, components, RectTransform sizes/anchors, layout groups, which child is the knockouts label), and the first frame the scoreboard is visible after that logs every scoreboard label outside the rows with its text and position (`[DEBUG] Scoreboard labels outside rows ...`). Use these to adjust where the "vs You" cell and header go.
- Injected events go through the same recording code as real kill-feed events (after identity resolution): same counters, duplicate filter, 5 s save debounce and window refresh. Each is logged at Info level with a `[DEBUG]` prefix. Pressing the same combo twice within 0.25 s logs `[DEBUG] Ignored duplicate ...` and is not counted.
- The driving-range / "local player known" checks of the real hooks are skipped for injected events, so they work anywhere, including the menu.
- While debug mode is on, **all** stats (real events too) are read from and written to the `.debug.json` file; the normal stats file and Steam Cloud are not touched. Set it back to `false` to return to your real stats. Delete the debug file to start over.

## Limitations

- **Client-side.** Only matches you play in are recorded (lobby-wide stats only cover what happened while you were in the lobby). Nothing is shared with other players.
- **Player identity.** The game's player ids only last for one session. Opponents are keyed by SteamID64, which the game looks up asynchronously through EOS. A lookup can still be pending when an event happens (usually only right after someone joins). The event is then stored under the player's EOS id (or their name if even that isn't known), and the entry is merged into the Steam one once the lookup finishes. Players on non-Steam platforms stay keyed by EOS id. Entries keyed by name are only merged while that player is still in your game.
- **Joining mid-hole** doesn't count that hole as played. Events after you join are still recorded.
- **Game updates** may rename the hooked methods. Any hook that can't be found is skipped with a warning in the log (`Hook disabled: ...`); the other hooks keep working.
- The plugin runs its update loop and window on its own hidden `DontDestroyOnLoad` object, so it keeps working even if the game destroys BepInEx's manager object on a scene load (no need for `HideManagerGameObject`).
- The menu can't be used with a gamepad (mouse + K/Esc only).
- **This match** starts with the course start RPC or when you first enter a course scene. If you leave and rejoin the same course, it starts over.
- **The native look depends on the game's UI hierarchy.** Parts that can't be found are drawn instead (see the `Native stats menu built ...` log line). A game update that changes the scoreboard may change how close the menu looks; `[Window] Style = Simple` is always available.
- **Scoreboard column placement was designed from the free-for-all row layout** (debug dump of 0.2.0); teams mode uses the same logic but is less tested. If it looks wrong, turn on debug mode, open the scoreboard once and send the `[DEBUG] Scoreboard ...` log blocks; or set `[Scoreboard] Enabled = false`.

## Build

Requires the .NET SDK (8.x works) and the game installed (game DLLs are referenced in place, not copied).

```powershell
dotnet build -c Release
```

Output: `bin\Release\netstandard2.1\KnockoutStats.dll`

If the game is not in the default Steam library, pass its folder:

```powershell
dotnet build -c Release -p:GameDir="D:\SteamLibrary\steamapps\common\Super Battle Golf"
```

NuGet packages (BepInEx.Core, HarmonyX, BepInEx.PluginInfoProps, BepInEx.AssemblyPublicizer.MSBuild) come from nuget.org and the BepInEx feed configured in `nuget.config`. Game references used: GameAssembly and SharedAssembly (publicized), Mirror, EOS, com.Epic.OnlineServices, Facepunch.Steamworks.Win64, Newtonsoft.Json, Unity modules (incl. UI), Unity.InputSystem, UnityEngine.UI, Unity.TextMeshPro.

Source layout:

- `src/Plugin.cs` = config and startup; `src/Runner.cs` = the hidden update object (toggle key, debug keys, game-input block while the menu is open, saving on quit); `src/InputGuard.cs` = when the toggle key is ignored (typing) and whether it collides with a game binding.
- `src/KnockoutTracker.cs` = recording, ranges, persistence and backups; `src/SteamCloud.cs` = the Steam Cloud copy; `src/PlayerIdentity.cs` = player keys (Steam / EOS / name) and merging.
- `src/Patches/InfoFeedPatches.cs` = kill-feed hooks; `src/Patches/CoursePatches.cs` = course start/end; `src/Patches/ScoreboardPatches.cs` + `src/ScoreboardColumns.cs` = the "vs You" column; `src/Patches/MenuInputPatches.cs` = Esc handling.
- `src/StatsMenu.cs` picks native vs simple (`src/StatsWindow.cs`, IMGUI); `src/StatsModel.cs` = shared menu state and data shaping (ranges, grid cells, rivals, callouts).
- `src/Ui/` = native menu (`NativeStatsMenu`), asset harvesting (`NativeTheme`), uGUI helpers (`UiKit`), grid cell text colours (`CellInk`).
