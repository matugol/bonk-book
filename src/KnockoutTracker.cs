using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace KnockoutStats;

/// <summary>Personal totals (local player only).</summary>
public class StatTotals
{
    public int KnockoutsDealt { get; set; }
    public int KnockoutsReceived { get; set; }
    /// <summary>Knocked out with nobody credited (environment, traffic, own ball...).</summary>
    public int SelfKnockouts { get; set; }
    public int EliminationsDealt { get; set; }
    /// <summary>Eliminated (out of bounds, water, ...) with another player credited.</summary>
    public int EliminationsReceived { get; set; }
    /// <summary>Eliminated with nobody credited.</summary>
    public int SelfEliminations { get; set; }
    /// <summary>The game's "matches" are individual holes: counted once per hole that reaches tee-off.</summary>
    public int MatchesPlayed { get; set; }

    public void Add(StatTotals other)
    {
        KnockoutsDealt += other.KnockoutsDealt;
        KnockoutsReceived += other.KnockoutsReceived;
        SelfKnockouts += other.SelfKnockouts;
        EliminationsDealt += other.EliminationsDealt;
        EliminationsReceived += other.EliminationsReceived;
        SelfEliminations += other.SelfEliminations;
        MatchesPlayed += other.MatchesPlayed;
    }

    [JsonIgnore]
    public bool IsZero => KnockoutsDealt == 0 && KnockoutsReceived == 0 && SelfKnockouts == 0 && EliminationsDealt == 0 &&
                          EliminationsReceived == 0 && SelfEliminations == 0 && MatchesPlayed == 0;
}

/// <summary>Head-to-head counters between the local player and one opponent.</summary>
public class OpponentStats
{
    public string LastKnownName { get; set; } = "";
    public int KnockedOutByMe { get; set; }
    public int KnockedMeOut { get; set; }
    public int EliminatedByMe { get; set; }
    public int EliminatedMe { get; set; }
    /// <summary>Holes (the game's "matches") that ended with both of you in the lobby (schema 3+; older data = 0).</summary>
    public int HolesTogether { get; set; }
    /// <summary>Courses that ended with both of you in the lobby (schema 3+; older data = 0).</summary>
    public int MatchesTogether { get; set; }
    public DateTime LastSeenUtc { get; set; }

    [JsonIgnore]
    public int TotalInteractions => KnockedOutByMe + KnockedMeOut + EliminatedByMe + EliminatedMe;

    public void Add(OpponentStats other)
    {
        KnockedOutByMe += other.KnockedOutByMe;
        KnockedMeOut += other.KnockedMeOut;
        EliminatedByMe += other.EliminatedByMe;
        EliminatedMe += other.EliminatedMe;
        HolesTogether += other.HolesTogether;
        MatchesTogether += other.MatchesTogether;
        if (other.LastSeenUtc > LastSeenUtc)
        {
            LastSeenUtc = other.LastSeenUtc;
            if (!string.IsNullOrEmpty(other.LastKnownName)) LastKnownName = other.LastKnownName;
        }
        if (string.IsNullOrEmpty(LastKnownName)) LastKnownName = other.LastKnownName;
    }
}

/// <summary>
/// Lobby-wide counter for one directed pair of players (attacker → victim), neither of whom is the local player.
/// Events involving the local player live in <see cref="StatsView.Opponents"/> and are combined with these by the UI.
/// </summary>
public class PairStats
{
    public string Attacker { get; set; } = "";
    public string Victim { get; set; } = "";
    public int Knockouts { get; set; }
    public int Eliminations { get; set; }
    public DateTime LastSeenUtc { get; set; }

    public void Add(PairStats other)
    {
        Knockouts += other.Knockouts;
        Eliminations += other.Eliminations;
        if (other.LastSeenUtc > LastSeenUtc) LastSeenUtc = other.LastSeenUtc;
    }
}

/// <summary>One view of the stats (session or all-time).</summary>
public class StatsView
{
    public StatTotals Totals { get; set; } = new();

    /// <summary>Keyed by "steam:&lt;id&gt;", "eos:&lt;puid&gt;" or "name:&lt;name&gt;" (see <see cref="PlayerIdentity"/>).</summary>
    public Dictionary<string, OpponentStats> Opponents { get; set; } = new();

    /// <summary>Lobby-wide events between two other players (schema 2+). Your own events are in <see cref="Opponents"/>.</summary>
    public List<PairStats> Pairs { get; set; } = new();

    /// <summary>Last known display name per identity key, for keys seen in <see cref="Pairs"/>.</summary>
    public Dictionary<string, string> Names { get; set; } = new();

    [JsonIgnore]
    private Dictionary<(string, string), PairStats>? _pairIndex;

    private Dictionary<(string, string), PairStats> PairIndex
    {
        get
        {
            if (_pairIndex == null) RebuildPairIndex();
            return _pairIndex!;
        }
    }

    public PairStats GetPair(in ResolvedPlayer attacker, in ResolvedPlayer victim)
    {
        var id = (attacker.Key, victim.Key);
        if (!PairIndex.TryGetValue(id, out var p))
        {
            p = new PairStats { Attacker = attacker.Key, Victim = victim.Key };
            Pairs.Add(p);
            PairIndex[id] = p;
        }
        p.LastSeenUtc = DateTime.UtcNow;
        Names[attacker.Key] = attacker.Name;
        Names[victim.Key] = victim.Name;
        return p;
    }

    public bool TryGetPair(string attackerKey, string victimKey, out PairStats? pair) =>
        PairIndex.TryGetValue((attackerKey, victimKey), out pair);

    /// <summary>Best known display name for a key (pair names, then personal opponents), or null.</summary>
    public string? NameOf(string key)
    {
        if (Names.TryGetValue(key, out var n) && !string.IsNullOrEmpty(n)) return n;
        if (Opponents.TryGetValue(key, out var o) && !string.IsNullOrEmpty(o.LastKnownName)) return o.LastKnownName;
        return null;
    }

    /// <summary>Rebuild the (attacker, victim) index, folding duplicate pairs and dropping invalid/self pairs.</summary>
    private void RebuildPairIndex()
    {
        var index = new Dictionary<(string, string), PairStats>();
        var kept = new List<PairStats>(Pairs.Count);
        foreach (var p in Pairs)
        {
            if (p == null || string.IsNullOrEmpty(p.Attacker) || string.IsNullOrEmpty(p.Victim) || p.Attacker == p.Victim)
                continue;
            var id = (p.Attacker, p.Victim);
            if (index.TryGetValue(id, out var existing)) existing.Add(p);
            else
            {
                index[id] = p;
                kept.Add(p);
            }
        }
        Pairs = kept;
        _pairIndex = index;
    }

