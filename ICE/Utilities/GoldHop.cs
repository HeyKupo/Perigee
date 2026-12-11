using ECommons.GameHelpers;
using ICE.Utilities.Conditions;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.Dailies;
using System.Collections.Generic;

namespace ICE.Utilities;

/// <summary>
/// Gold Completion moon hopping: when nothing worth doing is on this moon's board, go where a visit is most likely to
/// bring something, instead of rerolling by abandoning or waiting. Each other moon is scored by what a visit would give
/// right now: a wanted mission's weather / timed window opening there within minutes (the most), a stale Red Alert
/// prediction on a moon with critical missions you need (a visit reads its Mech Op schedule, which pins the next alert),
/// and a board not seen for a while with wanted missions that need no condition (it changes over time). Hop to the
/// best one if it clears <see cref="MinValue"/>; otherwise stay (ICE's usual wait / reroll). A moon just seen scores
/// low, so it doesn't bounce; missions the pool skips (EX+ chains without a crystal) never count. Each hop is logged
/// with its reason. Hops don't reset gold chains.
/// </summary>
internal static class GoldHop
{
    private const string Tag = "[Gold Completion: hop]";
    /// <summary>Hop only for at least this much (see Score).</summary>
    public const double MinValue = 2;
    /// <summary>A window opening within this long counts (go just before it, not early).</summary>
    private static readonly TimeSpan WindowLead = TimeSpan.FromMinutes(8);
    /// <summary>Stay when a wanted window opens here within this long.</summary>
    private static readonly TimeSpan StayForWindow = TimeSpan.FromMinutes(15);
    /// <summary>At least this long on a moon before a board / intel hop (window hops aside).</summary>
    private static readonly TimeSpan MinStay = TimeSpan.FromMinutes(3);
    private static int _hops;
    /// <summary>Last hop (conditions log: how long until the first pick after it).</summary>
    public static DateTime LastHopUtc { get; private set; } = DateTime.MinValue;
    public static string LastHopKind { get; private set; } = "";
    /// <summary>When each moon's board was last seen this session.</summary>
    private static readonly Dictionary<uint, DateTime> _lastSeen = new();
    /// <summary>Start of the current run (every moon not seen since counts as stale).</summary>
    private static DateTime _runStartUtc = DateTime.MinValue;
    /// <summary>When the current sweep started (null = none).</summary>
    private static DateTime? _sweepFromUtc;
    private static bool _sweepEndDone;
    /// <summary>A moon's data counts as stale after this long (one Mech Op cycle).</summary>
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(20);
    /// <summary>Sweep only while the next wanted window is at least this far off (a loop of hops takes a minute or two).</summary>
    private static readonly TimeSpan SweepMinLead = TimeSpan.FromMinutes(4);
    /// <summary>A sweep skips moons seen this recently before it started.</summary>
    private static readonly TimeSpan SweepSkipFresh = TimeSpan.FromMinutes(5);
    /// <summary>Give a sweep up after this long (the regular scoring takes over).</summary>
    private static readonly TimeSpan SweepFor = TimeSpan.FromMinutes(10);
    /// <summary>Hop checks run this often during a sweep (30 s otherwise): each arrival only needs a look at the board.</summary>
    private const int SweepCheckMs = 8_000;

    /// <summary>On Start: a new run; every moon not seen since counts as stale.</summary>
    public static void StartRun()
    {
        _runStartUtc = DateTime.UtcNow;
        _sweepFromUtc = null;
        Reset();
    }

    /// <summary>On Start and whenever a mission is taken (the board here was just seen).</summary>
    public static void Reset()
    {
        _hops = 0;
        NoteHere();
    }

    private static void NoteHere()
    {
        if (CosmicMoonRegistry.ByTerritoryId.ContainsKey(Player.Territory.RowId))
            _lastSeen[Player.Territory.RowId] = DateTime.UtcNow;
    }

