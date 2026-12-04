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

namespace KnockoutStats.Ui;

/// <summary>
/// The stats menu as a uGUI screen in the game's own style (see <see cref="NativeTheme"/> for where the look comes
/// from). Layout mirrors the Tab scoreboard at 1920x1080: "Your Score"-style side panel on the left (totals), big
/// cream panel on the right with coloured tabs on top (Lobby / Rivals) and one range switch (This match / This session /
/// All time) that applies to every tab and to the side panel.
///
/// Content is rebuilt only when the stats change (tracker version), the tab/range/sort changes, or the lobby player
/// list changes (checked once per second while open).
///
/// Clicks and the mouse wheel normally go through the game's EventSystem. If they don't arrive (no EventSystem,
/// module disabled...), LateTick hit-tests our buttons and scroll views itself; a 0.2 s guard prevents doubles.
/// </summary>
internal sealed class NativeStatsMenu
{
    // ---- geometry (reference 1920x1080, top-left origin), same places as the scoreboard
    private const float LeftX = 57f, PanelY = 146f, LeftW = 314f, PanelH = 840f;
    private const float RightX = 390f, RightW = 1474f;
    private const float ScrollbarW = 22f;
    private const float RowH = 48f, SmallRowH = 44f;
    private const float FooterH = 70f;
    private const float TabCoveredFraction = 0.4f; // share of each tab's height hidden behind the panel's top edge
    private const float FadeInSeconds = 0.12f, FadeOutSeconds = 0.08f;
    private const float ResetConfirmSeconds = 5f;
    private const float LobbyCheckSeconds = 1f;
    private const int SortingOrder = 30000;

    // rivals table
    private const float RivalColW = 138f;
    private static readonly float RivalColX0 = RightW - ScrollbarW - 30f - 7 * RivalColW;
    private const float CardY = 78f, CardH = 96f, CardGap = 20f, CardTallyW = 180f, CardTallyRight = 28f;
    private const float CardRowY = 36f, CardRowH = 52f; // avatar / name / tally line under the title (centre y 62)
    private const float SearchY = CardY + CardH + 12f, SearchW = 420f;
    private const float RivalsHeaderY = SearchY + 52f, RivalsHeaderH = 40f;
    private const float RivalsY = RivalsHeaderY + RivalsHeaderH;

    // shared range switch (top right of the panel, applies to every tab and the side panel)
    private const float RangeY = 18f, RangeW = 200f;
    private static readonly float RangeX0 = RightW - 60f - 3 * RangeW - 2 * 8f;

    // lobby grid: sized to the lobby (2-16 players) and centred in the space below the controls
    private const float ControlsY = 76f, CellModeW = 110f, ShadingW = 200f;
    private const float MatrixNameW = 300f;
    private const float MatrixHeaderY = 124f, MatrixHeaderH = 78f;
    private const float MatrixY = MatrixHeaderY + MatrixHeaderH;
    private const float MatrixBottom = PanelH - FooterH - 8f;
    private const float MatrixRowsMaxH = MatrixBottom - MatrixY;
    private const float CellPadX = 6f; // text inset inside each grid cell, left and right
    private const float GridRowMin = 34f, GridRowMax = 96f, GridCellMin = 64f, GridCellMax = 180f; // 16 players fit unscrolled
    /// <summary>
    /// 2-5 players: rows, cells, avatars and fonts grow up to this factor of the 6-player size (93 px rows, 180 px
    /// cells at the 1080p reference => about 107 / 207 px), then the grid just stays centred. Tune here.
    /// </summary>
    private const float SmallGridGrowMax = 1.15f;

    // Tabs by logical index (StatsModel.TabLobby / TabRivals); left to right as listed. Colours follow the position.
    private static readonly string[] TabNames = { "Lobby", "Rivals" };
    private static readonly int[] TabOrder = { StatsModel.TabLobby, StatsModel.TabRivals };
    private static readonly string[] TabJunkNames = { "dot", "badge", "notif", "pin", "new", "alert", "unread", "count", "bubble" };
    private static bool _tabJunkLogged;

    internal static int EventScrollFrame = -1;

    private readonly Transform _host;
    private readonly ConfigEntry<float> _scale;
    private readonly ConfigEntry<bool> _gridShading;

    private NativeTheme _theme = null!;
    private int _builtQuality = -1;
    private int _builtScore = -1;
    private bool _harvestedWithScene;
    private GameObject? _root;
    private CanvasGroup _group = null!;
    private RectTransform _frame = null!;
    private Transform _staging = null!;
    private GameObject? _ownEventSystem;

    private bool _visible;
    private float _anim;

    // state (tab, range, sort, cell mode and search live in StatsModel, shared with the simple window)
    private float _resetArmedUntil;
    private bool _dirty = true;
    private int _shownVersion = -1;
    private bool _shownInMatch;
    private float _lobbyCheckAt;
    private string _lobbySignature = "";

    // click/scroll bookkeeping
    private readonly List<(RectTransform Rect, Button Button, Action Action)> _buttons = new();
    private readonly List<ScrollRect> _scrolls = new();
    private int _eventClickFrame = -1;
    private Button? _lastClicked;
    private float _lastClickTime;
    private bool _mouseWasDown;
    private bool _pointerLogged;
    private Vector2 _pressPos;
    private Button? _pressHandled;     // lobby control already run on press; swallow its onClick/fallback
    private float _pressHandledTime;
    private Vector2 _loggedMousePos = new(-1f, -1f);
    private float _mouseLogAt;
    private bool _loggedFocus = true;
    private readonly List<GameObject> _lobbyControls = new();
    private float _refreshWindowStart;
    private int _refreshCount;
    private float _refreshRateLoggedAt = -100f;
    private int _raycastDumpFrame = -1;
    private bool _raycastDumped;
    private bool _stripLogged;
    private readonly HashSet<Graphic> _keepRaycast = new();

    // widgets
    private TMP_Text _leftTitle = null!;
    private TMP_Text _leftBig = null!;
    private TMP_Text _leftCaption = null!;
    private Image? _leftAvatar;
    private bool _leftAvatarFailed;
    private readonly List<TMP_Text> _pillValues = new();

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

    private TMP_Text _panelTitle = null!;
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

    private TMP_Text _footer = null!;
    private GameObject _resetButton = null!;
    private TMP_Text _resetLabel = null!;

    // data scratch
    private readonly List<StatsModel.LobbyPlayer> _lobby = new();
    private readonly List<(ulong Guid, ResolvedPlayer Player, bool IsLocal)> _lobbyScratch = new();
    private readonly Dictionary<string, Sprite?> _iconByKey = new();
    private bool _lobbyBroken;

    public NativeStatsMenu(Transform host, ConfigEntry<float> scale, ConfigEntry<bool> gridShading)
    {
        _host = host;
        _scale = scale;
        _gridShading = gridShading;
    }

    public bool Visible => _visible;

    // ---------------------------------------------------------------- open / close

    /// <summary>Show the menu. Returns false if it can't be built right now (no game font found yet).</summary>
    public bool Open()
    {
        if (_visible) return true;
        if (!EnsureBuilt()) return false;
        EnsureEventSystem();

        _visible = true;
        _dirty = true;
        _resetArmedUntil = 0f;
        _lobbyCheckAt = 0f;
        _root!.SetActive(true);
        _group.blocksRaycasts = true;
        _group.interactable = true;
        Refresh();
        ApplyAnimation();
        return true;
    }

