using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Utilities.Dailies;

/// <summary>
/// Gold Completion across crafters ("all crafters" setting, on when the run starts on a crafter): the goal is to gold
/// every mission of the crafters wearing a soul crystal as soon as possible, so the crystal can move on to the next
/// class. The pool is every ungolded mission of a crafter with a soul crystal in its gearset, plus the untried ungolded
/// missions of crafters without one (a first try often golds: EX → EX+ chains can be done without a crystal; chains
/// that start at EX+ can't, see <see cref="ExPlusChain"/>), plus the
/// golded missions that spawn an ungolded sequential the pool wants. Off, or starting on a gatherer: ICE's one class.
/// </summary>
public static class GoldPool
{
    public const uint FirstCrafter = 8, LastCrafter = 15; // CRP..CUL
    public static IEnumerable<uint> Crafters => Enumerable.Range((int)FirstCrafter, (int)(LastCrafter - FirstCrafter + 1)).Select(j => (uint)j);
    public static bool IsCrafter(uint job) => job >= FirstCrafter && job <= LastCrafter;

    /// <summary>Gold Completion picks from every class's board whenever the setting is on, whatever class the run
    /// starts on (it used to need a crafter: starting on a gatherer fell back to ICE's picker, which re-golded spawners
    /// and ran EX+ chains without a crystal).</summary>
    public static bool Active => C.Perigee_GoldAllCrafters;

    /// <summary>Classes the pool covers: crafters and gatherers (CRP..FSH).</summary>
    public static bool InPool(uint job) => job >= FirstCrafter && job <= 18;

    /// <summary>Gold Completion's pick group for a class: 0 a crafter with its soul crystal, 1 a gatherer, 2 a crafter
    /// without one.</summary>
    public static int ClassRank(uint job, IReadOnlySet<uint> crystals) => crystals.Contains(job) ? 0 : !IsCrafter(job) ? 1 : 2;

    /// <summary>A mission's pick group: its best class (a dual-class mission goes with its better class).</summary>
    public static int MissionRank(CosmicHelper.CosmicInfo m, IReadOnlySet<uint> crystals) =>
        m.Jobs.Where(InPool).Select(j => ClassRank(j, crystals)).DefaultIfEmpty(2).Min();

    /// <summary>Crafters with a soul crystal in their gearset.</summary>
    public static HashSet<uint> Crystals() => Crafters.Where(j => GearSetup.For(j).Contains("soul crystal")).ToHashSet();

    /// <summary>True when the pool wants this ungolded mission (level allowing, not stopped for this character): any
    /// gatherer's (no crystal to wait for), or a crafter's when the class has a soul crystal or the mission has no gold
    /// try yet and isn't in a chain that starts at EX+.</summary>
    public static bool Wants(ulong cid, uint id, CosmicHelper.CosmicInfo m, IReadOnlySet<uint> crystals)
    {
        if (m.Jobs.Count == 0 || !InPool(m.Jobs[0]) || m.IsMaster || UnsupportedMissions.Ids.Contains(id))
            return false;
        if (m.Jobs.Any(j => Player.GetLevel((Job)j) < m.Level))
            return false;
        if (CosmicHandler.MissionStatus(id) == CosmicHelper.Status.Gold || GoldRecord.Stopped(cid, id))
            return false;
        if (NoFishPreset(id, m) && !Untried(cid, id)
            && (NeedsFishPreset(cid, id, m) || DateTime.UtcNow - GoldRecord.LastMiss(cid, id) < FishLuckRetry))
            return false;
        return !IsCrafter(m.Jobs[0]) || crystals.Contains(m.Jobs[0]) || (Untried(cid, id) && !ExPlusChain(id));
    }

    /// <summary>The whole chain a mission belongs to, first to last (one branch: the first next found).</summary>
    public static List<uint> ChainOf(uint id)
    {
        var chain = new List<uint>();
        if (!CosmicHelper.SheetMissionDict.TryGetValue(id, out var m))
            return chain;
        var head = id;
        var hops = 0;
        while (hops++ < 10 && m.IsSequence && m.PreviousMissionId != 0
               && CosmicHelper.SheetMissionDict.TryGetValue(m.PreviousMissionId, out var prev))
        {
            head = m.PreviousMissionId;
            m = prev;
        }
        chain.Add(head);
        for (var i = 0; i < 10; i++)
        {
            var cur = chain[^1];
            var next = CosmicHelper.SheetMissionDict.FirstOrDefault(kv => kv.Value.IsSequence && kv.Value.PreviousMissionId == cur).Key;
            if (next == 0 || chain.Contains(next))
                break;
            chain.Add(next);
        }
        return chain;
    }

