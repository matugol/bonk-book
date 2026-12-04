using System;
using System.Collections.Generic;

namespace KnockoutStats;

/// <summary>Which stats a view shows. Match = the current course (first tee to final results).</summary>
public enum StatsRange
{
    Match,
    Session,
    AllTime,
}

/// <summary>What a lobby grid cell shows.</summary>
public enum CellMode
{
    Knockouts,
    Eliminations,
    Both,
}

/// <summary>
/// Menu state shared by the native menu and the simple window (one choice per game launch, not persisted), plus the
/// data shaping both of them use: range selection, lobby grid cells, the all-pairs list, the rivals list and its
/// callouts. Pure data, no UI.
/// </summary>
internal static class StatsModel
{
    public const int TabLobby = 0;
    public const int TabRivals = 1;

    // ---- shared UI state (per launch)
    public static int Tab = TabLobby;
    // Range pick per tab (index = TabLobby / TabRivals), for the rest of the launch; not persisted.
    private static readonly StatsRange[] Picked = { StatsRange.Session, StatsRange.AllTime };
    private static readonly bool[] UserPicked = new bool[2];

    private static int TabIndex => Tab == TabRivals ? TabRivals : TabLobby;

    /// <summary>The active tab's own pick (before the This match fallback).</summary>
    public static StatsRange PickedRange => Picked[TabIndex];
    public static CellMode Cells = CellMode.Both; // not persisted: every launch starts on Both
    public static int RivalSort = -1;        // -1 total interactions, 0 name, 1..5 the number columns
    public static bool RivalDesc = true;
    public static string Search = "";

    public static readonly string[] RangeNames = { "This match", "This session", "All time" };
    public static readonly string[] CellModeNames = { "KOs", "Elims", "Both" };
    public static readonly string[] RivalColumns = { "Player", "You KO'd", "KO'd you", "Net", "You elim'd", "Elim'd you", "Holes", "Matches" };

    public static bool InMatch
    {
        get
        {
            try { return Plugin.Tracker != null && Plugin.Tracker.InMatch; }
            catch (Exception) { return false; }
        }
    }

    /// <summary>
    /// Called when the menu opens: each tab's default unless the user picked one for it this launch. Lobby:
    /// This match in a match, else This session. Rivals: All time.
    /// </summary>
    public static void OnOpen()
    {
        if (!UserPicked[TabLobby]) Picked[TabLobby] = InMatch ? StatsRange.Match : StatsRange.Session;
        if (!UserPicked[TabRivals]) Picked[TabRivals] = StatsRange.AllTime;
    }

    /// <summary>
    /// The range the active tab shows: its own pick, where a picked "This match" falls back to "This session"
    /// outside a match (for every tab).
    /// </summary>
    public static StatsRange Range => PickedRange == StatsRange.Match && !InMatch ? StatsRange.Session : PickedRange;

    /// <summary>User clicked a range button on the active tab. Returns false if it is not available (This match outside a match).</summary>
    public static bool Pick(StatsRange range)
    {
        if (range == StatsRange.Match && !InMatch) return false;
        Picked[TabIndex] = range;
        UserPicked[TabIndex] = true;
        return true;
    }

    public static StatsView View(StatsRange range)
    {
        var t = Plugin.Tracker;
        return range switch
        {
            StatsRange.Match => t.Match,
            StatsRange.AllTime => t.AllTime,
            _ => t.Session,
        };
    }

    public static StatsView CurrentView => View(Range);

    public static string RangeText(StatsRange range) => range switch
    {
        StatsRange.Match => "this match",
        StatsRange.AllTime => "all time",
        _ => "this session",
    };

    public static void SortRivalsBy(int column)
    {
        if (RivalSort == column) RivalDesc = !RivalDesc;
        else
        {
            RivalSort = column;
            RivalDesc = column != 0;
        }
    }

    // ---------------------------------------------------------------- lobby players