    /// <summary>
    /// An ungolded sequential on this moon's board (level allowing, not stopped): its name, or null. Someone golded its
    /// spawner to bring it up, so neither hop leaves it behind. It does survive travel, but for how long isn't known.
    /// </summary>
    public static string? SequentialUpHere()
    {
        if (!DailiesMissionState.TryRead(out var boards))
            return null;
        var cid = (ulong)Player.CID;
        foreach (var id in boards.Values.SelectMany(jm => jm.Sequential))
            if (CosmicHelper.SheetMissionDict.TryGetValue(id, out var m)
                && CosmicHandler.MissionStatus(id) != CosmicHelper.Status.Gold && !GoldRecord.Stopped(cid, id)
                && m.Jobs.All(j => Player.GetLevel((Job)j) >= m.Level))
                return m.Name;
        return null;
    }

    /// <summary>A mission here whose condition is on right now (it would be on the board if the board had rolled it).</summary>
    private static bool OnNowHere(uint id) =>
        ConditionSoon.Soonest(new[] { id }) is { } c && c.FromUtc <= DateTime.UtcNow;

    /// <summary>What a visit to a moon would give now, and why.</summary>
    private record Score(uint Territory, string Moon, double Value, string Kind, string Why);

    /// <summary>True when a hop was queued (the run goes back to Start and checks again on arrival).</summary>
    public static bool TryHop()
    {
        if (MoonTravel.Busy || !EzThrottler.Throttle("Gold Completion: hop check", _sweepFromUtc != null ? SweepCheckMs : 30_000))
            return false;
        var here = Player.Territory.RowId;
        NoteHere();
        if (SequentialUpHere() is { } seq)
        {
            if (EzThrottler.Throttle("Gold Completion: stay for sequential", 120_000))
            {
                IceLogging.Info($"Staying: ungolded sequential up here ({seq})", Tag);
                ConditionsLog.Write("hop_skip", ("why", "ungolded sequential up here"), ("mission", seq));
            }
            return false;
        }
        var cid = (ulong)Player.CID;
        var pool = GoldPool.Active;
        var crystals = pool ? GoldPool.Crystals() : new HashSet<uint>();
        var job = Mission_Settings.SelectedJob;
        // A wanted gathering mission up here waiting only for GP to refill (see GpWait): stay for a short wait; a long
        // one leaves time for the rest (a moon check, another moon's window).
        if (GpWait.Remaining() is var gp && gp > TimeSpan.Zero && gp < GpWait.HandBackAfter
            && DailiesMissionState.TryRead(out var gpBoards)
            && gpBoards.Values.SelectMany(jm => jm.Basic.Concat(jm.Provisional).Concat(jm.Sequential).Concat(jm.Critical))
                .Any(id => CosmicHelper.SheetMissionDict.TryGetValue(id, out var gm) && GpWait.NeedsGp(gm)
                    && (pool ? GoldPool.WantsOrSpawns(cid, id, gm, crystals) : Needed(cid, id, gm, false, crystals, job))))
        {
            if (EzThrottler.Throttle("Gold Completion: stay for GP", 60_000))
            {
                IceLogging.Info($"Staying: a gathering mission is up here, GP refills in {RedAlerts.Span(DateTime.UtcNow + gp)}", Tag);
                ConditionsLog.Write("hop_skip", ("why", "gathering mission up here, waiting for GP"), ("seconds", (int)gp.TotalSeconds));
            }
            return false;
        }
        // What the run would take (wanted, or a golded mission that brings a wanted one up), by moon.
        var wanted = CosmicHelper.SheetMissionDict
            .Where(kv => pool ? GoldPool.WantsOrSpawns(cid, kv.Key, kv.Value, crystals) : Needed(cid, kv.Key, kv.Value, false, crystals, job))
            .GroupBy(kv => kv.Value.TerritoryId).ToDictionary(g => g.Key, g => g.ToList());

        // A Red Alert likely here soon with criticals you still need, or a wanted window opening here soon: stay.
        var hereRa = ExpectedCriticals(here, RedAlertHorizon, out var hereCount);
        if (hereCount > 0 && (hereRa.Outlook.State == RedAlerts.State.Active || hereRa.Outlook.ChanceSoon >= RedAlertHopChance))
        {
            IceLogging.Info($"Not hopping: {RedAlerts.Text(hereRa.Outlook)}, {hereCount} critical(s) you need", Tag);
            ConditionsLog.Write("hop_skip", ("why", "red alert likely here"), ("expected", Math.Round(hereRa.Expected, 3)),
                ("criticals", hereCount), ("ra", ConditionsWatch.RaFields(here)));
            return false;
        }
        if (TrySweep(here, wanted))
            return true;

        // Only a window that hasn't opened yet: one that's already on here without its mission on the board is no reason
        // to stay (the pick would have taken it), and staying for it left the run idle for the whole window.
        if (wanted.TryGetValue(here, out var hereWanted)
            && ConditionSoon.Soonest(hereWanted.Select(kv => kv.Key).Where(id => !OnNowHere(id))) is { } soonHere
            && soonHere.FromUtc > DateTime.UtcNow && soonHere.FromUtc <= DateTime.UtcNow + StayForWindow
            && BetterClashElsewhere(here, soonHere, wanted, crystals) == null)
        {
            if (EzThrottler.Throttle("Gold Completion: stay for window", 120_000))
            {
                IceLogging.Info($"Staying: {ConditionSoon.Text(soonHere)}", Tag);
                ConditionsLog.Write("hop_skip", ("why", "window opens here soon"), ("mission", soonHere.Mission.Name),
                    ("opens", soonHere.FromUtc.ToString("o")));
            }
            return false;
        }

        var scores = CosmicMoonRegistry.All.Where(m => m.TerritoryId != here)
            .Select(m => ScoreFor(m, wanted.GetValueOrDefault(m.TerritoryId) ?? new(), cid, pool, crystals, job))
            .OrderByDescending(s => s.Value).ToList();
        var best = scores.FirstOrDefault();
        var settled = DateTime.UtcNow - LastHopUtc >= MinStay;
        if (best == null || best.Value < MinValue || (!settled && best.Kind != "window"))
        {
            if (EzThrottler.Throttle("Gold Completion: no hop worth it", 300_000))
                ConditionsLog.Write("hop_skip", ("why", best == null ? "no moon" : !settled ? "just arrived" : "nothing worth a visit"),
                    ("scores", scores.ToDictionary(s => s.Moon, s => (object?)$"{s.Value:0.0} {s.Kind}: {s.Why}")));
            return false;
        }
        if (!MoonTravel.TryHop(best.Territory, out var whyNot))
        {
            IceLogging.Info($"Can't hop to {best.Moon}: {whyNot}", Tag);
            ConditionsLog.Write("hop_skip", ("why", $"can't travel: {whyNot}"), ("to", best.Moon));
            return false;
        }
        _hops++;
        LastHopUtc = DateTime.UtcNow;
        LastHopKind = best.Kind;
        ConditionsLog.Write("hop", ("kind", best.Kind), ("to", best.Moon), ("value", Math.Round(best.Value, 2)), ("why", best.Why),
            ("hops", _hops), ("scores", scores.ToDictionary(s => s.Moon, s => (object?)$"{s.Value:0.0} {s.Kind}: {s.Why}")));
        IceLogging.ChatInfo($"Nothing to gold here; going to {best.Moon}: {best.Why}.", "[Perigee]");
        SchedulerMain.State = IceState.Start;
        return true;
    }

