using System;
using System.Collections.Generic;
using Epic.OnlineServices;

namespace BonkBook;

/// <summary>A resolved, persistable identity for a player seen in a match.</summary>
public readonly struct ResolvedPlayer
{
    public ResolvedPlayer(string key, string name)
    {
        Key = key;
        Name = name;
    }

    /// <summary>"steam:&lt;SteamID64&gt;", "eos:&lt;ProductUserId&gt;" or "name:&lt;display name&gt;".</summary>
    public string Key { get; }

    public string Name { get; }

    public bool IsSteam => Key.StartsWith(PlayerIdentity.SteamPrefix, StringComparison.Ordinal);
}

/// <summary>
/// Turns the game's per-session player guids into stable keys.
///
/// Guids are small sequential numbers handed out by the host (1 = host, 2, 3, ...), so they are
/// only meaningful inside one lobby. Preferred key is the SteamID64, obtained asynchronously from
/// EOS via <c>BEosLobbyManager.TryGetExternalAccountInfoFor</c> (returns false the first time while
/// the lookup is in flight). Fallbacks: EOS product user id, then display name. Players whose key
/// is not yet a Steam key are re-resolved periodically while they are still in the game; when the
/// key improves, <see cref="KeyUpgraded"/> fires so recorded stats can be merged.
/// </summary>
internal static class PlayerIdentity
{
    public const string SteamPrefix = "steam:";
    public const string EosPrefix = "eos:";
    public const string NamePrefix = "name:";

    private sealed class CachedPlayer
    {
        public ProductUserId? Puid;
        public string? PuidString;
        public string Name = "";
    }

    private sealed class PendingPlayer
    {
        public PlayerInfo Player = null!;
        public string Key = "";
    }

    /// <summary>guid → last seen identity, for players who leave before/after an event. Valid for one lobby only.</summary>
    private static readonly Dictionary<ulong, CachedPlayer> ByGuid = new();

    private static readonly List<PendingPlayer> Pending = new();

    /// <summary>Local PlayerInfo the guid cache belongs to; a new local player object means a new lobby.</summary>
    private static PlayerInfo? _cacheOwner;

    /// <summary>Persistent puid → SteamID64 alias map, owned by the tracker (stored in the stats file).</summary>
    private static Dictionary<string, string> _steamIdByPuid = new();

    /// <summary>(oldKey, newKey, displayName): a provisional key now resolves to a better one.</summary>
    public static event Action<string, string, string>? KeyUpgraded;

    /// <summary>(puid, steamId): a new puid → Steam mapping was learned (the alias map was already updated).</summary>
    public static event Action<string, string>? SteamIdLearned;

    public static void AttachAliasMap(Dictionary<string, string> steamIdByPuid) => _steamIdByPuid = steamIdByPuid;

    /// <summary>The SteamID64 of a "steam:" key, or of an "eos:" key with a known Steam alias.</summary>
    public static bool SteamIdOf(string key, out ulong steamId)
    {
        steamId = 0;
        string? id = null;
        if (key.StartsWith(SteamPrefix, StringComparison.Ordinal)) id = key.Substring(SteamPrefix.Length);
        else if (key.StartsWith(EosPrefix, StringComparison.Ordinal)) _steamIdByPuid.TryGetValue(key.Substring(EosPrefix.Length), out id);
        return id != null && ulong.TryParse(id, out steamId) && steamId != 0;
    }

    public static ulong LocalGuid
    {
        get
        {
            var id = GameManager.LocalPlayerId;
            return id != null ? id.Guid : 0UL;
        }
    }

    public static bool TryGetPlayer(ulong guid, out PlayerInfo? info)
    {
        info = null;
        return guid != 0 && GameManager.TryFindPlayerByGuid(guid, out info) && info != null;
    }

    /// <summary>Resolve a guid to the best key currently available.</summary>
    public static ResolvedPlayer Resolve(ulong guid)
    {
        EnsureCacheOwner();

        CachedPlayer entry;
        if (TryGetPlayer(guid, out var info))
        {
            entry = Observe(guid, info!);
        }
        else if (!ByGuid.TryGetValue(guid, out entry!))
        {
            entry = new CachedPlayer { Name = GetName(guid, null) };
        }

        var resolved = BuildKey(entry);
        if (!resolved.IsSteam && info != null) Track(info, resolved.Key);
        return resolved;
    }

    /// <summary>
    /// Kick off Steam id lookups for everyone currently in the game and remember their puid/name,
    /// so events about players who leave right afterwards still resolve. Cheap; safe to call often.
    /// </summary>
    public static void Prewarm()
    {
        EnsureCacheOwner();
        var local = GameManager.LocalPlayerInfo;
        if (local != null && local.PlayerId != null) Observe(local.PlayerId.Guid, local);

        var remotes = GameManager.RemotePlayers;
        if (remotes == null) return;
        foreach (var p in remotes)
        {
            if (p == null || p.PlayerId == null) continue;
            var entry = Observe(p.PlayerId.Guid, p);
            TryGetSteamId(entry); // starts the async EOS query if needed
        }
    }

