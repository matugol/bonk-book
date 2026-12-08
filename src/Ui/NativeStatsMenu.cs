using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace BonkBook.Ui;

/// <summary>
/// The stats menu as a uGUI screen in the game's own style (see <see cref="NativeTheme"/> for where the look comes
/// from). Layout mirrors the Tab scoreboard at 1920x1080: "Your Score"-style side panel on the left (totals), big
/// cream panel on the right with coloured tabs on top (Lobby / Rivals) and one range switch (This match / This session /
/// All time) that applies to every tab and to the side panel.
///
/// Content is rebuilt only when the stats change (tracker version), the tab/range/sort changes, or the lobby player
/// list changes (checked once per second while open).
///
/// Clicks and the mouse wheel go through the game's EventSystem (one is created if the scene has none). Grid hover is
/// hit-tested in LateTick against the physical mouse (see <see cref="PointerMouse"/>).
/// </summary>
internal sealed class NativeStatsMenu
{
    // ---- geometry (reference 1920x1080, top-left origin), same places as the scoreboard
    private const float LeftX = 57f, PanelY = 146f, LeftW = 314f, PanelH = 840f;
    private const float RightX = 390f, RightW = 1474f;
    private const float ScrollbarW = 22f;
    private const float RowH = 48f;
    private const float FooterH = 70f;
    /// <summary>
    /// Visible part of each tab (tab top to the panel's top edge) as a share of the tab's width; the rest sits behind
    /// the panel. From a screenshot of the game's Match Setup menu: the 560 px wide "Match Setup" tab shows 113 px.
    /// </summary>
    private const float TabVisibleToWidth = 0.20f;
    /// <summary>Gap between adjacent tabs as a share of the tab width (Match Setup menu: about 25 px per 560 px tab).</summary>
    private const float TabGapToWidth = 25f / 560f;
    private const float FadeInSeconds = 0.12f, FadeOutSeconds = 0.08f;
    private const float LobbyCheckSeconds = 1f;
    private const int SortingOrder = 30000;

    // One control row at the top of the panel, shared by both tabs: the tab's own controls on the left (Lobby: KOs /
    // Elims / Both + Shading; Rivals: search + player count), the range switch on the right (it applies to every tab
    // and the side panel).
    private const float ControlsY = 18f, ControlH = 46f, ControlsX = 36f, ControlGap = 6f;
    private const float RangeW = 200f;
    private static readonly float RangeX0 = RightW - 60f - 3 * RangeW - 2 * 8f;

    // rivals table
    private const float RivalColW = 138f;
    private static readonly float RivalColX0 = RightW - ScrollbarW - 30f - 7 * RivalColW;
    private const float SearchW = 420f;
    private const float CardY = ControlsY + ControlH + 12f, CardH = 96f, CardGap = 20f, CardTallyW = 180f, CardTallyRight = 28f;
    private const float CardRowY = 36f, CardRowH = 52f; // avatar / name / tally line under the title (centre y 62)
    private const float RivalsHeaderY = CardY + CardH + 12f, RivalsHeaderH = 40f;
    private const float RivalsY = RivalsHeaderY + RivalsHeaderH;

    // lobby grid: sized to the lobby (2-16 players), top-aligned under the control row and centred horizontally
    private const float ShadingW = 200f;
    private static readonly float[] CellModeW = { 110f, 110f, 170f }; // KOs | Elims | KOs / Elims
    private const float MatrixNameW = 300f;
    private const float MatrixHeaderY = ControlsY + ControlH + 12f, MatrixHeaderH = 78f; // same margin as the Rivals cards
    private const float MatrixY = MatrixHeaderY + MatrixHeaderH;
    private const float MatrixBottom = PanelH - FooterH - 8f;
    private const float MatrixRowsMaxH = MatrixBottom - MatrixY;
    private const float CellPadX = 6f; // text inset inside each grid cell, left and right
    /// <summary>
    /// Gap before the Total column, with the vertical <see cref="DividerW"/> line in its middle. The horizontal line
    /// above the Total row has no gap: it sits flush under the last player row. Together they form one corner.
    /// </summary>
    private const float TotalGap = 10f, DividerW = 2f;
    private const float GridRowMin = 34f, GridCellMin = 64f; // 16 players still fit unscrolled
    /// <summary>
    /// Largest Lobby grid row height / cell width (1080p reference). Every lobby uses these unless its players don't
    /// fit, then rows/cells shrink (down to GridRowMin / GridCellMin).
    /// </summary>
    private const float GridRowMax = 75f, GridCellMax = 145f;
    /// <summary>Fonts and avatars at the max size, relative to the 93 px rows their base sizes were tuned for (~0.81).</summary>
    private const float GridContentScale = GridRowMax / 93f;
    /// <summary>Lobby grid name font (row and column headers) relative to the cell number font.</summary>
    private const float GridNameToNumber = 0.9f;
    /// <summary>Hover tooltip with the exact values of an abbreviated grid cell.</summary>
    private const float TooltipSize = 22f, TooltipPadX = 12f, TooltipPadY = 6f;

    // Indexed by StatsModel.TabLobby / TabRivals, left to right.
    private static readonly string[] TabNames = { "Lobby", "Rivals" };
    private static readonly string[] TabJunkNames = { "dot", "badge", "notif", "pin", "new", "alert", "unread", "count", "bubble" };

    private readonly Transform _host;
    private readonly ConfigEntry<bool> _gridShading;
    private readonly ConfigEntry<CellMode> _cellMode;

    private NativeTheme _theme = null!;
    private int _builtScore = -1;
    private bool _harvestedWithScene;
    private GameObject? _root;
    private CanvasGroup _group = null!;
    private RectTransform _frame = null!;
    private Transform _staging = null!;
    private GameObject? _ownEventSystem;

    private bool _visible;
    private float _anim;

    // state (tab, range, sort, cell mode and search live in StatsModel)
    private bool _dirty = true;
    private int _shownVersion = -1;
    private bool _shownInMatch;
    private float _lobbyCheckAt;
    private string _lobbySignature = "";

    // controls that keep catching the pointer (see StripRaycasts)
    private readonly List<Button> _buttons = new();
    private readonly List<ScrollRect> _scrolls = new();
    private readonly HashSet<Graphic> _keepRaycast = new();

    // widgets
    private TMP_Text _leftTitle = null!;
    private TMP_Text _leftBig = null!;
    private TMP_Text _leftCaption = null!;
    private Image? _leftAvatar;
    private bool _leftAvatarFailed;
    private readonly List<TMP_Text> _pillValues = new();
    private GameObject? _matchesPlayedItem; // side-panel "Matches Played", hidden for This match (always 1 there)

    private sealed class Tab
    {
        public RectTransform Rect = null!;
        public GameObject? Indicator;
        public TMP_Text Label = null!;
        public Color LabelColor;
        public Vector2 BasePos;
        public bool Native;
    }

    private readonly List<Tab> _tabs = new();
    private GameObject? _tabKeyHint; // "Tab" keycap next to the tabs, shown only during a peek (the only way to switch then)

    private readonly List<(Image Bg, TMP_Text Label)> _rangeButtons = new();

    private sealed class Card
    {
        public GameObject Root = null!;
        public RectTransform AvatarSlot = null!;
        public TMP_Text Name = null!;
        public TMP_Text Tally = null!;
        public Color Background;
    }

    private GameObject _rivalsRoot = null!;
    private readonly List<Card> _cards = new();
    private TMP_InputField? _search;
    private TMP_Text _rivalsCount = null!;
    private readonly List<TMP_Text> _rivalHeaders = new();
    private RectTransform _rivalsContent = null!;
    private TMP_Text _rivalsEmpty = null!;

    private GameObject _lobbyRoot = null!;
    private GameObject _lobbyBody = null!;
    private TMP_Text _lobbyMessage = null!;
    private readonly List<(Image Bg, TMP_Text Label)> _cellButtons = new();
    private TMP_Text _shadingLabel = null!;
    private Image _shadingBg = null!;
    private RectTransform _matrixHeader = null!;
    private RectTransform _matrixContent = null!;
    private RectTransform? _matrixViewport;
    private TMP_Text _matrixEmpty = null!;
    private RectTransform _matrixArea = null!;
    private Image?[,]? _gridRings;
    private readonly List<Image> _rowHeads = new();
    private readonly List<Image> _colHeads = new();
    private readonly List<(RectTransform Rect, int R, int C)> _cellRects = new();
    private int _hoverR = -1, _hoverC = -1;
    private string?[,]? _cellExact;           // exact values of cells shown abbreviated (null: not abbreviated)
    private RectTransform? _tooltip;
    private TextMeshProUGUI? _tooltipText;
    private TextMeshProUGUI? _measure;        // hidden, measures cell text widths (FitTotalColumn)
    private TMP_FontAsset? _measureFont;
    private readonly Dictionary<(string Text, FontStyles Style), float> _widthCache = new();

    private TMP_Text _footer = null!;

    // data scratch
    private readonly List<StatsModel.LobbyPlayer> _lobby = new();
    private readonly List<(ulong Guid, ResolvedPlayer Player, bool IsLocal)> _lobbyScratch = new();
    private readonly Dictionary<string, Sprite?> _iconByKey = new();
    private bool _lobbyBroken;

    public NativeStatsMenu(Transform host, ConfigEntry<bool> gridShading, ConfigEntry<CellMode> cellMode)
    {
        _host = host;
        _gridShading = gridShading;
        _cellMode = cellMode;
    }

    public bool Visible => _visible;

#if DEBUG
    /// <summary>Debug build (auto screenshots, DebugTools.cs): rebuild on the next Tick.</summary>
    internal void DebugRefresh() => _dirty = true;

    /// <summary>Debug build: open, faded in and showing the current state.</summary>
    internal bool DebugSettled => _visible && _anim >= 1f && !_dirty;

    /// <summary>Debug build: the menu catches clicks (not a peek).</summary>
    internal bool DebugClickable => _visible && _group.blocksRaycasts;

    /// <summary>Debug build: completeness of the theme the menu was built with (see NativeTheme.MaxScore).</summary>
    internal int DebugThemeScore => _builtScore;

    /// <summary>
    /// Debug build: hover a player cell whose value is abbreviated (prefers rows below the first), as the mouse
    /// would, so the tooltip shows. Returns the cell ("row,col") or null if there is none.
    /// </summary>
    internal string? DebugHoverAbbreviated()
    {
        var exact = _cellExact;
        if (exact == null) return null;
        int n = exact.GetLength(0) - 1;
        for (int pass = 0; pass < 2; pass++)
        for (int r = pass == 0 ? 1 : 0; r < (pass == 0 ? n : 1); r++)
        for (int c = 0; c < n; c++)
        {
            if (exact[r, c] == null) continue;
            SetHover(r, c);
            return $"{r},{c}";
        }
        return null;
    }
#endif

    // ---------------------------------------------------------------- open / close

    /// <summary>
    /// Show the menu; does nothing if it can't be built right now (no game font found yet). Not interactive = a peek:
    /// shown, but no clicks or hover (the game keeps the mouse).
    /// </summary>
    public void Open(bool interactive)
    {
        if (_visible || !EnsureBuilt()) return;
        EnsureEventSystem();

        _visible = true;
        _dirty = true;
        _lobbyCheckAt = 0f;
        _root!.SetActive(true);
        SetInteractive(interactive);
        Refresh();
        ApplyAnimation();
    }

    public void SetInteractive(bool on)
    {
        if (!_visible) return;
        _group.blocksRaycasts = on;
        _group.interactable = on;
        if (_tabKeyHint != null) _tabKeyHint.SetActive(!on);
        _footer.gameObject.SetActive(on); // "K or Esc to close" is wrong during a peek (releasing K closes it)
    }

    public void Close()
    {
        if (!_visible) return;
        _visible = false;
        _group.blocksRaycasts = false;
        _group.interactable = false;
    }