    /// <summary>
    /// Sweep while waiting: when nothing is up here, the next wanted window (anywhere) is at least
    /// <see cref="SweepMinLead"/> away, and another moon's data is stale (not seen since the run started, or for
    /// <see cref="StaleAfter"/>), visit each other moon once — what a player does instead of idling until the window.
    /// A visit reads its board and its Mech Op schedule (a skipped op pins the next Red Alert). Moons seen within
    /// <see cref="SweepSkipFresh"/> of the sweep's start are skipped. The moon of the next window goes last (Sinus just
    /// before it), and the sweep ends there if it isn't the last moon visited. A window coming up within the lead ends
    /// the sweep (the regular stay / window rules take over); so does <see cref="SweepFor"/> or a hop that can't start.
    /// </summary>
    private static bool TrySweep(uint here, Dictionary<uint, List<KeyValuePair<uint, CosmicHelper.CosmicInfo>>> wanted)
    {
        var now = DateTime.UtcNow;
        // A window already open here with its mission not on the board doesn't hold the sweep (the pick would have taken it).
        var next = ConditionSoon.All(wanted.Values.SelectMany(g => g).Select(kv => kv.Key))
            .Where(i => !(i.Mission.TerritoryId == here && i.FromUtc <= now))
            .OrderBy(i => i.FromUtc).FirstOrDefault();
        var nextIn = next == null ? "no wanted window in the next 3 h" : $"next window in {RedAlerts.Span(next.FromUtc)} ({next.Mission.Name})";
        if (next != null && next.FromUtc - now < SweepMinLead)
        {
            if (_sweepFromUtc != null)
                EndSweep($"window close ({nextIn})");
            return false;
        }
        var others = CosmicMoonRegistry.All.Where(m => m.TerritoryId != here).ToList();
        if (_sweepFromUtc == null)
        {
            var stale = others.Where(m => !_lastSeen.TryGetValue(m.TerritoryId, out var seen)
                || seen < _runStartUtc || now - seen > StaleAfter).ToList();
            if (stale.Count == 0)
                return false;
            _sweepFromUtc = now;
            _sweepEndDone = false;
            var staleNames = string.Join(", ", stale.Select(m => m.DisplayName.Split(' ')[0]));
            IceLogging.Info($"Sweeping the moons while waiting: {nextIn}; stale: {staleNames}", Tag);
            ConditionsLog.Write("sweep_start", ("why", nextIn), ("stale", staleNames));
            IceLogging.ChatInfo($"Checking the other moons while waiting ({nextIn}).", "[Perigee]");
        }
        var from = _sweepFromUtc.Value;
        if (now - from > SweepFor)
        {
            EndSweep("timed out");
            return false;
        }
        var left = others.Where(m => !(_lastSeen.TryGetValue(m.TerritoryId, out var seen) && seen >= from - SweepSkipFresh)).ToList();
        CosmicMoonDefinition target;
        if (left.Count > 0)
            target = left
                .OrderBy(m => next != null && m.TerritoryId == next.Mission.TerritoryId)
                .ThenBy(m => m.TerritoryId == CosmicMoonRegistry.Sinus.TerritoryId)
                .First();
        else if (!_sweepEndDone && next != null && next.Mission.TerritoryId != here
            && CosmicMoonRegistry.ByTerritoryId.TryGetValue(next.Mission.TerritoryId, out var nextMoon))
        {
            target = nextMoon;
            _sweepEndDone = true;
        }
        else
        {
            EndSweep("every moon seen");
            return false;
        }
        var name = target.DisplayName.Split(' ')[0];
        if (!MoonTravel.TryHop(target.TerritoryId, out var whyNot))
        {
            EndSweep($"can't hop to {name}: {whyNot}");
            return false;
        }
        _hops++;
        LastHopUtc = now;
        LastHopKind = "sweep";
        var why = left.Count > 0 ? nextIn : $"ending the sweep where the next window is ({nextIn})";
        IceLogging.Info($"Sweep: hopping to {name} ({why})", Tag);
        ConditionsLog.Write("hop", ("kind", "sweep"), ("to", name), ("why", why), ("left", left.Count), ("hops", _hops));
        SchedulerMain.State = IceState.Start;
        return true;
    }

