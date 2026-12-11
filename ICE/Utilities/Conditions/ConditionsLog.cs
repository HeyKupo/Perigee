using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.Dailies;
using Newtonsoft.Json;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ICE.Utilities.Conditions;

/// <summary>
/// Optional log for tuning the predictions (Red Alerts, weather, timed missions, moon choice, hops): one JSON object per
/// line in "conditions-YYYY-MM-DD.jsonl", in the Dailies log folder. Off by default (setting <c>Perigee_ConditionsLog</c>,
/// Dailies debug tab). Every line has the local time, UTC, event, world id, moon, Eorzea hour and a short anonymous
/// character tag (hash of the content id, no names). Never throws.
/// </summary>
public static class ConditionsLog
{
    private static readonly object Lock = new();
    private static string? _chr;
    private static ulong _chrCid;

    public static bool Enabled => C.Perigee_ConditionsLog;

    public static void Write(string ev, params (string Key, object? Value)[] fields)
    {
        if (Enabled)
            WriteTo("conditions", ev, fields);
    }

    /// <summary>One line in "{prefix}-YYYY-MM-DD.jsonl" (same folder and common fields); for the other Perigee logs.</summary>
    internal static void WriteTo(string prefix, string ev, params (string Key, object? Value)[] fields)
    {
        try
        {
            var now = DateTime.Now;
            var d = new Dictionary<string, object?>
            {
                ["t"] = now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                ["utc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["ev"] = ev,
                ["world"] = Player.Available ? Player.CurrentWorld.RowId : 0,
                ["moon"] = CosmicMoonRegistry.GetDisplayName(Player.Territory.RowId),
                ["et"] = EorzeaHour() is { } et ? (double?)Math.Round(et, 2) : null,
                ["chr"] = CharacterTag(),
            };
            foreach (var (k, v) in fields)
                d[k] = v;
            var line = JsonConvert.SerializeObject(d) + "\n";
            var folder = DailiesLog.Folder;
            lock (Lock)
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, $"{prefix}-{now:yyyy-MM-dd}.jsonl"), line, new UTF8Encoding(false));
            }
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("Conditions log: write error", 60_000))
                IceLogging.Error($"[Conditions log] couldn't write: {ex.Message}");
        }
    }

    /// <summary>6 hex characters from a hash of the content id: tells characters apart, names nothing.</summary>
    private static string CharacterTag()
    {
        try
        {
            var cid = (ulong)Player.CID;
            if (cid == 0)
                return "";
            if (cid != _chrCid || _chr == null)
            {
                _chrCid = cid;
                _chr = Convert.ToHexString(SHA256.HashData(BitConverter.GetBytes(cid)))[..6].ToLowerInvariant();
            }
            return _chr;
        }
        catch
        {
            return "";
        }
    }

    public static unsafe double? EorzeaHour()
    {
        var fw = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        if (fw == null)
            return null;
        var et = DateTimeOffset.FromUnixTimeSeconds(fw->ClientTime.EorzeaTime);
        return et.Hour + et.Minute / 60.0;
    }

    /// <summary>"master", "critical", "sequential", "timed", "weather", "provisional", "EX+", "EX", "A".."D".</summary>
    public static string Kind(CosmicHelper.CosmicInfo m)
        => m.IsMaster ? "master" : m.IsCritical ? "critical" : m.IsSequence ? "sequential" : m.IsTimed ? "timed" : m.IsWeather ? "weather"
         : m.IsProvisional ? "provisional" : m.Rank switch { 6 => "EX+", 5 => "EX", 4 => "A", 3 => "B", 2 => "C", 1 => "D", _ => $"rank{m.Rank}" };

    /// <summary>Common fields for a mission.</summary>
    public static (string, object?)[] Mission(uint id)
    {
        if (!CosmicHelper.SheetMissionDict.TryGetValue(id, out var m))
            return new (string, object?)[] { ("id", id) };
        return new (string, object?)[]
        {
            ("id", id), ("name", m.Name), ("kind", Kind(m)),
            ("jobs", string.Join("/", m.Jobs.Select(j => ((Job)j).ToString()))),
            ("missionMoon", CosmicMoonRegistry.GetDisplayName(m.TerritoryId)),
        };
    }
}
