using System;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.InputSystem;

namespace KnockoutStats;

/// <summary>
/// Drives the per-frame work (toggle key, cursor, game input, identity polling, debounced saving) and the stats menu
/// (a uGUI canvas, created as a child of this object).
///
/// Lives on its own hidden DontDestroyOnLoad GameObject instead of the BepInEx manager object, because in
/// some Unity games "BepInEx_Manager" gets destroyed on a scene load, which would silently stop Update.
/// </summary>
internal sealed class Runner : MonoBehaviour
{
    private ConfigEntry<Key> _toggleKey = null!;
    private StatsMenu _menu = null!;

    private bool _cursorForcedByUs;
    private bool _cursorHandlingBroken;
    private bool _inputBlockedByUs;
    private bool _inputBlockingBroken;

    internal static Runner Create(ConfigEntry<Key> toggleKey, StatsMenu menu)
    {
        var go = new GameObject("KnockoutStats.Runner") { hideFlags = HideFlags.HideAndDontSave };
        DontDestroyOnLoad(go);
        var runner = go.AddComponent<Runner>();
        runner._toggleKey = toggleKey;
        runner._menu = menu;
        menu.AttachHost(go.transform);
        return runner;
    }

    private void Update()
    {
        // The game uses the new Input System; legacy UnityEngine.Input may be disabled.
        var keyboard = Keyboard.current;
        if (keyboard != null)
        {
            bool toggle = Pressed(keyboard, _toggleKey.Value);
#if DEBUG
            // Ctrl+F-keys are the Debug build's hotkeys; don't let Ctrl+<toggle> also toggle the window.
            if (DebugTools.Enabled && keyboard.ctrlKey.isPressed) toggle = false;
#endif
            if (toggle)
            {
                var typing = InputGuard.TypingReason();
                if (typing == null) _menu.Toggle();
                else Plugin.Log.LogDebug($"Toggle key {_toggleKey.Value} ignored: {typing}.");
            }
            // Usually the game's own Esc handling reaches StatsMenu.ConsumeEscape first (see MenuInputPatches).
            if (_menu.Visible && keyboard.escapeKey.wasPressedThisFrame) StatsMenu.ConsumeEscape();
#if DEBUG
            if (DebugTools.Enabled) DebugTools.HandleKeys(keyboard);
#endif
        }

        _menu.Tick();
        UpdateInputBlock();
        UpdateCursor();
        Plugin.Tracker.Tick();
        ScoreboardColumns.Tick(Plugin.Tracker.Version);
    }

    private static bool Pressed(Keyboard keyboard, Key key)
    {
        if (key == Key.None) return false;
        try
        {
            return keyboard[key].wasPressedThisFrame;
        }
        catch (ArgumentException)
        {
            // Key value not valid for Keyboard (e.g. hand-edited config); ignore.
            return false;
        }
    }

    private void UpdateCursor()
    {
        try
        {
            if (_cursorHandlingBroken) return;
            bool want = _menu.Visible;
            if (want)
            {
                // Re-assert every frame: the game's full-screen messages clear the flag when they close.
                if (!CursorManager.isCursorForceUnlocked)
                {
                    CursorManager.SetCursorForceUnlocked(forceUnlocked: true);
                    _cursorForcedByUs = true;
                }
            }
            else if (_cursorForcedByUs)
            {
                _cursorForcedByUs = false;
                // Don't re-lock if a game dialog that needs the mouse is up.
                if (!FullScreenMessage.IsDisplayingAnyMessage)
                    CursorManager.SetCursorForceUnlocked(forceUnlocked: false);
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Cursor handling disabled: {e.Message}");
            _cursorHandlingBroken = true;
            _cursorForcedByUs = false;
        }
    }

    /// <summary>
    /// While the menu is visible, holds the game in InputMode.Paused - the same mode its pause menu uses: the
    /// Gameplay/Ingame/Camera/Hotkeys action maps are off, UI is on, voice chat keeps working. Evaluated every
    /// frame from Visible, so every way the menu can close (K, Esc, X, scene change, match end, native UI
    /// failure) releases it on the next frame. The mask is a flag set, not ref-counted, so we only release it if
    /// we set it and the real pause menu isn't up.
    /// </summary>
    private void UpdateInputBlock()
    {
        if (_inputBlockingBroken) return;
        try
        {
            bool want = _menu.Visible;
            if (want)
            {
                // Re-assert every frame in case something else cleared the flag while we are open.
                if (!InputModeHas(InputMode.Paused))
                {
                    InputManager.EnableMode(InputMode.Paused);
                    _inputBlockedByUs = true;
                }
            }
            else if (_inputBlockedByUs)
            {
                ReleaseInputBlock();
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Game input blocking disabled: {e.Message}");
            _inputBlockingBroken = true;
            try { ReleaseInputBlock(); } catch { /* already logged */ }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool InputModeHas(InputMode mode) => (InputManager.CurrentModeMask & mode) != 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReleaseInputBlock()
    {
        if (!_inputBlockedByUs) return;
        _inputBlockedByUs = false;
        if (!PauseMenu.IsPaused) InputManager.DisableMode(InputMode.Paused);
    }

    private void LateUpdate() => _menu.LateTick();

    private void OnApplicationQuit() => Plugin.Tracker?.SaveIfDirty();

    private void OnDestroy()
    {
        try { ReleaseInputBlock(); }
        catch (Exception e) { Plugin.Log.LogWarning($"Could not restore game input: {e.Message}"); }
        Plugin.Tracker?.SaveIfDirty();
        Plugin.Shutdown();
    }
}