    public OpponentStats GetOpponent(in ResolvedPlayer player)
    {
        if (!Opponents.TryGetValue(player.Key, out var o))
        {
            o = new OpponentStats();
            Opponents[player.Key] = o;
        }
        o.LastKnownName = player.Name;
        o.LastSeenUtc = DateTime.UtcNow;
        return o;
    }

    /// <summary>Fold <paramref name="oldKey"/> into <paramref name="newKey"/>. Returns true if anything changed.</summary>
    public bool Merge(string oldKey, string newKey)
    {
        if (oldKey == newKey) return false;
        bool changed = false;

        if (Opponents.TryGetValue(oldKey, out var old))
        {
            Opponents.Remove(oldKey);
            if (Opponents.TryGetValue(newKey, out var target)) target.Add(old);
            else Opponents[newKey] = old;
            changed = true;
        }

        bool pairsChanged = false;
        foreach (var p in Pairs)
        {
            if (p.Attacker == oldKey) { p.Attacker = newKey; pairsChanged = true; }
            if (p.Victim == oldKey) { p.Victim = newKey; pairsChanged = true; }
        }
        if (pairsChanged) RebuildPairIndex(); // folds pairs that now collide

        if (Names.TryGetValue(oldKey, out var name))
        {
            Names.Remove(oldKey);
            if (!Names.ContainsKey(newKey)) Names[newKey] = name;
            changed = true;
        }
        return changed | pairsChanged;
    }

    [JsonIgnore]
    public bool IsEmpty => Totals.IsZero && Opponents.Count == 0 && Pairs.Count == 0;

    /// <summary>Add copies of everything in <paramref name="other"/> (used to put this launch's events on top of a cloud copy).</summary>
    public void AddFrom(StatsView other)
    {
        Totals.Add(other.Totals);
        foreach (var kv in other.Opponents)
        {
            if (kv.Value == null) continue;
            if (!Opponents.TryGetValue(kv.Key, out var o))
            {
                o = new OpponentStats();
                Opponents[kv.Key] = o;
            }
            o.Add(kv.Value);
        }
        foreach (var p in other.Pairs)
        {
            if (p == null || string.IsNullOrEmpty(p.Attacker) || string.IsNullOrEmpty(p.Victim)) continue;
            if (!PairIndex.TryGetValue((p.Attacker, p.Victim), out var mine))
            {
                mine = new PairStats { Attacker = p.Attacker, Victim = p.Victim };
                Pairs.Add(mine);
                PairIndex[(p.Attacker, p.Victim)] = mine;
            }
            mine.Add(p);
        }
        foreach (var kv in other.Names)
            if (!string.IsNullOrEmpty(kv.Value)) Names[kv.Key] = kv.Value; // this launch's names are the newest
    }

    public void Normalize()
    {
        Totals ??= new StatTotals();
        Opponents ??= new Dictionary<string, OpponentStats>();
        Pairs ??= new List<PairStats>();
        Names ??= new Dictionary<string, string>();
        var nullKeys = new List<string>();
        foreach (var kv in Opponents)
            if (kv.Value == null) nullKeys.Add(kv.Key);
        foreach (var k in nullKeys) Opponents.Remove(k);
        RebuildPairIndex();
    }
}

/// <summary>The persisted file (all-time stats + identity aliases).</summary>
public class PersistedStats : StatsView
{
    /// <summary>
    /// 1 = personal stats only (0.1.x). 2 = adds lobby-wide <see cref="StatsView.Pairs"/> and <see cref="StatsView.Names"/>.
    /// 3 = adds <see cref="OpponentStats.HolesTogether"/> / <see cref="OpponentStats.MatchesTogether"/> (0 for older data).
    /// </summary>
    public const int CurrentSchemaVersion = 3;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>
    /// When this copy was last written (UTC). Also the save timestamp compared between the local file and the Steam Cloud
    /// copy on start: the newer one wins.
    /// </summary>
    public DateTime LastSavedUtc { get; set; }

    /// <summary>EOS product user id → SteamID64, so eos: entries can be merged into steam: entries later.</summary>
    public Dictionary<string, string> SteamIdByPuid { get; set; } = new();
}

/// <summary>
/// Records knockout/elimination events (personal: involving the local player; lobby-wide: between any two other
/// players) and persists them as JSON under BepInEx/config.
/// </summary>
public class KnockoutTracker
{
    private enum EventKind { Knockout, SelfKnockout, Elimination, SelfElimination }

    private const float DuplicateWindowSeconds = 0.25f;
    private const float SaveIntervalSeconds = 5f;
    private const float IdentityPollSeconds = 2f;

    /// <summary>Normal stats file.</summary>
    public static readonly string DefaultSavePath =
        Path.Combine(Paths.ConfigPath, MyPluginInfo.PLUGIN_GUID + ".stats.json");

    /// <summary>Stats file used when [Debug] EnableDebugKeys is on, so injected events never touch real stats.</summary>
    public static readonly string DebugSavePath =
        Path.Combine(Paths.ConfigPath, MyPluginInfo.PLUGIN_GUID + ".stats.debug.json");

    public string SavePath { get; }

    public StatsView Session { get; } = new();
    public PersistedStats AllTime { get; private set; } = new();

    /// <summary>
    /// The current course (first tee to final results; the game's "matches" are single holes). Not persisted. Reset when
    /// a course starts (or when joining one in progress); kept after it ends until the next one starts or you leave.
    /// </summary>
    public StatsView Match { get; private set; } = new();

    /// <summary>A course is being played (see <see cref="UpdateCourseState"/>).</summary>
    public bool CourseActive { get; private set; }

    /// <summary>True while a course is active (debug: also after Ctrl+F7 filled sample match data).</summary>
    public bool InMatch => CourseActive || _debugMatch;

    /// <summary>Debug only: fake players treated as present in the lobby (Ctrl+F7).</summary>
    public List<ResolvedPlayer> DebugLobby { get; } = new();

    /// <summary>Incremented on every change; lets the UI cache sorted lists.</summary>
    public int Version { get; private set; }

    private bool _dirty;
    private float _lastSaveTime;

