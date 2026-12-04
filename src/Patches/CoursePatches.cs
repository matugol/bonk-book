using System;
using System.Reflection;
using HarmonyLib;

namespace KnockoutStats.Patches;

/// <summary>
/// Course ("match") start/end for the "This match" range. The server's CourseManager.StartCourseInternal /
/// EndCourseInternal send RpcInformStartingCourse / RpcInformEndingCourse to every client (host included) before
/// the scene changes; their client-side bodies are UserCode_RpcInform*Course. Prefixes there see the event on every
/// machine. KnockoutTracker.UpdateCourseState covers what these miss (late join, scene state).
/// </summary>
[HarmonyPatch]
internal static class CourseStartPatch
{
    internal const string HookName = "CourseStart";
    private const string Target = "UserCode_RpcInformStartingCourse";

    private static MethodBase? Find() => AccessTools.DeclaredMethod(typeof(CourseManager), Target, Type.EmptyTypes);

    private static bool Prepare()
    {
        if (Find() != null) return true;
        Plugin.Log.LogWarning($"Hook disabled: CourseManager.{Target}() not found; 'This match' relies on scene detection only.");
        return false;
    }

    private static MethodBase? TargetMethod() => Find();

    private static void Prefix()
    {
        try { Plugin.Tracker.OnCourseStarting(); }
        catch (Exception e) { Plugin.Log.LogError($"{HookName} hook failed: {e}"); }
    }
}

[HarmonyPatch]
internal static class CourseEndPatch
{
    internal const string HookName = "CourseEnd";
    private const string Target = "UserCode_RpcInformEndingCourse";

    private static MethodBase? Find() => AccessTools.DeclaredMethod(typeof(CourseManager), Target, Type.EmptyTypes);

    private static bool Prepare()
    {
        if (Find() != null) return true;
        Plugin.Log.LogWarning($"Hook disabled: CourseManager.{Target}() not found; 'This match' ends when you are back in the lobby.");
        return false;
    }

    private static MethodBase? TargetMethod() => Find();

    private static void Prefix()
    {
        try { Plugin.Tracker.OnCourseEnding(); }
        catch (Exception e) { Plugin.Log.LogError($"{HookName} hook failed: {e}"); }
    }
}
