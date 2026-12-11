using Dalamud;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using ICE.ConfigFiles;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Utilities.Conditions;

/// <summary>
/// Mech Ops tracker. Ops run on a fixed clock shared by every moon (every 20 minutes, like GATEs), each moon
/// alternating between its two ops; a Red Alert takes the slots it covers. Pilots can get a Big Bang ticket (Cosmic Fortunes) and a chance at the
/// moon's mount key; ground support gives a credit bonus for the next missions. The moon you're on is read from game
/// memory (the current op, its start / end and the pilot sign-up and ground-support teleport windows); the schedule
/// itself is the clock, and the names of each moon's two ops are learned once seen. Kept per world in the
/// config, like Red Alerts. Read with raw offsets (FFXIVClientStructs layout), so it doesn't depend on the bundled
/// ClientStructs version; values are sanity-checked and a patch that moves them shows as "not readable".
/// </summary>
public static unsafe class MechOps
{
    public const double CadenceMinutes = 20;
    private const string Tag = "[Mech Ops]";

    // WKSManager → WKSMechaEventModule → CurrentEvent (WKSMechaEvent)
    private const int ModuleOffset = 0x1108;
    private const int CurrentEventOffset = 0x105B0;
    private const int RowIdOffset = 0x8258, FlagsOffset = 0x825C, StartOffset = 0x8260, EndOffset = 0x8264;
    private const int PilotStartOffset = 0x8268, PilotEndOffset = 0x826C, TeleportStartOffset = 0x8270;
    private const int ProgressOffset = 0x8284, ProgressMaxOffset = 0x8288;
    private const uint ActiveFlag = 1 << 10, ParticipatingFlag = 1 << 2;

    public record Current(uint RowId, string Name, DateTime StartUtc, DateTime EndUtc, DateTime? PilotFromUtc, DateTime? PilotToUtc,
        DateTime? TeleportFromUtc, bool Active, bool Participating, int Progress, int ProgressMax);

