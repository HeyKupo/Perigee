using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using ICE.Sounds;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.Dailies;
using ICE.Utilities.GatheringHelper;
using ICE.Utilities.GatheringHelper.RouteLoader;
using System.Collections.Generic;
using System.Linq;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace ICE.Scheduler.Tasks
{
    /// <summary>
    /// Perigee's part of the mission picker: Gold Completion's pick (GoldPick / GoldPickPool and its log line), Red Alert
    /// gathering / fishing missions accepted before travelling, and missions the game won't let us accept for now.
    /// Kept apart from ICE's file so upstream changes merge cleanly.
    /// </summary>
    internal static partial class Task_CheckMissions
    {
        /// <summary>Perigee: Red Alert gathering / fishing missions are accepted before the trip to the site.</summary>
        private static bool AcceptBeforeTravel(CosmicHelper.CosmicInfo sheetInfo)
            => sheetInfo.IsCritical && (sheetInfo.IsGatherMission || sheetInfo.IsFishMission);

        /// <summary>
        /// Perigee: travel to a gathering or fishing mission's spot. For a Red Alert (critical) mission the spots are at
        /// the alert site, so use the same travel as the turn-in trip: the Red Alert NPC teleport when the site is far
        /// (see Task_NavmeshMove.FindBestTravel), instead of crossing the moon.
        /// </summary>
        private static void MoveToMissionSpot(Vector3 destination, uint missionId, CosmicHelper.CosmicInfo sheetInfo)
        {
            if (sheetInfo.IsCritical)
                Task_NavmeshMove.Enqueue_RedAlertNavmesh(destination, missionId: missionId);
            else
                Task_NavmeshMove.Enqueue_NavmeshTask(destination);
        }

        // Perigee: missions the game won't let us accept right now: one just abandoned stays on the board, but accepting
        // it gives an error toast ("complete another mission first"). Marked when abandoning (NoteAbandoned), or after
        // refused accepts as a fallback. Skipped by the pickers until another mission
        // is completed (ClearAcceptBlocks), until its window closes (a weather / timed mission's next window brings a
        // new one that can be accepted), or after a long fallback time.
        private static readonly Dictionary<uint, DateTime> _acceptBlocked = new();
        private static uint _acceptMission;
        private static int _acceptTries;
        private const int AcceptTriesToBlock = 5;
        private static readonly TimeSpan AcceptBlockFor = TimeSpan.FromHours(3);

        /// <summary>How long a refused mission stays skipped: to the end of its open window if it has one, else the fallback.</summary>
        private static DateTime AcceptBlockedUntil(uint missionId)
        {
            var until = DateTime.UtcNow + AcceptBlockFor;
            if (Utilities.Conditions.ConditionSoon.All(new[] { missionId }).FirstOrDefault(w => w.FromUtc <= DateTime.UtcNow && w.ToUtc > DateTime.UtcNow) is { } window
                && window.ToUtc.AddMinutes(1) < until)
                until = window.ToUtc.AddMinutes(1);
            return until;
        }

        /// <summary>A mission is being abandoned: the game won't take it again until another mission is completed, so skip it
        /// from the start instead of learning that from refused accepts.</summary>
        internal static void NoteAbandoned(uint missionId)
        {
            if (missionId != 0)
                _acceptBlocked[missionId] = AcceptBlockedUntil(missionId);
        }

        /// <summary>A mission was completed: the game lets abandoned missions be accepted again.</summary>
        internal static void ClearAcceptBlocks() => _acceptBlocked.Clear();

        /// <summary>True while the game refuses this mission (see <see cref="_acceptBlocked"/>).</summary>
        internal static bool AcceptBlocked(uint missionId)
        {
            if (!_acceptBlocked.TryGetValue(missionId, out var until))
                return false;
            if (DateTime.UtcNow < until)
                return true;
            _acceptBlocked.Remove(missionId);
            return false;
        }

        /// <summary>Perigee: the last mission accepted only to be abandoned for a re-roll (not a gold try).</summary>
        internal static uint RerollMissionId { get; private set; }

        /// <summary>
        /// Perigee: Gold Completion's pick, across the critical, provisional and standard boards at once. Skips missions
        /// that are stopped for this character (crafter ran out of materials twice with its current gear, GoldRecord);
        /// takes Red Alert missions first (they don't wait), then the least recently missed — missions never missed
        /// (untried, or only golded spawners) before ones missed lately, so luck-based missions (fishing chains) keep
        /// getting tries without blocking the rest — then the best gold record.
        /// </summary>
        private static bool? GoldPick()
        {
            string tag = "[Check Missions: Gold Completion]";
            if (!(CosmicHandler.CanQueryMissionsWithoutUi() || (GenericHelpers.TryGetAddonMaster<WKSMission>("WKSMission", out var ui) && ui.IsAddonReady)))
            {
                ReOpenMissionUi(tag);
                return false;
            }
            // A Red Alert likely about to start (or on) on another moon with criticals you need: go there first.
            if (GoldHop.TryRedAlertHop())
                return true;
            if (GoldPool.Active)
                return GoldPickPool(tag);
            if (!CorrectJobTab(Mission_Settings.SelectedJob))
                return false;
            if (GpWait.IsGatherer(Mission_Settings.SelectedJob) && GpWait.Blocked)
            {
                if (EzThrottler.Throttle("Gold Completion: GP refill", 60_000))
                    IceLogging.Info($"Gold Completion: waiting for GP to refill ({Utilities.Conditions.RedAlerts.Span(DateTime.UtcNow + GpWait.Remaining())})", tag);
                return true;
            }

            var cid = (ulong)Player.CID;
            var prio = C.MissionTypePrio;
            var available = new HashSet<uint>();
            if (prio.Contains(MissionTypes.Critical))
                available.UnionWith(CosmicHandler.Critical_AvailableMissions());
            if (prio.Contains(MissionTypes.Provisional))
                available.UnionWith(CosmicHandler.Provisional_AvailableMissions());
            if (prio.Contains(MissionTypes.Standard))
                available.UnionWith(CosmicHandler.Basic_AvailableMissions());

            var stopped = new List<uint>();
            var candidates = new List<uint>();
            foreach (var (kind, ids) in MissionLibrary)
            {
                if (kind is MissionKind.Master or MissionKind.Unknown)
                    continue;
                foreach (var id in ids)
                {
                    if (!available.Contains(id) || candidates.Contains(id) || stopped.Contains(id) || AcceptBlocked(id))
                        continue;
                    if (GoldRecord.Stopped(cid, id))
                        stopped.Add(id);
                    else
                        candidates.Add(id);
                }
            }

            if (stopped.Count > 0 && EzThrottler.Throttle("Gold Completion: stopped list", 60_000))
                IceLogging.Info($"Up but stopped (ran out of materials {GoldRecord.DepletedToStop}x with this gear): " +
                    string.Join(", ", stopped.Select(id => $"[{id}] {CosmicHelper.SheetMissionDict[id].Name}")), tag);

            var pick = candidates
                .OrderByDescending(id => CosmicHelper.SheetMissionDict[id].IsCritical)
                .ThenBy(id => GoldRecord.LastMiss(cid, id))
                .ThenByDescending(id => GoldRecord.Get(cid, id) is { } r ? GoldRecord.Odds(r) ?? 0.5 : 0.5)
                .FirstOrDefault();
            if (pick == 0)
            {
                IceLogging.Info("Gold Completion: nothing to take on the board right now", tag);
                if (EzThrottler.Throttle("Conditions log: nothing up", 60_000))
                    Utilities.Conditions.ConditionsLog.Write("nothing_up", ("pool", false), ("stopped", stopped.Count), ("boardUp", available.Count));
                return true;
            }

            var info = CosmicHelper.SheetMissionDict[pick];
            var rec = GoldRecord.Get(cid, pick);
            IceLogging.Info($"Gold Completion pick: [{pick}] {info.Name}" +
                (rec == null ? " (no record yet)" : $" ({GoldRecord.Text(rec)})"), tag);
            LogGoldPick(pick, "one class", candidates.Count, rec);
            GoldHop.Reset();
            Insert_GrabMissionTask(pick);
            return true;
        }

        /// <summary>
        /// Perigee: Gold Completion across crafters (GoldPool). Reads every crafter's board from memory (no tab
        /// switching), keeps what the pool wants (all ungolded for a crafter with a soul crystal, untried ungolded for
        /// the rest, golded spawners of a wanted sequential), skips stopped missions, and orders: Red Alert first,
        /// least recently missed, soul crystal classes first, the class you're on (no job change), the gold record,
        /// then ICE's job priority. Changes class and grabs.
        /// </summary>
        private static bool? GoldPickPool(string tag)
        {
            if (!DailiesMissionState.TryRead(out var boards))
                return false;

            var cid = (ulong)Player.CID;
            var crystals = GoldPool.Crystals();
            var prio = C.MissionTypePrio;
            var stopped = new List<uint>();
            var candidates = new Dictionary<uint, uint>(); // mission → its class
            // GP not full (an abandon doesn't refill it): gathering missions wait; a crafter mission fits in meanwhile.
            var gpWait = GpWait.Remaining();
            var gpWaiting = 0;
            foreach (var (boardJob, jm) in boards)
            {
                if (!GoldPool.InPool(boardJob))
                    continue;
                var up = new List<uint>();
                if (prio.Contains(MissionTypes.Critical))
                    up.AddRange(jm.Critical);
                if (prio.Contains(MissionTypes.Provisional))
                {
                    up.AddRange(jm.Provisional);
                    up.AddRange(jm.Sequential);
                }
                if (prio.Contains(MissionTypes.Standard))
                    up.AddRange(jm.Basic);
                foreach (var id in up)
                {
                    if (candidates.ContainsKey(id) || stopped.Contains(id) || AcceptBlocked(id) || !CosmicHelper.SheetMissionDict.TryGetValue(id, out var m) || m.Jobs.Count == 0)
                        continue;
                    if (GoldRecord.Stopped(cid, id))
                        stopped.Add(id);
                    else if (GoldPool.WantsOrSpawns(cid, id, m, crystals))
                    {
                        if (gpWait > TimeSpan.Zero && GpWait.NeedsGp(m) && GpWait.WaitBeforeSetOff(m) > TimeSpan.Zero)
                            gpWaiting++;
                        else
                            candidates[id] = m.Jobs[0];
                    }
                }
            }

            if (stopped.Count > 0 && EzThrottler.Throttle("Gold Completion: stopped list", 60_000))
                IceLogging.Info($"Up but stopped (ran out of materials {GoldRecord.DepletedToStop}x with this gear): " +
                    string.Join(", ", stopped.Select(id => $"[{id}] {CosmicHelper.SheetMissionDict[id].Name}")), tag);
            if (gpWaiting > 0 && EzThrottler.Throttle("Gold Completion: GP refill", 60_000))
                IceLogging.Info($"{gpWaiting} gathering mission(s) up, waiting for GP to refill ({Utilities.Conditions.RedAlerts.Span(DateTime.UtcNow + gpWait)})", tag);

            // A golded spawner whose sequential is already up is done: take the sequential (it used to re-gold the
            // spawner, which the better gold record favored, and replace the sequential each time).
            var upAll = boards.Values.SelectMany(jm => jm.Basic.Concat(jm.Provisional).Concat(jm.Sequential).Concat(jm.Critical)).ToHashSet();
            foreach (var id in candidates.Keys.ToList())
                if (CosmicHandler.MissionStatus(id) == CosmicHelper.Status.Gold && GoldPool.ChainAfter(id).Any(upAll.Contains))
                    candidates.Remove(id);

            var current = (uint)Player.Job;
            // Soul crystals can only be moved 3 times a week, so freeing one matters more the fewer missions its class has
            // left: crystal classes go first, closest to done first. Rare conditions that are on now come before that
            // (early on, with plenty to gold anywhere, catching those is what counts).
            var left = GoldPool.Progress().ToDictionary(p => p.Job, p => p.Left);
            bool RareNow(uint id) => Utilities.Conditions.ConditionSoon.Pick(new[] { id }) is { } c
                && c.FromUtc <= DateTime.UtcNow && Utilities.Conditions.ConditionSoon.IsRare(c);
            int ClassRank(uint job) => crystals.Contains(job) ? 0 : !GoldPool.IsCrafter(job) ? 1 : 2;
            // A dual-class mission ranks by its better class (BTN/ARM goes with the gatherers even when ARM has no
            // crystal: the crafter half of a dual-class mission doesn't need one).
            int BestRank(uint id) => CosmicHelper.SheetMissionDict[id].Jobs.Where(GoldPool.InPool).Select(ClassRank).DefaultIfEmpty(ClassRank(candidates[id])).Min();
            // Classes an ungolded mission golds at once: a dual-class mission counts for both, so it goes first.
            int Classes(uint id) => CosmicHandler.MissionStatus(id) == CosmicHelper.Status.Gold ? 1
                : Math.Max(1, CosmicHelper.SheetMissionDict[id].Jobs.Count(GoldPool.InPool));
            // A golded spawner counts as missed when the mission it leads to was (re-golding I is how a failed III
            // comes back, so it waits like III would).
            DateTime ChainMiss(uint id)
            {
                var own = GoldRecord.LastMiss(cid, id);
                if (CosmicHandler.MissionStatus(id) != CosmicHelper.Status.Gold)
                    return own;
                foreach (var t in GoldPool.SpawnsWanted(cid, id, crystals))
                    if (GoldRecord.LastMiss(cid, t) > own)
                        own = GoldRecord.LastMiss(cid, t);
                return own;
            }
            var pick = candidates.Keys
                .OrderByDescending(id => CosmicHelper.SheetMissionDict[id].IsCritical)
                .ThenByDescending(RareNow)
                // A crafter with a soul crystal (to free it), then gatherers (luck, not gear), then the untried missions
                // of crafters without one.
                .ThenBy(BestRank)
                // A weather / timed mission that's up now goes before what's always there: its window closes, the
                // others wait. A miss doesn't move it back while the window lasts.
                .ThenByDescending(id => CosmicHelper.SheetMissionDict[id] is var mi && (mi.IsWeather || mi.IsTimed))
                .ThenByDescending(Classes)
                // Within a group: untried / never missed first, then the least recently missed (a mission that just
                // failed waits behind a fresh one on another crystal class), then the crystal class closest to done.
                .ThenBy(ChainMiss)
                .ThenBy(id => crystals.Contains(candidates[id]) ? left.GetValueOrDefault(candidates[id], int.MaxValue) : 0)
                .ThenBy(id => CosmicHandler.MissionStatus(id) == CosmicHelper.Status.Gold) // ungolded before spawners
                .ThenByDescending(id => candidates[id] == current)
                .ThenByDescending(id => GoldRecord.Get(cid, id) is { } r ? GoldRecord.Odds(r) ?? 0.5 : 0.5)
                .ThenBy(id => C.JobPrio.IndexOf(candidates[id]) is var i && i >= 0 ? i : int.MaxValue)
                .FirstOrDefault();
            if (pick == 0)
            {
                if (EzThrottler.Throttle("Gold Completion: nothing up", 30_000))
                    IceLogging.Info("Gold Completion: nothing for the crafters to take on the boards right now", tag);
                if (EzThrottler.Throttle("Conditions log: nothing up", 60_000))
                    Utilities.Conditions.ConditionsLog.Write("nothing_up", ("pool", true), ("stopped", stopped.Count),
                        ("crystals", string.Join(",", crystals.Select(j => ((Job)j).ToString()))));
                return true;
            }

            var job = candidates[pick];
            var info = CosmicHelper.SheetMissionDict[pick];
            var rec = GoldRecord.Get(cid, pick);
            var why = CosmicHandler.MissionStatus(pick) == CosmicHelper.Status.Gold ? ", golded: spawns an ungolded sequential"
                : crystals.Contains(job) ? ", soul crystal" : !GoldPool.IsCrafter(job) ? ", gatherer" : ", untried (no soul crystal)";
            IceLogging.Info($"Gold Completion pick: {(Job)job} [{pick}] {info.Name}{why}" +
                (rec == null ? " (no record yet)" : $" ({GoldRecord.Text(rec)})"), tag);
            LogGoldPick(pick, why.TrimStart(',', ' '), candidates.Count, rec);
            GoldHop.Reset();
            GoldPool.AnnounceDone();
            Mission_Settings.SelectedJob = job;
            CorrectJobTab(job);
            Insert_GrabMissionTask(pick);
            return true;
        }

        /// <summary>Conditions log: a Gold Completion pick, how long after arriving / the last hop, and the candidates.</summary>
        private static void LogGoldPick(uint pick, string why, int candidates, global::ICE.ConfigFiles.Config.MissionGoldRecord? rec)
        {
            if (!Utilities.Conditions.ConditionsLog.Enabled)
                return;
            var f = new List<(string, object?)>(Utilities.Conditions.ConditionsLog.Mission(pick))
            {
                ("why", why), ("candidates", candidates), ("record", rec == null ? null : GoldRecord.Text(rec)),
                ("minutesSinceArrival", Math.Round((DateTime.UtcNow - Utilities.Conditions.ConditionsWatch.ArrivedUtc).TotalMinutes, 1)),
                ("minutesSinceHop", GoldHop.LastHopUtc == DateTime.MinValue ? null : (double?)Math.Round((DateTime.UtcNow - GoldHop.LastHopUtc).TotalMinutes, 1)),
                ("lastHopKind", GoldHop.LastHopKind),
            };
            Utilities.Conditions.ConditionsLog.Write("pick", f.ToArray());
        }
    }
}