    private static void EndSweep(string why)
    {
        _sweepFromUtc = null;
        IceLogging.Info($"Sweep ended: {why}", Tag);
        ConditionsLog.Write("sweep_end", ("why", why));
    }

    /// <summary>
    /// A window on another moon that the pick would put first and that clashes with the one this moon is waiting for:
    /// it opens within the stay horizon and before this one closes, and it's rare where this one isn't, or (both rare
    /// or both not) it's for a better pick group (crystal crafter → gatherer → crafter without one). The stay follows
    /// the pick's order (e.g. don't wait here for a crafter without its crystal while a rare gatherer mission opens
    /// elsewhere). Logged when it overrides the stay.
    /// </summary>
    private static ConditionSoon.Item? BetterClashElsewhere(uint here, ConditionSoon.Item hereWindow,
        Dictionary<uint, List<KeyValuePair<uint, CosmicHelper.CosmicInfo>>> wanted, IReadOnlySet<uint> crystals)
    {
        (int, int) Key(ConditionSoon.Item i) => (ConditionSoon.IsRare(i) ? 0 : 1, GoldPool.MissionRank(i.Mission, crystals));
        var hereKey = Key(hereWindow);
        var horizon = DateTime.UtcNow + StayForWindow;
        var better = wanted.Where(g => g.Key != here)
            .SelectMany(g => ConditionSoon.All(g.Value.Select(kv => kv.Key)))
            .Where(i => i.FromUtc <= horizon && i.FromUtc < hereWindow.ToUtc && Key(i).CompareTo(hereKey) < 0)
            .OrderBy(Key).ThenBy(i => i.FromUtc).FirstOrDefault();
        if (better != null && EzThrottler.Throttle("Gold Completion: better clash", 120_000))
        {
            var why = ConditionSoon.IsRare(better) && !ConditionSoon.IsRare(hereWindow) ? "rare window elsewhere" : "better class's window elsewhere";
            IceLogging.Info($"Not staying for {hereWindow.Mission.Name}: {better.Condition} for {better.Mission.Name} comes first ({why})", Tag);
            ConditionsLog.Write("hop_skip", ("why", why + " beats the one here"), ("here", hereWindow.Mission.Name),
                ("better", better.Mission.Name), ("betterMoon", CosmicMoonRegistry.GetDisplayName(better.Mission.TerritoryId)),
                ("opens", better.FromUtc.ToString("o")));
        }
        return better;
    }

