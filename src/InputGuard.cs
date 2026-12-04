using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace KnockoutStats;

/// <summary>
/// Decides whether the window toggle key should be ignored because the user is typing, and checks whether the
/// toggle key collides with one of the game's own (possibly rebound) input actions.
/// </summary>
internal static class InputGuard
{
    private const float BindingCheckTimeoutSeconds = 60f;

    private static bool _gameFlagsBroken;
    private static bool _bindingCheckPending = true;
    private static bool _bindingCheckBroken;
    private static bool _subscribed;
    private static string? _lastBindingReport;
    private static Key _lastCheckedKey = Key.None;

    // ---------------------------------------------------------------- typing guard

    /// <summary>Why the toggle key must be ignored right now, or null if it may be handled.</summary>
    public static string? TypingReason()
    {
        // IMGUI text field (e.g. the game's dev console or another mod's window) has keyboard focus.
        if (GUIUtility.keyboardControl != 0) return "IMGUI keyboard focus";

        if (!_gameFlagsBroken)
        {
            try
            {
                var reason = GameTypingReason();
                if (reason != null) return reason;
            }
            catch (Exception e)
            {
                _gameFlagsBroken = true;
                Plugin.Log.LogWarning($"Game typing-state check disabled ({e.GetType().Name}: {e.Message}); " +
                                      "only the EventSystem/IMGUI checks remain.");
            }
        }

        try
        {
            var es = EventSystem.current;
            if (es != null)
            {
                var go = es.currentSelectedGameObject;
                if (go != null)
                {
                    if (go.TryGetComponent<TMP_InputField>(out var tmp) && tmp.isActiveAndEnabled && tmp.interactable)
                        return $"text field '{go.name}' selected";
                    if (go.TryGetComponent<UnityEngine.UI.InputField>(out var legacy) && legacy.isActiveAndEnabled && legacy.interactable)
                        return $"text field '{go.name}' selected";
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"EventSystem focus check failed: {e.Message}");
        }
        return null;
    }

    /// <summary>
    /// The game's own text-entry state (verified in the decompiled source):
    /// TextChatUi.IsOpen (chat box open, it keeps its TMP_InputField selected), InputManager.CurrentModeMask with
    /// InputMode.TextChat / InputMode.DevConsole, DevConsoleGui.Active, and an interactive rebind in progress in the
    /// controls menu (ControlsRebind.rebindOperation).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? GameTypingReason()
    {
        if (TextChatUi.IsOpen) return "text chat open";
        var mask = InputManager.CurrentModeMask;
        if ((mask & InputMode.TextChat) != 0) return "text chat input mode";
        if ((mask & InputMode.DevConsole) != 0 || DevConsoleGui.Active) return "dev console open";

        var rebinds = UnityEngine.Object.FindObjectsByType<ControlsRebind>(FindObjectsSortMode.None);
        foreach (var r in rebinds)
            if (r != null && r.rebindOperation != null)
                return "rebinding a control";
        return null;
    }

    // ---------------------------------------------------------------- game binding conflict check

    /// <summary>Re-run the binding check on the next tick (toggle key changed, bindings changed...).</summary>
    public static void RequestBindingCheck() => _bindingCheckPending = true;

    /// <summary>Called every frame from Runner.Update. Cheap unless a check is pending.</summary>
    public static void TickBindingCheck(Key toggleKey)
    {
        if (_bindingCheckBroken) return;
        if (toggleKey != _lastCheckedKey) _bindingCheckPending = true;
        if (!_bindingCheckPending) return;

        try
        {
            if (!_subscribed)
            {
                _subscribed = true;
                try { SubscribeBindingEvents(); }
                catch (Exception e) { Plugin.Log.LogDebug($"Could not subscribe to binding change events: {e.Message}"); }
            }

            if (toggleKey == Key.None)
            {
                _bindingCheckPending = false;
                _lastCheckedKey = toggleKey;
                return;
            }

            var keyboard = Keyboard.current;
            if (keyboard == null) return;
            if (!BindingsReady()) return;

            _bindingCheckPending = false;
            _lastCheckedKey = toggleKey;

            var conflicts = FindConflicts(keyboard, toggleKey);
            string report = toggleKey + ":" + string.Join(", ", conflicts);
            if (report == _lastBindingReport) return;
            _lastBindingReport = report;

            if (conflicts.Count > 0)
                Plugin.Log.LogWarning($"Toggle key {toggleKey} is also bound to game action(s): {string.Join(", ", conflicts)}. " +
                                      "Pressing it will do both. Change [General] ToggleKey or the game's key binding.");
            else
                Plugin.Log.LogInfo($"Toggle key {toggleKey} is not bound to any game action (bindings incl. your rebinds checked).");
        }
        catch (Exception e)
        {
            _bindingCheckBroken = true;
            Plugin.Log.LogWarning($"Game key binding check disabled ({e.GetType().Name}: {e.Message}).");
        }
    }

    /// <summary>
    /// InputManager.Controls (GameControls) exists once InputManager.Initialize ran. The user's rebinds are applied to
    /// it by GameSettings.Initialize (LoadBindingOverridesFromJson), so wait for GameSettings.IsInitialized
    /// (with a timeout, in case that never happens).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool BindingsReady()
    {
        if (InputManager.Controls == null) return false;
        return GameSettings.IsInitialized || Time.realtimeSinceStartup > BindingCheckTimeoutSeconds;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SubscribeBindingEvents()
    {
        // Fires on InputActionChange.BoundControlsChanged, i.e. also after rebinds/override loading.
        InputManager.UpdatedKeyBindings += RequestBindingCheck;
        GameSettings.Initialized += RequestBindingCheck;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<string> FindConflicts(Keyboard keyboard, Key key)
    {
        var result = new List<string>();
        var control = keyboard[key];
        var asset = InputManager.Controls.asset;
        foreach (var map in asset.actionMaps)
        {
            foreach (var action in map.actions)
            {
                foreach (var binding in action.bindings)
                {
                    if (binding.isComposite) continue;
                    // effectivePath = overridePath (user rebind) if set, else the default path.
                    var path = binding.effectivePath;
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!InputControlPath.Matches(path, control)) continue;
                    var name = $"{map.name}/{action.name}";
                    if (!result.Contains(name)) result.Add(name);
                }
            }
        }
        return result;
    }
}
