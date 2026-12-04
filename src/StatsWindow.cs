using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace KnockoutStats;

/// <summary>
/// IMGUI overlay showing knockout stats. Drawn from Runner.OnGUI.
///
/// Uses its own opaque dark skin (the default IMGUI skin is pale and semi-transparent, unreadable over the bright
/// menus) and scales with the screen height (1080p = 1x) times [Window] Scale via GUI.matrix. The window rect and the
/// saved X/Y are in logical (unscaled) units; GUI.matrix also maps mouse input, so dragging/clicking just works.
/// </summary>
public class StatsWindow
{
    private const int WindowId = 0x4B4F5354; // "KOST"
    private const float Width = 680f;
    private const float MinHeight = 420f;
    private const float RivalColumnWidth = 64f;
    private const float ResetConfirmSeconds = 5f;
    private const float LobbyRefreshSeconds = 1f;
    private const int ShortNameLength = 7;

    // Tab, range, sort, cell mode and search are shared with the native menu (StatsModel).
    private static readonly string[] Tabs = { "Lobby", "Rivals" };

    private readonly ConfigEntry<float> _posX;
    private readonly ConfigEntry<float> _posY;
    private readonly ConfigEntry<float> _scale;
    private Rect _rect;
    private bool _posDirty;

    private readonly ConfigEntry<bool> _gridShading;
    private Vector2 _scroll;
    private float _resetArmedUntil;

    // Rivals tab
    private List<StatsModel.RivalRow> _rivals = new();
    private int _rivalsAll;
    private (StatsModel.RivalRow? Nemesis, StatsModel.RivalRow? Victim, StatsModel.RivalRow? Closest) _callouts;
    private string _rivalsKey = "";

    // Lobby tab
    private Vector2 _matrixScroll;
    private readonly List<StatsModel.LobbyPlayer> _lobby = new();
    private readonly List<(ulong Guid, ResolvedPlayer Player, bool IsLocal)> _lobbyScratch = new();
    private float _lobbyRefreshAt;
    private int _lobbyVersion = -1;
    private StatsView? _lobbyView;
    private bool _lobbyBroken;

    private bool _visible;
    private Styles? _styles;

    public StatsWindow(ConfigEntry<float> posX, ConfigEntry<float> posY, ConfigEntry<float> scale, ConfigEntry<bool> gridShading)
    {
        _gridShading = gridShading;
        _posX = posX;
        _posY = posY;
        _scale = scale;
        _rect = new Rect(posX.Value, posY.Value, Width, MinHeight);
    }

    public bool Visible
    {
        get => _visible;
        set
        {
            if (_visible == value) return;
            _visible = value;
            _resetArmedUntil = 0f;
            if (!value) FlushPosition();
        }
    }

    private float UiScale
    {
        get
        {
            float user = Mathf.Clamp(_scale.Value, 0.5f, 3f);
            return Mathf.Max(0.5f, Screen.height / 1080f) * user;
        }
    }

    public void Draw()
    {
        if (!_visible) return;
        var styles = _styles != null && _styles.Valid ? _styles : (_styles = new Styles());

        var oldMatrix = GUI.matrix;
        float s = UiScale;
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
        try
        {
            var before = _rect.position;
            _rect = GUILayout.Window(WindowId, _rect, DrawContents,
                $"Knockout Stats  {MyPluginInfo.PLUGIN_VERSION}" + (Plugin.DebugMode ? "   [DEBUG MODE]" : ""),
                styles.Window, GUILayout.Width(Width), GUILayout.MinHeight(MinHeight));

            // Keep the title bar reachable (logical units: screen size divided by the scale).
            float logicalW = Screen.width / s, logicalH = Screen.height / s;
            _rect.x = Mathf.Clamp(_rect.x, 0f, Mathf.Max(0f, logicalW - 80f));
            _rect.y = Mathf.Clamp(_rect.y, 0f, Mathf.Max(0f, logicalH - 30f));

            if (_rect.position != before) _posDirty = true;
            // Write to the config only when the drag ends (config saves to disk on every set).
            if (_posDirty && Event.current.rawType == EventType.MouseUp) FlushPosition();
        }
        finally
        {
            GUI.matrix = oldMatrix;
        }
    }

