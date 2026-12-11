using Dalamud.Game.Chat;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using Lumina.Excel.Sheets;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Utilities.Conditions;

/// <summary>
/// Optional log for tuning fishing presets (setting <c>Perigee_FishLog</c>, Dailies debug tab, off by default): one JSON
/// line per event in "fishing-YYYY-MM-DD.jsonl" (same folder and common fields as the conditions log), only while a
/// mission with FSH is under way. Events:
/// <list type="bullet">
/// <item><c>fsh_start</c> / <c>fsh_end</c>: the mission, its time left, casts / bites / catches this try.</item>
/// <item><c>cast</c>: GP, fishing buffs (id:stacks), bait in use, the fishing hole (place name id).</item>
/// <item><c>bite</c>: seconds since the cast (the tug type isn't visible without hooking the game; catches show the fish).</item>
/// <item><c>catch</c>: the fish (item id + name), seconds since the cast and since the bite, the message's raw numbers.</item>
/// <item><c>msg</c>: every other game log message during the mission (escapes, nothing bites, Surface Slap, lures,
/// multihook, score...) — log message id, a short label when known, raw numbers. No text, so no names.</item>
/// </list>
/// Times have 0.01 s resolution from the client clock: the cast → bite time is the bite timer AutoHook works with
/// (give or take a frame). Never throws.
/// </summary>
public static class FishLog
{
    private const uint FishJob = 18;

    // LogMessage sheet ids (English text in comments).
    private const uint CastLine = 1110;          // You cast your line at …
    private static readonly HashSet<uint> Bites = new() { 1116, 10758 };          // Something bites! / A beautiful specimen bites!
    private static readonly HashSet<uint> Catches = new() { 3512, 3559 };         // You land … measuring … ilms!
    private static readonly Dictionary<uint, string> Labels = new()
    {
        [1117] = "lost bait", [1119] = "got away", [1120] = "line broke", [1121] = "recast hooked",
        [1126] = "no fish sensed", [1127] = "nothing bites (bait unsuited)", [1129] = "nothing bites", [5507] = "nothing bites",
        [3511] = "reeled in", [5584] = "reeled in", [3515] = "got away with lure", [3516] = "fish sense something amiss",
        [3582] = "got away", [3592] = "got away (missed chance)", [3593] = "mooch II fish",
        [3562] = "surface slap", [5506] = "surface slap", [5565] = "ambitious lure success", [5569] = "modest lure success",
        [5517] = "fish wary", [5518] = "fish wise", [10829] = "beautiful catch (score)", [11333] = "multihook extra fish",
    };
    /// <summary>Fishing buffs worth knowing at a cast.</summary>
    private static readonly uint[] Buffs =
    {
        763, // Chum
        1803, // Surface Slap
        1804, // Identical Cast
        3972, // Ambitious Lure (stacks)
        3973, // Modest Lure (stacks)
        568, // Fisher's Intuition
        850, // Angler's Fortune (Patience)
        2778, // Angler's Art (stacks)
        2779, // Makeshift Bait
        2780, // Prize Catch
        3907, // Big-game Fishing
        761, // Snagging
        764, // Inefficient Hooking
    };

    private static uint _mission;
    private static DateTime _startUtc, _castUtc, _biteUtc;
    private static int _casts, _bites, _catches;

    public static bool Enabled => C.Perigee_FishLog;