    /// <summary>
    /// A visit's value: 10 for a wanted window opening there within <see cref="WindowLead"/> (15 if it's a rare one);
    /// Red Alert intel 2–8 by how long since that moon was last looked at (6 when it was never), only with critical
    /// missions you need there and no alert already on or pinned by the Mech Op schedule; board 0–4 by how many wanted
    /// missions without a condition it has and how long since it was seen (full at 30 minutes). Sinus a little less
    /// (its Cruisingway walk). The highest part counts, plus a fifth of the others.
    /// </summary>
    private static Score ScoreFor(CosmicMoonDefinition moon, List<KeyValuePair<uint, CosmicHelper.CosmicInfo>> wanted,
        ulong cid, bool pool, IReadOnlySet<uint> crystals, uint job)
    {
        var now = DateTime.UtcNow;
        var name = moon.DisplayName.Split(' ')[0];
        var parts = new List<(double Value, string Kind, string Why)>();

        if (ConditionSoon.Soonest(wanted.Select(kv => kv.Key)) is { } w && w.FromUtc <= now + WindowLead)
            parts.Add((ConditionSoon.IsRare(w) ? 15 : 10, "window",
                (w.FromUtc <= now ? $"{w.Condition} on now" : $"{w.Condition} in {RedAlerts.Span(w.FromUtc)}") + $" for {w.Mission.Name}"));

        var criticals = CosmicHelper.SheetMissionDict.Count(kv => kv.Value.TerritoryId == moon.TerritoryId && kv.Value.IsCritical
            && Needed(cid, kv.Key, kv.Value, pool, crystals, job));
        if (criticals > 0)
        {
            var o = RedAlerts.For(moon.TerritoryId, TimeSpan.FromMinutes(30));
            var pinned = o.State == RedAlerts.State.Active || (o.State == RedAlerts.State.Waiting && o.FromOps);
            if (!pinned)
            {
                var looked = new[] { o.Record?.QuietUntilUtc, o.Record?.LastStartUtc, _lastSeen.TryGetValue(moon.TerritoryId, out var s) ? (DateTime?)s : null }
                    .Where(t => t != null).Select(t => t!.Value).DefaultIfEmpty(DateTime.MinValue).Max();
                var since = now - looked;
                if (looked == DateTime.MinValue)
                    parts.Add((6, "red alert intel", $"no Red Alert data yet, {criticals} critical mission(s) you need"));
                else if (since >= TimeSpan.FromMinutes(20))
                    parts.Add((Math.Min(8, 2 + 2 * since.TotalHours), "red alert intel",
                        $"Red Alert last checked {(since.TotalHours >= 1 ? $"{(int)since.TotalHours}h {since.Minutes:00}m" : $"{(int)since.TotalMinutes}m")} ago, {criticals} critical mission(s) you need"));
            }
        }

        var reroll = wanted.Count(kv => kv.Value is { IsWeather: false, IsTimed: false, IsCritical: false, IsSequence: false }
            && CosmicHandler.MissionStatus(kv.Key) != CosmicHelper.Status.Gold);
        if (reroll > 0)
        {
            var minutes = _lastSeen.TryGetValue(moon.TerritoryId, out var seen) ? (now - seen).TotalMinutes : 60;
            var v = Math.Min(4, 0.5 * reroll) * Math.Min(1, minutes / 30);
            if (v > 0)
                parts.Add((v, "board", $"{reroll} wanted mission(s) that need no condition, board seen {(minutes >= 60 ? "over an hour" : $"{minutes:0}m")} ago"));
        }

        if (parts.Count == 0)
            return new(moon.TerritoryId, name, 0, "none", "nothing to gain");
        var top = parts.OrderByDescending(x => x.Value).First();
        var value = top.Value + 0.2 * parts.Where(x => x != top).Sum(x => x.Value);
        if (moon.TerritoryId == CosmicMoonRegistry.Sinus.TerritoryId)
            value -= 0.5;
        return new(moon.TerritoryId, name, value, top.Kind, top.Why);
    }

