using System;
using BepInEx.Configuration;
using KnockoutStats.Ui;
using UnityEngine;

namespace KnockoutStats;

public enum WindowStyle
{
    /// <summary>uGUI screen built from the game's own UI assets.</summary>
    Native,
    /// <summary>The plain IMGUI window (also the automatic fallback).</summary>
    Simple,
}

/// <summary>
/// Owns both presentations of the stats menu and decides which one is shown: the native uGUI menu
/// (<see cref="NativeStatsMenu"/>) when [Window] Style = Native and it can be built, otherwise the IMGUI
/// <see cref="StatsWindow"/>. Any failure of the native menu is logged once and switches to IMGUI for the session.
/// </summary>
internal sealed class StatsMenu
{
    internal static StatsMenu? Instance { get; private set; }

    private readonly StatsWindow _imgui;
    private readonly ConfigEntry<WindowStyle> _style;
    private readonly ConfigEntry<float> _scale;
    private readonly ConfigEntry<bool> _gridShading;
    private NativeStatsMenu? _native;
    private Transform? _host;
    private bool _nativeBroken;
    private int _escapeFrame = -1;

    public StatsMenu(StatsWindow imgui, ConfigEntry<WindowStyle> style, ConfigEntry<float> scale, ConfigEntry<bool> gridShading)
    {
        _imgui = imgui;
        _style = style;
        _scale = scale;
        _gridShading = gridShading;
        Instance = this;
    }

    public void AttachHost(Transform host) => _host = host;

    public bool Visible => _imgui.Visible || (_native != null && _native.Visible);

    private bool WantNative => _style.Value == WindowStyle.Native && !_nativeBroken && _host != null;

    public void Toggle()
    {
        if (Visible) Close();
        else Open();
    }

    public void Open()
    {
        StatsModel.OnOpen();
        if (WantNative)
        {
            try
            {
                _native ??= new NativeStatsMenu(_host!, _scale, _gridShading);
                if (_native.Open()) return;
            }
            catch (Exception e)
            {
                MarkNativeBroken("could not be built", e);
            }
        }
        _imgui.Visible = true;
    }

    public void Close()
    {
        _imgui.Visible = false;
        try { _native?.Close(); }
        catch (Exception e) { MarkNativeBroken("failed to close", e); }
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
        try
        {
            // Style switched to Simple while the native menu is open: swap.
            if (_native.Visible && _style.Value != WindowStyle.Native)
            {
                _native.Close();
                _imgui.Visible = true;
            }
            _native.Tick();
        }
        catch (Exception e)
        {
            MarkNativeBroken("update failed", e);
        }
    }

    public void LateTick()
    {
        if (_native == null) return;
        try { _native.LateTick(); }
        catch (Exception e) { MarkNativeBroken("input handling failed", e); }
    }

    public void OnGUI() => _imgui.Draw();

    public void FlushPosition() => _imgui.FlushPosition();

    private void MarkNativeBroken(string what, Exception e)
    {
        if (_nativeBroken) return;
        _nativeBroken = true;
        bool wasOpen = _native != null && _native.Visible;
        Plugin.Log.LogError($"Native stats menu {what}; using the simple window for this session. {e}");
        try { _native?.Destroy(); }
        catch (Exception) { /* already broken */ }
        _native = null;
        if (wasOpen) _imgui.Visible = true;
    }
}