    public void Destroy()
    {
        _visible = false;
        if (_root != null) UnityEngine.Object.Destroy(_root);
        _root = null;
        if (_ownEventSystem != null) UnityEngine.Object.Destroy(_ownEventSystem);
        _ownEventSystem = null;
    }

    private bool EnsureBuilt()
    {
        // Built already: re-harvest only if the build is incomplete and the live scoreboard has appeared since the
        // last try (e.g. built at the main menu from the scoreboard prefab, now in a lobby or match).
        bool sceneScoreboard = ScoreboardLoaded();
        if (_root != null && (_builtScore >= NativeTheme.MaxScore || !sceneScoreboard || _harvestedWithScene)) return true;
        if (sceneScoreboard) _harvestedWithScene = true;

        var theme = NativeTheme.Harvest();
        if (_root != null && theme.Score <= _builtScore) return true; // nothing better
        if (_root != null && _visible) return true;                  // never rebuild under the user's cursor
        if (theme.Font == null)
        {
            if (_root != null) return true; // keep the existing (fallback) build
            Plugin.Log.LogInfo("Stats menu: the game's UI font is not loaded yet; try again in a moment. " + string.Join("; ", theme.Notes));
            return false;
        }

        Destroy();
        _theme = theme;
        try
        {
            Build();
        }
        catch
        {
            Destroy();
            throw;
        }
        bool rebuilt = _builtScore >= 0;
        _builtScore = theme.Score;
        Plugin.Log.LogInfo($"Stats menu {(rebuilt ? "rebuilt" : "built")} (theme quality {theme.Quality}/2, " +
                           $"completeness {theme.Score}/{NativeTheme.MaxScore}): {string.Join("; ", theme.Notes)}");
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ScoreboardLoaded()
    {
        try { return SingletonBehaviour<Scoreboard>.HasInstance; }
        catch (Exception) { return false; }
    }

    private void EnsureEventSystem()
    {
        try
        {
            var current = EventSystem.current;
            if (current != null && current.gameObject != _ownEventSystem)
            {
                if (_ownEventSystem != null)
                {
                    UnityEngine.Object.Destroy(_ownEventSystem);
                    _ownEventSystem = null;
                }
                return;
            }
            if (current != null) return;
            foreach (var es in UnityEngine.Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (es != null && es.isActiveAndEnabled) return;

            _ownEventSystem = new GameObject("BonkBook.EventSystem");
            _ownEventSystem.transform.SetParent(_host, false);
            _ownEventSystem.AddComponent<EventSystem>();
            var module = _ownEventSystem.AddComponent<InputSystemUIInputModule>();
            module.AssignDefaultActions();
            Plugin.Log.LogInfo("No EventSystem found; created one for the stats menu.");
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"EventSystem check failed: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- per frame

    public void Tick()
    {
        if (_root == null) return;
        if (!_visible && _anim <= 0f)
        {
            if (_root.activeSelf) _root.SetActive(false);
            return;
        }

        float duration = _visible ? FadeInSeconds : FadeOutSeconds;
        _anim = Mathf.MoveTowards(_anim, _visible ? 1f : 0f, Time.unscaledDeltaTime / duration);
        ApplyAnimation();
        if (!_visible) return;

        float now = Time.realtimeSinceStartup;
        if (now >= _lobbyCheckAt)
        {
            _lobbyCheckAt = now + LobbyCheckSeconds;
            if (ReadLobby(StatsModel.CurrentView)) _dirty = true;
            UpdateLeftAvatar();
        }
        if (StatsModel.InMatch != _shownInMatch) _dirty = true; // "This match" became (un)available
        if (_dirty || Plugin.Tracker.Version != _shownVersion) Refresh();
    }

    /// <summary>Grid hover (Runner.LateUpdate).</summary>
    public void LateTick()
    {
        if (_root == null || !_visible || !_group.interactable || _anim < 0.5f) return;
#if DEBUG
        if (AutoScreenshots.Running) return; // unattended: no hover, wherever the real pointer happens to be
#endif
        var mouse = PointerMouse();
        if (mouse != null) UpdateHover(mouse.position.ReadValue());
    }

    /// <summary>
    /// The physical mouse that moved last. Mouse.current can be a virtual mouse device (the game has one for
    /// controllers) whose position sits at the screen centre, which made hover stick there.
    /// </summary>
    private static Mouse? PointerMouse()
    {
        Mouse? best = null;
        double bestTime = double.MinValue;
        var devices = InputSystem.devices;
        for (int i = 0; i < devices.Count; i++)
        {
            if (devices[i] is Mouse m && m.native && m.enabled && m.lastUpdateTime > bestTime)
            {
                best = m;
                bestTime = m.lastUpdateTime;
            }
        }
        return best ?? Mouse.current;
    }

    /// <summary>
    /// Only real controls catch the pointer: hooked buttons, the search box, scroll viewports/scrollbars and the
    /// panel backgrounds (which keep clicks away from the game). Labels, decorations and anything cloned from the
    /// game (avatars, side panel) are made click-through, so nothing invisible can sit on top of a button.
    /// </summary>
    private void StripRaycasts()
    {
        if (_root == null) return;
        _keepRaycast.Clear();
        foreach (var button in _buttons) KeepSelectable(button);
        KeepSelectable(_search);
        foreach (var sr in _scrolls)
        {
            if (sr == null) continue;
            if (sr.viewport != null && sr.viewport.TryGetComponent<Graphic>(out var vg)) _keepRaycast.Add(vg);
            KeepSelectable(sr.verticalScrollbar);
        }

        foreach (var g in _root.GetComponentsInChildren<Graphic>(true))
        {
            if (g == null || !g.raycastTarget || _keepRaycast.Contains(g)) continue;
            var name = g.gameObject.name;
            if (name == "Dim" || name == "Panel" || name == "Side panel" || name == "Backdrop") continue;
            g.raycastTarget = false;
        }
    }

    private void KeepSelectable(Selectable? s)
    {
        if (s == null) return;
        if (s.targetGraphic != null) _keepRaycast.Add(s.targetGraphic);
        if (s.TryGetComponent<Graphic>(out var own)) _keepRaycast.Add(own);
    }

    private void ApplyAnimation()
    {
        float e = _visible ? 1f - (1f - _anim) * (1f - _anim) : _anim * _anim;
        _group.alpha = e;
        float s = Mathf.Lerp(0.96f, 1f, e);
        _frame.localScale = new Vector3(s, s, 1f);
    }

    private void Hook(Button button, Action action)
    {
        button.onClick = new Button.ButtonClickedEvent(); // drop persistent calls of cloned game buttons
        button.onClick.AddListener(() =>
        {
            try { action(); }
            catch (Exception e) { Plugin.Log.LogError($"Stats menu button failed: {e}"); }
        });
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        _buttons.Add(button);
    }

    // ---------------------------------------------------------------- build

    private void Build()
    {
        _buttons.Clear();
        _scrolls.Clear();
        _tabs.Clear();
        _pillValues.Clear();
        _matchesPlayedItem = null;
        _rangeButtons.Clear();
        _cards.Clear();
        _rivalHeaders.Clear();
        _cellButtons.Clear();
        _rowHeads.Clear();
        _colHeads.Clear();
        _cellRects.Clear();
        _gridRings = null;
        _search = null;
        _matrixViewport = null;
        _hoverR = _hoverC = -1;
        _leftAvatar = null;

        _root = new GameObject("BonkBook.Menu") { layer = UiKit.UiLayer };
        _root.SetActive(false);
        _root.transform.SetParent(_host, false);
        var canvas = _root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = SortingOrder;
        var scaler = _root.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;
        _root.AddComponent<GraphicRaycaster>();
        _group = _root.AddComponent<CanvasGroup>();
        _group.alpha = 0f;
        _anim = 0f;

        var staging = new GameObject("Staging") { layer = UiKit.UiLayer };
        staging.SetActive(false);
        staging.transform.SetParent(_root.transform, false);
        _staging = staging.transform;

        // Dim the game behind the menu (also keeps clicks away from the game's own uGUI).
        var dim = UiKit.Image(_root.transform, "Dim", new SpriteStyle(null, new Color(0f, 0f, 0f, 0.35f)), raycast: true);
        dim.rectTransform.Fill();

        _frame = UiKit.Rect("Frame", _root.transform);
        _frame.anchorMin = _frame.anchorMax = new Vector2(0.5f, 0.5f);
        _frame.pivot = new Vector2(0.5f, 0.5f);
        _frame.sizeDelta = new Vector2(1920f, 1080f);
        _frame.anchoredPosition = Vector2.zero;

        BuildLeftPanel();
        BuildTabs();      // before the right panel, so the panel covers the bottom of the tabs
        var right = UiKit.Image(_frame, "Panel", _theme.Panel, raycast: true);
        right.rectTransform.At(RightX, PanelY, RightW, PanelH);
        BuildTopBar(right.rectTransform);
        BuildRivals(right.rectTransform);
        BuildLobby(right.rectTransform);
        BuildFooter(right.rectTransform);
        BuildCloseButton();
        StripRaycasts(); // once: rows, cells and avatars added later never catch the pointer
    }

    // ---- left: "Your Score"-style totals panel

    private void BuildLeftPanel()
    {
        var t = _theme;
        RectTransform? container = null;
        if (t.InfoPanel != null && t.InfoScore != null)
        {
            try
            {
                if (!TryBuildLeftFromGame(out container)) container = null;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Stats menu: could not reuse the scoreboard side panel ({e.Message}); drawing it instead.");
                container = null;
                var partial = _frame.Find("Side panel");
                if (partial != null) UnityEngine.Object.DestroyImmediate(partial.gameObject);
            }
        }
        container ??= BuildLeftFallback();

        var list = container.gameObject.AddComponent<VerticalLayoutGroup>();
        list.childAlignment = TextAnchor.UpperCenter;
        list.childControlWidth = true;
        list.childControlHeight = true;
        list.childForceExpandWidth = true;
        list.childForceExpandHeight = false;
        list.spacing = 0f;

        _leftCaption = UiKit.Text(container, "Caption", "", t.Pill.With(color: t.Muted, size: 20f, style: FontStyles.Normal), TextAlignmentOptions.Center, 12f);
        UiKit.Layout(_leftCaption.gameObject, prefH: 30f);

        string[] labels = { "KOs Received", "Knockout Ratio", "Elims Dealt", "Elims Received", "Self KOs / Elims", "Holes Played", "Matches Played" };
        foreach (var label in labels)
        {
            var item = UiKit.Rect("Stat " + label, container);
            var v = item.gameObject.AddComponent<VerticalLayoutGroup>();
            v.childAlignment = TextAnchor.MiddleCenter;
            v.childControlWidth = false;
            v.childControlHeight = false;
            v.childForceExpandWidth = false;
            v.childForceExpandHeight = false;
            v.spacing = 2f;
            UiKit.Layout(item.gameObject, flexH: 1f);

            BuildPill(item, label);
            var value = UiKit.Text(item, "Value", "-", t.Value, TextAlignmentOptions.Center, 14f);
            value.rectTransform.sizeDelta = new Vector2(240f, Mathf.Max(34f, t.Value.Size + 6f));
            _pillValues.Add(value);
            if (label == "Matches Played") _matchesPlayedItem = item.gameObject;
        }
    }

    private bool TryBuildLeftFromGame(out RectTransform? container)
    {
        var t = _theme;
        var info = t.InfoPanel!;
        container = null;
        Vector2 size = info.rect.size;
        // From the scoreboard prefab (not under a sized canvas) stretched panels report a tiny rect: use the
        // scoreboard's in-match size instead; the panel's children are anchored to it, so they follow.
        if (size.x < 50f || size.y < 200f) size = new Vector2(LeftW, PanelH);

        string? titlePath = t.InfoTitle != null ? UiKit.RelativePath(info, t.InfoTitle) : null;
        string scorePath = UiKit.RelativePath(info, t.InfoScore!);
        string? avatarPath = t.InfoAvatar != null ? UiKit.RelativePath(info, t.InfoAvatar) : null;
        string? extraPath = t.InfoExtraStats != null && t.InfoExtraStats != info ? UiKit.RelativePath(info, t.InfoExtraStats) : null;

        var clone = (RectTransform)UiKit.CloneStripped(info.gameObject, _staging, _frame).transform;
        clone.name = "Side panel";
        clone.localScale = Vector3.one;
        clone.localRotation = Quaternion.identity;
        clone.At(LeftX, PanelY, size.x, size.y);

        // Where the local score label ends, measured on the sized clone (in its own space).
        var corners = new Vector3[4];
        var cloneScore = clone.Find(scorePath) as RectTransform;
        float topInset = 240f;
        if (cloneScore != null)
        {
            cloneScore.GetWorldCorners(corners);
            float scoreBottom = clone.InverseTransformPoint(corners[0]).y;
            topInset = Mathf.Clamp(clone.rect.yMax - scoreBottom + 6f, 80f, size.y * 0.6f);
        }

        if (extraPath != null)
        {
            var extra = clone.Find(extraPath);
            if (extra != null) UnityEngine.Object.DestroyImmediate(extra.gameObject);
        }

        // If the panel's cream background is drawn by a parent in the game (not part of this object), add one.
        bool hasBackdrop = false;
        float area = size.x * size.y;
        foreach (var img in clone.GetComponentsInChildren<Image>(true))
        {
            if (img.color.a < 0.5f) continue;
            var r = img.rectTransform.rect;
            if (r.width * r.height >= area * 0.6f) { hasBackdrop = true; break; }
        }
        if (!hasBackdrop)
        {
            var backdrop = UiKit.Image(clone, "Backdrop", t.Panel, raycast: true);
            backdrop.rectTransform.Fill();
            backdrop.transform.SetAsFirstSibling();
        }

        var score = clone.Find(scorePath)?.GetComponent<TMP_Text>();
        var title = titlePath != null ? clone.Find(titlePath)?.GetComponent<TMP_Text>() : null;
        if (score == null)
        {
            UnityEngine.Object.DestroyImmediate(clone.gameObject);
            return false;
        }
        _leftBig = score;
        if (!score.enableAutoSizing && score.rectTransform.rect.width > 100f) // a real width to fit into
        {
            score.enableAutoSizing = true;
            score.fontSizeMax = score.fontSize;
            score.fontSizeMin = Mathf.Max(14f, score.fontSize * 0.4f);
        }
        score.textWrappingMode = TextWrappingModes.NoWrap;
        if (title != null)
        {
            _leftTitle = title;
            title.enableAutoSizing = true;
            title.fontSizeMax = title.fontSize;
            title.fontSizeMin = Mathf.Max(12f, title.fontSize * 0.6f);
            title.textWrappingMode = TextWrappingModes.NoWrap;
        }
        else
        {
            _leftTitle = UiKit.Text(clone, "Title", "", _theme.Heading, TextAlignmentOptions.Center, 14f);
            _leftTitle.rectTransform.At(10f, 150f, size.x - 20f, 50f);
        }
        if (avatarPath != null) _leftAvatar = clone.Find(avatarPath)?.GetComponent<Image>();

        container = UiKit.Rect("Stats", clone).Fill(16f, topInset, 16f, 18f);
        return true;
    }

    private RectTransform BuildLeftFallback()
    {
        var t = _theme;
        var panel = UiKit.Image(_frame, "Side panel", t.Panel, raycast: true).rectTransform.At(LeftX, PanelY, LeftW, PanelH);
        var band = UiKit.Image(panel, "Band", new SpriteStyle(UiKit.RoundedSprite, t.Accent)).rectTransform.At(0f, 0f, LeftW, 150f);
        var stripes = UiKit.Image(band, "Stripes", new SpriteStyle(UiKit.StripesSprite, new Color(1f, 1f, 1f, 0.22f)) { Type = Image.Type.Tiled });
        stripes.rectTransform.Fill(6f, 6f, 6f, 6f);
        UiKit.Image(panel, "Card", t.Panel).rectTransform.At(22f, 74f, LeftW - 44f, 120f);

        var ring = UiKit.Image(panel, "Avatar", new SpriteStyle(UiKit.CircleSprite, Color.white)).rectTransform.At((LeftW - 96f) / 2f, 26f, 96f, 96f);
        var mask = UiKit.Image(ring, "Mask", new SpriteStyle(UiKit.CircleSprite, Color.white));
        mask.rectTransform.Fill(5f, 5f, 5f, 5f);
        mask.gameObject.AddComponent<Mask>().showMaskGraphic = false;
        _leftAvatar = UiKit.Image(mask.transform, "Icon", new SpriteStyle(t.DefaultAvatar, Color.white));
        _leftAvatar.rectTransform.Fill();

        _leftTitle = UiKit.Text(panel, "Title", "", t.Heading, TextAlignmentOptions.Center, 14f);
        _leftTitle.rectTransform.At(10f, 128f, LeftW - 20f, 50f);
        _leftBig = UiKit.Text(panel, "Score", "0", t.Big, TextAlignmentOptions.Center, 18f);
        _leftBig.rectTransform.At(10f, 176f, LeftW - 20f, 56f);
        return UiKit.Rect("Stats", panel).Fill(16f, 240f, 16f, 18f);
    }

    private void BuildPill(Transform parent, string label)
    {
        var t = _theme;
        if (t.PillTemplate != null)
        {
            var size = t.PillTemplate.rect.size;
            var clone = (RectTransform)UiKit.CloneStripped(t.PillTemplate.gameObject, _staging, parent).transform;
            clone.localScale = Vector3.one;
            // Prefab rects can be tiny (stretched, no sized canvas): fall back to the in-match pill size.
            clone.sizeDelta = new Vector2(size.x >= 200f ? size.x : 252f, size.y >= 24f ? size.y : 32f);
            var text = clone.GetComponentInChildren<TMP_Text>(true);
            if (text != null)
            {
                text.text = label;
                text.enableAutoSizing = true;
                text.fontSizeMax = text.fontSize;
                text.fontSizeMin = Mathf.Max(10f, text.fontSize * 0.6f);
                text.textWrappingMode = TextWrappingModes.NoWrap;
                return;
            }
            UnityEngine.Object.DestroyImmediate(clone.gameObject);
        }

        var pill = UiKit.Image(parent, "Pill", t.PillBg);
        pill.rectTransform.sizeDelta = new Vector2(252f, 32f);
        var stripes = UiKit.Image(pill.transform, "Stripes", new SpriteStyle(UiKit.StripesSprite, new Color(1f, 1f, 1f, 0.35f)) { Type = Image.Type.Tiled });
        stripes.rectTransform.Fill(3f, 3f, 3f, 3f);
        var l = UiKit.Text(pill.transform, "Label", label, t.Pill, TextAlignmentOptions.Center, 12f);
        l.rectTransform.Fill(8f, 0f, 8f, 0f);
    }

    // ---- tabs + close button

    private void BuildTabs()
    {
        var t = _theme;
        float x = RightX + 40f;
        float visible = 72f;
        for (int i = 0; i < TabNames.Length; i++)
        {
            int index = i;
            var tab = new Tab();
            Button button;
            Vector2 size;
            if (t.Tabs != null)
            {
                // Source button and colour by position, so the leftmost tab is green like the game's.
                var source = t.Tabs.tabButtons[i % t.Tabs.tabButtons.Length];
                size = ((RectTransform)source.transform).rect.size;
                if (size.x < 80f || size.y < 30f) size = new Vector2(270f, 64f);
                var clone = UiKit.CloneStripped(source.gameObject, _staging, _frame);
                clone.name = "Tab " + TabNames[i];
                tab.Rect = (RectTransform)clone.transform;
                tab.Indicator = clone.transform.GetChild(0).gameObject;
                tab.Label = clone.transform.GetChild(1).GetComponent<TMP_Text>();
                tab.LabelColor = tab.Label.color;
                tab.Native = true;
                StripTabExtras(clone.transform, tab.Label.transform, tab.Indicator.transform);
                button = clone.GetComponent<Button>();
                if (button == null)
                {
                    Graphic g = clone.GetComponent<Graphic>();
                    if (g == null) g = tab.Label;
                    button = UiKit.Button(clone, g);
                }
            }
            else
            {
                size = new Vector2(270f, 64f);
                var bg = UiKit.Image(_frame, "Tab " + TabNames[i], new SpriteStyle(UiKit.RoundedSprite, t.TabColors[i % t.TabColors.Length]), raycast: true);
                tab.Rect = bg.rectTransform;
                tab.Label = UiKit.Text(bg.transform, "Label", "", t.TabLabel, TextAlignmentOptions.Center, 14f);
                tab.Label.rectTransform.Fill(12f, 0f, 12f, 12f);
                tab.LabelColor = t.TabLabel.Color;
                button = UiKit.Button(bg.gameObject, bg);
            }

            tab.Label.text = TabNames[i];
            tab.Label.textWrappingMode = TextWrappingModes.NoWrap;
            tab.Label.enableAutoSizing = true;
            tab.Label.fontSizeMax = tab.Label.fontSize;
            tab.Label.fontSizeMin = Mathf.Max(12f, tab.Label.fontSize * 0.6f);

            var rt = tab.Rect;
            rt.localScale = Vector3.one;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = size;
            // Tabs stick out above the panel by TabVisibleToWidth x their width, like the Match Setup / Courses /
            // Rules tabs of the game's match setup menu; the panel (built after, so drawn on top) hides the rest.
            float covered = Mathf.Max(0f, size.y - Mathf.Round(size.x * TabVisibleToWidth));
            tab.BasePos = new Vector2(x + size.x / 2f, -(PanelY - size.y / 2f + covered));
            rt.anchoredPosition = tab.BasePos;
            CentreTabLabel(tab.Label, rt, covered);
            x += size.x + Mathf.Round(size.x * TabGapToWidth);

            Hook(button, () => SelectTab(index));
            _tabs.Add(tab);
            visible = size.y - covered;
        }
        BuildTabKeyHint(x, visible);
    }

    /// <summary>
    /// A keycap reading "Tab" right of the last tab, centred on the part of the tabs above the panel. Shown only during a
    /// peek (see SetInteractive): the menu can't be clicked then, so Tab is the way to switch.
    /// </summary>
    private void BuildTabKeyHint(float x, float visible)
    {
        var t = _theme;
        const float w = 86f, h = 48f, edge = 5f;
        var key = UiKit.Rect("Tab key hint", _frame);
        key.At(x + 6f, PanelY - visible / 2f - h / 2f - 4f, w, h);
        // Darker bottom edge under a lighter cap, like a keyboard key.
        var shadow = UiKit.Image(key, "Edge", new SpriteStyle(UiKit.RoundedSprite, NativeTheme.Rgb(0xB8A888)));
        shadow.rectTransform.Fill();
        var cap = UiKit.Image(key, "Cap", new SpriteStyle(UiKit.RoundedSprite, t.Panel.Color));
        cap.rectTransform.Fill(0f, 0f, 0f, edge);
        var label = UiKit.Text(cap.transform, "Label", "Tab", t.TabLabel.With(size: 26f), TextAlignmentOptions.Center, 14f);
        label.rectTransform.Fill(6f, 0f, 6f, 2f);
        key.gameObject.SetActive(false);
        _tabKeyHint = key.gameObject;
    }

    /// <summary>
    /// The game's tab buttons can carry extras (a notification dot, etc.) that its own scripts normally hide. Keep
    /// only the selection indicator and the label (and their insides); turn off every other child, and anything named
    /// like a dot/badge/notification.
    /// </summary>
    private static void StripTabExtras(Transform tab, Transform label, Transform indicator)
    {
        foreach (Transform child in tab)
        {
            if (child == label || child == indicator) continue;
            if (child.gameObject.activeSelf) child.gameObject.SetActive(false);
        }
        foreach (var t in tab.GetComponentsInChildren<Transform>(false))
        {
            if (t == tab || t == label || t == indicator) continue;
            string n = t.name.ToLowerInvariant();
            foreach (var junk in TabJunkNames)
            {
                if (!n.Contains(junk)) continue;
                t.gameObject.SetActive(false);
                break;
            }
        }
    }

    /// <summary>Move the label so it is vertically centred in the part of the tab above the panel edge.</summary>
    private static void CentreTabLabel(TMP_Text label, RectTransform tab, float covered)
    {
        var lrt = label.rectTransform;
        if (lrt.parent != tab) return;
        var v = label.verticalAlignment;
        if (v != VerticalAlignmentOptions.Middle && v != VerticalAlignmentOptions.Geometry &&
            v != VerticalAlignmentOptions.Capline) return; // rect centre isn't the text centre; leave it
        // In the tab's local space; TMP margins (x l, y t, z r, w b) shrink the text area inside the rect.
        float labelCentre = lrt.localPosition.y + lrt.rect.center.y + (label.margin.w - label.margin.y) / 2f;
        float visibleCentre = tab.rect.center.y + covered / 2f; // middle of the uncovered top part
        float shift = visibleCentre - labelCentre;
        if (Mathf.Abs(shift) > 2f) lrt.anchoredPosition += new Vector2(0f, shift);
    }

    private void BuildCloseButton()
    {
        var t = _theme;
        RectTransform rt;
        Button button;
        if (t.CloseButton != null)
        {
            var size = ((RectTransform)t.CloseButton.transform).rect.size;
            var clone = UiKit.CloneStripped(t.CloseButton.gameObject, _staging, _frame);
            clone.name = "Close";
            rt = (RectTransform)clone.transform;
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
            float s = Mathf.Clamp(56f / Mathf.Max(size.x, size.y), 0.5f, 2.5f);
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.sizeDelta = size;
            rt.localScale = new Vector3(s, s, 1f);
            button = clone.GetComponent<Button>();
        }
        else
        {
            var bg = UiKit.Image(_frame, "Close", new SpriteStyle(UiKit.RoundedSprite, NativeTheme.Rgb(0xE5483D)), raycast: true);
            rt = bg.rectTransform;
            rt.sizeDelta = new Vector2(56f, 56f);
            var x = UiKit.Text(bg.transform, "X", "X", t.Title.With(color: Color.white, size: 34f, style: FontStyles.Bold), TextAlignmentOptions.Center);
            x.rectTransform.Fill();
            button = UiKit.Button(bg.gameObject, bg);
        }
        rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = new Vector2(RightX + RightW - 6f, -(PanelY - 6f));
        Hook(button, Close);
    }

    // ---- control row, right: the shared range switch (the tab's own controls are built with the tab)

    private void BuildTopBar(RectTransform panel)
    {
        for (int i = 0; i < StatsModel.RangeNames.Length; i++)
        {
            var range = (StatsRange)i;
            var b = SmallButton(panel, StatsModel.RangeNames[i], RangeX0 + i * (RangeW + 8f), ControlsY, RangeW, ControlH, () =>
            {
                if (StatsModel.Pick(range)) _dirty = true;
            });
            _rangeButtons.Add((b.Bg, b.Label));
        }
    }

    // ---- rivals tab

    private void BuildRivals(RectTransform panel)
    {
        var t = _theme;
        var root = UiKit.Rect("Rivals", panel).Fill();
        _rivalsRoot = root.gameObject;

        BuildCards(root);
        BuildSearch(root);
        float countX = ControlsX + SearchW + 20f;
        _rivalsCount = UiKit.Text(root, "Count", "", t.Row.With(color: t.Muted, size: 22f, style: FontStyles.Normal), TextAlignmentOptions.Left, 12f);
        _rivalsCount.rectTransform.At(countX, ControlsY, RangeX0 - 20f - countX, ControlH);

        var header = UiKit.Rect("Rivals header", root).At(0f, RivalsHeaderY, RightW - ScrollbarW, RivalsHeaderH);
        for (int i = 0; i < StatsModel.RivalColumns.Length; i++)
        {
            int column = i;
            float x = i == 0 ? 104f : RivalColX0 + (i - 1) * RivalColW;
            float w = i == 0 ? RivalColX0 - 120f : RivalColW;
            var hit = UiKit.Image(header, "Sort " + StatsModel.RivalColumns[i], new SpriteStyle(null, new Color(1f, 1f, 1f, 0f)), raycast: true);
            hit.rectTransform.At(x, 0f, w, RivalsHeaderH);
            var label = UiKit.Text(hit.transform, "Label", StatsModel.RivalColumns[i], t.ColumnHeader.With(size: Mathf.Min(t.ColumnHeader.Size, 24f)),
                i == 0 ? TextAlignmentOptions.Left : TextAlignmentOptions.Center, 12f);
            label.rectTransform.Fill();
            _rivalHeaders.Add(label);
            Hook(UiKit.Button(hit.gameObject, hit), () =>
            {
                StatsModel.SortRivalsBy(column);
                _dirty = true;
            });
        }

        _rivalsContent = BuildScroll(root, "Rivals list", RivalsY, PanelH - RivalsY - FooterH, out var viewport);
        _rivalsEmpty = UiKit.Text(viewport, "Empty", "", t.Row.With(color: t.Muted, style: FontStyles.Normal), TextAlignmentOptions.Center, 14f);
        _rivalsEmpty.rectTransform.Fill(20f, 20f, 20f, 20f);
    }

    /// <summary>The three callout cards under the control row (filled by <see cref="FillCard"/>).</summary>
    private void BuildCards(RectTransform root)
    {
        var t = _theme;
        string[] titles = { "Nemesis", "Favourite victim", "Closest rivalry" };
        Color[] colors = { t.Received, t.Dealt, t.TabColors[1] };
        float cardW = (RightW - 72f - 2f * CardGap) / 3f;
        for (int i = 0; i < 3; i++)
        {
            // A box in a light tint of the card's colour, with a 2 px border of the same colour a bit stronger.
            var cardColor = Color.Lerp(t.Panel.Color, colors[i], 0.12f);
            var bg = UiKit.Image(root, "Card " + titles[i], new SpriteStyle(UiKit.RoundedSprite, Color.Lerp(t.Panel.Color, colors[i], 0.45f)));
            bg.rectTransform.At(36f + i * (cardW + CardGap), CardY, cardW, CardH);
            UiKit.Image(bg.transform, "Fill", new SpriteStyle(UiKit.RoundedSprite, cardColor)).rectTransform.Fill(2f, 2f, 2f, 2f);
            var titleColor = CellInk.Readable(colors[i], cardColor, 3f);
            var title = UiKit.Text(bg.transform, "Title", titles[i], t.Pill.With(color: titleColor, size: 22f, style: FontStyles.Bold), TextAlignmentOptions.Left, 12f);
            title.rectTransform.At(18f, 6f, cardW - 36f, 28f);
            // One line under the title, all centred on the same y (lineMid): the avatar (its box), the name (its
            // cap height) and on the right the big "YOU-THEM" knockout tally (the digits' own glyph box: TMP
            // "Midline" = geometry alignment; the smaller number and the dash are raised onto the same centre in
            // FillCard). The tally rect is taller than the line so the 58 pt digits keep their size.
            float lineMid = CardRowY + CardRowH / 2f;
            var avatarSlot = UiKit.Rect("Avatar slot", bg.transform).At(16f, CardRowY, 54f, CardRowH);
            var tally = UiKit.Text(bg.transform, "Tally", "", t.Big.With(size: 58f, style: FontStyles.Bold), TextAlignmentOptions.MidlineRight, 16f);
            // 28 px from the card's right edge (the cards are 20 px apart); the rect leaves
            // ~8 px above/below the digits inside the card.
            tally.rectTransform.At(cardW - CardTallyRight - CardTallyW, lineMid - 32f, CardTallyW, 64f);
            float textW = cardW - 80f - CardTallyW - CardTallyRight - 14f;
            var name = UiKit.Text(bg.transform, "Name", "", t.Row, TextAlignmentOptions.Left, 12f);
            name.rectTransform.At(80f, CardRowY, textW, CardRowH);
            if (HasCapLine(name)) name.alignment = TextAlignmentOptions.CaplineLeft; // cap-height centre on lineMid
            _cards.Add(new Card { Root = bg.gameObject, AvatarSlot = avatarSlot, Name = name, Tally = tally, Background = cardColor });
        }
    }

    /// <summary>Search box (TMP_InputField). While it is selected InputGuard reports "typing", so K doesn't toggle.</summary>
    private void BuildSearch(RectTransform root)
    {
        var t = _theme;
        var bg = UiKit.Image(root, "Search", new SpriteStyle(UiKit.RoundedSprite, Color.white), raycast: true);
        bg.rectTransform.At(ControlsX, ControlsY, SearchW, ControlH);
        var go = bg.gameObject;
        go.SetActive(false); // configure before TMP_InputField's OnEnable
        var area = UiKit.Rect("Text Area", bg.transform).Fill(18f, 4f, 18f, 4f);
        area.gameObject.AddComponent<RectMask2D>();
        var style = t.Row.With(style: FontStyles.Normal, size: Mathf.Min(t.Row.Size, 24f));
        var placeholder = UiKit.Text(area, "Placeholder", "Search players...", style.With(color: t.Muted), TextAlignmentOptions.Left);
        placeholder.rectTransform.Fill();
        placeholder.overflowMode = TextOverflowModes.Overflow;
        var text = UiKit.Text(area, "Text", "", style, TextAlignmentOptions.Left);
        text.rectTransform.Fill();
        text.richText = false;
        text.overflowMode = TextOverflowModes.Overflow;

        var field = go.AddComponent<TMP_InputField>();
        field.textViewport = area;
        field.textComponent = text;
        field.placeholder = placeholder;
        if (style.Font != null) field.fontAsset = style.Font;
        field.pointSize = style.Size;
        field.targetGraphic = bg;
        field.lineType = TMP_InputField.LineType.SingleLine;
        field.characterLimit = 40;
        field.richText = false;
        field.caretColor = style.Color;
        field.customCaretColor = true;
        field.caretWidth = 2;
        field.selectionColor = new Color(t.Accent.r, t.Accent.g, t.Accent.b, 0.5f);
        field.navigation = new Navigation { mode = Navigation.Mode.None };
        field.text = StatsModel.Search;
        field.onValueChanged.AddListener(v =>
        {
            StatsModel.Search = v ?? "";
            _dirty = true;
        });
        go.SetActive(true);
        _search = field;
    }

    // ---- lobby tab

    private void BuildLobby(RectTransform panel)
    {
        var t = _theme;
        var root = UiKit.Rect("Lobby", panel).Fill();
        _lobbyRoot = root.gameObject;

        _lobbyMessage = UiKit.Text(root, "Not in lobby", "Not in a lobby — see Rivals for your record against everyone",
            t.Row.With(color: t.Muted, style: FontStyles.Normal), TextAlignmentOptions.Center, 14f);
        _lobbyMessage.rectTransform.At(40f, 80f, RightW - 80f, PanelH - 80f - FooterH);

        var body = UiKit.Rect("Body", root).Fill();
        _lobbyBody = body.gameObject;

        // Control row, left: cell content (KOs | Elims | KOs / Elims), then the shading toggle. Hidden with the body when not
        // in a lobby; the lobby rebuild only restyles them.
        float x = ControlsX;
        for (int i = 0; i < StatsModel.CellModeNames.Length; i++)
        {
            var mode = (CellMode)i;
            var b = SmallButton(body, StatsModel.CellModeNames[i], x, ControlsY, CellModeW[i], ControlH, () =>
            {
                StatsModel.Cells = _cellMode.Value = mode;
                _dirty = true;
            });
            _cellButtons.Add((b.Bg, b.Label));
            x += CellModeW[i] + ControlGap;
        }
        x += 24f - ControlGap;
        var shading = SmallButton(body, "Shading", x, ControlsY, ShadingW, ControlH, () =>
        {
            _gridShading.Value = !_gridShading.Value;
            _dirty = true;
        });
        _shadingLabel = shading.Label;
        _shadingBg = shading.Bg;

        // Matrix: fixed header (avatars + names), scrolling rows.
        _matrixHeader = UiKit.Rect("Matrix header", body).At(0f, MatrixHeaderY, RightW - ScrollbarW, MatrixHeaderH);
        _matrixContent = BuildScroll(body, "Matrix", MatrixY, MatrixRowsMaxH, out var mViewport);
        _matrixArea = (RectTransform)mViewport.parent;
        _matrixViewport = mViewport;
        _matrixEmpty = UiKit.Text(mViewport, "Empty", "", t.Row.With(color: t.Muted, style: FontStyles.Normal), TextAlignmentOptions.Center, 14f);
        _matrixEmpty.rectTransform.Fill(20f, 20f, 20f, 20f);
    }

    private (Image Bg, TMP_Text Label) SmallButton(Transform parent, string text, float x, float y, float w, float h, Action action)
    {
        var t = _theme;
        var bg = UiKit.Image(parent, "Button " + text, t.PillBg, raycast: true);
        bg.sprite = UiKit.RoundedSprite;
        bg.type = Image.Type.Sliced;
        bg.rectTransform.At(x, y, w, h);
        var label = UiKit.Text(bg.transform, "Label", text, t.Pill.With(size: Mathf.Min(t.Pill.Size, 24f)), TextAlignmentOptions.Center, 12f);
        label.rectTransform.Fill(10f, 0f, 10f, 0f);
        Hook(UiKit.Button(bg.gameObject, bg), action);
        return (bg, label);
    }

    // ---- footer

    private void BuildFooter(RectTransform panel)
    {
        var t = _theme;
        _footer = UiKit.Text(panel, "Footer", "", t.Row.With(color: t.Muted, size: 22f, style: FontStyles.Normal), TextAlignmentOptions.Left, 12f);
        _footer.rectTransform.At(36f, PanelH - FooterH + 10f, RightW - 72f, 50f);
    }

    // ---- scroll view

    private RectTransform BuildScroll(Transform parent, string name, float y, float h, out RectTransform viewport)
    {
        var t = _theme;
        var area = UiKit.Rect(name + " scroll", parent).At(0f, y, RightW, h);
        var sr = area.gameObject.AddComponent<ScrollRect>();
        sr.horizontal = false;
        sr.vertical = true;
        sr.movementType = ScrollRect.MovementType.Clamped;
        sr.scrollSensitivity = 40f;
        sr.inertia = true;
        sr.decelerationRate = 0.12f;

        var vpImage = UiKit.Image(area, "Viewport", new SpriteStyle(null, new Color(1f, 1f, 1f, 0f)), raycast: true);
        viewport = vpImage.rectTransform.Fill(0f, 0f, ScrollbarW, 0f);
        vpImage.gameObject.AddComponent<RectMask2D>();

        var content = UiKit.Rect("Content", viewport);
        content.anchorMin = new Vector2(0f, 1f);
        content.anchorMax = new Vector2(1f, 1f);
        content.pivot = new Vector2(0.5f, 1f);
        content.sizeDelta = Vector2.zero;
        content.anchoredPosition = Vector2.zero;
        var v = content.gameObject.AddComponent<VerticalLayoutGroup>();
        v.childControlWidth = true;
        v.childControlHeight = true;
        v.childForceExpandWidth = true;
        v.childForceExpandHeight = false;
        content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // Thin rounded scrollbar in the panel's colours.
        var track = UiKit.Image(area, "Scrollbar", new SpriteStyle(UiKit.RoundedSprite, Color.Lerp(t.Panel.Color, t.Muted, 0.25f)), raycast: true);
        track.rectTransform.anchorMin = new Vector2(1f, 0f);
        track.rectTransform.anchorMax = new Vector2(1f, 1f);
        track.rectTransform.pivot = new Vector2(1f, 0.5f);
        track.rectTransform.sizeDelta = new Vector2(10f, -12f);
        track.rectTransform.anchoredPosition = new Vector2(-8f, 0f);
        var sliding = UiKit.Rect("Sliding area", track.transform).Fill();
        var handle = UiKit.Image(sliding, "Handle", new SpriteStyle(UiKit.RoundedSprite, Color.Lerp(t.Muted, t.Row.Color, 0.3f)), raycast: true);
        handle.rectTransform.Fill();
        var bar = track.gameObject.AddComponent<Scrollbar>();
        bar.handleRect = handle.rectTransform;
        bar.targetGraphic = handle;
        bar.direction = Scrollbar.Direction.BottomToTop;
        bar.navigation = new Navigation { mode = Navigation.Mode.None };

        sr.viewport = viewport;
        sr.content = content;
        sr.verticalScrollbar = bar;
        sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
        _scrolls.Add(sr);
        return content;
    }

    // ---------------------------------------------------------------- refresh

    public void SelectTab(int tab)
    {
        if (StatsModel.Tab == tab) return;
        StatsModel.Tab = tab;
        _dirty = true;
    }

    private void Refresh()
    {
        _dirty = false;
        var tracker = Plugin.Tracker;
        _shownVersion = tracker.Version;
        _shownInMatch = StatsModel.InMatch;
        var range = StatsModel.Range;
        var view = StatsModel.View(range);
        ReadLobby(view);

        RefreshTabs();
        RefreshRange(range);
        RefreshLeft(view, StatsModel.RangeText(range));
        bool lobby = StatsModel.Tab == StatsModel.TabLobby;
        _rivalsRoot.SetActive(!lobby);
        _lobbyRoot.SetActive(lobby);
        if (lobby) RefreshLobby(view);
        else RefreshRivals(view);
        UpdateFooter();
    }

    private void RefreshTabs()
    {
        for (int i = 0; i < _tabs.Count; i++)
        {
            var tab = _tabs[i];
            bool selected = i == StatsModel.Tab;
            if (tab.Native)
            {
                // Same as the game's MenuTabs: indicator child on, selection text colour, +-2 degree tilt.
                if (tab.Indicator != null) tab.Indicator.SetActive(selected);
                tab.Label.color = selected ? _theme.TabSelectedText : tab.LabelColor;
            }
            else
            {
                tab.Label.color = selected ? Color.white : tab.LabelColor;
                tab.Rect.localScale = selected ? new Vector3(1.05f, 1.05f, 1f) : Vector3.one;
            }
            tab.Rect.localRotation = Quaternion.Euler(0f, 0f, selected ? 2f : -2f);
            tab.Rect.anchoredPosition = tab.BasePos + (selected ? new Vector2(0f, 6f) : Vector2.zero);
        }
    }

    private void RefreshRange(StatsRange range)
    {
        bool inMatch = StatsModel.InMatch;
        for (int i = 0; i < _rangeButtons.Count; i++)
        {
            bool enabled = i != (int)StatsRange.Match || inMatch;
            StyleToggle(_rangeButtons[i], selected: i == (int)range, enabled);
        }
    }

    private void StyleToggle((Image Bg, TMP_Text Label) b, bool selected, bool enabled = true)
    {
        var t = _theme;
        if (!enabled)
        {
            b.Bg.color = Color.Lerp(t.PillBg.Color, t.Panel.Color, 0.6f);
            var c = t.Muted;
            c.a = 0.55f;
            b.Label.color = c;
            return;
        }
        b.Bg.color = selected ? t.Accent : t.PillBg.Color;
        b.Label.color = selected ? t.Row.Color : t.Pill.Color;
    }

    private void RefreshLeft(StatsView view, string range)
    {
        var t = view.Totals;
        _leftTitle.text = "Knockouts";
        _leftBig.text = t.KnockoutsDealt.ToString();
        _leftCaption.text = $"dealt, {range}";
        string[] values =
        {
            t.KnockoutsReceived.ToString(),
            StatsModel.Ratio(t.KnockoutsDealt, t.KnockoutsReceived),
            t.EliminationsDealt.ToString(),
            t.EliminationsReceived.ToString(),
            $"{t.SelfKnockouts} / {t.SelfEliminations}",
            t.HolesPlayed.ToString(),
            t.MatchesFinished.ToString(),
        };
        for (int i = 0; i < values.Length; i++) _pillValues[i].text = values[i];
        if (_matchesPlayedItem != null) _matchesPlayedItem.SetActive(StatsModel.Range != StatsRange.Match);

        UpdateLeftAvatar();
    }

    /// <summary>
    /// Side-panel avatar = the local player's icon. Icons are pooled sprites loaded on demand (the large one may not
    /// exist yet), and the cloned panel starts with the game's placeholder face, so this is re-checked every lobby
    /// check (1 s), on every tab: large icon, else medium icon, else the local player's lobby icon.
    /// </summary>
    private void UpdateLeftAvatar()
    {
        if (_leftAvatar == null) return;
        try
        {
            var icon = LocalIcon(large: true) ?? LocalIcon(large: false);
            if (icon == null)
                foreach (var p in _lobby)
                    if (p.IsLocal && p.Icon != null) { icon = p.Icon; break; }
            if (icon != null && _leftAvatar.sprite != icon) _leftAvatar.sprite = icon;
        }
        catch (Exception e)
        {
            if (_leftAvatarFailed) return;
            _leftAvatarFailed = true;
            Plugin.Log.LogWarning($"Side-panel avatar could not be updated: {e.Message}");
        }
    }

    private void UpdateFooter()
    {
        _footer.text = $"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION}   -   {Plugin.ToggleKeyName} or Esc to close";
#if DEBUG
        _footer.text += DebugTools.FooterTag(_theme.Received);
#endif
    }

    private string SortArrow(bool sorted, bool desc) => sorted ? " " + (desc ? Glyph('▼', "v") : Glyph('▲', "^")) : "";

    // ---- rivals

    private void RefreshRivals(StatsView view)
    {
        var t = _theme;
        var all = StatsModel.BuildRivals(view);
        var rows = StatsModel.FilterRivals(all);

        var (nemesis, victim, closest) = StatsModel.Callouts(all);
        // Tally emphasis: nemesis = their number big, favourite victim = yours, closest rivalry = equal.
        FillCard(0, nemesis, TallySmall, 1f);
        FillCard(1, victim, 1f, TallySmall);
        FillCard(2, closest, 1f, 1f);

        for (int i = 0; i < _rivalHeaders.Count; i++)
        {
            bool sorted = StatsModel.RivalSort == i;
            _rivalHeaders[i].text = StatsModel.RivalColumns[i] + SortArrow(sorted, StatsModel.RivalDesc);
        }
        string search = StatsModel.Search.Trim();
        _rivalsCount.text = search.Length > 0 ? $"{rows.Count} of {all.Count} players" : $"{all.Count} players";

        UiKit.DestroyChildren(_rivalsContent);
        _rivalsEmpty.gameObject.SetActive(rows.Count == 0);
        _rivalsEmpty.text = all.Count == 0
            ? $"No knockouts or eliminations involving you {StatsModel.RangeText(StatsModel.Range)} yet."
            : $"No players match \"{Escape(search)}\".";

        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var row = RowBase(_rivalsContent, RowH, t.RowColors[i % t.RowColors.Length]);
            Avatar(row, RivalIcon(r.Key), 30f, 0f, 64f, RowH);
            UiKit.Text(row, "Name", Escape(r.Name), t.Row, TextAlignmentOptions.Left, 14f).rectTransform.At(104f, 0f, RivalColX0 - 120f, RowH);
            NumberCell(row, r.KoDealt, t.Dealt, RivalColX0, RivalColW, RowH);
            NumberCell(row, r.KoReceived, t.Received, RivalColX0 + RivalColW, RivalColW, RowH);
            var net = r.Net;
            var netStyle = net == 0 ? t.Number : t.Number.With(color: net > 0 ? t.Dealt : t.Received, style: FontStyles.Bold);
            UiKit.Text(row, "Net", net > 0 ? "+" + net : net.ToString(), netStyle, TextAlignmentOptions.Center, 12f)
                .rectTransform.At(RivalColX0 + 2 * RivalColW, 0f, RivalColW, RowH);
            NumberCell(row, r.ElimDealt, t.Dealt, RivalColX0 + 3 * RivalColW, RivalColW, RowH);
            NumberCell(row, r.ElimReceived, t.Received, RivalColX0 + 4 * RivalColW, RivalColW, RowH);
            NumberCell(row, r.Holes, null, RivalColX0 + 5 * RivalColW, RivalColW, RowH);
            NumberCell(row, r.Matches, null, RivalColX0 + 6 * RivalColW, RivalColW, RowH);
        }
        LayoutRebuilder.ForceRebuildLayoutImmediate(_rivalsContent);
    }

    private const float TallySmall = 0.62f;

    private (float Digit, float Dash)? _tallyMetrics;

    private static string Em(float v) => v.ToString("0.###", CultureInfo.InvariantCulture) + "em";

    /// <summary>
    /// Visual middles (height of the glyph box centre above the baseline, in em) of a digit and of the en dash in
    /// the tally's font, from the glyph metrics (fallback fonts searched for the dash). Falls back to cap height / 2
    /// and x-height / 2 from the face info, then to typical values.
    /// </summary>
    private (float Digit, float Dash) TallyMetrics(TMP_Text text)
    {
        if (_tallyMetrics is { } cached) return cached;
        float digit = 0.36f, dash = 0.26f;
        bool exact = false;
        try
        {
            var font = text.font;
            if (font != null)
            {
                var face = font.faceInfo;
                float em = face.pointSize > 0 ? face.scale / face.pointSize : 0f;
                if (GlyphMid(font, '0', out float d)) { digit = d; exact = true; }
                else if (em > 0f && face.capLine > 0f) digit = face.capLine / 2f * em;
                if (GlyphMid(font, '–', out float e)) dash = e;
                else if (em > 0f && face.meanLine > 0f) { dash = face.meanLine / 2f * em; exact = false; }
                else exact = false;
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"Tally metrics unavailable ({e.Message}); using typical values.");
        }
        var result = (digit, dash);
        if (exact) // else retried next time (dynamic fonts add glyphs on first use)
        {
            _tallyMetrics = result;
            Plugin.Log.LogDebug($"Rivals card tally: digit middle {digit:0.###} em, dash middle {dash:0.###} em (glyphs).");
        }
        return result;
    }

    private static bool GlyphMid(TMP_FontAsset font, char c, out float mid)
    {
        mid = 0f;
        var fonts = new List<TMP_FontAsset> { font };
        if (font.fallbackFontAssetTable != null) fonts.AddRange(font.fallbackFontAssetTable);
        foreach (var f in fonts)
        {
            if (f == null) continue;
            f.HasCharacter(c, false, true);
            if (f.characterLookupTable == null || !f.characterLookupTable.TryGetValue(c, out var ch) || ch?.glyph == null) continue;
            var m = ch.glyph.metrics;
            var face = f.faceInfo;
            if (m.height <= 0f || face.pointSize <= 0f) continue;
            mid = (m.horizontalBearingY - m.height / 2f) / face.pointSize * face.scale;
            return true;
        }
        return false;
    }

    private static bool HasCapLine(TMP_Text text) => text.font != null && text.font.faceInfo.capLine > 0f;

    private void FillCard(int index, StatsModel.RivalRow? r, float youScale, float themScale)
    {
        var card = _cards[index];
        card.Root.SetActive(r != null);
        if (r == null) return;
        var t = _theme;
        card.Name.text = Escape(r.Name);
        // Green = your KOs on them, red = theirs on you; shifted just enough to read on the card (large text: 3.5:1).
        string green = UiKit.Hex(CellInk.Readable(t.Dealt, card.Background, 3.5f));
        string red = UiKit.Hex(CellInk.Readable(t.Received, card.Background, 3.5f));
        string dash = UiKit.Hex(CellInk.Readable(t.Muted, card.Background, 3f));
        // Everything is centred on the big digits' visual middle (the rect centres their glyph box): a smaller
        // number would sit on the shared baseline, so it is raised by the difference between the two digit
        // middles; the dash by the difference between the digit middle and its own. Offsets are in em of the full
        // tally size (the <voffset> is outside the <size>), so they follow auto-size.
        var (digitMid, dashMid) = TallyMetrics(card.Tally);
        string Part(int v, float scale, string color)
        {
            if (scale >= 0.999f) return $"<color={color}>{v}</color>";
            return $"<voffset={Em(digitMid * (1f - scale))}><size={(scale * 100f).ToString("0", CultureInfo.InvariantCulture)}%>" +
                   $"<color={color}>{v}</color></size></voffset>";
        }
        string dashPart = $"<voffset={Em(digitMid - dashMid)}><color={dash}>–</color></voffset>";
        // Breathing room around the dash (TMP <space>, relative to the font size so it scales with auto-size).
        card.Tally.text = $"{Part(r.KoDealt, youScale, green)}<space=0.14em>{dashPart}<space=0.14em>{Part(r.KoReceived, themScale, red)}";
        UiKit.DestroyChildren(card.AvatarSlot);
        Avatar(card.AvatarSlot, RivalIcon(r.Key), 0f, 0f, 54f, CardRowH);
    }

    /// <summary>Their lobby icon if they are in your lobby, else their Steam avatar (filled in when it arrives).</summary>
    private Sprite? RivalIcon(string key) =>
        _iconByKey.TryGetValue(key, out var icon) && icon != null ? icon : SteamAvatars.For(key);

    // ---- lobby

    private void RefreshLobby(StatsView view)
    {
        for (int i = 0; i < _cellButtons.Count; i++) StyleToggle(_cellButtons[i], i == (int)StatsModel.Cells);
        bool shading = _gridShading.Value;
        _shadingLabel.text = shading ? "Shading: On" : "Shading: Off";
        StyleToggle((_shadingBg, _shadingLabel), shading);

        int n = _lobby.Count;
        bool inLobby = n > 0;
        _lobbyMessage.gameObject.SetActive(!inLobby);
        _lobbyBody.SetActive(inLobby);
        _lobbyMessage.text = _lobbyBroken
            ? "Lobby player list unavailable (see log) — see Rivals for your record against everyone"
            : "Not in a lobby — see Rivals for your record against everyone";

        // (a) matrix
        UiKit.DestroyChildren(_matrixHeader);
        UiKit.DestroyChildren(_matrixContent);
        _gridRings = null;
        _rowHeads.Clear();
        _colHeads.Clear();
        _cellRects.Clear();
        _hoverR = _hoverC = -1;
        _cellExact = null;
        if (_tooltip != null) _tooltip.gameObject.SetActive(false);
        bool show = n >= 2;
        _matrixEmpty.gameObject.SetActive(inLobby && !show);
        _matrixEmpty.text = "Waiting for other players to join.";
        if (show) BuildGrid(view, n, shading);
        else
        {
            _matrixHeader.At(0f, MatrixHeaderY, RightW - ScrollbarW, MatrixHeaderH);
            _matrixArea.At(0f, MatrixY, RightW, MatrixRowsMaxH);
        }
        LayoutRebuilder.ForceRebuildLayoutImmediate(_matrixContent);
    }

    private void BuildGrid(StatsView view, int n, bool shading)
    {
        var t = _theme;
        // Every lobby uses the max row/cell size (GridRowMax / GridCellMax) unless its players don't fit; then
        // rows, cells, the name column and fonts shrink, so up to 16 players fit without scrolling (rows only scroll
        // from 17, as a last resort). The totals count as one extra row and column (plus the divider gap / line). The
        // block (header + rows) is top-aligned a fixed margin under the control row (same y for every lobby size) and
        // centred horizontally; spare height stays at the bottom.
        int slots = n + 1;
        float rowH = Mathf.Clamp(Mathf.Floor((MatrixRowsMaxH - DividerW) / slots), GridRowMin, GridRowMax);
        float nameW = Mathf.Round(Mathf.Lerp(MatrixNameW, 230f, Mathf.InverseLerp(8f, 16f, n)));
        float cellW = Mathf.Clamp(Mathf.Floor((RightW - ScrollbarW - 60f - nameW - TotalGap) / slots), GridCellMin, GridCellMax);
        float rowsH = Mathf.Min(n * rowH + DividerW + rowH, MatrixRowsMaxH);

        var highlight = new Color(t.Accent.r, t.Accent.g, t.Accent.b, 0.55f);
        var dividerColor = Color.Lerp(t.Panel.Color, t.Muted, 0.6f);
        var totalTint = TotalRowTint(t);
        Color RowColor(int r) => r == n ? totalTint : _lobby[r].IsLocal ? t.LocalRow : t.RowColors[r % t.RowColors.Length];
        int max = GridValues(view, n, out var kos, out var elims);

        // Fonts and avatars follow the row height: at the max size the names roughly match the cell numbers.
        // auto-size (min 8) shrinks the numbers further for long values; names shrink (min 12) only when they don't fit.
        float numberSize = t.Number.Size * Mathf.Clamp(rowH / 48f, 0.75f, 1.3f * GridContentScale);
        float nameSize = Mathf.Round(numberSize * GridNameToNumber);
        float avatarH = Mathf.Min(rowH - 4f, Mathf.Max(60f * GridContentScale, Mathf.Round(rowH * 0.78f)));
        float avatarW = 64f * avatarH / 44f;
        float nameX = 24f + avatarW + 8f;
        var nameStyle = t.Row.With(size: nameSize);
        var headerStyle = t.ColumnHeader.With(size: nameSize);

        // Cell contents first (they don't depend on the column widths): background, ink, text and, for values shown
        // abbreviated (1000+), the exact numbers for the hover tooltip.
        var fills = new Color?[slots, slots];
        var inks = new Color[slots, slots];
        var texts = new string[slots, slots];
        _cellExact = new string?[slots, slots];
        for (int r = 0; r <= n; r++)
        for (int c = 0; c <= n; c++)
        {
            if (r == c) continue; // diagonal (and the blank corner)
            bool total = r == n || c == n;
            int k = kos[r, c], e = elims[r, c];
            int heat = StatsModel.HeatValue(k, e);
            bool filled = !total && shading && heat > 0 && max > 0;
            if (filled) fills[r, c] = HeatColor((float)heat / max);
            // Ink from what is really behind the text: the heat colour, or the row when unshaded.
            var (primary, secondary) = CellInk.For(fills[r, c] ?? RowColor(r), t.Row.Color, Color.white);
            inks[r, c] = primary;
            texts[r, c] = CellInk.Text(k, e, StatsModel.Cells, primary, secondary);
            _cellExact[r, c] = CellInk.ExactIfAbbreviated(k, e, StatsModel.Cells);
        }

        // Column widths: the Total column takes extra width from the player columns only when its widest total would
        // otherwise auto-shrink below the font of the player cells (their 90th-percentile width); the grid itself
        // keeps its size.
        var (playerW, totalW) = FitTotalColumn(n, cellW, numberSize, kos, elims);
        var cols = new GridColumns(n, nameW, playerW, totalW);
        float gridW = cols.Width, dividerX = cols.DividerX;

        float x0 = Mathf.Max(0f, Mathf.Floor((RightW - gridW - ScrollbarW) / 2f));
        _matrixHeader.At(x0, MatrixHeaderY, gridW, MatrixHeaderH);
        _matrixArea.At(x0, MatrixHeaderY + MatrixHeaderH, gridW + ScrollbarW, rowsH);
        _matrixContent.anchoredPosition = Vector2.zero;
        BuildGridHeader(cols, headerStyle, highlight, dividerColor);

        _gridRings = new Image?[slots, slots];
        for (int r = 0; r <= n; r++)
        {
            bool totalRow = r == n;
            // The Total row starts with the horizontal divider (flush under the last player row), then its own tint
            // (never the same as a player row). Its container itself is transparent.
            float top = totalRow ? DividerW : 0f;
            var rowColor = RowColor(r);
            var row = RowBase(_matrixContent, rowH + top, totalRow ? new Color(1f, 1f, 1f, 0f) : rowColor);
            if (totalRow)
            {
                UiKit.Image(row, "Tint", new SpriteStyle(null, totalTint)).rectTransform.At(0f, top, gridW, rowH);
                // From the rows' left edge to the right edge of the vertical line: the corner around the grid body.
                Divider(row, 0f, 0f, dividerX + DividerW, DividerW, dividerColor);
            }
            var head = UiKit.Image(row, "Head", new SpriteStyle(UiKit.RoundedSprite, highlight));
            head.rectTransform.At(16f, top + 3f, nameW - 22f, rowH - 6f);
            head.enabled = false;
            _rowHeads.Add(head);
            if (totalRow)
            {
                UiKit.Text(row, "Name", "Total", nameStyle, TextAlignmentOptions.Left, 12f).rectTransform.At(nameX, top, nameW - nameX - 8f, rowH);
            }
            else
            {
                var a = _lobby[r];
                Avatar(row, a.Icon, 24f, (rowH - avatarH) / 2f, avatarW, avatarH);
                UiKit.Text(row, "Name", Escape(a.Name), a.IsLocal ? nameStyle : nameStyle.With(style: FontStyles.Normal), TextAlignmentOptions.Left, 12f)
                    .rectTransform.At(nameX, 0f, nameW - nameX - 8f, rowH);
                Divider(row, dividerX, 0f, DividerW, rowH, dividerColor);
            }

            for (int c = 0; c <= n; c++)
            {
                bool totalCol = c == n;
                if (totalRow && totalCol) continue; // corner stays blank
                var cell = UiKit.Image(row, "Cell", new SpriteStyle(UiKit.RoundedSprite, new Color(1f, 1f, 1f, 0f)));
                cell.rectTransform.At(cols.X(c) + 3f, top + 3f, cols.W(c) - 6f, rowH - 6f);
                _cellRects.Add((cell.rectTransform, r, c));
                string text = "";
                var ink = t.Row.Color;
                bool total = totalRow || totalCol;
                if (r == c)
                {
                    // Diagonal: neutral, striped.
                    cell.color = Color.Lerp(t.Panel.Color, t.Muted, 0.18f);
                    var stripes = UiKit.Image(cell.transform, "Stripes", new SpriteStyle(UiKit.StripesSprite, new Color(1f, 1f, 1f, 0.45f)) { Type = Image.Type.Tiled });
                    stripes.rectTransform.Fill(2f, 2f, 2f, 2f);
                }
                else
                {
                    if (fills[r, c] is { } fill) cell.color = fill;
                    ink = inks[r, c];
                    text = texts[r, c];
                }

                var ring = UiKit.Image(cell.transform, "Hover", new SpriteStyle(UiKit.RingSprite, ink)); // readable on any shade
                ring.rectTransform.Fill(-2f, -2f, -2f, -2f);
                ring.enabled = false;
                _gridRings[r, c] = ring;

                // Guaranteed inner padding: auto-size shrinks the font (down to 8 pt), never into the padding.
                var style = t.Number.With(color: ink, size: numberSize);
                if (total) style = style.With(style: FontStyles.Bold);
                var label = UiKit.Text(cell.transform, "Value", text, style, TextAlignmentOptions.Center, 8f);
                label.rectTransform.Fill(CellPadX, 2f, CellPadX, 2f);
            }
        }
    }

    /// <summary>
    /// Knockouts and eliminations per (attacker row, victim column) of the lobby, with each row's total in column n and
    /// each column's total in row n. Returns the heat scale: the largest off-diagonal value (totals are never shaded).
    /// </summary>
    private int GridValues(StatsView view, int n, out int[,] kos, out int[,] elims)
    {
        kos = new int[n + 1, n + 1];
        elims = new int[n + 1, n + 1];
        int max = 0;
        for (int r = 0; r < n; r++)
        for (int c = 0; c < n; c++)
        {
            if (r == c) continue;
            var (k, e) = StatsModel.Cell(view, _lobby[r], _lobby[c]);
            kos[r, c] = k;
            elims[r, c] = e;
            kos[r, n] += k;  // attacker's total over all victims
            elims[r, n] += e;
            kos[n, c] += k;  // victim's total over all attackers
            elims[n, c] += e;
            max = Mathf.Max(max, StatsModel.HeatValue(k, e));
        }
        return max;
    }

    /// <summary>Lobby grid columns, left to right: names, n players, the divider gap, then the Total column (index n).</summary>
    private readonly struct GridColumns
    {
        public readonly int N;
        public readonly float NameW, PlayerW, TotalW;

        public GridColumns(int n, float nameW, float playerW, float totalW)
        {
            N = n;
            NameW = nameW;
            PlayerW = playerW;
            TotalW = totalW;
        }

        public float TotalX => NameW + N * PlayerW + TotalGap;
        public float DividerX => NameW + N * PlayerW + TotalGap / 2f - DividerW / 2f;
        public float Width => TotalX + TotalW + 12f;
        public float X(int c) => c == N ? TotalX : NameW + c * PlayerW;
        public float W(int c) => c == N ? TotalW : PlayerW;
    }

    /// <summary>Column headers: avatar above the name, both sized like the row headers (the header height is fixed).</summary>
    private void BuildGridHeader(in GridColumns cols, TextStyle headerStyle, Color highlight, Color dividerColor)
    {
        var t = _theme;
        int n = cols.N;
        // Split corner cell: a thin diagonal from the top-left (the row highlights' left edge) to the bottom-right (where
        // the first column meets the first row), "victim" above it by the column names, "attacker" below it by the rows.
        float cornerW = cols.NameW - 16f;
        var line = UiKit.Image(_matrixHeader, "Corner line", new SpriteStyle(null, dividerColor)).rectTransform;
        line.At(16f, 0f, Mathf.Sqrt(cornerW * cornerW + MatrixHeaderH * MatrixHeaderH), DividerW).pivot = new Vector2(0f, 0.5f);
        line.localEulerAngles = new Vector3(0f, 0f, -Mathf.Atan2(MatrixHeaderH, cornerW) * Mathf.Rad2Deg);
        var cornerStyle = t.ColumnHeader.With(color: t.Muted, size: 20f, style: FontStyles.Normal);
        UiKit.Text(_matrixHeader, "Victim", "victim", cornerStyle, TextAlignmentOptions.TopRight)
            .rectTransform.At(cols.NameW / 2f, 4f, cols.NameW / 2f - 10f, 30f);
        UiKit.Text(_matrixHeader, "Attacker", "attacker", cornerStyle, TextAlignmentOptions.BottomLeft)
            .rectTransform.At(24f, MatrixHeaderH - 36f, cols.NameW / 2f - 24f, 30f);
        const float headNameY = 42f;
        float headAvatarH = Mathf.Round(Mathf.Lerp(36f, 40f, Mathf.InverseLerp(GridCellMin, GridCellMax, cols.PlayerW)));
        float headAvatarW = Mathf.Min(Mathf.Round(64f * headAvatarH / 44f), cols.PlayerW - 8f);
        for (int c = 0; c <= n; c++)
        {
            float x = cols.X(c), w = cols.W(c);
            var head = UiKit.Image(_matrixHeader, "Head", new SpriteStyle(UiKit.RoundedSprite, highlight));
            head.rectTransform.At(x + 3f, 0f, w - 6f, MatrixHeaderH - 2f);
            head.enabled = false;
            _colHeads.Add(head);
            if (c == n)
            {
                UiKit.Text(_matrixHeader, "Total", "Total", headerStyle.With(style: FontStyles.Bold), TextAlignmentOptions.Center, 11f)
                    .rectTransform.At(x + 2f, headNameY, w - 4f, MatrixHeaderH - headNameY - 2f);
                continue;
            }
            var p = _lobby[c];
            Avatar(_matrixHeader, p.Icon, x + (w - headAvatarW) / 2f, headNameY - 1f - headAvatarH, headAvatarW, headAvatarH);
            UiKit.Text(_matrixHeader, "Name", Escape(p.Name), headerStyle, TextAlignmentOptions.Center, 11f)
                .rectTransform.At(x + 2f, headNameY, w - 4f, MatrixHeaderH - headNameY - 2f);
        }
        Divider(_matrixHeader, cols.DividerX, 0f, DividerW, MatrixHeaderH, dividerColor);
    }

    /// <summary>
    /// Widths of the player columns and the Total column. Normally all <paramref name="cellW"/>. If the widest total
    /// (bold) would get a smaller font than the player cells (the font their 90th-percentile-wide text fits at), the
    /// Total column grows and the player columns shrink by the same amount in total, until both fonts meet (at most
    /// double width). Widths are measured with the cell font at 100 pt and scale linearly with the size.
    /// </summary>
    private (float PlayerW, float TotalW) FitTotalColumn(int n, float cellW, float numberSize, int[,] kos, int[,] elims)
    {
        var mode = StatsModel.Cells;
        float totalWidest = 0f;
        var cells = new List<float>(n * n);
        for (int r = 0; r < n; r++)
        {
            totalWidest = Mathf.Max(totalWidest, Width100(CellInk.Text(kos[r, n], elims[r, n], mode, Color.black, Color.black), FontStyles.Bold));
            for (int c = 0; c < n; c++)
                if (r != c) cells.Add(Width100(CellInk.Text(kos[r, c], elims[r, c], mode, Color.black, Color.black), FontStyles.Normal));
        }
        if (totalWidest <= 0f || cells.Count == 0) return (cellW, cellW);
        cells.Sort();
        float cellWide = cells[Mathf.FloorToInt(0.9f * (cells.Count - 1))];

        float Font(float width100, float colW) =>
            width100 <= 0f ? numberSize : Mathf.Min(100f * (colW - 6f - 2f * CellPadX) / width100, numberSize);

        float playerW = cellW, totalW = cellW;
        for (float tw = cellW; tw <= cellW * 2f; tw += 1f)
        {
            float pw = Mathf.Floor((n * cellW + cellW - tw) / n);
            if (pw < GridCellMin * 0.75f) break;
            playerW = pw;
            totalW = tw;
            if (Font(totalWidest, tw) >= Font(cellWide, pw) - 0.01f) break;
        }
        return (playerW, totalW);
    }

    /// <summary>Preferred width of <paramref name="text"/> in the grid's number font at 100 pt (cached).</summary>
    private float Width100(string text, FontStyles style)
    {
        var font = _theme.Number.Font;
        if (_measureFont != font || _widthCache.Count > 4000)
        {
            _widthCache.Clear();
            _measureFont = font;
        }
        if (_widthCache.TryGetValue((text, style), out float w)) return w;
        if (_measure == null)
        {
            _measure = UiKit.Text(_lobbyRoot.transform, "Measure", "", _theme.Number.With(size: 100f), TextAlignmentOptions.Left);
            _measure.color = new Color(0f, 0f, 0f, 0f);
            _measure.rectTransform.At(0f, 0f, 0f, 0f);
        }
        _measure.fontStyle = style;
        w = _measure.GetPreferredValues(text).x;
        _widthCache[(text, style)] = w;
        return w;
    }

    /// <summary>
    /// Background of the Lobby grid's Total row: the faint alternating stripe pushed a bit further from the panel
    /// (stronger and warmer), so it differs from both row colours and never matches the last player row. Falls back
    /// to a light tint of the panel.
    /// </summary>
    private static Color TotalRowTint(NativeTheme t)
    {
        var panel = t.Panel.Color;
        Color stripe = panel;
        float bestDiff = 0f;
        foreach (var c in t.RowColors)
        {
            float diff = Mathf.Abs(c.r - panel.r) + Mathf.Abs(c.g - panel.g) + Mathf.Abs(c.b - panel.b);
            if (diff > bestDiff) { bestDiff = diff; stripe = c; }
        }
        var tint = bestDiff < 0.01f ? Color.Lerp(panel, t.Muted, 0.12f) : Color.LerpUnclamped(panel, stripe, 1.8f);
        tint.r = Mathf.Clamp01(tint.r);
        tint.g = Mathf.Clamp01(tint.g);
        tint.b = Mathf.Clamp01(tint.b);
        tint.a = 1f;
        return tint;
    }

    private static void Divider(Transform parent, float x, float y, float w, float h, Color color) =>
        UiKit.Image(parent, "Divider", new SpriteStyle(null, color)).rectTransform.At(x, y, w, h);

    // Warm heat palette (the game's cream / orange / deep red): 0 = no fill, max = deep red.
    private static readonly Color HeatLow = NativeTheme.Rgb(0xFFE2B0);
    private static readonly Color HeatMid = NativeTheme.Rgb(0xFF9E45);
    private static readonly Color HeatHigh = NativeTheme.Rgb(0xB8322A);

    private static Color HeatColor(float f)
    {
        f = Mathf.Clamp01(f);
        return f < 0.5f ? Color.Lerp(HeatLow, HeatMid, f * 2f) : Color.Lerp(HeatMid, HeatHigh, (f - 0.5f) * 2f);
    }

    /// <summary>
    /// Highlight the hovered cell, its mirror (victim vs attacker), its row's and column's total cells and their
    /// row/column headers. Index n (= lobby size) is the Total row / column.
    /// </summary>
    private void SetHover(int r, int c)
    {
        if (r == _hoverR && c == _hoverC) return;
        Mark(_hoverR, _hoverC, false);
        _hoverR = r;
        _hoverC = c;
        Mark(r, c, true);
        UpdateTooltip(r, c);
    }

    /// <summary>Over a cell whose value is abbreviated (1000+), a small tooltip above it shows the exact numbers.</summary>
    private void UpdateTooltip(int r, int c)
    {
        string? exact = _cellExact != null && r >= 0 ? _cellExact[r, c] : null;
        RectTransform? cellRect = null;
        if (exact != null)
        {
            foreach (var (rect, cr, cc) in _cellRects)
            {
                if (cr != r || cc != c) continue;
                cellRect = rect;
                break;
            }
        }
        if (exact == null || cellRect == null)
        {
            if (_tooltip != null) _tooltip.gameObject.SetActive(false);
            return;
        }
        EnsureTooltip();
        if (_tooltip == null || _tooltipText == null) return;

        _tooltipText.text = exact;
        var size = _tooltipText.GetPreferredValues(exact);
        float w = Mathf.Ceil(size.x) + 2f * TooltipPadX, h = Mathf.Ceil(size.y) + 2f * TooltipPadY;
        // Centred above the cell (below it if there is no room), inside the lobby page; top-left coordinates.
        var page = (RectTransform)_lobbyRoot.transform;
        var corners = new Vector3[4];
        cellRect.GetWorldCorners(corners); // bottom-left, top-left, top-right, bottom-right
        Vector2 top = page.InverseTransformPoint((corners[1] + corners[2]) * 0.5f);
        Vector2 bottom = page.InverseTransformPoint((corners[0] + corners[3]) * 0.5f);
        var area = page.rect;
        float x = Mathf.Clamp(top.x - area.xMin - w / 2f, 4f, Mathf.Max(4f, area.width - w - 4f));
        float y = area.yMax - top.y - h - 4f;
        if (y < 4f) y = area.yMax - bottom.y + 4f;
        _tooltip.At(x, y, w, h);
        _tooltip.SetAsLastSibling();
        _tooltip.gameObject.SetActive(true);
    }

    private void EnsureTooltip()
    {
        if (_tooltip != null) return;
        var t = _theme;
        // Dark label in the game's ink colour with the panel's cream text: stands out on any cell shade.
        var bgColor = t.Row.Color;
        bgColor.a = 0.94f;
        var bg = UiKit.Image(_lobbyRoot.transform, "Tooltip", new SpriteStyle(UiKit.RoundedSprite, bgColor));
        _tooltip = bg.rectTransform;
        var ink = CellInk.Readable(t.Panel.Color, t.Row.Color, 4.5f);
        _tooltipText = UiKit.Text(bg.transform, "Text", "", t.Row.With(color: ink, size: TooltipSize, style: FontStyles.Bold),
            TextAlignmentOptions.Center);
        _tooltipText.rectTransform.Fill();
        _tooltip.gameObject.SetActive(false);
    }

    private void Mark(int r, int c, bool on)
    {
        var rings = _gridRings;
        if (rings == null || r < 0) return;
        void Ring(int a, int b)
        {
            var img = rings[a, b];
            if (img != null) img.enabled = on;
        }
        int n = rings.GetLength(0) - 1;
        Ring(r, c);
        if (r < n && c < n)
        {
            if (r != c) Ring(c, r);
            Ring(r, n); // the attacker's total
            Ring(n, c); // the victim's total
        }
        _rowHeads[r].enabled = on;
        _colHeads[c].enabled = on;
    }

    /// <summary>Hover tracking by hit-testing (works whether or not the EventSystem delivers pointer events).</summary>
    private void UpdateHover(Vector2 pos)
    {
        if (_gridRings == null || StatsModel.Tab != StatsModel.TabLobby || _matrixViewport == null) return;
        int hr = -1, hc = -1;
        if (RectTransformUtility.RectangleContainsScreenPoint(_matrixViewport, pos, null))
        {
            foreach (var (rect, r, c) in _cellRects)
            {
                if (rect == null || !RectTransformUtility.RectangleContainsScreenPoint(rect, pos, null)) continue;
                hr = r;
                hc = c;
                break;
            }
        }
        SetHover(hr, hc);
    }

    /// <summary>Re-read the lobby players. Returns true if the list or any avatar changed.</summary>
    private bool ReadLobby(StatsView view)
    {
        _iconByKey.Clear();
        bool ok = StatsModel.ReadLobby(_lobby, view, _lobbyScratch);
        if (!ok && !_lobbyBroken) Plugin.Log.LogWarning("Lobby player list could not be read.");
        _lobbyBroken = !ok;
        foreach (var p in _lobby)
        {
            if (p.Icon == null) p.Icon = p.Guid != 0 ? IconOf(p.Guid) : null; // Debug build: sample players may bring one
            if (p.IsLocal && p.Icon == null) p.Icon = LocalIcon(large: false);
            if (!p.IsLocal && p.Key.Length > 0) _iconByKey[p.Key] = p.Icon;
        }

        var sig = new StringBuilder();
        sig.Append((int)StatsModel.Range).Append('|');
        foreach (var p in _lobby)
            sig.Append(p.Key).Append('=').Append(p.Name).Append('#').Append(p.Icon != null ? p.Icon.GetInstanceID() : 0).Append(';');
        string s = sig.ToString();
        if (s == _lobbySignature) return false;
        _lobbySignature = s;
        return true;
    }

    // ---------------------------------------------------------------- row helpers

    private static RectTransform RowBase(Transform content, float height, Color color)
    {
        var bg = UiKit.Image(content, "Row", new SpriteStyle(null, color));
        UiKit.Layout(bg.gameObject, prefH: height);
        return bg.rectTransform;
    }

    private void NumberCell(Transform row, int value, Color? nonZero, float x, float w, float h)
    {
        var t = _theme;
        var style = value == 0
            ? t.Number
            : t.Number.With(color: nonZero ?? t.Row.Color, style: FontStyles.Bold);
        UiKit.Text(row, "Number", value.ToString(), style, TextAlignmentOptions.Center, 12f).rectTransform.At(x, 0f, w, h);
    }

    /// <summary>Round player avatar: a copy of the scoreboard row's avatar if available, else a masked circle.</summary>
    private void Avatar(Transform parent, Sprite? icon, float x, float y, float w, float h)
    {
        var t = _theme;
        if (icon == null) icon = t.DefaultAvatar;
        if (t.AvatarTemplate != null && t.AvatarImagePath != null)
        {
            try
            {
                var clone = (RectTransform)UiKit.CloneStripped(t.AvatarTemplate.gameObject, _staging, parent).transform;
                clone.localScale = Vector3.one;
                clone.At(x, y, w, h);
                var le = clone.GetComponent<LayoutElement>();
                if (le != null) le.ignoreLayout = true;
                // Pure decoration: no cloned buttons/triggers, nothing that catches the pointer.
                foreach (var sel in clone.GetComponentsInChildren<Selectable>(true))
                {
                    try { UnityEngine.Object.DestroyImmediate(sel); } catch (Exception) { if (sel != null) sel.enabled = false; }
                }
                foreach (var trigger in clone.GetComponentsInChildren<EventTrigger>(true)) UnityEngine.Object.DestroyImmediate(trigger);
                foreach (var g in clone.GetComponentsInChildren<Graphic>(true)) g.raycastTarget = false;
                var img = clone.Find(t.AvatarImagePath)?.GetComponent<Image>();
                if (img != null && icon != null) img.sprite = icon;
                return;
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug($"Avatar clone failed, using drawn avatars: {e.Message}");
                t.AvatarTemplate = null;
            }
        }

        float d = Mathf.Min(w, h) - 8f;
        var ring = UiKit.Image(parent, "Avatar", new SpriteStyle(UiKit.CircleSprite, Color.white));
        ring.rectTransform.At(x + (w - d) / 2f, y + (h - d) / 2f, d, d);
        var mask = UiKit.Image(ring.transform, "Mask", new SpriteStyle(UiKit.CircleSprite, Color.white));
        mask.rectTransform.Fill(3f, 3f, 3f, 3f);
        mask.gameObject.AddComponent<Mask>().showMaskGraphic = false;
        var pic = UiKit.Image(mask.transform, "Icon", new SpriteStyle(icon, icon != null ? Color.white : t.Muted));
        pic.rectTransform.Fill();
    }

    // ---------------------------------------------------------------- misc helpers

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Sprite? IconOf(ulong guid)
    {
        try
        {
            if (PlayerIdentity.TryGetPlayer(guid, out var info) && info != null && info.PlayerId != null)
                return info.PlayerId.MediumIcon;
        }
        catch (Exception)
        {
            // no avatar
        }
        return null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Sprite? LocalIcon(bool large)
    {
        try
        {
            var local = GameManager.LocalPlayerInfo;
            if (local == null || local.PlayerId == null) return null;
            return large ? local.PlayerId.LargeIcon : local.PlayerId.MediumIcon;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The preferred glyph if the menu font (or its fallbacks) has it, else an ASCII stand-in.</summary>
    private string Glyph(char preferred, string fallback)
    {
        try
        {
            var font = _theme.Font;
            if (font != null && font.HasCharacter(preferred, true, false)) return preferred.ToString();
        }
        catch (Exception)
        {
            // fall through
        }
        return fallback;
    }

    private static string Escape(string s) => "<noparse>" + PlayerIdentity.PlainName(s) + "</noparse>";
}