    public void Close()
    {
        if (!_visible) return;
        _visible = false;
        _resetArmedUntil = 0f;
        if (_root != null)
        {
            _group.blocksRaycasts = false;
            _group.interactable = false;
        }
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
            Plugin.Log.LogInfo("Native stats menu: no game font found yet; using the simple window for now. " + string.Join("; ", theme.Notes));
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
        _builtQuality = theme.Quality;
        _builtScore = theme.Score;
        Plugin.Log.LogInfo($"Native stats menu {(rebuilt ? "rebuilt" : "built")} (theme quality {theme.Quality}/2, " +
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

            _ownEventSystem = new GameObject("KnockoutStats.EventSystem");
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

        if (_resetArmedUntil > 0f && now >= _resetArmedUntil)
        {
            _resetArmedUntil = 0f;
            UpdateFooter();
        }
    }

    /// <summary>Fallback input, after the EventSystem had its chance this frame (Runner.LateUpdate).</summary>
    public void LateTick()
    {
        var mouse = PointerMouse();
        var (pressing, pressedNow, releasedNow) = PointerButtons();
        if (_root == null || !_visible || _anim < 0.5f || mouse == null)
        {
            _mouseWasDown = pressing != null;
            return;
        }
        Vector2 pos = mouse.position.ReadValue();
        UpdateHover(pos);
        if (Plugin.DebugMode && !_raycastDumped) MaybeDumpRaycasts();

        // Press/release of any pointer device (mouse, pen, touch): the held state plus the per-frame flags, so a
        // press and release inside one input update (fast or injected clicks) is still seen.
        bool down = pressing != null;
        bool pressed = (down && !_mouseWasDown) || pressedNow != null;
        bool released = (!down && _mouseWasDown) || releasedNow != null;
        _mouseWasDown = down;
        var source = pressing ?? pressedNow ?? releasedNow;
        if (source != null) _pressPos = source.position.ReadValue();
        if (pressed && Plugin.DebugMode && !_pointerLogged)
        {
            _pointerLogged = true;
            LogPointerDevices(mouse, source);
        }
        if (Plugin.DebugMode) LogMouseTrail(pos);
        if (pressed && Plugin.DebugMode) LogPress(_pressPos);

        // Lobby controls run on press, by our own hit test, independent of EventSystem routing. The matching
        // onClick / release fallback is then swallowed (see Click).
        if (pressed)
        {
            int li = PickLobbyControl(_pressPos);
            if (li >= 0)
            {
                var (_, b, a) = _buttons[li];
                Click(b, a, fromEvents: false, direct: true);
                _pressHandled = b;
                _pressHandledTime = Time.unscaledTime;
            }
        }

        // Search box fallback: a press on it that the EventSystem didn't turn into a selection.
        if (pressed && _search != null && _search.isActiveAndEnabled &&
            RectTransformUtility.RectangleContainsScreenPoint((RectTransform)_search.transform, pos, null))
        {
            var es = EventSystem.current;
            if (es == null || es.currentSelectedGameObject != _search.gameObject)
            {
                if (es != null) es.SetSelectedGameObject(_search.gameObject);
                _search.ActivateInputField();
            }
        }

        // Button fallback: a click the EventSystem didn't deliver to one of our buttons (a same-button double
        // delivery is dropped by Click's 0.2 s guard).
        if (released && _pressHandled != null)
        {
            _pressHandled = null; // this press was a lobby control, already handled
        }
        else if (released && Time.frameCount - _eventClickFrame > 1)
        {
            int i = FallbackPick(_pressPos);
            if (i < 0 && _pressPos != pos) i = FallbackPick(pos);
            if (i >= 0) Click(_buttons[i].Button, _buttons[i].Action, fromEvents: false);
            else if (Plugin.DebugMode) Plugin.Log.LogInfo($"[DEBUG] Pointer release at {_pressPos.x:F0},{_pressPos.y:F0} (mouse {pos.x:F0},{pos.y:F0}): no menu button there");
        }

        float scroll = mouse.scroll.ReadValue().y;
        if (Mathf.Abs(scroll) > 0.01f && EventScrollFrame != Time.frameCount)
        {
            foreach (var sr in _scrolls)
            {
                if (sr == null || !sr.isActiveAndEnabled || sr.viewport == null) continue;
                if (!RectTransformUtility.RectangleContainsScreenPoint(sr.viewport, pos, null)) continue;
                var content = sr.content;
                float max = Mathf.Max(0f, content.rect.height - sr.viewport.rect.height);
                var p = content.anchoredPosition;
                p.y = Mathf.Clamp(p.y - Mathf.Sign(scroll) * 90f, 0f, max);
                content.anchoredPosition = p;
                sr.StopMovement();
                break;
            }
        }
    }

    /// <summary>
    /// The physical mouse that moved last. Mouse.current can be a virtual mouse device (the game has one for
    /// controllers) whose position sits at the screen centre, which made hover stick there and the fallback click
    /// test the wrong spot.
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

    /// <summary>The pointer device holding its press now, and any that went down / up during this frame.</summary>
    private static (Pointer? Holding, Pointer? PressedThisFrame, Pointer? ReleasedThisFrame) PointerButtons()
    {
        Pointer? holding = null, pressed = null, released = null;
        var devices = InputSystem.devices;
        for (int i = 0; i < devices.Count; i++)
        {
            if (devices[i] is not Pointer p || !p.enabled) continue;
            var press = p is Mouse m ? m.leftButton : p.press;
            if (press == null) continue;
            if (press.isPressed) holding ??= p;
            if (press.wasPressedThisFrame) pressed ??= p;
            if (press.wasReleasedThisFrame) released ??= p;
        }
        return (holding, pressed, released);
    }

    private static void LogPointerDevices(Mouse used, Pointer? clicked)
    {
        try
        {
            var sb = new StringBuilder("[DEBUG] Pointer devices on first click: cursor lock=").Append(Cursor.lockState)
                .Append(" visible=").Append(Cursor.visible).Append(", hover from '").Append(used.name)
                .Append("', press from '").Append(clicked != null ? clicked.name : "?").Append('\'');
            var current = Mouse.current;
            sb.Append(", Mouse.current='").Append(current != null ? current.name : "none").Append('\'');
            var devices = InputSystem.devices;
            for (int i = 0; i < devices.Count; i++)
            {
                if (devices[i] is not Pointer m) continue;
                var p = m.position.ReadValue();
                sb.Append("\n  ").Append(m.name).Append(" (").Append(m.GetType().Name).Append(") native=").Append(m.native).Append(" enabled=").Append(m.enabled)
                    .Append(" pos=").Append(p.x.ToString("F0")).Append(',').Append(p.y.ToString("F0"))
                    .Append(" press=").Append(m.press.isPressed).Append(" lastUpdate=").Append(m.lastUpdateTime.ToString("F2"));
            }
            var es = EventSystem.current;
            if (es != null && es.currentInputModule is InputSystemUIInputModule ui && ui.point != null && ui.point.action != null)
            {
                var p = ui.point.action.ReadValue<Vector2>();
                sb.Append("\n  UI module point action: ").Append(p.x.ToString("F0")).Append(',').Append(p.y.ToString("F0"))
                    .Append(" enabled=").Append(ui.point.action.enabled);
            }
            Plugin.Log.LogInfo(sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[DEBUG] Pointer device log failed: {e.Message}");
        }
    }

    /// <summary>Index in _buttons of the visible lobby control (KOs/Elims/Both/Shading) under the point, or -1.</summary>
    private int PickLobbyControl(Vector2 pos)
    {
        if (_lobbyControls.Count == 0) return -1;
        for (int i = _buttons.Count - 1; i >= 0; i--)
        {
            var (rect, button, _) = _buttons[i];
            if (rect == null || button == null || !_lobbyControls.Contains(rect.gameObject)) continue;
            if (!button.isActiveAndEnabled || !button.interactable) continue;
            if (RectTransformUtility.RectangleContainsScreenPoint(rect, pos, null)) return i;
        }
        return -1;
    }

    /// <summary>Debug: where the game thinks the mouse is (throttled), and focus changes.</summary>
    private void LogMouseTrail(Vector2 pos)
    {
        bool focused = Application.isFocused;
        if (focused != _loggedFocus)
        {
            _loggedFocus = focused;
            Plugin.Log.LogInfo($"[DEBUG] Game window focus: {(focused ? "gained" : "LOST")} (mouse {pos.x:F0},{pos.y:F0})");
        }
        float now = Time.unscaledTime;
        if (now < _mouseLogAt || (pos - _loggedMousePos).sqrMagnitude < 4f) return;
        _mouseLogAt = now + 0.5f;
        _loggedMousePos = pos;
        Plugin.Log.LogInfo($"[DEBUG] Game mouse at {pos.x:F0},{pos.y:F0} (top-left y {Screen.height - pos.y:F0}, screen {Screen.width}x{Screen.height}, focused={focused})");
    }

    /// <summary>Debug: every press the menu sees, with what the EventSystem hits there and the current selection.</summary>
    private void LogPress(Vector2 pos)
    {
        try
        {
            var rootT = _root!.transform;
            var es = EventSystem.current;
            var sb = new StringBuilder($"[DEBUG] Press seen at {pos.x:F0},{pos.y:F0} frame {Time.frameCount}: ");
            if (es == null) sb.Append("no EventSystem");
            else
            {
                var hits = new List<RaycastResult>();
                es.RaycastAll(new PointerEventData(es) { position = pos }, hits);
                sb.Append(hits.Count).Append(" hit(s)");
                for (int i = 0; i < hits.Count && i < 4; i++)
                {
                    var go = hits[i].gameObject;
                    sb.Append(i == 0 ? ": " : " | ").Append(go.transform.IsChildOf(rootT) ? UiKit.RelativePath(rootT, go.transform) : "(game) " + go.name);
                }
                var sel = es.currentSelectedGameObject;
                sb.Append("; selected=").Append(sel == null ? "none" : sel.name)
                    .Append("; module=").Append(es.currentInputModule != null ? es.currentInputModule.GetType().Name + (es.currentInputModule.enabled ? "" : " (disabled)") : "none");
            }
            int li = PickLobbyControl(pos);
            sb.Append("; lobby control=").Append(li < 0 ? "none" : NameOf(_buttons[li].Button));
            Plugin.Log.LogInfo(sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[DEBUG] Press log failed: {e.Message}");
        }
    }

    /// <summary>Topmost hooked button under <paramref name="pos"/> (last built wins), or -1.</summary>
    private int FallbackPick(Vector2 pos)
    {
        for (int i = _buttons.Count - 1; i >= 0; i--)
        {
            var (rect, button, _) = _buttons[i];
            if (button == null || !button.isActiveAndEnabled || !button.interactable) continue;
            if (RectTransformUtility.RectangleContainsScreenPoint(rect, pos, null)) return i;
        }
        return -1;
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
        foreach (var (_, button, _) in _buttons) KeepSelectable(button);
        KeepSelectable(_search);
        foreach (var sr in _scrolls)
        {
            if (sr == null) continue;
            if (sr.viewport != null && sr.viewport.TryGetComponent<Graphic>(out var vg)) _keepRaycast.Add(vg);
            KeepSelectable(sr.verticalScrollbar);
        }

        int stripped = 0;
        StringBuilder? log = Plugin.DebugMode && !_stripLogged ? new StringBuilder() : null;
        foreach (var g in _root.GetComponentsInChildren<Graphic>(true))
        {
            if (g == null || !g.raycastTarget || _keepRaycast.Contains(g)) continue;
            var name = g.gameObject.name;
            if (name == "Dim" || name == "Panel" || name == "Side panel" || name == "Backdrop") continue;
            g.raycastTarget = false;
            stripped++;
            if (log != null && stripped <= 25)
            {
                var r = g.rectTransform.rect;
                log.Append("\n  ").Append(UiKit.RelativePath(_root.transform, g.transform))
                    .Append(" (").Append(g.GetType().Name).Append(' ').Append(r.width.ToString("F0")).Append('x').Append(r.height.ToString("F0")).Append(')');
            }
        }
        if (log != null && stripped > 0)
        {
            _stripLogged = true;
            Plugin.Log.LogInfo($"[DEBUG] Stats menu: made {stripped} non-interactive graphic(s) click-through (first 25):{log}");
        }
    }

    private void KeepSelectable(Selectable? s)
    {
        if (s == null) return;
        if (s.targetGraphic != null) _keepRaycast.Add(s.targetGraphic);
        if (s.TryGetComponent<Graphic>(out var own)) _keepRaycast.Add(own);
    }

    /// <summary>Debug: once, when the Lobby tab is first fully shown, log what the EventSystem hits at its controls.</summary>
    private void MaybeDumpRaycasts()
    {
        if (StatsModel.Tab != StatsModel.TabLobby || _lobbyBody == null || !_lobbyBody.activeInHierarchy || _anim < 0.999f)
        {
            _raycastDumpFrame = -1;
            return;
        }
        if (_raycastDumpFrame < 0) _raycastDumpFrame = Time.frameCount + 3; // let layout settle
        if (Time.frameCount < _raycastDumpFrame) return;
        _raycastDumped = true;
        try
        {
            var rootT = _root!.transform;
            var es = EventSystem.current;
            var sb = new StringBuilder("[DEBUG] Lobby controls raycast check (EventSystem: ")
                .Append(es == null ? "none" : es.name).Append(", module: ")
                .Append(es != null && es.currentInputModule != null ? es.currentInputModule.GetType().Name : "none").Append(')');
            var hits = new List<RaycastResult>();
            var probes = new List<(string, RectTransform)>();
            for (int i = 0; i < _cellButtons.Count; i++) probes.Add((StatsModel.CellModeNames[i], _cellButtons[i].Bg.rectTransform));
            probes.Add(("Shading", _shadingBg.rectTransform));
            if (_rangeButtons.Count > 0) probes.Add(("Range " + StatsModel.RangeNames[0] + " (reference)", _rangeButtons[0].Bg.rectTransform));
            foreach (var (label, rt) in probes)
            {
                Vector2 p = RectTransformUtility.WorldToScreenPoint(null, rt.TransformPoint(rt.rect.center));
                sb.Append("\n  ").Append(label).Append(" @ ").Append(p.x.ToString("F0")).Append(',').Append(p.y.ToString("F0")).Append(':');
                if (es != null)
                {
                    hits.Clear();
                    es.RaycastAll(new PointerEventData(es) { position = p }, hits);
                    if (hits.Count == 0) sb.Append(" no EventSystem hits");
                    for (int i = 0; i < hits.Count && i < 6; i++)
                    {
                        var go = hits[i].gameObject;
                        sb.Append("\n    hit ").Append(i).Append(": ")
                            .Append(go.transform.IsChildOf(rootT) ? UiKit.RelativePath(rootT, go.transform) : "(game) " + go.name)
                            .Append(" [").Append(hits[i].module != null ? hits[i].module.GetType().Name : "?").Append(", depth ").Append(hits[i].depth).Append(']');
                    }
                    if (hits.Count > 0)
                    {
                        var handler = ExecuteEvents.GetEventHandler<IPointerClickHandler>(hits[0].gameObject);
                        sb.Append("\n    click handler: ").Append(handler == null ? "none" : UiKit.RelativePath(rootT, handler.transform));
                    }
                }
                int pick = FallbackPick(p);
                sb.Append("\n    fallback pick: ").Append(pick < 0 ? "none" : UiKit.RelativePath(rootT, _buttons[pick].Rect));
            }
            Plugin.Log.LogInfo(sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[DEBUG] Lobby raycast check failed: {e.Message}");
        }
    }

    private void ApplyAnimation()
    {
        float e = _visible ? 1f - (1f - _anim) * (1f - _anim) : _anim * _anim;
        _group.alpha = e;
        float s = Mathf.Clamp(_scale.Value, 0.5f, 1.5f) * Mathf.Lerp(0.96f, 1f, e);
        _frame.localScale = new Vector3(s, s, 1f);
    }

    private void Click(Button button, Action action, bool fromEvents, bool direct = false)
    {
        if (fromEvents) _eventClickFrame = Time.frameCount;
        float now = Time.unscaledTime;
        string source = direct ? "press hit test" : fromEvents ? "onClick" : "fallback";
        if (!direct && button == _pressHandled && now - _pressHandledTime < 3f)
        {
            if (Plugin.DebugMode) Plugin.Log.LogInfo($"[DEBUG] Click on {NameOf(button)} ({source}) ignored: already run on press");
            if (fromEvents) _pressHandled = null;
            return;
        }
        // One physical click = one action, even if both the EventSystem and the fallback report it.
        if (button == _lastClicked && now - _lastClickTime < 0.25f) // also covers onClick + press test in one frame
        {
            if (Plugin.DebugMode) Plugin.Log.LogInfo($"[DEBUG] Click on {NameOf(button)} ({source}) ignored: same click already handled");
            return;
        }
        _lastClicked = button;
        _lastClickTime = now;
        string before = Plugin.DebugMode ? ControlState() : "";
        try { action(); }
        catch (Exception e) { Plugin.Log.LogError($"Stats menu button failed: {e}"); }
        if (Plugin.DebugMode)
        {
            bool lobby = _lobbyRoot != null && button != null && button.transform.IsChildOf(_lobbyRoot.transform);
            Plugin.Log.LogInfo($"[DEBUG] {(lobby ? "Lobby control" : "Menu button")} clicked: {NameOf(button)} (source: {source}) " +
                               $"state before: {before}, after: {ControlState()}");
        }
    }

    private static string NameOf(Component? c) => c == null ? "(destroyed)" : c.gameObject.name;

    private string ControlState() =>
        $"tab={StatsModel.Tab} range={StatsModel.Range} cells={StatsModel.Cells} shading={_gridShading.Value} dirty={_dirty}";

    private void SetLobbyControls(bool on)
    {
        foreach (var go in _lobbyControls)
            if (go != null && go.activeSelf != on) go.SetActive(on);
    }

    private Button Hook(Button button, Action action)
    {
        if (Plugin.DebugMode && button.GetComponent<PointerProbe>() == null) button.gameObject.AddComponent<PointerProbe>();
        button.onClick = new Button.ButtonClickedEvent(); // drop persistent calls of cloned game buttons
        button.onClick.AddListener(() => Click(button, action, fromEvents: true));
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        _buttons.Add(((RectTransform)button.transform, button, action));
        return button;
    }

    // ---------------------------------------------------------------- build

    private void Build()
    {
        _buttons.Clear();
        _scrolls.Clear();
        _tabs.Clear();
        _pillValues.Clear();
        _rangeButtons.Clear();
        _cards.Clear();
        _rivalHeaders.Clear();
        _cellButtons.Clear();
        _lobbyControls.Clear();
        _rowHeads.Clear();
        _colHeads.Clear();
        _cellRects.Clear();
        _gridRings = null;
        _search = null;
        _matrixViewport = null;
        _hoverR = _hoverC = -1;
        _leftAvatar = null;

        _root = new GameObject("KnockoutStats.Menu") { layer = UiKit.UiLayer };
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
        StripRaycasts();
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

        string[] labels = { "KOs Received", "Knockout Ratio", "Elims Dealt", "Elims Received", "Self KOs / Elims", "Holes Played" };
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
        var built = new Tab[TabNames.Length];
        for (int pos = 0; pos < TabOrder.Length; pos++)
        {
            int index = TabOrder[pos];
            int i = pos; // source button / colour by position, so the leftmost tab is green like the game's
            var tab = new Tab();
            Button button;
            Vector2 size;
            if (t.Tabs != null)
            {
                var source = t.Tabs.tabButtons[i % t.Tabs.tabButtons.Length];
                size = ((RectTransform)source.transform).rect.size;
                if (size.x < 80f || size.y < 30f) size = new Vector2(270f, 64f);
                var clone = UiKit.CloneStripped(source.gameObject, _staging, _frame);
                clone.name = "Tab " + TabNames[index];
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
                    button = UiKit.Button(clone, g, () => { });
                }
            }
            else
            {
                size = new Vector2(270f, 64f);
                var bg = UiKit.Image(_frame, "Tab " + TabNames[index], new SpriteStyle(UiKit.RoundedSprite, t.TabColors[i % t.TabColors.Length]), raycast: true);
                tab.Rect = bg.rectTransform;
                tab.Label = UiKit.Text(bg.transform, "Label", "", t.TabLabel, TextAlignmentOptions.Center, 14f);
                tab.Label.rectTransform.Fill(12f, 0f, 12f, 12f);
                tab.LabelColor = t.TabLabel.Color;
                button = UiKit.Button(bg.gameObject, bg, () => { });
            }

            tab.Label.text = TabNames[index];
            tab.Label.textWrappingMode = TextWrappingModes.NoWrap;
            tab.Label.enableAutoSizing = true;
            tab.Label.fontSizeMax = tab.Label.fontSize;
            tab.Label.fontSizeMin = Mathf.Max(12f, tab.Label.fontSize * 0.6f);

            var rt = tab.Rect;
            rt.localScale = Vector3.one;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = size;
            // Tabs stick out above the panel; the panel (built after, so drawn on top) covers their lower ~40%,
            // like the Match Setup / Courses / Rules tabs of the match setup menu.
            float covered = Mathf.Clamp(size.y * TabCoveredFraction, 14f, size.y - 30f);
            tab.BasePos = new Vector2(x + size.x / 2f, -(PanelY - size.y / 2f + covered));
            rt.anchoredPosition = tab.BasePos;
            CentreTabLabel(tab.Label, rt, covered);
            x += size.x + 6f;

            Hook(button, () => SelectTab(index));
            built[index] = tab;
        }
        _tabs.AddRange(built); // indexed by logical tab
    }

    /// <summary>
    /// The game's tab buttons can carry extras (a notification dot, etc.) that its own scripts normally hide. Keep
    /// only the selection indicator and the label (and their insides); turn off every other child, and anything named
    /// like a dot/badge/notification. Names are logged once.
    /// </summary>
    private static void StripTabExtras(Transform tab, Transform label, Transform indicator)
    {
        var removed = new List<string>();
        foreach (Transform child in tab)
        {
            if (child == label || child == indicator) continue;
            if (!child.gameObject.activeSelf) continue;
            child.gameObject.SetActive(false);
            removed.Add(child.name);
        }
        foreach (var t in tab.GetComponentsInChildren<Transform>(false))
        {
            if (t == tab || t == label || t == indicator) continue;
            string n = t.name.ToLowerInvariant();
            foreach (var junk in TabJunkNames)
            {
                if (!n.Contains(junk)) continue;
                t.gameObject.SetActive(false);
                removed.Add(UiKit.RelativePath(tab, t));
                break;
            }
        }
        if (_tabJunkLogged) return;
        _tabJunkLogged = true;
        Plugin.Log.LogInfo(removed.Count > 0
            ? $"Stats menu: hid extra children of the cloned tab buttons: {string.Join(", ", removed)}."
            : "Stats menu: cloned tab buttons have no extra children.");
    }

    /// <summary>Move the label so it is vertically centred in the part of the tab above the panel edge.</summary>
    private static void CentreTabLabel(TMP_Text label, RectTransform tab, float covered)
    {
        try
        {
            var lrt = label.rectTransform;
            if (lrt.parent != tab) return;
            var v = label.verticalAlignment;
            if (v != VerticalAlignmentOptions.Middle && v != VerticalAlignmentOptions.Geometry &&
                v != VerticalAlignmentOptions.Capline) return; // rect centre isn't the text centre; leave it
            var r = lrt.rect;
            // In the tab's local space; TMP margins (x l, y t, z r, w b) shrink the text area inside the rect.
            float labelCentre = lrt.localPosition.y + r.center.y + (label.margin.w - label.margin.y) / 2f;
            float visibleCentre = tab.rect.center.y + covered / 2f; // middle of the uncovered top part
            float shift = visibleCentre - labelCentre;
            if (Mathf.Abs(shift) > 2f) lrt.anchoredPosition += new Vector2(0f, shift);
        }
        catch (Exception)
        {
            // cosmetic only
        }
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
            button = UiKit.Button(bg.gameObject, bg, () => { });
        }
        rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = new Vector2(RightX + RightW - 6f, -(PanelY - 6f));
        Hook(button, Close);
    }

    // ---- panel top bar: tab title + the shared range switch

    private void BuildTopBar(RectTransform panel)
    {
        var t = _theme;
        _panelTitle = UiKit.Text(panel, "Title", "", t.Title, TextAlignmentOptions.Left, 16f);
        _panelTitle.rectTransform.At(36f, RangeY - 4f, RangeX0 - 60f, 56f);
        for (int i = 0; i < StatsModel.RangeNames.Length; i++)
        {
            var range = (StatsRange)i;
            var b = SmallButton(panel, StatsModel.RangeNames[i], RangeX0 + i * (RangeW + 8f), RangeY, RangeW, 46f, () =>
            {
                if (StatsModel.Pick(range))
                {
                    _resetArmedUntil = 0f;
                    _dirty = true;
                }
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

        // Callout cards.
        string[] titles = { "Nemesis", "Favourite victim", "Closest rivalry" };
        Color[] colors = { t.Received, t.Dealt, t.TabColors[1] };
        float cardW = (RightW - 72f - 2f * CardGap) / 3f;
        for (int i = 0; i < 3; i++)
        {
            var cardColor = t.RowColors.Length > 1 ? t.RowColors[1] : t.PillBg.Color;
            var bg = UiKit.Image(root, "Card " + titles[i], new SpriteStyle(UiKit.RoundedSprite, cardColor));
            bg.rectTransform.At(36f + i * (cardW + CardGap), CardY, cardW, CardH);
            var stripe = UiKit.Image(bg.transform, "Accent", new SpriteStyle(UiKit.RoundedSprite, colors[i]));
            stripe.rectTransform.At(0f, 0f, 8f, CardH);
            var title = UiKit.Text(bg.transform, "Title", titles[i], t.Pill.With(color: colors[i], size: 22f, style: FontStyles.Bold), TextAlignmentOptions.Left, 12f);
            title.rectTransform.At(22f, 5f, cardW - 36f, 28f);
            // One line under the title, all centred on the same y (lineMid): the avatar (its box), the name (its
            // cap height) and on the right the big "YOU-THEM" knockout tally (the digits' own glyph box: TMP
            // "Midline" = geometry alignment; the smaller number and the dash are raised onto the same centre in
            // FillCard). The tally rect is taller than the line so the 58 pt digits keep their size.
            float lineMid = CardRowY + CardRowH / 2f;
            var avatarSlot = UiKit.Rect("Avatar slot", bg.transform).At(16f, CardRowY, 54f, CardRowH);
            var tally = UiKit.Text(bg.transform, "Tally", "", t.Big.With(size: 58f, style: FontStyles.Bold), TextAlignmentOptions.MidlineRight, 16f);
            // 28 px from the card's right edge (plus the 20 px gap to the next card's accent bar); the rect leaves
            // ~8 px above/below the digits inside the card.
            tally.rectTransform.At(cardW - CardTallyRight - CardTallyW, lineMid - 32f, CardTallyW, 64f);
            float textW = cardW - 80f - CardTallyW - CardTallyRight - 14f;
            var name = UiKit.Text(bg.transform, "Name", "", t.Row, TextAlignmentOptions.Left, 12f);
            name.rectTransform.At(80f, CardRowY, textW, CardRowH);
            if (HasCapLine(name)) name.alignment = TextAlignmentOptions.CaplineLeft; // cap-height centre on lineMid
            _cards.Add(new Card { Root = bg.gameObject, AvatarSlot = avatarSlot, Name = name, Tally = tally, Background = cardColor });
        }

        BuildSearch(root);
        _rivalsCount = UiKit.Text(root, "Count", "", t.Row.With(color: t.Muted, size: 22f, style: FontStyles.Normal), TextAlignmentOptions.Left, 12f);
        _rivalsCount.rectTransform.At(36f + SearchW + 20f, SearchY, 500f, 44f);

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
            Hook(UiKit.Button(hit.gameObject, hit, () => { }), () =>
            {
                StatsModel.SortRivalsBy(column);
                _dirty = true;
            });
        }

        _rivalsContent = BuildScroll(root, "Rivals list", RivalsY, PanelH - RivalsY - FooterH, out var viewport);
        _rivalsEmpty = UiKit.Text(viewport, "Empty", "", t.Row.With(color: t.Muted, style: FontStyles.Normal), TextAlignmentOptions.Center, 14f);
        _rivalsEmpty.rectTransform.Fill(20f, 20f, 20f, 20f);
    }

    /// <summary>Search box (TMP_InputField). While it is selected InputGuard reports "typing", so K doesn't toggle.</summary>
    private void BuildSearch(RectTransform root)
    {
        var t = _theme;
        var bg = UiKit.Image(root, "Search", new SpriteStyle(UiKit.RoundedSprite, Color.white), raycast: true);
        bg.rectTransform.At(36f, SearchY, SearchW, 44f);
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

        var hint = UiKit.Text(body, "Hint", "Rows knocked out columns", t.Row.With(color: t.Muted, size: 20f, style: FontStyles.Normal), TextAlignmentOptions.Left, 12f);
        hint.rectTransform.At(38f, ControlsY, 520f, 40f);

        // Cell content (KOs | Elims | Both) and shading toggle, right-aligned. Parented to the panel itself, exactly
        // like the range buttons (buttons inside Lobby/Body never received pointer events in game); shown/hidden
        // with the lobby body by SetLobbyControls, the lobby rebuild only restyles them.
        float x = RightW - 60f - ShadingW;
        var shading = SmallButton(panel, "Shading", x, ControlsY, ShadingW, 40f, () =>
        {
            _gridShading.Value = !_gridShading.Value;
            _dirty = true;
        });
        _shadingLabel = shading.Label;
        _shadingBg = shading.Bg;
        x -= 24f + 3f * CellModeW + 2f * 6f;
        for (int i = 0; i < StatsModel.CellModeNames.Length; i++)
        {
            var mode = (CellMode)i;
            var b = SmallButton(panel, StatsModel.CellModeNames[i], x + i * (CellModeW + 6f), ControlsY, CellModeW, 40f, () =>
            {
                StatsModel.Cells = mode;
                _dirty = true;
            });
            _cellButtons.Add((b.Bg, b.Label));
        }

        // Matrix: fixed header (avatars + names), scrolling rows.
        _matrixHeader = UiKit.Rect("Matrix header", body).At(0f, MatrixHeaderY, RightW - ScrollbarW, MatrixHeaderH);
        _matrixContent = BuildScroll(body, "Matrix", MatrixY, MatrixRowsMaxH, out var mViewport);
        _matrixArea = (RectTransform)mViewport.parent;
        _matrixViewport = mViewport;
        _matrixEmpty = UiKit.Text(mViewport, "Empty", "", t.Row.With(color: t.Muted, style: FontStyles.Normal), TextAlignmentOptions.Center, 14f);
        _matrixEmpty.rectTransform.Fill(20f, 20f, 20f, 20f);

        _lobbyControls.Clear();
        foreach (var (bg, _) in _cellButtons) _lobbyControls.Add(bg.gameObject);
        _lobbyControls.Add(_shadingBg.gameObject);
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
        Hook(UiKit.Button(bg.gameObject, bg, () => { }), action);
        return (bg, label);
    }

    // ---- footer

    private void BuildFooter(RectTransform panel)
    {
        var t = _theme;
        _footer = UiKit.Text(panel, "Footer", "", t.Row.With(color: t.Muted, size: 22f, style: FontStyles.Normal), TextAlignmentOptions.Left, 12f);
        _footer.rectTransform.At(36f, PanelH - FooterH + 10f, 980f, 50f);

        var bg = UiKit.Image(panel, "Reset", new SpriteStyle(UiKit.RoundedSprite, t.TabColors[1]), raycast: true);
        bg.rectTransform.At(RightW - 36f - 330f, PanelH - FooterH + 8f, 330f, 52f);
        _resetLabel = UiKit.Text(bg.transform, "Label", "Reset all-time stats", t.TabLabel.With(color: Color.white, size: 24f), TextAlignmentOptions.Center, 12f);
        _resetLabel.rectTransform.Fill(12f, 0f, 12f, 0f);
        _resetButton = bg.gameObject;
        Hook(UiKit.Button(bg.gameObject, bg, () => { }), () =>
        {
            float now = Time.realtimeSinceStartup;
            if (now < _resetArmedUntil)
            {
                _resetArmedUntil = 0f;
                Plugin.Tracker.ResetAllTime();
            }
            else _resetArmedUntil = now + ResetConfirmSeconds;
            UpdateFooter();
        });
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
        vpImage.gameObject.AddComponent<ScrollForwarder>().Target = sr;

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

    private void SelectTab(int tab)
    {
        if (StatsModel.Tab == tab) return;
        StatsModel.Tab = tab;
        _resetArmedUntil = 0f;
        _dirty = true;
    }

    private void Refresh()
    {
        _dirty = false;
        float rt = Time.realtimeSinceStartup;
        if (rt - _refreshWindowStart >= 1f)
        {
            if (_refreshCount > 2 && rt - _refreshRateLoggedAt > 10f)
            {
                _refreshRateLoggedAt = rt;
                Plugin.Log.LogInfo($"Stats menu: rebuilt {_refreshCount} times in the last second (tracker version {Plugin.Tracker.Version}, tab {StatsModel.Tab}).");
            }
            _refreshWindowStart = rt;
            _refreshCount = 0;
        }
        _refreshCount++;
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
        if (!lobby) SetLobbyControls(false);
        if (lobby) RefreshLobby(view);
        else RefreshRivals(view);
        UpdateFooter();
        StripRaycasts(); // avatars and rows were rebuilt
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
            Ratio(t.KnockoutsDealt, t.KnockoutsReceived),
            t.EliminationsDealt.ToString(),
            t.EliminationsReceived.ToString(),
            $"{t.SelfKnockouts} / {t.SelfEliminations}",
            t.MatchesPlayed.ToString(),
        };
        for (int i = 0; i < _pillValues.Count && i < values.Length; i++) _pillValues[i].text = values[i];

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
        var sb = new StringBuilder();
        sb.Append($"Knockout Stats {MyPluginInfo.PLUGIN_VERSION}   -   {Plugin.ToggleKeyName} or Esc to close");
        if (Plugin.DebugMode) sb.Append($"   <color={UiKit.Hex(_theme.Received)}><b>[DEBUG MODE]</b></color>");
        _footer.text = sb.ToString();

        _resetButton.SetActive(StatsModel.Range == StatsRange.AllTime);
        bool armed = Time.realtimeSinceStartup < _resetArmedUntil;
        _resetLabel.text = armed ? "Click again to confirm" : "Reset all-time stats";
    }

    private string SortArrow(bool sorted, bool desc) => sorted ? " " + (desc ? Glyph('▼', "v") : Glyph('▲', "^")) : "";

    // ---- rivals

    private void RefreshRivals(StatsView view)
    {
        var t = _theme;
        var all = StatsModel.BuildRivals(view, applySearch: false);
        var rows = StatsModel.Search.Trim().Length > 0 ? StatsModel.BuildRivals(view, applySearch: true) : all;
        _panelTitle.text = $"Rivals ({all.Count})";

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
            _iconByKey.TryGetValue(r.Key, out var icon);
            Avatar(row, icon, 30f, 0f, 64f, RowH);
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
    private bool _tallyMetricsLogged;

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
        string source = "defaults";
        try
        {
            var font = text.font;
            if (font != null)
            {
                var face = font.faceInfo;
                float em = face.pointSize > 0 ? face.scale / face.pointSize : 0f;
                if (GlyphMid(font, '0', out float d)) { digit = d; exact = true; source = "glyphs"; }
                else if (em > 0f && face.capLine > 0f) { digit = face.capLine / 2f * em; source = "face info"; }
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
        if (exact) _tallyMetrics = result; // else retried next time (dynamic fonts add glyphs on first use)
        if (!_tallyMetricsLogged && exact)
        {
            _tallyMetricsLogged = true;
            Plugin.Log.LogDebug($"Rivals card tally: digit middle {digit:0.###} em, dash middle {dash:0.###} em ({source}).");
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

    private static bool HasCapLine(TMP_Text text)
    {
        try
        {
            return text.font != null && text.font.faceInfo.capLine > 0f;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void FillCard(int index, StatsModel.RivalRow? r, float youScale, float themScale)
    {
        if (index >= _cards.Count) return;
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
        _iconByKey.TryGetValue(r.Key, out var icon);
        Avatar(card.AvatarSlot, icon, 0f, 0f, 54f, CardRowH);
    }

    // ---- lobby

    private void RefreshLobby(StatsView view)
    {
        var t = _theme;
        for (int i = 0; i < _cellButtons.Count; i++) StyleToggle(_cellButtons[i], i == (int)StatsModel.Cells);
        bool shading = _gridShading.Value;
        _shadingLabel.text = shading ? "Shading: On" : "Shading: Off";
        StyleToggle((_shadingBg, _shadingLabel), shading);

        int n = _lobby.Count;
        bool inLobby = n > 0;
        _lobbyMessage.gameObject.SetActive(!inLobby);
        _lobbyBody.SetActive(inLobby);
        SetLobbyControls(inLobby);
        _lobbyMessage.text = _lobbyBroken
            ? "Lobby player list unavailable (see log) — see Rivals for your record against everyone"
            : "Not in a lobby — see Rivals for your record against everyone";
        _panelTitle.text = inLobby ? $"Players in this lobby ({n})" : "Lobby";
        if (Plugin.DebugMode)
            Plugin.Log.LogInfo($"[DEBUG] Rebuilt lobby: mode={StatsModel.Cells}, shading={shading}, players={n}, buttons alive={_cellButtons.TrueForAll(b => b.Bg != null) && _shadingBg != null}");

        // (a) matrix
        UiKit.DestroyChildren(_matrixHeader);
        UiKit.DestroyChildren(_matrixContent);
        _gridRings = null;
        _rowHeads.Clear();
        _colHeads.Clear();
        _cellRects.Clear();
        _hoverR = _hoverC = -1;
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
        // Size to the lobby: rows, cells, name column and fonts shrink as the lobby grows; up to 16 players fit
        // without scrolling (rows only scroll from 17, as a last resort). The block (header + rows) is centred
        // in the space between the controls and the footer.
        float rowH = Mathf.Clamp(Mathf.Floor(MatrixRowsMaxH / n), GridRowMin, GridRowMax);
        float nameW = Mathf.Round(Mathf.Lerp(MatrixNameW, 230f, Mathf.InverseLerp(8f, 16f, n)));
        float cellW = Mathf.Clamp(Mathf.Floor((RightW - ScrollbarW - 60f - nameW) / n), GridCellMin, GridCellMax);
        // Small lobbies (2-5): rows, cells, avatars and fonts grow together from the 6-player size, up to
        // SmallGridGrowMax, as far as the (unchanged) panel allows. 6+ players are not affected.
        float grow = 1f;
        if (n <= 5)
        {
            float cellsW = RightW - ScrollbarW - 60f - nameW;
            float row6 = Mathf.Clamp(Mathf.Floor(MatrixRowsMaxH / 6f), GridRowMin, GridRowMax);
            float cell6 = Mathf.Clamp(Mathf.Floor(cellsW / 6f), GridCellMin, GridCellMax);
            grow = Mathf.Clamp(Mathf.Min(MatrixRowsMaxH / (n * row6), cellsW / (n * cell6)), 1f, SmallGridGrowMax);
            rowH = Mathf.Min(Mathf.Round(row6 * grow), Mathf.Floor(MatrixRowsMaxH / n));
            cellW = Mathf.Min(Mathf.Round(cell6 * grow), Mathf.Floor(cellsW / n));
        }
        float gridW = nameW + n * cellW + 12f;
        float rowsH = Mathf.Min(n * rowH, MatrixRowsMaxH);
        float x0 = Mathf.Max(0f, Mathf.Floor((RightW - gridW - ScrollbarW) / 2f));
        float y0 = MatrixHeaderY + Mathf.Max(0f, Mathf.Floor((MatrixBottom - MatrixHeaderY - MatrixHeaderH - rowsH) / 2f));
        _matrixHeader.At(x0, y0, gridW, MatrixHeaderH);
        _matrixArea.At(x0, y0 + MatrixHeaderH, gridW + ScrollbarW, rowsH);
        _matrixContent.anchoredPosition = Vector2.zero;

        var highlight = new Color(t.Accent.r, t.Accent.g, t.Accent.b, 0.55f);
        var corner = UiKit.Text(_matrixHeader, "Corner", "attacker \\ victim", t.ColumnHeader.With(size: 20f, style: FontStyles.Normal),
            TextAlignmentOptions.BottomLeft, 12f);
        corner.color = t.Muted;
        corner.rectTransform.At(36f, 0f, nameW - 46f, MatrixHeaderH - 8f);
        for (int c = 0; c < n; c++)
        {
            var p = _lobby[c];
            float x = nameW + c * cellW;
            var head = UiKit.Image(_matrixHeader, "Head", new SpriteStyle(UiKit.RoundedSprite, highlight));
            head.rectTransform.At(x + 3f, 0f, cellW - 6f, MatrixHeaderH - 2f);
            head.enabled = false;
            _colHeads.Add(head);
            Avatar(_matrixHeader, p.Icon, x + (cellW - 64f) / 2f, 0f, 64f, 44f);
            var label = UiKit.Text(_matrixHeader, "Name", Escape(p.Name), t.ColumnHeader.With(size: Mathf.Min(22f, t.ColumnHeader.Size)),
                TextAlignmentOptions.Center, 11f);
            label.rectTransform.At(x + 2f, 44f, cellW - 4f, 30f);
        }

        // Values and the heat scale (max off-diagonal value in this view).
        var kos = new int[n, n];
        var elims = new int[n, n];
        int max = 0;
        for (int r = 0; r < n; r++)
        for (int c = 0; c < n; c++)
        {
            if (r == c) continue;
            (kos[r, c], elims[r, c]) = StatsModel.Cell(view, _lobby[r], _lobby[c]);
            max = Mathf.Max(max, StatsModel.HeatValue(kos[r, c], elims[r, c]));
        }

        float avatarH = Mathf.Min(rowH - 4f, 60f * grow);
        float avatarW = 64f * avatarH / 44f;
        float nameX = 24f + avatarW + 8f;
        // auto-size (min 8) shrinks further for long values
        float numberSize = t.Number.Size * (grow > 1f ? 1.3f * grow : Mathf.Clamp(rowH / 48f, 0.75f, 1.3f));
        var nameStyle = grow > 1f ? t.Row.With(size: t.Row.Size * Mathf.Min(grow, 1.25f)) : t.Row;
        _gridRings = new Image?[n, n];
        for (int r = 0; r < n; r++)
        {
            var a = _lobby[r];
            var rowColor = a.IsLocal ? t.LocalRow : t.RowColors[r % t.RowColors.Length];
            var row = RowBase(_matrixContent, rowH, rowColor);
            var head = UiKit.Image(row, "Head", new SpriteStyle(UiKit.RoundedSprite, highlight));
            head.rectTransform.At(16f, 3f, nameW - 22f, rowH - 6f);
            head.enabled = false;
            _rowHeads.Add(head);
            Avatar(row, a.Icon, 24f, (rowH - avatarH) / 2f, avatarW, avatarH);
            UiKit.Text(row, "Name", Escape(a.Name), a.IsLocal ? nameStyle : nameStyle.With(style: FontStyles.Normal), TextAlignmentOptions.Left, 12f)
                .rectTransform.At(nameX, 0f, nameW - nameX - 8f, rowH);

            for (int c = 0; c < n; c++)
            {
                var cell = UiKit.Image(row, "Cell", new SpriteStyle(UiKit.RoundedSprite, new Color(1f, 1f, 1f, 0f)));
                cell.rectTransform.At(nameW + c * cellW + 3f, 3f, cellW - 6f, rowH - 6f);
                _cellRects.Add((cell.rectTransform, r, c));
                string text = "";
                var ink = t.Row.Color;
                if (r == c)
                {
                    // Diagonal: neutral, striped.
                    cell.color = Color.Lerp(t.Panel.Color, t.Muted, 0.18f);
                    var stripes = UiKit.Image(cell.transform, "Stripes", new SpriteStyle(UiKit.StripesSprite, new Color(1f, 1f, 1f, 0.45f)) { Type = Image.Type.Tiled });
                    stripes.rectTransform.Fill(2f, 2f, 2f, 2f);
                }
                else
                {
                    int k = kos[r, c], e = elims[r, c];
                    int heat = StatsModel.HeatValue(k, e);
                    bool filled = shading && heat > 0 && max > 0;
                    if (filled) cell.color = HeatColor((float)heat / max);
                    // Ink from what is really behind the text: the heat colour, or the row when unshaded.
                    var (primary, secondary) = CellInk.For(filled ? cell.color : rowColor, t.Row.Color, Color.white);
                    ink = primary;
                    text = CellInk.Text(k, e, StatsModel.Cells, primary, secondary);
                }

                var ring = UiKit.Image(cell.transform, "Hover", new SpriteStyle(UiKit.RingSprite, ink)); // readable on any shade
                ring.rectTransform.Fill(-2f, -2f, -2f, -2f);
                ring.enabled = false;
                _gridRings[r, c] = ring;

                // Guaranteed inner padding: auto-size shrinks the font (down to 8 pt), never into the padding.
                var label = UiKit.Text(cell.transform, "Value", text, t.Number.With(color: ink, size: numberSize), TextAlignmentOptions.Center, 8f);
                label.rectTransform.Fill(CellPadX, 2f, CellPadX, 2f);
            }
        }
    }

    // Warm heat palette (the game's cream / orange / deep red): 0 = no fill, max = deep red.
    private static readonly Color HeatLow = NativeTheme.Rgb(0xFFE2B0);
    private static readonly Color HeatMid = NativeTheme.Rgb(0xFF9E45);
    private static readonly Color HeatHigh = NativeTheme.Rgb(0xB8322A);

    private static Color HeatColor(float f)
    {
        f = Mathf.Clamp01(f);
        return f < 0.5f ? Color.Lerp(HeatLow, HeatMid, f * 2f) : Color.Lerp(HeatMid, HeatHigh, (f - 0.5f) * 2f);
    }

    /// <summary>Highlight the hovered cell, its mirror (victim vs attacker) and their row/column headers.</summary>
    private void SetHover(int r, int c)
    {
        if (r == _hoverR && c == _hoverC) return;
        Mark(_hoverR, _hoverC, false);
        _hoverR = r;
        _hoverC = c;
        Mark(r, c, true);
    }

    private void Mark(int r, int c, bool on)
    {
        var rings = _gridRings;
        if (rings == null || r < 0 || c < 0 || r >= rings.GetLength(0) || c >= rings.GetLength(1)) return;
        void Ring(int a, int b)
        {
            var img = rings[a, b];
            if (img != null) img.enabled = on;
        }
        Ring(r, c);
        if (r != c) Ring(c, r);
        if (r < _rowHeads.Count && _rowHeads[r] != null) _rowHeads[r].enabled = on;
        if (c < _colHeads.Count && _colHeads[c] != null) _colHeads[c].enabled = on;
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

    /// <summary>Re-read the lobby players (+ debug fakes). Returns true if the list or any avatar changed.</summary>
    private bool ReadLobby(StatsView view)
    {
        _iconByKey.Clear();
        bool ok = StatsModel.ReadLobby(_lobby, view, _lobbyScratch);
        if (!ok && !_lobbyBroken) Plugin.Log.LogWarning("Lobby player list could not be read.");
        _lobbyBroken = !ok;
        foreach (var p in _lobby)
        {
            p.Icon = p.Guid != 0 ? IconOf(p.Guid) : null;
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
        if (icon == null) icon = t.DefaultAvatar != null ? t.DefaultAvatar : null;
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

    private static string Escape(string s) => "<noparse>" + s.Replace("</noparse>", "") + "</noparse>";

    // Matches the game's scoreboard: "-" when nothing happened, infinity when never knocked out.
    private static string Ratio(int dealt, int received)
    {
        if (dealt == 0 && received == 0) return "-";
        if (received == 0) return "∞"; // literal, like Scoreboard.cs (Glyph() can miss dynamic-atlas glyphs)
        return ((float)dealt / received).ToString("0.00");
    }
}

/// <summary>Passes wheel events on to the ScrollRect and records that the EventSystem is delivering them.</summary>
internal sealed class ScrollForwarder : MonoBehaviour, IScrollHandler
{
    public ScrollRect? Target;

    public void OnScroll(PointerEventData eventData)
    {
        NativeStatsMenu.EventScrollFrame = Time.frameCount;
        if (Target != null) Target.OnScroll(eventData);
    }
}

/// <summary>Debug mode only: logs the pointer events a lobby control receives (down / up / click).</summary>
internal sealed class PointerProbe : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerClickHandler
{
    public void OnPointerDown(PointerEventData e) => Log("down", e);

    public void OnPointerUp(PointerEventData e) => Log("up", e);

    public void OnPointerClick(PointerEventData e) => Log("click", e);

    private void Log(string what, PointerEventData e)
    {
        try
        {
            var over = e.pointerCurrentRaycast.gameObject;
            Plugin.Log.LogInfo($"[DEBUG] Pointer {what} on {name}: pos={e.position.x:F0},{e.position.y:F0} pressPos={e.pressPosition.x:F0},{e.pressPosition.y:F0} " +
                               $"pointerId={e.pointerId} button={e.button} press={(e.pointerPress != null ? e.pointerPress.name : "none")} " +
                               $"over={(over != null ? over.name : "none")} eligibleForClick={e.eligibleForClick} dragging={e.dragging} frame={Time.frameCount}");
        }
        catch (Exception)
        {
            // logging only
        }
    }
}