    /// <summary>Notices FSH missions starting and ending (every frame, cheap).</summary>
    public static void Tick()
    {
        if (!Enabled && _mission == 0)
            return;
        try
        {
            var id = Enabled && Player.Available ? CosmicHelper.CurrentLunarMission : 0;
            if (id != 0 && (!CosmicHelper.SheetMissionDict.TryGetValue(id, out var m) || !m.Jobs.Contains(FishJob)))
                id = 0;
            if (id == _mission)
                return;
            if (_mission != 0)
                Write("fsh_end", ("id", _mission), ("s", Since(_startUtc)), ("casts", _casts), ("bites", _bites), ("catches", _catches));
            _mission = id;
            _casts = _bites = _catches = 0;
            _castUtc = _biteUtc = default;
            if (id != 0)
            {
                _startUtc = DateTime.UtcNow;
                var fields = new List<(string, object?)>(ConditionsLog.Mission(id)) { ("secondsLeft", CosmicHandler.MissionSecondsLeft()) };
                Write("fsh_start", fields.ToArray());
            }
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("Perigee: fish log tick error", 60_000))
                IceLogging.Error($"[Fish log] {ex.Message}");
        }
    }

    public static void OnLogMessage(ILogMessage message)
    {
        if (_mission == 0 || !Enabled)
            return;
        try
        {
            var id = message.LogMessageId;
            var p = Params(message);
            var now = DateTime.UtcNow;
            if (id == CastLine)
            {
                _casts++;
                _castUtc = now;
                _biteUtc = default;
                Write("cast", ("n", _casts), ("s", Since(_startUtc)), ("gp", GP()), ("buffs", BuffText()), ("bait", Bait()),
                    ("place", p.Count > 0 ? p[0] : null), ("secondsLeft", CosmicHandler.MissionSecondsLeft()));
            }
            else if (Bites.Contains(id))
            {
                _bites++;
                _biteUtc = now;
                Write("bite", ("n", _casts), ("s", Since(_startUtc)), ("sinceCast", Since(_castUtc)), ("beautiful", id == 10758));
            }
            else if (Catches.Contains(id))
            {
                _catches++;
                var fish = p.Count > 0 ? BaseItem(p[0]) : 0;
                Write("catch", ("n", _casts), ("s", Since(_startUtc)), ("fish", fish), ("name", ItemName(fish)),
                    ("sinceCast", Since(_castUtc)), ("sinceBite", Since(_biteUtc)), ("buffs", BuffText()), ("gp", GP()), ("p", p),
                    ("secondsLeft", CosmicHandler.MissionSecondsLeft()));
            }
            else
                Write("msg", ("logId", id), ("what", Labels.GetValueOrDefault(id)), ("n", _casts), ("s", Since(_startUtc)),
                    ("sinceCast", Since(_castUtc)), ("p", p));
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("Perigee: fish log error", 60_000))
                IceLogging.Error($"[Fish log] {ex.Message}");
        }
    }

    private static void Write(string ev, params (string, object?)[] fields)
        => ConditionsLog.WriteTo("fishing", ev, fields);

    private static double? Since(DateTime from)
        => from == default ? null : Math.Round((DateTime.UtcNow - from).TotalSeconds, 2);

    private static List<int> Params(ILogMessage message)
    {
        var list = new List<int>();
        for (var i = 0; i < 8 && message.TryGetIntParameter(i, out var v); i++)
            list.Add(v);
        return list;
    }

    /// <summary>Item id without the HQ (1,000,000) / collectable (500,000) offsets.</summary>
    private static uint BaseItem(int raw)
    {
        var id = (uint)Math.Max(raw, 0);
        if (id > 1_000_000)
            id -= 1_000_000;
        else if (id > 500_000)
            id -= 500_000;
        return id;
    }

    private static string ItemName(uint id)
        => id != 0 && Svc.Data.GetExcelSheet<Item>().TryGetRow(id, out var row) ? row.Name.ToString() : "";

    private static uint? GP() => Player.Object is { } o ? o.CurrentGp : null;

    /// <summary>"763 1803 3972x3": active fishing buffs, stacks when more than one.</summary>
    private static string BuffText()
    {
        if (Player.Object is not { } o)
            return "";
        var parts = new List<string>();
        foreach (var s in o.StatusList)
        {
            if (!Buffs.Contains(s.StatusId))
                continue;
            parts.Add(s.Param > 1 ? $"{s.StatusId}x{s.Param}" : $"{s.StatusId}");
        }
        return string.Join(" ", parts);
    }

    /// <summary>The bait in use (on the moons the game keeps it in the Cosmic Exploration state).</summary>
    private static unsafe uint? Bait()
    {
        var wks = WKSManager.Instance();
        return wks == null ? null : wks->State.FishingBait;
    }
}
