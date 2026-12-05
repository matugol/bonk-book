using System;
using BepInEx.Configuration;
using BonkBook.Ui;
using UnityEngine;

namespace BonkBook;

/// <summary>
/// Opens, closes and ticks the stats menu (<see cref="NativeStatsMenu"/>). Any failure of the menu is logged once and
/// turns it off for the rest of the session; tracking and the scoreboard column keep working.
/// </summary>
internal sealed class StatsMenu
{
    internal static StatsMenu? Instance { get; private set; }

    private readonly Transform _host;
    private readonly ConfigEntry<bool> _gridShading;
    private readonly ConfigEntry<CellMode> _cellMode;
    private NativeStatsMenu? _native;
    private bool _broken;
    private int _escapeFrame = -1;
    private float _peekStart;

    public StatsMenu(Transform host, ConfigEntry<bool> gridShading, ConfigEntry<CellMode> cellMode)
    {
        _host = host;
        _gridShading = gridShading;
        _cellMode = cellMode;
        Instance = this;
    }

    public bool Visible => _native != null && _native.Visible;

    /// <summary>
    /// Opened by the toggle key, which is still held (see Runner): shown but not clickable, and the game keeps its
    /// input and cursor. Only meaningful while <see cref="Visible"/>.
    /// </summary>
    public bool Peeking { get; private set; }

    /// <summary>How long the current peek has lasted.</summary>
    public float PeekSeconds => Time.unscaledTime - _peekStart;

    /// <summary>Open as a full menu: clickable, game input blocked and cursor free (Runner).</summary>
    public bool Interactive => Visible && !Peeking;

#if DEBUG
    /// <summary>Debug build: the auto screenshots (DebugTools.cs) drive the menu without input.</summary>
    internal NativeStatsMenu? DebugNative => _native;
    internal ConfigEntry<bool> DebugGridShading => _gridShading;
#endif

    public void Open(bool peek = false)
    {
        if (_broken || Visible) return;
        Peeking = peek;
        _peekStart = Time.unscaledTime;
        try
        {
            StatsModel.OnOpen();
            _native ??= new NativeStatsMenu(_host, _gridShading, _cellMode);
            _native.Open(!peek); // does nothing (logged) while the game's UI font is not loaded yet; the next press retries
        }
        catch (Exception e)
        {
            MarkBroken("could not be built", e);
        }
    }

    /// <summary>Peek over (toggle key tapped): stay open as the full menu.</summary>
    public void EndPeek()
    {
        Peeking = false;
        try { _native?.SetInteractive(true); }
        catch (Exception e) { MarkBroken("failed to open", e); }
    }

    /// <summary>Tab key: Lobby &lt;-&gt; Rivals, the same as clicking the other tab.</summary>
    public void NextTab()
    {
        try { _native?.SelectTab(StatsModel.Tab == StatsModel.TabLobby ? StatsModel.TabRivals : StatsModel.TabLobby); }
        catch (Exception e) { MarkBroken("failed to switch tabs", e); }
    }

    public void Close()
    {
        Peeking = false;
        try { _native?.Close(); }
        catch (Exception e) { MarkBroken("failed to close", e); }
    }

    /// <summary>
    /// Called by the Esc hooks (pause menu / menu "back") and by the Runner on Escape. If the menu is open, close it
    /// and swallow the key for the rest of this frame so the game doesn't also open its pause menu.
    /// </summary>
    public static bool ConsumeEscape()
    {
        var self = Instance;
        if (self == null) return false;
        if (self._escapeFrame == Time.frameCount) return true;
        if (!self.Visible) return false;
        self._escapeFrame = Time.frameCount;
        self.Close();
        return true;
    }

    public void Tick()
    {
        if (_native == null) return;
        try { _native.Tick(); }
        catch (Exception e) { MarkBroken("update failed", e); }
    }

    public void LateTick()
    {
        if (_native == null) return;
        try { _native.LateTick(); }
        catch (Exception e) { MarkBroken("input handling failed", e); }
    }

    private void MarkBroken(string what, Exception e)
    {
        if (_broken) return;
        _broken = true;
        Plugin.Log.LogError($"Stats menu {what}; the menu is off for this session (stats are still recorded). {e}");
        try { _native?.Destroy(); }
        catch (Exception) { /* already broken */ }
        _native = null;
    }
}
