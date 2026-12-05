#if DEBUG
// Everything only the Debug build has (dotnet build -c Debug): the [Debug] EnableDebugKeys config entry, the injection
// hotkeys and screenshot key, the sample lobbies, the debug stats file and the scoreboard hierarchy dumps. The Release
// build compiles none of this; the partial-method hooks it leaves in the other files are removed by the compiler.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using KnockoutStats.Ui;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace KnockoutStats;

internal static class DebugTools
{
    /// <summary>Key prefix of fake players (only ever written to the debug stats file).</summary>
    public const string KeyPrefix = "debug:";

    private const string Alice = "DebugAlice";
    private const string Bob = "DebugBob";

    /// <summary>Stats file used while the debug keys are on, so injected events never touch real stats.</summary>
    public static readonly string SavePath =
        Path.Combine(Paths.ConfigPath, MyPluginInfo.PLUGIN_GUID + ".stats.debug.json");

    /// <summary>[Debug] EnableDebugKeys, read once at startup.</summary>
    public static bool Enabled { get; private set; }

    /// <summary>Fake players treated as present in the lobby (Ctrl+F7).</summary>
    public static List<ResolvedPlayer> Lobby { get; } = new();

    /// <summary>The last sample used big numbers (the scoreboard's own row previews 1234 / 567).</summary>
    public static bool LargeNumbers { get; set; }

    /// <summary>Registers [Debug] EnableDebugKeys (Debug build only). Returns whether the debug keys are on.</summary>
    public static bool Bind(ConfigFile config)
    {
        var keys = config.Bind("Debug", "EnableDebugKeys", false,
            "Debug build only. Uses a separate stats file (...stats.debug.json, never synced to Steam Cloud) and enables " +
            "hotkeys that inject fake events: Ctrl+F8 = DebugAlice KOs DebugBob (lobby-wide, not you), Ctrl+F9 = you KO " +
            "DebugAlice, Ctrl+F10 = DebugBob KOs you, Ctrl+F11 = DebugBob eliminates you, Ctrl+F12 = self elimination, " +
            "Ctrl+F7 = fill a typical sample lobby (3, 6, 8 players incl. you in turn, mostly 0-15 KOs per pair; again = next size, new match data), " +
            "Ctrl+Shift+F7 = the same with big numbers (100-9999) plus big Rivals-only opponents (a close 103-99, lopsided ones), " +
            "Ctrl+Alt+F7 = a 16-player sample lobby (15 fakes + you) with mixed small/large numbers, " +
            "Ctrl+F6 = save a screenshot to BepInEx/KnockoutStats-screens. Also logs the scoreboard row/label hierarchy once.");
        Enabled = keys.Value;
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
            var dir = Path.Combine(Paths.BepInExRootPath, "KnockoutStats-screens");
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

    /// <summary>Footer marker in the stats menu.</summary>
    public static string FooterTag(Color color) =>
        Enabled ? $"   <color={UiKit.Hex(color)}><b>[DEBUG MODE]</b></color>" : "";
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

    private static readonly string[] SampleNames = { "DebugAlice", "DebugBob", "DebugCara", "DebugDan", "DebugEve" };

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
    public void InjectSampleLobby(SampleKind kind = SampleKind.Small)
    {
        var rnd = new System.Random();
        bool large = kind == SampleKind.Large;
        DebugTools.LargeNumbers = kind != SampleKind.Small;
        int Big() => Math.Min(9999, (int)Math.Round(Math.Pow(10.0, 2.0 + rnd.NextDouble() * 2.0))); // ~100-9999, log-spread
        int Small() => rnd.NextDouble() < 0.3 ? 0 : rnd.Next(1, rnd.NextDouble() < 0.25 ? 8 : 4);

        string[] names;
        string sizeNote = "";
        if (kind == SampleKind.Full) names = FullSampleNames;
        else if (kind == SampleKind.Large) names = SampleNames;
        else
        {
            int size = TypicalSampleSizes[_typicalSampleIndex];
            _typicalSampleIndex = (_typicalSampleIndex + 1) % TypicalSampleSizes.Length;
            names = new string[size - 1];
            Array.Copy(FullSampleNames, names, size - 1);
            sizeNote = $"; next Ctrl+F7: {TypicalSampleSizes[_typicalSampleIndex]} players";
        }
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
            {
                for (int v = 0; v < n; v++)
                {
                    if (a == v || kos[a, v] + elims[a, v] == 0) continue;
                    if (a == 0)
                    {
                        var o = view.GetOpponent(players[v]!.Value);
                        o.KnockedOutByMe += kos[a, v];
                        o.EliminatedByMe += elims[a, v];
                        view.Totals.KnockoutsDealt += kos[a, v];
                        view.Totals.EliminationsDealt += elims[a, v];
                    }
                    else if (v == 0)
                    {
                        var o = view.GetOpponent(players[a]!.Value);
                        o.KnockedMeOut += kos[a, v];
                        o.EliminatedMe += elims[a, v];
                        view.Totals.KnockoutsReceived += kos[a, v];
                        view.Totals.EliminationsReceived += elims[a, v];
                    }
                    else
                    {
                        var p = view.GetPair(players[a]!.Value, players[v]!.Value);
                        p.Knockouts += kos[a, v];
                        p.Eliminations += elims[a, v];
                    }
                }
            }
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
                if (seen.Add(f.Key)) result.Add(new LobbyPlayer { Key = f.Key, Name = f.Name });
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

    static partial void DebugOnPopulate(ScoreboardEntry entry)
    {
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
                if (row.Cell == null) continue;
                row.Cell.GetComponent<RectTransform>()?.GetWorldCorners(corners);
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
}
#endif
