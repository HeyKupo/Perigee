using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;

namespace ICE.Utilities;

/// <summary>
/// Perigee: never start a gathering or fishing mission short on GP. Finishing a mission refills GP; abandoning it
/// doesn't, and anything done by hand can leave it low too. GP comes back on its own at a known rate (also while on a
/// crafter), so the wait is exact: <see cref="RefillSeconds"/>. Read live whenever the current class is a gatherer; the
/// last reading carries over as an estimate while on a crafter (GP isn't readable there).
/// - A mission waits before setting off until GP will be full by the time it gets there (the trip counts toward the
///   refill), and at the accept until GP is full (every mode). In Gold Completion's pool, a long wait hands back to the pick
///   instead, which skips gathering missions until then and takes a crafter mission or checks other moons meanwhile.
/// - Gold Completion's picks and hops treat gathering missions as not ready while <see cref="Blocked"/>.
/// </summary>
internal static class GpWait
{
    /// <summary>Waits at least this long go back to the pool (a crafter mission or a moon check fits in).</summary>
    public static readonly TimeSpan HandBackAfter = TimeSpan.FromMinutes(4);

    /// <summary>Rough travel speed to a mission spot (yalms / s, mounted) and the time to get going. Only shortens the wait
    /// before setting off: arriving early just waits the rest at the accept.</summary>
    private const double TravelYalmsPerSecond = 9, TravelStartSeconds = 5;

    private static DateTime _readyUtc = DateTime.MinValue;
    private static uint _toldFor;

    public static bool IsGatherer(uint job) => job is 16 or 17 or 18;

    public static bool NeedsGp(CosmicHelper.CosmicInfo m) => m.Jobs.Any(IsGatherer);

    /// <summary>
    /// Seconds for the current gatherer's GP to come back to full on its own (null when not a gatherer, GP not read yet,
    /// or already full): 5 GP every Eorzean minute (175/60 s), +1 / +2 / +3 from the class's level 70 / 80 / 83 traits.
    /// Fishers regain it that way even while fishing; miners and botanists while not gathering. Rounded up to whole ticks.
    /// </summary>
    public static int? RefillSeconds()
    {
        if (!IsGatherer((uint)Player.Job))
            return null;
        var max = PlayerHelper.MaxGp();
        var missing = max - PlayerHelper.GetGp();
        if (max <= 0 || missing <= 0)
            return null;
        var level = Player.Level;
        var perTick = 5 + (level >= 83 ? 3 : level >= 80 ? 2 : level >= 70 ? 1 : 0);
        var ticks = (missing + perTick - 1) / perTick;
        return (int)Math.Ceiling(ticks * 175.0 / 60.0);
    }

    /// <summary>How long until GP is full: live on a gatherer, else the estimate from the last reading.</summary>
    public static TimeSpan Remaining()
    {
        if (IsGatherer((uint)Player.Job) && PlayerHelper.MaxGp() > 0)
        {
            var s = RefillSeconds() ?? 0;
            _readyUtc = s > 0 ? DateTime.UtcNow.AddSeconds(s) : DateTime.MinValue;
            return TimeSpan.FromSeconds(s);
        }
        var left = _readyUtc - DateTime.UtcNow;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>How long a gathering mission should wait before setting off: the refill minus the trip there (GP keeps
    /// coming back on the way), so it's about full on arrival.</summary>
    public static TimeSpan WaitBeforeSetOff(CosmicHelper.CosmicInfo m)
    {
        var left = Remaining();
        if (left > TimeSpan.Zero && Dailies.DailiesPlanner.DoLDistance(m) is { } yalms)
            left -= TimeSpan.FromSeconds(TravelStartSeconds + yalms / TravelYalmsPerSecond);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>True while gathering missions should wait for GP.</summary>
    public static bool Blocked => Remaining() > TimeSpan.Zero;

    /// <summary>
    /// A step of the mission grab (Task_CheckMissions): true to go ahead. Waits while a gatherer's GP isn't full; in Gold
    /// Completion's pool a wait of <see cref="HandBackAfter"/> or more goes back to the pick instead. Run before setting
    /// off (<paramref name="beforeTravel"/>: on a crafter, the estimate from the last reading) and at the accept, after
    /// the class change (read live).
    /// </summary>
    public static bool? ReadyToAccept(uint missionId, bool beforeTravel = false)
    {
        if (!CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var m) || !NeedsGp(m))
            return true;
        if (!IsGatherer((uint)Player.Job) && !beforeTravel)
            return true;
        if (IsGatherer((uint)Player.Job) && PlayerHelper.MaxGp() <= 0)
            return false; // just changed class: stats not read yet
        var left = beforeTravel ? WaitBeforeSetOff(m) : Remaining();
        if (left <= TimeSpan.Zero)
        {
            _toldFor = 0;
            return true;
        }
        var span = $"{(int)left.TotalMinutes}:{left.Seconds:00}";
        if (Mission_Settings.Mode == ModeSelect.MissionGoldMode && Dailies.GoldPool.Active && left >= HandBackAfter)
        {
            IceLogging.ChatInfo($"GP isn't full ({span} to refill); doing something else meanwhile instead of {m.Name}.", "[Perigee]");
            Conditions.ConditionsLog.Write("gp_wait", ("id", missionId), ("name", m.Name), ("seconds", (int)left.TotalSeconds), ("action", "hand back"));
            _toldFor = 0;
            P.TaskManager.Tasks.Clear();
            SchedulerMain.State = IceState.GrabMission;
            return true;
        }
        if (_toldFor != missionId)
        {
            _toldFor = missionId;
            IceLogging.ChatInfo($"Waiting {span} for GP to refill before {m.Name}.", "[Perigee]");
            Conditions.ConditionsLog.Write("gp_wait", ("id", missionId), ("name", m.Name), ("seconds", (int)left.TotalSeconds), ("action", "wait"));
        }
        return false;
    }
}
