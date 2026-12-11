using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Utilities.Conditions;

/// <summary>
/// Weather mission outlook from the weather forecast (any moon, from anywhere: weather follows a fixed table, in
/// periods of 23 min 20 s). A weather mission comes up on the board while its weather is on, so how soon its weather
/// comes is how soon it can be done. Forecasts are cached per moon until the next period.
/// </summary>
internal static class WeatherOutlook
{
    private static readonly Dictionary<uint, (DateTime Until, List<WeatherForecast> List)> Cache = new();

    public static List<WeatherForecast> Forecast(uint territory)
    {
        if (Cache.TryGetValue(territory, out var c) && DateTime.UtcNow < c.Until && c.List.Count > 0)
            return c.List;
        var list = WeatherForecastHandler.GetTerritoryForecast((ushort)territory);
        var until = list.Count > 1 ? list[1].Time : DateTime.UtcNow.AddMinutes(1);
        Cache[territory] = (until < DateTime.UtcNow ? DateTime.UtcNow.AddMinutes(1) : until, list);
        return list;
    }

    /// <summary>When the mission's weather is next on (now if it's on now); null when not within the forecast
    /// (~9 hours) or not a weather mission.</summary>
    public static DateTime? NextStart(CosmicHelper.CosmicInfo m)
    {
        if (m.Weather == CosmicWeather.None || !CosmicHelper.WeatherIds.TryGetValue(m.Weather, out var icon))
            return null;
        var list = Forecast(m.TerritoryId);
        for (var i = 0; i < list.Count; i++)
            if (list[i].IconId == icon)
                return i == 0 ? DateTime.UtcNow : list[i].Time;
        return null;
    }

    /// <summary>True when the mission's weather is on right now.</summary>
    public static bool OnNow(CosmicHelper.CosmicInfo m) => NextStart(m) is { } t && t <= DateTime.UtcNow;

    // ---------- longer look-ahead: when a weather comes, for the mission table's tooltip ----------

    /// <summary>A weather period: 8 Eorzea hours = 23 min 20 s, aligned to the clock.</summary>
    private const long PeriodSeconds = 1400;
    /// <summary>How far <see cref="Windows"/> looks: 96 periods ≈ 37 hours.</summary>
    public const int LookAheadPeriods = 96;

    private static readonly Dictionary<(uint Territory, uint Icon), (long Period, List<(DateTime From, DateTime To)> List)> WindowCache = new();

