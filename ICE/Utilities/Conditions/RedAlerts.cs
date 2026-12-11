using ECommons.GameHelpers;
using ICE.ConfigFiles;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.Dailies;
using System.Collections.Generic;

namespace ICE.Utilities.Conditions;

/// <summary>
/// Red Alert tracker and forecast. Red Alerts are per world and moon (every instance at once), announced 5 minutes
/// ahead, 20 minutes long. Seen 4.2–5.6 hours apart (longer than the 3.75–4.75 players usually quote), and the
/// same weather can come twice in a row (another variant). The moon's Mech Op schedule skips the op slots an upcoming
/// Red Alert will take, ~10–20 minutes before its announcement, so reading it pins the next start to a ~20-minute
/// window (<see cref="NoteOpSchedule"/>). The game only shows the moon you're on, so Perigee remembers what it sees:
/// each moon's last Red Alert start (from the announcement's end time), its weather and variant (from the critical
/// missions on the board), and how long you've been on the moon since without one ("quiet until"), which pushes the
/// next window later. Kept per world in the config, so every character on the world adds to it.
/// From that: whether one is on now, when the next is likely, and how likely a given critical mission is to come up
/// within a time — used by moon choice (Gold Completion criticals) and Red Alert hops (GoldHop).
/// </summary>
public static class RedAlerts
{
    public const double DurationMinutes = 20, WarningMinutes = 5;
    // Interval model (hours since the last start), from the logs (24 clean gaps, 3.72–5.85 h, mean 4.6): 5% in
    // 3.5–3.7, 90% in 3.7–5.9, 5% in 5.9–6.5. Retune as more gaps come in.
    public const double RareMin = 3.5, LikelyMin = 3.7, LikelyMax = 5.9, RareMax = 6.5;
    /// <summary>Base rate when nothing is known: one start per ~4.6 hours.</summary>
    public const double MeanHours = 4.6;
    private const string Tag = "[Red Alerts]";

    // ---------- which weather / variant each critical mission belongs to (map keys, as in RedAlert_Selection) ----------

    public record Kind(uint Territory, string Weather, int Variant);

    private static Dictionary<uint, Kind>? _byMapKey;

    /// <summary>Critical mission map key → the Red Alert it comes with. α / β are its two mission areas.</summary>
    public static IReadOnlyDictionary<uint, Kind> ByMapKey => _byMapKey ??= BuildKeys();

    private static Dictionary<uint, Kind> BuildKeys()
    {
        var d = new Dictionary<uint, Kind>();
        void Add(uint territory, string weather, int variant, params uint[] keys)
        {
            foreach (var k in keys)
                d[k] = new Kind(territory, weather, variant);
        }
        var s = CosmicMoonRegistry.Sinus.TerritoryId;
        Add(s, "Astromagnetic Storm", 1, 40, 41);
        Add(s, "Astromagnetic Storm", 2, 38, 39);
        Add(s, "Meteor Shower", 1, 42, 43);
        Add(s, "Meteor Shower", 2, 44, 45);
        Add(s, "Sporing Mist", 1, 48, 49);
        Add(s, "Sporing Mist", 2, 46, 47);
        var p = CosmicMoonRegistry.Phaenna.TerritoryId;
        Add(p, "Thunderstorms", 1, 83, 84);
        Add(p, "Thunderstorms", 2, 85, 86);
        Add(p, "Annealing Winds", 1, 87, 88);
        Add(p, "Annealing Winds", 2, 89, 90);
        Add(p, "Glass Rain", 1, 91, 92);
        Add(p, "Glass Rain", 2, 93, 94);
        var o = CosmicMoonRegistry.Oizys.TerritoryId;
        Add(o, "Gravitational Anomaly", 1, 101, 102);
        Add(o, "Bubble Bloom", 1, 103, 104);
        Add(o, "Gale Force", 1, 105, 106);
        Add(o, "Gale Force", 2, 107, 108);
        var a = CosmicMoonRegistry.Auxesia.TerritoryId;
        Add(a, "Auroral Flare", 1, 185, 186);
        Add(a, "Auroral Flare", 2, 187, 188);
        Add(a, "Floracane", 1, 189, 190);
        Add(a, "Floracane", 2, 191, 192);
        return d;
    }

    public static List<string> WeathersOn(uint territory)
        => ByMapKey.Values.Where(k => k.Territory == territory).Select(k => k.Weather).Distinct().ToList();