    // ---------- Red Alert hop ----------

    /// <summary>Look this far ahead for a Red Alert start.</summary>
    public static readonly TimeSpan RedAlertHorizon = TimeSpan.FromMinutes(15);
    /// <summary>Hop when the next Red Alert there starts within the horizon with at least this chance (or is on).</summary>
    public const double RedAlertHopChance = 0.6;
    /// <summary>... and the criticals you need there add up to at least this many expected.</summary>
    public const double RedAlertMinExpected = 0.3;
    private static uint _raHopTarget;
    private static DateTime _raHopUntil;

    /// <summary>
    /// Between missions in Gold Completion: go to another moon whose Red Alert is on, or very likely to start within
    /// 15 minutes (RedAlerts forecast), when it has critical missions Gold Completion would take (the crafter pool,
    /// or the class you're on / off-class Red Alerts as in ICE). Once per predicted Red Alert per moon; never while
    /// one is on where you are. True when a hop was queued.
    /// </summary>
    public static bool TryRedAlertHop()
    {
        if (!C.Perigee_RedAlertHop || MoonTravel.Busy || !EzThrottler.Throttle("Gold Completion: Red Alert hop check", 60_000))
            return false;
        var here = Player.Territory.RowId;
        if (RedAlerts.For(here, RedAlertHorizon).State == RedAlerts.State.Active || SequentialUpHere() != null)
            return false;

        CosmicMoonDefinition? bestMoon = null;
        (RedAlerts.Outlook Outlook, double Expected) best = default;
        var bestCount = 0;
        foreach (var moon in CosmicMoonRegistry.All)
        {
            if (moon.TerritoryId == here || (_raHopTarget == moon.TerritoryId && DateTime.UtcNow < _raHopUntil))
                continue;
            var e = ExpectedCriticals(moon.TerritoryId, RedAlertHorizon, out var count);
            var o = e.Outlook;
            if (count == 0 || e.Expected < RedAlertMinExpected)
                continue;
            if (!(o.State == RedAlerts.State.Active || (o.State == RedAlerts.State.Waiting && o.ChanceSoon >= RedAlertHopChance)))
                continue;
            if (bestMoon == null || e.Expected > best.Expected)
            {
                bestMoon = moon;
                best = e;
                bestCount = count;
            }
        }
        if (bestMoon == null)
            return false;
        if (!MoonTravel.CanTravel(bestMoon.TerritoryId, out var why))
        {
            IceLogging.Info($"Red Alert hop to {bestMoon.DisplayName} not possible: {why}", Tag);
            return false;
        }
        P.TaskManager.Tasks.Clear();
        if (!MoonTravel.TryHop(bestMoon.TerritoryId, out why))
        {
            IceLogging.Info($"Red Alert hop to {bestMoon.DisplayName} failed: {why}", Tag);
            return false;
        }
        _raHopTarget = bestMoon.TerritoryId;
        _raHopUntil = best.Outlook.ActiveEndsUtc ?? best.Outlook.LikelyToUtc ?? DateTime.UtcNow.AddHours(1);
        LastHopUtc = DateTime.UtcNow;
        LastHopKind = "red alert";
        ConditionsLog.Write("hop", ("kind", "red alert"), ("to", bestMoon.DisplayName), ("expected", Math.Round(best.Expected, 3)),
            ("criticals", bestCount), ("ra", ConditionsWatch.RaFields(bestMoon.TerritoryId)));
        IceLogging.ChatInfo($"{RedAlerts.Text(best.Outlook)}; going there for {bestCount} critical mission(s) you still need.", "[Perigee]");
        SchedulerMain.State = IceState.Start;
        return true;
    }