    public void FlushPosition()
    {
        if (!_posDirty) return;
        _posDirty = false;
        _posX.Value = Mathf.Round(_rect.x);
        _posY.Value = Mathf.Round(_rect.y);
    }

    private void DrawContents(int id)
    {
        var st = _styles!;
        var tracker = Plugin.Tracker;

        int newTab = GUILayout.Toolbar(StatsModel.Tab, Tabs, st.Tab, GUILayout.Height(28));
        if (newTab != StatsModel.Tab)
        {
            StatsModel.Tab = newTab;
            _rect.height = MinHeight; // let the window shrink back to its content
        }
        GUILayout.Space(4);

        // One range switch for everything.
        var range = StatsModel.Range;
        GUILayout.BeginHorizontal();
        GUILayout.Label("Range:", st.Label, GUILayout.Width(56));
        bool inMatch = StatsModel.InMatch;
        for (int i = 0; i < StatsModel.RangeNames.Length; i++)
        {
            bool enabled = i != (int)StatsRange.Match || inMatch;
            bool wasEnabled = GUI.enabled;
            GUI.enabled = enabled;
            bool on = GUILayout.Toggle((int)range == i, StatsModel.RangeNames[i], st.Tab, GUILayout.Height(24));
            GUI.enabled = wasEnabled;
            if (on && (int)range != i) StatsModel.Pick((StatsRange)i);
        }
        GUILayout.EndHorizontal();
        range = StatsModel.Range;
        var view = StatsModel.View(range);
        GUILayout.Space(4);

        DrawTotals(view.Totals, StatsModel.RangeText(range));
        GUILayout.Space(6);

        if (StatsModel.Tab == StatsModel.TabLobby) DrawLobby(tracker, view);
        else DrawRivals(tracker, view);

        GUILayout.FlexibleSpace();
        GUILayout.Space(6);
        GUILayout.BeginHorizontal();
        GUILayout.Label($"{Plugin.ToggleKeyName} to close", st.Muted, GUILayout.ExpandWidth(true));
        if (range == StatsRange.AllTime)
        {
            bool armed = Time.realtimeSinceStartup < _resetArmedUntil;
            if (GUILayout.Button(armed ? "Click again to confirm reset" : "Reset all-time stats", st.Button, GUILayout.Width(220), GUILayout.Height(24)))
            {
                if (armed)
                {
                    _resetArmedUntil = 0f;
                    tracker.ResetAllTime();
                }
                else
                {
                    _resetArmedUntil = Time.realtimeSinceStartup + ResetConfirmSeconds;
                }
            }
        }
        GUILayout.EndHorizontal();

        GUI.DragWindow(new Rect(0, 0, 10000, 24));
    }

    private void DrawTotals(StatTotals t, string range)
    {
        var st = _styles!;
        GUILayout.BeginVertical(st.Box);
        GUILayout.BeginHorizontal();
        Stat("KOs dealt", t.KnockoutsDealt.ToString());
        Stat("KOs received", t.KnockoutsReceived.ToString());
        Stat("K/D", Ratio(t.KnockoutsDealt, t.KnockoutsReceived));
        Stat("Self KOs", t.SelfKnockouts.ToString());
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        Stat("Elims dealt", t.EliminationsDealt.ToString());
        Stat("Elims received", t.EliminationsReceived.ToString());
        Stat("Self elims", t.SelfEliminations.ToString());
        Stat("Holes played", t.MatchesPlayed.ToString());
        GUILayout.EndHorizontal();
        GUILayout.Label($"Totals, {range}", st.Muted);
        GUILayout.EndVertical();
    }

    // ---------------------------------------------------------------- rivals tab

