#if DEBUG
// Everything only the Debug build has (dotnet build -c Debug): the [Debug] config entries, the injection hotkeys and
// screenshot key, the sample lobbies, the debug stats file, the scoreboard hierarchy dumps and the unattended auto
// screenshots. The Release build compiles none of this; the partial-method hooks it leaves in the other files are
// removed by the compiler.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using BonkBook.Ui;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace BonkBook;

internal static class DebugTools
{
    /// <summary>Key prefix of fake players (only ever written to the debug stats file).</summary>
    public const string KeyPrefix = "debug:";

    private const string Alice = "DebugAlice";
    private const string Bob = "DebugBob";

    /// <summary>Stats file used while the debug keys are on, so injected events never touch real stats.</summary>
    public static readonly string SavePath = Path.Combine(KnockoutTracker.DataDir, "stats.debug.json");

    /// <summary>Where the debug stats were kept before 0.8.5; moved to <see cref="SavePath"/> on load.</summary>
    public static readonly string OldSavePath =
        Path.Combine(Paths.ConfigPath, MyPluginInfo.PLUGIN_GUID + ".stats.debug.json");

    /// <summary>Debug mode: [Debug] EnableDebugKeys or [Debug] AutoScreenshots, read once at startup.</summary>
    public static bool Enabled { get; private set; }

    /// <summary>Fake players treated as present in the lobby (Ctrl+F7).</summary>
    public static List<ResolvedPlayer> Lobby { get; } = new();

    /// <summary>The last sample used big numbers (the scoreboard's own row previews 1234 / 567).</summary>
    public static bool LargeNumbers { get; set; }

    /// <summary>
    /// Registers the [Debug] entries (Debug build only) and starts the auto screenshots if they are on. Returns whether
    /// debug mode is on (debug keys or auto screenshots: either way the debug stats file is used).
    /// </summary>
    public static bool Bind(ConfigFile config)
    {
        var keys = config.Bind("Debug", "EnableDebugKeys", false,
            "Debug build only. Uses a separate stats file (...stats.debug.json, never synced to Steam Cloud) and enables " +
            "hotkeys that inject fake events: Ctrl+F8 = DebugAlice KOs DebugBob (lobby-wide, not you), Ctrl+F9 = you KO " +
            "DebugAlice, Ctrl+F10 = DebugBob KOs you, Ctrl+F11 = DebugBob eliminates you, Ctrl+F12 = self elimination, " +
            "Ctrl+F7 = fill a typical sample lobby (3, 6, 8 players incl. you in turn, mostly 0-15 KOs per pair; again = next size, new match data), " +
            "Ctrl+Shift+F7 = the same with big numbers (100-9999) plus big Rivals-only opponents (a close 103-99, lopsided ones), " +
            "Ctrl+Alt+F7 = a 16-player sample lobby (15 fakes + you) with mixed small/large numbers, " +
            "Ctrl+F6 = save a screenshot to BepInEx/BonkBook-screens. Also logs the scoreboard row/label hierarchy once.");
        var auto = config.Bind("Debug", "AutoScreenshots", false,
            "Debug build only. After startup, once the main menu (or a lobby) is up, captures the stats menu with no " +
            "input at all: sample lobbies of 3, 6, 8 and 16 players and the big-numbers sample, each on the Lobby tab " +
            "(Both; for 6 players also KOs and Shading off) and the Rivals tab, plus the Tab scoreboard if in a lobby, to " +
            "BepInEx/BonkBook-screens/auto-<timestamp>/ (done.txt when finished). Keeps the game rendering while " +
            "unfocused or covered (Application.runInBackground); don't minimise it. The game is muted meanwhile. Turns on debug mode like " +
            "EnableDebugKeys (debug stats file, hotkeys).");
        var autoQuit = config.Bind("Debug", "AutoScreenshotsQuit", false,
            "Debug build only. Quit the game when AutoScreenshots has finished.");
        var showcase = config.Bind("Debug", "AutoScreenshotsShowcase", false,
            "Debug build only. With AutoScreenshots: instead of the test samples, host an offline lobby and capture the " +
            "README screenshots (players named after Deadlock heroes, avatars from BepInEx/BonkBook-screens/avatars/<Name>.png).");
        Enabled = keys.Value || auto.Value;
        if (Enabled)
        {
            Plugin.Log.LogWarning($"DEBUG KEYS ON: using {SavePath}");
            Plugin.Log.LogWarning("DEBUG KEYS: Ctrl+F8 = KO DebugAlice -> DebugBob (lobby), Ctrl+F9 = KO You -> DebugAlice, " +
                                  "Ctrl+F10 = KO DebugBob -> You, Ctrl+F11 = Elim DebugBob -> You, Ctrl+F12 = Self elim, " +
                                  "Ctrl+F7 = sample lobby, 3/6/8 players in turn (Ctrl+Shift+F7 = big numbers, Ctrl+Alt+F7 = 16 players), Ctrl+F6 = screenshot.");
        }
        else
        {
            Plugin.Log.LogInfo("Debug build: debug keys off ([Debug] EnableDebugKeys = false).");
        }
        if (auto.Value) AutoScreenshots.Launch(autoQuit.Value, showcase.Value);
        return Enabled;
    }

    /// <summary>
    /// Ctrl+F8..Ctrl+F12 inject fake events through the tracker's normal recording path; Ctrl+F7 fills a sample
    /// lobby (Ctrl+Shift+F7: big 100-9999 numbers and big Rivals-only opponents; Ctrl+Alt+F7: 15 fake players, mixed
    /// numbers); Ctrl+F6 saves a screenshot.
    /// </summary>
    public static void HandleKeys(Keyboard keyboard)
    {
        if (!keyboard.ctrlKey.isPressed) return;
        var tracker = Plugin.Tracker;
        try
        {
            if (keyboard.f6Key.wasPressedThisFrame) SaveScreenshot();
            if (keyboard.f7Key.wasPressedThisFrame)
                tracker.InjectSampleLobby(keyboard.altKey.isPressed ? KnockoutTracker.SampleKind.Full
                    : keyboard.shiftKey.isPressed ? KnockoutTracker.SampleKind.Large : KnockoutTracker.SampleKind.Small);
            if (keyboard.f8Key.wasPressedThisFrame) tracker.InjectPairKnockout(Alice, Bob);
            if (keyboard.f9Key.wasPressedThisFrame) tracker.InjectKnockout(iAmAttacker: true, Alice);
            if (keyboard.f10Key.wasPressedThisFrame) tracker.InjectKnockout(iAmAttacker: false, Bob);
            if (keyboard.f11Key.wasPressedThisFrame) tracker.InjectElimination(iAmAttacker: false, Bob);
            if (keyboard.f12Key.wasPressedThisFrame) tracker.InjectSelfElimination();
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[DEBUG] Injection failed: {e}");
        }
    }

    /// <summary>
    /// The game's own frame (3D + its UI + our ScreenSpaceOverlay canvas): ScreenCapture.CaptureScreenshot writes the
    /// final back buffer at the end of the frame, overlays included.
    /// </summary>
    private static void SaveScreenshot()
    {
        try
        {
            var dir = Path.Combine(Paths.BepInExRootPath, "BonkBook-screens");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"ss-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
            ScreenCapture.CaptureScreenshot(path);
            Plugin.Log.LogInfo($"[DEBUG] Screenshot: {path} (written at the end of this frame)");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[DEBUG] Screenshot failed: {e.Message}");
        }
    }

    /// <summary>Footer marker in the stats menu (not in the showcase screenshots).</summary>
    public static string FooterTag(Color color) =>
        Enabled && !AutoScreenshots.Showcase ? $"   <color={UiKit.Hex(color)}><b>[DEBUG MODE]</b></color>" : "";

    /// <summary>Showcase avatars by player name, from BepInEx/BonkBook-screens/avatars/&lt;Name&gt;.png (not in the repo).</summary>
    public static Dictionary<string, Sprite> Avatars { get; } = new();

    /// <summary>Loads the showcase avatars and requests your Steam avatar (it arrives a moment later). Returns a summary.</summary>
    public static string LoadShowcaseAvatars()
    {
        var dir = Path.Combine(Paths.BepInExRootPath, "BonkBook-screens", "avatars");
        if (Directory.Exists(dir))
        {
            foreach (var file in Directory.GetFiles(dir, "*.png"))
            {
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: true) { filterMode = FilterMode.Trilinear };
                if (!tex.LoadImage(File.ReadAllBytes(file))) continue;
                Avatars[Path.GetFileNameWithoutExtension(file)] =
                    Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f));
            }
        }
        return $"{Avatars.Count} avatars from {dir}; your Steam avatar {(RequestSteamAvatar() ? "requested" : "not available")}";
    }

    /// <summary>
    /// An offline lobby has no platform icons: fills your player's own icons with your Steam avatar, as the game does
    /// online (PlayerId.UpdatePlayerIcons).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool RequestSteamAvatar()
    {
        var id = GameManager.LocalPlayerId;
        if (id == null || !SingletonBehaviour<PlayerIconManager>.HasInstance || !Steamworks.SteamClient.IsValid) return false;
        id.AllocateIconsIfNeeded();
        var icons = SingletonBehaviour<PlayerIconManager>.Instance;
        ulong steamId = Steamworks.SteamClient.SteamId.Value;
        icons.GetPlatformPlayerIcon(steamId, PlayerIconManager.IconSize.Small, id.SmallIcon);
        icons.GetPlatformPlayerIcon(steamId, PlayerIconManager.IconSize.Medium, id.MediumIcon);
        icons.GetPlatformPlayerIcon(steamId, PlayerIconManager.IconSize.Large, id.LargeIcon);
        return true;
    }

    /// <summary>
    /// Checks the Rivals tab's Steam avatar path (<see cref="SteamAvatars"/>) with your own SteamID: saves its sprite as
    /// it is now to <paramref name="path"/> (the first call starts the download; call again later to see what arrived).
    /// The texture is filled on the GPU, so it is read back through a render texture.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void CheckSteamAvatar(string path)
    {
        var sprite = Steamworks.SteamClient.IsValid ? SteamAvatars.For(PlayerIdentity.SteamPrefix + Steamworks.SteamClient.SteamId.Value) : null;
        if (sprite == null)
        {
            Plugin.Log.LogDebug("[DEBUG] Steam avatar check: no sprite (Steam or the icon manager not available)");
            return;
        }
        var tex = sprite.texture;
        var rt = RenderTexture.GetTemporary(tex.width, tex.height);
        Graphics.Blit(tex, rt);
        var previous = RenderTexture.active;
        RenderTexture.active = rt;
        var copy = new Texture2D(tex.width, tex.height, TextureFormat.RGB24, mipChain: false);
        copy.ReadPixels(new Rect(0f, 0f, tex.width, tex.height), 0, 0);
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(rt);
        File.WriteAllBytes(path, copy.EncodeToPNG());
        UnityEngine.Object.Destroy(copy);
        Plugin.Log.LogDebug($"[DEBUG] Steam avatar check: saved {path}");
    }
}

