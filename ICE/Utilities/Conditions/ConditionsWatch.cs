using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.Dailies;
using System.Collections.Generic;

namespace ICE.Utilities.Conditions;

/// <summary>
/// Feeds the conditions log (only while it's on): arriving on / leaving a moon, every change of the moon's event state
/// (Red Alert, Mech Ops...), weather changes (with what the forecast said), provisional / sequential / critical missions
/// appearing and leaving the boards (with the Eorzea hour, the weather and whether the forecast / timed window said
/// they'd be up), and every 15 minutes each moon's Red Alert outlook — so predictions can be checked against what
/// actually happened. Every 5 seconds; cheap.
/// </summary>
public static class ConditionsWatch
{
    private static uint _territory;
    private static DateTime _arrivedUtc;
    private static int _state = -1;
    private static uint _weather;
    private static Dictionary<uint, DateTime>? _up; // special missions up → when first seen
    private static bool _sessionLogged;
    private static bool _loggedIn;
    private static DateTime _lastSeenUtc; // last tick with a character logged in

    public static DateTime ArrivedUtc => _arrivedUtc;

    /// <summary>Minutes since arriving on this moon (0 if the watch hasn't seen the arrival yet: it checks every 5 s).</summary>
    public static double MinutesOn(uint territory)
        => territory == _territory && _arrivedUtc != default ? Math.Round((DateTime.UtcNow - _arrivedUtc).TotalMinutes, 1) : 0;

