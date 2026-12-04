using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using Steamworks;

namespace KnockoutStats;

/// <summary>
/// Optional Steam Cloud copy of the real stats file, through the game's own Steam remote storage (Facepunch
/// Steamworks, initialised by the game). Only ever touches <see cref="FileName"/> (and deletes our own pre-0.5.1
/// <see cref="LegacyFileName"/> once the new file is written). The game's cloud quota is small and shared with its own
/// saves, so our file is capped at <see cref="MaxFileBytes"/> and never written if that would leave less than
/// <see cref="GameReserveBytes"/> free. Every failure is logged once and the mod carries on with the local file.
/// Never used in debug mode.
/// </summary>
public sealed class SteamCloud
{
    /// <summary>gzip-compressed compact JSON.</summary>
    public const string FileName = "KnockoutStats.json.gz";
    /// <summary>0.5.0 wrote plain indented JSON under this name; read once, deleted after the first .gz write.</summary>
    public const string LegacyFileName = "KnockoutStats.json";

    public const long MaxFileBytes = 256 * 1024;
    public const long GameReserveBytes = 256 * 1024;

    private const float PollSeconds = 1f;
    private const float GiveUpSeconds = 300f;   // Steam never became valid (offline mode, non-Steam launch...)

    private enum State { Off, Waiting, Ready, Unavailable }

    private State _state;
    private float _nextPoll;
    private float _waitStarted = -1f;
    private bool _legacyExists;
    private bool _writeFailLogged, _quotaLogged, _firstWriteLogged, _legacyDeleteLogged;

    public SteamCloud(bool enabled, string disabledReason)
    {
        _state = enabled ? State.Waiting : State.Off;
        Plugin.Log.LogInfo(enabled
            ? "Steam Cloud: enabled (waiting for Steam to initialise before syncing)."
            : $"Steam Cloud: disabled ({disabledReason}).");
    }

    public bool IsReady => _state == State.Ready;

    /// <summary>Our old plain-JSON cloud file is still there (it is replaced by the next write).</summary>
    public bool HasLegacy => _legacyExists;

