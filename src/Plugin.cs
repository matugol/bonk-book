using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using KnockoutStats.Patches;
using UnityEngine.InputSystem;

namespace KnockoutStats;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log { get; private set; } = null!;
    internal static KnockoutTracker Tracker { get; private set; } = null!;
    internal static string ToggleKeyName => _toggleKey?.Value.ToString() ?? "K";
    internal static bool DebugMode { get; private set; }

    private static ConfigEntry<Key>? _toggleKey;

    // Static: owned by the Runner's lifetime, not by this component (which BepInEx may lose on a scene load).
    private static Harmony? _harmony;
    private static bool _subscribedMatchState;
    private static bool _shutDown;

    private static readonly (Type Patch, string Name)[] Hooks =
    {
        (typeof(KnockoutMessagePatch), KnockoutMessagePatch.HookName),
        (typeof(SelfKnockoutMessagePatch), SelfKnockoutMessagePatch.HookName),
        (typeof(EliminationMessagePatch), EliminationMessagePatch.HookName),
        (typeof(SelfEliminationMessagePatch), SelfEliminationMessagePatch.HookName),
    };

    /// <summary>Default of [General] ToggleKey up to 0.1.x; migrated to <see cref="DefaultToggleKey"/> once.</summary>
    private const Key OldDefaultToggleKey = Key.F8;
    private const Key DefaultToggleKey = Key.K;

    private void Awake()
    {
        Log = Logger;

        // UnityEngine.InputSystem.Key (new Input System). BepInEx's KeyboardShortcut uses the legacy
        // UnityEngine.Input API, which this game may not have enabled, so it is not used here.
        _toggleKey = Config.Bind("General", "ToggleKey", DefaultToggleKey,
            "Key that shows/hides the stats window (UnityEngine.InputSystem.Key name, e.g. K, F8, F9). None disables it. " +
            "Ignored while you are typing (chat, dev console, any focused text field).");
        var toggleMigrated = Config.Bind("General", "ToggleKeyMigrated", false,
            "Internal: set once the old default toggle key (F8) has been migrated to K. Leave as is.");
        MigrateToggleKey(toggleMigrated);
        var freeCursor = Config.Bind("General", "FreeCursorWhileOpen", true,
            "Unlock and show the mouse cursor while the stats window is open.");
        var blockInput = Config.Bind("General", "BlockGameInputWhileOpen", true,
            "While the stats window is open, put the game in the same input state as its pause menu " +
            "(no camera, movement or swings; voice chat keeps working). Restored when the window closes.");
        var posX = Config.Bind("Window", "X", 20f, "Window position (saved automatically when you drag it).");
        var posY = Config.Bind("Window", "Y", 20f, "Window position (saved automatically when you drag it).");
        var style = Config.Bind("Window", "Style", WindowStyle.Native,
            "Native = menu in the game's own style (built from the scoreboard's assets; falls back to Simple if that fails). " +
            "Simple = the plain draggable IMGUI window.");
        var scale = Config.Bind("Window", "Scale", 1f,
            new ConfigDescription("Size multiplier. Simple window: on top of automatic scaling to the screen height (1080p = 1x). " +
                                  "Native menu: 0.5 - 1.5 (it already scales with the screen).",
                new AcceptableValueRange<float>(0.5f, 3f)));
        var sbEnabled = Config.Bind("Scoreboard", "Enabled", true,
            "Add a 'vs You' column (you KO'd them / they KO'd you) to the game's Tab scoreboard. Applied at startup.");
        var sbRange = Config.Bind("Scoreboard", "Range", ScoreboardRange.Match,
            "Which stats the scoreboard column shows: Match (the current course), Session or AllTime.");
        var sbRangeMigrated = Config.Bind("Scoreboard", "RangeMigrated", false,
            "Internal: set once the old default Range (Session) has been migrated to Match. Leave as is.");
        if (!sbRangeMigrated.Value)
        {
            if (sbRange.Value == ScoreboardRange.Session)
            {
                sbRange.Value = ScoreboardRange.Match;
                Log.LogInfo("Config: [Scoreboard] Range was the old default Session; changed to Match. " +
                            "Set it back in the config if you prefer (it will not be changed again).");
            }
            sbRangeMigrated.Value = true;
        }
        var gridShading = Config.Bind("Window", "GridShading", true,
            "Lobby grid: shade cells by value (heatmap). Also switchable in the menu.");
        var debugKeys = Config.Bind("Debug", "EnableDebugKeys", false,
            "Testing only. Uses a separate stats file (...stats.debug.json) and enables hotkeys that inject fake events: " +
            "Ctrl+F8 = DebugAlice KOs DebugBob (lobby-wide, not you), Ctrl+F9 = you KO DebugAlice, " +
            "Ctrl+F10 = DebugBob KOs you, Ctrl+F11 = DebugBob eliminates you, Ctrl+F12 = self elimination, " +
            "Ctrl+F7 = fill a typical sample lobby (3, 6, 8 players incl. you in turn, mostly 0-15 KOs per pair; again = next size, new match data), " +
            "Ctrl+Shift+F7 = the same with big numbers (100-9999) plus big Rivals-only opponents (a close 103-99, lopsided ones), " +
            "Ctrl+Alt+F7 = a 16-player sample lobby (15 fakes + you) with mixed small/large numbers and holes/matches together, " +
            "Ctrl+F6 = save a screenshot to BepInEx/KnockoutStats-screens. " +
            "Also logs the scoreboard row/label hierarchy once.");
        DebugMode = debugKeys.Value;
        var steamCloud = Config.Bind("Storage", "SteamCloud", true,
            "Also keep the stats in Steam Cloud (gzip-compressed as KnockoutStats.json.gz, at most 256 KB and always leaving 256 KB free for the game's own saves; next to the game's own cloud saves), so they follow " +
            "you to other PCs. On start the newer of the local and cloud copies is used. Never used in debug mode.");

        ScoreboardColumns.Configure(sbEnabled.Value, sbRange.Value);
        sbRange.SettingChanged += (_, _) => ScoreboardColumns.Configure(sbEnabled.Value, sbRange.Value);
        _toggleKey.SettingChanged += (_, _) => InputGuard.RequestBindingCheck();

        var menu = new StatsMenu(new StatsWindow(posX, posY, scale, gridShading), style, scale, gridShading);

        var statsPath = DebugMode ? KnockoutTracker.DebugSavePath : KnockoutTracker.DefaultSavePath;
        if (DebugMode)
        {
            Log.LogWarning($"DEBUG MODE: using {statsPath}");
            Log.LogWarning("DEBUG MODE: Ctrl+F8 = KO DebugAlice -> DebugBob (lobby), Ctrl+F9 = KO You -> DebugAlice, " +
                           "Ctrl+F10 = KO DebugBob -> You, Ctrl+F11 = Elim DebugBob -> You, Ctrl+F12 = Self elim, " +
                           "Ctrl+F7 = sample lobby, 3/6/8 players in turn (Ctrl+Shift+F7 = big numbers, Ctrl+Alt+F7 = 16 players), Ctrl+F6 = screenshot.");
        }

        var cloudSyncedHere = Config.Bind("Storage", "CloudSyncedHere", false,
            "Internal, set automatically: this PC has synced its stats with Steam Cloud. While true, a missing stats file " +
            "means you deleted it to reset your stats: the cloud copy is then replaced (and kept as a local .bak) instead " +
            "of being restored. On a new PC (false) the cloud copy is restored.");
        var cloud = new SteamCloud(!DebugMode && steamCloud.Value,
            DebugMode ? "debug mode: the debug stats file stays local" : "[Storage] SteamCloud = false");
        Tracker = new KnockoutTracker(statsPath, cloud, DebugMode ? null : cloudSyncedHere);
        Tracker.Load();

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        ApplyPatches(sbEnabled.Value);

        try
        {
            SubscribeMatchState();
            _subscribedMatchState = true;
        }
        catch (Exception e)
        {
            Log.LogWarning($"Could not hook CourseManager.MatchStateChanged; holes played will not be counted: {e.Message}");
        }

        Runner.Create(_toggleKey, freeCursor, blockInput, menu, DebugMode);

        Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded. Stats file: {statsPath}. " +
                    $"Toggle window with {ToggleKeyName}." + (DebugMode ? " Debug keys: ON." : ""));
    }

    /// <summary>
    /// Configs written by 0.1.x contain ToggleKey = F8 (the old default), which BepInEx preserves. Switch that to K
    /// once; afterwards (ToggleKeyMigrated = true) an explicitly chosen F8 is left alone.
    /// </summary>
    private void MigrateToggleKey(ConfigEntry<bool> migrated)
    {
        if (migrated.Value) return;
        if (_toggleKey!.Value == OldDefaultToggleKey)
        {
            _toggleKey.Value = DefaultToggleKey;
            Log.LogInfo($"Config: [General] ToggleKey was the old default {OldDefaultToggleKey}; changed to {DefaultToggleKey}. " +
                        "Set it back in the config if you prefer (it will not be changed again).");
        }
        migrated.Value = true;
    }

    private static void ApplyPatches(bool scoreboard)
    {
        var active = new List<string>();
        var inactive = new List<string>();
        var hooks = new List<(Type Patch, string Name)>(Hooks);
        if (scoreboard) hooks.Add((typeof(ScoreboardEntryPatch), ScoreboardEntryPatch.HookName));
        hooks.Add((typeof(CourseStartPatch), CourseStartPatch.HookName));
        hooks.Add((typeof(CourseEndPatch), CourseEndPatch.HookName));
        hooks.Add((typeof(PauseMenuPausePatch), PauseMenuPausePatch.HookName));
        hooks.Add((typeof(MenuExitPatch), MenuExitPatch.HookName));
        foreach (var (patch, name) in hooks)
        {
            try
            {
                var patched = _harmony!.CreateClassProcessor(patch).Patch();
                if (patched != null && patched.Count > 0) active.Add(name);
                else inactive.Add(name);
            }
            catch (Exception e)
            {
                inactive.Add(name);
                Log.LogError($"Failed to apply {name} hook: {e}");
            }
        }

        Log.LogInfo($"Hooks active: {(active.Count > 0 ? string.Join(", ", active) : "none")}" +
                    (inactive.Count > 0 ? $"; inactive: {string.Join(", ", inactive)}" : ""));
    }

    // Separate, non-inlined methods: if a game update removes these members, the resulting
    // MissingMemberException surfaces here (caught by the caller) instead of breaking Awake.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SubscribeMatchState() => CourseManager.MatchStateChanged += OnMatchStateChanged;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UnsubscribeMatchState() => CourseManager.MatchStateChanged -= OnMatchStateChanged;

    private static void OnMatchStateChanged(MatchState previous, MatchState current)
    {
        try { Tracker.OnMatchStateChanged(previous, current); }
        catch (Exception e) { Log.LogError($"MatchStateChanged handler failed: {e}"); }
    }

    /// <summary>Called when the Runner is destroyed (normally only on application quit).</summary>
    internal static void Shutdown()
    {
        if (_shutDown) return;
        _shutDown = true;
        if (_subscribedMatchState)
        {
            try { UnsubscribeMatchState(); }
            catch (Exception) { /* game type gone; nothing to undo */ }
        }
        _harmony?.UnpatchSelf();
    }

    private void OnDestroy()
    {
        // Everything (Update/OnGUI/saving, hooks) is owned by the Runner, so losing this object is harmless.
        Tracker?.SaveIfDirty();
        Log?.LogDebug("BepInEx plugin component destroyed; the KnockoutStats runner keeps running.");
    }
}
