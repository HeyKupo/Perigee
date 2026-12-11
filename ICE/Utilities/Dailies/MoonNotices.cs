using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;
using System.Diagnostics;

namespace ICE.Utilities.Dailies;

/// <summary>
/// What's worth knowing on this moon right now, for the overlay's info panel: ungolded missions you can pick,
/// golded missions that unlock an ungolded sequential, criticals up, and allowed provisionals up.
/// Read from the mission boards only (no planner), so it's safe to call during a run.
/// </summary>
public static class MoonNotices
{
    /// <param name="Missions">Most useful first (see <see cref="Ordered"/>); the panel shows these (at most
    /// <see cref="TooltipTop"/>) and <paramref name="More"/> for the rest.</param>
    /// <param name="Green">Per shown mission: for a crafter with a soul crystal (null = none).</param>
    /// <param name="CrystalTotal">How many in all are for a crafter with a soul crystal.</param>
    /// <param name="More">"+23 more: CRP 5, BSM 4, ..." for what's past the top; "" when nothing is.</param>
    public record Notice(string Label, List<string> Missions, List<bool>? Green = null, int CrystalTotal = 0, string More = "")
    {
        /// <summary>All missions in the notice (Missions may be only the top ones).</summary>
        public int Total { get; init; } = -1;
        public int Count => Total >= 0 ? Total : Missions.Count;
    }

    /// <summary>Tooltip: this many missions, then the rest as counts per class.</summary>
    public const int TooltipTop = 8;

    private record Item(uint Id, CosmicHelper.CosmicInfo Mission, string Text, bool Crystal);

    /// <summary>Null when not on a moon or the boards aren't readable yet; otherwise only the non-empty notices.</summary>
    public static List<Notice>? Read()
    {
        if (!PlayerHelper.IsInCosmicZone() || !DailiesMissionState.ResearchReady() || !DailiesMissionState.TryRead(out var mem))
            return null;

        // The provisional / EX / EX+ opt-in is a Dailies setting: other modes (Gold Completion, Relic, Standard...)
        // take on every group, as moon choice does for them, so the panel lists them all there.
        var hard = C.SelectedMode == ModeSelect.DailiesMode ? DailiesHardMissions.Current() : DailiesHardMissions.Everything();
        var ungolded = new List<Item>();
        var spawns = new List<Item>();
        var crystals = GoldPool.Crystals();
        var criticals = new List<string>();
        var provisionals = new List<string>();
        var stopped = new List<string>();
        var seen = new HashSet<uint>();
        var cid = (ulong)Player.CID;

        foreach (var (job, jm) in mem)
        {
            var level = Player.GetLevel((Job)job);
            foreach (var id in jm.Basic.Concat(jm.Provisional).Concat(jm.Sequential).Concat(jm.Critical))
            {
                if (!seen.Add(id) || UnsupportedMissions.Ids.Contains(id)
                    || !CosmicHelper.SheetMissionDict.TryGetValue(id, out var m) || m.IsMaster)
                    continue;

                var golded = CosmicHandler.MissionStatus(id) == CosmicHelper.Status.Gold;
                var text = Describe(id, m);
                if (m.IsCritical)
                {
                    if (m.Level <= level)
                        criticals.Add(golded ? text : $"{text}, ungolded");
                    continue;
                }

                // Provisional / EX / EX+ only with this character's opt-in, as in Dailies. "Skip if golded" doesn't hide
                // a golded one that unlocks an ungolded sequential (e.g. an EX that unlocks an ungolded EX+).
                // Every ungolded mission is listed whatever the opt-in (it's information: the panel shouldn't hide an
                // ungolded EX+ that's up); the opt-in still decides golded provisionals and sequential unlocks.
                var hardMission = m.IsProvisional || m.Rank >= 5;
                var next = golded ? UngoldedSequentialAfter(id, hard) : null;
                if (golded && hardMission && !hard.Allows(m, goldOn: true, golded)
                    && !(next != null && hard.Allows(m, goldOn: true, golded: false)))
                    continue;

                if (!golded && GoldRecord.Stopped(cid, id) && GoldRecord.Get(cid, id) is { } rec)
                    stopped.Add($"{text} ({rec.DepletedStreak}x out of materials with {rec.DepletedSetup})");
                else if (!golded)
                    ungolded.Add(new(id, m, text, crystals.Contains(m.Jobs[0])));
                else if (m.IsProvisional && (!hardMission || hard.Allows(m, goldOn: true, golded)))
                    provisionals.Add(text);

                if (next is { } n)
                    spawns.Add(new(n.Id, n.Mission, $"{text} → {Describe(n.Id, n.Mission)}", crystals.Contains(n.Mission.Jobs[0])));
            }
        }

        var notices = new List<Notice>();
        if (ungolded.Count > 0) notices.Add(Ordered("Ungolded up", ungolded, cid, crystals));
        if (spawns.Count > 0) notices.Add(Ordered("Unlocks an ungolded sequential", spawns, cid, crystals));
        if (criticals.Count > 0) notices.Add(new("Critical up", criticals));
        // "Provisional up" (golded provisionals on the board) left out: an ungolded one is already under "Ungolded up"
        // and in Gold Progress, and a golded one is only worth credits or research, which the planner weighs itself.
        if (stopped.Count > 0) notices.Add(new("Can't gold with this gear (skipped)", stopped));
        return notices;
    }