/// <summary>Showcase players who are not in the lobby (Rivals tab) get their portrait where a Steam avatar would go.</summary>
internal static partial class SteamAvatars
{
    static partial void DebugAvatar(string key, ref Sprite? sprite)
    {
        if (key.StartsWith(DebugTools.KeyPrefix, StringComparison.Ordinal))
            DebugTools.Avatars.TryGetValue(key.Substring(DebugTools.KeyPrefix.Length), out sprite);
    }
}

// ---------------------------------------------------------------- tracker: injection and sample lobbies

public partial class KnockoutTracker
{
    /// <summary>Ctrl+F7 filled sample match data: "This match" stays available until a real course starts/ends.</summary>
    private bool _debugMatch;

    partial void ClearDebugMatch() => _debugMatch = false;

    private static ResolvedPlayer DebugOpponent(string name) => new(DebugTools.KeyPrefix + name, name);

    public void InjectKnockout(bool iAmAttacker, string opponentName)
    {
        Plugin.Log.LogInfo(iAmAttacker
            ? $"[DEBUG] Injecting knockout: You -> {opponentName}"
            : $"[DEBUG] Injecting knockout: {opponentName} -> You");
        RecordVersus(EventKind.Knockout, iAmAttacker, DebugOpponent(opponentName));
    }

    public void InjectElimination(bool iAmAttacker, string opponentName)
    {
        Plugin.Log.LogInfo(iAmAttacker
            ? $"[DEBUG] Injecting elimination: You -> {opponentName}"
            : $"[DEBUG] Injecting elimination: {opponentName} -> You");
        RecordVersus(EventKind.Elimination, iAmAttacker, DebugOpponent(opponentName));
    }

    /// <summary>Lobby-wide knockout between two fake players (neither is you).</summary>
    public void InjectPairKnockout(string attackerName, string victimName)
    {
        Plugin.Log.LogInfo($"[DEBUG] Injecting lobby knockout: {attackerName} -> {victimName}");
        RecordPair(EventKind.Knockout, DebugOpponent(attackerName), DebugOpponent(victimName));
    }

    public void InjectSelfElimination()
    {
        Plugin.Log.LogInfo("[DEBUG] Injecting self elimination: You");
        RecordSelf(EventKind.SelfElimination);
    }

    public enum SampleKind
    {
        /// <summary>Ctrl+F7: a typical lobby, cycling 3 -> 6 -> 8 players (incl. you), mostly 0-15 KOs per pair.</summary>
        Small,
        /// <summary>Ctrl+Shift+F7: 5 fake players, ~100-9999 per pair, plus big Rivals-only opponents.</summary>
        Large,
        /// <summary>Ctrl+Alt+F7: 15 fake players (16 with you), a mix of small and large numbers.</summary>
        Full,
    }

    /// <summary>Ctrl+F7 lobby sizes including you, used in turn.</summary>
    private static readonly int[] TypicalSampleSizes = { 3, 6, 8 };
    private int _typicalSampleIndex;

    private static readonly string[] FullSampleNames =
    {
        "DebugAlice", "DebugBob", "DebugCara", "DebugDan", "DebugEve", "DebugFinn", "DebugGwen", "DebugHugo",
        "DebugIvy", "DebugJonas", "DebugKiki", "DebugLeopoldTheMagnificent", "DebugMia", "DebugNoor", "DebugOtto",
    };

    private static readonly (string Name, int Dealt, int Received, int ElimDealt, int ElimReceived, int Holes, int Matches)[] LargeRivals =
    {
        ("DebugCloseCall", 103, 99, 12, 9, 212, 24),         // close and established: should win "Closest rivalry"
        ("DebugPunchingBag", 2468, 12, 731, 0, 1530, 170),   // lopsided, you dominate
        ("DebugBully", 37, 1890, 4, 1024, 999, 111),         // lopsided, they dominate
        ("DebugMarathon", 9876, 9512, 2345, 2290, 9999, 1111),
    };

    /// <summary>
    /// Fake players "in the lobby" plus you, random KOs/eliminations between everyone and holes/matches
    /// together, added to Session and All time; Match is replaced (pressing again re-randomises it).
    /// </summary>
    /// <param name="typicalSize">Small only: this lobby size (incl. you) instead of the next one in the 3/6/8 cycle.</param>
    public void InjectSampleLobby(SampleKind kind = SampleKind.Small, int typicalSize = 0)
    {
        var rnd = new System.Random();
        bool large = kind == SampleKind.Large;
        DebugTools.LargeNumbers = kind != SampleKind.Small;
        int Big() => Math.Min(9999, (int)Math.Round(Math.Pow(10.0, 2.0 + rnd.NextDouble() * 2.0))); // ~100-9999, log-spread
        int Small() => rnd.NextDouble() < 0.3 ? 0 : rnd.Next(1, rnd.NextDouble() < 0.25 ? 8 : 4);

        // Lobby size including you.
        int size;
        string sizeNote = "";
        if (kind == SampleKind.Full) size = FullSampleNames.Length + 1;
        else if (kind == SampleKind.Large) size = 6;
        else if (typicalSize >= 2) size = Math.Min(typicalSize, FullSampleNames.Length + 1);
        else
        {
            size = TypicalSampleSizes[_typicalSampleIndex];
            _typicalSampleIndex = (_typicalSampleIndex + 1) % TypicalSampleSizes.Length;
            sizeNote = $"; next Ctrl+F7: {TypicalSampleSizes[_typicalSampleIndex]} players";
        }
        var names = new string[size - 1];
        Array.Copy(FullSampleNames, names, size - 1);
        // Typical lobby: mostly 1-8, sometimes 9-15, a quarter 0.
        int Typical() => rnd.NextDouble() < 0.25 ? 0 : rnd.NextDouble() < 0.85 ? rnd.Next(1, 9) : rnd.Next(9, 16);
        DebugTools.Lobby.Clear();
        var players = new ResolvedPlayer?[names.Length + 1]; // [0] = you
        for (int i = 0; i < names.Length; i++)
        {
            var p = DebugOpponent(names[i]);
            DebugTools.Lobby.Add(p);
            players[i + 1] = p;
        }

        int n = players.Length;
        var hot = new HashSet<(int, int)>();
        while (hot.Count < (kind == SampleKind.Full ? 4 : n <= 3 ? 1 : 2))
        {
            int a = rnd.Next(n), b = rnd.Next(n);
            if (a == b) continue;
            hot.Add((Math.Min(a, b), Math.Max(a, b)));
        }

        var kos = new int[n, n];
        var elims = new int[n, n];
        int totalKos = 0, totalElims = 0;
        for (int a = 0; a < n; a++)
        {
            for (int v = 0; v < n; v++)
            {
                if (a == v) continue;
                bool isHot = hot.Contains((Math.Min(a, v), Math.Max(a, v)));
                int k, e;
                if (kind == SampleKind.Large || (kind == SampleKind.Full && rnd.NextDouble() < 0.35))
                {
                    k = isHot ? rnd.Next(5000, 10000) : (rnd.NextDouble() < 0.1 ? 0 : Big());
                    e = rnd.NextDouble() < 0.6 ? Big() / (rnd.NextDouble() < 0.5 ? 1 : 10) : 0;
                }
                else if (kind == SampleKind.Small)
                {
                    k = isHot ? rnd.Next(9, 16) : Typical();
                    e = rnd.NextDouble() < 0.4 ? rnd.Next(1, 5) : 0;
                }
                else
                {
                    k = isHot ? rnd.Next(5, 10) : Small();
                    e = rnd.NextDouble() < 0.35 ? rnd.Next(1, 4) : 0;
                }
                kos[a, v] = k;
                elims[a, v] = e;
                totalKos += k;
                totalElims += e;
            }
        }
        int holes = kind == SampleKind.Small ? rnd.Next(5, 19) : rnd.Next(1000, 10000);
        int matches = Math.Max(1, holes / 9);
        var holesTogether = new int[n];
        var matchesTogether = new int[n];
        for (int i = 1; i < n; i++)
        {
            // Some joined later than you: never more than you played.
            holesTogether[i] = rnd.NextDouble() < 0.5 ? holes : rnd.Next(1, holes + 1);
            matchesTogether[i] = Math.Min(matches, Math.Max(1, holesTogether[i] / 9));
        }

        void Fill(StatsView view)
        {
            view.Totals.HolesPlayed += holes;
            view.Totals.MatchesFinished += matches;
            for (int i = 1; i < n; i++)
            {
                var o = view.GetOpponent(players[i]!.Value);
                o.HolesTogether += holesTogether[i];
                o.MatchesTogether += matchesTogether[i];
            }
            if (large)
            {
                view.Totals.SelfKnockouts += 1234;
                view.Totals.SelfEliminations += 567;
                view.Totals.HolesPlayed += 9999; // covers the Rivals-only opponents' holes together
                foreach (var (name, dealt, received, elimDealt, elimReceived, h, m) in LargeRivals)
                {
                    var o = view.GetOpponent(DebugOpponent(name)); // Rivals only: not in the sample lobby
                    o.KnockedOutByMe += dealt;
                    o.KnockedMeOut += received;
                    o.EliminatedByMe += elimDealt;
                    o.EliminatedMe += elimReceived;
                    o.HolesTogether += h;
                    o.MatchesTogether += m;
                    view.Totals.KnockoutsDealt += dealt;
                    view.Totals.KnockoutsReceived += received;
                    view.Totals.EliminationsDealt += elimDealt;
                    view.Totals.EliminationsReceived += elimReceived;
                }
            }
            for (int a = 0; a < n; a++)
                for (int v = 0; v < n; v++)
                    AddCell(view, players, a, v, kos[a, v], elims[a, v]);
        }

        Match = new StatsView();
        _debugMatch = true;
        Fill(Match);
        Fill(Session);
        Fill(AllTime);
        MarkDirty();
        string extra = large ? " + Rivals " + string.Join(", ", Array.ConvertAll(LargeRivals, r => $"{r.Name} {r.Dealt}-{r.Received}")) : "";
        Plugin.Log.LogInfo($"[DEBUG] Sample lobby ({kind}, {n} players incl. you{extra}): {totalKos} KOs, {totalElims} elims, " +
                           $"{holes} holes / {matches} matches (Match replaced, Session/All time added{sizeNote}). 'This match' enabled until a real course starts/ends.");
    }

