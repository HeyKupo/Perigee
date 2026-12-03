using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Utilities.Dailies;

/// <summary>
/// "Moon today": which moon pays off most for what the character is doing, per mode — Gold Completion (ungolded
/// missions), Relic Grind (research), Leveling (XP), Dailies (the character's perks, which are the other modes in
/// miniature). Each moon is planned with the Dailies planner for that mode's goal, from anywhere: today's boards and
/// what's up can't be read away from a moon, so every eligible mission there counts and gatherer missions count as
/// "area". The moon the player is on is planned the same way, so moons compare fairly. Read-only: no mode acts on it.
/// </summary>
public static class MoonChoice
{
    // ---------- moon priority (per character, like the perks) ----------

    /// <summary>Oldest moon first: older moons' credit is worth more for gamba, and the newest is usually the busiest.</summary>
    public static List<uint> DefaultOrder()
        => CosmicMoonRegistry.All.OrderBy(m => m.MaxRelicStage).Select(m => m.TerritoryId).ToList();

    /// <summary>Stored as territory ids in order, "1237,1291,1310,1319"; empty = <see cref="DefaultOrder"/>. Moons
    /// missing from the text (e.g. added later) go at the end, oldest first.</summary>
    public static List<uint> Parse(string? text)
    {
        var list = new List<uint>();
        foreach (var raw in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (uint.TryParse(raw, out var id) && CosmicMoonRegistry.ByTerritoryId.ContainsKey(id) && !list.Contains(id))
                list.Add(id);
        foreach (var id in DefaultOrder())
            if (!list.Contains(id))
                list.Add(id);
        return list;
    }

    public static string Format(IEnumerable<uint> order) => string.Join(",", order);

    /// <summary>The current character's moon priority (per-character setting, else the global default).</summary>
    public static List<uint> Current() => Parse(Char_Info.Dailies_MoonPriority);

    // ---------- gold chain per moon ----------

    /// <summary>Remembers the gold chain read on the moon the player is on (each moon keeps its own).</summary>
    public static void RememberChain(uint territory, int? chain)
    {
        var cid = (ulong)Player.CID;
        if (cid == 0 || chain == null || !CosmicMoonRegistry.ByTerritoryId.ContainsKey(territory))
            return;
        if (!C.Dailies_Chains.TryGetValue(cid, out var chains))
            C.Dailies_Chains[cid] = chains = new();
        if (chains.TryGetValue(territory, out var old) && old == chain.Value)
            return;
        chains[territory] = chain.Value;
        C.SaveDebounced();
    }

    /// <summary>This character's gold chain on a moon as last seen there; null when it hasn't been seen yet.</summary>
    public static int? RememberedChain(uint territory)
        => C.Dailies_Chains.TryGetValue((ulong)Player.CID, out var chains) && chains.TryGetValue(territory, out var c) ? c : null;

    // ---------- what each mode is after ----------

    /// <summary>A mode's goal for moon choice. <see cref="Objective"/> null = the Dailies mode's own perks.</summary>
    /// <param name="AllClasses">Dailies: the day's three missions spread over classes. The grind modes work one class
    /// at a time and run many missions, so a moon counts the selected class's best missions.</param>
    public record Target(ModeSelect Mode, string Description, DailiesPlanner.Objective? Objective, bool AllClasses);

    /// <summary>The modes moon choice can judge (Standard and Agenda: the player picks the missions).</summary>
    public static readonly ModeSelect[] Modes =
        { ModeSelect.DailiesMode, ModeSelect.MissionGoldMode, ModeSelect.RelicMode, ModeSelect.LevelMode };

    public static string ModeName(ModeSelect mode) => mode switch
    {
        ModeSelect.DailiesMode => "Dailies",
        ModeSelect.MissionGoldMode => "Gold Completion",
        ModeSelect.RelicMode => "Relic Grind",
        ModeSelect.LevelMode => "Leveling",
        _ => mode.ToString(),
    };

    public static Target? TargetFor(ModeSelect mode)
    {
        var job = Mission_Settings.SelectedJob;
        var one = new HashSet<uint> { job };
        switch (mode)
        {
            case ModeSelect.DailiesMode:
                var perks = DailiesPerks.Current();
                return new(mode, $"this character's perks ({(perks.Count == 0 ? "none" : string.Join(" > ", perks))})", null, true);
            case ModeSelect.MissionGoldMode:
                // Leveling after Gold only so a class below 100 takes part (its D–B missions); it breaks ties by XP.
                return new(mode, $"ungolded missions for {(Job)job}, provisional / EX / EX+ included",
                    new(new() { DailiesPerk.Gold, DailiesPerk.Leveling }, DailiesHardMissions.Everything(), one), false);
            case ModeSelect.RelicMode:
                var jobs = C.FarmAllRelics ? C.RelicJobs.Where(kv => kv.Value).Select(kv => kv.Key).ToHashSet() : one;
                return new(mode, $"relic research for {string.Join(", ", jobs.OrderBy(j => j).Select(j => ((Job)j).ToString()))}",
                    new(new() { DailiesPerk.Relic, DailiesPerk.Leveling }, DailiesHardMissions.Everything(), jobs), false);
            case ModeSelect.LevelMode:
                // Relic after Leveling: between moons with about equal XP, go where the research is.
                return new(mode, $"XP for {(Job)job} (lv {Player.GetLevel((Job)job)}), then research",
                    new(new() { DailiesPerk.Leveling, DailiesPerk.Relic }, new DailiesHardMissions(), one), false);
            default:
                return null;
        }
    }

    // ---------- scoring ----------

    /// <summary>One class's part in a moon's score: its best missions there for the top perk.</summary>
    public record ClassPart(DailiesPlanner.ClassEval Class, double Score, List<(uint Id, double Measure)> Top);

    public record MoonScore(
        uint Territory,
        string Name,
        bool Here,
        int Priority,                          // index in the moon priority (0 = most preferred)
        DailiesPerk? Top,                      // the goal's top perk (decides first)
        Dictionary<DailiesPerk, double> Scores, // per perk of the goal
        List<ClassPart> Parts,                 // the classes behind the top perk's score, best first
        string Note);

    public record Result(Target Target, List<MoonScore> Moons);

    /// <summary>Every moon for this mode's goal, best first; null for a mode it can't judge or before research loads.</summary>
    public static Result? Build(ModeSelect mode)
    {
        var target = TargetFor(mode);
        if (target == null || !DailiesMissionState.ResearchReady())
            return null;
        var chainHere = DailiesMissionState.GoldChain();
        RememberChain(Player.Territory.RowId, chainHere);
        // Done today only matters for Dailies (a repeat doesn't count toward "three types").
        var excluded = mode == ModeSelect.DailiesMode ? Task_Dailies.Excluded() : UnsupportedMissions.Ids.ToHashSet();
        return new Result(target, Evaluate(target, excluded, Task_Dailies.DronebitsCapped(), chainHere));
    }

    /// <summary>
    /// Per class: the average of its best missions on the moon for the perk (boards show only some missions, so depth
    /// beats one great mission) — two for Dailies, three for a grind mode. Per moon: Dailies adds its best three classes
    /// (a day's dailies); a grind mode takes its best class. Gold counts the ungolded missions it could pick instead.
    /// Moons are compared on the top perk in tiers, then the other perks in tiers, then the moon priority: a preference
    /// that only decides between moons the perks can't separate (e.g. a leveling class with about equal XP on two moons
    /// goes where the research is, whatever the priority), then the top perk exactly.
    /// </summary>
    private static List<MoonScore> Evaluate(Target target, IReadOnlySet<uint> excluded, bool dronebitsCapped, int? chainHere)
    {
        var here = Player.Territory.RowId;
        var priority = Current();
        var noBoards = new Dictionary<uint, HashSet<uint>>();
        var moons = new List<MoonScore>();
        List<DailiesPerk> perks = new();
        var perClass = target.AllClasses ? 2 : 3;

        foreach (var moon in CosmicMoonRegistry.All)
        {
            var isHere = moon.TerritoryId == here;
            var remembered = isHere ? chainHere : RememberedChain(moon.TerritoryId);
            var chain = remembered ?? 0;
            var plan = DailiesPlanner.Evaluate(chain, noBoards, excluded, null, dronebitsCapped, null, moon.TerritoryId, target.Objective);
            perks = plan.Perks;

            var scores = new Dictionary<DailiesPerk, double>();
            List<ClassPart> topParts = new();
            foreach (var perk in perks)
            {
                var parts = plan.Order.Where(c => c.Pool.Count > 0).Select(c => Part(perk, plan, c, perClass))
                    .OrderByDescending(p => p.Score).ToList();
                scores[perk] = perk == DailiesPerk.Gold ? parts.Sum(p => p.Score)
                    : target.AllClasses ? parts.Take(3).Sum(p => p.Score)
                    : parts.Select(p => p.Score).DefaultIfEmpty(0).Max();
                if (perk == perks[0])
                    topParts = parts.Where(p => p.Score > 0).Take(target.AllClasses ? 3 : 1).ToList();
            }

            var note = target.Mode is ModeSelect.DailiesMode or ModeSelect.MissionGoldMode
                ? (remembered == null ? "gold chain not seen here yet (assumed 0)" : $"gold chain {chain}") : "";
            if (perks.Contains(DailiesPerk.Tokens))
                note += (note.Length > 0 ? "; " : "") + "tokens only come from provisionals, which can't be seen from here";
            moons.Add(new MoonScore(moon.TerritoryId, moon.DisplayName, isHere, priority.IndexOf(moon.TerritoryId),
                perks.Count > 0 ? perks[0] : null, scores, topParts, note));
        }

        // Order: top perk in tiers, then the other perks in tiers, then moon priority, then the top perk exactly.
        var keys = new List<(Func<MoonScore, double> Key, double? Fraction)>();
        if (perks.Count > 0)
            keys.Add((m => m.Scores[perks[0]], TierFraction(perks[0])));
        foreach (var perk in perks.Skip(1))
            keys.Add((m => m.Scores[perk], TierFraction(perk)));
        keys.Add((m => -m.Priority, null));
        if (perks.Count > 0)
            keys.Add((m => m.Scores[perks[0]], null));
        return SortByTiers(moons, keys, 0);
    }

    /// <summary>One line per moon: "Sinus — Leveling: 25 + 20 + 10 (LTW, CUL, MIN)", "Phaenna — Gold: 7 ungolded".</summary>
    public static string Summary(MoonScore m, Target target)
    {
        if (m.Top is not { } top)
            return $"{m.Name} (no perks enabled: moon priority only)";
        if (m.Parts.Count == 0)
            return $"{m.Name} — {top}: nothing here";
        if (top == DailiesPerk.Gold)
            return $"{m.Name} — {m.Scores[DailiesPerk.Gold]:0} ungolded mission(s) it could pick ({string.Join(", ", m.Parts.Select(p => p.Class.Abbrev))})";
        var what = top switch { DailiesPerk.Leveling => "XP weight", DailiesPerk.Relic => "research value", _ => top.ToString() };
        return target.AllClasses
            ? $"{m.Name} — {top}: {string.Join(" + ", m.Parts.Select(p => p.Score.ToString("0")))} ({string.Join(", ", m.Parts.Select(p => p.Class.Abbrev))})"
            : $"{m.Name} — {m.Parts[0].Class.Abbrev}: {what} {m.Parts[0].Score:0} per mission (best {m.Parts[0].Top.Count})";
    }

    private static ClassPart Part(DailiesPerk perk, DailiesPlanner.Plan plan, DailiesPlanner.ClassEval c, int perClass)
    {
        var measured = c.Pool.Select(e => (e.Id, Measure: Measure(perk, plan, e))).OrderByDescending(x => x.Measure).ToList();
        if (perk == DailiesPerk.Gold)
            return new ClassPart(c, measured.Count(x => x.Measure > 0), measured.Where(x => x.Measure > 0).Take(perClass).ToList());
        var top = measured.Take(perClass).ToList();
        return new ClassPart(c, top.Count == 0 ? 0 : top.Average(x => x.Measure), top);
    }

    /// <summary>What a perk is after, for one mission: research value, XP, credit, tokens, Dronebits; Gold = 1 if ungolded.</summary>
    private static double Measure(DailiesPerk perk, DailiesPlanner.Plan plan, DailiesPlanner.PoolEntry e)
    {
        var m = CosmicHelper.SheetMissionDict[e.Id];
        return perk switch
        {
            DailiesPerk.Relic => e.Value,
            DailiesPerk.Leveling => e.Xp,
            DailiesPerk.Credit => plan.CosmoCapped ? 0 : m.CosmoCredit,
            DailiesPerk.Tokens => m.TokenItemId != 0 ? m.TokenItemAmount : 0,
            DailiesPerk.Dronebits => plan.DronebitsCapped ? 0 : m.DronebitReward,
            DailiesPerk.Gold => CosmicHandler.MissionStatus(e.Id) == CosmicHelper.Status.Gold ? 0 : 1,
            _ => 0,
        };
    }

    /// <summary>Moon scores are totals, so the tiers are proportional only (no "within 3" rule): 1 ungolded mission
    /// against 4 is a real difference.</summary>
    private static double TierFraction(DailiesPerk perk)
        => perk == DailiesPerk.Leveling ? DailiesPlanner.XpTierFraction : DailiesPlanner.TierFraction;

    /// <summary>Highest first, key by key; a key with a fraction only splits "same tier as the best" from the rest.</summary>
    private static List<MoonScore> SortByTiers(List<MoonScore> list, List<(Func<MoonScore, double> Key, double? Fraction)> keys, int i)
    {
        if (i >= keys.Count || list.Count <= 1)
            return list;
        var (key, fraction) = keys[i];
        Func<MoonScore, double> value = key;
        if (fraction is { } f)
        {
            var best = list.Max(key);
            value = m => best <= 0 || key(m) >= best * (1 - f) ? 1 : 0;
        }
        var result = new List<MoonScore>(list.Count);
        foreach (var group in list.GroupBy(value).OrderByDescending(g => g.Key))
            result.AddRange(SortByTiers(group.ToList(), keys, i + 1));
        return result;
    }
}