    // Steam Cloud (null/off in debug mode). Nothing is written to the cloud before the first reconcile.
    private readonly SteamCloud? _cloud;
    private bool _cloudReconciled;
    private string? _cloudPending;          // newest saved compact JSON not yet written to the cloud (rate limit)
    private float _lastCloudWrite = -1000f;
    private bool _cloudFlushFailLogged, _trimLogged;
    private int _lastTrimDrop;              // items dropped by the last trimmed cloud copy (starting guess next time)
    /// <summary>LastSavedUtc of the local file as loaded (MinValue = none). Saves before the cloud sync don't move it.</summary>
    private DateTime _localSavedUtc = DateTime.MinValue;
    /// <summary>[Storage] CloudSyncedHere: this PC has synced with Steam Cloud before (see <see cref="ReconcileCloud"/>).</summary>
    private readonly ConfigEntry<bool>? _cloudSyncedHere;
    private bool _localFileAtLoad;
    private float _lastPollTime;
    private bool _matchCounted;
    private bool _holePlayed; // this hole was added to Holes Played (not the driving range)

    // course lifecycle (see UpdateCourseState)
    private bool _startPending;   // RpcInformStartingCourse seen; Match already reset for it
    private bool _endedLatch;     // RpcInformEndingCourse seen; ignore the course scene until we leave it
    private bool _wasConnected;
    private bool _debugMatch;
    private bool _courseStateBroken;

    /// <summary>Recent events (kind, direction+keys, time) for the duplicate filter.</summary>
    private readonly List<(EventKind Kind, string Key, float Time)> _recent = new();

    public KnockoutTracker(string savePath, SteamCloud? cloud = null, ConfigEntry<bool>? cloudSyncedHere = null)
    {
        SavePath = savePath;
        _cloud = cloud;
        _cloudSyncedHere = cloudSyncedHere;
        PlayerIdentity.KeyUpgraded += OnKeyUpgraded;
        PlayerIdentity.SteamIdLearned += OnSteamIdLearned;
    }

    // ---------------------------------------------------------------- events from patches

    public void OnKnockout(ulong attacker, ulong victim) => OnVersus(EventKind.Knockout, attacker, victim);

    public void OnElimination(ulong attacker, ulong victim) => OnVersus(EventKind.Elimination, attacker, victim);

    public void OnSelfKnockout(ulong player) => OnSelf(EventKind.SelfKnockout, player);

    public void OnSelfElimination(ulong player) => OnSelf(EventKind.SelfElimination, player);

    private void OnVersus(EventKind kind, ulong attacker, ulong victim)
    {
        if (!CanRecord(kind, out ulong local)) return;
        if (attacker == victim)
        {
            Plugin.Log.LogDebug($"Ignored {kind} with identical attacker and victim ({attacker}).");
            return;
        }

        // The game itself does not count knockouts on teammates (CourseManager.InformPlayerKnockedOutInternal).
        // Eliminations are counted by the game regardless of team, so we mirror that and only filter knockouts.
        // Same rule for personal and lobby-wide events.
        if (kind == EventKind.Knockout && AreTeammates(attacker, victim))
        {
            Plugin.Log.LogDebug($"Ignored knockout {attacker} -> {victim}: teammates.");
            return;
        }

        if (attacker == local || victim == local)
        {
            bool iAmAttacker = attacker == local;
            var opponent = PlayerIdentity.Resolve(iAmAttacker ? victim : attacker);
            RecordVersus(kind, iAmAttacker, opponent, injected: false);
            return;
        }

        // Lobby-wide: every client receives every InfoFeed RPC, so events between two other players are seen too.
        var a = PlayerIdentity.Resolve(attacker);
        var v = PlayerIdentity.Resolve(victim);
        RecordPair(kind, a, v, injected: false);
    }

    private void OnSelf(EventKind kind, ulong player)
    {
        if (!CanRecord(kind, out ulong local)) return;
        if (player != local)
        {
            Plugin.Log.LogDebug($"Ignored {kind} of {player}: not you ({local}).");
            return;
        }
        RecordSelf(kind, injected: false);
    }

    // ---------------------------------------------------------------- shared recording (post identity resolution)
    // Both the InfoFeed hooks and the debug hotkeys end up here, so dedupe, bookkeeping, save debounce
    // and UI refresh are exercised identically.

    private void RecordVersus(EventKind kind, bool iAmAttacker, ResolvedPlayer opponent, bool injected)
    {
        string label = kind == EventKind.Knockout ? "KO" : "Elim";
        string desc = iAmAttacker
            ? $"{label}: You -> {opponent.Name} [{opponent.Key}]"
            : $"{label}: {opponent.Name} -> You [{opponent.Key}]";

        if (IsDuplicate(kind, (iAmAttacker ? "out>" : "in<") + opponent.Key, desc, injected)) return;

        Apply(view =>
        {
            var o = view.GetOpponent(opponent);
            var t = view.Totals;
            if (kind == EventKind.Knockout)
            {
                if (iAmAttacker) { t.KnockoutsDealt++; o.KnockedOutByMe++; }
                else { t.KnockoutsReceived++; o.KnockedMeOut++; }
            }
            else
            {
                if (iAmAttacker) { t.EliminationsDealt++; o.EliminatedByMe++; }
                else { t.EliminationsReceived++; o.EliminatedMe++; }
            }
        });

        Plugin.Log.LogInfo(Prefix(injected) + desc);
    }

    private void RecordSelf(EventKind kind, bool injected)
    {
        string desc = kind == EventKind.SelfKnockout ? "Self KO: You" : "Self elim: You";
        if (IsDuplicate(kind, "self", desc, injected)) return;

        Apply(view =>
        {
            if (kind == EventKind.SelfKnockout) view.Totals.SelfKnockouts++;
            else view.Totals.SelfEliminations++;
        });
        Plugin.Log.LogInfo(Prefix(injected) + desc);
    }

    /// <summary>Event between two players, neither of them the local player.</summary>
    private void RecordPair(EventKind kind, ResolvedPlayer attacker, ResolvedPlayer victim, bool injected)
    {
        string label = kind == EventKind.Knockout ? "KO" : "Elim";
        string desc = $"Lobby {label}: {attacker.Name} -> {victim.Name} [{attacker.Key} -> {victim.Key}]";
        if (attacker.Key == victim.Key)
        {
            Plugin.Log.LogDebug($"Ignored {desc}: both players resolve to the same key.");
            return;
        }

        if (IsDuplicate(kind, "pair:" + attacker.Key + ">" + victim.Key, desc, injected)) return;

        Apply(view =>
        {
            var p = view.GetPair(attacker, victim);
            if (kind == EventKind.Knockout) p.Knockouts++;
            else p.Eliminations++;
        });
        Plugin.Log.LogInfo(Prefix(injected) + desc);
    }

