# Bonk Book: development notes

Technical reference: how tracking works, every config entry, the data format, the Debug build and how to build. For the player-facing overview see the [README](../README.md).

BepInEx 5 plugin for Super Battle Golf (Unity 6000.3, Mono) that tracks knockouts and eliminations: **yours** per opponent, and **lobby-wide** between any two players. Shown in an in-game menu (**K**) drawn in the game's own style, and as two columns on the game's Tab scoreboard ("Taken" and "vs You"). All-time stats are saved locally and, optionally, in Steam Cloud.

GUID: `com.matugol.sbg.bonkbook`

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
| Holes played | The game calls each hole a "match"; counted once per hole when it reaches tee-off (saved as `HolesPlayed`). |
| Matches played | Courses you played to the end: +1 when a course you were playing ends (`RpcInformEndingCourse`, the same moment as matches together). Leaving a course early doesn't count it. Saved as `MatchesFinished` (since 0.6.1; older data starts at 0). |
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

- **K** opens the stats menu on press; you can change the key in the config (`[General] ToggleKey`). What happens next depends on how long it is held (`Runner.TapSeconds`, 0.25 s):
  - **Tap** (released within 0.25 s): the menu stays open as the full menu (clickable, cursor free, game input paused, see below). **K** again, **Esc** or the red X close it.
  - **Hold** (longer): a **peek**. The menu is shown only while K is held and closes on release. The game keeps its input and cursor (you can move, look and swing); the menu's canvas group has `blocksRaycasts` / `interactable` off and there is no grid hover, so it never catches the mouse. Until K is released the menu is in this peek state either way; a tap switches it to the full menu on release (`StatsMenu.Peeking` / `EndPeek`). During a peek a "Tab" keycap is shown right of the tabs, centred on their visible part (the only way to switch tabs then), and the footer ("K or Esc to close") is hidden, since releasing K closes it. Both follow `NativeStatsMenu.SetInteractive`.
  - **Tab** while the menu is shown (peek or full) switches between Lobby and Rivals, like clicking the other tab (`StatsMenu.NextTab`). Ignored while you are typing (same check as K, so it never fires while the search box has focus). The game's own Tab scoreboard stays closed meanwhile: the game opens it from `PlayerInput` (the `Ingame/ShowScoreboard` action, bound only to Tab, `started` -> `Scoreboard.Show()`); a prefix on `Scoreboard.Show()` skips it while the menu is shown (hook `TabScoreboard`; if the method is not found it logs a warning and Tab may open the scoreboard too). With the full menu the `Ingame` map is off anyway; during a peek it is live. The end-of-match scoreboard (`CourseManager.ForceDisplayScoreboard`) does not go through `Show()` and is not affected.
  - Esc while the menu is open only closes the menu: the game's pause menu does not open and an open game menu does not go back (prefixes on `PauseMenu.Pause()` and `MenuNavigation.SendExitEvent()`, which is where the game handles Esc / gamepad B).
  - The key is ignored while you are typing: game text chat open (`TextChatUi.IsOpen` / the game's `TextChat` input mode), dev console open, a uGUI text field selected (TMP or legacy `InputField`, e.g. lobby name / player report), an IMGUI text field focused (`GUIUtility.keyboardControl`), or while you are rebinding a key in the game's controls menu.
- Layout (like the Tab scoreboard): on the left a "Your Score"-style panel with your totals (KOs dealt as the big number, then KOs received, knockout ratio, eliminations dealt/received, self KOs / self elims, holes played, matches played; matches played is hidden for *This match*, where it could only be 0 or 1) and the range they are for; on the right a big panel with two coloured tabs, **Lobby** and **Rivals**. Both tabs share one control row at the top of the panel: the tab's own controls on the left, the **range switch** *This match | This session | All time* on the right. Each tab has its own range; the left panel (and its caption, e.g. "dealt, all time") follows the active tab's range. "This match" is greyed out when no course is being played.
  - Default range on each open: Lobby = *This match* in a match, else *This session*; Rivals = *All time*. Once you pick one on a tab it is kept for that tab for the rest of the launch (not saved); switching tabs restores each tab's own pick. On any tab a picked *This match* shows *This session* while no match is active.
  - Default tab: Lobby on the first open after each game launch, then the last tab used.
- **Lobby tab**: a grid of the players currently in your lobby, rows = attacker, columns = victim (avatar + full name, shrunk to fit; the grid's corner is split by a thin diagonal line, with "victim" above it by the column names and "attacker" below it by the row names), for the selected range. Your row is highlighted. The grid is centred horizontally and top-aligned: its header sits the same margin below the control row as the Rivals cards, at the same height for every lobby size, and any spare space collects at the bottom (the panel itself is the same size as on Rivals). Every lobby uses the same maximum size, rows 75 px and cells 145 px at 1080p (`GridRowMax` / `GridCellMax` in `NativeStatsMenu`; fonts and avatars scaled to match), which up to 6 players get in full. Player names and avatars in the row and column headers scale with the cells. At the maximum size the names are about the size of the cell numbers (`GridNameToNumber`, 0.9). Names only shrink when they don't fit their column, and the grid does not get bigger. The totals count as one more row and column. Larger lobbies shrink rows, cells, the name column and fonts as needed, so up to 16 players (plus the totals) fit without scrolling; rows only scroll from 17 players.
  - **Totals**: a *Total* column on the right (each attacker's sum over all victims in this lobby) and a *Total* row at the bottom (each victim's sum over all attackers), separated from the grid by two thin divider lines that form one corner around the grid body: the vertical line runs from the top of the header down to the horizontal one, and the horizontal line runs flush under the last player row from the rows' left edge to the vertical one. The Total row has its own tint: the faint row stripe made a bit stronger and warmer, so it never matches the player row above it. Its text colour is still picked for contrast. The corner cell is blank. Totals follow the cell switch (*KOs / Elims* shows `42 / 9`), are bold, never shaded, and use the same padding and shrink-to-fit as the other cells.
  - The Total column is as wide as a player column unless its widest total would shrink to a smaller font than the player cells (measured against the player cell at the 90th percentile of text width). Then it takes width from the player columns until both fonts match, at most double width; the grid keeps its size. This only happens in large lobbies with big numbers; small lobbies are unchanged.
  - Control row, left: cell content switch *KOs | Elims | KOs / Elims* (the last shows `k / e`; default *KOs*, saved as `[Window] CellMode`), then the *Shading* button.
  - **Heatmap**: cells are shaded by their value, relative to the biggest cell in the grid (cream → orange → deep red; 0 = no fill). Cell text colour is picked from the colour actually behind it (WCAG contrast at least 4.5:1: dark text on light shades, white on dark ones); zeros and the ` / ` are the same ink blended towards the background, kept at least 3.5:1. *Shading: On/Off* button, saved as `[Window] GridShading`. Diagonal cells (a player vs. themselves) are neutral and striped.
  - Hovering a cell highlights it, its mirror cell (the same two players the other way round), its row's and column's total cells and the row/column headers. Hovering a total highlights it and its row or column header.
  - **Abbreviated values**: from 1,000 upward, grid cells and totals show values abbreviated, keeping the spaces around `/`. Examples: 9641 = `9.6k`, 12673 = `12.7k`, 123456 = `123k`, 1234567 = `1.2M`. Hovering such a cell or total shows a small dark tooltip above it with the exact values, e.g. `9,641 / 168` in *KOs / Elims* (only the shown value in *KOs* / *Elims*). Cells without an abbreviated value show no tooltip. The Rivals table, the cards and the side panel always show full numbers.
  - Not in a lobby: "Not in a lobby — see Rivals for your record against everyone".
- **Rivals tab**: everyone you have played with in the selected range: avatar (see below), name, *You KO'd · KO'd you · Net (+/-, green/red) · You elim'd · Elim'd you · Holes · Matches* (holes / courses that ended with both of you in the lobby; players you only played with, without any KO or elimination, are listed too). Sorted by total interactions; click a column header to sort by it (again to reverse). Control row, left: a search box that filters by name (while it has focus, K types instead of closing the menu), with the player count next to it ("N players", or "N of M players" while searching).
  - Three cards under the control row: **Nemesis** (most KOs on you), **Favourite victim** (most KOs by you), **Closest rivalry** (highest score = balance × volume, balance = min/max of the two KO counts, volume = total / (total + 10): 103–99 ≈ 0.92 beats 7–8 ≈ 0.53, 5–5 = 0.50 and 1–2 ≈ 0.06; ties go to the larger total; needs at least 3 KOs between you and at least one each way). A card is hidden when nothing qualifies.
  - Each card shows its title, then one line with the avatar, the player and, on the right, a big knockout tally *YOU–THEM* (your KOs on them in green, theirs on you in red; both colours adjusted to read on the card). Nemesis shows their number larger, Favourite victim yours, Closest rivalry both the same size. Both numbers and the dash are centred on one line through the middle of the big digits (from the font's glyph metrics, not the baseline), and that line is also the centre of the avatar and of the name's cap height.
  - Avatars (rows and cards): the player's lobby icon if they are in your lobby, else their Steam avatar if their key has a SteamID64 (`steam:` keys, or `eos:` keys with a known Steam alias), else the game's default face. Steam avatars are loaded the way the game's lobby browser loads friends' icons (`PlayerIconManager.AllocateIcon` + `GetPlatformPlayerIcon`, medium size): the sprite shows the default face until Steam delivers the picture, which is then copied into it, so rows already on screen update by themselves. One sprite per SteamID for the game session, only for rows actually built (`src/SteamAvatars.cs`); nothing is saved. Without Steam (EOS / offline) everyone not in the lobby keeps the default face.
  - Large numbers (3-4 digits) shrink to fit everywhere: grid cells (abbreviated from 1,000, see above; text keeps 6 px padding inside each cell and shrinks its font down to 8 pt instead), card tallies, the side panel, the Rivals columns and the scoreboard's "vs You" column (which only auto-sizes for values of 100+, so normal values look exactly as before).
- **Resetting all-time stats:** there is no button for it. Close the game and delete `stats.json` in the stats folder (see "Files"). With Steam Cloud on, the cloud copy follows: on the next start the old cloud copy is kept as a local backup and replaced by the fresh stats (see "Steam Cloud"). Keep the `cloud-synced` file next to it: it remembers that this PC has synced, which is what tells a deliberate delete apart from a new PC.
- While the full menu is open (not during a peek), the mouse cursor is unlocked and the game is put in the same input state as its own pause menu (no camera, movement or swings; voice chat keeps working). Both are restored when the menu closes, however it closes (K, Esc, X, scene change, match end).
- Content is rebuilt only when the stats change, you switch tab/range/sort/cells, type in the search box, a match starts/ends, or the lobby's players change (checked once per second while open).

### How the menu gets the game's look

The menu is a uGUI canvas (Screen Space Overlay, sorting order 30000, 1920x1080 reference, match 0.5) on the plugin's own `DontDestroyOnLoad` object. It opens/closes with a short fade + scale. Its look is taken from the game at runtime, the first time you open it (and once more after the scoreboard has loaded, if it wasn't loaded yet):

- **Tab scoreboard** (`Scoreboard` singleton, or any loaded instance via `Resources.FindObjectsOfTypeAll`): the cream panel sprite, row colours (alternating + your yellow), fonts/colours/sizes of its labels, and copies of its "Your Score" side panel, a striped stat label pill ("Best Hole Score" style) and the round player avatar of a row. The side panel's avatar is re-checked every second on both tabs (large icon, else medium, else your lobby icon), so it never stays on the game's placeholder face.
- **Match setup tabs** (`MenuTabs`, any loaded instance, match setup preferred): copies of the coloured tab buttons; selected tab = same indicator, text colour and tilt as the game. As in the game's Match Setup menu, each tab shows a strip 0.20 x its width tall above the panel (label centred in it) and the rest is hidden behind the panel.
- A small **close button** from the game (a `Button` named "...close...", red X) if one is loaded.
- Without the scoreboard (e.g. at the main menu before you've been in a lobby): the most used game font plus drawn rounded panels/pills in the same colours. Once you've been in a lobby, the copied parts stay available back in the main menu.
- Copies are made under an inactive parent and stripped of every game script (localization, sounds, controller navigation...) before use, so they never run game logic.
- The log shows what was used: `Stats menu built (theme quality N/2): ...`.
- If the game's UI font is not loaded yet, K does nothing and logs `Stats menu: the game's UI font is not loaded yet; try again in a moment.`; the next press tries again. If anything in the menu throws, the error is logged once and the menu stays off for the rest of the session (stats keep being recorded, the scoreboard columns keep working).
- Clicks and the mouse wheel go through the game's EventSystem (one is created only if none exists). Grid hover is hit-tested against the physical mouse: the game also has a virtual mouse for controllers, whose position sits at the screen centre.

### Tab scoreboard columns

Two columns right of the game's knockouts column, before Ping: **Taken**, then **vs You**. Taken sits next to the game's knockouts (dealt) so the two read as a pair; vs You, the only column about you, comes last.

**Teams mode**: the game's Teams scoreboard shows only score and ping in each row (its wins, finishes, strokes and knockouts cells are there but hidden) and has no column headers. The added cells follow the game's knockouts cell, so in Teams mode they are hidden too and the rows keep the game's own width and backgrounds. (Before 0.9.1 they were shown there: unlabelled numbers that squeezed the names and cut off the row highlight.)

**Taken**: how often each player was knocked out this match (the tracker's This match: the current course, the same scope as the game's knockouts column), counted like that column: knockouts only (no eliminations), no teammate knockouts, and no self knockouts (the game's column only counts knockouts credited to a player, so a self knockout is in nobody's count). Every row has a real number, yours included (your *KOs received* for this match). Plain numbers in the game's style. Other players' counts are your knockouts on them plus the lobby-wide ones between the others. `[Scoreboard] Range` does not apply to it. **L medal**: the row(s) with the most Taken get a medal in the Taken cell, like the game's own medals for the leader of each column: every tied row, and none while the most is 0. Only rows the game shows count (`ScoreboardEntry` active, player set); it is re-checked every frame while the scoreboard is open, since the game pools and (de)activates rows after `PopulateWith`. The medal is the Taken cell's own copy of the game's knockouts medal (`ScoreboardEntry.knockoutMedal`, which the other added cells keep hidden), so it sits and lays out exactly like the game's. It shows `assets/taken-leader.png` (embedded): the game's silver medal sprite (`ICN_Scoreboard_Medal_Silver`, 24x28) with the ribbon recoloured red and a dark grey L on the face, made into a sprite with the game medal's pivot, pixels per unit and filter mode. If it can't be loaded the Taken column has no medal. The game keeps its own per-player count (`PlayerState.courseKnockedOut`, used for the "Knockout Ratio" in the side panel), but that one includes teammate knockouts, so it is not used.

**vs You**: each player's cell reads **`3 / 1`**: green = times **you KO'd them**, red = times **they KO'd you** (knockouts only; zeros in the normal grey; this match by default, see `[Scoreboard] Range`). Your own row shows a dim `-`, like the game's own empty stats (in the Debug build with the debug keys on it shows a sample `3 / 1` instead, so the column can be previewed solo; not in the showcase screenshots).

- Each cell is a copy of the row's own knockouts cell (medal hidden), inserted after it in the row's stats layout group (postfix on `ScoreboardEntry.PopulateWith`, once per pooled row). The stats group is widened by one column per added column and the row's name background shrunk by the same amount, so the other columns move left by two columns, Ping stays where it was and nothing overlaps. If a row already has our cells (e.g. left over from an earlier pass), they are reused and their widening is still recorded, so turning the integration off undoes all of it.
- The header: one new cell per column inserted after the knockouts icon of the header row (found by name, `Knockouts title`, else by position), each holding a copy of that icon. Taken shows only an icon, like the game's own stat headers: our own dizzy stars (`assets/taken.png`, embedded in the DLL with mipmaps; the glove if it can't be loaded) at the glove's size, moved to the glove's height after the first layout pass. vs You has a smaller copy of the glove with a small label ("vs You", styled like the header's "Ping" text) under it. After the first layout pass the label is lowered towards the baseline of the "Ping" text (clear of the icon, at most a quarter of the header height); only half of that lowering is applied (`HeaderLabelLowering` in `ScoreboardColumns`). The header row is right-aligned like the rows, so the items left of it move left exactly like the row cells. After the first layout pass, the inserted cells are kept in step with the row cells.
- Text uses no special glyphs (no arrows), only digits, `/` and colour.
- If the scoreboard layout is not what the plugin expects, it logs one warning (`Scoreboard integration disabled for this session: ...`), undoes its changes and the scoreboard is left as is.

## Install (manual)

1. Download **BepInExPack** 5.4.23.x for Super Battle Golf (Thunderstore) and extract it into the game folder, so that `BepInEx\`, `winhttp.dll` and `doorstop_config.ini` sit next to `Super Battle Golf.exe`.
2. Run the game once so BepInEx creates its folders, then close it.
3. Create the folder `<game>\BepInEx\plugins\BonkBook\` and copy `BonkBook.dll` into it, so the plugin is `<game>\BepInEx\plugins\BonkBook\BonkBook.dll`.
4. Launch the game. `<game>\BepInEx\LogOutput.log` should contain `Hooks active: Knockout, SelfKnockout, Elimination, SelfElimination, Scoreboard, CourseStart, CourseEnd, EscPause, EscMenuBack, TabScoreboard` and `Bonk Book 0.8.6 loaded. Stats file: <path>. Toggle window with K.`

Each recorded event is logged at Debug level (the lines include other players' Steam IDs), e.g. `KO: You -> Bob [steam:7656...]`, `Elim: Alice -> You [...]`, `Lobby KO: Alice -> Bob [steam:... -> steam:...]`. Ignored events (teammates, duplicates, driving range) and ignored toggle-key presses (with the reason, e.g. `text chat open`) are logged at Debug level.

## Files

- **Config:** `<game>\BepInEx\config\com.matugol.sbg.bonkbook.cfg`
  - `[General] ToggleKey`: default `K`. A [`UnityEngine.InputSystem.Key`](https://docs.unity3d.com/Packages/com.unity.inputsystem@1.7/api/UnityEngine.InputSystem.Key.html) name (`K`, `F8`, `F9`, ...), or `None` to disable. The game uses the new Input System, so BepInEx's `KeyboardShortcut` (legacy input) is not used.
  - `[Window] GridShading`: default `true`. Heatmap shading of the Lobby grid (also switchable in the menu).
  - `[Window] CellMode`: default `Knockouts`. What each Lobby grid cell shows: `Knockouts`, `Eliminations` or `Both` (`k / e`); the same as the menu's *KOs | Elims | KOs / Elims* switch, which updates it.
  - `[Scoreboard] Enabled`: default `true`. Adds the "Taken" and "vs You" columns to the Tab scoreboard. Read at startup.
  - `[Scoreboard] Range`: `Match` (default), `Session` or `AllTime`: which stats the "vs You" column shows ("Taken" is always this match). Match = the current course (kept on the driving range afterwards until the next course). Can be changed while the game runs.
  - `[Storage] SteamCloud`: default `true`. Also keep the stats in Steam Cloud (see "Steam Cloud" below). Read at startup. Off while the Debug build's debug keys are on.
  - `[Debug] EnableDebugKeys`, `AutoScreenshots`, `AutoScreenshotsQuit`: only registered by the Debug build, see "Debug build".
  - While the menu is open the mouse cursor is always unlocked and the game is in its pause-menu input mode (`InputMode.Paused`), so the camera doesn't move and clicks don't reach the game; both are released when the menu closes (the input mode not if the game's own pause menu is open).
  - Entries of older versions (`[General] ToggleKeyMigrated`, `FreeCursorWhileOpen`, `BlockGameInputWhileOpen`, `[Window] X`, `Y`, `Style`, `Scale`, `[Scoreboard] RangeMigrated`, `[Storage] CloudSyncedHere`) are no longer used; BepInEx keeps them in the file, you can delete them.
- **Stats folder:** `Path.Combine(Application.persistentDataPath, "BonkBook")`, i.e. `%USERPROFILE%\AppData\LocalLow\Brimstone\Super Battle Golf\BonkBook\` (`KnockoutTracker.DataDir`), next to the game's own `Config.json`. Not `BepInEx\config`: mod managers (Gale, r2modman) treat that folder as config, include it in shared profile exports and wipe it with "reset config". All mod-manager profiles share this folder (the `.cfg` stays per profile). Created on load.
- **Stats:** `<stats folder>\stats.json` (all-time only)
  - JSON with `SchemaVersion` (3), `Totals` (incl. `HolesPlayed` and `MatchesFinished`), `Opponents` (your stats per opponent incl. `HolesTogether` / `MatchesTogether`, keyed by `steam:<SteamID64>`, `eos:<EOS product user id>` or `name:<display name>`), `Pairs` (lobby-wide: `Attacker`, `Victim` keys, `Knockouts`, `Eliminations`; events involving you are not in here, they are in `Opponents`), `Names` (last known name per key used in `Pairs`), `SteamIdByPuid` (aliases used to merge entries, applied to `Opponents` and `Pairs`) and, only on a copy restored from a trimmed Steam Cloud copy, `"Trimmed": true`.
  - Files from older schemas load as they are (every later field is additive and starts empty). Before 0.6.0 the holes counter was saved as `MatchesPlayed`; such a file still loads, that one count starts again at 0 (and it is not read as matches played, which is why that counter is called `MatchesFinished`).
  - Saved at most every 5 s while something changed, at the end of each hole, and when the game quits. The save writes a temporary file and then replaces the old one.
  - If the file is corrupt or in an unknown format, it is moved to a backup (see below) and a fresh one is started (a warning is logged).
  - `LastSavedUtc` is the save timestamp used to pick the newer of the local and cloud copies.
- **Moving from older versions** (before 0.8.5 the stats were in `<game>\BepInEx\config\com.matugol.sbg.bonkbook.stats.json`, the Debug build's in `...stats.debug.json` next to it), once, on load:
  - If the new file doesn't exist but the old one does, the old file is moved to the stats folder together with its timestamped backups (`<old file>.<yyyyMMdd-HHmmss>[-n].bak`, renamed to the new file name). Logged at Info level: `Moved the stats file and N backups from '...' to '...'`.
  - If both exist, the new one is used and the old one is left as it is (logged at Info level on each start).
  - `[Storage] CloudSyncedHere = true` in the plugin's `.cfg` (the old place of the synced-before flag) creates the `cloud-synced` marker if it doesn't exist yet (logged). The key is no longer bound; BepInEx keeps the old line.
- **Backups:** before anything other than a normal save overwrites the stats file (the Steam Cloud copy wins, an unreadable file), it is copied (an unreadable file is moved) to `<stats file>.<yyyyMMdd-HHmmss>.bak` in the same folder, e.g. `stats.json.20261204-182233.bak`. The newest 5 are kept; older ones of this pattern are deleted (other `.bak` files, e.g. from older versions, are left alone). When the local stats replace the cloud copy after a reset or because the cloud copy was trimmed (see "Steam Cloud"), the old cloud copy is written to a backup with the same naming. Each backup is logged at Info level: `Backed up ... : <path>`. With the Debug build's debug keys on, the same happens for the debug stats file.

### Steam Cloud

With `[Storage] SteamCloud = true` (default) the stats are also stored through the game's Steam Cloud storage as `BonkBook.json.gz` (gzip-compressed compact JSON; the local file stays pretty-printed), next to the game's own cloud files (`Steam\userdata\<your id>\4069520\remote\`). No other cloud file is ever read or written.

- **Startup:** the log shows `Steam Cloud: enabled (waiting for Steam ...)` or `Steam Cloud: disabled (<reason>)`. The game starts Steam itself; once Steam is up, `Steam Cloud: available (quota: N KB free of M KB)` or `Steam Cloud: unavailable (<reason>)` (Steam not running, Steam Cloud off for your account or for the game, ...).
- **Sync once on start:** the local file (as it was loaded) and the cloud copy are compared by `LastSavedUtc`. The newer one wins:
  - Cloud newer: it is used and written to the local file (the old local file is backed up first, see "Backups"). Anything recorded in this launch before Steam came up is added on top.
  - Cloud newer but **trimmed** (see "Size guard"; marked `"Trimmed": true`) while the local file is complete: the complete local stats win and are uploaded; the cloud copy is kept as a local backup (logged as a warning). A trimmed copy is only ever restored onto a PC without a stats file, and the stats restored that way stay marked as trimmed.
  - Local newer, or no cloud copy yet: the local stats are uploaded.
  - Neither exists: a fresh start; the first save creates both.
  - **No local file, but this PC has synced before** (the empty marker file `cloud-synced` exists in the stats folder; created after the first sync on this PC, `KnockoutTracker.SyncedMarkerPath`): you deleted the stats file to reset them. The cloud copy is saved as a local backup and replaced by the fresh stats. On a PC that never synced (a new PC, or the marker was deleted too) the cloud copy is restored instead. The marker sits next to the stats, not in the per-profile `.cfg`, because all mod-manager profiles share the stats: with a per-profile flag, deleting `stats.json` while on another profile would restore the cloud copy instead of resetting.
  - A cloud copy written by a newer Bonk Book (higher schema) is left untouched and the cloud is not used in that launch.
- **Saving:** every regular save (at most every 5 s while something changed) also writes the cloud copy, at most once per 5 s; a write held back by that limit is done on quit. Nothing is written to the cloud before the start-up sync.
- **Size guard:** the game's whole cloud quota is 1 MB, shared with its own saves. Our file is never larger than 256 KB, and is never written if that would leave less than 256 KB free for the game. If the stats don't fit, a **trimmed cloud copy** (`"Trimmed": true`) is synced (logged once): lobby pairs between other players go first (smallest, then oldest), then the opponents with the fewest interactions. Totals and aliases are always kept, and the local file stays complete. If not even that fits, nothing is written (logged once).
- **Failures** (Steam not initialised, cloud disabled, low quota, failed write) are logged once; the stats keep being saved locally. Nothing blocks the game. A cloud copy that exists but cannot be read is left untouched and the cloud is not used in that launch.
- **The Debug build with the debug keys on never touches the cloud** (the debug stats file stays local).
- **To check it:** after the first save of each launch the log shows `Steam Cloud: saved 'BonkBook.json.gz': <n> bytes compressed (<m> bytes of JSON)`, and `BonkBook.json.gz` appears in `Steam\userdata\<your id>\4069520\remote\` (Steam uploads it when the game closes, like the game's own saves).

## Debug build

The release DLL contains no debug code. For checking the bookkeeping and the menu in a solo game (no second player needed), build the Debug configuration, same game references and `GameDir` as the release build:

```powershell
dotnet build -c Debug
```

Output: `bin\Debug\netstandard2.1\BonkBook.dll` (install it instead of the release DLL). All debug-only code lives in `src/DebugTools.cs` (inside `#if DEBUG`).

1. The Debug build adds `[Debug] EnableDebugKeys` (default `false`) to the config. Set it to `true` and start the game. The log shows `DEBUG KEYS ON: using <stats folder>\stats.debug.json`; the menu footer shows `[DEBUG MODE]`, and your own scoreboard row shows a sample `3 / 1` in the "vs You" column.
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
| Ctrl+F6 | Screenshot of the game's own frame (game UI and this menu included) to `<game>\BepInEx\BonkBook-screens\ss-<yyyyMMdd-HHmmss-fff>.png` (path logged). |

- Fake opponents are keyed `debug:<name>`. They are never really in your lobby: after Ctrl+F7 the sample players are listed in the Lobby grid; without it, every `debug:` player found in the selected range is listed (and "You" even outside a lobby).
- Injected events (Ctrl+F8-F12) also count for This match while a match (or the Ctrl+F7 sample match) is active.
- Ctrl+<toggle key> does not toggle the window while the debug keys are on (so Ctrl+F8 doesn't, if you set the toggle to F8).
- The first scoreboard refresh logs the row hierarchy (`[DEBUG] Scoreboard row hierarchy ...`: children, components, RectTransform sizes/anchors, layout groups, which child is the knockouts label), and once the header has been handled it logs every scoreboard label outside the rows with its text and position (`[DEBUG] Scoreboard labels outside rows ...`). Use these to adjust where the added cells and headers go.
- Injected events go through the same recording code as real kill-feed events (after identity resolution): same counters, duplicate filter, 5 s save debounce and menu refresh. Each key press is logged at Info level (`[DEBUG] Injecting ...`); the recorded event itself is logged at Debug level like a real one, and so is a duplicate (the same combo twice within 0.25 s is not counted).
- The driving-range / "local player known" checks of the real hooks are skipped for injected events, so they work anywhere, including the main menu.
- While the debug keys are on, **all** stats (real events too) are read from and written to the `.debug.json` file; the normal stats file and Steam Cloud are not touched. Set it back to `false` to return to your real stats. Delete the debug file to start over.

### Auto screenshots (no input needed)

For checking the menu while someone else uses the PC: the Debug build captures the menu by itself, without any mouse or keyboard input.

- `[Debug] AutoScreenshots` (default `false`): set it to `true` and start the game. This turns on debug mode like `EnableDebugKeys` (debug stats file, hotkeys), so your real stats are never touched.
  1. It sets `Application.runInBackground = true`, so the game keeps rendering while it is unfocused or behind other windows. Don't minimise it.
     - **Muted** for the whole run: the game plays its sound through FMOD, so the FMOD master bus is muted (`FMODUnity.RuntimeManager.MuteAllEvents`; the game only sets bus volumes, never the mute), plus `AudioListener.volume = 0` for any Unity audio (it reads back 1: Unity's own audio seems to be off in this game, so the FMOD mute is what silences it). Re-asserted every frame. `done.txt` has a `sound:` line with the mute as FMOD reports it. The game's saved volume settings are not touched; without `AutoScreenshotsQuit` the sound comes back at the end.
     - The window is sent behind all other windows as soon as it is up (see below; it doesn't exist yet when the plugin loads). If the launcher passed `-bonkbook-return-focus <hwnd>` (the window that had the focus before the launch), the focus is handed back to it (`SetForegroundWindow`, allowed because the game is the foreground process at that moment), so your keystrokes don't go to the game. When the game is started from a window that isn't in front (e.g. a background script), Windows doesn't give it the focus at all, so this never fires; in the test runs the focus stayed with the user's window throughout.
     - From startup it keeps the game in a **1920x1080 window** (`FullScreenMode.Windowed`), so the captures are 1920x1080. A moment after startup the game applies its own saved display settings (`GameSettings.GraphicsSettings.Apply`, e.g. fullscreen 4K); a hook undoes that in the same frame, and the window is also re-checked every frame.
     - Once the window is in effect, it is sent **behind all other windows without activating it** (Win32 `SetWindowPos(HWND_BOTTOM, SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE)`), and again after every display change. It is never minimised.
  2. It waits until the main menu (or a lobby) is up, plus 5 s. No lobby is needed: the sample players and "You" are listed in the Lobby grid at the main menu too.
  3. It opens the menu, retrying for up to 60 s until the game's UI font is loaded.
  4. For each sample (3, 6, 8 and 16 players, then the big-numbers sample with 6 players), it fills the sample (as Ctrl+F7 / Ctrl+Alt+F7 / Ctrl+Shift+F7 would). Then it captures the Lobby tab (cells *KOs / Elims*, shading on) and the Rivals tab, both on *This match*, which is exactly the sample.
  5. For the 6-player sample it also captures the Lobby tab in *KOs* mode and with shading off.
  6. A peek check (`PeekCheck`, also in the showcase run): it opens the menu as a peek with the K key "held" (`Runner.DebugHold`), checks it is not clickable and the game input is not paused, captures `peek.png`, switches tabs (`NextTab`), captures `peek-tab.png`, calls `Scoreboard.Show()` (in a lobby) and checks the scoreboard stayed closed, then "releases" K and checks the menu closed. Then a tap: it checks the menu stays open as the full menu with the game input paused. Each check is a `peek check: ...: ok/FAILED` line in `done.txt` and the log; a failure counts as a failed step.
  7. If it runs in a lobby, it then shows the game's Tab scoreboard (`Scoreboard.Show()`), captures it and hides it again. At the main menu there is no scoreboard, so this step is skipped.
- Files go to `<game>\BepInEx\BonkBook-screens\auto-<yyyyMMdd-HHmmss>\`:
  - `lobby-3-both.png`, `lobby-6-both.png`, `lobby-6-kos.png`, `lobby-6-both-noshading.png`, `lobby-8-both.png`, `lobby-16-both.png`, `lobby-big-both.png`, `lobby-big-hover.png` (a simulated mouse hover over an abbreviated player cell, so the exact-value tooltip shows)
  - `rivals-3.png`, `rivals-6.png`, `rivals-8.png`, `rivals-16.png`, `rivals-big.png`
  - `peek.png` (the peek, with the Tab keycap and no footer) and `peek-tab.png` (the same after Tab)
  - `scoreboard.png` (only in a lobby)
  - `done.txt`, written last and also after a failure. Its first line is `OK`, `DONE WITH ERRORS` or `FAILED` with the reason. It then lists the scenes, the screen size, the menu's theme completeness and each capture.
  - The menu is then closed, and the cell mode, tab and shading setting go back to what they were (the run never changes `[Window] CellMode`).
- **Your display settings are not changed.**
  - At the end, the display goes back to what the game's own settings applied at startup (for example borderless fullscreen 3840x2160). The window is kept at the back while it switches. With `AutoScreenshotsQuit` this is skipped (it would only flash a fullscreen window right before the game closes); the saved prefs below are still put back.
  - Unity's saved screen prefs are then put back to their values at startup and saved. These are the `Screenmanager ...` values in `HKCU\Software\Brimstone\Super Battle Golf`: fullscreen mode, resolution, window size and position, and monitor. This is done again when the game quits.
  - The game's own settings file (`%USERPROFILE%\AppData\LocalLow\Brimstone\Super Battle Golf\Config.json`, written only from its settings menu) is never touched.
  - `done.txt` lists the display at startup, the game's applied settings, the window requests and whether the prefs had to be put back.
- `[Debug] AutoScreenshotsQuit` (default `false`): quit the game (`Application.Quit`) when the run is done.
- **Running it hands-free** (someone else is using the PC): `toolsun-quiet.ps1` (add `-Showcase` for the README shots) does all of this and puts everything back afterwards (it stops if `BepInEx\BonkBook-screens` already exists in the game folder, since that folder is moved away at the end). By hand: copy the Debug DLL to `<game>\BepInEx\plugins\BonkBook\`, set `[Debug] AutoScreenshots` and `AutoScreenshotsQuit` (and `AutoScreenshotsShowcase` if wanted) to `true`, then start the exe directly, never through Steam (`steam://rungameid/...` uses the Steam launch options, which may point doorstop at a mod manager profile instead of the game folder's BepInEx):

  ```powershell
  $game = 'C:\Program Files (x86)\Steam\steamapps\common\Super Battle Golf'
  $key = 'HKCU:\Software\Brimstone\Super Battle Golf'
  # Back up Unity's saved screen settings (the plugin puts them back too; this is the safety net).
  $saved = (Get-ItemProperty $key).PSObject.Properties | Where-Object Name -match '^(Screenmanager|UnitySelectMonitor)'
  Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();'
  $focus = [W.U]::GetForegroundWindow().ToInt64()
  Start-Process "$game\Super Battle Golf.exe" -WorkingDirectory $game -ArgumentList '-screen-fullscreen', '0', '-popupwindow',
      '-screen-width', '1920', '-screen-height', '1080', '-bonkbook-return-focus', $focus,
      '--doorstop-enabled', 'true', '--doorstop-target-assembly', "`"$game\BepInEx\core\BepInEx.Preloader.dll`""
  # ... wait for done.txt in <game>\BepInEx\BonkBook-screens\auto-*\ and for the game to quit, then:
  foreach ($p in $saved) { Set-ItemProperty $key $p.Name $p.Value -Type DWord }
  ```

  The Unity arguments start it as a borderless 1920x1080 window instead of the saved fullscreen mode, so the screen never changes mode (`done.txt`: `window requests 0`). Unity saves that window mode to its prefs when the game quits; the plugin puts the startup values back (`done.txt`: `Unity screen prefs had changed ...; put back`), and in the test runs the launcher's backup found nothing left to restore. The game's own `Config.json` is not touched. `BepInEx\LogOutput.log` in the game folder should be rewritten within a minute with `Bonk Book <version> loaded`; if not, the game was started with another BepInEx. Afterwards set the `[Debug]` entries back to `false` (or remove the test `.cfg` and plugin folder).
- `[Debug] AutoScreenshotsShowcase` (default `false`): with `AutoScreenshots`, capture the README screenshots (`docs/screenshots/`) instead of the samples above:
  - It hosts an offline lobby from the main menu (`BNetworkManager.SetTransport(TransportType.Kcp)` + `StartHost()`, as the game's "Play offline" does: no Steam or EOS lobby, nobody can find or join it) and waits on the driving range until the player has spawned.
  - It hides the game's HUD, power bar, name tags and button prompts (`GameManager.HideUiGroup`, `HudManager.Hide`; shown again at the end).
  - Players are named after Deadlock heroes. Their avatars are loaded from `<game>\BepInEx\BonkBook-screens\avatars\<Name>.png`; without a file the default avatar is used. The launcher copies them there from `tools\showcase-avatars\` (git-ignored: they are Valve's art and the repo is public, so keep your own copy; 128x128 PNGs named after the heroes, e.g. `Lady Geist.png`) and removes them again after the run; with `-Showcase` it stops if that folder is empty. Earlier opponents (not in the lobby) get theirs on the Rivals tab where a Steam avatar would go (`SteamAvatars.DebugAvatar`). An offline lobby has no platform icons, so your player's own icons are filled with your Steam avatar, as the game does online.
  - The stats are fixed (`InjectShowcase` in `DebugTools.cs`): a 6-player and a 4-player lobby plus a few earlier opponents. All time is replaced in the debug stats file. Run it on a fresh launch: Session must start empty.
  - Captures: `lobby-6-alltime-both.png`, `lobby-6-session-kos.png`, `lobby-6-match-both.png`, `lobby-6-match-elims.png`, `rivals-alltime.png`, `lobby-4-match-both.png`, `lobby-4-alltime-both.png`, `peek.png` and `peek-tab.png` (from the peek check, not README shots), `scoreboard.png`, `scoreboard-teams.png` (not a README shot), and `done.txt`.
  - README files (`docs/screenshots/`): `lobby.png` = `lobby-6-alltime-both.png`, `lobby-session-kos.png` = `lobby-6-session-kos.png` and `rivals.png` = `rivals-alltime.png`, each cropped to x 40-1885, y 45-1000; `scoreboard.png` = `scoreboard.png` cropped to x 40-1885, y 100-1055 (all 1845x955). Thumbnails (`thumb-*.png`, 615x310, transparent): the full shot scaled to 599x310 (Lanczos) at x 0 (rivals), 8 (scoreboard) or 16 (lobby-session-kos), so the three sit flush in the README row.
  - `scoreboard.png` is the game's own Tab scoreboard (`Scoreboard.Show()`, with the HUD shown again) for the 6-player lobby after a 9-hole course (`ShowcaseScoreboard` in `DebugTools.cs`). An offline lobby only has your row, so for this shot postfixes on `CourseManager.GetSortedPlayerStatesInternal` and `GetLocalPlayerState` hand the game's `Scoreboard.Refresh` fixed standings for you and the five heroes; ranks, medals and colours are the game's. Each hero's name, portrait and ping are set after `PopulateWith`, and your row is named "You" (an offline lobby calls you "Player 1"). The knockouts column is This match, and the "Taken" and "vs You" cells read This match through the hero's `debug:` key (`ScoreboardColumns.DebugKey`), so the Taken column adds up to the knockouts column and your Taken matches the side panel's knockout ratio. Your own "vs You" shows the normal `-`. The HUD is shown again for this shot (the scoreboard is part of it), except the game's worldspace icons (`WorldspaceIconUi`: the marker with an arrow over your ball), which are hidden for the shot. The postfixes are off again after the shot. The menu footer has no `[DEBUG MODE]` tag in these. Also `steam-avatar-before.png` / `steam-avatar-after.png`: your own Steam avatar as the Rivals tab's Steam avatar path returns it, right after the request and at the end of the run (a check of that path, logged at Debug level).
  - `scoreboard-teams.png` (not a README shot): the same scoreboard in the Teams game mode, for checking the columns there. The same postfixes put you, Infernus and Abrams on the red team and the others on blue, and make `MatchSetupMenu.CurrentGameMode` return Teams (and FreeForAll for `scoreboard.png`, since the game keeps the last lobby's mode) and set the two team scores (sums of the players' scores) after `Scoreboard.UpdateTeamScores`.
- Captures are the game's own rendered frame (`ScreenCapture.CaptureScreenshotAsTexture` at the end of the frame, with the game UI and this menu's overlay canvas). They are not a desktop grab, so other windows on top don't matter.
- While the run drives the menu, the menu ignores the real mouse pointer. There is no hover highlight except the simulated one in `lobby-big-hover.png`.
- Like the hotkeys, each sample adds to Session and All time in the debug stats file.

## Limitations

- **Client-side.** Only matches you play in are recorded (lobby-wide stats only cover what happened while you were in the lobby). Nothing is shared with other players.
- **Player identity.** The game's player ids only last for one session. Opponents are keyed by SteamID64, which the game looks up asynchronously through EOS. A lookup can still be pending when an event happens (usually only right after someone joins). The event is then stored under the player's EOS id (or their name if even that isn't known), and the entry is merged into the Steam one once the lookup finishes. Players on non-Steam platforms stay keyed by EOS id. Entries keyed by name are only merged while that player is still in your game.
- **Joining mid-hole** doesn't count that hole as played. Events after you join are still recorded.
- **Taken on the scoreboard** only counts knockouts since you joined the course (or since the mod started), while the game's knockouts column next to it is the host's full count. Joining mid-course, Taken can be lower than it should be.
- **Game updates** may rename the hooked methods. Any hook that can't be found is skipped with a warning in the log (`Hook disabled: ...`); the other hooks keep working.
- The plugin runs its update loop and window on its own hidden `DontDestroyOnLoad` object, so it keeps working even if the game destroys BepInEx's manager object on a scene load (no need for `HideManagerGameObject`).
- The menu can't be used with a gamepad (mouse + K/Esc only).
- **This match** starts with the course start RPC or when you first enter a course scene. If you leave and rejoin the same course, it starts over.
- **The native look depends on the game's UI hierarchy.** Parts that can't be found are drawn instead (see the `Stats menu built ...` log line). A game update that changes the scoreboard may change how close the menu looks.
- **Scoreboard column placement was designed from the free-for-all row layout** (debug dump of 0.2.0). In Teams mode the columns are hidden, like the game's own knockouts column (see "Tab scoreboard columns"). If it looks wrong, run the Debug build with the debug keys on, open the scoreboard once and send the `[DEBUG] Scoreboard ...` log blocks; or set `[Scoreboard] Enabled = false`.

## Build

Requires the .NET SDK (8.x works) and the game installed (game DLLs are referenced in place, not copied).

```powershell
dotnet build -c Release
```

Output: `bin\Release\netstandard2.1\BonkBook.dll`. For the Debug build (debug hotkeys), see "Debug build".

If the game is not in the default Steam library, pass its folder:

```powershell
dotnet build -c Release -p:GameDir="D:\SteamLibrary\steamapps\common\Super Battle Golf"
```

**Version**: set only in `BonkBook.csproj` (`<Version>`). Everything else is generated from it: `MyPluginInfo.PLUGIN_VERSION` (BepInEx.PluginInfoProps: the plugin metadata, the log line and the menu footer) and the Thunderstore package version (`--package-version $(Version)`; `versionNumber` in `thunderstore.toml` is a placeholder). `ThunderstoreBuild` / `ThunderstorePublish` stop with an error if `CHANGELOG.md` (shipped in the package) has no `## <Version>` heading.

NuGet packages (BepInEx.Core, HarmonyX, BepInEx.PluginInfoProps, BepInEx.AssemblyPublicizer.MSBuild) come from nuget.org and the BepInEx feed configured in `nuget.config`. Game references used: GameAssembly and SharedAssembly (publicized), Mirror, EOS, com.Epic.OnlineServices, Facepunch.Steamworks.Win64, Newtonsoft.Json, Unity modules (incl. UI), Unity.InputSystem, UnityEngine.UI, Unity.TextMeshPro.

Source layout:

- `src/Plugin.cs` = config and startup; `src/Runner.cs` = the hidden update object (toggle key with tap / hold-to-peek, Tab, cursor and game-input block while the full menu is open, saving on quit); `src/InputGuard.cs` = when the toggle key is ignored (typing).
- `src/KnockoutTracker.cs` = recording, ranges, persistence, backups and the move from `BepInEx\config`; `src/SteamCloud.cs` = the Steam Cloud copy; `src/PlayerIdentity.cs` = player keys (Steam / EOS / name) and merging; `src/SteamAvatars.cs` = Steam avatars on the Rivals tab.
- `src/Patches/InfoFeedPatches.cs` = kill-feed hooks; `src/Patches/CoursePatches.cs` = course start/end; `src/Patches/ScoreboardPatches.cs` + `src/ScoreboardColumns.cs` = the scoreboard columns; `src/Patches/MenuInputPatches.cs` = Esc handling and keeping the game's Tab scoreboard closed while the menu is shown.
- `src/StatsMenu.cs` = opening/closing the menu (Esc handling, turning it off after an error); `src/StatsModel.cs` = menu state and data shaping (ranges, grid cells, rivals, callouts).
- `src/DebugTools.cs` = everything only the Debug build has (debug keys, sample lobbies, scoreboard dumps, auto screenshots), inside `#if DEBUG`.
- `src/Ui/` = native menu (`NativeStatsMenu`), asset harvesting (`NativeTheme`), uGUI helpers (`UiKit`), grid cell text colours (`CellInk`).

## License

MIT, see [LICENSE](../LICENSE).
