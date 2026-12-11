using System.Collections.Generic;

namespace ICE.Utilities.Dailies;

/// <summary>
/// Which solver each recipe of a mission was crafted with, and how hard the recipe is, for the mission-end logs —
/// to find where the Expert Recipe Solver is needed over Raphael. ICE sends Artisan a solver per recipe before
/// crafting (its per-recipe setting, or the global Standard / Expert one); "Default" and recipes missing from ICE's
/// mission settings leave Artisan's own choice (its rules, or what it last used), which Perigee can't see.
/// </summary>
public static class CraftLog
{
    private static readonly Dictionary<uint, Dictionary<uint, (string Solver, bool Expert)>> ByMission = new();

    /// <summary>From ArtisanIPC.CheckArtisanSettings, before each craft.</summary>
    public static void Note(uint missionId, uint recipeId, bool expert, string solver)
    {
        if (!ByMission.TryGetValue(missionId, out var recipes))
            ByMission[missionId] = recipes = new();
        recipes[recipeId] = (solver, expert);
    }

    /// <summary>A readable solver name from ICE's solver type (by its name, so this doesn't depend on where the enum lives).</summary>
    public static string SolverName(Enum type, string macro) => type.ToString() switch
    {
        "Default" => "Artisan's own (ICE: Default)",
        "ProgressOnly" => "Progress Only",
        "Macro" => $"Macro: {macro}",
        var name => name,
    };

    /// <summary>Each recipe ICE crafted for the mission: solver, expert, and the recipe's difficulty, quality,
    /// durability, level and stars (Recipe × RecipeLevelTable). Empty when ICE crafted nothing (done by hand).</summary>
    public static List<Dictionary<string, object?>> Details(uint missionId)
    {
        var list = new List<Dictionary<string, object?>>();
        if (!ByMission.TryGetValue(missionId, out var recipes))
            return list;
        var sheet = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Recipe>();
        foreach (var (recipeId, (solver, expert)) in recipes)
        {
            var d = new Dictionary<string, object?> { ["recipe"] = recipeId, ["solver"] = solver, ["expert"] = expert };
            if (sheet.TryGetRow(recipeId, out var r))
            {
                d["item"] = r.ItemResult.ValueNullable?.Name.ExtractText();
                d["expert"] = r.IsExpert || expert;
                if (r.RecipeLevelTable.ValueNullable is { } t)
                {
                    d["difficulty"] = t.Difficulty * r.DifficultyFactor / 100;
                    d["quality"] = t.Quality * r.QualityFactor / 100;
                    d["durability"] = t.Durability * r.DurabilityFactor / 100;
                    d["level"] = t.ClassJobLevel;
                    d["stars"] = t.Stars;
                }
                d["reqCraftsmanship"] = r.RequiredCraftsmanship;
                d["reqControl"] = r.RequiredControl;
            }
            list.Add(d);
        }
        return list;
    }

    /// <summary>One line per recipe for the Dailies log.</summary>
    public static string Text(List<Dictionary<string, object?>> details)
        => details.Count == 0 ? "crafts: none by ICE (by hand?)"
         : "crafts: " + string.Join("; ", details.Select(d =>
               $"{d.GetValueOrDefault("item") ?? d["recipe"]} [{d["recipe"]}] {(d["expert"] is true ? "expert" : "normal")}, " +
               $"difficulty {d.GetValueOrDefault("difficulty")}, quality {d.GetValueOrDefault("quality")}, durability {d.GetValueOrDefault("durability")}" +
               $" → {d["solver"]}"));

    public static void Clear(uint missionId) => ByMission.Remove(missionId);
}