    public sealed class LobbyPlayer
    {
        public ulong Guid;
        public string Key = "";
        public string Name = "";
        public bool IsLocal;
        public UnityEngine.Sprite? Icon;
    }

    /// <summary>
    /// Players currently in the lobby (you first, then by name). Debug mode: the sample players from Ctrl+F7 count as
    /// present; without them, fake players seen in <paramref name="view"/> are added so the grid can be tested solo.
    /// Returns false if the game's player list could not be read.
    /// </summary>
    public static bool ReadLobby(List<LobbyPlayer> result, StatsView view,
        List<(ulong Guid, ResolvedPlayer Player, bool IsLocal)> scratch)
    {
        result.Clear();
        bool ok = true;
        try
        {
            PlayerIdentity.GetLobbyPlayers(scratch);
            foreach (var (guid, player, isLocal) in scratch)
                result.Add(new LobbyPlayer { Guid = guid, Key = isLocal ? "" : player.Key, Name = isLocal ? "You" : player.Name, IsLocal = isLocal });
        }
        catch (Exception)
        {
            ok = false;
            result.Clear();
        }

        if (Plugin.DebugMode)
        {
            var seen = new HashSet<string>();
            foreach (var p in result) seen.Add(p.Key);
            var fakes = Plugin.Tracker.DebugLobby;
            if (result.Count == 0)
            {
                result.Add(new LobbyPlayer { Name = "You", IsLocal = true });
                seen.Add("");
            }
            if (fakes.Count > 0)
            {
                foreach (var f in fakes)
                    if (seen.Add(f.Key)) result.Add(new LobbyPlayer { Key = f.Key, Name = f.Name });
            }
            else
            {
                void AddDebug(string key)
                {
                    if (!key.StartsWith(PlayerIdentity.DebugPrefix, StringComparison.Ordinal) || !seen.Add(key)) return;
                    result.Add(new LobbyPlayer { Key = key, Name = view.NameOf(key) ?? key.Substring(PlayerIdentity.DebugPrefix.Length) });
                }
                foreach (var key in view.Opponents.Keys) AddDebug(key);
                foreach (var p in view.Pairs) { AddDebug(p.Attacker); AddDebug(p.Victim); }
            }
        }

        result.Sort((a, b) => a.IsLocal != b.IsLocal ? (a.IsLocal ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return ok;
    }

    /// <summary>Knockouts and eliminations of <paramref name="attacker"/> on <paramref name="victim"/>.</summary>
    public static (int Kos, int Elims) Cell(StatsView view, LobbyPlayer attacker, LobbyPlayer victim)
    {
        if (ReferenceEquals(attacker, victim)) return (0, 0);
        if (attacker.IsLocal)
        {
            if (view.Opponents.TryGetValue(victim.Key, out var o)) return (o.KnockedOutByMe, o.EliminatedByMe);
        }
        else if (victim.IsLocal)
        {
            if (view.Opponents.TryGetValue(attacker.Key, out var o)) return (o.KnockedMeOut, o.EliminatedMe);
        }
        else if (view.TryGetPair(attacker.Key, victim.Key, out var p) && p != null)
        {
            return (p.Knockouts, p.Eliminations);
        }
        return (0, 0);
    }

    /// <summary>The number a cell is shaded by, for the current cell mode.</summary>
    public static int HeatValue(int kos, int elims) => Cells switch
    {
        CellMode.Knockouts => kos,
        CellMode.Eliminations => elims,
        _ => kos + elims,
    };

    // ---------------------------------------------------------------- rivals

    public sealed class RivalRow
    {
        public string Key = "";
        public string Name = "";
        public int KoDealt, KoReceived, ElimDealt, ElimReceived;
        /// <summary>Holes / courses that ended with both of you in the lobby.</summary>
        public int Holes, Matches;
        public int Net => KoDealt - KoReceived;
        public int KoTotal => KoDealt + KoReceived;
        public int Total => KoDealt + KoReceived + ElimDealt + ElimReceived;

        public int Column(int i) => i switch
        {
            1 => KoDealt,
            2 => KoReceived,
            3 => Net,
            4 => ElimDealt,
            5 => ElimReceived,
            6 => Holes,
            7 => Matches,
            _ => Total,
        };
    }

    /// <summary>Everyone you have a record with in <paramref name="view"/>, sorted; filtered by <see cref="Search"/>.</summary>
    public static List<RivalRow> BuildRivals(StatsView view, bool applySearch)
    {
        var rows = new List<RivalRow>();
        string search = applySearch ? (Search ?? "").Trim() : "";
        foreach (var kv in view.Opponents)
        {
            var o = kv.Value;
            if (o.TotalInteractions == 0 && o.HolesTogether == 0 && o.MatchesTogether == 0) continue;
            string name = string.IsNullOrEmpty(o.LastKnownName) ? kv.Key : o.LastKnownName;
            if (search.Length > 0 && name.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) continue;
            rows.Add(new RivalRow
            {
                Key = kv.Key,
                Name = name,
                KoDealt = o.KnockedOutByMe,
                KoReceived = o.KnockedMeOut,
                ElimDealt = o.EliminatedByMe,
                ElimReceived = o.EliminatedMe,
                Holes = o.HolesTogether,
                Matches = o.MatchesTogether,
            });
        }

        int column = RivalSort;
        int dir = RivalDesc ? -1 : 1;
        rows.Sort((a, b) =>
        {
            int c = column == 0
                ? string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)
                : a.Column(column).CompareTo(b.Column(column));
            c *= dir;
            if (c != 0) return c;
            c = b.Total.CompareTo(a.Total);
            return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return rows;
    }

    /// <summary>
    /// The three callout cards (null = hide): nemesis = most KOs on you; favourite victim = most KOs by you;
    /// closest rivalry = highest <see cref="RivalryScore"/> (balance x volume, so 103-99 beats 7-8 beats 1-2),
    /// ties to the larger total; needs at least 3 KOs between you and at least one each way.
    /// </summary>
    public static (RivalRow? Nemesis, RivalRow? Victim, RivalRow? Closest) Callouts(List<RivalRow> all)
    {
        RivalRow? nemesis = null, victim = null, closest = null;
        foreach (var r in all)
        {
            if (r.KoReceived > 0 && (nemesis == null || r.KoReceived > nemesis.KoReceived ||
                                     (r.KoReceived == nemesis.KoReceived && r.KoDealt < nemesis.KoDealt)))
                nemesis = r;
            if (r.KoDealt > 0 && (victim == null || r.KoDealt > victim.KoDealt ||
                                  (r.KoDealt == victim.KoDealt && r.KoReceived < victim.KoReceived)))
                victim = r;
            if (r.KoTotal >= 3 && r.KoDealt > 0 && r.KoReceived > 0)
            {
                if (closest == null) closest = r;
                else
                {
                    float a = RivalryScore(r.KoDealt, r.KoReceived), b = RivalryScore(closest.KoDealt, closest.KoReceived);
                    if (a > b || (a == b && r.KoTotal > closest.KoTotal)) closest = r;
                }
            }
        }
        return (nemesis, victim, closest);
    }

    /// <summary>
    /// How close and how established a rivalry is: balance = min/max of the two KO counts, volume =
    /// total / (total + 10). 103-99 = 0.92, 7-8 = 0.53, 5-5 = 0.50, 1-2 = 0.06.
    /// </summary>
    public static float RivalryScore(int a, int b)
    {
        int total = a + b;
        int hi = Math.Max(a, b);
        if (total <= 0 || hi <= 0) return 0f;
        float balance = (float)Math.Min(a, b) / hi;
        float volume = total / (total + 10f);
        return balance * volume;
    }

    public static string Ratio(int dealt, int received)
    {
        if (dealt == 0 && received == 0) return "-";
        if (received == 0) return "∞"; // as the game's scoreboard shows it
        return ((float)dealt / received).ToString("0.00");
    }
}
