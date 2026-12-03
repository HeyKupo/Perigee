using System.Collections.Generic;

namespace ICE.ConfigFiles;

/// <summary>When the overlay shows the info panel (Moon today, ungolded / critical / provisional missions up).</summary>
public enum OverlayInfoPanel
{
    Never,
    WhenRelicMaxed,
    Always,
}

public partial class Config
{
    /// <summary>Overlay info panel. By default it replaces the relic XP section once the current class's relic is maxed.</summary>
    public OverlayInfoPanel Overlay_InfoPanel { get; set; } = OverlayInfoPanel.WhenRelicMaxed;

    /// <summary>Overlay info panel's collapsible header is open (like Overlay_RelicXpExpanded).</summary>
    public bool Overlay_InfoExpanded { get; set; } = true;

    /// <summary>
    /// Dailies mode: level DoL relics on the max research bonus. A gatherer only works toward a tier
    /// once its bonus is 150% (5 other classes at that tier), so the slower DoL missions never take a
    /// tier's 0/50/100% slots. Off: gatherers are ordered like any other class.
    /// </summary>
    public bool Dailies_DoLAtMaxBonus { get; set; } = true;

    /// <summary>
    /// Dailies mode: perk priorities, highest first; "-" marks a disabled perk.
    /// Global default; per character via CharacterOverride.Dailies_Perks (read through Char_Info).
    /// See Utilities/Dailies/DailiesPerks.cs.
    /// </summary>
    public string Dailies_Perks { get; set; } = global::ICE.Utilities.Dailies.DailiesPerks.Default;

    /// <summary>Dailies: opt-in for provisional / EX / EX+ missions (see DailiesHardMissions). Empty = off. Per character via override.</summary>
    public string Dailies_HardMissions { get; set; } = "";

    /// <summary>
    /// Dailies: what each character has done since the daily reset (see DailiesDoneTracker), kept here so a plugin
    /// reload doesn't forget it. An entry from an earlier day counts as empty.
    /// </summary>
    public Dictionary<ulong, DailiesDay> Dailies_Today { get; set; } = new();

    /// <summary>
    /// Dailies: moon priority for "Moon today", as territory ids in order ("1237,1291,1310,1319"); empty = oldest first.
    /// Global default; per character via CharacterOverride.Dailies_MoonPriority (read through Char_Info).
    /// </summary>
    public string Dailies_MoonPriority { get; set; } = "";

    /// <summary>On Start (modes with a Moon today): if Moon today is another moon, travel there first (via Cruisingway).</summary>
    public bool MoonTravel_AtStart { get; set; } = true;

    /// <summary>Dailies: each character's gold chain per moon (territory id), as last seen there, for "Moon today".</summary>
    public Dictionary<ulong, Dictionary<uint, int>> Dailies_Chains { get; set; } = new();

    public class DailiesDay
    {
        /// <summary>UTC date of the daily reset this entry belongs to.</summary>
        public DateTime Day { get; set; }
        /// <summary>Missions started (and ended) since that reset.</summary>
        public HashSet<uint> Missions { get; set; } = new();
        /// <summary>A mission ended at gold since that reset.</summary>
        public bool Gold { get; set; }
        /// <summary>One entry per mission ended since that reset, with what was picked and why (Dailies tab table).</summary>
        public List<DailiesDoneEntry> Log { get; set; } = new();
    }

    public class DailiesDoneEntry
    {
        public uint Id { get; set; }
        public DateTime EndedUtc { get; set; }
        /// <summary>Last rank seen while it ran (Gold / Silver / Bronze / None).</summary>
        public string Result { get; set; } = "";
        public uint Territory { get; set; }
        /// <summary>The class it was played on.</summary>
        public uint Job { get; set; }
        /// <summary>Dailies' pick note ("" = not picked by Dailies: by hand or another mode).</summary>
        public string Pick { get; set; } = "";
    }
}
