using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Utilities.Conditions;

/// <summary>
/// For Gold Progress: among a class's ungolded missions that need a special condition (weather, an Eorzea-hour
/// window, a Red Alert), what's worth knowing within <see cref="HorizonHours"/>: the rarest condition that's on now or
/// starts within <see cref="NowMinutes"/> (doable now), and the rarest coming up at all (weather by how much of the
/// next ~37 hours it's on, timed by its share of the Eorzea day, Red Alerts rarest of all; ties: soonest).
/// Missions above the class's level are left out.
/// </summary>
internal static class ConditionSoon
{
    public const double HorizonHours = 3;
    public const double NowMinutes = 5;
    /// <summary>Real seconds per Eorzea hour (an Eorzea day is 70 minutes).</summary>
    private const double EorzeaHourSeconds = 175;

    public record Item(uint Id, CosmicHelper.CosmicInfo Mission, string Condition, DateTime FromUtc, DateTime ToUtc, double Rarity);

    /// <summary>At most two: the best doable now (with how many more are), then the rarest upcoming if different.
    /// <paramref name="keep"/>: only windows worth showing (Gold Progress: reachable, not too far out).</summary>
    public static List<(Item Item, int MoreNow)> Picks(IEnumerable<uint> ungolded, Func<Item, bool>? keep = null)
    {
        var all = Collect(ungolded).Where(i => keep == null || keep(i)).OrderBy(i => i.Rarity).ThenBy(i => i.FromUtc).ToList();
        var result = new List<(Item, int)>();
        var soon = DateTime.UtcNow.AddMinutes(NowMinutes);
        var now = all.Where(i => i.FromUtc <= soon).ToList();
        if (now.Count > 0)
            result.Add((now[0], now.Count - 1));
        if (all.Count > 0 && (now.Count == 0 || all[0].Id != now[0].Id))
            result.Add((all[0], 0));
        return result;
    }

    /// <summary>The soonest condition window (on now counts as now) among these missions, within the horizon.</summary>
    public static Item? Soonest(IEnumerable<uint> ids) => Collect(ids).OrderBy(i => i.FromUtc).FirstOrDefault();

    /// <summary>Every condition window among these missions within the horizon.</summary>
    public static List<Item> All(IEnumerable<uint> ids) => Collect(ids);

    public static Item? Pick(IEnumerable<uint> ungolded) => Collect(ungolded).OrderBy(i => i.Rarity).ThenBy(i => i.FromUtc).FirstOrDefault();

    private static List<Item> Collect(IEnumerable<uint> ungolded)
    {
        var now = DateTime.UtcNow;
        var horizon = now.AddHours(HorizonHours);
        var items = new List<Item>();
        foreach (var id in ungolded)
        {
            if (!CosmicHelper.SheetMissionDict.TryGetValue(id, out var m) || m.Jobs.Any(j => Player.GetLevel((Job)j) < m.Level))
                continue;
            if (m.IsWeather)
            {
                var windows = WeatherOutlook.Windows(m);
                var next = windows.FirstOrDefault(w => w.To > now);
                if (next.To == default || next.From > horizon)
                    continue;
                var share = windows.Sum(w => (w.To - w.From).TotalSeconds) / (WeatherOutlook.LookAheadPeriods * 1400.0);
                items.Add(new(id, m, WeatherName(m), next.From, next.To, share));
            }
            else if (m.IsTimed && ConditionsLog.EorzeaHour() is { } h)
            {
                double s = m.StartTime, e = m.EndTime;
                var length = (e - s + 24) % 24;
                var inWindow = s <= e ? h >= s && h < e : h >= s || h < e;
                DateTime from, to;
                if (inWindow)
                {
                    from = now;
                    to = now.AddSeconds((e - h + 24) % 24 * EorzeaHourSeconds);
                }
                else
                {
                    from = now.AddSeconds((s - h + 24) % 24 * EorzeaHourSeconds);
                    to = from.AddSeconds(length * EorzeaHourSeconds);
                }
                if (from > horizon)
                    continue;
                items.Add(new(id, m, $"ET {m.StartTime:D2}:00–{m.EndTime:D2}:00", from, to, length / 24));
            }
            else if (m.IsCritical && RedAlerts.KindOf(m) is { } kind)
            {
                var o = RedAlerts.For(kind.Territory, TimeSpan.FromHours(HorizonHours));
                if (RedAlerts.ChanceFor(m, TimeSpan.FromHours(HorizonHours)) <= 0)
                    continue;
                // Only a known alert (on, or pinned by the Mech Op schedule): the interval model is too loose to list.
                if (o.State == RedAlerts.State.Active && o.ActiveEndsUtc is { } end)
                    items.Add(new(id, m, $"Red Alert ({kind.Weather} {kind.Variant})", end.AddMinutes(-RedAlerts.DurationMinutes), end, 0.001));
                else if (o is { State: RedAlerts.State.Waiting, FromOps: true, LikelyFromUtc: { } f, LikelyToUtc: { } t } && f <= horizon)
                    items.Add(new(id, m, $"Red Alert ({kind.Weather} {kind.Variant}, if it's this one)", f, t.AddMinutes(RedAlerts.DurationMinutes), 0.002));
            }
        }
        return items;
    }

    /// <summary>Weather on at most this share of the next ~37 hours counts as rare (Red Alerts always do; timed
    /// windows come round every 70 minutes, so never).</summary>
    public const double RareWeatherShare = 0.15;

    public static bool IsRare(Item i) => i.Mission.IsCritical || (i.Mission.IsWeather && i.Rarity <= RareWeatherShare);

    /// <summary>"* in 1 h 09 (Moon Dust 6:10–6:33 AM) — Sinus: EX: …", or "now (Clouds until 6:33 AM) — …";
    /// "*" marks a rare condition.</summary>
    public static string Text(Item i)
    {
        // Timed missions show only the real-time window: the Eorzea hours don't help plan.
        var cond = i.Mission.IsTimed ? "" : i.Condition + " ";
        var text = i.FromUtc <= DateTime.UtcNow
            ? $"now ({cond}until {RedAlerts.Clock(i.ToUtc)})"
            : $"in {RedAlerts.Span(i.FromUtc)} ({cond}{RedAlerts.Clock(i.FromUtc)}–{RedAlerts.Clock(i.ToUtc)})";
        return $"{(IsRare(i) ? "* " : "")}{CosmicMoonRegistry.GetDisplayName(i.Mission.TerritoryId).Split(' ')[0]} {text} — {i.Mission.Name}";
    }

    public static string WeatherName(CosmicHelper.CosmicInfo m)
        => System.Text.RegularExpressions.Regex.Replace(m.Weather.ToString(), "(?<!^)([A-Z])", " $1");
}
