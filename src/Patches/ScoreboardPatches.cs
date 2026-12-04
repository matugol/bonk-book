using System;
using System.Reflection;
using HarmonyLib;

namespace KnockoutStats.Patches;

/// <summary>
/// Postfix on <c>ScoreboardEntry.PopulateWith(CourseManager.PlayerState playerState, int ranking, ...)</c>, which
/// <c>Scoreboard.Refresh</c> calls for every visible row (free-for-all and teams) each time the scoreboard refreshes.
/// </summary>
[HarmonyPatch]
internal static class ScoreboardEntryPatch
{
    internal const string HookName = "Scoreboard";
    private const string Target = nameof(ScoreboardEntry.PopulateWith);

    private static MethodBase? Find()
    {
        var method = AccessTools.DeclaredMethod(typeof(ScoreboardEntry), Target);
        if (method == null) return null;
        var ps = method.GetParameters();
        return ps.Length >= 1 && ps[0].ParameterType == typeof(CourseManager.PlayerState) ? method : null;
    }

    private static bool Prepare()
    {
        if (Find() != null) return true;
        Plugin.Log.LogWarning($"Hook disabled: ScoreboardEntry.{Target}(CourseManager.PlayerState, ...) not found. " +
                              "The game was probably updated; the scoreboard column will not be shown.");
        return false;
    }

    private static MethodBase? TargetMethod() => Find();

    private static void Postfix(ScoreboardEntry __instance, CourseManager.PlayerState __0)
    {
        try { ScoreboardColumns.OnPopulate(__instance, __0.playerGuid); }
        catch (Exception e) { Plugin.Log.LogError($"{HookName} hook failed: {e}"); }
    }
}