    /// <summary>Conditions log: each moon's gold score and its top-weighted missions (id → weight).</summary>
    private static Dictionary<string, object?> Scores(MoonChoice.Result result)
        => result.Moons.ToDictionary(m => m.Name, m => (object?)new Dictionary<string, object?>
        {
            ["gold"] = m.Scores.TryGetValue(DailiesPerk.Gold, out var g) ? (double?)Math.Round(g, 2) : null,
            ["here"] = m.Here,
            ["excluded"] = m.Excluded,
            ["top"] = m.Parts.SelectMany(p => p.Top.Select(t => $"{t.Id}:{ConditionsLogKind(t.Id)}:{t.Measure:0.##}")).ToList(),
        });

    private static string ConditionsLogKind(uint id)
        => CosmicHelper.SheetMissionDict.TryGetValue(id, out var m) ? ConditionsLog.Kind(m) : "?";

    /// <summary>The moon's Red Alert outlook and the expected number of needed criticals up within the horizon.</summary>
    private static (RedAlerts.Outlook Outlook, double Expected) ExpectedCriticals(uint territory, TimeSpan horizon, out int count)
    {
        count = 0;
        var outlook = RedAlerts.For(territory, horizon);
        if (outlook.State is RedAlerts.State.Unknown or RedAlerts.State.Overdue)
            return (outlook, 0);
        var cid = (ulong)Player.CID;
        var pool = GoldPool.Active;
        var crystals = pool ? GoldPool.Crystals() : new HashSet<uint>();
        var job = Mission_Settings.SelectedJob;
        double expected = 0;
        foreach (var (id, m) in CosmicHelper.SheetMissionDict)
        {
            if (m.TerritoryId != territory || !m.IsCritical || !Needed(cid, id, m, pool, crystals, job))
                continue;
            var chance = RedAlerts.ChanceFor(m, horizon);
            if (chance <= 0)
                continue;
            expected += chance;
            count++;
        }
        return (outlook, expected);
    }

    private static bool Needed(ulong cid, uint id, CosmicHelper.CosmicInfo m, bool pool, IReadOnlySet<uint> crystals, uint job)
    {
        if (pool)
            return GoldPool.Wants(cid, id, m, crystals);
        if (CosmicHandler.MissionStatus(id) == CosmicHelper.Status.Gold || UnsupportedMissions.Ids.Contains(id) || GoldRecord.Stopped(cid, id))
            return false;
        if (!(C.GrindOffClassRedAlert || m.Jobs.Contains(job)))
            return false;
        return m.Jobs.All(j => Player.GetLevel((Job)j) >= m.Level);
    }
}
