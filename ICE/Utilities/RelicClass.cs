using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Utilities;

/// <summary>
/// Relic Grind picks the class, ordered as the Dailies relic perk orders classes (setting <c>Perigee_RelicPickClass</c>,
/// default on): the biggest catch-up research bonus first (the more other classes have reached a class's next tier,
/// the bigger its bonus), then the class closest to its next tier (fewest stages to go, then most research done for
/// the current stage) — finish one class's tier before starting the next. ICE's Relic Grind runs the class you start on
/// (its old "farm all relics" was removed upstream; the config entry is unused). A class stays picked until its stage
/// moves (turned in), or, with relic turn-in off, until its research for the stage is complete; then the next is
/// picked, and Moon today is checked again for it. Classes below level 10 and classes at the last stage are skipped.
/// Off → the class you start on, as in ICE.
/// </summary>
internal static class RelicClass
{
    private const string Tag = "[Relic Grind: class]";
    private const int MinLevel = 10;

    private static uint _job;
    private static int _stage = -1;

    public static bool On => C.Perigee_RelicPickClass;

    /// <summary>On Start (SchedulerMain.EnablePlugin): a new run picks afresh. Started mid-mission → keep that class
    /// for now; the next pick decides.</summary>
    public static void StartRun()
    {
        _job = 0;
        _stage = -1;
        if (!On || C.SelectedMode != ModeSelect.RelicMode || CosmicHelper.CurrentLunarMission != 0)
            return;
        Choose(out _);
    }

    /// <summary>
    /// Before each Relic Grind pick: sets <see cref="Mission_Settings.SelectedJob"/> to the class to grind. True when
    /// the class changed during a run (the caller re-checks Moon today before picking).
    /// </summary>
    public static bool Choose(out uint job)
    {
        job = Mission_Settings.SelectedJob;
        if (!On)
            return false;
        var info = CosmicHelper.Cosmic_ClassInfo();
        if (!Loaded(info))
            return false; // research not readable yet (zoning / just logged in): keep the class
        var next = Pick(info);
        if (next == 0)
        {
            if (EzThrottler.Throttle("Perigee: relic all done", 600_000))
                IceLogging.ChatInfo("Relic Grind: every class's relic is at the last stage (or below level 10); keeping the current class.", "[Perigee]");
            return false;
        }
        var changed = _job != 0 && next != _job;
        if (next != _job)
        {
            var ci = info[next];
            IceLogging.ChatInfo($"Relic Grind: {(Job)next} next (relic stage {ci.Stage_Current}, next tier {NextTier(ci.Stage_Current)}, research {Done(ci):P0} done).", "[Perigee]");
            IceLogging.Info($"Picked {(Job)next}: stage {ci.Stage_Current}, research {Done(ci):P0}", Tag);
        }
        _job = next;
        _stage = info[next].Stage_Current;
        Mission_Settings.SelectedJob = next;
        job = next;
        return changed;
    }

    /// <summary>The class Relic Grind would grind now (for Moon today before Start); 0 when off or unknown.</summary>
    public static uint Peek()
    {
        if (!On)
            return 0;
        var info = CosmicHelper.Cosmic_ClassInfo();
        return Loaded(info) ? Pick(info) : 0;
    }

    private static uint Pick(Dictionary<uint, CosmicHelper.ClassInfo> info)
    {
        // Stay on the picked class until its stage moves (or its research is complete without relic turn-in).
        if (_job != 0 && info.TryGetValue(_job, out var cur) && Eligible(_job, cur) && cur.Stage_Current == _stage
            && (C.TurninRelic || Done(cur) < 1))
            return _job;

        uint best = 0;
        // Smaller is better: -bonus, stages to the next tier, -research done, not the current class, job id.
        (int Bonus, int ToTier, double Done, int NotCurrent, uint Id) bestKey = default;
        foreach (var (job, ci) in info)
        {
            if (!Eligible(job, ci))
                continue;
            var tier = NextTier(ci.Stage_Current);
            var key = (-Bonus(job, tier, info), tier - ci.Stage_Current, -Math.Round(Done(ci), 3), job == (uint)Player.Job ? 0 : 1, job);
            if (best == 0 || key.CompareTo(bestKey) < 0)
            {
                best = job;
                bestKey = key;
            }
        }
        return best;
    }

    /// <summary>The next tier (a moon's highest relic stage) above this stage.</summary>
    private static int NextTier(int stage)
        => CosmicMoonRegistry.All.Select(m => m.MaxRelicStage).Where(t => t > stage).DefaultIfEmpty(CosmicMoonRegistry.HighestMaxRelicStage).Min();

    /// <summary>The catch-up research bonus as the Dailies planner counts it: other classes already at this tier.</summary>
    private static int Bonus(uint job, int tier, Dictionary<uint, CosmicHelper.ClassInfo> info)
    {
        var others = info.Count(kv => kv.Key != job && kv.Value.Stage_Current >= tier);
        return others switch { 0 => 0, <= 2 => 50, <= 4 => 100, _ => 150 };
    }

    private static bool Eligible(uint job, CosmicHelper.ClassInfo ci)
        => Player.GetLevel((Job)job) >= MinLevel && ci.Stage_Current < CosmicMoonRegistry.HighestMaxRelicStage;

    /// <summary>Share of the current stage's research done (1 when nothing is needed).</summary>
    private static double Done(CosmicHelper.ClassInfo ci)
    {
        long cur = 0, need = 0;
        foreach (var e in ci.CurrentExp.Values)
        {
            if (e.Needed <= 0)
                continue;
            cur += Math.Min(e.Current, e.Needed);
            need += e.Needed;
        }
        return need == 0 ? 1 : (double)cur / need;
    }

    /// <summary>The research module was read (it returns empty entries while loading).</summary>
    private static bool Loaded(Dictionary<uint, CosmicHelper.ClassInfo> info)
    {
        foreach (var ci in info.Values)
            if (ci.Stage_Current > 0 || ci.CurrentExp.Count > 0)
                return true;
        return false;
    }
}
