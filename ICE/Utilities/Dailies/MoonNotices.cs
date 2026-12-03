using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Utilities.Dailies;

/// <summary>
/// What's worth knowing on this moon right now, for the overlay's info panel: ungolded missions you can pick,
/// golded missions that unlock an ungolded sequential, criticals up, and allowed provisionals up.
/// Read from the mission boards only (no planner), so it's safe to call during a run.
/// </summary>
public static class MoonNotices
{
    public record Notice(string Label, List<string> Missions);

    /// <summary>Null when not on a moon or the boards aren't readable yet; otherwise only the non-empty notices.</summary>
    public static List<Notice>? Read()
    {
        if (!PlayerHelper.IsInCosmicZone() || !DailiesMissionState.ResearchReady() || !DailiesMissionState.TryRead(out var mem))
            return null;

        var hard = DailiesHardMissions.Current();
        var ungolded = new List<string>();
        var spawns = new List<string>();
        var criticals = new List<string>();
        var provisionals = new List<string>();
        var seen = new HashSet<uint>();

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

                // Provisional / EX / EX+ only with this character's opt-in, as in Dailies.
                if ((m.IsProvisional || m.Rank >= 5) && !hard.Allows(m, goldOn: true, golded))
                    continue;

                if (!golded)
                    ungolded.Add(text);
                else if (m.IsProvisional)
                    provisionals.Add(text);

                if (golded && UngoldedSequentialAfter(id, hard) is { } next)
                    spawns.Add($"{text} → {Describe(next.Id, next.Mission)}");
            }
        }

        var notices = new List<Notice>();
        if (ungolded.Count > 0) notices.Add(new("Ungolded up", ungolded));
        if (spawns.Count > 0) notices.Add(new("Unlocks an ungolded sequential", spawns));
        if (criticals.Count > 0) notices.Add(new("Critical up", criticals));
        if (provisionals.Count > 0) notices.Add(new("Provisional up", provisionals));
        return notices;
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
