using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using BonkBook.Patches;
using UnityEngine.InputSystem;

namespace BonkBook;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log { get; private set; } = null!;
    internal static KnockoutTracker Tracker { get; private set; } = null!;
    internal static string ToggleKeyName => _toggleKey.Value.ToString();

    private static ConfigEntry<Key> _toggleKey = null!;

    // Static: owned by the Runner's lifetime, not by this component (which BepInEx may lose on a scene load).
    private static Harmony? _harmony;
    private static bool _subscribedMatchState;
    private static bool _shutDown;

    // In this order in the "Hooks active" log line.
    private static readonly (Type Patch, string Name)[] Hooks =
    {
        (typeof(KnockoutMessagePatch), KnockoutMessagePatch.HookName),
        (typeof(SelfKnockoutMessagePatch), SelfKnockoutMessagePatch.HookName),
        (typeof(EliminationMessagePatch), EliminationMessagePatch.HookName),
        (typeof(SelfEliminationMessagePatch), SelfEliminationMessagePatch.HookName),
        (typeof(ScoreboardEntryPatch), ScoreboardEntryPatch.HookName),
        (typeof(CourseStartPatch), CourseStartPatch.HookName),
        (typeof(CourseEndPatch), CourseEndPatch.HookName),
        (typeof(PauseMenuPausePatch), PauseMenuPausePatch.HookName),
        (typeof(MenuExitPatch), MenuExitPatch.HookName),
    };

    private void Awake()
    {
        Log = Logger;

        // UnityEngine.InputSystem.Key (new Input System). BepInEx's KeyboardShortcut uses the legacy
        // UnityEngine.Input API, which this game may not have enabled, so it is not used here.
        _toggleKey = Config.Bind("General", "ToggleKey", Key.K,
            "Key that shows/hides the stats window (UnityEngine.InputSystem.Key name, e.g. K, F8, F9). None disables it. " +
            "Ignored while you are typing (chat, dev console, any focused text field).");
        var sbEnabled = Config.Bind("Scoreboard", "Enabled", true,
            "Add two columns to the game's Tab scoreboard: 'Taken' (how often each player was knocked out this match) and " +
            "'vs You' (you KO'd them / they KO'd you). Applied at startup.");
        var sbRange = Config.Bind("Scoreboard", "Range", ScoreboardRange.Match,
            "Which stats the scoreboard's 'vs You' column shows: Match (the current course), Session or AllTime. " +
            "The 'Taken' column always shows this match, like the game's own knockouts column.");
        var gridShading = Config.Bind("Window", "GridShading", true,
            "Lobby grid: shade cells by value (heatmap). Also switchable in the menu.");
        var cellMode = Config.Bind("Window", "CellMode", CellMode.Knockouts,
            "Lobby grid: what each cell shows: Knockouts, Eliminations or Both (KOs / Elims). Also switchable in the menu.");
        var steamCloud = Config.Bind("Storage", "SteamCloud", true,
            "Also keep the stats in Steam Cloud (gzip-compressed as BonkBook.json.gz, at most 256 KB and always leaving 256 KB free for the game's own saves; next to the game's own cloud saves), so they follow " +
            "you to other PCs. On start the newer of the local and cloud copies is used.");
        var cloudSyncedHere = Config.Bind("Storage", "CloudSyncedHere", false,
            "Internal, set automatically: this PC has synced its stats with Steam Cloud. While true, a missing stats file " +
            "means you deleted it to reset your stats: the cloud copy is then replaced (and kept as a local .bak) instead " +
            "of being restored. On a new PC (false) the cloud copy is restored.");

        ScoreboardColumns.Configure(sbEnabled.Value, sbRange.Value);
        sbRange.SettingChanged += (_, _) => ScoreboardColumns.Configure(sbEnabled.Value, sbRange.Value);

        var statsPath = KnockoutTracker.DefaultSavePath;
        bool cloudOn = steamCloud.Value;
        string cloudOffReason = "[Storage] SteamCloud = false";
        ConfigEntry<bool>? syncedHere = cloudSyncedHere;
#if DEBUG
        if (DebugTools.Bind(Config))
        {
            // Injected events never touch the real stats or the cloud.
            statsPath = DebugTools.SavePath;
            cloudOn = false;
            cloudOffReason = "debug keys on: the debug stats file stays local";
            syncedHere = null;
        }
#endif
        Tracker = new KnockoutTracker(statsPath, new SteamCloud(cloudOn, cloudOffReason), syncedHere);
        Tracker.Load();

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        ApplyPatches(_harmony, sbEnabled.Value);

        try
        {
            SubscribeMatchState();
            _subscribedMatchState = true;
        }
        catch (Exception e)
        {
            Log.LogWarning($"Could not hook CourseManager.MatchStateChanged; holes played will not be counted: {e.Message}");
        }

        StatsModel.Cells = cellMode.Value;
        Runner.Create(_toggleKey, gridShading, cellMode);

        Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded. Stats file: {statsPath}. " +
                    $"Toggle window with {ToggleKeyName}.");
    }

    private static void ApplyPatches(Harmony harmony, bool scoreboard)
    {
        var active = new List<string>();
        var inactive = new List<string>();
        foreach (var (patch, name) in Hooks)
        {
            if (patch == typeof(ScoreboardEntryPatch) && !scoreboard) continue;
            try
            {
                var patched = harmony.CreateClassProcessor(patch).Patch();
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
        // Everything (Update, saving, hooks) is owned by the Runner, so losing this object is harmless.
        Tracker?.SaveIfDirty();
        Log?.LogDebug("BepInEx plugin component destroyed; the Bonk Book runner keeps running.");
    }
}