    public static void Tick()
    {
        if (!ConditionsLog.Enabled || !EzThrottler.Throttle("Perigee: conditions watch", 5000))
            return;
        try
        {
            TickInner();
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("Perigee: conditions watch error", 60_000))
                IceLogging.Error($"[Conditions log] watch: {ex.Message}");
        }
    }

    private static void TickInner()
    {
        if (!Player.Available)
        {
            // Loading screens also hide the character for a few seconds: only 30 s+ counts as a logout.
            if (_loggedIn && _lastSeenUtc != default && (DateTime.UtcNow - _lastSeenUtc).TotalSeconds > 30)
            {
                _loggedIn = false;
                ConditionsLog.Write("logout", ("lastSeen", _lastSeenUtc.ToString("o")));
            }
            return;
        }
        if (!_loggedIn)
        {
            // Login (also after maintenance): how long since this client last saw a character, so a server restart's
            // effect on Red Alert timing can be lined up with the first alerts after it.
            _loggedIn = true;
            ConditionsLog.Write("login", ("minutesSinceLastSeen", _lastSeenUtc == default ? null : (double?)Math.Round((DateTime.UtcNow - _lastSeenUtc).TotalMinutes, 1)),
                ("outlook", CosmicMoonRegistry.All.ToDictionary(m => m.DisplayName, m => RaFields(m.TerritoryId))));
            _territory = 0; // log the next moon as an arrival
        }
        _lastSeenUtc = DateTime.UtcNow;
        if (!_sessionLogged)
        {
            _sessionLogged = true;
            ConditionsLog.Write("session",
                ("version", Svc.PluginInterface.Manifest.AssemblyVersion?.ToString()),
                ("mode", C.SelectedMode.ToString()),
                ("goldAllCrafters", C.Perigee_GoldAllCrafters), ("redAlertHop", C.Perigee_RedAlertHop));
        }

        var territory = Player.Territory.RowId;
        var onMoon = CosmicMoonRegistry.ByTerritoryId.ContainsKey(territory);
        if (territory != _territory)
        {
            if (_territory != 0 && CosmicMoonRegistry.ByTerritoryId.ContainsKey(_territory))
                ConditionsLog.Write("moon_leave", ("left", CosmicMoonRegistry.GetDisplayName(_territory)),
                    ("minutesThere", Math.Round((DateTime.UtcNow - _arrivedUtc).TotalMinutes, 1)));
            _territory = territory;
            _arrivedUtc = DateTime.UtcNow;
            _state = -1;
            _weather = 0;
            _up = null;
            if (onMoon)
                ConditionsLog.Write("moon_enter", ("ra", RaFields(territory)));
        }
        if (!onMoon || !PlayerHelper.IsInCosmicZone())
            return;

        WatchState();
        WatchWeather(territory);
        WatchBoards();

        if (EzThrottler.Throttle("Perigee: conditions outlook", 15 * 60_000))
            ConditionsLog.Write("ra_outlook", ("moons", CosmicMoonRegistry.All.ToDictionary(m => m.DisplayName, m => RaFields(m.TerritoryId))));
    }

    /// <summary>A moon's Red Alert outlook as plain fields.</summary>
    public static Dictionary<string, object?> RaFields(uint territory)
    {
        var o = RedAlerts.For(territory, TimeSpan.FromMinutes(30));
        var r = o.Record;
        return new Dictionary<string, object?>
        {
            ["state"] = o.State.ToString(),
            ["chance30"] = Math.Round(o.ChanceSoon, 3),
            ["likelyFrom"] = o.LikelyFromUtc?.ToString("o"),
            ["likelyTo"] = o.LikelyToUtc?.ToString("o"),
            ["lastStart"] = r?.LastStartUtc?.ToString("o"),
            ["lastExact"] = r?.LastStartExact,
            ["lastWeather"] = r?.LastWeather,
            ["quietUntil"] = r?.QuietUntilUtc?.ToString("o"),
            ["seen"] = r?.Seen,
        };
    }

    private static void WatchState()
    {
        if (CosmicHandler.EventInfo() is not { } ev)
            return;
        var state = (int)ev.wksEvent;
        if (state == _state)
            return;
        var prev = _state;
        _state = state;
        var end = ev.timer > 0 ? DateTimeOffset.FromUnixTimeSeconds(ev.timer).UtcDateTime : (DateTime?)null;
        ConditionsLog.Write("event_state", ("from", prev < 0 ? null : ((CosmicHandler.WKSEvents)prev).ToString()),
            ("fromRaw", prev), ("to", ev.wksEvent.ToString()), ("toRaw", state), ("timer", ev.timer),
            ("timerUtc", end?.ToString("o")), ("timerInSec", end is { } e ? (double?)Math.Round((e - DateTime.UtcNow).TotalSeconds) : null),
            ("atArrival", prev < 0));
    }

    private static void WatchWeather(uint territory)
    {
        var id = WeatherForecastHandler.GetCurrentWeatherId();
        if (id == 0 || id == _weather)
            return;
        var prev = _weather;
        _weather = id;
        var forecast = WeatherOutlook.Forecast(territory);
        ConditionsLog.Write("weather", ("from", prev == 0 ? null : WeatherName(prev)), ("to", WeatherName(id)), ("toId", id),
            ("forecastNow", forecast.Count > 0 ? forecast[0].Name : null),
            ("forecastNext", forecast.Count > 1 ? forecast[1].Name : null),
            ("forecastNextUtc", forecast.Count > 1 ? forecast[1].Time.ToString("o") : null),
            ("atArrival", prev == 0));
    }

    private static string WeatherName(uint id)
        => Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Weather>().TryGetRow(id, out var row) ? row.Name.ExtractText() : id.ToString();

    private static void WatchBoards()
    {
        if (!DailiesMissionState.TryRead(out var boards))
            return;
        var now = DateTime.UtcNow;
        var current = new Dictionary<uint, uint>(); // mission → board class
        foreach (var (job, jm) in boards)
            foreach (var id in jm.Provisional.Concat(jm.Sequential).Concat(jm.Critical))
                current.TryAdd(id, job);

        var et = ConditionsLog.EorzeaHour();
        var weatherName = _weather != 0 ? WeatherName(_weather) : null;
        if (_up == null)
        {
            _up = current.Keys.ToDictionary(id => id, _ => now);
            ConditionsLog.Write("board_snapshot", ("special", current.Keys.Select(id => Describe(id, et)).ToList()), ("weatherNow", weatherName));
            return;
        }
        foreach (var id in current.Keys.Where(id => !_up.ContainsKey(id)).ToList())
        {
            _up[id] = now;
            var f = new List<(string, object?)>(ConditionsLog.Mission(id)) { ("detail", Describe(id, et)), ("weatherNow", weatherName) };
            ConditionsLog.Write("board_up", f.ToArray());
        }
        foreach (var (id, since) in _up.Where(kv => !current.ContainsKey(kv.Key)).ToList())
        {
            _up.Remove(id);
            var golded = CosmicHandler.MissionStatus(id) == CosmicHelper.Status.Gold;
            var f = new List<(string, object?)>(ConditionsLog.Mission(id))
            {
                ("minutesUp", Math.Round((now - since).TotalMinutes, 1)), ("goldedNow", golded), ("weatherNow", weatherName),
            };
            ConditionsLog.Write("board_gone", f.ToArray());
        }
    }

    /// <summary>The mission's condition and whether it was predicted to be up now.</summary>
    private static Dictionary<string, object?> Describe(uint id, double? et)
    {
        var d = new Dictionary<string, object?> { ["id"] = id };
        if (!CosmicHelper.SheetMissionDict.TryGetValue(id, out var m))
            return d;
        d["name"] = m.Name;
        d["kind"] = ConditionsLog.Kind(m);
        d["jobs"] = string.Join("/", m.Jobs.Select(j => ((Job)j).ToString()));
        d["golded"] = CosmicHandler.MissionStatus(id) == CosmicHelper.Status.Gold;
        if (m.IsTimed)
        {
            d["window"] = $"{m.StartTime}-{m.EndTime}";
            if (et is { } h)
            {
                double s = m.StartTime, e = m.EndTime;
                d["etInWindow"] = s <= e ? h >= s && h < e : h >= s || h < e;
            }
        }
        if (m.IsWeather)
        {
            d["needsWeather"] = m.Weather.ToString();
            d["forecastSaysOn"] = WeatherOutlook.OnNow(m);
        }
        if (m.IsCritical && RedAlerts.KindOf(m) is { } k)
            d["redAlert"] = $"{k.Weather} {k.Variant}";
        if (m.IsSequence)
            d["after"] = m.PreviousMissionId;
        return d;
    }
}
