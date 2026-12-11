using ECommons.GameHelpers;
using ICE.Utilities.Conditions;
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
                if (GoldPool.Active)
                {
                    var crystals = GoldPool.Crystals();
                    var names = crystals.Count == 0 ? "none" : string.Join(", ", crystals.OrderBy(j => j).Select(j => ((Job)j).ToString()));
                    return new(mode, $"ungolded missions: gatherers', crafters' with a soul crystal ({names}), untried ones for the other crafters",
                        new(new() { DailiesPerk.Gold, DailiesPerk.Leveling }, DailiesHardMissions.Everything(), GoldPool.AllClasses.ToHashSet()), false);
                }
                // Leveling after Gold only so a class below 100 takes part (its D–B missions); it breaks ties by XP.
                return new(mode, $"ungolded missions for {(Job)job}, provisional / EX / EX+ included",
                    new(new() { DailiesPerk.Gold, DailiesPerk.Leveling }, DailiesHardMissions.Everything(), one), false);
            case ModeSelect.RelicMode:
                // The class Relic Grind would pick (RelicClass); ICE's "farm all relics" config is no longer used upstream.
                var relicJob = RelicClass.Peek();
                var jobs = relicJob != 0 ? new HashSet<uint> { relicJob } : one;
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
        string Note,
        MoonWant Wants = MoonWant.None,        // this character's wants for the moon (MoonWants, effective)
        string? Excluded = null,               // why the moon is left out ("only when necessary", nothing needed)
        string? Allowed = null);               // why an "only when necessary" moon still counts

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
        _poolCrystals = mode == ModeSelect.MissionGoldMode && GoldPool.Active ? GoldPool.Crystals() : null;
        try
        {
            return new Result(target, Evaluate(target, excluded, Task_Dailies.DronebitsCapped(), chainHere));
        }
        finally
        {
            _poolCrystals = null;
        }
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
        var wants = MoonWants.Current();
        // moon → class → research types it still needs that its missions there give ("only when necessary")
        var neededTypes = new Dictionary<uint, Dictionary<uint, HashSet<int>>>();

        foreach (var moon in CosmicMoonRegistry.All)
        {
            var isHere = moon.TerritoryId == here;
            var remembered = isHere ? chainHere : RememberedChain(moon.TerritoryId);
            var chain = remembered ?? 0;
            // Gold Completion: every critical and provisional (all EX+, timed and weather ones) counts, weighted by how
            // likely it comes up soon (GoldChance); the planner otherwise takes them only while seen up, which left a
            // character with only EX+ missions to go scoring 0 on every moon.
            var anyUp = target.Mode == ModeSelect.MissionGoldMode ? SpecialMissions : null;
            var plan = DailiesPlanner.Evaluate(chain, noBoards, excluded, anyUp, dronebitsCapped, anyUp, moon.TerritoryId, target.Objective);
            perks = plan.Perks;
            neededTypes[moon.TerritoryId] = plan.Classes.GroupBy(c => c.Job).ToDictionary(g => g.Key, g => g
                .SelectMany(c => c.Pool.SelectMany(e => CosmicHelper.SheetMissionDict.TryGetValue(e.Id, out var pm)
                    ? pm.RelicXpInfo.Keys : Enumerable.Empty<int>()).Where(t => c.NeedTypes.Contains(t)))
                .ToHashSet());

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
            var want = MoonWants.For(wants, moon.TerritoryId);
            if ((want & ~MoonWant.OnlyWhenNecessary) != 0)
                note += (note.Length > 0 ? "; " : "") + "wants " + MoonWants.Text(want);
            moons.Add(new MoonScore(moon.TerritoryId, moon.DisplayName, isHere, priority.IndexOf(moon.TerritoryId),
                perks.Count > 0 ? perks[0] : null, scores, topParts, note, want));
        }

        // "Only when necessary": left out unless the goal needs something this moon can give today — ungolded missions
        // when gold is in the goal, or research a class needs that no other moon's missions give (e.g. VII on Auxesia).
        var goldInGoal = perks.Contains(DailiesPerk.Gold);
        var relicInGoal = perks.Contains(DailiesPerk.Relic);
        for (var i = 0; i < moons.Count; i++)
        {
            var m = moons[i];
            if (!m.Wants.HasFlag(MoonWant.OnlyWhenNecessary))
                continue;
            var why = new List<string>();
            if (goldInGoal && m.Scores.TryGetValue(DailiesPerk.Gold, out var ungolded) && ungolded > 0)
                why.Add($"{ungolded:0} ungolded");
            if (relicInGoal && neededTypes.TryGetValue(m.Territory, out var mine))
            {
                var only = new List<string>();
                foreach (var (job, types) in mine)
                    foreach (var t in types.OrderBy(t => t))
                        if (!neededTypes.Any(kv => kv.Key != m.Territory && kv.Value.TryGetValue(job, out var other) && other.Contains(t)))
                            only.Add($"{(Job)job} {Roman(t)}");
                if (only.Count > 0)
                    why.Add("only moon with " + string.Join(", ", only));
            }
            moons[i] = why.Count > 0
                ? m with { Allowed = string.Join("; ", why), Note = Join(m.Note, "excluded, but needed: " + string.Join("; ", why)) }
                : m with { Excluded = "excluded, nothing needed here", Note = Join(m.Note, "excluded (nothing needed here)") };
        }
        var included = moons.Where(m => m.Excluded == null).ToList();
        var left = moons.Where(m => m.Excluded != null).ToList();
        if (included.Count == 0)
        {
            // Every moon is "only when necessary" and none is needed: don't strand the character, ignore the setting.
            included = moons.Select(m => m with { Excluded = null, Note = Join(m.Note, "every moon is excluded and none is needed: Exclude ignored") }).ToList();
            left.Clear();
        }

        // Order: top perk in tiers, then the other perks in tiers, then the wants, then moon priority, then the top
        // perk exactly. A Credit / Tokens / Dronebits perk with that want ticked on some moon is decided by the wants
        // (the moons with it ticked win that step); otherwise by the amount, as before.
        var keys = new List<(Func<MoonScore, double> Key, double? Fraction)>();
        foreach (var perk in perks)
        {
            var w = MoonWants.ForPerk(perk);
            if (w != MoonWant.None && included.Any(m => m.Wants.HasFlag(w)))
                keys.Add((m => m.Wants.HasFlag(w) ? 1 : 0, null));
            else
                keys.Add((m => m.Scores[perk], TierFraction(perk)));
        }
        if (included.Any(m => (m.Wants & ~MoonWant.OnlyWhenNecessary) != 0))
            keys.Add((m => (m.Wants & ~MoonWant.OnlyWhenNecessary) != 0 ? 1 : 0, null));
        keys.Add((m => -m.Priority, null));
        if (perks.Count > 0)
            keys.Add((m => m.Scores[perks[0]], null));
        var sorted = SortByTiers(included, keys, 0);
        sorted.AddRange(SortByTiers(left, keys, 0));
        return sorted;
    }

    private static string Join(string a, string b) => a.Length == 0 ? b : $"{a}; {b}";

    private static string Roman(int t) => t switch { 1 => "I", 2 => "II", 3 => "III", 4 => "IV", 5 => "V", 6 => "VI", 7 => "VII", _ => t.ToString() };

    /// <summary>One line per moon: "Sinus — Leveling: 25 + 20 + 10 (LTW, CUL, MIN)", "Phaenna — Gold: 7 ungolded".</summary>
    public static string Summary(MoonScore m, Target target)
    {
        if (m.Excluded != null)
            return $"{m.Name} ({m.Excluded})";
        if (m.Top is not { } top)
            return $"{m.Name} (no perks enabled: moon priority only)";
        if (m.Parts.Count == 0)
            return $"{m.Name} — {top}: nothing here";
        if (top == DailiesPerk.Gold)
            return $"{m.Name} — {m.Scores[DailiesPerk.Gold]:0.#} ungolded, counted by how likely they come up soon ({string.Join(", ", m.Parts.Select(p => p.Class.Abbrev))})";
        var what = top switch { DailiesPerk.Leveling => "XP weight", DailiesPerk.Relic => "research value", _ => top.ToString() };
        return target.AllClasses
            ? $"{m.Name} — {top}: {string.Join(" + ", m.Parts.Select(p => p.Score.ToString("0")))} ({string.Join(", ", m.Parts.Select(p => p.Class.Abbrev))})"
            : $"{m.Name} — {m.Parts[0].Class.Abbrev}: {what} {m.Parts[0].Score:0} per mission (best {m.Parts[0].Top.Count})";
    }

    private static ClassPart Part(DailiesPerk perk, DailiesPlanner.Plan plan, DailiesPlanner.ClassEval c, int perClass)
    {
        var measured = c.Pool.Select(e => (e.Id, Measure: Measure(perk, plan, e))).OrderByDescending(x => x.Measure).ToList();
        if (perk == DailiesPerk.Gold)
            return new ClassPart(c, measured.Sum(x => x.Measure), measured.Where(x => x.Measure > 0).Take(perClass).ToList());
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
            DailiesPerk.Gold => CosmicHandler.MissionStatus(e.Id) == CosmicHelper.Status.Gold ? 0 : GoldChance(e.Id, m),
            _ => 0,
        };
    }

    /// <summary>
    /// How much an ungolded mission counts toward a moon's gold score: by how likely it can come up soon, not just
    /// whether it's left. Regular missions 1 (by luck of the board). Timed missions 1 while their Eorzea-hour window is
    /// open or opens within the next ~30 minutes (10 Eorzea hours), else 0.5. Weather missions by the forecast
    /// (WeatherOutlook: 1 on now or within 30 min, 0.5 within 70, 0.25 later, 0.1 not forecast). Criticals by the Red
    /// Alert forecast (RedAlerts: the chance it's up within 30 min; the base rate when nothing is known).
    /// Sequential follow-ups 0.5: they appear after golding the
    /// mission before them — 0 when that one is stopped. Missions stopped for this character (GoldRecord: out of
    /// materials twice with the current gear) count 0.
    /// </summary>
    private static double GoldChance(uint id, CosmicHelper.CosmicInfo m)
    {
        var cid = (ulong)Player.CID;
        if (GoldRecord.Stopped(cid, id))
            return 0;
        // Gold Completion's crafter pool: a crafter without a soul crystal only counts its untried missions.
        if (_poolCrystals != null && m.Jobs.Count > 0 && GoldPool.IsCrafter(m.Jobs[0]) && !_poolCrystals.Contains(m.Jobs[0])
            && (!GoldPool.Untried(cid, id) || GoldPool.ExPlusChain(id)))
            return 0;
        if (_poolCrystals != null && GoldPool.NeedsFishPreset(cid, id, m))
            return 0;
        if (m.IsCritical)
            return RedAlerts.ChanceFor(m, TimeSpan.FromMinutes(30));
        if (m.IsSequence)
            return m.PreviousMissionId != 0 && GoldRecord.Stopped(cid, m.PreviousMissionId) ? 0 : 0.5;
        if (m.IsTimed)
        {
            var now = EorzeaHourNow();
            if (now == null)
                return 0.5;
            double start = m.StartTime, end = m.EndTime;
            var open = start <= end ? now >= start && now < end : now >= start || now < end;
            var untilStart = start - now.Value;
            if (untilStart < 0)
                untilStart += 24;
            return open || untilStart <= TimedSoonEorzeaHours ? 1 : 0.5;
        }
        if (m.IsWeather)
            return WeatherOutlook.GoldWeight(m);
        return 1;
    }

    /// <summary>Every critical and provisional mission (the planner's "up" lists, for Gold Completion's moon choice).</summary>
    private static HashSet<uint> SpecialMissions => _special ??= CosmicHelper.SheetMissionDict
        .Where(kv => kv.Value.IsCritical || kv.Value.IsProvisional).Select(kv => kv.Key).ToHashSet();
    private static HashSet<uint>? _special;

    /// <summary>Set while scoring Gold Completion with the crafter pool on (GoldPool): crafters with a soul crystal.</summary>
    private static HashSet<uint>? _poolCrystals;

    /// <summary>10 Eorzea hours ≈ 29 real minutes (an Eorzea day is 70 minutes).</summary>
    private const double TimedSoonEorzeaHours = 10;

    private static unsafe double? EorzeaHourNow()
    {
        var fw = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        if (fw == null)
            return null;
        var et = DateTimeOffset.FromUnixTimeSeconds(fw->ClientTime.EorzeaTime);
        return et.Hour + et.Minute / 60.0;
    }

    /// <summary>Moon scores are totals, so the tiers are proportional only (no "within 3" rule). Gold isn't tiered at
    /// all: every ungolded mission counts, so 9 against 7 is a real difference (moon priority only for exact ties).</summary>
    private static double? TierFraction(DailiesPerk perk)
        => perk == DailiesPerk.Gold ? null
         : perk == DailiesPerk.Leveling ? DailiesPlanner.XpTierFraction : DailiesPlanner.TierFraction;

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
