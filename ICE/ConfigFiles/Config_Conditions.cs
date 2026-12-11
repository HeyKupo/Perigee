using System.Collections.Generic;

namespace ICE.ConfigFiles;

public partial class Config
{
    /// <summary>Perigee: what's been seen of each moon's Red Alerts, per world ("worldId:territoryId"). Shared by every
    /// character on the world. See Utilities/Conditions/RedAlerts.cs.</summary>
    public Dictionary<string, RedAlertRecord> Perigee_RedAlerts { get; set; } = new();

    /// <summary>Perigee: Gold Completion goes to a moon whose Red Alert is likely about to start (or is on) when it
    /// has critical missions you still need (GoldHop.TryRedAlertHop).</summary>
    public bool Perigee_RedAlertHop { get; set; } = true;

    /// <summary>Perigee: write the conditions log (Red Alerts, weather, boards, hops, picks) for tuning the predictions.
    /// Off by default. See Utilities/Conditions/ConditionsLog.cs.</summary>
    public bool Perigee_ConditionsLog { get; set; } = false;

    /// <summary>Perigee: write the fishing log (every cast, bite and catch on FSH missions, with timings and buffs) for
    /// tuning fishing presets. Off by default. See Utilities/Conditions/FishLog.cs.</summary>
    public bool Perigee_FishLog { get; set; } = false;

    /// <summary>Perigee: the last Mech Op seen on each moon, per world ("worldId:territoryId"). See Utilities/Conditions/MechOps.cs.</summary>
    public Dictionary<string, MechOpRecord> Perigee_MechOps { get; set; } = new();

    public class MechOpRecord
    {
        public DateTime? LastStartUtc { get; set; }
        public DateTime? LastEndUtc { get; set; }
        /// <summary>WKSMechaEventData row of the last op seen, and of the moon's other op (0 = not seen yet).</summary>
        public uint LastRowId { get; set; }
        public uint OtherRowId { get; set; }
    }

    public class RedAlertRecord
    {
        /// <summary>When the last Red Alert seen started (or is announced to start).</summary>
        public DateTime? LastStartUtc { get; set; }
        /// <summary>Start read from the announcement's end time (else estimated from when it was seen).</summary>
        public bool LastStartExact { get; set; }
        /// <summary>Its weather and variant, once its critical missions were on the board ("" / 0 = not known).</summary>
        public string LastWeather { get; set; } = "";
        public int LastVariant { get; set; }
        public string PreviousWeather { get; set; } = "";
        /// <summary>Next start read from the moon's Mech Op schedule (it skips the op slots an upcoming Red Alert
        /// takes): the window it must start in, and when that was read. Null when none is pending.</summary>
        public DateTime? PredictedFromUtc { get; set; }
        public DateTime? PredictedToUtc { get; set; }
        public DateTime? PredictedAtUtc { get; set; }
        /// <summary>Last time someone was on the moon with no Red Alert since the last start (can be ahead of now when
        /// the Mech Op schedule rules one out until then).</summary>
        public DateTime? QuietUntilUtc { get; set; }
        /// <summary>Gaps between starts both seen, short enough that none was missed in between (hours).</summary>
        public List<double> IntervalsHours { get; set; } = new();
        public int Seen { get; set; }
    }
}
