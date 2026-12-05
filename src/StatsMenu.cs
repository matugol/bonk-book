using System;
using BepInEx.Configuration;
using KnockoutStats.Ui;
using UnityEngine;

namespace KnockoutStats;

/// <summary>
/// Opens, closes and ticks the stats menu (<see cref="NativeStatsMenu"/>). Any failure of the menu is logged once and
/// turns it off for the rest of the session; tracking and the scoreboard column keep working.
/// </summary>
internal sealed class StatsMenu
{
    internal static StatsMenu? Instance { get; private set; }

    private readonly ConfigEntry<bool> _gridShading;
    private NativeStatsMenu? _native;
    private Transform? _host;
    private bool _broken;
    private int _escapeFrame = -1;

    public StatsMenu(ConfigEntry<bool> gridShading)
    {
        _gridShading = gridShading;
        Instance = this;
    }

    public void AttachHost(Transform host) => _host = host;

    public bool Visible => _native != null && _native.Visible;

#if DEBUG
    /// <summary>Debug build: the auto screenshots (DebugTools.cs) drive the menu without input.</summary>
    internal NativeStatsMenu? DebugNative => _native;
    internal ConfigEntry<bool> DebugGridShading => _gridShading;
#endif

    public void Toggle()
    {
        if (Visible) Close();
        else Open();
    }

    public void Open()
    {
        if (_broken || _host == null) return;
        try
        {
            StatsModel.OnOpen();
            _native ??= new NativeStatsMenu(_host, _gridShading);
            _native.Open(); // false (logged) while the game's UI assets are not loaded yet; the next press retries
        }
        catch (Exception e)
        {
            MarkBroken("could not be built", e);
        }
    }

    public void Close()
    {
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