    /// <summary>When the mission's weather is on, as (from, to) windows over the next ~37 hours (the first may have
    /// started already). Empty when it isn't a weather mission or the weather doesn't come. Recomputed each period.</summary>
    public static unsafe List<(DateTime From, DateTime To)> Windows(CosmicHelper.CosmicInfo m)
    {
        var list = new List<(DateTime, DateTime)>();
        if (m.Weather == CosmicWeather.None || !CosmicHelper.WeatherIds.TryGetValue(m.Weather, out var iconId))
            return list;
        var icon = (uint)iconId;
        var period = (long)Math.Floor((DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds / PeriodSeconds);
        if (WindowCache.TryGetValue((m.TerritoryId, icon), out var c) && c.Period == period)
            return c.List;
        var wm = FFXIVClientStructs.FFXIV.Client.Game.WeatherManager.Instance();
        if (wm == null)
            return list;
        var sheet = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Weather>();
        DateTime? from = null;
        for (var i = 0; i < LookAheadPeriods; i++)
        {
            var id = wm->GetWeatherForDaytime((ushort)m.TerritoryId, i);
            var match = sheet.TryGetRow(id, out var row) && (uint)row.Icon == icon;
            var start = DateTime.UnixEpoch.AddSeconds((period + i) * PeriodSeconds);
            if (match && from == null)
                from = start;
            else if (!match && from != null)
            {
                list.Add((from.Value, start));
                from = null;
            }
        }
        if (from != null)
            list.Add((from.Value, DateTime.UnixEpoch.AddSeconds((period + LookAheadPeriods) * PeriodSeconds)));
        WindowCache[(m.TerritoryId, icon)] = (period, list);
        return list;
    }

    // ---------- for the conditions log: which weather a Red Alert replaced ----------

    /// <summary>The scheduled weather (by name) for each period that overlaps [from, to), in order. Periods already
    /// over are skipped. From the fixed table, so during a Red Alert this is the weather it replaced.</summary>
    public static unsafe List<string> Scheduled(uint territory, DateTime from, DateTime to)
    {
        var names = new List<string>();
        var wm = FFXIVClientStructs.FFXIV.Client.Game.WeatherManager.Instance();
        if (wm == null || to <= from)
            return names;
        var sheet = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Weather>();
        var now = (long)Math.Floor((DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds / PeriodSeconds);
        var first = (long)Math.Floor((from - DateTime.UnixEpoch).TotalSeconds / PeriodSeconds);
        var last = (long)Math.Floor(((to - DateTime.UnixEpoch).TotalSeconds - 1) / PeriodSeconds);
        for (var p = Math.Max(first, now); p <= last && p - now < LookAheadPeriods; p++)
        {
            var id = wm->GetWeatherForDaytime((ushort)territory, (int)(p - now));
            names.Add(sheet.TryGetRow(id, out var row) ? row.Name.ExtractText() : id.ToString());
        }
        return names;
    }

    /// <summary>Each weather's share of the next ~37 hours on a moon (name → fraction): the baseline to compare the
    /// weather that Red Alerts replace against.</summary>
    public static unsafe Dictionary<string, double> Shares(uint territory)
    {
        var shares = new Dictionary<string, double>();
        var wm = FFXIVClientStructs.FFXIV.Client.Game.WeatherManager.Instance();
        if (wm == null)
            return shares;
        var sheet = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Weather>();
        for (var i = 0; i < LookAheadPeriods; i++)
        {
            var id = wm->GetWeatherForDaytime((ushort)territory, i);
            var name = sheet.TryGetRow(id, out var row) ? row.Name.ExtractText() : id.ToString();
            shares[name] = shares.GetValueOrDefault(name) + 1.0 / LookAheadPeriods;
        }
        foreach (var k in shares.Keys.ToList())
            shares[k] = Math.Round(shares[k], 3);
        return shares;
    }

    /// <summary>Tooltip lines for a weather mission: on now (until when) or next, and the ones after.</summary>
    public static List<string> TooltipLines(CosmicHelper.CosmicInfo m)
    {
        var lines = new List<string> { $"Needs {System.Text.RegularExpressions.Regex.Replace(m.Weather.ToString(), "(?<!^)([A-Z])", " $1")} weather" };
        var windows = Windows(m);
        if (windows.Count == 0)
        {
            lines.Add($"Not in the next {LookAheadPeriods * PeriodSeconds / 3600} hours");
            return lines;
        }
        var now = DateTime.UtcNow;
        var first = windows[0];
        lines.Add(first.From <= now
            ? $"On now, until {RedAlerts.Clock(first.To)} ({RedAlerts.Span(first.To)} left)"
            : $"Next: {RedAlerts.Clock(first.From)}–{RedAlerts.Clock(first.To)} (in {RedAlerts.Span(first.From)})");
        var later = windows.Skip(1).Take(3).Select(w => (w.From - now).TotalHours >= 20
            ? $"{w.From.ToLocalTime():ddd} {RedAlerts.Clock(w.From)}" : RedAlerts.Clock(w.From)).ToList();
        if (later.Count > 0)
            lines.Add("Then: " + string.Join(", ", later));
        lines.Add("Local time. The mission comes up on the board while its weather is on (not during a Red Alert).");
        return lines;
    }

    /// <summary>Moon-choice weight for an ungolded weather mission: 1 if its weather is on or starts within 30 min,
    /// 0.5 within 70 min, 0.25 later in the forecast, 0.1 not in it.</summary>
    public static double GoldWeight(CosmicHelper.CosmicInfo m)
    {
        if (NextStart(m) is not { } t)
            return 0.1;
        var minutes = (t - DateTime.UtcNow).TotalMinutes;
        return minutes <= 30 ? 1 : minutes <= 70 ? 0.5 : 0.25;
    }
}