    public static int VariantsOf(uint territory, string weather)
        => ByMapKey.Values.Where(k => k.Territory == territory && k.Weather == weather).Select(k => k.Variant).Distinct().Count();

    public static Kind? KindOf(CosmicHelper.CosmicInfo m)
        => m.IsCritical && ByMapKey.TryGetValue((uint)m.Critical_MapKey, out var k) ? k : null;

    // ---------- records (per world and moon) ----------

    private static uint World => Player.Available ? Player.CurrentWorld.RowId : 0;
    private static string Key(uint world, uint territory) => $"{world}:{territory}";

    public static Config.RedAlertRecord? Get(uint territory, uint? world = null)
    {
        var w = world ?? World;
        return w != 0 && C.Perigee_RedAlerts.TryGetValue(Key(w, territory), out var r) ? r : null;
    }

    private static Config.RedAlertRecord GetOrAdd(uint world, uint territory)
    {
        var key = Key(world, territory);
        if (!C.Perigee_RedAlerts.TryGetValue(key, out var r))
            C.Perigee_RedAlerts[key] = r = new Config.RedAlertRecord();
        return r;
    }

    /// <summary>Forget what's known for this world (debug).</summary>
    public static void ForgetWorld()
    {
        var prefix = $"{World}:";
        foreach (var k in C.Perigee_RedAlerts.Keys.Where(k => k.StartsWith(prefix)).ToList())
            C.Perigee_RedAlerts.Remove(k);
        C.Save();
    }

    // ---------- watching the moon you're on ----------

    private static DateTime _quietSavedAt = DateTime.MinValue;

