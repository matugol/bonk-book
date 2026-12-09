# Changelog

## 0.9.1

- Fixed knockouts taken column appearing in scoreboard in teams mode (and compressing the table).

## 0.9.0

- On the tab scoreboard, whoever has been knocked out the most gets a medal like in other columns (though it's an **L** medal).
- While you hold **K** to peek, a **Tab** key shows next to the Lobby and Rivals tabs, as a reminder that tab switches between them.

## 0.8.6

- Hold **K** to peek: the menu shows while you hold the key and you can keep moving, looking around and swinging. A quick tap still opens it as before.
- **Tab** switches between the Lobby and Rivals tabs while the menu is shown, instead of opening the game's scoreboard.

## 0.8.5

- Stats are now saved in the game's own data folder (`%USERPROFILE%\AppData\LocalLow\Brimstone\Super Battle Golf\BonkBook\`) instead of `BepInEx\config`. All mod manager profiles share them, and resetting a profile's config no longer touches them. Your existing stats are moved there on the first start.
