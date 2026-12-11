using ICE.ConfigFiles;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Utilities.Dailies;

/// <summary>
/// Per-character gold reliability, per mission: how often this character went for gold on a mission and how often
/// it got it. The game's flags only say "golded once" / "completed", and ICE's own mission stats are shared by every
/// character, so an alt in base gear and a main with soul crystals look the same there. This keeps each character's
/// own record (config <c>Perigee_GoldRecords</c>), fed by <see cref="DailiesDoneTracker"/> whenever a mission ends.
///
/// A "gold try" is an ended mission that was going for gold: it ended at gold (whoever ran it), or Perigee was
/// running it in Dailies (a Dailies pick; settling for bronze past the gold budget counts as a miss) or in Gold
/// Completion. A non-gold result by hand or in another mode isn't counted: its target isn't known.
///
/// Gold Completion uses it two ways: a crafter mission that ran out of materials twice in a row with the same gear
/// (<see cref="GearSetup"/>) is "stopped" — the same stats and solver won't do better — until the gear changes or the
/// record is forgotten; every other miss (fishing / gathering luck, crafter bronze or silver) only sends the mission
/// behind the ones not missed as recently (<see cref="LastMiss"/>), so luck-based chains keep getting tries.
/// </summary>
public static class GoldRecord
{
    /// <summary>Crafter runs out of materials this many times in a row with the same gear → stopped.</summary>
    public const int DepletedToStop = 2;

    private static readonly Dictionary<uint, Config.MissionGoldRecord> Empty = new();

    /// <summary>This character's records by mission id.</summary>
    public static IReadOnlyDictionary<uint, Config.MissionGoldRecord> For(ulong cid)
        => C.Perigee_GoldRecords.TryGetValue(cid, out var d) ? d : Empty;

    public static Config.MissionGoldRecord? Get(ulong cid, uint missionId)
        => For(cid).TryGetValue(missionId, out var r) ? r : null;

    /// <summary>Golds ÷ gold tries; null when there's no gold try yet.</summary>
    public static double? Odds(Config.MissionGoldRecord r) => r.GoldTries > 0 ? (double)r.Golds / r.GoldTries : null;

    /// <summary>"2/3 golds (67%), avg gold 142 s"</summary>
    public static string Text(Config.MissionGoldRecord r)
    {
        var text = r.GoldTries == 0 ? "no gold tries" : $"{r.Golds}/{r.GoldTries} golds ({Odds(r):P0})";
        if (r.GoldTimed > 0)
            text += $", avg gold {r.GoldSeconds / r.GoldTimed:0} s";
        if (r.DepletedStreak > 0)
            text += $", out of materials {r.DepletedStreak}× in a row ({r.DepletedSetup})";
        return text;
    }

    /// <summary>Records one ended mission. <paramref name="seconds"/> = how long it ran, when known;
    /// <paramref name="setup"/> = the class's <see cref="GearSetup"/> at the time.</summary>
    public static Config.MissionGoldRecord Note(ulong cid, uint missionId, WKSManagerCustom.MissionRank rank, bool wentForGold, double? seconds, string setup = "")
    {
        if (!C.Perigee_GoldRecords.TryGetValue(cid, out var d))
            C.Perigee_GoldRecords[cid] = d = new Dictionary<uint, Config.MissionGoldRecord>();
        if (!d.TryGetValue(missionId, out var r))
            d[missionId] = r = new Config.MissionGoldRecord();

        var gold = rank == WKSManagerCustom.MissionRank.Gold;
        r.Ends++;
        if (gold || wentForGold)
            r.GoldTries++;
        if (gold)
        {
            r.Golds++;
            r.DepletedStreak = 0;
            if (seconds is > 0)
            {
                r.GoldSeconds += seconds.Value;
                r.GoldTimed++;
            }
        }
        else if (wentForGold)
        {
            r.LastMissUtc = DateTime.UtcNow;
            if (rank == WKSManagerCustom.MissionRank.Depleted)
            {
                r.DepletedStreak = r.DepletedSetup == setup ? r.DepletedStreak + 1 : 1;
                r.DepletedSetup = setup;
            }
            else
            {
                r.DepletedStreak = 0; // got further than "out of materials": a retry can work
            }
        }
        r.LastUtc = DateTime.UtcNow;
        r.LastResult = rank.ToString() + (wentForGold || gold ? "" : " (target unknown)");
        return r;
    }

    /// <summary>
    /// True when Gold Completion should leave the mission alone for now: it ran out of materials
    /// <see cref="DepletedToStop"/> times in a row with the gear its class has now.
    /// </summary>
    public static bool Stopped(ulong cid, uint missionId)
    {
        if (Get(cid, missionId) is not { } r || r.DepletedStreak < DepletedToStop)
            return false;
        if (!CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var m) || m.Jobs.Count == 0)
            return false;
        var setup = GearSetup.For(m.Jobs[0]);
        // Only a single-class crafter without its soul crystal stops (gear can't get it there). A crafter with its
        // crystal keeps trying until gold: max-geared runs still fail on bad luck. Gatherers and
        // dual-class missions too: luck, and the crafter half of a dual-class mission needs no crystal. Their
        // misses only rotate.
        if (!GoldPool.IsCrafter(m.Jobs[0]) || m.Jobs.Count > 1 || setup.Contains("soul crystal"))
            return false;
        return setup == r.DepletedSetup;
    }

    /// <summary>When this character last missed gold on it (MinValue = never): least recent first is the rotation.</summary>
    public static DateTime LastMiss(ulong cid, uint missionId)
        => Get(cid, missionId)?.LastMissUtc ?? DateTime.MinValue;
}
