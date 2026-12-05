using System;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace BonkBook;

/// <summary>
/// Drives the per-frame work (toggle key, cursor, game input, identity polling, debounced saving) and the stats menu
/// (a uGUI canvas, created as a child of this object).
///
/// The toggle key opens the menu on press. Released within <see cref="TapSeconds"/> it stays open as a full menu
/// (game input blocked, cursor free); held longer it is a peek: shown only while the key is down, with game input and
/// the cursor left alone. Until the key is released the menu is in peek mode either way.
///
/// Lives on its own hidden DontDestroyOnLoad GameObject instead of the BepInEx manager object, because in
/// some Unity games "BepInEx_Manager" gets destroyed on a scene load, which would silently stop Update.
/// </summary>
internal sealed class Runner : MonoBehaviour
{
    /// <summary>A press of the toggle key shorter than this is a tap (menu stays open); longer is a peek.</summary>
    private const float TapSeconds = 0.25f;

    private ConfigEntry<Key> _toggleKey = null!;
    private StatsMenu _menu = null!;

    private bool _cursorForcedByUs;
    private bool _cursorHandlingBroken;
    private bool _inputBlockedByUs;
    private bool _inputBlockingBroken;

#if DEBUG
    /// <summary>Debug build: the auto screenshots (DebugTools.cs) hold the toggle key without a keyboard.</summary>
    internal static bool DebugHold;
#endif

    internal static void Create(ConfigEntry<Key> toggleKey, ConfigEntry<bool> gridShading, ConfigEntry<CellMode> cellMode)
    {
        var go = new GameObject("BonkBook.Runner") { hideFlags = HideFlags.HideAndDontSave };
        DontDestroyOnLoad(go);
        var runner = go.AddComponent<Runner>();
        runner._toggleKey = toggleKey;
        runner._menu = new StatsMenu(go.transform, gridShading, cellMode);
    }

    private void Update()
    {
        // The game uses the new Input System; legacy UnityEngine.Input may be disabled.
        var keyboard = Keyboard.current;
        var toggleKey = keyboard != null ? Control(keyboard, _toggleKey.Value) : null;
        if (keyboard != null)
        {
            bool toggle = toggleKey != null && toggleKey.wasPressedThisFrame;
#if DEBUG
            // Ctrl+F-keys are the Debug build's hotkeys; don't let Ctrl+<toggle> also toggle the window.
            if (DebugTools.Enabled && keyboard.ctrlKey.isPressed) toggle = false;
#endif
            if (toggle)
            {
                var typing = InputGuard.TypingReason();
                if (typing != null) Plugin.Log.LogDebug($"Toggle key {_toggleKey.Value} ignored: {typing}.");
                else if (_menu.Visible) _menu.Close();
                else _menu.Open(peek: true);
            }
            // Tab flips Lobby / Rivals (the game's own Tab scoreboard is held back meanwhile, see ScoreboardShowPatch).
            if (_menu.Visible && keyboard.tabKey.wasPressedThisFrame && InputGuard.TypingReason() == null)
                _menu.NextTab();
            // Usually the game's own Esc handling reaches StatsMenu.ConsumeEscape first (see MenuInputPatches).
            if (_menu.Visible && keyboard.escapeKey.wasPressedThisFrame) StatsMenu.ConsumeEscape();
#if DEBUG
            if (DebugTools.Enabled) DebugTools.HandleKeys(keyboard);
#endif
        }

        bool held = toggleKey != null && toggleKey.isPressed;
#if DEBUG
        held |= DebugHold;
#endif
        UpdatePeek(held);
        _menu.Tick();
        UpdateInputBlock();
        UpdateCursor();
        Plugin.Tracker.Tick();
        ScoreboardColumns.Tick(Plugin.Tracker.Version);
    }

    private static KeyControl? Control(Keyboard keyboard, Key key)
    {
        if (key == Key.None) return null;
        try
        {
            return keyboard[key];
        }
        catch (ArgumentException)
        {
            // Key value not valid for Keyboard (e.g. hand-edited config); ignore.
            return null;
        }
    }

    /// <summary>On release of the toggle key that opened the menu: a tap keeps it open as a full menu, a hold closes it.</summary>
    private void UpdatePeek(bool held)
    {
        if (!_menu.Peeking || held) return;
        if (_menu.PeekSeconds < TapSeconds) _menu.EndPeek();
        else _menu.Close();
    }

    private void UpdateCursor()
    {
        try
        {
            if (_cursorHandlingBroken) return;
            if (_menu.Interactive)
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
    /// While the menu is open (not peeking), holds the game in InputMode.Paused - the same mode its pause menu uses: the
    /// Gameplay/Ingame/Camera/Hotkeys action maps are off, UI is on, voice chat keeps working. Evaluated every
    /// frame from Interactive, so every way the menu can close (K, Esc, X, scene change, match end, native UI
    /// failure) releases it on the next frame. The mask is a flag set, not ref-counted, so we only release it if
    /// we set it and the real pause menu isn't up.
    /// </summary>
    private void UpdateInputBlock()
    {
        if (_inputBlockingBroken) return;
        try
        {
            if (_menu.Interactive)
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

    private void OnApplicationQuit() => Plugin.Tracker.SaveIfDirty();

    private void OnDestroy()
    {
        try { ReleaseInputBlock(); }
        catch (Exception e) { Plugin.Log.LogWarning($"Could not restore game input: {e.Message}"); }
        Plugin.Tracker.SaveIfDirty();
        Plugin.Shutdown();
    }
}