    /// <summary>How risky an EX+ chain looks for this character without a crystal: 3 = its last mission has failed
    /// tries, 2 = an earlier one has, 1 = no failures yet.</summary>
    public static int ChainRisk(ulong cid, List<uint> chain)
    {
        static bool Golded(uint id) => CosmicHandler.MissionStatus(id) == CosmicHelper.Status.Gold;
        int Failed(uint id) => GoldRecord.Get(cid, id) is { } r ? Math.Max(0, r.GoldTries - r.Golds) : 0;
        if (chain.Count == 0)
            return 1;
        var last = chain[^1];
        if (!Golded(last) && Failed(last) > 0)
            return 3;
        return chain.Take(chain.Count - 1).Any(id => Failed(id) > 0) ? 2 : 1;
    }

    private static HashSet<uint>? _chainStarts;

    /// <summary>True for any mission of a sequential chain that starts at EX+ (I, II and III alike). Without a soul
    /// crystal these fail on III (Expert recipes, Expert solver, still Depleted), and I/II only lead there, so
    /// Gold Completion leaves them to crystal classes. Chains starting lower (A → EX → EX+, EX → EX+) stay in.</summary>
    public static bool ExPlusChain(uint id)
    {
        if (!CosmicHelper.SheetMissionDict.TryGetValue(id, out var m))
            return false;
        _chainStarts ??= CosmicHelper.SheetMissionDict.Values.Where(x => x.IsSequence && x.PreviousMissionId != 0)
            .Select(x => x.PreviousMissionId).ToHashSet();
        if (!m.IsSequence && !_chainStarts.Contains(id))
            return false; // not in a chain
        var hops = 0;
        while (hops++ < 10 && m.IsSequence && m.PreviousMissionId != 0
               && CosmicHelper.SheetMissionDict.TryGetValue(m.PreviousMissionId, out var prev))
            m = prev;
        return m.Rank == 6;
    }

    /// <summary>
    /// A fishing mission with no AutoHook preset: neither a built-in one (ICE and Perigee ship them for nearly every
    /// fishing mission) nor one the user named in the mission's settings. AutoHook then fishes with the user's global
    /// preset. Tried and never even completed (bronze) → it needs a preset, left out until it has one; completed without
    /// one → gold is luck, retried now and then (<see cref="FishLuckRetry"/>). Untried ones get their first try either
    /// way.
    /// </summary>
    public static bool NoFishPreset(uint id, CosmicHelper.CosmicInfo m) =>
        m.IsFishMission && m.Fish_Presets.Count == 0
        && !(C.MissionConfig.TryGetValue(id, out var mc) && !mc.Use_BuildinPreset && !string.IsNullOrEmpty(mc.AutoHookPresetName));

    /// <summary>A fishing mission with no preset that has had <see cref="FishPresetTries"/> gold tries and was never
    /// completed (see <see cref="NoFishPreset"/>): skipped until it has one. Kept conservative (don't cull while it's
    /// unclear what AutoHook does with the user's global preset); before that, misses only wait
    /// (<see cref="FishLuckRetry"/>).</summary>
    public static bool NeedsFishPreset(ulong cid, uint id, CosmicHelper.CosmicInfo m) =>
        NoFishPreset(id, m) && CosmicHandler.MissionStatus(id) == CosmicHelper.Status.None
        && GoldRecord.Get(cid, id) is { GoldTries: >= FishPresetTries };

    /// <summary>Gold tries without ever completing before a no-preset fishing mission counts as needing a preset.</summary>
    public const int FishPresetTries = 5;

    /// <summary>A no-preset fishing mission that has been completed is retried this long after its last miss.</summary>
    public static readonly TimeSpan FishLuckRetry = TimeSpan.FromHours(3);

    /// <summary>No gold try in this character's record, and the game doesn't have it as completed (below gold): the
    /// game's own flag covers tries Perigee never saw (by hand, or before the record existed; e.g. a CUL EX+ tried
    /// earlier still showed as untried).</summary>
    public static bool Untried(ulong cid, uint id) => GoldRecord.Get(cid, id) is not { GoldTries: > 0 }
        && CosmicHandler.MissionStatus(id) == CosmicHelper.Status.None;

    /// <summary>The wanted ungolded missions further down a golded spawner's chain: its next one if wanted, or, through
    /// golded ones in between, a later one (I and II golded, III failed: golding I again is how III comes back; it was
    /// only looking one step ahead, so such a chain could never be redone).</summary>
    public static List<uint> SpawnsWanted(ulong cid, uint id, IReadOnlySet<uint> crystals, int depth = 0)
    {
        var found = new List<uint>();
        if (depth > 5)
            return found;
        foreach (var (nextId, next) in CosmicHelper.SheetMissionDict)
        {
            if (!next.IsSequence || next.PreviousMissionId != id)
                continue;
            if (Wants(cid, nextId, next, crystals))
                found.Add(nextId);
            else if (CosmicHandler.MissionStatus(nextId) == CosmicHelper.Status.Gold && !GoldRecord.Stopped(cid, nextId))
                found.AddRange(SpawnsWanted(cid, nextId, crystals, depth + 1));
        }
        return found;
    }