    /// <summary>
    /// Everyone currently in the game: (guid, resolved identity, isLocal). The local player comes first.
    /// Empty when not in a lobby.
    /// </summary>
    public static void GetLobbyPlayers(List<(ulong Guid, ResolvedPlayer Player, bool IsLocal)> result)
    {
        result.Clear();
        var local = GameManager.LocalPlayerInfo;
        if (local == null || local.PlayerId == null) return;
        ulong localGuid = local.PlayerId.Guid;
        result.Add((localGuid, Resolve(localGuid), true));

        var remotes = GameManager.RemotePlayers;
        if (remotes == null) return;
        foreach (var p in remotes)
        {
            if (p == null || p.PlayerId == null) continue;
            ulong guid = p.PlayerId.Guid;
            if (guid == 0 || guid == localGuid) continue;
            result.Add((guid, Resolve(guid), false));
        }
    }

    /// <summary>Re-resolve provisional keys; raises <see cref="KeyUpgraded"/> when one improves.</summary>
    public static void Poll()
    {
        EnsureCacheOwner();
        for (int i = Pending.Count - 1; i >= 0; i--)
        {
            var pending = Pending[i];
            if (pending.Player == null || pending.Player.PlayerId == null)
            {
                Pending.RemoveAt(i); // left the game; eos: keys can still merge later via the alias map
                continue;
            }

            var entry = Observe(pending.Player.PlayerId.Guid, pending.Player);
            var resolved = BuildKey(entry);
            if (resolved.Key != pending.Key && Rank(resolved.Key) > Rank(pending.Key))
            {
                var old = pending.Key;
                pending.Key = resolved.Key;
                Plugin.Log.LogDebug($"Identity upgraded: {old} -> {resolved.Key} ({resolved.Name})");
                KeyUpgraded?.Invoke(old, resolved.Key, resolved.Name);
            }
            if (resolved.IsSteam) Pending.RemoveAt(i);
        }
    }

    private static int Rank(string key) =>
        key.StartsWith(SteamPrefix, StringComparison.Ordinal) ? 3 :
        key.StartsWith(EosPrefix, StringComparison.Ordinal) ? 2 : 1;

    private static void Track(PlayerInfo info, string key)
    {
        foreach (var p in Pending)
            if (p.Player == info) { p.Key = key; return; }
        Pending.Add(new PendingPlayer { Player = info, Key = key });
    }

    private static void EnsureCacheOwner()
    {
        var local = GameManager.LocalPlayerInfo;
        if (local == null || local == _cacheOwner) return;
        // New local player object => new lobby => guids may now refer to different people.
        ByGuid.Clear();
        Pending.Clear();
        _cacheOwner = local;
    }

    private static CachedPlayer Observe(ulong guid, PlayerInfo info)
    {
        if (!ByGuid.TryGetValue(guid, out var entry))
        {
            entry = new CachedPlayer();
            ByGuid[guid] = entry;
        }

        try
        {
            var puid = info.PlayerId != null ? info.PlayerId.EosProductUserId : null;
            if (puid != null && puid.IsValid())
            {
                var s = puid.ToString();
                if (!string.IsNullOrEmpty(s))
                {
                    entry.Puid = puid;
                    entry.PuidString = s;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"Could not read EOS product user id for guid {guid}: {e.Message}");
        }

        var name = GetName(guid, info);
        if (!string.IsNullOrEmpty(name)) entry.Name = name;
        return entry;
    }

    private static ResolvedPlayer BuildKey(CachedPlayer entry)
    {
        var name = string.IsNullOrEmpty(entry.Name) ? "Unknown" : entry.Name;
        var steamId = TryGetSteamId(entry);
        if (steamId != null) return new ResolvedPlayer(SteamPrefix + steamId, name);
        if (entry.PuidString != null) return new ResolvedPlayer(EosPrefix + entry.PuidString, name);
        return new ResolvedPlayer(NamePrefix + name, name);
    }

    private static string? TryGetSteamId(CachedPlayer entry)
    {
        if (entry.PuidString == null) return null;
        if (_steamIdByPuid.TryGetValue(entry.PuidString, out var known)) return known;
        if (entry.Puid == null) return null;

        try
        {
            // Async + cached inside the game: the first call queues an EOS query and returns false.
            if (BEosLobbyManager.TryGetExternalAccountInfoFor(entry.Puid, out var info)
                && info.AccountIdType == ExternalAccountType.Steam)
            {
                string? id = info.AccountId;
                if (!string.IsNullOrEmpty(id) && ulong.TryParse(id, out _))
                {
                    _steamIdByPuid[entry.PuidString] = id!;
                    SteamIdLearned?.Invoke(entry.PuidString, id!);
                    return id;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"Steam id lookup failed for {entry.PuidString}: {e.Message}");
        }
        return null;
    }

    /// <summary>A name without the game's &lt;noparse&gt; wrapper (names saved before 0.8.1 still have it).</summary>
    internal static string PlainName(string? s) => (s ?? "").Replace("<noparse>", "").Replace("</noparse>", "");

    private static string GetName(ulong guid, PlayerInfo? info)
    {
        try
        {
            // The game's names come wrapped in <noparse>; we store them plain (the UI adds its own <noparse>).
            var name = PlainName(PlayerNameManager.GetPlayerName(guid, out bool isTemporary).nameWithNoParsedRichText);
            if (!isTemporary && name.Length > 0) return name;

            var fromPlayer = PlainName(info != null && info.PlayerId != null ? info.PlayerId.PlayerNameNoRichText : null);
            if (fromPlayer.Length > 0) return fromPlayer;
            if (name.Length > 0) return name;
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"Name lookup failed for guid {guid}: {e.Message}");
        }
        return "Player " + guid;
    }
}
