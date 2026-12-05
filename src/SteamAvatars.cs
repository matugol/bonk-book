using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Steamworks;
using UnityEngine;

namespace BonkBook;

/// <summary>
/// Steam avatars for opponents who are not in the lobby (Rivals tab), loaded the way the game's lobby browser loads
/// friends' icons: <c>PlayerIconManager.AllocateIcon</c> gives a sprite showing the default face, and
/// <c>GetPlatformPlayerIcon</c> copies the Steam picture into its texture when it arrives (on the main thread; the
/// game's own async code). Rows and cards already built show it then by themselves. One sprite per SteamID for the
/// session, in memory only; the game destroys its icons with the icon manager, after which they are loaded again.
/// </summary>
internal static partial class SteamAvatars
{
    private static readonly Dictionary<ulong, Sprite> BySteamId = new();
    private static bool _broken;

    /// <summary>The avatar for a player key (steam:, or eos: with a known Steam alias), or null (default face).</summary>
    public static Sprite? For(string key)
    {
        Sprite? sprite = null;
        DebugAvatar(key, ref sprite);
        if (sprite != null || _broken || !PlayerIdentity.SteamIdOf(key, out ulong id)) return sprite;
        if (BySteamId.TryGetValue(id, out sprite) && sprite != null) return sprite;
        try
        {
            sprite = Load(id);
            if (sprite != null) BySteamId[id] = sprite;
        }
        catch (Exception e)
        {
            _broken = true;
            Plugin.Log.LogDebug($"Steam avatars unavailable: {e.Message}");
        }
        return sprite;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Sprite? Load(ulong steamId)
    {
        if (!SteamClient.IsValid || !SingletonBehaviour<PlayerIconManager>.HasInstance) return null;
        var icons = SingletonBehaviour<PlayerIconManager>.Instance;
        var sprite = icons.AllocateIcon(PlayerIconManager.IconSize.Medium);
        icons.GetPlatformPlayerIcon(steamId, PlayerIconManager.IconSize.Medium, sprite);
        return sprite;
    }

    /// <summary>Debug build: the showcase's fake players get their portraits here (DebugTools.cs).</summary>
    static partial void DebugAvatar(string key, ref Sprite? sprite);
}
