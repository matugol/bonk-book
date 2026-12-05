using System;
using System.Runtime.CompilerServices;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace KnockoutStats;

/// <summary>
/// Decides whether the window toggle key should be ignored because the user is typing.
/// </summary>
internal static class InputGuard
{
    private static bool _gameFlagsBroken;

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
}
