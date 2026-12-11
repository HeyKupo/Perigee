using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Utilities.Dailies;

/// <summary>What a character wants from a moon (per-moon settings next to the moon priority). All off by default.</summary>
[Flags]
public enum MoonWant
{
    None = 0,
    /// <summary>This moon's moon credit.</summary>
    Credit = 1,
    /// <summary>This moon's Exploration Tokens (not on Sinus).</summary>
    Tokens = 2,
    /// <summary>This moon's Dronebits (Oizys, Auxesia).</summary>
    Dronebits = 4,
    /// <summary>Leave the moon out of Moon today unless it's needed (see MoonChoice). Turns the currency wants off.</summary>
    OnlyWhenNecessary = 8,
}

/// <summary>
/// Per-character, per-moon wants for "Moon today" (design: ice-moon-choice-design.md → moon rules). A ticked currency
/// means "I want this moon's [currency]": among moons the goal's perks can't separate, a moon with a want beats one
/// without; and when the goal's perks include Credit / Tokens / Dronebits, the moons with that want ticked win that
/// perk's step. "Only when necessary" leaves the moon out unless the goal needs something only it can give today.
/// Stored as "1291:CT,1319:N" (C credit, T tokens, D Dronebits, N only when necessary); per character through
/// CharacterOverride.Dailies_MoonWants. With "only when necessary" on, the currency ticks are kept but ignored.
/// </summary>
public static class MoonWants
{
    public static readonly MoonWant[] Currencies = { MoonWant.Credit, MoonWant.Tokens, MoonWant.Dronebits };

    public static Dictionary<uint, MoonWant> Parse(string? text)
    {
        var d = new Dictionary<uint, MoonWant>();
        foreach (var raw in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = raw.Split(':');
            if (parts.Length != 2 || !uint.TryParse(parts[0], out var id) || !CosmicMoonRegistry.ByTerritoryId.ContainsKey(id))
                continue;
            var w = MoonWant.None;
            foreach (var ch in parts[1].ToUpperInvariant())
                w |= ch switch { 'C' => MoonWant.Credit, 'T' => MoonWant.Tokens, 'D' => MoonWant.Dronebits, 'N' => MoonWant.OnlyWhenNecessary, _ => MoonWant.None };
            w &= Offered(id) | MoonWant.OnlyWhenNecessary;
            if (w != MoonWant.None)
                d[id] = w;
        }
        return d;
    }

    public static string Format(Dictionary<uint, MoonWant> wants)
        => string.Join(",", wants.Where(kv => kv.Value != MoonWant.None).OrderBy(kv => kv.Key).Select(kv =>
            $"{kv.Key}:{(kv.Value.HasFlag(MoonWant.Credit) ? "C" : "")}{(kv.Value.HasFlag(MoonWant.Tokens) ? "T" : "")}" +
            $"{(kv.Value.HasFlag(MoonWant.Dronebits) ? "D" : "")}{(kv.Value.HasFlag(MoonWant.OnlyWhenNecessary) ? "N" : "")}"));

    /// <summary>The current character's settings, as stored (currency ticks kept even under "only when necessary").</summary>
    public static Dictionary<uint, MoonWant> Current() => Parse(Char_Info.Dailies_MoonWants);

    /// <summary>The currencies a moon has: credit everywhere, tokens where the moon has them, Dronebits where it has them.</summary>
    public static MoonWant Offered(uint territory)
    {
        if (!CosmicMoonRegistry.ByTerritoryId.TryGetValue(territory, out var moon))
            return MoonWant.None;
        var w = MoonWant.Credit;
        if (moon.TokenId != null)
            w |= MoonWant.Tokens;
        if (moon.DronebitCreditId != null)
            w |= MoonWant.Dronebits;
        return w;
    }

    /// <summary>The wants that count: none of the currencies while "only when necessary" is on.</summary>
    public static MoonWant Effective(MoonWant w)
        => w.HasFlag(MoonWant.OnlyWhenNecessary) ? MoonWant.OnlyWhenNecessary : w;

    public static MoonWant For(Dictionary<uint, MoonWant> wants, uint territory)
        => wants.TryGetValue(territory, out var w) ? Effective(w) : MoonWant.None;

    /// <summary>The want that matches a perk (Credit / Tokens / Dronebits), else None.</summary>
    public static MoonWant ForPerk(DailiesPerk perk) => perk switch
    {
        DailiesPerk.Credit => MoonWant.Credit,
        DailiesPerk.Tokens => MoonWant.Tokens,
        DailiesPerk.Dronebits => MoonWant.Dronebits,
        _ => MoonWant.None,
    };

    /// <summary>"credit, tokens" / "excluded" / "" (the setting is called "Exclude" on screen: only when necessary).</summary>
    public static string Text(MoonWant w)
    {
        if (w.HasFlag(MoonWant.OnlyWhenNecessary))
            return "excluded";
        var parts = new List<string>();
        if (w.HasFlag(MoonWant.Credit)) parts.Add("credit");
        if (w.HasFlag(MoonWant.Tokens)) parts.Add("tokens");
        if (w.HasFlag(MoonWant.Dronebits)) parts.Add("Dronebits");
        return string.Join(", ", parts);
    }
}