    /// <summary>
    /// Adds <paramref name="kos"/> knockouts and <paramref name="elims"/> eliminations of players[a] on players[v] to
    /// <paramref name="view"/>; index 0 is you (as an opponent stat), anything else is a lobby pair.
    /// </summary>
    private static void AddCell(StatsView view, ResolvedPlayer?[] players, int a, int v, int kos, int elims)
    {
        if (a == v || kos + elims == 0) return;
        if (a == 0)
        {
            var o = view.GetOpponent(players[v]!.Value);
            o.KnockedOutByMe += kos;
            o.EliminatedByMe += elims;
            view.Totals.KnockoutsDealt += kos;
            view.Totals.EliminationsDealt += elims;
        }
        else if (v == 0)
        {
            var o = view.GetOpponent(players[a]!.Value);
            o.KnockedMeOut += kos;
            o.EliminatedMe += elims;
            view.Totals.KnockoutsReceived += kos;
            view.Totals.EliminationsReceived += elims;
        }
        else
        {
            var p = view.GetPair(players[a]!.Value, players[v]!.Value);
            p.Knockouts += kos;
            p.Eliminations += elims;
        }
    }

    // ---------------------------------------------------------------- showcase (README screenshots)

    // Two lobbies played this session: 6 players (you + these five), then 4. All-time knockouts, row = attacker,
    // column = victim, in the order you, then the names. Haze is your nemesis, Lady Geist your favourite victim,
    // Infernus your closest rival.
    private static readonly string[] ShowcaseNames6 = { "Haze", "Lady Geist", "Infernus", "Abrams", "Seven" };
    private static readonly int[,] ShowcaseKos6 =
    {
        {  0, 41, 96, 64, 22, 37 },
        { 78,  0, 52, 47, 30, 61 },
        { 31, 18,  0, 25, 12, 20 },
        { 61, 44, 58,  0, 27, 39 },
        { 35, 21, 40, 19,  0, 16 },
        { 19, 33, 29, 24, 11,  0 },
    };
    private static readonly string[] ShowcaseNames4 = { "Paradox", "Mina", "Vindicta" };
    private static readonly int[,] ShowcaseKos4 =
    {
        {  0, 18, 12,  7 },
        { 20,  0, 15, 22 },
        {  9,  6,  0, 11 },
        { 15, 17,  8,  0 },
    };
    // Earlier opponents, only on the Rivals tab: you KO'd them, they KO'd you.
    private static readonly (string Name, int Dealt, int Received)[] ShowcaseEarlier =
    {
        ("Wraith", 30, 12), ("Dynamo", 14, 6), ("Bebop", 9, 2), ("Yamato", 5, 8), ("Kelvin", 3, 4), ("McGinnis", 0, 1),
    };

    private StatsView _showcaseMatch6 = new();
    private StatsView _showcaseMatch4 = new();

    /// <summary>
    /// Showcase stats: All time replaced (debug stats file), Session added (empty: this runs right after startup),
    /// This match per lobby (see <see cref="ShowcaseLobby"/>). Elims and the smaller ranges follow the all-time
    /// knockouts with fixed-seed noise: single digits this match, low tens this session.
    /// </summary>
    public void InjectShowcase()
    {
        var rnd = new System.Random(4069520);
        AllTime = new PersistedStats();
        PlayerIdentity.AttachAliasMap(AllTime.SteamIdByPuid);
        _showcaseMatch6 = new StatsView();
        _showcaseMatch4 = new StatsView();

        void AddLobby(string[] names, int[,] kos, StatsView match, int holesTogether, int sessionHoles)
        {
            var players = new ResolvedPlayer?[names.Length + 1]; // [0] = you
            for (int i = 0; i < names.Length; i++) players[i + 1] = DebugOpponent(names[i]);
            for (int a = 0; a < players.Length; a++)
            {
                for (int v = 0; v < players.Length; v++)
                {
                    int k = kos[a, v], e = k * rnd.Next(20, 45) / 100;
                    int mk = k / 15 + rnd.Next(0, 3), me = e / 10 + rnd.Next(0, 2);
                    int sk = mk + k * rnd.Next(5, 12) / 100, se = me + e * rnd.Next(5, 15) / 100;
                    AddCell(AllTime, players, a, v, k, e);
                    AddCell(Session, players, a, v, sk, se);
                    AddCell(match, players, a, v, mk, me);
                }
            }
            for (int i = 1; i < players.Length; i++)
            {
                var o = AllTime.GetOpponent(players[i]!.Value);
                o.HolesTogether += holesTogether - rnd.Next(0, 60);
                o.MatchesTogether += o.HolesTogether / 9;
                o = Session.GetOpponent(players[i]!.Value);
                o.HolesTogether += sessionHoles;
                o.MatchesTogether += sessionHoles / 9;
                o = match.GetOpponent(players[i]!.Value);
                o.HolesTogether += 9;
                o.MatchesTogether += 1;
            }
            match.Totals.HolesPlayed = 9;
            match.Totals.MatchesFinished = 1;
            match.Totals.SelfEliminations = rnd.Next(0, 2);
        }

        AddLobby(ShowcaseNames6, ShowcaseKos6, _showcaseMatch6, 260, 18);
        AddLobby(ShowcaseNames4, ShowcaseKos4, _showcaseMatch4, 120, 9);
        foreach (var (name, dealt, received) in ShowcaseEarlier)
        {
            var players = new ResolvedPlayer?[] { null, DebugOpponent(name) };
            AddCell(AllTime, players, 0, 1, dealt, dealt / 3);
            AddCell(AllTime, players, 1, 0, received, received / 3);
            var o = AllTime.GetOpponent(players[1]!.Value);
            o.HolesTogether += rnd.Next(18, 72);
            o.MatchesTogether += o.HolesTogether / 9;
        }
        AllTime.Totals.HolesPlayed += 486;
        AllTime.Totals.MatchesFinished += 54;
        AllTime.Totals.SelfKnockouts += 23;
        AllTime.Totals.SelfEliminations += 41;
        Session.Totals.HolesPlayed += 27;
        Session.Totals.MatchesFinished += 3;
        Session.Totals.SelfKnockouts += 2;
        Session.Totals.SelfEliminations += 3;
        ShowcaseLobby(six: true);
        Plugin.Log.LogInfo($"[DEBUG] Showcase stats: {AllTime.Opponents.Count} opponents, {AllTime.Totals.KnockoutsDealt} KOs dealt / " +
                           $"{AllTime.Totals.KnockoutsReceived} received all time.");
    }

    /// <summary>Showcase: the 6- or 4-player lobby is "present", with its last course as This match.</summary>
    public void ShowcaseLobby(bool six)
    {
        DebugTools.Lobby.Clear();
        foreach (var name in six ? ShowcaseNames6 : ShowcaseNames4) DebugTools.Lobby.Add(DebugOpponent(name));
        Match = six ? _showcaseMatch6 : _showcaseMatch4;
        _debugMatch = true;
        MarkDirty();
    }
}

// ---------------------------------------------------------------- lobby: sample players count as present

internal static partial class StatsModel
{
    /// <summary>
    /// The sample players from Ctrl+F7 count as present; without them, fake players seen in <paramref name="view"/> are
    /// added so the grid can be tested solo.
    /// </summary>
    static partial void DebugAddLobbyPlayers(List<LobbyPlayer> result, StatsView view)
    {
        if (!DebugTools.Enabled) return;
        var seen = new HashSet<string>();
        foreach (var p in result) seen.Add(p.Key);
        var fakes = DebugTools.Lobby;
        if (result.Count == 0)
        {
            result.Add(new LobbyPlayer { Name = "You", IsLocal = true });
            seen.Add("");
        }
        if (fakes.Count > 0)
        {
            foreach (var f in fakes)
            {
                if (!seen.Add(f.Key)) continue;
                DebugTools.Avatars.TryGetValue(f.Name, out var icon);
                result.Add(new LobbyPlayer { Key = f.Key, Name = f.Name, Icon = icon });
            }
            return;
        }
        void AddDebug(string key)
        {
            if (!key.StartsWith(DebugTools.KeyPrefix, StringComparison.Ordinal) || !seen.Add(key)) return;
            result.Add(new LobbyPlayer { Key = key, Name = view.NameOf(key) ?? key.Substring(DebugTools.KeyPrefix.Length) });
        }
        foreach (var key in view.Opponents.Keys) AddDebug(key);
        foreach (var p in view.Pairs) { AddDebug(p.Attacker); AddDebug(p.Victim); }
    }
}

// ---------------------------------------------------------------- scoreboard: one-time hierarchy dumps

internal static partial class ScoreboardColumns
{
    private static bool _dumpedRow;
    private static ScoreboardEntry? _pendingDump;
    private static bool _dumpedScoreboard;

    static partial void DebugOnPopulate(ScoreboardEntry entry, ulong playerGuid)
    {
        ShowcaseScoreboard.Fill(entry, playerGuid);
        // Dumped on the next frame, after a layout pass, so RectTransform sizes are real.
        if (!DebugTools.Enabled || _dumpedRow) return;
        _dumpedRow = true;
        _pendingDump = entry;
    }

    static partial void DebugTick()
    {
        if (!DebugTools.Enabled) return;
        try
        {
            if (_pendingDump != null)
            {
                var entry = _pendingDump;
                _pendingDump = null;
                try { Canvas.ForceUpdateCanvases(); }
                catch (Exception) { /* dump anyway */ }
                DumpRow(entry);
            }
            // Once, after the header has been handled (a frame after the first row appeared).
            if (!_dumpedScoreboard && !_disabled && HeaderDoneFor.Count > 0 && ScoreboardVisible())
            {
                _dumpedScoreboard = true;
                DumpScoreboard();
            }
        }
        catch (Exception e)
        {
            _dumpedScoreboard = true;
            Plugin.Log.LogInfo($"[DEBUG] Scoreboard dump failed: {e.Message}");
        }
    }