    private static string Prefix(bool injected) => injected ? "[DEBUG] " : "";

    // ---------------------------------------------------------------- debug injection (F9-F12)

    private static ResolvedPlayer DebugOpponent(string name) => new(PlayerIdentity.DebugPrefix + name, name);

    public void InjectKnockout(bool iAmAttacker, string opponentName)
    {
        Plugin.Log.LogInfo(iAmAttacker
            ? $"[DEBUG] Injecting knockout: You -> {opponentName}"
            : $"[DEBUG] Injecting knockout: {opponentName} -> You");
        RecordVersus(EventKind.Knockout, iAmAttacker, DebugOpponent(opponentName), injected: true);
    }

    public void InjectElimination(bool iAmAttacker, string opponentName)
    {
        Plugin.Log.LogInfo(iAmAttacker
            ? $"[DEBUG] Injecting elimination: You -> {opponentName}"
            : $"[DEBUG] Injecting elimination: {opponentName} -> You");
        RecordVersus(EventKind.Elimination, iAmAttacker, DebugOpponent(opponentName), injected: true);
    }

    /// <summary>Lobby-wide knockout between two fake players (neither is you).</summary>
    public void InjectPairKnockout(string attackerName, string victimName)
    {
        Plugin.Log.LogInfo($"[DEBUG] Injecting lobby knockout: {attackerName} -> {victimName}");
        RecordPair(EventKind.Knockout, DebugOpponent(attackerName), DebugOpponent(victimName), injected: true);
    }

    public void InjectSelfElimination()
    {
        Plugin.Log.LogInfo("[DEBUG] Injecting self elimination: You");
        RecordSelf(EventKind.SelfElimination, injected: true);
    }

    /// <summary>
    /// Hooked to the static CourseManager.MatchStateChanged (fires on every client).
    /// A "match" in this game is one hole. It is counted the first time it reaches TeeOff or Ongoing,
    /// and the latch is reset when the hole ends or a new one starts initializing/overview.
    /// </summary>
    public void OnMatchStateChanged(MatchState previous, MatchState current)
    {
        Plugin.Log.LogDebug($"Match state {previous} -> {current}");

        if (current is MatchState.Initializing or MatchState.HoleOverview or MatchState.TeeOff)
            PlayerIdentity.Prewarm();

        if (current is MatchState.Initializing or MatchState.HoleOverview)
        {
            _matchCounted = false;
            _holePlayed = false;
        }
        else if ((current is MatchState.TeeOff or MatchState.Ongoing) && !_matchCounted)
        {
            _matchCounted = true;
            if (SingletonBehaviour<DrivingRangeManager>.HasInstance)
            {
                Plugin.Log.LogDebug("Match start ignored: driving range.");
            }
            else
            {
                Apply(view => view.Totals.MatchesPlayed++);
                _holePlayed = true;
                Plugin.Log.LogInfo($"Match started (holes played this session: {Session.Totals.MatchesPlayed}).");
            }
        }
        else if (current == MatchState.Ended)
        {
            // Only holes counted in "Holes Played" (reached tee-off while we were there, not the driving range), so
            // HolesTogether never exceeds Holes Played. MatchState.Ended is reached once per hole.
            if (_holePlayed) CountTogether(hole: true);
            _matchCounted = false;
            _holePlayed = false;
            if (_dirty) Save();
        }
    }

    private readonly List<(ulong Guid, ResolvedPlayer Player, bool IsLocal)> _togetherScratch = new();
    private bool _togetherBroken;

    /// <summary>+1 HolesTogether (hole: true) or MatchesTogether for every other player in the lobby right now.</summary>
    private void CountTogether(bool hole)
    {
        if (_togetherBroken) return;
        try
        {
            PlayerIdentity.GetLobbyPlayers(_togetherScratch);
            int n = 0;
            Apply(view =>
            {
                n = 0;
                foreach (var (_, player, isLocal) in _togetherScratch)
                {
                    if (isLocal || string.IsNullOrEmpty(player.Key)) continue;
                    var o = view.GetOpponent(player);
                    if (hole) o.HolesTogether++;
                    else o.MatchesTogether++;
                    n++;
                }
            });
            Plugin.Log.LogInfo($"{(hole ? "Hole" : "Course")} ended with {n} other player(s): {(hole ? "holes" : "matches")} together +1.");
        }
        catch (Exception e)
        {
            _togetherBroken = true;
            Plugin.Log.LogWarning($"Holes/matches together counting disabled ({e.GetType().Name}: {e.Message}).");
        }
    }

    // ---------------------------------------------------------------- helpers