    private void DrawRivals(KnockoutTracker tracker, StatsView view)
    {
        var st = _styles!;
        if (Event.current.type == EventType.Layout) RefreshRivals(view, tracker.Version);

        // Callouts.
        var (nemesis, victim, closest) = _callouts;
        if (nemesis != null || victim != null || closest != null)
        {
            GUILayout.BeginHorizontal(st.Box);
            if (nemesis != null) Callout("Nemesis", "#ff7a6b", nemesis, 13, 19);
            if (victim != null) Callout("Favourite victim", "#6fd17f", victim, 19, 13);
            if (closest != null) Callout("Closest rivalry", "#ffb062", closest, 17, 17);
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
        }

        GUILayout.BeginHorizontal();
        GUILayout.Label("Search:", st.Label, GUILayout.Width(56));
        string search = GUILayout.TextField(StatsModel.Search, 40, st.Field, GUILayout.Width(220), GUILayout.Height(22));
        if (search != StatsModel.Search) StatsModel.Search = search;
        GUILayout.FlexibleSpace();
        GUILayout.Label(StatsModel.Search.Trim().Length > 0 ? $"{_rivals.Count} of {_rivalsAll} players" : $"{_rivalsAll} players", st.Muted);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal(st.HeaderRow);
        RivalHeader(0, GUILayout.ExpandWidth(true));
        for (int i = 1; i < StatsModel.RivalColumns.Length; i++) RivalHeader(i, GUILayout.Width(RivalColumnWidth));
        GUILayout.Space(18); // scrollbar
        GUILayout.EndHorizontal();

        _scroll = GUILayout.BeginScrollView(_scroll, false, true, GUIStyle.none, GUI.skin.verticalScrollbar, st.ScrollBg, GUILayout.Height(230));
        if (_rivals.Count == 0)
            GUILayout.Label(_rivalsAll == 0 ? "No knockouts or eliminations involving you yet." : "No players match the search.", st.Muted);
        for (int i = 0; i < _rivals.Count; i++)
        {
            var r = _rivals[i];
            GUILayout.BeginHorizontal(i % 2 == 0 ? st.Row : st.RowAlt);
            GUILayout.Label(Abbreviate(r.Name, 22), st.Label, GUILayout.ExpandWidth(true));
            Number(r.KoDealt);
            Number(r.KoReceived);
            string net = r.Net > 0 ? $"<color=#6fd17f><b>+{r.Net}</b></color>" : r.Net < 0 ? $"<color=#ff7a6b><b>{r.Net}</b></color>" : "0";
            GUILayout.Label(net, st.Right, GUILayout.Width(RivalColumnWidth));
            Number(r.ElimDealt);
            Number(r.ElimReceived);
            Number(r.Holes);
            Number(r.Matches);
            GUILayout.EndHorizontal();
        }
        GUILayout.EndScrollView();
    }

    /// <summary>Title, player and the "YOU-THEM" knockout tally (green yours, red theirs; sizes show who leads).</summary>
    private void Callout(string title, string color, StatsModel.RivalRow r, int youSize, int themSize)
    {
        string tally = $"<size={youSize}><color=#6fd17f><b>{r.KoDealt}</b></color></size><color=#9aa4b5>–</color>" +
                       $"<size={themSize}><color=#ff7a6b><b>{r.KoReceived}</b></color></size>";
        GUILayout.Label($"<color={color}><b>{title}</b></color>\n{Abbreviate(r.Name, 14)}  {tally}",
            _styles!.Label, GUILayout.Width((Width - 40f) / 3f));
    }

    private void RivalHeader(int column, GUILayoutOption width)
    {
        var st = _styles!;
        string arrow = StatsModel.RivalSort == column ? (StatsModel.RivalDesc ? " v" : " ^") : "";
        if (GUILayout.Button(StatsModel.RivalColumns[column] + arrow, column == 0 ? st.HeaderButton : st.HeaderButtonRight, width))
            StatsModel.SortRivalsBy(column);
    }

    /// <summary>Rebuild the rivals list on Layout events only, when stats, range, sort or search changed.</summary>
    private void RefreshRivals(StatsView view, int version)
    {
        string key = $"{version}|{(int)StatsModel.Range}|{StatsModel.RivalSort}|{StatsModel.RivalDesc}|{StatsModel.Search}";
        if (key == _rivalsKey) return;
        _rivalsKey = key;
        var all = StatsModel.BuildRivals(view, applySearch: false);
        _rivalsAll = all.Count;
        _callouts = StatsModel.Callouts(all);
        _rivals = StatsModel.Search.Trim().Length > 0 ? StatsModel.BuildRivals(view, applySearch: true) : all;
    }

    // ---------------------------------------------------------------- lobby tab

