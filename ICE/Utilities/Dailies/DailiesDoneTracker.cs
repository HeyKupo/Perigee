using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using ICE.ConfigFiles;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Utilities.Dailies;

/// <summary>
/// Remembers which stellar missions each character has started since the daily reset (09:00 UTC),
/// so Dailies doesn't pick a mission already done today (a repeat wouldn't count toward "three types of
/// stellar missions"); a started (or failed) mission is skipped for the rest of the day. Also notes whether
/// the character has a gold today. Fed from ICE's framework tick; saved in the config (Dailies_Today) so a plugin
/// reload doesn't forget it.
/// </summary>
public static unsafe class DailiesDoneTracker
{
    private static uint _active;
    private static ulong _activeCid;
    private static WKSManagerCustom.MissionRank _activeRank;
    /// <summary>A master mission's objective: one full-quality craft, the gold mark (and ICE's default turn-in).</summary>
    private const uint MasterObjective = 1000;

    public static IReadOnlySet<uint> DoneToday(ulong cid)
        => Today(cid)?.Missions ?? new HashSet<uint>();

    /// <summary>Today's ended missions with details, oldest first (only those ended since details were kept).</summary>
    public static IReadOnlyList<Config.DailiesDoneEntry> LogToday(ulong cid)
        => Today(cid)?.Log ?? new List<Config.DailiesDoneEntry>();

    private static uint _activeTerritory;

    /// <summary>The mission's time limit in seconds (WKSMissionUnit.MissionTime); 0 when it has none.</summary>
    private static uint TimeLimitSeconds(uint id)
        => Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.WKSMissionUnit>().TryGetRow(id, out var row) ? (uint)Math.Max(0, (int)row.MissionTime) : 0;
    /// <summary>Highest score seen during the active mission (the game's live score), for the logs.</summary>
    private static uint _activeScore;
    private static uint _activeJob;
    private static (uint Id, string Note)? _pick;

    /// <summary>Dailies is about to start this mission for this reason; kept with the mission when it ends.</summary>
    public static void NotePick(uint missionId, string note) => _pick = (missionId, note);

    public static uint ActiveMission => _active;

    /// <summary>Missions that have ended since the plugin loaded, repeats included (a repeat earns points too).</summary>
    public static int EndedCount { get; private set; }

    /// <summary>When the last mission ended; MinValue when none since the plugin loaded.</summary>
    public static DateTime LastEnded { get; private set; } = DateTime.MinValue;

    /// <summary>When the current mission started (seen by the tick); MinValue when none.</summary>
    public static DateTime ActiveSince { get; private set; } = DateTime.MinValue;

    /// <summary>True once this character ended a mission at gold since the reset (seen while ICE was loaded).</summary>
    public static bool GoldToday(ulong cid) => Today(cid)?.Gold ?? false;

    /// <summary>Daily reset is 09:00 UTC; the "day" is the UTC date of the last reset.</summary>
    private static DateTime CurrentDay() => DateTime.UtcNow.AddHours(-9).Date;

    /// <summary>This character's entry for today; null when there's none or it's from an earlier day.</summary>
    private static Config.DailiesDay? Today(ulong cid)
        => C.Dailies_Today.TryGetValue(cid, out var d) && d.Day == CurrentDay() ? d : null;