    private static bool CanRecord(EventKind kind, out ulong local)
    {
        local = 0;
        if (SingletonBehaviour<DrivingRangeManager>.HasInstance)
        {
            Plugin.Log.LogDebug($"Ignored {kind}: driving range.");
            return false;
        }
        local = PlayerIdentity.LocalGuid;
        if (local == 0)
        {
            Plugin.Log.LogDebug($"Ignored {kind}: local player not known yet.");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Same kind + same direction + same player(s) within <see cref="DuplicateWindowSeconds"/>. Keeps every event of
    /// the window (not just the last one) so interleaved lobby-wide events can't hide a repeat.
    /// </summary>
    private bool IsDuplicate(EventKind kind, string eventKey, string desc, bool injected)
    {
        float now = Time.realtimeSinceStartup;
        _recent.RemoveAll(e => now - e.Time >= DuplicateWindowSeconds);
        bool dup = false;
        for (int i = 0; i < _recent.Count; i++)
        {
            if (_recent[i].Kind == kind && _recent[i].Key == eventKey)
            {
                dup = true;
                _recent[i] = (kind, eventKey, now); // a burst keeps being filtered
                break;
            }
        }
        if (!dup) _recent.Add((kind, eventKey, now));
        if (dup)
        {
            if (injected) Plugin.Log.LogInfo($"[DEBUG] Ignored duplicate (within {DuplicateWindowSeconds}s): {desc}");
            else Plugin.Log.LogDebug($"Ignored duplicate {desc}.");
        }
        return dup;
    }

    private static bool AreTeammates(ulong a, ulong b)
    {
        return PlayerIdentity.TryGetPlayer(a, out var pa) && PlayerIdentity.TryGetPlayer(b, out var pb)
               && pa!.IsTeammateOf(pb!, excludeSelf: false);
    }

    private void Apply(Action<StatsView> change)
    {
        UpdateCourseState();
        change(Session);
        change(AllTime);
        if (InMatch) change(Match);
        MarkDirty();
    }

    // ---------------------------------------------------------------- course ("match") lifecycle

    /// <summary>Prefix on CourseManager.UserCode_RpcInformStartingCourse (every client, host included).</summary>
    public void OnCourseStarting()
    {
        ResetMatch("course starting");
        _startPending = true;
        _endedLatch = false;
        _debugMatch = false;
        CourseActive = false; // becomes true once the course scene is up (UpdateCourseState)
        Version++; // UI refresh only; nothing to save
    }

    /// <summary>Prefix on CourseManager.UserCode_RpcInformEndingCourse: the course is over, Match data is kept.</summary>
    public void OnCourseEnding()
    {
        // Before CourseActive goes false, so This match gets it too. Only a course we were actually playing.
        if (CourseActive && !_endedLatch) CountTogether(hole: false);
        if (CourseActive) Plugin.Log.LogInfo($"Course ended (this match: {Match.Totals.KnockoutsDealt} KOs dealt / {Match.Totals.KnockoutsReceived} received).");
        CourseActive = false;
        _endedLatch = true;
        _startPending = false;
        _debugMatch = false;
        Version++; // UI refresh only; nothing to save
    }

    private void ResetMatch(string reason)
    {
        bool hadData = Match.Opponents.Count > 0 || Match.Pairs.Count > 0 || Match.Totals.MatchesPlayed > 0;
        Match = new StatsView();
        if (hadData || reason != "left the lobby") Plugin.Log.LogInfo($"Match stats reset ({reason}).");
    }

    /// <summary>
    /// Polled every frame and before every recorded event. State-based so late joins and missed RPCs still work:
    /// a course scene = CourseManager present and no DrivingRangeManager (the lobby is the driving range). Entering one
    /// without a preceding start RPC (joined mid-course) resets Match too. The driving range or the end RPC end the
    /// course; disconnecting (Mirror client inactive) also clears the Match data. Loading screens between holes have
    /// neither manager and change nothing.
    /// </summary>
    public void UpdateCourseState()
    {
        if (_courseStateBroken) return;
        try
        {
            if (!ClientConnected())
            {
                if (_wasConnected)
                {
                    _wasConnected = false;
                    CourseActive = false;
                    _startPending = _endedLatch = false;
                    if (!_debugMatch) ResetMatch("left the lobby");
                    Version++; // UI refresh only; nothing to save
                }
                return;
            }
            _wasConnected = true;

            if (InDrivingRange())
            {
                _endedLatch = false;
                if (CourseActive)
                {
                    CourseActive = false;
                    Plugin.Log.LogInfo("Back in the lobby; match stats kept until the next course starts.");
                    Version++; // UI refresh only; nothing to save
                }
                return;
            }
            if (CourseActive || _endedLatch || !CourseManagerPresent()) return;

            CourseActive = true;
            _debugMatch = false;
            if (!_startPending) ResetMatch("joined a course in progress");
            _startPending = false;
            Plugin.Log.LogInfo("Course started: counting 'This match'.");
            Version++; // UI refresh only; nothing to save
        }
        catch (Exception e)
        {
            _courseStateBroken = true;
            Plugin.Log.LogWarning($"Course detection disabled ({e.GetType().Name}: {e.Message}); 'This match' only follows the course start/end hooks.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ClientConnected() => Mirror.NetworkClient.active;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool InDrivingRange() => SingletonBehaviour<DrivingRangeManager>.HasInstance;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CourseManagerPresent() => SingletonNetworkBehaviour<CourseManager>.HasInstance;

    // ---------------------------------------------------------------- debug: sample lobby (Ctrl+F7)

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

    /// <summary>Debug: the last sample used big numbers (the scoreboard's own row previews 1234 / 567).</summary>
    public bool DebugLargeNumbers { get; private set; }

    private static readonly (string Name, int Dealt, int Received, int ElimDealt, int ElimReceived, int Holes, int Matches)[] LargeRivals =
    {
        ("DebugCloseCall", 103, 99, 12, 9, 212, 24),         // close and established: should win "Closest rivalry"
        ("DebugPunchingBag", 2468, 12, 731, 0, 1530, 170),   // lopsided, you dominate
        ("DebugBully", 37, 1890, 4, 1024, 999, 111),         // lopsided, they dominate
        ("DebugMarathon", 9876, 9512, 2345, 2290, 9999, 1111),
    };

    /// <summary>
    /// Debug only: fake players "in the lobby" plus you, random KOs/eliminations between everyone and holes/matches
    /// together, added to Session and All time; Match is replaced (pressing again re-randomises it).
    /// </summary>
    public void InjectSampleLobby(SampleKind kind = SampleKind.Small)
    {
        var rnd = new System.Random();
        bool large = kind == SampleKind.Large;
        DebugLargeNumbers = kind != SampleKind.Small;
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
        DebugLobby.Clear();
        var players = new ResolvedPlayer?[names.Length + 1]; // [0] = you
        for (int i = 0; i < names.Length; i++)
        {
            var p = DebugOpponent(names[i]);
            DebugLobby.Add(p);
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
            view.Totals.MatchesPlayed += holes;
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
                view.Totals.MatchesPlayed += 9999; // covers the Rivals-only opponents' holes together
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

    private void MarkDirty()
    {
        _dirty = true;
        Version++;
    }

    private void OnKeyUpgraded(string oldKey, string newKey, string name)
    {
        bool changed = Session.Merge(oldKey, newKey) | AllTime.Merge(oldKey, newKey) | Match.Merge(oldKey, newKey);
        if (!changed) return;
        foreach (var view in new[] { Session, AllTime, Match })
        {
            if (view.Opponents.TryGetValue(newKey, out var o)) o.LastKnownName = name;
            if (view.Names.ContainsKey(newKey)) view.Names[newKey] = name;
        }
        Plugin.Log.LogInfo($"Merged stats for {name}: {oldKey} -> {newKey}");
        MarkDirty();
    }

    private void OnSteamIdLearned(string puid, string steamId)
    {
        // The alias map itself lives in AllTime.SteamIdByPuid (already updated) => persist it.
        MarkDirty();
        var eosKey = PlayerIdentity.EosPrefix + puid;
        string name = Session.NameOf(eosKey) ?? AllTime.NameOf(eosKey) ?? steamId;
        OnKeyUpgraded(eosKey, PlayerIdentity.SteamPrefix + steamId, name);
    }

    /// <summary>Called every frame from Runner.Update: identity polling and debounced saving.</summary>
    public void Tick()
    {
        UpdateCourseState();
        float now = Time.realtimeSinceStartup;
        if (now - _lastPollTime >= IdentityPollSeconds)
        {
            _lastPollTime = now;
            try
            {
                if (GameManager.LocalPlayerInfo != null)
                {
                    PlayerIdentity.Prewarm();
                    PlayerIdentity.Poll();
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug($"Identity poll failed: {e.Message}");
            }
        }

        if (_cloud != null && _cloud.PollReady(now)) ReconcileCloud();

        if (_dirty && now - _lastSaveTime >= SaveIntervalSeconds) Save();
        if (_cloudPending != null) FlushCloud(force: false);
    }

    // ---------------------------------------------------------------- persistence

    public void Load()
    {
        try
        {
            _localFileAtLoad = File.Exists(SavePath);
            if (!_localFileAtLoad) return;

            var loaded = ParseStats(File.ReadAllText(SavePath), out int version, out string? error, out _);
            if (loaded == null)
            {
                BackUpAndStartFresh(error ?? "stats file could not be read");
                return;
            }

            if (version < PersistedStats.CurrentSchemaVersion)
            {
                // 1 -> 2 -> 3: purely additive (Pairs + Names start empty; HolesTogether / MatchesTogether start at 0;
                // personal Totals/Opponents/aliases kept as-is).
                // Keep a copy of the old file, then write the upgraded file right away.
                var backup = BackupLocal($"before upgrading it from schema {version}");
                Plugin.Log.LogInfo($"Migrated stats file from schema {version} to {PersistedStats.CurrentSchemaVersion} " +
                                   $"(existing stats kept; {(version < 2 ? "lobby-wide pairs start empty, " : "")}holes/matches together start at 0). " +
                                   (backup != null ? $"Backup: {backup}" : "No backup could be made; upgrading anyway."));
                _dirty = true; // saved on the next Tick
            }
            AllTime = loaded;
            _localSavedUtc = loaded.LastSavedUtc.ToUniversalTime();

            Plugin.Log.LogInfo($"Loaded all-time stats: {AllTime.Opponents.Count} opponents, " +
                               $"{AllTime.Totals.KnockoutsDealt} KOs dealt / {AllTime.Totals.KnockoutsReceived} received, " +
                               $"{AllTime.Pairs.Count} lobby pairs.");
        }
        catch (Exception e)
        {
            BackUpAndStartFresh($"failed to load stats ({e.GetType().Name}: {e.Message})");
        }
        finally
        {
            PlayerIdentity.AttachAliasMap(AllTime.SteamIdByPuid);
            Version++;
        }
    }

    /// <summary>
    /// Parse a stats file (local or cloud). Returns null with <paramref name="error"/> set if it is unusable;
    /// <paramref name="tooNew"/> = written by a newer plugin (schema above ours). Older schemas are upgraded in memory.
    /// </summary>
    private static PersistedStats? ParseStats(string text, out int version, out string? error, out bool tooNew)
    {
        version = 0;
        error = null;
        tooNew = false;
        JObject root;
        try
        {
            root = JObject.Parse(text.TrimStart('\uFEFF'));
        }
        catch (JsonException e)
        {
            error = $"stats file is not valid JSON ({e.Message})";
            return null;
        }

        var v = root.Value<int?>(nameof(PersistedStats.SchemaVersion));
        if (v == null)
        {
            error = "stats file has no SchemaVersion (unknown or pre-release format)";
            return null;
        }
        version = v.Value;
        if (version > PersistedStats.CurrentSchemaVersion)
        {
            tooNew = true;
            error = $"stats file schema {version} is newer than this plugin supports ({PersistedStats.CurrentSchemaVersion})";
            return null;
        }

        var loaded = root.ToObject<PersistedStats>();
        if (loaded == null)
        {
            error = "stats file deserialized to null";
            return null;
        }
        loaded.Normalize();
        loaded.SteamIdByPuid ??= new Dictionary<string, string>();
        loaded.SchemaVersion = PersistedStats.CurrentSchemaVersion;
        FoldAliases(loaded);
        return loaded;
    }

    /// <summary>Fold any eos: entries whose Steam id became known after they were recorded.</summary>
    private static void FoldAliases(PersistedStats stats)
    {
        foreach (var kv in stats.SteamIdByPuid)
            stats.Merge(PlayerIdentity.EosPrefix + kv.Key, PlayerIdentity.SteamPrefix + kv.Value);
    }

    /// <summary>
    /// Once Steam is up: compare the cloud copy with the local file as it was loaded and keep the newer one. Events
    /// recorded this launch before the sync (normally none) are added on top when the cloud copy wins.
    /// Exception: a missing stats file on a PC that has synced before ([Storage] CloudSyncedHere) was deleted on
    /// purpose, which is how stats are reset: the cloud copy is saved as a local backup and replaced by the fresh
    /// stats. A PC that never synced (new PC, wiped config) restores the cloud copy instead.
    /// </summary>
    private void ReconcileCloud()
    {
        _cloudReconciled = true; // also on failure: never retried, local saves go on as normal
        try
        {
            var text = _cloud!.ReadText();
            if (!_cloud.IsReady) return; // a copy we could not read: left untouched, cloud off for this launch
            if (text == null)
            {
                if (File.Exists(SavePath))
                {
                    Plugin.Log.LogInfo($"Steam Cloud: no cloud copy yet; uploading the local stats as '{SteamCloud.FileName}'.");
                    Save();
                }
                else
                {
                    Plugin.Log.LogInfo("Steam Cloud: no stats locally or in the cloud yet; starting fresh (the first save creates both).");
                }
                return;
            }

            var cloudStats = ParseStats(text, out _, out string? error, out bool tooNew);
            if (cloudStats == null)
            {
                if (tooNew)
                {
                    _cloud.Disable($"the cloud copy was written by a newer KnockoutStats ({error}); leaving it untouched");
                    return;
                }
                Plugin.Log.LogWarning($"Steam Cloud: the cloud copy is unusable ({error}); it will be replaced by the local stats.");
                if (File.Exists(SavePath)) Save();
                return;
            }

            if (!_localFileAtLoad && _cloudSyncedHere is { Value: true })
            {
                var saved = WriteBackup(text, "the Steam Cloud copy, before replacing it after the stats file was deleted");
                Plugin.Log.LogInfo("Steam Cloud: the stats file was deleted on this PC after it had synced before, so all-time stats start " +
                                   "fresh and the cloud copy is replaced" + (saved != null ? $" (the old cloud copy is kept as {saved})." : "."));
                Save();
                return;
            }

            var cloudUtc = cloudStats.LastSavedUtc.ToUniversalTime();
            if (cloudUtc > _localSavedUtc)
            {
                BackupLocal("before replacing it with the newer Steam Cloud copy");

                bool sessionEvents = !Session.IsEmpty;
                if (sessionEvents) cloudStats.AddFrom(Session);
                foreach (var kv in AllTime.SteamIdByPuid)
                    if (!cloudStats.SteamIdByPuid.ContainsKey(kv.Key)) cloudStats.SteamIdByPuid[kv.Key] = kv.Value;
                FoldAliases(cloudStats);
                AllTime = cloudStats;
                PlayerIdentity.AttachAliasMap(AllTime.SteamIdByPuid);
                Version++;

                Plugin.Log.LogInfo($"Steam Cloud: the cloud copy is newer (saved {cloudUtc:yyyy-MM-dd HH:mm:ss} UTC vs local " +
                                   $"{(_localSavedUtc == DateTime.MinValue ? "none" : _localSavedUtc.ToString("yyyy-MM-dd HH:mm:ss") + " UTC")}); " +
                                   $"using it: {AllTime.Opponents.Count} opponents, {AllTime.Totals.KnockoutsDealt} KOs dealt / " +
                                   $"{AllTime.Totals.KnockoutsReceived} received" + (sessionEvents ? ", plus this session's events." : "."));
                // Write it locally. Keep the cloud's timestamp (both copies then match) unless this session's events
                // were added, in which case it is a new state that also goes to the cloud.
                Save(toCloud: sessionEvents || _cloud.HasLegacy, stamp: sessionEvents);
            }
            else if (cloudUtc < _localSavedUtc)
            {
                Plugin.Log.LogInfo($"Steam Cloud: the local stats are newer (saved {_localSavedUtc:yyyy-MM-dd HH:mm:ss} UTC vs cloud " +
                                   $"{cloudUtc:yyyy-MM-dd HH:mm:ss} UTC); uploading them.");
                Save();
            }
            else
            {
                Plugin.Log.LogInfo("Steam Cloud: the local and cloud copies match.");
                if (_dirty || _cloud.HasLegacy) Save();
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Steam Cloud: sync failed ({e.GetType().Name}: {e.Message}); carrying on with the local stats.");
        }
        finally
        {
            MarkSyncedHere();
        }
    }

    private void MarkSyncedHere()
    {
        try
        {
            if (_cloud != null && _cloud.IsReady && _cloudSyncedHere is { Value: false }) _cloudSyncedHere.Value = true;
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"Could not store [Storage] CloudSyncedHere: {e.Message}");
        }
    }

    /// <summary>Write the pending cloud copy: gzip, trimmed if it does not fit the budget (see <see cref="SteamCloud.Budget"/>).</summary>
    private void FlushCloud(bool force)
    {
        if (_cloudPending == null || _cloud == null) return;
        float now = Time.realtimeSinceStartup;
        if (!force && now - _lastCloudWrite < SaveIntervalSeconds) return;
        _lastCloudWrite = now;
        var json = _cloudPending;
        _cloudPending = null;
        if (!_cloud.IsReady) return;
        try
        {
            long budget = _cloud.Budget();
            var gz = SteamCloud.Gzip(json);
            if (gz.Length > budget)
            {
                int fullSize = gz.Length;
                var trimmed = TrimForCloud(json, budget, out string summary);
                if (trimmed == null)
                {
                    _cloud.ReportNoRoom(budget, fullSize);
                    return;
                }
                if (!_trimLogged)
                {
                    _trimLogged = true;
                    Plugin.Log.LogWarning($"Steam Cloud: the stats ({fullSize / 1024} KB compressed) are over the cloud budget ({budget / 1024} KB); " +
                                          $"syncing a trimmed copy without {summary}. The local file stays complete.");
                }
                gz = trimmed;
            }
            _cloud.Write(gz, json.Length);
        }
        catch (Exception e)
        {
            if (_cloudFlushFailLogged) return;
            _cloudFlushFailLogged = true;
            Plugin.Log.LogWarning($"Steam Cloud: preparing the cloud copy failed ({e.GetType().Name}: {e.Message}); stats are still saved locally.");
        }
    }

    /// <summary>
    /// A smaller cloud copy that fits <paramref name="budget"/> bytes (gzip), or null if even the minimum does not fit.
    /// Drops lobby pairs first (all of them are between two other players: your own events live in Opponents),
    /// smallest then oldest, then opponents with the fewest interactions (then fewest holes/matches together, oldest).
    /// Totals and identity aliases are always kept. The local file is not affected.
    /// </summary>
    private byte[]? TrimForCloud(string json, long budget, out string summary)
    {
        summary = "";
        var stats = JsonConvert.DeserializeObject<PersistedStats>(json);
        if (stats == null) return null;
        stats.Normalize();
        var pairs = stats.Pairs
            .OrderBy(p => p.Knockouts + p.Eliminations).ThenBy(p => p.LastSeenUtc).ToList();
        var opponents = stats.Opponents
            .OrderBy(kv => kv.Value.TotalInteractions)
            .ThenBy(kv => kv.Value.HolesTogether + kv.Value.MatchesTogether)
            .ThenBy(kv => kv.Value.LastSeenUtc)
            .Select(kv => kv.Key).ToList();
        int total = pairs.Count + opponents.Count;

        byte[] Build(int drop)
        {
            int dropPairs = Math.Min(drop, pairs.Count);
            var keptPairs = pairs.Skip(dropPairs).ToList();
            var droppedOpponents = new HashSet<string>(opponents.Take(drop - dropPairs));
            var pairKeys = new HashSet<string>();
            foreach (var p in keptPairs)
            {
                pairKeys.Add(p.Attacker);
                pairKeys.Add(p.Victim);
            }
            var trimmed = new PersistedStats
            {
                SchemaVersion = stats.SchemaVersion,
                CreatedUtc = stats.CreatedUtc,
                LastSavedUtc = stats.LastSavedUtc,
                Totals = stats.Totals,
                SteamIdByPuid = stats.SteamIdByPuid,
                Opponents = stats.Opponents.Where(kv => !droppedOpponents.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value),
                Pairs = keptPairs,
                Names = stats.Names.Where(kv => pairKeys.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value),
            };
            return SteamCloud.Gzip(JsonConvert.SerializeObject(trimmed, Formatting.None));
        }

        // Smallest drop count that fits. Usually one compression: last time's count is tried first.
        byte[]? best = null;
        int bestDrop = -1, lo = 1, hi = total;
        if (_lastTrimDrop > 0 && _lastTrimDrop <= total)
        {
            var guess = Build(_lastTrimDrop);
            if (guess.Length <= budget)
            {
                best = guess;
                bestDrop = _lastTrimDrop;
                hi = _lastTrimDrop - 1;
                lo = hi + 1; // accept the previous count (may keep a little less than possible; avoids a search every save)
            }
            else lo = _lastTrimDrop + 1;
        }
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            var candidate = Build(mid);
            if (candidate.Length <= budget)
            {
                best = candidate;
                bestDrop = mid;
                hi = mid - 1;
            }
            else lo = mid + 1;
        }
        if (best == null) return null;

        _lastTrimDrop = bestDrop;
        int droppedPairs = Math.Min(bestDrop, pairs.Count);
        summary = $"{droppedPairs} of {pairs.Count} lobby pairs" +
                  (bestDrop > droppedPairs ? $" and {bestDrop - droppedPairs} of {opponents.Count} opponents" : "") +
                  $" ({best.Length / 1024} KB)";
        return best;
    }

    private void BackUpAndStartFresh(string reason)
    {
        AllTime = new PersistedStats();
        PlayerIdentity.AttachAliasMap(AllTime.SteamIdByPuid);
        var backup = BackupLocal("unreadable file, starting fresh", move: true);
        Plugin.Log.LogWarning(backup != null
            ? $"{reason}. Moved it to '{backup}' and starting fresh."
            : $"{reason}. Could not back it up; starting fresh in memory, the file will be overwritten on the next save.");
    }

    private const int BackupsKept = 5;

    /// <summary>
    /// Copy (or move) the stats file to "&lt;file&gt;.yyyyMMdd-HHmmss.bak" before anything other than a normal save
    /// overwrites it (cloud copy wins, schema upgrade, unreadable file), then keep only the newest
    /// <see cref="BackupsKept"/> of these. Returns the backup path, or null (no file / failed; logged).
    /// </summary>
    private string? BackupLocal(string why, bool move = false)
    {
        try
        {
            if (!File.Exists(SavePath)) return null;
            string backup = NewBackupPath();
            if (move) File.Move(SavePath, backup);
            else File.Copy(SavePath, backup);
            Plugin.Log.LogInfo($"Backed up the stats file ({why}): {backup}");
            PruneBackups();
            return backup;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Could not back up the stats file ({why}): {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    private string NewBackupPath()
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string backup = $"{SavePath}.{stamp}.bak";
        for (int i = 2; File.Exists(backup); i++) backup = $"{SavePath}.{stamp}-{i}.bak";
        return backup;
    }

    /// <summary>Write <paramref name="json"/> as a timestamped backup (same naming and pruning as <see cref="BackupLocal"/>).</summary>
    private string? WriteBackup(string json, string why)
    {
        try
        {
            string backup = NewBackupPath();
            File.WriteAllText(backup, json);
            Plugin.Log.LogInfo($"Backed up {why}: {backup}");
            PruneBackups();
            return backup;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Could not back up {why}: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    /// <summary>Delete all but the newest <see cref="BackupsKept"/> timestamped backups of this stats file (older .bak names are left alone).</summary>
    private void PruneBackups()
    {
        try
        {
            var dir = Path.GetDirectoryName(SavePath);
            var name = Path.GetFileName(SavePath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            var pattern = new Regex("^" + Regex.Escape(name) + @"\.(\d{8}-\d{6})(?:-(\d+))?\.bak$");
            var backups = new List<(string Path, string Stamp, int N)>();
            foreach (var f in Directory.GetFiles(dir, name + ".*.bak"))
            {
                var m = pattern.Match(Path.GetFileName(f));
                if (m.Success) backups.Add((f, m.Groups[1].Value, m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 1));
            }
            if (backups.Count <= BackupsKept) return;
            backups.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(b.Stamp, a.Stamp);
                return c != 0 ? c : b.N.CompareTo(a.N);
            });
            for (int i = BackupsKept; i < backups.Count; i++)
            {
                try { File.Delete(backups[i].Path); }
                catch (Exception e) { Plugin.Log.LogDebug($"Could not delete old backup '{backups[i].Path}': {e.Message}"); }
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"Could not prune old stats backups: {e.Message}");
        }
    }

    public void Save() => Save(toCloud: true, stamp: true);

    /// <summary>Write the local file and (once synced, at most every <see cref="SaveIntervalSeconds"/>) the cloud copy.</summary>
    private void Save(bool toCloud, bool stamp)
    {
        _lastSaveTime = Time.realtimeSinceStartup;
        _dirty = false;
        try
        {
            if (stamp || AllTime.LastSavedUtc == default) AllTime.LastSavedUtc = DateTime.UtcNow;
            var json = JsonConvert.SerializeObject(AllTime, Formatting.Indented);
            var tmp = SavePath + ".tmp";
            File.WriteAllText(tmp, json);

            if (File.Exists(SavePath))
            {
                try
                {
                    File.Replace(tmp, SavePath, null);
                }
                catch (Exception e) when (e is PlatformNotSupportedException or IOException or UnauthorizedAccessException)
                {
                    // File.Replace is not available everywhere under Mono; fall back to copy+delete.
                    File.Copy(tmp, SavePath, overwrite: true);
                    File.Delete(tmp);
                }
            }
            else
            {
                File.Move(tmp, SavePath);
            }

            if (toCloud && _cloudReconciled && _cloud != null && _cloud.IsReady)
            {
                _cloudPending = JsonConvert.SerializeObject(AllTime, Formatting.None);
                FlushCloud(force: false);
            }
        }
        catch (Exception e)
        {
            _dirty = true; // retry on the next interval
            Plugin.Log.LogError($"Failed to save stats: {e}");
        }
    }

    /// <summary>On quit: write anything unsaved, including a cloud write still held back by the rate limit.</summary>
    public void SaveIfDirty()
    {
        if (_dirty) Save();
        try
        {
            FlushCloud(force: true);
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Steam Cloud: final write failed ({e.Message}).");
        }
    }
}