    /// <summary>
    /// Most useful first, so a long board stays readable: soul crystal classes (green; their crystal moves on once
    /// they're done), then in Gold Completion what it would actually pick (the crafter pool's untried missions for
    /// classes without a crystal), then the class you're on, then never missed before missed lately, then the higher
    /// rank. The top <see cref="TooltipTop"/> are listed; the rest are counted per class.
    /// </summary>
    private static Notice Ordered(string label, List<Item> items, ulong cid, IReadOnlySet<uint> crystals)
    {
        var gold = C.SelectedMode == ModeSelect.MissionGoldMode && GoldPool.Active;
        var current = (uint)Player.Job;
        // Dailies: the planner's order for this character's perks, when it was worked out lately (on hover).
        var rank = C.SelectedMode == ModeSelect.DailiesMode && !DailiesRankStale ? _dailiesRank : null;
        var sorted = items
            .OrderBy(x => rank == null ? 0 : rank.TryGetValue(x.Id, out var r) ? r : int.MaxValue)
            .ThenByDescending(x => x.Crystal)
            .ThenByDescending(x => gold && GoldPool.Wants(cid, x.Id, x.Mission, crystals))
            .ThenByDescending(x => x.Mission.Jobs.Contains(current))
            .ThenBy(x => GoldRecord.LastMiss(cid, x.Id))
            .ThenByDescending(x => x.Mission.Rank)
            .ToList();
        var top = sorted.Take(TooltipTop).ToList();
        var rest = sorted.Skip(TooltipTop).ToList();
        var more = rest.Count == 0 ? "" : $"+{rest.Count} more: " + string.Join(", ", rest
            .GroupBy(x => x.Mission.Jobs[0]).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => $"{(Job)g.Key} {g.Count()}"));
        return new(label, top.Select(x => x.Text).ToList(), top.Select(x => x.Crystal).ToList(), items.Count(x => x.Crystal), more)
        {
            Total = items.Count,
        };
    }

    // ---------- Dailies: the planner's order, worked out when the tooltip is opened ----------

    private static Dictionary<uint, int>? _dailiesRank;
    private static DateTime _dailiesRankAt = DateTime.MinValue;

    /// <summary>The Dailies order is redone at most this often (and only while a tooltip is open).</summary>
    public const int DailiesRankSeconds = 15;

    public static bool DailiesRankStale => (DateTime.Now - _dailiesRankAt).TotalSeconds > DailiesRankSeconds;

    /// <summary>
    /// Dailies mode: runs the planner (the same one that picks each Dailies mission, with this character's perks) and
    /// keeps its order: every class's best mission in the planner's class order, then every class's second, and so on.
    /// Called by the overlay when a notice's tooltip is opened and the last order is stale; the time it took is logged.
    /// </summary>
    public static void RefreshDailiesRank()
    {
        _dailiesRankAt = DateTime.Now;
        try
        {
            var sw = Stopwatch.StartNew();
            var plan = Task_Dailies.BuildPlan(out _);
            sw.Stop();
            if (plan == null)
            {
                _dailiesRank = null;
                return;
            }
            var rank = new Dictionary<uint, int>();
            var depth = plan.Order.Select(c => c.Pool.Count).DefaultIfEmpty(0).Max();
            for (var i = 0; i < depth; i++)
                foreach (var c in plan.Order)
                    if (i < c.Pool.Count)
                        rank.TryAdd(c.Pool[i].Id, rank.Count);
            _dailiesRank = rank;
            IceLogging.Verbose($"Overview: Dailies order for the tooltip took {sw.Elapsed.TotalMilliseconds:0.0} ms ({rank.Count} missions)");
        }
        catch (Exception ex)
        {
            _dailiesRank = null;
            if (EzThrottler.Throttle("Overview: Dailies order error", 60_000))
                IceLogging.Error($"Overview: Dailies order failed: {ex.Message}");
        }
    }

    private static (uint Id, CosmicHelper.CosmicInfo Mission)? UngoldedSequentialAfter(uint id, DailiesHardMissions hard)
    {
        foreach (var (nextId, next) in CosmicHelper.SheetMissionDict)
        {
            if (next.IsSequence && next.PreviousMissionId == id
                && CosmicHandler.MissionStatus(nextId) != CosmicHelper.Status.Gold
                && hard.Allows(next, goldOn: true, golded: false))
                return (nextId, next);
        }
        return null;
    }

    private static string Describe(uint id, CosmicHelper.CosmicInfo m)
        => $"{string.Join("/", m.Jobs.Select(j => ((Job)j).ToString()))} {m.Name} [{id}]";
}
