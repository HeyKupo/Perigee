using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using System.Collections.Generic;

namespace ICE.Utilities.Dailies;

/// <summary>
/// Perigee: the character's stats during each mission, for the conditions log's mission_end line ("stats"), per class
/// played in it (a dual-class mission has two). Data for a later "this is your limit with your current gear" estimate:
/// which missions a given setup can and can't complete. Read every few seconds while a mission is active, so food and
/// medicine buffs are included (and flagged).
/// </summary>
public static unsafe class StatSnapshot
{
    private static readonly Dictionary<uint, Dictionary<string, object?>> _byJob = new();

    // BaseParam ids in PlayerState.Attributes.
    private const int Craftsmanship = 70, Control = 71, Gathering = 72, Perception = 73;
    private const uint WellFed = 48, Medicated = 49;

    /// <summary>A new mission started: forget the last one's stats.</summary>
    public static void Clear() => _byJob.Clear();

    /// <summary>While a mission is active (DailiesDoneTracker's tick): note the current class's stats.</summary>
    public static void Note()
    {
        if (!EzThrottler.Throttle("Perigee: stat snapshot", 5_000))
            return;
        var job = (uint)Player.Job;
        if (job < 8 || job > 18 || Player.Object is not { } me)
            return;
        var ps = PlayerState.Instance();
        if (ps == null)
            return;
        var crafter = job <= 15;
        var s = new Dictionary<string, object?>
        {
            ["level"] = Player.Level,
            ["gear"] = GearSetup.For(job),
            ["food"] = PlayerHelper.HasStatusId(WellFed),
            ["medicine"] = PlayerHelper.HasStatusId(Medicated),
        };
        if (crafter)
        {
            s["craftsmanship"] = ps->Attributes[Craftsmanship];
            s["control"] = ps->Attributes[Control];
            s["cp"] = me.MaxCp;
        }
        else
        {
            s["gathering"] = ps->Attributes[Gathering];
            s["perception"] = ps->Attributes[Perception];
            s["gp"] = me.MaxGp;
        }
        _byJob[job] = s;
    }

    /// <summary>The stats noted during the mission, by class; null when none were read.</summary>
    public static Dictionary<string, Dictionary<string, object?>>? Fields()
        => _byJob.Count == 0 ? null : _byJob.ToDictionary(kv => ((Job)kv.Key).ToString(), kv => kv.Value);
}