    private static void DumpRow(ScoreboardEntry entry)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[DEBUG] Scoreboard row hierarchy ({entry.name}, prefab row of {entry.transform.parent?.name ?? "<no parent>"}):");
            var label = GetKnockoutsLabel(entry);
            if (label != null) sb.AppendLine($"  knockouts label = {UiKit.RelativePath(entry.transform, label.transform)}");
            var medal = GetKnockoutMedal(entry);
            if (medal != null) sb.AppendLine($"  knockoutMedal   = {UiKit.RelativePath(entry.transform, medal.transform)}");
            DumpTransform(sb, entry.transform, 1, 12);
            Plugin.Log.LogInfo(sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogInfo($"[DEBUG] Scoreboard row dump failed: {e.Message}");
        }
    }

    private static void DumpScoreboard()
    {
        try
        {
            if (!SingletonBehaviour<Scoreboard>.HasInstance) return;
            var root = SingletonBehaviour<Scoreboard>.Instance.transform;
            var sb = new StringBuilder();
            sb.AppendLine("[DEBUG] Scoreboard labels outside rows (path | text | world center | size):");
            var corners = new Vector3[4];
            foreach (var t in root.GetComponentsInChildren<TMP_Text>(false))
            {
                if (t.GetComponentInParent<ScoreboardEntry>(true) != null) continue;
                t.rectTransform.GetWorldCorners(corners);
                var c = (corners[0] + corners[2]) * 0.5f;
                sb.AppendLine($"  {UiKit.RelativePath(root, t.transform)} | \"{Trim(t.text)}\" | ({c.x:0},{c.y:0}) | {t.rectTransform.rect.size}" +
                              $" | layout parent: {LayoutDesc(t.transform.parent)}");
            }
            var normal = GetDefaultScoreboard(SingletonBehaviour<Scoreboard>.Instance);
            if (normal != null)
            {
                sb.AppendLine("[DEBUG] Scoreboard header hierarchy (rows excluded):");
                DumpTransform(sb, normal.transform, 1, 4, skipRows: true);
            }
            foreach (var row in Rows.Values)
            {
                if (!row.Alive) continue;
                row.Cells[0].GetComponent<RectTransform>()?.GetWorldCorners(corners);
                sb.AppendLine($"  our cell in {row.Entry.name}: world ({(corners[0].x + corners[2].x) * 0.5f:0},{(corners[0].y + corners[1].y) * 0.5f:0})");
                break;
            }
            Plugin.Log.LogInfo(sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogInfo($"[DEBUG] Scoreboard dump failed: {e.Message}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static GameObject? GetDefaultScoreboard(Scoreboard sb) => sb.defaultScoreboard;

    private static void DumpTransform(StringBuilder sb, Transform t, int depth, int maxDepth, bool skipRows = false)
    {
        if (skipRows && t.GetComponent<ScoreboardEntry>() != null) return;
        var indent = new string(' ', depth * 2);
        var comps = new List<string>();
        foreach (var c in t.GetComponents<Component>())
        {
            if (c == null || c is Transform) continue;
            comps.Add(c.GetType().Name);
        }
        sb.Append($"{indent}{t.name}{(t.gameObject.activeSelf ? "" : " (inactive)")} [{string.Join(", ", comps)}]");
        if (t is RectTransform rt)
            sb.Append($" size={rt.rect.size} pos={rt.anchoredPosition} anchors={rt.anchorMin}-{rt.anchorMax} pivot={rt.pivot}");
        var layout = LayoutDesc(t);
        if (layout != "none") sb.Append($" layout={layout}");
        if (t.TryGetComponent<LayoutElement>(out var le))
            sb.Append($" LE(min={le.minWidth} pref={le.preferredWidth} flex={le.flexibleWidth} ignore={le.ignoreLayout})");
        if (t.TryGetComponent<Image>(out var img) && img.sprite != null) sb.Append($" sprite={img.sprite.name}");
        if (t.TryGetComponent<TMP_Text>(out var text))
            sb.Append($" text=\"{Trim(text.text)}\" fontSize={text.fontSize} align={text.alignment}");
        sb.AppendLine();
        if (depth >= maxDepth) return;
        for (int i = 0; i < t.childCount; i++) DumpTransform(sb, t.GetChild(i), depth + 1, maxDepth, skipRows);
    }

    private static string LayoutDesc(Transform? t)
    {
        if (t == null) return "none";
        if (t.TryGetComponent<HorizontalOrVerticalLayoutGroup>(out var g))
            return $"{g.GetType().Name}(spacing={g.spacing}, ctrlW={g.childControlWidth}, expandW={g.childForceExpandWidth}, pad={g.padding})";
        if (t.TryGetComponent<LayoutGroup>(out var lg)) return lg.GetType().Name;
        return "none";
    }

    private static string Trim(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s!.Replace("\n", " ");
        return s.Length > 40 ? s.Substring(0, 40) + "..." : s;
    }

    static partial void DebugKey(ulong playerGuid, ref string? key) => ShowcaseScoreboard.KeyOf(playerGuid, ref key);
}

// ---------------------------------------------------------------- showcase: a full Tab scoreboard

/// <summary>
/// The showcase's scoreboard shot. An offline lobby's scoreboard only has your row, so while <see cref="Active"/> the
/// game's own Scoreboard.Refresh is handed the 6-player showcase lobby (you + five heroes) at the end of a 9-hole
/// course, through postfixes on CourseManager's sorted player states and local player state. Ranks, medals, colours
/// and rows are the game's. Each hero row's name, portrait and ping are set after PopulateWith (<see cref="Fill"/>),
/// and its "vs You" cell reads This match for the hero's debug key (<see cref="KeyOf"/>). The knockouts column is
/// This match too: everyone each player knocked out, you included.
/// </summary>
internal static class ShowcaseScoreboard
{
    private const ulong GuidBase = 0xB0B0_0000_0000_0000;
    private const int Par = 4; // per hole

    // Final standings, by score. Name null = you (your own player state, with these numbers).
    private static readonly (string? Name, int Score, int Wins, int Finished, int VsPar, int Ping,
        StrokesUnderParType Best, float ChipIn, float AvgTime, int Pickups)[] Standings =
    {
        ("Haze",       865, 3, 9, -4,  38, StrokesUnderParType.Eagle,  18.6f, 41.2f, 14),
        (null,         790, 2, 9, -2,   0, StrokesUnderParType.Birdie, 12.4f, 47.8f, 11),
        ("Infernus",   655, 2, 8,  1,  64, StrokesUnderParType.Birdie,  0f,   52.5f,  9),
        ("Lady Geist", 615, 1, 9,  3,  27, StrokesUnderParType.Par,     7.9f, 58.1f, 16),
        ("Abrams",     490, 1, 7,  6,  92, StrokesUnderParType.Birdie,  0f,   63.4f,  7),
        ("Seven",      355, 0, 6,  9, 143, StrokesUnderParType.Par,     0f,   71.0f,  5),
    };

    /// <summary>Teams shot: who is on the red team (the rest are blue). Name null = you.</summary>
    private static readonly string?[] RedTeam = { null, "Infernus", "Abrams" };

    private static readonly List<CourseManager.PlayerState> States = new();
    private static CourseManager.PlayerState _local;
    private static bool _patched;
    private static bool _teams;
    private static int _redScore, _blueScore;

    public static bool Active { get; private set; }

    /// <summary>
    /// Hands the game's scoreboard the showcase lobby and the game mode (MatchSetupMenu.CurrentGameMode, read by
    /// Scoreboard.Refresh): free-for-all, or with <paramref name="teams"/> Teams and the two team scores (sums of the
    /// players').
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Begin(Harmony harmony, StatsView match, bool teams = false)
    {
        var own = CourseManager.GetLocalPlayerState();
        States.Clear();
        _teams = teams;
        _redScore = _blueScore = 0;
        for (int i = 0; i < Standings.Length; i++)
        {
            var r = Standings[i];
            var team = !teams ? Team.None : Array.IndexOf(RedTeam, r.Name) >= 0 ? Team.Red : Team.Blue;
            var s = r.Name == null ? own : new CourseManager.PlayerState(GuidBase + (ulong)i, i + 1, true, false, false, team, 0);
            s.team = team;
            if (team == Team.Red) _redScore += r.Score;
            else if (team == Team.Blue) _blueScore += r.Score;
            s.courseScore = r.Score;
            s.wins = r.Wins;
            s.finishes = r.Finished;
            s.courseParOnFinishedHoles = Par * r.Finished;
            s.courseStrokesOnFinishedHoles = Par * r.Finished + r.VsPar;
            s.bestHoleScore = r.Best;
            s.longestChipIn = r.ChipIn;
            s.avgFinishTime = r.AvgTime;
            s.itemPickups = r.Pickups;
            if (r.Name == null)
            {
                s.courseKnockouts = match.Totals.KnockoutsDealt;
                s.courseKnockedOut = match.Totals.KnockoutsReceived;
                _local = s;
            }
            else
            {
                s.courseKnockouts = Knockouts(match, DebugTools.KeyPrefix + r.Name, by: true);
                s.courseKnockedOut = Knockouts(match, DebugTools.KeyPrefix + r.Name, by: false);
            }
            States.Add(s);
        }
        if (!_patched)
        {
            _patched = true;
            harmony.Patch(AccessTools.Method(typeof(CourseManager), nameof(CourseManager.GetSortedPlayerStatesInternal)),
                postfix: new HarmonyMethod(typeof(ShowcaseScoreboard), nameof(AfterSortedStates)));
            harmony.Patch(AccessTools.Method(typeof(CourseManager), nameof(CourseManager.GetLocalPlayerState)),
                postfix: new HarmonyMethod(typeof(ShowcaseScoreboard), nameof(AfterLocalState)));
            harmony.Patch(AccessTools.PropertyGetter(typeof(MatchSetupMenu), nameof(MatchSetupMenu.CurrentGameMode)),
                postfix: new HarmonyMethod(typeof(ShowcaseScoreboard), nameof(AfterGameMode)));
            harmony.Patch(AccessTools.Method(typeof(Scoreboard), nameof(Scoreboard.UpdateTeamScores)),
                postfix: new HarmonyMethod(typeof(ShowcaseScoreboard), nameof(AfterTeamScores)));
        }
        Active = true;
    }

    private static void AfterGameMode(ref GameMode __result)
    {
        // Both ways: the game keeps the last lobby's mode (a Teams lobby would leave the free-for-all shot empty).
        if (Active) __result = _teams ? GameMode.Teams : GameMode.FreeForAll;
    }

    private static void AfterTeamScores(Scoreboard __instance)
    {
        if (!Active || !_teams) return;
        __instance.redTeamScore.text = _redScore.ToString();
        __instance.blueTeamScore.text = _blueScore.ToString();
    }

    public static void End() => Active = false;

    /// <summary>This match's knockouts by (or on) a hero: against you plus between the others.</summary>
    private static int Knockouts(StatsView match, string key, bool by)
    {
        int n = 0;
        if (match.Opponents.TryGetValue(key, out var o)) n = by ? o.KnockedMeOut : o.KnockedOutByMe;
        foreach (var p in match.Pairs)
            if ((by ? p.Attacker : p.Victim) == key) n += p.Knockouts;
        return n;
    }

    private static void AfterSortedStates(List<CourseManager.PlayerState> __result)
    {
        if (!Active || __result == null) return;
        __result.Clear();
        __result.AddRange(States);
    }

    private static void AfterLocalState(ref CourseManager.PlayerState __result)
    {
        if (Active) __result = _local;
    }

    private static string? HeroOf(ulong guid) =>
        guid >= GuidBase && guid - GuidBase < (ulong)Standings.Length ? Standings[guid - GuidBase].Name : null;

    /// <summary>
    /// Your row is named "You". A hero's row: the game found no player for the guid, so it has no name, the default
    /// face and no ping.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Fill(ScoreboardEntry entry, ulong guid)
    {
        if (Active && guid == _local.playerGuid) entry.name.text = "You"; // not the offline lobby's "Player 1"
        if (HeroOf(guid) is not { } hero) return;
        int ping = Standings[guid - GuidBase].Ping;
        entry.name.text = hero;
        if (DebugTools.Avatars.TryGetValue(hero, out var icon)) entry.playerIcon.sprite = icon;
        if (entry.ping != null) entry.ping.text = ping.ToString();
        if (entry.pingIcon != null && entry.pingIcons is { Length: > 0 } icons && entry.pingQualityInterval > 0)
            entry.pingIcon.sprite = icons[Mathf.Min(ping / entry.pingQualityInterval, icons.Length - 1)];
    }

    public static void KeyOf(ulong guid, ref string? key)
    {
        if (HeroOf(guid) is { } hero) key = DebugTools.KeyPrefix + hero;
    }
}

// ---------------------------------------------------------------- unattended screenshots

/// <summary>
/// [Debug] AutoScreenshots: once the main menu (or a lobby) is up, fills each sample lobby and captures the stats menu
/// with no input at all, so the UI can be checked while someone else uses the PC. Captures are the game's own final
/// frame (ScreenCapture.CaptureScreenshotAsTexture after WaitForEndOfFrame: 3D, the game's UI and this mod's
/// ScreenSpaceOverlay canvas), never a desktop grab, so they work while the window is unfocused or covered (with
/// Application.runInBackground on; a minimised window may not render).
///
/// Display: from startup the game is kept in a 1920x1080 window (the game applies its own saved display settings a
/// moment after startup; that is undone at once) and the window is sent behind all others without activating it. At
/// the end the game's own display settings are applied again (the window kept at the back) and Unity's saved screen
/// prefs (registry) are put back to their values at startup, so the user's display settings are unchanged. The game's
/// own settings file is never written.
/// </summary>
internal sealed class AutoScreenshots : MonoBehaviour
{
    private const string MainMenuScene = "Main menu";
    private const float SceneTimeoutSeconds = 600f;    // waiting for the main menu / a lobby
    private const float SettleSeconds = 5f;            // after it is up: menus animate in, assets finish loading
    private const float SettingsTimeoutSeconds = 30f;  // the game loading and applying its own settings
    private const float OpenTimeoutSeconds = 60f;      // the menu needs the game's UI font
    private const int WindowW = 1920, WindowH = 1080;

    /// <summary>Unity's own screen prefs (HKCU\Software\&lt;company&gt;\&lt;product&gt;, as "&lt;key&gt;_h&lt;hash&gt;").</summary>
    private static readonly string[] ScreenPrefKeys =
    {
        "Screenmanager Fullscreen mode", "Screenmanager Resolution Width", "Screenmanager Resolution Height",
        "Screenmanager Resolution Window Width", "Screenmanager Resolution Window Height",
        "Screenmanager Resolution Use Native", "Screenmanager Window Position X", "Screenmanager Window Position Y",
        "UnitySelectMonitor",
    };

    /// <summary>True while the run drives the menu (the menu ignores the real pointer meanwhile).</summary>
    public static bool Running { get; private set; }

    private static bool _quitWhenDone;

    /// <summary>[Debug] AutoScreenshotsShowcase: the README screenshots instead of the test samples.</summary>
    public static bool Showcase { get; private set; }

    private static readonly (KnockoutTracker.SampleKind Kind, int Size, string Label)[] Samples =
    {
        (KnockoutTracker.SampleKind.Small, 3, "3"),
        (KnockoutTracker.SampleKind.Small, 6, "6"),
        (KnockoutTracker.SampleKind.Small, 8, "8"),
        (KnockoutTracker.SampleKind.Full, 16, "16"),
        (KnockoutTracker.SampleKind.Large, 6, "big"),
    };

    // Display state.
    private static readonly Dictionary<string, int> PrefsAtStart = new();
    private static string _screenAtStart = "";
    private static bool _forceWindowed;
    private static float _lastWindowRequest = -10f;
    private static int _windowRequests;
    private static bool _sentBack;
    private static int _sentBackCount;
    private static (bool Fullscreen, int W, int H)? _gameDisplay; // what the game's own settings applied
    private static bool _mute;
    private static float _volumeAtStart = 1f;
    private static IntPtr _returnFocus; // -bonkbook-return-focus <hwnd>: the window that had focus before the launch
    private static int _gameApplies;
    private static Harmony? _harmony;

    private string _dir = "";
    private readonly StringBuilder _report = new();
    private int _saved, _failed;
    private bool _finished;
    private string _failure = "";

    public static void Launch(bool quitWhenDone, bool showcase)
    {
        try
        {
            _quitWhenDone = quitWhenDone;
            Showcase = showcase;
            SnapshotDisplay();
            _forceWindowed = true;
            PatchGraphicsApply();
            _volumeAtStart = AudioListener.volume;
            _mute = true;
            _returnFocus = ReturnFocusArg(); // used by SendToBack, once the game's window is up
            var go = new GameObject("BonkBook.AutoScreenshots") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<AutoScreenshots>();
            Plugin.Log.LogWarning($"[DEBUG] AUTO SCREENSHOTS ON: keeping the game in a {WindowW}x{WindowH} window behind other windows; " +
                                  $"waiting for the main menu or a lobby (quit when done: {quitWhenDone}, showcase: {showcase}). Display at start: {_screenAtStart}.");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[DEBUG] Auto screenshots could not start: {e}");
        }
    }

    private void Update()
    {
        if (_mute) KeepMuted();
        if (!_forceWindowed) return;
        try { KeepWindowed(); }
        catch (Exception e)
        {
            _forceWindowed = false;
            Plugin.Log.LogError($"[DEBUG] Auto screenshots: keeping the window failed, stopped trying: {e.Message}");
        }
    }

    private void OnApplicationQuit()
    {
        // Last chance (also when closed by hand mid-run): Unity's screen prefs back to their values at startup.
        _forceWindowed = false;
        if (PrefsAtStart.Count > 0) RestorePrefs(null);
    }

    private IEnumerator Start()
    {
        bool hadBackground = Application.runInBackground;
        var shadingEntry = StatsMenu.Instance?.DebugGridShading;
        bool hadShading = shadingEntry?.Value ?? true;
        var hadCells = StatsModel.Cells;

        // The steps; an error ends them but never skips the restore below.
        var run = Run();
        while (true)
        {
            object? current;
            try
            {
                if (!run.MoveNext()) break;
                current = run.Current;
            }
            catch (Exception e)
            {
                _failure = $"stopped by an error: {e.Message}";
                Plugin.Log.LogError($"[DEBUG] Auto screenshots failed: {e}");
                break;
            }
            yield return current;
        }

        Running = false;
        Step("restore menu", () =>
        {
            if (shadingEntry != null && shadingEntry.Value != hadShading) shadingEntry.Value = hadShading;
            StatsModel.Cells = hadCells;
            StatsModel.Tab = StatsModel.TabLobby;
            StatsMenu.Instance?.Close();
            if (Showcase) ShowHud(true);
        });
        yield return new WaitForSecondsRealtime(0.3f);

        // Display back to the user's settings; not when quitting (that would flash a fullscreen window just before the
        // game closes; Unity's saved screen prefs are put back below either way).
        var target = _quitWhenDone ? null : RestoreTarget();
        _forceWindowed = false;
        Step("unpatch", () => _harmony?.UnpatchSelf());
        if (target != null)
        {
            var (mode, w, h) = target.Value;
            Step($"restore display {mode} {w}x{h}", () => Screen.SetResolution(w, h, mode));
            // The mode switch may raise the window: keep it behind the others (borderless fullscreen stays there).
            float until = Time.realtimeSinceStartup + 8f;
            while (!ScreenIs(mode, w, h) && Time.realtimeSinceStartup < until)
            {
                SendToBack(quiet: true);
                yield return null;
            }
            for (int i = 0; i < 10; i++)
            {
                SendToBack(quiet: true);
                yield return null;
            }
            yield return new WaitForSecondsRealtime(0.5f);
            SendToBack(quiet: false);
            Note($"display restored to {mode} {w}x{h}: now {ScreenNow()}{(ScreenIs(mode, w, h) ? "" : " (NOT matching yet)")}");
        }
        else
        {
            Note(_quitWhenDone ? "display: left as the window (quitting)" : "display: nothing known to restore");
        }
        RestorePrefs(this);
        if (!_quitWhenDone) Step("unmute", () => { _mute = false; AudioListener.volume = _volumeAtStart; MuteFmod(false); });

        WriteDone();
        if (!_quitWhenDone) Application.runInBackground = hadBackground;
        if (_quitWhenDone)
        {
            Plugin.Log.LogWarning("[DEBUG] Auto screenshots done; quitting ([Debug] AutoScreenshotsQuit = true).");
            yield return new WaitForSecondsRealtime(0.5f);
            Application.Quit();
        }
    }

    private IEnumerator Run()
    {
        KeepRendering();
        if (!PrepareDir())
        {
            _failure = "could not create the output folder";
            yield break;
        }

        float deadline = Time.realtimeSinceStartup + SceneTimeoutSeconds;
        while (!SceneLoaded(MainMenuScene) && !ScoreboardInScene())
        {
            if (Time.realtimeSinceStartup > deadline)
            {
                _failure = $"neither the main menu nor a lobby came up within {SceneTimeoutSeconds:0} s";
                yield break;
            }
            KeepRendering();
            yield return new WaitForSecondsRealtime(0.5f);
        }
        Note($"Scene(s): {LoadedScenes()}; lobby scoreboard: {(ScoreboardInScene() ? "yes" : "no")}");
        yield return new WaitForSecondsRealtime(SettleSeconds);

        // The game applies its saved display settings once they are loaded; wait for that (undone by KeepWindowed),
        // then for the window to be in effect.
        float settingsBy = Time.realtimeSinceStartup + SettingsTimeoutSeconds;
        while (_gameApplies == 0 && !GameSettingsReady() && Time.realtimeSinceStartup < settingsBy)
            yield return new WaitForSecondsRealtime(0.25f);
        yield return new WaitForSecondsRealtime(1f);
        float windowBy = Time.realtimeSinceStartup + 10f;
        while (!ScreenIs(FullScreenMode.Windowed, WindowW, WindowH) && Time.realtimeSinceStartup < windowBy) yield return null;
        yield return new WaitForSecondsRealtime(0.5f);
        Note($"display at start: {_screenAtStart}; game's own settings applied {_gameApplies}x " +
             $"({(_gameDisplay is { } g ? $"fullscreen {g.Fullscreen}, {g.W}x{g.H}" : "not seen")}); " +
             $"window requests {_windowRequests}, sent behind other windows {_sentBackCount}x; now {ScreenNow()}, foreground: {IsForeground()}");

        if (Showcase)
        {
            yield return StartCoroutine(RunShowcase());
            _finished = _failure.Length == 0;
            yield break;
        }
        Running = true;

        foreach (var (kind, size, label) in Samples)
        {
            KeepRendering();
            if (!Step($"sample {label}", () => Plugin.Tracker.InjectSampleLobby(kind, size))) continue;
            yield return StartCoroutine(OpenMenu());
            if (!MenuVisible()) yield break;

            yield return StartCoroutine(Shot(StatsModel.TabLobby, CellMode.Both, true, $"lobby-{label}-both"));
            if (label == "6")
            {
                yield return StartCoroutine(Shot(StatsModel.TabLobby, CellMode.Knockouts, true, "lobby-6-kos"));
                yield return StartCoroutine(Shot(StatsModel.TabLobby, CellMode.Both, false, "lobby-6-both-noshading"));
            }
            if (label == "big")
                yield return StartCoroutine(Shot(StatsModel.TabLobby, CellMode.Both, true, "lobby-big-hover", HoverAbbreviated));
            yield return StartCoroutine(Shot(StatsModel.TabRivals, CellMode.Both, true, $"rivals-{label}"));
        }

        yield return StartCoroutine(PeekCheck());

        // Back to the defaults, then the game's own Tab scoreboard (only exists in a lobby).
        Apply(StatsModel.TabLobby, CellMode.Knockouts, StatsMenu.Instance?.DebugGridShading?.Value ?? true);
        Step("close menu", () => StatsMenu.Instance?.Close());
        yield return new WaitForSecondsRealtime(0.5f);
        if (ScoreboardInScene())
        {
            if (Step("show scoreboard", () => ShowScoreboard(true)))
            {
                yield return new WaitForSecondsRealtime(1.5f);
                Note($"scoreboard visible: {ScoreboardVisible()}");
                yield return new WaitForEndOfFrame();
                Capture("scoreboard");
                Step("hide scoreboard", () => ShowScoreboard(false));
            }
        }
        else
        {
            Note("scoreboard: skipped (the Tab scoreboard only exists in a lobby, not at the main menu)");
        }
        _finished = true;
    }

    /// <summary>
    /// Hold and tap of the toggle key, driven through the Runner's own path (StatsMenu.Open(peek) + Runner.DebugHold
    /// standing in for the key), plus Tab: NextTab and the game's Scoreboard.Show() (blocked while the menu is shown).
    /// Leaves the menu closed. Mismatches count as failed steps.
    /// </summary>
    private IEnumerator PeekCheck()
    {
        var menu = StatsMenu.Instance;
        if (menu == null) yield break;
        menu.Close();
        yield return new WaitForSecondsRealtime(0.5f);

        // Hold: shown, not clickable, game input and cursor untouched; Tab switches tabs, the scoreboard stays shut.
        Runner.DebugHold = true;
        menu.Open(peek: true);
        yield return new WaitForSecondsRealtime(0.6f);
        Expect("hold: shown as a peek", menu.Visible && menu.Peeking && !menu.Interactive);
        Expect("hold: not clickable", menu.DebugNative?.DebugClickable == false);
        Expect("hold: game input not paused", !GameInputPaused());
        yield return new WaitForEndOfFrame();
        Capture("peek");
        int tab = StatsModel.Tab;
        menu.NextTab();
        Expect("hold: Tab switched tabs", StatsModel.Tab != tab);
        yield return new WaitForSecondsRealtime(0.3f);
        yield return new WaitForEndOfFrame();
        Capture("peek-tab");
        if (ScoreboardInScene())
        {
            Step("show scoreboard (peek)", () => ShowScoreboard(true));
            yield return new WaitForSecondsRealtime(0.3f);
            Expect("hold: scoreboard kept closed", !ScoreboardVisible());
            Step("hide scoreboard (peek)", () => ShowScoreboard(false));
        }
        Runner.DebugHold = false;
        yield return null;
        yield return null;
        Expect("hold released: closed", !menu.Visible);
        menu.NextTab(); // back to the tab it was on

        // Tap: stays open as the full menu (clickable, game input paused).
        yield return new WaitForSecondsRealtime(0.5f);
        Runner.DebugHold = true;
        menu.Open(peek: true);
        yield return null;
        Runner.DebugHold = false;
        yield return new WaitForSecondsRealtime(0.3f);
        Expect("tap: open as the full menu", menu.Visible && !menu.Peeking && menu.Interactive);
        Expect("tap: clickable", menu.DebugNative?.DebugClickable == true);
        Expect("tap: game input paused", GameInputPaused());
        menu.Close();
        yield return new WaitForSecondsRealtime(0.5f);
        Expect("closed: game input back", !GameInputPaused());
    }

    private void Expect(string what, bool ok)
    {
        if (!ok) _failed++;
        Note($"peek check: {what}: {(ok ? "ok" : "FAILED")}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool GameInputPaused() => (InputManager.CurrentModeMask & InputMode.Paused) != 0;

    /// <summary>Opens the stats menu if it isn't open, retrying until the game's UI font is loaded; sets _failure on timeout.</summary>
    private IEnumerator OpenMenu()
    {
        if (MenuVisible()) yield break;
        float openBy = Time.realtimeSinceStartup + OpenTimeoutSeconds;
        while (!MenuVisible())
        {
            if (Time.realtimeSinceStartup > openBy)
            {
                _failure = $"the stats menu did not open within {OpenTimeoutSeconds:0} s (see the log)";
                yield break;
            }
            Step("open menu", () => StatsMenu.Instance?.Open());
            if (MenuVisible()) break;
            yield return new WaitForSecondsRealtime(1f);
        }
        Note($"sound: {SoundState()}");
        Note($"menu open; theme completeness {StatsMenu.Instance?.DebugNative?.DebugThemeScore}/{NativeTheme.MaxScore} " +
             "(lower than max = some game styles were not found here; see 'Stats menu built' in the log)");
        yield return new WaitForSecondsRealtime(1f); // first open: avatars, fade-in
    }

    // ---------------------------------------------------------------- showcase

    private static readonly (bool Six, int Tab, StatsRange Range, CellMode Cells, string Name)[] ShowcaseShots =
    {
        (true, StatsModel.TabLobby, StatsRange.AllTime, CellMode.Both, "lobby-6-alltime-both"),
        (true, StatsModel.TabLobby, StatsRange.Session, CellMode.Knockouts, "lobby-6-session-kos"),
        (true, StatsModel.TabLobby, StatsRange.Match, CellMode.Both, "lobby-6-match-both"),
        (true, StatsModel.TabLobby, StatsRange.Match, CellMode.Eliminations, "lobby-6-match-elims"),
        (true, StatsModel.TabRivals, StatsRange.AllTime, CellMode.Both, "rivals-alltime"),
        (false, StatsModel.TabLobby, StatsRange.Match, CellMode.Both, "lobby-4-match-both"),
        (false, StatsModel.TabLobby, StatsRange.AllTime, CellMode.Both, "lobby-4-alltime-both"),
    };

    /// <summary>
    /// The README screenshots: hosts an offline lobby (the driving range on the KCP transport, as the game's "Play
    /// offline" does: no Steam/EOS lobby, nobody can find or join it), hides the game's HUD, fills the showcase stats
    /// and captures <see cref="ShowcaseShots"/>.
    /// </summary>
    private IEnumerator RunShowcase()
    {
        if (!Step("host an offline lobby", HostOfflineLobby))
        {
            _failure = "could not host a lobby";
            yield break;
        }
        float by = Time.realtimeSinceStartup + 60f;
        while (!InLobby())
        {
            if (Time.realtimeSinceStartup > by)
            {
                _failure = "the hosted lobby did not come up within 60 s";
                yield break;
            }
            KeepRendering();
            yield return new WaitForSecondsRealtime(0.5f);
        }
        Note($"in the lobby: {LoadedScenes()}");
        yield return new WaitForSecondsRealtime(SettleSeconds); // the player spawns, the camera settles
        Step("hide the HUD", () => ShowHud(false));
        Step("load avatars", () => Note(DebugTools.LoadShowcaseAvatars()));
        Step("Steam avatar check", () => DebugTools.CheckSteamAvatar(Path.Combine(_dir, "steam-avatar-before.png")));
        yield return new WaitForSecondsRealtime(2f); // your Steam avatar arrives asynchronously
        if (!Step("showcase stats", () => Plugin.Tracker.InjectShowcase())) yield break;
        yield return StartCoroutine(OpenMenu());
        if (!MenuVisible()) yield break;
        Running = true;
        foreach (var (six, tab, range, cells, name) in ShowcaseShots)
        {
            Step($"{name}: lobby", () => Plugin.Tracker.ShowcaseLobby(six));
            yield return StartCoroutine(Shot(tab, cells, true, name, range: range));
        }
        Step("Steam avatar check", () => DebugTools.CheckSteamAvatar(Path.Combine(_dir, "steam-avatar-after.png")));
        yield return StartCoroutine(PeekCheck());

        // The game's Tab scoreboard with the 6-player lobby (see ShowcaseScoreboard).
        Step("close menu", () => StatsMenu.Instance?.Close());
        Step("scoreboard: lobby", () => Plugin.Tracker.ShowcaseLobby(six: true));
        _harmony ??= new Harmony(MyPluginInfo.PLUGIN_GUID + ".autoscreenshots");
        if (!Step("scoreboard: players", () => ShowcaseScoreboard.Begin(_harmony, Plugin.Tracker.Match))) yield break;
        // The scoreboard is part of the HUD: show the HUD again (power bar, name tags and button prompts stay hidden),
        // except the marker over your ball.
        Step("HUD", () =>
        {
            GameManager.UnhideUiGroup(UiHidingGroup.HUD);
            HudManager.Show(instant: true);
            Note($"hid {ShowWorldspaceIcons(false)} worldspace icons (ball marker)");
        });
        yield return new WaitForSecondsRealtime(0.5f);
        if (Step("show scoreboard", () => ShowScoreboard(true)))
        {
            yield return new WaitForSecondsRealtime(1.5f);
            yield return new WaitForEndOfFrame();
            Capture("scoreboard");
            Step("hide scoreboard", () => ShowScoreboard(false));
            yield return new WaitForSecondsRealtime(0.5f);
        }
        // The same lobby in the Teams game mode (red: you, Infernus, Abrams; blue: the others). Not a README shot.
        if (Step("scoreboard: teams", () => ShowcaseScoreboard.Begin(_harmony, Plugin.Tracker.Match, teams: true))
            && Step("show scoreboard (teams)", () => ShowScoreboard(true)))
        {
            yield return new WaitForSecondsRealtime(1.5f);
            yield return new WaitForEndOfFrame();
            Capture("scoreboard-teams");
            Step("hide scoreboard (teams)", () => ShowScoreboard(false));
            yield return new WaitForSecondsRealtime(0.5f);
        }
        Step("worldspace icons", () => ShowWorldspaceIcons(true));
        ShowcaseScoreboard.End();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HostOfflineLobby()
    {
        var network = BNetworkManager.singleton;
        network.SetTransport(TransportType.Kcp);
        network.StartHost();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool InLobby() =>
        Mirror.NetworkClient.active && SingletonBehaviour<DrivingRangeManager>.HasInstance &&
        GameManager.LocalPlayerInfo != null && !LoadingScreen.IsVisible;

    /// <summary>The game's HUD, power bar, name tags and button prompts (not its scoreboard, whose look the menu copies).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ShowHud(bool show)
    {
        const UiHidingGroup hud = UiHidingGroup.HUD | UiHidingGroup.PowerBar | UiHidingGroup.NameTags | UiHidingGroup.AllButtonPrompts;
        if (show)
        {
            GameManager.UnhideUiGroup(hud);
            HudManager.Show(instant: true);
        }
        else
        {
            GameManager.HideUiGroup(hud);
            HudManager.Hide(instant: true);
        }
    }

    private static readonly List<GameObject> HiddenIcons = new();

    /// <summary>
    /// The game's worldspace icons (the marker with an arrow over your ball, hole and dispenser icons): hides the active
    /// ones, or shows the hidden ones again. Returns how many.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ShowWorldspaceIcons(bool show)
    {
        if (show)
        {
            foreach (var go in HiddenIcons) if (go != null) go.SetActive(true);
        }
        else
        {
            foreach (var icon in UnityEngine.Object.FindObjectsByType<WorldspaceIconUi>(FindObjectsSortMode.None))
            {
                icon.gameObject.SetActive(false);
                HiddenIcons.Add(icon.gameObject);
            }
        }
        int n = HiddenIcons.Count;
        if (show) HiddenIcons.Clear();
        return n;
    }

    // ---------------------------------------------------------------- capture

    /// <summary>
    /// Sets the menu state, waits until it is shown (rebuilt, faded in), optionally does <paramref name="before"/>
    /// (e.g. a simulated hover), then captures the frame.
    /// </summary>
    private IEnumerator Shot(int tab, CellMode cells, bool shading, string name, Action? before = null,
        StatsRange range = StatsRange.Match)
    {
        if (!Apply(tab, cells, shading, range)) yield break;
        float until = Time.realtimeSinceStartup + 3f;
        int frames = 0;
        while (frames < 3 || (!Settled() && Time.realtimeSinceStartup < until))
        {
            frames++;
            yield return null;
        }
        if (!Settled()) Note($"{name}: menu not settled after 3 s, capturing anyway");
        if (before != null)
        {
            Step($"{name}: prepare", before);
            yield return null;
            yield return null;
        }
        yield return new WaitForSecondsRealtime(0.4f);
        yield return new WaitForEndOfFrame();
        Capture(name);
    }

    /// <summary>Simulated mouse hover over an abbreviated (1000+) player cell, so its exact-value tooltip shows.</summary>
    private void HoverAbbreviated()
    {
        var cell = StatsMenu.Instance?.DebugNative?.DebugHoverAbbreviated();
        Note(cell != null ? $"hovering cell {cell} (row,col)" : "no abbreviated cell to hover");
    }

    /// <summary>Tab, cell mode, shading and range as the buttons would set them (This match = the sample).</summary>
    private bool Apply(int tab, CellMode cells, bool shading, StatsRange range = StatsRange.Match) => Step($"set tab {tab} / {cells} / {range} / shading {shading}", () =>
    {
        StatsModel.Tab = tab;
        StatsModel.Cells = cells;
        StatsModel.Pick(range);
        var menu = StatsMenu.Instance;
        var entry = menu?.DebugGridShading;
        if (entry != null && entry.Value != shading) entry.Value = shading;
        menu?.DebugNative?.DebugRefresh();
    });

    private void Capture(string name)
    {
        Texture2D? tex = null;
        try
        {
            tex = ScreenCapture.CaptureScreenshotAsTexture();
            // The back buffer's alpha is not meaningful; keep the PNG opaque.
            var pixels = tex.GetPixels32();
            bool varied = false;
            var first = pixels.Length > 0 ? pixels[0] : default;
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i].a = 255;
                if (!varied && (pixels[i].r != first.r || pixels[i].g != first.g || pixels[i].b != first.b)) varied = true;
            }
            tex.SetPixels32(pixels);
            var path = Path.Combine(_dir, name + ".png");
            File.WriteAllBytes(path, tex.EncodeToPNG());
            _saved++;
            if (!varied) _failed++;
            Note($"{name}.png ({tex.width}x{tex.height}{(varied ? "" : ", BLANK: one colour only")}; foreground: {IsForeground()})");
        }
        catch (Exception e)
        {
            _failed++;
            Note($"{name}.png FAILED: {e.Message}");
        }
        finally
        {
            if (tex != null) Destroy(tex);
        }
    }

    // ---------------------------------------------------------------- sound

    /// <summary>
    /// Silent while the run lasts: the game plays its sound through FMOD (master bus muted; the game only sets bus
    /// volumes, never the mute) and AudioListener covers any Unity audio. Re-asserted every frame; the game's saved
    /// volume settings are not touched.
    /// </summary>
    private static void KeepMuted()
    {
        try
        {
            AudioListener.volume = 0f;
            MuteFmod(true);
        }
        catch (Exception e)
        {
            _mute = false;
            Plugin.Log.LogWarning($"[DEBUG] Auto screenshots: could not mute the game: {e.Message}");
        }
    }

    /// <summary>For done.txt: the mute as FMOD itself reports it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string SoundState()
    {
        try
        {
            string fmod = "FMOD not initialised";
            if (FMODUnity.RuntimeManager.IsInitialized &&
                FMODUnity.RuntimeManager.StudioSystem.getBus("bus:/", out var bus) == FMOD.RESULT.OK &&
                bus.getMute(out bool muted) == FMOD.RESULT.OK)
                fmod = $"FMOD master bus muted: {muted}";
            return $"{fmod}, AudioListener.volume {AudioListener.volume}";
        }
        catch (Exception e)
        {
            return $"unknown ({e.Message})";
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void MuteFmod(bool muted)
    {
        if (FMODUnity.RuntimeManager.IsInitialized) FMODUnity.RuntimeManager.MuteAllEvents(muted);
    }

    // ---------------------------------------------------------------- display

    private static void SnapshotDisplay()
    {
        _screenAtStart = ScreenNow();
        PrefsAtStart.Clear();
        foreach (var key in ScreenPrefKeys)
            if (PlayerPrefs.HasKey(key)) PrefsAtStart[key] = PlayerPrefs.GetInt(key);
        _screenAtStart += "; Unity prefs: " + PrefsText(PrefsAtStart);
    }

    private static string PrefsText(Dictionary<string, int> prefs)
    {
        if (prefs.Count == 0) return "none";
        var parts = new List<string>();
        foreach (var kv in prefs) parts.Add($"{kv.Key.Replace("Screenmanager ", "")}={kv.Value}");
        return string.Join(", ", parts);
    }

    /// <summary>Keeps a 1920x1080 window (re-requested when anything changed it) and, once it is in effect, sends it to the back.</summary>
    private static void KeepWindowed()
    {
        if (!ScreenIs(FullScreenMode.Windowed, WindowW, WindowH))
        {
            _sentBack = false;
            if (Time.realtimeSinceStartup - _lastWindowRequest < 0.25f) return; // a request is still being applied
            _lastWindowRequest = Time.realtimeSinceStartup;
            _windowRequests++;
            if (_windowRequests <= 10)
                Plugin.Log.LogInfo($"[DEBUG] Auto screenshots: display is {ScreenNow()}, requesting a {WindowW}x{WindowH} window ({_windowRequests}).");
            Screen.SetResolution(WindowW, WindowH, FullScreenMode.Windowed);
            return;
        }
        if (!_sentBack && Time.realtimeSinceStartup - _lastWindowRequest > 0.25f)
        {
            _sentBack = true;
            if (SendToBack()) _sentBackCount++;
        }
    }

    private static void PatchGraphicsApply()
    {
        try
        {
            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID + ".autoscreenshots");
            PatchGraphicsApplyCore(_harmony);
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[DEBUG] Auto screenshots: could not hook the game's display settings ({e.Message}); the window is still re-checked every frame.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PatchGraphicsApplyCore(Harmony harmony)
    {
        var target = AccessTools.Method(typeof(GameSettings.GraphicsSettings), nameof(GameSettings.GraphicsSettings.Apply));
        harmony.Patch(target, postfix: new HarmonyMethod(typeof(AutoScreenshots), nameof(AfterGraphicsApply)));
    }

    /// <summary>The game applied its display settings: remember them (restored at the end) and keep our window.</summary>
    private static void AfterGraphicsApply(GameSettings.GraphicsSettings __instance)
    {
        try
        {
            _gameApplies++;
            _gameDisplay = (__instance.fullscreen, __instance.screenWidth, __instance.screenHeight);
            Plugin.Log.LogInfo($"[DEBUG] Auto screenshots: the game applied its display settings (fullscreen {__instance.fullscreen}, " +
                               $"{__instance.screenWidth}x{__instance.screenHeight}); keeping the {WindowW}x{WindowH} window.");
            if (_forceWindowed)
            {
                _lastWindowRequest = Time.realtimeSinceStartup;
                _sentBack = false;
                Screen.SetResolution(WindowW, WindowH, FullScreenMode.Windowed); // the last request this frame wins
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[DEBUG] Auto screenshots: display settings hook failed: {e.Message}");
        }
    }

    /// <summary>
    /// What to restore: the game's own settings as it applied them (that is what it applies on every start), with
    /// Unity's saved fullscreen mode when both are fullscreen; without them, Unity's saved prefs.
    /// </summary>
    private static (FullScreenMode Mode, int W, int H)? RestoreTarget()
    {
        PrefsAtStart.TryGetValue("Screenmanager Fullscreen mode", out int savedMode);
        bool haveSavedMode = PrefsAtStart.ContainsKey("Screenmanager Fullscreen mode");
        if (_gameDisplay is { } g && g.W > 0 && g.H > 0)
        {
            var mode = !g.Fullscreen ? FullScreenMode.Windowed
                : haveSavedMode && savedMode is 0 or 1 ? (FullScreenMode)savedMode : FullScreenMode.FullScreenWindow;
            return (mode, g.W, g.H);
        }
        if (haveSavedMode && PrefsAtStart.TryGetValue("Screenmanager Resolution Width", out int w) &&
            PrefsAtStart.TryGetValue("Screenmanager Resolution Height", out int h) && w > 0 && h > 0)
            return ((FullScreenMode)savedMode, w, h);
        return null;
    }

    /// <summary>Puts Unity's screen prefs (registry) back to their values at startup and saves them.</summary>
    private static void RestorePrefs(AutoScreenshots? run)
    {
        try
        {
            var changed = new Dictionary<string, int>();
            foreach (var kv in PrefsAtStart)
            {
                int now = PlayerPrefs.GetInt(kv.Key, int.MinValue);
                if (now != kv.Value) changed[kv.Key] = now;
                PlayerPrefs.SetInt(kv.Key, kv.Value);
            }
            PlayerPrefs.Save();
            string text = changed.Count == 0
                ? "Unity screen prefs unchanged from startup (saved again as they were)"
                : $"Unity screen prefs had changed ({PrefsText(changed)}); put back to the startup values ({PrefsText(PrefsAtStart)})";
            if (run != null) run.Note(text);
            else Plugin.Log.LogInfo($"[DEBUG] Auto screenshots: {text}");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[DEBUG] Auto screenshots: could not restore Unity's screen prefs: {e.Message}");
        }
    }

    private static bool ScreenIs(FullScreenMode mode, int w, int h) =>
        Screen.fullScreenMode == mode && Screen.width == w && Screen.height == h;

    private static string ScreenNow() => $"{Screen.fullScreenMode} {Screen.width}x{Screen.height}";

    private static bool GameSettingsReady()
    {
        try { return GameSettingsInitialized(); }
        catch (Exception) { return true; } // can't tell: don't wait
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool GameSettingsInitialized() => GameSettings.IsInitialized;

    // Win32: our own top-level Unity window, moved to the bottom of the z-order without activating it (not
    // minimised: a minimised window doesn't render).
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();

    private static readonly IntPtr HwndBottom = new(1);
    private const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoActivate = 0x0010;
    private static IntPtr _window;
    private static EnumWindowsProc? _enumCallback; // kept alive while native code calls it

    private static IntPtr OwnWindow()
    {
        if (_window != IntPtr.Zero) return _window;
        if (Application.platform != RuntimePlatform.WindowsPlayer) return IntPtr.Zero;
        uint pid = GetCurrentProcessId();
        IntPtr found = IntPtr.Zero;
        var name = new StringBuilder(64);
        _enumCallback = (hWnd, _) =>
        {
            GetWindowThreadProcessId(hWnd, out uint owner);
            if (owner != pid || !IsWindowVisible(hWnd)) return true;
            name.Length = 0;
            GetClassName(hWnd, name, name.Capacity);
            if (name.ToString() != "UnityWndClass") return true;
            found = hWnd;
            return false;
        };
        EnumWindows(_enumCallback, IntPtr.Zero);
        _window = found;
        return found;
    }

    private static bool SendToBack(bool quiet = false)
    {
        try
        {
            var hWnd = OwnWindow();
            if (hWnd == IntPtr.Zero)
            {
                Plugin.Log.LogWarning("[DEBUG] Auto screenshots: game window not found; it stays where it is.");
                return false;
            }
            bool ok = SetWindowPos(hWnd, HwndBottom, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate);
            if (!ok) _window = IntPtr.Zero; // look it up again next time
            if (!quiet) Plugin.Log.LogInfo($"[DEBUG] Auto screenshots: window sent behind other windows ({(ok ? "ok" : "SetWindowPos failed")}).");
            ReturnFocus(hWnd);
            return ok;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[DEBUG] Auto screenshots: could not send the window back: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// A newly started game gets the focus. If the launcher passed the window that had it before
    /// (-bonkbook-return-focus &lt;hwnd&gt;), hand it back while we are the foreground window (only the foreground
    /// process may do that).
    /// </summary>
    private static void ReturnFocus(IntPtr own)
    {
        if (_returnFocus == IntPtr.Zero || GetForegroundWindow() != own || !IsWindow(_returnFocus)) return;
        bool ok = SetForegroundWindow(_returnFocus);
        Plugin.Log.LogInfo($"[DEBUG] Auto screenshots: focus handed back to window 0x{_returnFocus.ToInt64():X} " +
                           $"({(ok ? "ok" : "SetForegroundWindow failed")}; game in front now: {GetForegroundWindow() == own}).");
    }

    private static IntPtr ReturnFocusArg()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i + 1 < args.Length; i++)
            if (args[i] == "-bonkbook-return-focus" && long.TryParse(args[i + 1], out long h))
                return new IntPtr(h);
        return IntPtr.Zero;
    }

    private static string IsForeground()
    {
        try
        {
            var hWnd = OwnWindow();
            return hWnd == IntPtr.Zero ? "unknown" : GetForegroundWindow() == hWnd ? "yes" : "no";
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    // ---------------------------------------------------------------- output and helpers

    private bool PrepareDir()
    {
        try
        {
            _dir = Path.Combine(Paths.BepInExRootPath, "BonkBook-screens", $"auto-{DateTime.Now:yyyyMMdd-HHmmss}");
            Directory.CreateDirectory(_dir);
            Plugin.Log.LogInfo($"[DEBUG] Auto screenshots to {_dir}");
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[DEBUG] Auto screenshots: could not create the folder: {e.Message}");
            return false;
        }
    }

    private void WriteDone()
    {
        if (_dir.Length == 0) return;
        try
        {
            string status = _finished && _failed == 0 ? "OK" : _finished ? "DONE WITH ERRORS" : "FAILED";
            if (!_finished && _failure.Length == 0) _failure = "stopped early (see the log)";
            var text = new StringBuilder();
            text.AppendLine($"{status}: {_saved} captures, {_failed} failed{(_failure.Length > 0 ? " - " + _failure : "")}");
            text.AppendLine($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} (Debug), {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            text.Append(_report);
            File.WriteAllText(Path.Combine(_dir, "done.txt"), text.ToString(), new UTF8Encoding(false));
            Plugin.Log.LogInfo($"[DEBUG] Auto screenshots {status}: {_saved} captures, {_failed} failed{(_failure.Length > 0 ? " - " + _failure : "")}. {_dir}");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[DEBUG] Auto screenshots: could not write done.txt: {e.Message}");
        }
    }

    private void Note(string line)
    {
        _report.AppendLine(line);
        Plugin.Log.LogInfo($"[DEBUG] Auto screenshots: {line}");
    }

    private bool Step(string what, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e)
        {
            _failed++;
            Note($"{what} FAILED: {e.Message}");
            return false;
        }
    }

    /// <summary>The game may change it; keep rendering while unfocused or behind other windows.</summary>
    private static void KeepRendering()
    {
        if (!Application.runInBackground) Application.runInBackground = true;
    }

    private static bool MenuVisible() => StatsMenu.Instance != null && StatsMenu.Instance.Visible;

    private static bool Settled() => StatsMenu.Instance?.DebugNative?.DebugSettled ?? false;

    private static bool SceneLoaded(string name)
    {
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            var s = SceneManager.GetSceneAt(i);
            if (s.isLoaded && s.name == name) return true;
        }
        return false;
    }

    private static string LoadedScenes()
    {
        var names = new List<string>();
        for (int i = 0; i < SceneManager.sceneCount; i++) names.Add(SceneManager.GetSceneAt(i).name);
        return string.Join(", ", names);
    }

    private static bool ScoreboardInScene()
    {
        try { return ScoreboardInstance(); }
        catch (Exception) { return false; }
    }

    private static bool ScoreboardVisible()
    {
        try { return ScoreboardIsVisible(); }
        catch (Exception) { return false; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ScoreboardInstance() => SingletonBehaviour<Scoreboard>.HasInstance;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ScoreboardIsVisible() => Scoreboard.IsVisible;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ShowScoreboard(bool show)
    {
        if (show) Scoreboard.Show();
        else Scoreboard.Hide();
    }
}
#endif