    /// <summary>From the framework tick, on a moon. Cheap: every 2 seconds.</summary>
    public static void Tick()
    {
        if (!EzThrottler.Throttle("Perigee: Red Alert watch", 2000))
            return;
        try
        {
            var territory = Player.Territory.RowId;
            var world = World;
            if (world == 0 || !CosmicMoonRegistry.ByTerritoryId.ContainsKey(territory))
                return;
            var info = CosmicHandler.EventInfo();
            var now = DateTime.UtcNow;
            var rec = GetOrAdd(world, territory);

            if (info is { } ev && ev.wksEvent is CosmicHandler.WKSEvents.RedAlert_Incoming or CosmicHandler.WKSEvents.RedAlert_Progressing)
            {
                var end = ev.timer > 0 ? DateTimeOffset.FromUnixTimeSeconds(ev.timer).UtcDateTime : (DateTime?)null;
                var left = end - now;
                DateTime start;
                bool exact;
                if (ev.wksEvent == CosmicHandler.WKSEvents.RedAlert_Incoming)
                {
                    exact = left is { } l && l > TimeSpan.Zero && l <= TimeSpan.FromMinutes(WarningMinutes + 5);
                    start = exact ? end!.Value : now.AddMinutes(WarningMinutes);
                }
                else
                {
                    exact = left is { } l && l > TimeSpan.Zero && l <= TimeSpan.FromMinutes(DurationMinutes + 5);
                    start = exact ? end!.Value.AddMinutes(-DurationMinutes) : now;
                }
                var kind = ev.wksEvent == CosmicHandler.WKSEvents.RedAlert_Progressing ? KindOnBoard() : null;
                NoteStart(rec, territory, start, exact, kind, ev.wksEvent.ToString(), ev.timer);
            }
            else if (rec.LastStartUtc is not { } last || now > last.AddMinutes(DurationMinutes))
            {
                // Keep the later of the two: the Mech Op schedule can already rule out an alert past now (op not
                // skipped → quiet until slot + 10), and overwriting it made the outlook jump every tick.
                if (rec.QuietUntilUtc is not { } q || q < now)
                    rec.QuietUntilUtc = now;
                if ((DateTime.Now - _quietSavedAt).TotalSeconds > 120)
                {
                    _quietSavedAt = DateTime.Now;
                    C.SaveDebounced();
                }
            }
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("Perigee: Red Alert watch error", 60_000))
                IceLogging.Error($"Red Alert watch: {ex.Message}", Tag);
        }
    }

    /// <summary>The Red Alert on now, from the critical missions on the boards.</summary>
    private static Kind? KindOnBoard()
    {
        if (!DailiesMissionState.TryRead(out var boards))
            return null;
        foreach (var jm in boards.Values)
            foreach (var id in jm.Critical)
                if (CosmicHelper.SheetMissionDict.TryGetValue(id, out var m) && KindOf(m) is { } k)
                    return k;
        return null;
    }

    private static void NoteStart(Config.RedAlertRecord rec, uint territory, DateTime start, bool exact, Kind? kind, string state, uint timer)
    {
        var moon = CosmicMoonRegistry.GetDisplayName(territory);
        if (rec.LastStartUtc is { } last && Math.Abs((start - last).TotalMinutes) < 40)
        {
            // The same Red Alert: refine the start and fill in the weather once the criticals are up.
            var changed = false;
            if (exact && !rec.LastStartExact)
            {
                rec.LastStartUtc = start;
                rec.LastStartExact = true;
                changed = true;
            }
            if (kind != null && (rec.LastWeather != kind.Weather || rec.LastVariant != kind.Variant))
            {
                rec.LastWeather = kind.Weather;
                rec.LastVariant = kind.Variant;
                changed = true;
                IceLogging.Info($"{moon}: this Red Alert is {kind.Weather} {kind.Variant}", Tag);
                ConditionsLog.Write("ra_kind", ("raMoon", moon), ("weather", kind.Weather), ("variant", kind.Variant),
                    ("previousWeather", rec.PreviousWeather), ("repeat", rec.PreviousWeather == kind.Weather));
            }
            if (changed)
                C.SaveDebounced();
            return;
        }

        // Conditions log: where this start landed against the forecast made just before it.
        var before = For(territory, TimeSpan.FromMinutes(30));
        ConditionsLog.Write("ra_start", ("raMoon", moon), ("start", start.ToString("o")), ("exact", exact), ("state", state),
            ("timer", timer), ("kindKnown", kind != null), ("weather", kind?.Weather), ("variant", kind?.Variant),
            ("prevStart", rec.LastStartUtc?.ToString("o")), ("prevExact", rec.LastStartExact), ("prevWeather", rec.LastWeather),
            ("gapHours", rec.LastStartUtc is { } ps ? (double?)Math.Round((start - ps).TotalHours, 3) : null),
            ("quietUntil", rec.QuietUntilUtc?.ToString("o")),
            ("forecastState", before.State.ToString()), ("forecastFrom", before.LikelyFromUtc?.ToString("o")),
            ("forecastTo", before.LikelyToUtc?.ToString("o")), ("forecastChance30", Math.Round(before.ChanceSoon, 3)),
            ("minutesOnMoon", ConditionsWatch.MinutesOn(territory)),
            // Which weather this Red Alert replaces (scheduled weather over its first 20 minutes), and each weather's
            // share of the next ~37 hours on this moon, to test whether alerts land on rare weather more than chance.
            ("replacedWeather", WeatherOutlook.Scheduled(territory, start, start.AddMinutes(20))),
            ("weatherShares", WeatherOutlook.Shares(territory)));

        string interval = "";
        if (rec.LastStartUtc is { } prev)
        {
            var hours = (start - prev).TotalHours;
            // Only gaps too short to hide a missed Red Alert in between (two intervals are at least ~7.5 h) teach the interval.
            if (hours >= 2.5 && hours <= 7.4)
            {
                rec.IntervalsHours.Add(Math.Round(hours, 3));
                if (rec.IntervalsHours.Count > 30)
                    rec.IntervalsHours.RemoveAt(0);
            }
            interval = $", {hours:0.00} h after the last one";
        }
        rec.PreviousWeather = rec.LastWeather;
        rec.LastStartUtc = start;
        rec.LastStartExact = exact;
        rec.LastWeather = kind?.Weather ?? "";
        rec.LastVariant = kind?.Variant ?? 0;
        rec.QuietUntilUtc = null;
        rec.PredictedFromUtc = rec.PredictedToUtc = rec.PredictedAtUtc = null;
        rec.Seen++;
        C.SaveDebounced();

        var text = $"{moon}: Red Alert {(state.Contains("Incoming") ? "announced" : "on")}, starts {start.ToLocalTime():HH:mm}{(exact ? "" : " (about)")}{interval}" +
                   (kind != null ? $" — {kind.Weather} {kind.Variant}" : "") + $" [state {state}, end time {timer}]";
        IceLogging.Info(text, Tag);
        DailiesLog.Write("red alert", text);
    }

    // ---------- forecast ----------

    /// <summary>Share of Red Alert intervals at most <paramref name="hours"/> long (the model above).</summary>
    public static double Cdf(double hours)
    {
        if (hours <= RareMin) return 0;
        if (hours <= LikelyMin) return 0.05 * (hours - RareMin) / (LikelyMin - RareMin);
        if (hours <= LikelyMax) return 0.05 + 0.90 * (hours - LikelyMin) / (LikelyMax - LikelyMin);
        if (hours <= RareMax) return 0.95 + 0.05 * (hours - LikelyMax) / (RareMax - LikelyMax);
        return 1;
    }

    public enum State { Unknown, Active, Waiting, Overdue }

    /// <param name="FromOps">The window comes from the moon's Mech Op schedule (tight), not the interval model.</param>
    public record Outlook(uint Territory, string Moon, State State, DateTime? ActiveEndsUtc, string ActiveWeather,
        DateTime? EarliestUtc, DateTime? LikelyFromUtc, DateTime? LikelyToUtc, double ChanceSoon, List<string> NextWeathers,
        Config.RedAlertRecord? Record, bool FromOps = false);

    /// <summary>A moon's Red Alert outlook: on now, or when the next starts and the chance it starts within
    /// <paramref name="horizon"/>. Unknown (never seen) and Overdue (past 5.5 h unseen: one was likely missed) use the
    /// base rate.</summary>
    public static Outlook For(uint territory, TimeSpan horizon, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var rec = Get(territory);
        var moon = CosmicMoonRegistry.GetDisplayName(territory);
        var weathers = WeathersOn(territory);
        var baseRate = Math.Min(1, horizon.TotalHours / MeanHours);
        var lastStart = rec?.LastStartUtc ?? DateTime.MinValue;
        if (lastStart != DateTime.MinValue && now < lastStart.AddMinutes(DurationMinutes) && now >= lastStart.AddMinutes(-WarningMinutes))
            return new(territory, moon, State.Active, lastStart.AddMinutes(DurationMinutes), rec!.LastWeather, null, null, null, 1, weathers, rec);

        // The Mech Op schedule pinned the next start to a window: chance it starts within the horizon, evenly over
        // what's left of the window. Works even on a moon whose last alert was never seen.
        if (rec?.PredictedFromUtc is { } pf && rec.PredictedToUtc is { } pt && pt > now && pf > lastStart.AddMinutes(30))
        {
            var from = pf > now ? pf : now;
            var span = Math.Max(1, (pt - from).TotalMinutes);
            var inHorizon = Math.Max(0, ((now + horizon < pt ? now + horizon : pt) - from).TotalMinutes);
            return new(territory, moon, State.Waiting, null, "", pf, pf, pt, Math.Clamp(inHorizon / span, 0, 1), weathers, rec, true);
        }

        if (rec?.LastStartUtc is not { } last)
            return new(territory, moon, State.Unknown, null, "", null, null, null, baseRate, weathers, rec);


        // Next start is after max(now, quiet + warning) — a quiet stretch on the moon means no announcement then.
        var floor = now;
        if (rec.QuietUntilUtc is { } q && q > last && q.AddMinutes(WarningMinutes) > floor)
            floor = q.AddMinutes(WarningMinutes);
        var lo = (floor - last).TotalHours;
        // The same weather can come twice in a row (e.g. Auroral Flare, then Auroral Flare 2), so all of them.
        var next = weathers;
        var fLo = Cdf(lo);
        if (fLo >= 0.999)
            return new(territory, moon, State.Overdue, null, "", null, null, null, baseRate, weathers, rec);

        var hi = (now + horizon - last).TotalHours;
        var chance = hi <= lo ? 0 : (Cdf(hi) - fLo) / (1 - fLo);
        DateTime At(double h) => last.AddHours(h);
        var earliest = At(Math.Max(lo, RareMin));
        var likelyFrom = At(Math.Max(lo, LikelyMin));
        var likelyTo = At(Math.Max(lo, LikelyMax));
        return new(territory, moon, State.Waiting, null, "", earliest, likelyFrom, likelyTo, Math.Clamp(chance, 0, 1), next, rec);
    }

    /// <summary>How long before a skipped op slot its Red Alert can start (logged: up to 9 minutes).</summary>
    private const double SkippedSlotEarliest = 10;

    /// <summary>
    /// From MechOps.Tick, on the moon you're on, with the game's next op start: Mech Ops pause for a Red Alert — an op
    /// slot S is skipped when the alert (from its 5-minute warning to its end) overlaps S's pilot sign-up through its
    /// 10 minutes, i.e. [S − 3:15, S + 10]. So if the next op skips the first upcoming slot S1, an alert starts around
    /// it; if it doesn't, none starts before S1 + 15 (kept as "quiet until" S1 + 10). Not while an alert is on or
    /// announced, nor within the shortest gap after the last start (ops resuming after an alert skip a slot too). The
    /// rule isn't exact: logged starts ran from S1 − 9 to S1 + 7 (an op already running when the alert was announced
    /// wasn't cancelled), so the window is [max(S1 − 10, now + 5), min(S1 + 15, next − 23:15)].
    /// </summary>
    public static void NoteOpSchedule(uint territory, DateTime nextOpUtc)
    {
        var world = World;
        if (world == 0)
            return;
        var now = DateTime.UtcNow;
        var rec = GetOrAdd(world, territory);
        if (rec.LastStartUtc is { } last && now < last.AddMinutes(DurationMinutes) && now >= last.AddMinutes(-WarningMinutes - 1))
            return; // an alert is on / announced: its slots are taken, nothing new to learn
        if (rec.LastStartUtc is { } prev && now < prev.AddHours(RareMin))
            return; // too soon after the last one for another; a skipped slot here is the last alert's aftermath
        var slot = MechOps.NextSlotAfter(now);
        if (nextOpUtc <= slot.AddSeconds(30))
        {
            var quiet = slot.AddMinutes(10);
            if (rec.QuietUntilUtc is not { } q || q < quiet)
                rec.QuietUntilUtc = quiet;
            if (rec.PredictedToUtc is { } oldTo && oldTo < slot.AddMinutes(15))
                rec.PredictedFromUtc = rec.PredictedToUtc = rec.PredictedAtUtc = null; // that window can't hold anymore
            return;
        }
        var from = slot.AddMinutes(-SkippedSlotEarliest);
        if (from < now.AddMinutes(WarningMinutes))
            from = now.AddMinutes(WarningMinutes);
        var to = slot.AddMinutes(15);
        var byNext = nextOpUtc.AddSeconds(-(23 * 60 + 15));
        if (byNext < to)
            to = byNext;
        if (to < from)
            return;
        if (rec.PredictedToUtc == to && rec.PredictedFromUtc is not null)
        {
            // Same window; only its start moved up with "not announced yet, so not before now + 5". Keep it current
            // without logging or saving every tick (it was logging every 5 seconds).
            rec.PredictedFromUtc = from;
            return;
        }
        rec.PredictedFromUtc = from;
        rec.PredictedToUtc = to;
        rec.PredictedAtUtc = now;
        C.SaveDebounced();
        var moon = CosmicMoonRegistry.GetDisplayName(territory);
        IceLogging.Info($"{moon}: Mech Op schedule skips {slot.ToLocalTime():HH:mm} (next op {nextOpUtc.ToLocalTime():HH:mm}) → Red Alert expected {from.ToLocalTime():HH:mm}–{to.ToLocalTime():HH:mm}", Tag);
        ConditionsLog.Write("ra_predict", ("raMoon", moon), ("skippedSlot", slot.ToString("o")), ("nextOp", nextOpUtc.ToString("o")),
            ("from", from.ToString("o")), ("to", to.ToString("o")), ("prevStart", rec.LastStartUtc?.ToString("o")));
    }

    /// <summary>
    /// How likely a critical mission is to be up within <paramref name="horizon"/> (and still running long enough to
    /// do it): the Red Alert on now if it's this one's, else the chance the next starts in time × the chance it's this
    /// weather (not the last one's) × this variant. 0 for a non-critical.
    /// </summary>
    public static double ChanceFor(CosmicHelper.CosmicInfo m, TimeSpan horizon)
    {
        if (KindOf(m) is not { } kind)
            return 0;
        var o = For(kind.Territory, horizon);
        var variants = Math.Max(1, VariantsOf(kind.Territory, kind.Weather));
        if (o.State == State.Active)
        {
            if (o.ActiveEndsUtc is { } e && (e - DateTime.UtcNow).TotalMinutes < 8)
                return 0;
            if (o.ActiveWeather.Length == 0) // on, but its weather isn't known yet
                return 1.0 / Math.Max(1, WeathersOn(kind.Territory).Count) / variants;
            if (o.ActiveWeather != kind.Weather)
                return 0;
            var variant = o.Record?.LastVariant ?? 0;
            return variant == 0 ? 1.0 / variants : variant == kind.Variant ? 1 : 0;
        }
        if (!o.NextWeathers.Contains(kind.Weather))
            return 0;
        return o.ChanceSoon / Math.Max(1, o.NextWeathers.Count) / variants;
    }

    /// <summary>"1 h 05", "12 min" from now (0 min when past).</summary>
    public static string Span(DateTime utc)
    {
        var d = utc - DateTime.UtcNow;
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        return d.TotalHours >= 1 ? $"{(int)d.TotalHours}h {d.Minutes:00}m"
             : d.TotalMinutes >= 1 ? $"{(int)d.TotalMinutes}m"
             : $"{(int)d.TotalSeconds}s"; // under a minute: seconds, not "0m"
    }

    /// <summary>Local clock time, "2:10 AM".</summary>
    public static string Clock(DateTime utc) => utc.ToLocalTime().ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The info panel's line for a moon, without its name. Red Alerts run on real time (an Eorzea day is 70 minutes,
    /// so a 4-hour window is days of Eorzea time): local clock times, with a countdown.
    /// </summary>
    public static string Short(Outlook o)
    {
        switch (o.State)
        {
            case State.Active:
                var start = o.ActiveEndsUtc!.Value.AddMinutes(-DurationMinutes);
                if (start > DateTime.UtcNow)
                    return $"announced, starts {Clock(start)} (in {Span(start)})";
                var w = o.ActiveWeather.Length > 0 ? $" ({o.ActiveWeather}{(o.Record?.LastVariant > 0 ? $" {o.Record.LastVariant}" : "")})" : "";
                return $"now{w}, until {Clock(o.ActiveEndsUtc.Value)} ({Span(o.ActiveEndsUtc.Value)} left)";
            case State.Waiting:
                var from = o.LikelyFromUtc!.Value;
                var to = o.LikelyToUtc!.Value;
                // A skipped Mech Op slot means an alert is coming (only an alert cancels an op), so no "est."/chance.
                if (o.FromOps)
                    return from <= DateTime.UtcNow
                        ? $"coming, starts by {Clock(to)} (in {Span(to)} max; Mech Op skipped)"
                        : $"coming, starts {Clock(from)}–{Clock(to)} (Mech Op skipped)";
                var ops = "";
                return from <= DateTime.UtcNow
                    ? $"est. now–{Clock(to)}{ops}; {o.ChanceSoon:P0} within 30m"
                    : $"est. {Clock(from)}–{Clock(to)} (in {Span(from)}){ops}";
            case State.Overdue:
                return $"unknown (last seen {(DateTime.UtcNow - o.Record!.LastStartUtc!.Value).TotalHours:0.0}h ago, likely missed one)";
            default:
                return "not seen";
        }
    }

    /// <summary>One line with the moon's name (chat, logs).</summary>
    public static string Text(Outlook o)
    {
        switch (o.State)
        {
            case State.Active:
                var w = o.ActiveWeather.Length > 0 ? $" — {o.ActiveWeather}{(o.Record?.LastVariant > 0 ? $" {o.Record.LastVariant}" : "")}" : "";
                return o.ActiveEndsUtc!.Value.AddMinutes(-DurationMinutes) > DateTime.UtcNow
                    ? $"{o.Moon}: Red Alert announced, starts in {Span(o.ActiveEndsUtc.Value.AddMinutes(-DurationMinutes))}"
                    : $"{o.Moon}: Red Alert now{w}, {Span(o.ActiveEndsUtc.Value)} left";
            case State.Waiting:
                var weathers = o.NextWeathers.Count > 0 ? $" ({string.Join(" / ", o.NextWeathers)})" : "";
                if (o.FromOps)
                    return $"{o.Moon}: Red Alert coming, starts by {Clock(o.LikelyToUtc!.Value)} (Mech Op skipped){weathers}";
                var window = o.LikelyFromUtc <= DateTime.UtcNow ? $"now to {Span(o.LikelyToUtc!.Value)}" : $"in {Span(o.LikelyFromUtc!.Value)} to {Span(o.LikelyToUtc!.Value)}";
                return $"{o.Moon}: next likely {window}{weathers}; {o.ChanceSoon:P0} within 30m";
            case State.Overdue:
                return $"{o.Moon}: last seen {(DateTime.UtcNow - o.Record!.LastStartUtc!.Value).TotalHours:0.0}h ago, one was likely missed — unknown";
            default:
                return $"{o.Moon}: no Red Alert seen yet on this world";
        }
    }
}