    /// <summary>The Mech Op the game has for the moon you're on (running, or the last / next one it knows); null when
    /// none or not readable.</summary>
    public static Current? ReadHere()
    {
        try
        {
            var mgr = WKSManager.Instance();
            if (mgr == null)
                return null;
            // Raw offsets that a game patch can move: every read goes through SafeMemory, so a stale offset gives
            // nothing instead of following a bad pointer (an access violation can't be caught and would crash the game).
            if (!SafeMemory.Read((nint)((byte*)mgr + ModuleOffset), out nint modulePtr) || modulePtr == 0)
                return null;
            var module = (byte*)modulePtr;
            if (!SafeMemory.Read((nint)(module + CurrentEventOffset), out nint evPtr) || evPtr == 0)
                return null;
            var ev = (byte*)evPtr;
            int I(int offset) => SafeMemory.Read(evPtr + offset, out int v) ? v : 0;
            if (!SafeMemory.Read((nint)(ev + RowIdOffset), out uint row) || !SafeMemory.Read((nint)(ev + FlagsOffset), out uint flags))
                return null;
            var start = Time(I(StartOffset));
            var end = Time(I(EndOffset));
            if (row == 0 || start == null || end == null || end < start || (end - start).Value.TotalHours > 2)
                return null;
            return new Current(row, Name(row), start.Value, end.Value, Time(I(PilotStartOffset)), Time(I(PilotEndOffset)),
                Time(I(TeleportStartOffset)), (flags & ActiveFlag) != 0, (flags & ParticipatingFlag) != 0,
                I(ProgressOffset), I(ProgressMaxOffset));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Unix seconds → UTC, only within a day of now (anything else is a bad read).</summary>
    private static DateTime? Time(int unix)
    {
        if (unix <= 0)
            return null;
        var t = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
        return Math.Abs((t - DateTime.UtcNow).TotalHours) <= 24 ? t : null;
    }

    private static readonly Dictionary<uint, string> Names = new();

    public static string Name(uint row)
    {
        if (Names.TryGetValue(row, out var n))
            return n;
        try
        {
            n = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.WKSMechaEventData>().TryGetRow(row, out var r) ? r.Name.ExtractText() : "";
        }
        catch
        {
            n = "";
        }
        if (n.Length == 0)
            n = $"Mech Op #{row}";
        return Names[row] = n;
    }

    // ---------- per world and moon ----------

    private static string Key(uint world, uint territory) => $"{world}:{territory}";
    private static uint World => Player.Available ? Player.CurrentWorld.RowId : 0;

    public static Config.MechOpRecord? Get(uint territory)
        => World != 0 && C.Perigee_MechOps.TryGetValue(Key(World, territory), out var r) ? r : null;

    /// <summary>From the framework tick, on a moon, every 5 s: remembers each op seen (start, which op).</summary>
    public static void Tick()
    {
        if (!EzThrottler.Throttle("Perigee: Mech Ops watch", 5000))
            return;
        try
        {
            var territory = Player.Territory.RowId;
            if (World == 0 || !CosmicMoonRegistry.ByTerritoryId.ContainsKey(territory) || ReadHere() is not { } cur)
                return;
            // The next op's time tells whether a Red Alert is coming (it skips the slots one takes).
            if (cur.StartUtc > DateTime.UtcNow)
                RedAlerts.NoteOpSchedule(territory, cur.StartUtc);
            var key = Key(World, territory);
            if (!C.Perigee_MechOps.TryGetValue(key, out var rec))
                C.Perigee_MechOps[key] = rec = new Config.MechOpRecord();
            if (rec.LastStartUtc is { } last && Math.Abs((cur.StartUtc - last).TotalMinutes) < 2)
                return; // already noted
            var gap = rec.LastStartUtc is { } prev ? (double?)Math.Round((cur.StartUtc - prev).TotalMinutes, 1) : null;
            if (rec.LastRowId != 0 && rec.LastRowId != cur.RowId)
                rec.OtherRowId = rec.LastRowId;
            rec.LastRowId = cur.RowId;
            rec.LastStartUtc = cur.StartUtc;
            rec.LastEndUtc = cur.EndUtc;
            C.SaveDebounced();
            IceLogging.Info($"{CosmicMoonRegistry.GetDisplayName(territory)}: Mech Op {cur.Name} {cur.StartUtc.ToLocalTime():HH:mm}–{cur.EndUtc.ToLocalTime():HH:mm}" +
                (gap is { } g ? $", {g} min after the last one seen" : ""), Tag);
            ConditionsLog.Write("mech_op", ("rowId", cur.RowId), ("name", cur.Name), ("start", cur.StartUtc.ToString("o")), ("end", cur.EndUtc.ToString("o")),
                ("pilotFrom", cur.PilotFromUtc?.ToString("o")), ("pilotTo", cur.PilotToUtc?.ToString("o")),
                ("teleportFrom", cur.TeleportFromUtc?.ToString("o")), ("active", cur.Active), ("minutesSincePrev", gap),
                ("prevRowId", rec.OtherRowId), ("ra", ConditionsWatch.RaFields(territory)));
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("Perigee: Mech Ops watch error", 60_000))
                IceLogging.Error($"Mech Ops watch: {ex.Message}", Tag);
        }
    }

    // ---------- outlook ----------

    public enum State { Running, Next }

    /// <summary>Ops start on a fixed clock, every 20 minutes on the hour, :20 and :40 (UTC; same on every moon, like
    /// GATEs), and run 10 minutes; pilot sign-up is open from 3:15 to 1:15 before the start. A Red Alert on the moon
    /// takes the slots it covers (seen on all four moons).</summary>
    public static readonly TimeSpan Length = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan PilotOpensBefore = TimeSpan.FromSeconds(195), PilotClosesBefore = TimeSpan.FromSeconds(75);

    public record Outlook(State State, string Name, DateTime StartUtc, DateTime EndUtc, DateTime PilotFromUtc, DateTime PilotToUtc,
        bool Measured, bool RedAlertRisk);

    private static long SlotIndex(DateTime utc) => (long)Math.Floor((utc - DateTime.UnixEpoch).TotalSeconds / (CadenceMinutes * 60));
    private static DateTime SlotStart(long index) => DateTime.UnixEpoch.AddSeconds(index * CadenceMinutes * 60);

    /// <summary>The first op slot strictly after this time.</summary>
    public static DateTime NextSlotAfter(DateTime utc) => SlotStart(SlotIndex(utc) + 1);

    /// <summary>True when a known Red Alert takes this slot: the alert (warning to end) overlaps the op's pilot sign-up
    /// through its 10 minutes (an alert ending seconds before an op's start still cancels that op).</summary>
    private static bool TakenByRedAlert(uint territory, DateTime slot)
        => RedAlerts.Get(territory)?.LastStartUtc is { } ra
           && ra.AddMinutes(-RedAlerts.WarningMinutes) < slot + Length && ra.AddMinutes(RedAlerts.DurationMinutes) > slot - PilotOpensBefore;

    /// <summary>The op running now on the moon, else the next one (skipping slots a known Red Alert takes). Its name
    /// alternates between the moon's two ops: known once each was seen (the moon you're on is read from the game).
    /// <see cref="Outlook.RedAlertRisk"/>: a Red Alert is likely (≥ 50%) within 30 minutes, which would take the slot.</summary>
    public static Outlook For(uint territory)
    {
        var now = DateTime.UtcNow;
        var index = SlotIndex(now);
        if (now >= SlotStart(index) + Length)
            index++;
        for (var i = 0; i < 3 && TakenByRedAlert(territory, SlotStart(index)); i++)
            index++;
        var start = SlotStart(index);

        var name = "";
        var measured = false;
        if (territory == Player.Territory.RowId && ReadHere() is { } cur)
        {
            // The moon you're on: the game's own schedule wins (it already skips slots a Red Alert takes). An op is a
            // FATE and can end early: once it's no longer active, it's over.
            var running = cur.StartUtc <= now && now < cur.EndUtc && (cur.Active || (now - cur.StartUtc).TotalSeconds < 30);
            if (running || cur.StartUtc > now)
            {
                var risk0 = RedAlerts.For(territory, TimeSpan.FromMinutes(30)) is { State: RedAlerts.State.Waiting, ChanceSoon: >= 0.5 };
                return new(running ? State.Running : State.Next, cur.Name, cur.StartUtc, cur.EndUtc, cur.StartUtc - PilotOpensBefore,
                    cur.StartUtc - PilotClosesBefore, true, !running && risk0);
            }
            if (cur.StartUtc <= now && start <= now)
            {
                // The op that started this slot is already over (ended early): the next slot.
                index++;
                for (var i = 0; i < 3 && TakenByRedAlert(territory, SlotStart(index)); i++)
                    index++;
                start = SlotStart(index);
            }
        }
        else if (Get(territory) is { LastStartUtc: { } last } rec && rec.LastRowId != 0)
        {
            var even = (index - SlotIndex(last.AddSeconds(30))) % 2 == 0;
            name = even ? Name(rec.LastRowId) : rec.OtherRowId != 0 ? Name(rec.OtherRowId) : "";
        }
        var ra = RedAlerts.For(territory, TimeSpan.FromMinutes(30));
        var risk = ra.State == RedAlerts.State.Waiting && ra.ChanceSoon >= 0.5;
        return new(now >= start ? State.Running : State.Next, name, start, start + Length, start - PilotOpensBefore, start - PilotClosesBefore, measured, risk);
    }

    /// <summary>True while pilot sign-up is open for this op.</summary>
    public static bool PilotOpen(Outlook o) => DateTime.UtcNow >= o.PilotFromUtc && DateTime.UtcNow < o.PilotToUtc;

    /// <summary>The Overview's line for a moon, without its name.</summary>
    public static string Short(Outlook o)
    {
        var name = o.Name.Length > 0 ? o.Name.Replace("Directive: ", "") : "next op";
        if (o.State == State.Running)
            return o.Measured ? $"{name} now, until {RedAlerts.Clock(o.EndUtc)} max" : $"{name} probably now (until {RedAlerts.Clock(o.EndUtc)} max)";
        var pilot = PilotOpen(o) ? $", pilot sign-up open until {RedAlerts.Clock(o.PilotToUtc)}" : "";
        var risk = o.RedAlertRisk ? " (unless a Red Alert comes first)" : "";
        return $"{name} {RedAlerts.Clock(o.StartUtc)} (in {RedAlerts.Span(o.StartUtc)}){pilot}{risk}";
    }
}
