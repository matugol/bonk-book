using System;
using System.Reflection;
using HarmonyLib;

namespace BonkBook.Patches;

/// <summary>
/// Esc while the stats menu is open closes only the stats menu.
/// In game, Esc is the Ingame/Pause action (PlayerInput.Pause -> PauseMenu.Pause()); in menus it is UI/Cancel or
/// MainMenu's own check, both ending in MenuNavigation.SendExitEvent(). Prefixes on those two skip the game's
/// handling while our menu is open (or was closed by that same key press this frame).
/// </summary>
[HarmonyPatch]
internal static class PauseMenuPausePatch
{
    internal const string HookName = "EscPause";

    private static MethodBase? Find() => AccessTools.DeclaredMethod(typeof(PauseMenu), nameof(PauseMenu.Pause), Type.EmptyTypes);

    private static bool Prepare()
    {
        if (Find() != null) return true;
        Plugin.Log.LogWarning("Hook disabled: PauseMenu.Pause() not found; Esc may also open the pause menu while the stats menu is open.");
        return false;
    }

    private static MethodBase? TargetMethod() => Find();

    private static bool Prefix()
    {
        try { return !StatsMenu.ConsumeEscape(); }
        catch (Exception e)
        {
            Plugin.Log.LogError($"{HookName} hook failed: {e}");
            return true;
        }
    }
}

[HarmonyPatch]
internal static class MenuExitPatch
{
    internal const string HookName = "EscMenuBack";

    private static MethodBase? Find() => AccessTools.DeclaredMethod(typeof(MenuNavigation), nameof(MenuNavigation.SendExitEvent), Type.EmptyTypes);

    private static bool Prepare()
    {
        if (Find() != null) return true;
        Plugin.Log.LogWarning("Hook disabled: MenuNavigation.SendExitEvent() not found; Esc may also close a game menu while the stats menu is open.");
        return false;
    }

    private static MethodBase? TargetMethod() => Find();

    private static bool Prefix()
    {
        try { return !StatsMenu.ConsumeEscape(); }
        catch (Exception e)
        {
            Plugin.Log.LogError($"{HookName} hook failed: {e}");
            return true;
        }
    }
}

/// <summary>
/// Tab while the stats menu is shown switches its tabs, so the game's Tab scoreboard must not open too. The game opens
/// it from PlayerInput (Ingame/ShowScoreboard started -> Scoreboard.Show()); with the full menu the Ingame map is off
/// anyway, but during a peek gameplay input is live. The end-of-match scoreboard (CourseManager.ForceDisplayScoreboard)
/// doesn't go through Show() and is left alone.
/// </summary>
[HarmonyPatch]
internal static class ScoreboardShowPatch
{
    internal const string HookName = "TabScoreboard";

    private static MethodBase? Find() => AccessTools.DeclaredMethod(typeof(Scoreboard), nameof(Scoreboard.Show), Type.EmptyTypes);

    private static bool Prepare()
    {
        if (Find() != null) return true;
        Plugin.Log.LogWarning("Hook disabled: Scoreboard.Show() not found; Tab may also open the game's scoreboard while the stats menu is shown.");
        return false;
    }

    private static MethodBase? TargetMethod() => Find();

    private static bool Prefix()
    {
        try { return StatsMenu.Instance is not { Visible: true }; }
        catch (Exception e)
        {
            Plugin.Log.LogError($"{HookName} hook failed: {e}");
            return true;
        }
    }
}