    private void DrawLobby(KnockoutTracker tracker, StatsView view)
    {
        var st = _styles!;
        if (Event.current.type == EventType.Layout) RefreshLobby(view, tracker.Version);

        if (_lobby.Count == 0)
        {
            GUILayout.Space(30);
            GUILayout.Label(_lobbyBroken ? "Lobby player list unavailable (see log)." : "Not in a lobby — see Rivals for your record against everyone",
                st.MutedCenter);
            GUILayout.Space(30);
            return;
        }

        GUILayout.BeginHorizontal();
        GUILayout.Label("Rows knocked out columns", st.Muted);
        GUILayout.FlexibleSpace();
        StatsModel.Cells = (CellMode)GUILayout.Toolbar((int)StatsModel.Cells, StatsModel.CellModeNames, st.Tab, GUILayout.Width(180), GUILayout.Height(22));
        bool shading = GUILayout.Toggle(_gridShading.Value, " Shading", st.Toggle);
        if (shading != _gridShading.Value) _gridShading.Value = shading;
        GUILayout.EndHorizontal();

        // (a) grid of the players currently in the lobby
        if (_lobby.Count < 2)
        {
            GUILayout.Label("Waiting for other players to join.", st.Muted);
        }
        else
        {
            const float rowHeaderWidth = 118f, cellWidth = 50f, lineHeight = 24f;
            float height = Mathf.Min((_lobby.Count + 1) * lineHeight + 22f, 420f);
            _matrixScroll = GUILayout.BeginScrollView(_matrixScroll, st.ScrollBg, GUILayout.Height(height));

            GUILayout.BeginHorizontal(st.HeaderRow);
            GUILayout.Label("", st.Header, GUILayout.Width(rowHeaderWidth));
            foreach (var col in _lobby)
                GUILayout.Label(Abbreviate(col.Name, ShortNameLength), st.HeaderCenter, GUILayout.Width(cellWidth));
            GUILayout.EndHorizontal();

            int n = _lobby.Count;
            int max = 0;
            for (int r = 0; r < n; r++)
            for (int c = 0; c < n; c++)
            {
                if (r == c) continue;
                var (k, e) = StatsModel.Cell(view, _lobby[r], _lobby[c]);
                max = Mathf.Max(max, StatsModel.HeatValue(k, e));
            }

            for (int r = 0; r < n; r++)
            {
                var row = _lobby[r];
                GUILayout.BeginHorizontal(r % 2 == 0 ? st.Row : st.RowAlt);
                GUILayout.Label(Abbreviate(row.Name, 14), row.IsLocal ? st.LabelBold : st.Label, GUILayout.Width(rowHeaderWidth));
                for (int c = 0; c < n; c++)
                {
                    var rect = GUILayoutUtility.GetRect(cellWidth, lineHeight, st.Center, GUILayout.Width(cellWidth));
                    if (r == c)
                    {
                        if (Event.current.type == EventType.Repaint)
                            GUI.DrawTexture(Inset(rect), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, new Color(1f, 1f, 1f, 0.06f), 0f, 0f);
                        GUI.Label(rect, "<color=#555b66>-</color>", st.Center);
                        continue;
                    }
                    var (k, e) = StatsModel.Cell(view, row, _lobby[c]);
                    int heat = StatsModel.HeatValue(k, e);
                    bool filled = shading && heat > 0 && max > 0;
                    var background = WindowBg;
                    if (filled)
                    {
                        background = HeatColor((float)heat / max);
                        if (Event.current.type == EventType.Repaint)
                            GUI.DrawTexture(Inset(rect), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, background, 0f, 3f);
                    }
                    var (primary, secondary) = KnockoutStats.Ui.CellInk.For(background, DarkInk, Color.white);
                    GUI.Label(rect, KnockoutStats.Ui.CellInk.Text(k, e, StatsModel.Cells, primary, secondary), st.Center);
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();
        }

    }

    private static Rect Inset(Rect r) => new(r.x + 2f, r.y + 1f, r.width - 4f, r.height - 2f);

    private static readonly Color HeatLow = new(1f, 0.886f, 0.69f, 1f);   // #FFE2B0
    private static readonly Color HeatMid = new(1f, 0.62f, 0.27f, 1f);     // #FF9E45
    private static readonly Color HeatHigh = new(0.72f, 0.196f, 0.165f, 1f); // #B8322A

    private static Color HeatColor(float f)
    {
        f = Mathf.Clamp01(f);
        return f < 0.5f ? Color.Lerp(HeatLow, HeatMid, f * 2f) : Color.Lerp(HeatMid, HeatHigh, (f - 0.5f) * 2f);
    }

    // Unshaded cells sit on the window's dark background; shaded ones on their heat colour.
    private static readonly Color WindowBg = new(0.13f, 0.14f, 0.17f, 1f);
    private static readonly Color DarkInk = new(0.17f, 0.17f, 0.17f, 1f);

    /// <summary>Rebuild the lobby player list (Layout events only, at most once per second or when stats change).</summary>
    private void RefreshLobby(StatsView view, int version)
    {
        float now = Time.realtimeSinceStartup;
        if (now < _lobbyRefreshAt && version == _lobbyVersion && ReferenceEquals(view, _lobbyView)) return;
        _lobbyRefreshAt = now + LobbyRefreshSeconds;
        _lobbyVersion = version;
        _lobbyView = view;
        bool ok = StatsModel.ReadLobby(_lobby, view, _lobbyScratch);
        if (!ok && !_lobbyBroken) Plugin.Log.LogWarning("Lobby player list could not be read.");
        _lobbyBroken = !ok;
    }

    // ---------------------------------------------------------------- helpers

    private static string Abbreviate(string name, int max)
    {
        if (string.IsNullOrEmpty(name)) return "?";
        return name.Length <= max ? name : name.Substring(0, max - 1) + "…";
    }

    private static string Ratio(int dealt, int received) => StatsModel.Ratio(dealt, received);

    private void Stat(string label, string value)
    {
        GUILayout.Label($"<color=#9aa4b5>{label}:</color> <b>{value}</b>", _styles!.Label, GUILayout.Width((Width - 40f) / 4f));
    }

    private void Number(int value) => GUILayout.Label(value.ToString(), _styles!.Right, GUILayout.Width(RivalColumnWidth));

    // ---------------------------------------------------------------- skin

    /// <summary>Opaque dark skin. Created lazily inside OnGUI (GUI.skin is only valid there).</summary>
    private sealed class Styles
    {
        private static readonly Color Text = new(0.92f, 0.93f, 0.95f, 1f);
        private static readonly Color MutedText = new(0.60f, 0.64f, 0.71f, 1f);
        private static readonly Color HeaderText = new(0.62f, 0.76f, 0.95f, 1f);

        private readonly List<Texture2D> _textures = new();

        public readonly GUIStyle Window, Box, Label, LabelBold, Right, Center, Muted, MutedCenter, Field, Title, Header, HeaderRight,
            HeaderCenter, HeaderButton, HeaderButtonRight, HeaderRow, Row, RowAlt, Tab, Button, Toggle, ScrollBg;

        public bool Valid
        {
            get
            {
                foreach (var t in _textures)
                    if (t == null) return false;
                return true;
            }
        }

        public Styles()
        {
            var windowBg = Tex(0.08f, 0.09f, 0.11f, 0.96f);
            var boxBg = Tex(0.12f, 0.13f, 0.16f, 1f);
            var headerBg = Tex(0.15f, 0.17f, 0.21f, 1f);
            var rowAltBg = Tex(0.115f, 0.125f, 0.15f, 1f);
            var tabBg = Tex(0.17f, 0.18f, 0.22f, 1f);
            var tabHoverBg = Tex(0.24f, 0.26f, 0.32f, 1f);
            var tabSelectedBg = Tex(0.20f, 0.42f, 0.72f, 1f);
            var tabActiveBg = Tex(0.16f, 0.34f, 0.60f, 1f);

            Window = new GUIStyle(GUI.skin.window)
            {
                border = new RectOffset(0, 0, 0, 0),
                padding = new RectOffset(12, 12, 30, 10),
                fontSize = 15,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.UpperCenter,
                contentOffset = new Vector2(0f, 6f),
            };
            SetAll(Window, windowBg, Text);

            Label = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                richText = true,
                wordWrap = false,
                clipping = TextClipping.Clip,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(4, 4, 3, 3),
                margin = new RectOffset(0, 0, 0, 0),
            };
            SetText(Label, Text);

            LabelBold = new GUIStyle(Label) { fontStyle = FontStyle.Bold };
            Right = new GUIStyle(Label) { alignment = TextAnchor.MiddleRight };
            Center = new GUIStyle(Label) { alignment = TextAnchor.MiddleCenter };
            Muted = new GUIStyle(Label);
            SetText(Muted, MutedText);
            MutedCenter = new GUIStyle(Muted) { alignment = TextAnchor.MiddleCenter, wordWrap = true };
            Title = new GUIStyle(Label) { fontStyle = FontStyle.Bold, fontSize = 15, padding = new RectOffset(2, 2, 4, 2) };

            Header = new GUIStyle(Label) { fontStyle = FontStyle.Bold, fontSize = 13 };
            SetText(Header, HeaderText);
            HeaderRight = new GUIStyle(Header) { alignment = TextAnchor.MiddleRight };
            HeaderCenter = new GUIStyle(Header) { alignment = TextAnchor.MiddleCenter };

            HeaderButton = new GUIStyle(Header);
            SetBackgrounds(HeaderButton, null, tabHoverBg, tabActiveBg);
            HeaderButtonRight = new GUIStyle(HeaderButton) { alignment = TextAnchor.MiddleRight };

            HeaderRow = new GUIStyle { normal = { background = headerBg }, padding = new RectOffset(2, 2, 1, 1) };
            Row = new GUIStyle { padding = new RectOffset(2, 2, 0, 0) };
            RowAlt = new GUIStyle(Row) { normal = { background = rowAltBg } };
            Box = new GUIStyle { normal = { background = boxBg }, padding = new RectOffset(6, 6, 6, 6) };
            ScrollBg = new GUIStyle { normal = { background = boxBg }, padding = new RectOffset(0, 0, 0, 0) };

            Tab = new GUIStyle(GUI.skin.button)
            {
                border = new RectOffset(0, 0, 0, 0),
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                margin = new RectOffset(2, 2, 2, 2),
                padding = new RectOffset(8, 8, 4, 4),
            };
            SetText(Tab, Text);
            SetBackgrounds(Tab, tabBg, tabHoverBg, tabActiveBg);
            Tab.onNormal.background = tabSelectedBg;
            Tab.onHover.background = tabSelectedBg;
            Tab.onActive.background = tabActiveBg;
            Tab.onFocused.background = tabSelectedBg;

            Button = new GUIStyle(Tab) { fontStyle = FontStyle.Normal };

            Toggle = new GUIStyle(GUI.skin.toggle) { fontSize = 14 };
            SetText(Toggle, Text);

            Field = new GUIStyle(GUI.skin.textField)
            {
                fontSize = 14,
                border = new RectOffset(0, 0, 0, 0),
                padding = new RectOffset(6, 6, 3, 3),
            };
            SetAll(Field, tabBg, Text);
            Field.focused.background = tabHoverBg;
        }

        private Texture2D Tex(float r, float g, float b, float a)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave, // also DontUnloadUnusedAsset: survives scene loads/unloads
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Point,
            };
            t.SetPixel(0, 0, new Color(r, g, b, a));
            t.Apply();
            _textures.Add(t);
            return t;
        }

        private static void SetText(GUIStyle s, Color c)
        {
            s.normal.textColor = c;
            s.hover.textColor = c;
            s.active.textColor = c;
            s.focused.textColor = c;
            s.onNormal.textColor = c;
            s.onHover.textColor = c;
            s.onActive.textColor = c;
            s.onFocused.textColor = c;
        }

        private static void SetAll(GUIStyle s, Texture2D bg, Color text)
        {
            SetText(s, text);
            s.normal.background = bg;
            s.hover.background = bg;
            s.active.background = bg;
            s.focused.background = bg;
            s.onNormal.background = bg;
            s.onHover.background = bg;
            s.onActive.background = bg;
            s.onFocused.background = bg;
        }

        private static void SetBackgrounds(GUIStyle s, Texture2D? normal, Texture2D hover, Texture2D active)
        {
            s.normal.background = normal;
            s.focused.background = normal;
            s.hover.background = hover;
            s.active.background = active;
        }
    }
}
