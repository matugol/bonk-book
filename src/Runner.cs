using System;
using System.IO;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.InputSystem;

namespace KnockoutStats;

/// <summary>
/// Drives the per-frame work (hotkeys, cursor, identity polling, debounced saving) and the stats menu
/// (native uGUI canvas, created as a child of this object, or the IMGUI fallback window).
///
/// Lives on its own hidden DontDestroyOnLoad GameObject instead of the BepInEx manager object, because in
/// some Unity games "BepInEx_Manager" gets destroyed on a scene load, which would silently stop Update/OnGUI.
/// </summary>
internal sealed class Runner : MonoBehaviour
{
    private const string DebugAlice = "DebugAlice";
    private const string DebugBob = "DebugBob";

    private ConfigEntry<Key> _toggleKey = null!;
    private ConfigEntry<bool> _freeCursor = null!;
    private ConfigEntry<bool> _blockInput = null!;
    private StatsMenu _menu = null!;
    private bool _debugKeys;

    private bool _cursorForcedByUs;
    private bool _cursorHandlingBroken;
    private bool _inputBlockedByUs;
    private bool _inputBlockingBroken;

    internal static Runner Create(ConfigEntry<Key> toggleKey, ConfigEntry<bool> freeCursor, ConfigEntry<bool> blockInput,
        StatsMenu menu, bool debugKeys)
    {
        var go = new GameObject("KnockoutStats.Runner") { hideFlags = HideFlags.HideAndDontSave };
        DontDestroyOnLoad(go);
        var runner = go.AddComponent<Runner>();
        runner._toggleKey = toggleKey;
        runner._freeCursor = freeCursor;
        runner._blockInput = blockInput;
        runner._menu = menu;
        menu.AttachHost(go.transform);
        runner._debugKeys = debugKeys;
        Plugin.Log.LogInfo("Runner created (DontDestroyOnLoad, independent of the BepInEx manager object).");
        return runner;
    }

    private void Update()
    {
        // The game uses the new Input System; legacy UnityEngine.Input may be disabled.
        var keyboard = Keyboard.current;
        if (keyboard != null)
        {
            // In debug mode Ctrl+F-keys are injection hotkeys; don't let Ctrl+<toggle> also toggle the window.
            bool ctrlCombo = _debugKeys && keyboard.ctrlKey.isPressed;
            if (!ctrlCombo && Pressed(keyboard, _toggleKey.Value))
            {
                var typing = InputGuard.TypingReason();
                if (typing == null) _menu.Toggle();
                else Plugin.Log.LogDebug($"Toggle key {_toggleKey.Value} ignored: {typing}.");
            }
            // Usually the game's own Esc handling reaches StatsMenu.ConsumeEscape first (see MenuInputPatches).
            if (_menu.Visible && keyboard.escapeKey.wasPressedThisFrame) StatsMenu.ConsumeEscape();
            if (_debugKeys) HandleDebugKeys(keyboard);
        }

        _menu.Tick();
        UpdateInputBlock();
        UpdateCursor();
        Plugin.Tracker.Tick();
        InputGuard.TickBindingCheck(_toggleKey.Value);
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

    /// <summary>
    /// Ctrl+F8..Ctrl+F12 inject fake events through the tracker's normal recording path; Ctrl+F7 fills a sample
    /// lobby (Ctrl+Shift+F7: big 100-9999 numbers and big Rivals-only opponents; Ctrl+Alt+F7: 15 fake players, mixed
    /// numbers); Ctrl+F6 saves a screenshot.
    /// </summary>
    private static void HandleDebugKeys(Keyboard keyboard)
    {
        if (!keyboard.ctrlKey.isPressed) return;
        var tracker = Plugin.Tracker;
        try
        {
            if (keyboard.f6Key.wasPressedThisFrame) SaveScreenshot();
            if (keyboard.f7Key.wasPressedThisFrame)
                tracker.InjectSampleLobby(keyboard.altKey.isPressed ? KnockoutTracker.SampleKind.Full
                    : keyboard.shiftKey.isPressed ? KnockoutTracker.SampleKind.Large : KnockoutTracker.SampleKind.Small);
            if (keyboard.f8Key.wasPressedThisFrame) tracker.InjectPairKnockout(DebugAlice, DebugBob);
            if (keyboard.f9Key.wasPressedThisFrame) tracker.InjectKnockout(iAmAttacker: true, DebugAlice);
            if (keyboard.f10Key.wasPressedThisFrame) tracker.InjectKnockout(iAmAttacker: false, DebugBob);
            if (keyboard.f11Key.wasPressedThisFrame) tracker.InjectElimination(iAmAttacker: false, DebugBob);
            if (keyboard.f12Key.wasPressedThisFrame) tracker.InjectSelfElimination();
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[DEBUG] Injection failed: {e}");
        }
    }

    /// <summary>
    /// The game's own frame (3D + its UI + our ScreenSpaceOverlay canvas): ScreenCapture.CaptureScreenshot writes the
    /// final back buffer at the end of the frame, overlays included.
    /// </summary>
    private static void SaveScreenshot()
    {
        try
        {
            var dir = Path.Combine(Paths.BepInExRootPath, "KnockoutStats-screens");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"ss-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
            ScreenCapture.CaptureScreenshot(path);
            Plugin.Log.LogInfo($"[DEBUG] Screenshot: {path} (written at the end of this frame)");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[DEBUG] Screenshot failed: {e.Message}");
        }
    }

    private void UpdateCursor()
    {
        try
        {
            if (_cursorHandlingBroken) return;
            bool want = _menu.Visible && _freeCursor.Value;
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
            bool want = _menu.Visible && _blockInput.Value;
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

    private void OnGUI() => _menu.OnGUI();

    private void OnApplicationQuit()
    {
        Plugin.Tracker?.SaveIfDirty();
        _menu?.FlushPosition();
    }

    private void OnDestroy()
    {
        try { ReleaseInputBlock(); }
        catch (Exception e) { Plugin.Log.LogWarning($"Could not restore game input: {e.Message}"); }
        Plugin.Tracker?.SaveIfDirty();
        _menu?.FlushPosition();
        Plugin.Shutdown();
    }
}
