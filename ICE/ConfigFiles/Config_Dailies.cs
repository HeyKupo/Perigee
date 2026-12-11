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
    /// <summary>Old overlay info panel setting (Never / when the relic is maxed / Always). Replaced by
    /// <see cref="Overlay_ShowOverview"/>; read once to carry "Never" over.</summary>
    public OverlayInfoPanel Overlay_InfoPanel { get; set; } = OverlayInfoPanel.WhenRelicMaxed;

    /// <summary>Overlay: show the Overview section (Moon today, Red Alert, Gold Progress, what's up on this moon). On by default.</summary>
    public bool Overlay_ShowOverview { get; set; } = true;

    /// <summary>Set once <see cref="Overlay_InfoPanel"/> was carried over to <see cref="Overlay_ShowOverview"/>.</summary>
    public bool Overlay_OverviewMigrated { get; set; } = false;

    /// <summary>Overlay Overview's collapsible header is open (like Overlay_RelicXpExpanded).</summary>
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

    /// <summary>
    /// Moon choice: per-moon wants ("1291:CT,1319:N", see MoonWants); empty = none (priority only).
    /// Global default; per character via CharacterOverride.Dailies_MoonWants (read through Char_Info).
    /// </summary>
    public string Dailies_MoonWants { get; set; } = "";

    /// <summary>On Start (modes with a Moon today): if Moon today is another moon, travel there first (via Cruisingway).</summary>
    public bool MoonTravel_AtStart { get; set; } = true;

    /// <summary>Dailies: write a local log of picks and mission results for tuning (see DailiesLog). Off by default.</summary>
    public bool Dailies_LogToFile { get; set; } = false;

    /// <summary>Folder for the Dailies log; empty = "logs" in Perigee's config folder.</summary>
    public string Dailies_LogFolder { get; set; } = "";

    /// <summary>Each character's gold reliability per mission (see GoldRecord): character id → mission id → record.</summary>
    public Dictionary<ulong, Dictionary<uint, MissionGoldRecord>> Perigee_GoldRecords { get; set; } = new();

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

    /// <summary>One character's results on one mission (see GoldRecord).</summary>
    public class MissionGoldRecord
    {
        /// <summary>Every time it ended (turned in, failed or abandoned) while Perigee was loaded.</summary>
        public int Ends { get; set; }
        /// <summary>Ends that were going for gold (and every gold).</summary>
        public int GoldTries { get; set; }
        public int Golds { get; set; }
        /// <summary>Total seconds of the golds whose time is known, and how many those are.</summary>
        public double GoldSeconds { get; set; }
        public int GoldTimed { get; set; }
        public DateTime LastUtc { get; set; }
        /// <summary>Last result (Gold / Silver / Bronze / None), "(target unknown)" when it wasn't counted as a gold try.</summary>
        public string LastResult { get; set; } = "";
        /// <summary>When it last missed gold on a gold try (MinValue = never); Gold Completion rotates by it.</summary>
        public DateTime LastMissUtc { get; set; } = DateTime.MinValue;
        /// <summary>Gold tries in a row that ran out of materials, and the gear (GearSetup) they were made with.</summary>
        public int DepletedStreak { get; set; }
        public string DepletedSetup { get; set; } = "";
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