    /// <summary>
    /// Called from ICE's framework update in every mode, so missions done by hand or in another mode still count
    /// when Dailies starts later. Never throws: an error is logged (at most once a minute) and the frame goes on.
    /// </summary>
    public static void Tick()
    {
        try
        {
            TickInner();
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("Dailies: done tracker error", 60_000))
                IceLogging.Error($"[Dailies] done tracker: {ex.Message}");
        }
    }

    private static void TickInner()
    {
        var cid = (ulong)Player.CID;
        if (cid == 0)
            return;

        var mgr = WKSManager.Instance();
        if (mgr == null)
            return;

        var custom = (WKSManagerCustom*)mgr;
        uint current = custom->CurrentMissionId;
        if (current != 0 && current == _active)
        {
            _activeRank = custom->CurrentRank;
            _activeScore = Math.Max(_activeScore, CosmicHandler.GetScore());
            StatSnapshot.Note();
        }
        if (current == _active && cid == _activeCid)
            return;

        // A mission that was active is now over (turned in, failed or abandoned): it counts as done today.
        if (_active != 0 && _activeCid != 0)
        {
            var today = Today(_activeCid);
            if (today == null)
                C.Dailies_Today[_activeCid] = today = new Config.DailiesDay { Day = CurrentDay() };
            today.Missions.Add(_active);
            if (_activeRank == WKSManagerCustom.MissionRank.Gold)
                today.Gold = true;
            // Master (Tool Mastery) missions end with their own rank code (6) and have no bronze / silver / gold scores:
            // the gold mark is the 1000-point objective, one full-quality craft. Judge them by that.
            var master = CosmicHelper.SheetMissionDict.TryGetValue(_active, out var endedMaster) && endedMaster.IsMaster;
            if (master)
                _activeRank = _activeScore >= MasterObjective ? WKSManagerCustom.MissionRank.Gold : WKSManagerCustom.MissionRank.None;
            var picked = _pick is { } p && p.Id == _active;
            // Going for gold: a Dailies pick, or Gold Completion, while Perigee was running (see GoldRecord).
            var running = SchedulerMain.State != IceState.Idle;
            // Criticals end without a rank here (even golded ones read "None"), so they can't be judged.
            var critical = CosmicHelper.SheetMissionDict.TryGetValue(_active, out var endedSheet) && endedSheet.IsCritical;
            // A mission ICE accepted only to abandon it for a re-roll isn't a try (re-roll abandons used to be
            // recorded as gold misses, dozens per mission).
            var rerolled = _active == global::ICE.Scheduler.Tasks.Task_CheckMissions.RerollMissionId && _activeRank != WKSManagerCustom.MissionRank.Gold;
            var wentForGold = running && (picked || C.SelectedMode == ModeSelect.MissionGoldMode) && !critical && !rerolled;
            var took = ActiveSince != DateTime.MinValue ? (DateTime.Now - ActiveSince).TotalSeconds : (double?)null;
            var record = GoldRecord.Note(_activeCid, _active, _activeRank, wentForGold, took, GearSetup.For(_activeJob));
            today.Log.Add(new Config.DailiesDoneEntry
            {
                Id = _active,
                EndedUtc = DateTime.UtcNow,
                Result = _activeRank.ToString(),
                Territory = _activeTerritory,
                Job = _activeJob,
                Pick = picked ? _pick!.Value.Note : "",
            });
            // Score against the thresholds and the time limit: how close a miss was, and whether time ran out.
            var thresholds = master ? $"score {_activeScore} (master objective {MasterObjective})"
                : endedSheet != null ? $"score {_activeScore} (bronze {endedSheet.BronzeScore}, silver {endedSheet.SilverScore}, gold {endedSheet.GoldScore})" : $"score {_activeScore}";
            var limit = TimeLimitSeconds(_active);
            var timeText = limit > 0 && took is { } tl ? $" | time limit {limit}s{(tl >= limit - 5 ? " (ran out)" : "")}" : "";
            var crafts = CraftLog.Details(_active);
            CraftLog.Clear(_active);
            if (DailiesLog.Enabled)
            {
                var name = CosmicHelper.SheetMissionDict.TryGetValue(_active, out var sm) ? sm.Name : "?";
                DailiesLog.Write("mission ended",
                    $"[{_active}] {name} | {(Job)_activeJob} | result {_activeRank} | took {(took is { } t ? $"{t:0}s" : "?")} | gold today {today.Gold}\n" +
                    $"{thresholds}{timeText}\n" +
                    (endedSheet != null && endedSheet.Jobs.Any(j => j >= 8 && j <= 15) ? CraftLog.Text(crafts) + "\n" : "") +
                    $"this character on it: {GoldRecord.Text(record)}{(wentForGold || _activeRank == WKSManagerCustom.MissionRank.Gold ? "" : " (not counted: target unknown)")}\n" +
                    (picked ? _pick!.Value.Note : "not picked by Dailies (by hand or another mode)"));
            }
            if (Conditions.ConditionsLog.Enabled)
            {
                var f = new List<(string, object?)>(Conditions.ConditionsLog.Mission(_active))
                {
                    ("result", _activeRank.ToString()), ("seconds", took is { } s ? (double?)Math.Round(s) : null),
                    ("job", ((Job)_activeJob).ToString()), ("mode", C.SelectedMode.ToString()), ("running", running),
                    ("wentForGold", wentForGold), ("gear", GearSetup.For(_activeJob)), ("record", GoldRecord.Text(record)),
                    ("score", _activeScore), ("bronze", endedSheet?.BronzeScore), ("silver", endedSheet?.SilverScore), ("gold", master ? MasterObjective : endedSheet?.GoldScore),
                    ("timeLimit", limit > 0 ? (uint?)limit : null), ("crafts", crafts), ("stats", StatSnapshot.Fields()),
                };
                Conditions.ConditionsLog.Write("mission_end", f.ToArray());
            }
            if (picked)
                _pick = null;
            C.SaveDebounced();
            EndedCount++;
            LastEnded = DateTime.Now;
        }

        _active = current;
        _activeCid = cid;
        _activeRank = WKSManagerCustom.MissionRank.None;
        _activeScore = 0;
        StatSnapshot.Clear();
        ActiveSince = current != 0 ? DateTime.Now : DateTime.MinValue;
        _activeTerritory = Player.Territory.RowId;
        _activeJob = (uint)Player.Job;
    }
}