    /// <summary>The missions after this one in its chain.</summary>
    public static IEnumerable<uint> ChainAfter(uint id) => ChainOf(id).SkipWhile(x => x != id).Skip(1);

    /// <summary>Wanted, or a golded mission whose ungolded sequential is wanted (golding it again spawns that one).</summary>
    public static bool WantsOrSpawns(ulong cid, uint id, CosmicHelper.CosmicInfo m, IReadOnlySet<uint> crystals)
    {
        if (Wants(cid, id, m, crystals))
            return true;
        if (CosmicHandler.MissionStatus(id) != CosmicHelper.Status.Gold || m.Jobs.Count == 0 || !InPool(m.Jobs[0]))
            return false;
        if (m.Jobs.Any(j => Player.GetLevel((Job)j) < m.Level) || GoldRecord.Stopped(cid, id))
            return false;
        // Re-golding a spawner with no fishing preset is luck again: not worth a window.
        if (NoFishPreset(id, m))
            return false;
        return SpawnsWanted(cid, id, crystals).Count > 0;
    }

    // ---------- progress across every moon (Information panel, chat alert) ----------

    public record ClassProgress(uint Job, bool Crystal, int Total, int Golded, Dictionary<string, int> LeftByMoon, List<uint> Ungolded)
    {
        public int Left => Total - Golded;
    }

    private static List<ClassProgress>? _progress;
    private static DateTime _progressAt;

    /// <summary>Every class, crafters then gatherers (CRP..FSH).</summary>
    public static IEnumerable<uint> AllClasses => Enumerable.Range((int)FirstCrafter, 11).Select(j => (uint)j);

    /// <summary>Per class (crafters and gatherers): its missions on every moon (criticals and provisionals included;
    /// Tool Mastery and ICE's unsupported list left out) and how many are golded. Cached for 5 seconds.</summary>
    public static List<ClassProgress> Progress()
    {
        if (_progress != null && (DateTime.Now - _progressAt).TotalSeconds < 5)
            return _progress;
        var list = new List<ClassProgress>();
        foreach (var job in AllClasses)
        {
            int total = 0, golded = 0;
            var left = new Dictionary<string, int>();
            var ungolded = new List<uint>();
            foreach (var (id, m) in CosmicHelper.SheetMissionDict)
            {
                if (!m.Jobs.Contains(job) || m.IsMaster || UnsupportedMissions.Ids.Contains(id))
                    continue;
                total++;
                if (CosmicHandler.MissionStatus(id) == CosmicHelper.Status.Gold)
                    golded++;
                else
                {
                    var moon = CosmicMoonRegistry.ByTerritoryId.TryGetValue(m.TerritoryId, out var mo) ? mo.DisplayName : m.TerritoryId.ToString();
                    left[moon] = left.TryGetValue(moon, out var n) ? n + 1 : 1;
                    ungolded.Add(id);
                }
            }
            if (total > 0)
                list.Add(new ClassProgress(job, IsCrafter(job) && GearSetup.For(job).Contains("soul crystal"), total, golded, left, ungolded)); // gatherers have none
        }
        _progressAt = DateTime.Now;
        return _progress = list;
    }

    /// <summary>"CRP, WVR" — classes with a soul crystal whose missions are golded on every moon.</summary>
    public static List<uint> CrystalsDone() => Progress().Where(p => p.Crystal && p.Left == 0).Select(p => p.Job).ToList();

    /// <summary>True when a crystal has somewhere to go: a crafter without one still has missions to gold.</summary>
    public static bool CrystalCanMove() => Progress().Any(p => IsCrafter(p.Job) && !p.Crystal && p.Left > 0);

    private static readonly HashSet<uint> _announced = new();

    /// <summary>Gold Completion: once per session per class, a chat line when a crafter with a soul crystal has
    /// nothing left to gold anywhere, so its crystal can move on.</summary>
    public static void AnnounceDone()
    {
        _progress = null; // a mission may have just been golded
        var canMove = CrystalCanMove();
        foreach (var job in CrystalsDone())
            if (_announced.Add(job))
                IceLogging.ChatInfo($"{(Job)job} is golded on all moons" +
                    (canMove ? ": its soul crystal can move on to another class." : "."), "[Perigee]");
    }

    /// <summary>Anything left for the pool on any moon (board aside).</summary>
    public static bool AnyLeft()
    {
        var cid = (ulong)Player.CID;
        var crystals = Crystals();
        return CosmicHelper.SheetMissionDict.Any(kv => Wants(cid, kv.Key, kv.Value, crystals));
    }
}