    /// <summary>Polled from the tracker's Tick. Returns true exactly once, when the cloud becomes usable.</summary>
    public bool PollReady(float now)
    {
        if (_state != State.Waiting || now < _nextPoll) return false;
        _nextPoll = now + PollSeconds;
        if (_waitStarted < 0f) _waitStarted = now;
        try
        {
            if (!SteamValid())
            {
                if (now - _waitStarted >= GiveUpSeconds)
                    MakeUnavailable($"Steam was not initialised after {GiveUpSeconds:0} s");
                return false;
            }
            if (!CloudEnabled(out bool account, out bool app))
            {
                MakeUnavailable($"Steam Cloud is off for {(!account ? "this Steam account" : "this game")} (account {account}, app {app})");
                return false;
            }
            _state = State.Ready;
            Plugin.Log.LogInfo($"Steam Cloud: available{QuotaText()}; syncing '{FileName}' (max {MaxFileBytes / 1024} KB, " +
                               $"always leaving {GameReserveBytes / 1024} KB free for the game).");
            return true;
        }
        catch (Exception e)
        {
            MakeUnavailable($"{e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// The cloud copy as JSON text (the .gz file, else our legacy plain file), or null if there is none. If it exists
    /// but cannot be read, the cloud is disabled for this launch (so a copy we could not read is never overwritten).
    /// </summary>
    public string? ReadText()
    {
        if (_state != State.Ready) return null;
        try
        {
            _legacyExists = CloudFileExists(LegacyFileName);
            string? name = CloudFileExists(FileName) ? FileName : _legacyExists ? LegacyFileName : null;
            if (name == null) return null;
            var data = CloudFileRead(name);
            if (data == null || data.Length == 0)
            {
                MakeUnavailable($"'{name}' exists but could not be read; leaving it untouched");
                return null;
            }
            if (name == LegacyFileName)
                Plugin.Log.LogInfo($"Steam Cloud: found the old plain '{LegacyFileName}'; it is replaced by '{FileName}' on the next cloud write.");
            return Decode(data);
        }
        catch (Exception e)
        {
            MakeUnavailable($"reading the cloud copy failed ({e.GetType().Name}: {e.Message}); leaving it untouched");
            return null;
        }
    }

    /// <summary>
    /// How many bytes our file may have right now: at most <see cref="MaxFileBytes"/>, and small enough that
    /// <see cref="GameReserveBytes"/> stay free (our current file's space counts as free, it is replaced).
    /// Negative = no room at all. Throws if Steam cannot be asked.
    /// </summary>
    public long Budget()
    {
        long remaining = (long)Math.Min(QuotaRemaining(), (ulong)long.MaxValue / 2);
        long existing = CloudFileExists(FileName) ? Math.Max(0, CloudFileSize(FileName)) : 0;
        return Math.Min(MaxFileBytes, remaining + existing - GameReserveBytes);
    }

    /// <summary>Not enough room even for a trimmed copy (logged once until a write works again).</summary>
    public void ReportNoRoom(long budget, int needed)
    {
        if (_quotaLogged) return;
        _quotaLogged = true;
        Plugin.Log.LogWarning($"Steam Cloud: not enough cloud space (room for {Math.Max(0, budget)} bytes while keeping " +
                              $"{GameReserveBytes / 1024} KB free for the game, need {needed}); stats are saved locally only until there is room.");
    }

    /// <summary>Write the compressed stats; called only from the tracker's rate-limited cloud flush.</summary>
    public void Write(byte[] gz, int jsonLength)
    {
        if (_state != State.Ready) return;
        try
        {
            long budget = Budget();
            if (gz.Length > budget)
            {
                ReportNoRoom(budget, gz.Length);
                return;
            }
            if (!CloudFileWrite(FileName, gz))
            {
                if (!_writeFailLogged)
                {
                    _writeFailLogged = true;
                    Plugin.Log.LogWarning("Steam Cloud: write failed; stats are still saved locally (will keep trying on later saves).");
                }
                return;
            }
            if (_writeFailLogged || _quotaLogged)
            {
                _writeFailLogged = _quotaLogged = false;
                Plugin.Log.LogInfo("Steam Cloud: writing works again.");
            }
            if (!_firstWriteLogged)
            {
                _firstWriteLogged = true;
                Plugin.Log.LogInfo($"Steam Cloud: saved '{FileName}': {gz.Length} bytes compressed ({jsonLength} bytes of JSON){QuotaText()}. " +
                                   "Later saves are logged at Debug level.");
            }
            else Plugin.Log.LogDebug($"Steam Cloud: saved '{FileName}' ({gz.Length} bytes compressed, {jsonLength} bytes of JSON).");

            if (_legacyExists) DeleteLegacy();
        }
        catch (Exception e)
        {
            if (!_writeFailLogged)
            {
                _writeFailLogged = true;
                Plugin.Log.LogWarning($"Steam Cloud: write failed ({e.GetType().Name}: {e.Message}); stats are still saved locally.");
            }
        }
    }

    /// <summary>Stop using the cloud for the rest of this launch (logged once).</summary>
    public void Disable(string reason)
    {
        if (_state == State.Ready || _state == State.Waiting) MakeUnavailable(reason);
    }

    // ---------------------------------------------------------------- format

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static byte[] Gzip(string json)
    {
        var raw = new UTF8Encoding(false).GetBytes(json);
        using var ms = new MemoryStream(raw.Length / 4 + 64);
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            gz.Write(raw, 0, raw.Length);
        return ms.ToArray();
    }

    /// <summary>gzip (detected by its magic bytes) or plain UTF-8 JSON.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Decode(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0x1f && data[1] == 0x8b)
        {
            using var gz = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
            using var reader = new StreamReader(gz, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        return Encoding.UTF8.GetString(data).TrimStart('﻿');
    }

    // ---------------------------------------------------------------- helpers

    private void DeleteLegacy()
    {
        try
        {
            if (!CloudFileExists(LegacyFileName) || CloudFileDelete(LegacyFileName))
            {
                _legacyExists = false;
                Plugin.Log.LogInfo($"Steam Cloud: removed our old plain '{LegacyFileName}' (now stored as '{FileName}').");
                return;
            }
            if (!_legacyDeleteLogged)
            {
                _legacyDeleteLogged = true;
                Plugin.Log.LogWarning($"Steam Cloud: could not remove the old '{LegacyFileName}'; will retry on the next cloud write.");
            }
        }
        catch (Exception e)
        {
            if (_legacyDeleteLogged) return;
            _legacyDeleteLogged = true;
            Plugin.Log.LogWarning($"Steam Cloud: could not remove the old '{LegacyFileName}' ({e.Message}); will retry on the next cloud write.");
        }
    }

    private void MakeUnavailable(string reason)
    {
        _state = State.Unavailable;
        Plugin.Log.LogWarning($"Steam Cloud: unavailable ({reason}); stats are saved locally only.");
    }

    private static string QuotaText()
    {
        try
        {
            ulong total = QuotaTotal();
            return total > 0 ? $" (quota: {QuotaRemaining() / 1024} KB free of {total / 1024} KB)" : "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    // Steamworks calls, each separate and non-inlined: a missing/changed Facepunch assembly throws here, inside the
    // callers' try/catch, instead of failing the whole class. Only our two file names are ever passed in.

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SteamValid() => SteamClient.IsValid;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CloudEnabled(out bool account, out bool app)
    {
        account = SteamRemoteStorage.IsCloudEnabledForAccount;
        app = SteamRemoteStorage.IsCloudEnabledForApp;
        return account && app;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CloudFileExists(string name) => SteamRemoteStorage.FileExists(name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CloudFileSize(string name) => SteamRemoteStorage.FileSize(name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte[]? CloudFileRead(string name) => SteamRemoteStorage.FileRead(name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CloudFileWrite(string name, byte[] data) => SteamRemoteStorage.FileWrite(name, data);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CloudFileDelete(string name) => SteamRemoteStorage.FileDelete(name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong QuotaRemaining() => SteamRemoteStorage.QuotaRemainingBytes;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong QuotaTotal() => SteamRemoteStorage.QuotaBytes;
}
