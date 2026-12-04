using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace KnockoutStats.Patches;

/// <summary>
/// Postfixes on the Mirror-generated ClientRpc bodies of <c>InfoFeed</c>. The server sends each counted
/// knockout / elimination once to every client (host included, includeHost: true), so these run exactly
/// once per event on every machine, including pure clients.
///
/// Each patch class resolves its target in <c>Prepare</c>; if the method or its parameter type changed in
/// a game update, the hook is skipped with a warning instead of breaking the plugin.
/// </summary>
internal static class InfoFeedHooks
{
    private static readonly HashSet<string> Warned = new();
    private static bool _firstEventSeen;

    /// <summary>Logs once, the first time any InfoFeed hook fires (smoke test for the hook path).</summary>
    internal static void Seen(string hook)
    {
        if (_firstEventSeen) return;
        _firstEventSeen = true;
        Plugin.Log.LogInfo($"First feed event received ({hook} hook).");
    }

    internal static MethodBase? Find(string methodName, Type parameterType)
    {
        var method = AccessTools.DeclaredMethod(typeof(InfoFeed), methodName);
        if (method == null) return null;
        var ps = method.GetParameters();
        return ps.Length == 1 && ps[0].ParameterType == parameterType ? method : null;
    }

    internal static bool Prepare(string methodName, Type parameterType)
    {
        if (Find(methodName, parameterType) != null) return true;
        if (Warned.Add(methodName))
            Plugin.Log.LogWarning($"Hook disabled: InfoFeed.{methodName}({parameterType.Name}) not found. " +
                                  "The game was probably updated; these events will not be tracked.");
        return false;
    }

    internal static void Fail(string hook, Exception e) =>
        Plugin.Log.LogError($"{hook} hook failed (event ignored): {e}");
}

[HarmonyPatch]
internal static class KnockoutMessagePatch
{
    internal const string HookName = "Knockout";
    private const string Target = "UserCode_RpcShowMessage__KnockoutMessageData";

    private static bool Prepare() => InfoFeedHooks.Prepare(Target, typeof(InfoFeed.KnockoutMessageData));

    private static MethodBase? TargetMethod() => InfoFeedHooks.Find(Target, typeof(InfoFeed.KnockoutMessageData));

    private static void Postfix(InfoFeed.KnockoutMessageData __0)
    {
        InfoFeedHooks.Seen(HookName);
        try { Plugin.Tracker.OnKnockout(__0.responsiblePlayer, __0.knockedOutPlayer); }
        catch (Exception e) { InfoFeedHooks.Fail(HookName, e); }
    }
}

[HarmonyPatch]
internal static class SelfKnockoutMessagePatch
{
    internal const string HookName = "SelfKnockout";
    private const string Target = "UserCode_RpcShowMessage__SelfKnockoutMessageData";

    private static bool Prepare() => InfoFeedHooks.Prepare(Target, typeof(InfoFeed.SelfKnockoutMessageData));

    private static MethodBase? TargetMethod() => InfoFeedHooks.Find(Target, typeof(InfoFeed.SelfKnockoutMessageData));

    private static void Postfix(InfoFeed.SelfKnockoutMessageData __0)
    {
        InfoFeedHooks.Seen(HookName);
        try { Plugin.Tracker.OnSelfKnockout(__0.playerGuid); }
        catch (Exception e) { InfoFeedHooks.Fail(HookName, e); }
    }
}

[HarmonyPatch]
internal static class EliminationMessagePatch
{
    internal const string HookName = "Elimination";
    // Sic: "Messaqe" is the game's own spelling.
    private const string Target = "UserCode_RpcShowMessage__EliminationMessaqeData";

    private static bool Prepare() => InfoFeedHooks.Prepare(Target, typeof(InfoFeed.EliminationMessaqeData));

    private static MethodBase? TargetMethod() => InfoFeedHooks.Find(Target, typeof(InfoFeed.EliminationMessaqeData));

    private static void Postfix(InfoFeed.EliminationMessaqeData __0)
    {
        InfoFeedHooks.Seen(HookName);
        try { Plugin.Tracker.OnElimination(__0.responsiblePlayer, __0.knockedOutPlayer); }
        catch (Exception e) { InfoFeedHooks.Fail(HookName, e); }
    }
}

[HarmonyPatch]
internal static class SelfEliminationMessagePatch
{
    internal const string HookName = "SelfElimination";
    private const string Target = "UserCode_RpcShowMessage__SelfEliminationMessageData";

    private static bool Prepare() => InfoFeedHooks.Prepare(Target, typeof(InfoFeed.SelfEliminationMessageData));

    private static MethodBase? TargetMethod() => InfoFeedHooks.Find(Target, typeof(InfoFeed.SelfEliminationMessageData));

    private static void Postfix(InfoFeed.SelfEliminationMessageData __0)
    {
        InfoFeedHooks.Seen(HookName);
        try { Plugin.Tracker.OnSelfElimination(__0.playerGuid); }
        catch (Exception e) { InfoFeedHooks.Fail(HookName, e); }
    }
}
