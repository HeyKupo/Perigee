using Dalamud.Game.Text;
using Dalamud.Interface;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using ICE.Ui.MainUi;
using ICE.Ui.MainUi.Settings;
using ICE.Ui.MainUi.Settings.Settings_Misc;
using ICE.ConfigFiles;
using ICE.Utilities.Conditions;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.Dailies;
using ICE.Utilities.ImGuiTools;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using static ICE.Utilities.Cosmic_Helper.CosmicHelper;

namespace ICE.Ui
{
    /// <summary>Perigee's Overview: Moon today, Red Alerts, Mech Ops, what's up on this moon; the moon colors shared with Gold Progress.</summary>
    internal partial class OverlayWindow
    {
        private static MoonChoice.Result? _moons;
        private static ModeSelect _moonsMode;
        private static DateTime _moonsAt;
        private static string _moonsPriority = "";
        private const double MoonTodaySeconds = 5;

        /// <summary>The current class's relic is at the last stage with all its research done.</summary>
        private static bool CurrentRelicMaxed()
        {
            if (!CosmicHelper.Cosmic_ClassInfo().TryGetValue((uint)Player.Job, out var job))
                return false;
            var lastStage = CosmicMoonRegistry.All.Max(m => m.MaxRelicStage);
            return job.Stage_Current >= lastStage && job.CurrentExp.Values.All(e => e.Current >= e.Needed);
        }

        /// <summary>
        /// "Moon today" for the selected mode, refreshed every few seconds while idle (the planner isn't shared with a run),
        /// and right away when the mode or the moon priority changes.
        /// </summary>
        private static void DrawMoonToday()
        {
            var mode = C.SelectedMode;
            if (!MoonChoice.Modes.Contains(mode))
            {
                ImGui.TextDisabled("Moon today: no goal for this mode");
                GoMenuOnLine();
                return;
            }
            var priority = MoonChoice.Format(MoonChoice.Current());
            if (SchedulerMain.State == IceState.Idle
                && (_moons == null || _moonsMode != mode || _moonsPriority != priority
                    || (DateTime.Now - _moonsAt).TotalSeconds >= MoonTodaySeconds))
            {
                _moonsAt = DateTime.Now;
                try
                {
                    var built = MoonChoice.Build(mode);
                    if (built != null)
                    {
                        _moons = built;
                        _moonsMode = mode;
                        _moonsPriority = priority;
                    }
                }
                catch (Exception e)
                {
                    if (EzThrottler.Throttle("Overlay moon today", 60_000))
                        IceLogging.Error($"Moon today: {e.Message}");
                }
            }
            if (_moons is not { Moons.Count: > 0 } r || _moonsMode != mode)
            {
                ImGui.TextDisabled("Moon today: waiting for research data");
                GoMenuOnLine();
                return;
            }
            var best = r.Moons[0];
            ImGui.BeginGroup();
            ImGui.Text($"Moon today ({MoonChoice.ModeName(mode)}):");
            ImGui.SameLine();
            MoonName(best.Name);
            if (best.Here)
                ImGui.TextDisabled("(here)");
            else
                ImGui.Dummy(Vector2.Zero);
            ImGui.EndGroup();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(MoonChoice.Summary(best, r.Target));
            if (!MoonTravel.ShowButtons)
                return;
            ImGui.SameLine();
            if (!best.Here || MoonTravel.Busy)
                MoonTravel.DrawGoButton(best.Territory, best.Name, "overlay");
            else
                MoonTravel.DrawGoMenuButton("overlay");
        }

        /// <summary>The "Go to…" moon menu on the Moon today line when there's no suggestion to go to (travel stays handy).</summary>
        private static void GoMenuOnLine()
        {
            if (!MoonTravel.ShowButtons)
                return;
            ImGui.SameLine();
            MoonTravel.DrawGoMenuButton("overlay");
        }

        private static readonly Vector4 RedAlertOn = new(1f, 0.35f, 0.35f, 1f), RedAlertSoon = new(1f, 0.75f, 0.3f, 1f);

        /// <summary>
        /// Red Alerts, kept short: only moons with one on / announced or likely soon (window open, or opening within 30
        /// minutes) get a line; otherwise one line with the next expected. Hover for every moon with details.
        /// </summary>
        private static void DrawRedAlerts()
        {
            List<(CosmicMoonDefinition Moon, RedAlerts.Outlook O)> all;
            try
            {
                all = CosmicMoonRegistry.All.Select(m => (m, RedAlerts.For(m.TerritoryId, TimeSpan.FromMinutes(30)))).ToList();
            }
            catch (Exception e)
            {
                if (EzThrottler.Throttle("Overlay red alerts", 60_000))
                    IceLogging.Error($"Info panel (Red Alerts): {e.Message}");
                return;
            }
            var soonLimit = DateTime.UtcNow.AddMinutes(30);
            var notable = all.Where(x => x.O.State == RedAlerts.State.Active
                || (x.O.State == RedAlerts.State.Waiting && x.O.LikelyFromUtc <= soonLimit)).ToList();

            if (notable.Count == 0)
            {
                var next = all.Where(x => x.O.State == RedAlerts.State.Waiting).OrderBy(x => x.O.LikelyFromUtc).FirstOrDefault();
                ImGui.BeginGroup();
                if (next.Moon != null)
                {
                    ImGui.TextDisabled("Red Alert: next");
                    ImGui.SameLine();
                    MoonName(next.Moon.DisplayName);
                    ImGui.TextDisabled($"est. {RedAlerts.Clock(next.O.LikelyFromUtc!.Value)}");
                }
                else
                    ImGui.TextDisabled(all.Any(x => x.O.State == RedAlerts.State.Overdue) ? "Red Alert: nothing expected soon" : "Red Alert: none seen yet");
                ImGui.EndGroup();
                if (ImGui.IsItemHovered())
                    RedAlertTooltip(all);
                return;
            }

            void Line(string prefix, (CosmicMoonDefinition Moon, RedAlerts.Outlook O) x)
            {
                var color = x.O.State == RedAlerts.State.Active ? RedAlertOn : RedAlertSoon;
                ImGui.BeginGroup();
                if (prefix.Length > 0)
                {
                    ImGui.TextColored(color, prefix.TrimEnd());
                    ImGui.SameLine();
                }
                MoonName(x.Moon.DisplayName);
                ImGui.TextColored(color, RedAlerts.Short(x.O));
                ImGui.EndGroup();
                if (ImGui.IsItemHovered())
                    RedAlertTooltip(all);
            }
            if (notable.Count == 1)
            {
                Line("Red Alert: ", notable[0]);
                return;
            }
            ImGui.Text("Red Alert");
            if (ImGui.IsItemHovered())
                RedAlertTooltip(all);
            ImGui.Indent();
            foreach (var x in notable)
                Line("", x);
            ImGui.Unindent();
        }

        /// <summary>"Mech Op: ..." for the moon you're on (running, or the next one with its pilot sign-up); hover for every
        /// moon (same clock everywhere; names learned once seen).</summary>
        private static void DrawMechOps()
        {
            List<(CosmicMoonDefinition Moon, MechOps.Outlook O)> all;
            try
            {
                all = CosmicMoonRegistry.All.Select(m => (m, MechOps.For(m.TerritoryId))).ToList();
            }
            catch (Exception e)
            {
                if (EzThrottler.Throttle("Overlay mech ops", 60_000))
                    IceLogging.Error($"Info panel (Mech Ops): {e.Message}");
                return;
            }
            var here = all.FirstOrDefault(x => x.Moon.TerritoryId == Player.Territory.RowId);
            if (here.Moon == null)
                return;
            var line = $"Mech Op: {MechOps.Short(here.O)}";
            if (here.O.State == MechOps.State.Running)
                ImGui.TextColored(new Vector4(0.45f, 0.75f, 1f, 1f), line);
            else if (MechOps.PilotOpen(here.O) || here.O.StartUtc <= DateTime.UtcNow.AddMinutes(5))
                ImGui.TextColored(new Vector4(0.6f, 0.85f, 1f, 1f), line);
            else
                ImGui.TextDisabled(line);
            if (!ImGui.IsItemHovered())
                return;
            ImGui.BeginTooltip();
            try
            {
                foreach (var (moon, o) in all)
                {
                    MoonName(moon.DisplayName);
                    ImGui.Text(MechOps.Short(o));
                }
            }
            finally
            {
                ImGui.EndTooltip();
            }
        }

        /// <summary>Every moon: its line, then what's known (next weather, window, last start, quiet, intervals seen).</summary>
        private static void RedAlertTooltip(List<(CosmicMoonDefinition Moon, RedAlerts.Outlook O)> all)
        {
            ImGui.BeginTooltip();
            try
            {
                foreach (var (moon, o) in all)
                {
                    var text = RedAlerts.Short(o);
                    MoonName(moon.DisplayName);
                    if (o.State == RedAlerts.State.Active)
                        ImGui.TextColored(RedAlertOn, text);
                    else if (o.State == RedAlerts.State.Waiting && o.LikelyFromUtc <= DateTime.UtcNow.AddMinutes(30))
                        ImGui.TextColored(RedAlertSoon, text);
                    else
                        ImGui.Text(text);
                    if (o.Record is not { } r || r.LastStartUtc == null)
                        continue;
                    var details = new List<string>();
                    if (o.State == RedAlerts.State.Waiting && o.NextWeathers.Count > 0)
                        details.Add($"next: {string.Join(" or ", o.NextWeathers)}");
                    details.Add($"last {r.LastStartUtc.Value.ToLocalTime():ddd h:mm tt}{(r.LastStartExact ? "" : " (about)")}" +
                        (r.LastWeather.Length > 0 ? $" ({r.LastWeather} {r.LastVariant})" : ""));
                    ImGui.Indent();
                    ImGui.TextDisabled(string.Join(" · ", details));
                    ImGui.Unindent();
                }
            }
            finally
            {
                ImGui.EndTooltip();
            }
        }

        private static List<MoonNotices.Notice>? _notices;
        private static DateTime _noticesAt;

        /// <summary>What's up on this moon (boards only), refreshed every 3s. Hover a line for its missions.</summary>
        private static void DrawNotices()
        {
            if ((DateTime.Now - _noticesAt).TotalSeconds >= 3)
            {
                _noticesAt = DateTime.Now;
                try
                {
                    _notices = MoonNotices.Read();
                }
                catch (Exception e)
                {
                    _notices = null;
                    if (EzThrottler.Throttle("Overlay notices", 60_000))
                        IceLogging.Error($"Info panel: {e.Message}");
                }
            }
            if (_notices == null)
                return;
            if (_notices.Count == 0)
            {
                ImGui.TextDisabled("Nothing ungolded or critical up here");
                return;
            }
            // Missions for a crafter with a soul crystal are green, listed first, and counted on the line, so they stand
            // out even with a board full of ungolded missions.
            var green = new Vector4(0.45f, 0.9f, 0.45f, 1f);
            foreach (var n in _notices)
            {
                if (n.Count == 1)
                {
                    var one = $"{n.Label}: {n.Missions[0]}";
                    if (n.Green is [true, ..])
                        ImGui.TextColored(green, one);
                    else
                        ImGui.Text(one);
                    continue;
                }
                ImGui.Text($"{n.Label}: {n.Count}");
                var hovered = ImGui.IsItemHovered();
                if (n.CrystalTotal > 0)
                {
                    ImGui.SameLine(0, 0);
                    ImGui.TextColored(green, $" ({n.CrystalTotal} soul crystal)");
                    hovered |= ImGui.IsItemHovered();
                }
                if (!hovered)
                    continue;
                // Dailies: order by the planner (this character's perks), worked out now if the last one is stale.
                if (C.SelectedMode == ModeSelect.DailiesMode && MoonNotices.DailiesRankStale)
                {
                    MoonNotices.RefreshDailiesRank();
                    _noticesAt = DateTime.MinValue; // re-read with the new order next frame
                }
                // Most useful first (MoonNotices orders them); a long board shows its top missions, then counts per class.
                ImGui.BeginTooltip();
                for (var i = 0; i < n.Missions.Count; i++)
                {
                    if (n.Green is { } g && i < g.Count && g[i])
                        ImGui.TextColored(green, n.Missions[i]);
                    else
                        ImGui.Text(n.Missions[i]);
                }
                if (n.More.Length > 0)
                    ImGui.TextDisabled(n.More);
                ImGui.EndTooltip();
            }
        }

        /// <summary>Each moon's look, as two tones for a left-to-right shade (from the moon pictures): Sinus pale icy
        /// periwinkle, Phaenna magenta over deep blue, Oizys copper over teal, Auxesia sea green to dark teal.</summary>
        private static readonly Dictionary<string, (Vector4 A, Vector4 B)> MoonTones = new()
        {
            ["Sinus Ardorum"] = (new(0.74f, 0.77f, 0.90f, 1f), new(0.47f, 0.51f, 0.66f, 1f)),
            ["Phaenna"] = (new(0.82f, 0.45f, 0.78f, 1f), new(0.30f, 0.30f, 0.58f, 1f)),
            ["Oizys"] = (new(0.80f, 0.53f, 0.35f, 1f), new(0.25f, 0.42f, 0.44f, 1f)),
            ["Auxesia"] = (new(0.50f, 0.70f, 0.66f, 1f), new(0.12f, 0.30f, 0.27f, 1f)),
        };

        /// <summary>By full name ("Sinus Ardorum") or first word ("Sinus").</summary>
        private static (Vector4 A, Vector4 B) ToneOf(string moon) =>
            MoonTones.TryGetValue(moon, out var t) ? t
            : MoonTones.FirstOrDefault(kv => kv.Key.Split(' ')[0] == moon) is { Key: not null } kv2 ? kv2.Value
            : (new(0.6f, 0.6f, 0.6f, 1f), new(0.4f, 0.4f, 0.4f, 1f));

        /// <summary>The moon's first word ("Sinus") in its color, leaving the cursor on the same line for what follows.</summary>
        private static void MoonName(string moon)
        {
            var word = moon.Split(' ')[0];
            ImGui.TextColored(ToneOf(word).A, word);
            ImGui.SameLine(0, ImGui.CalcTextSize(" ").X);
        }

        /// <summary>A "Moon rest…" line with the moon in its own color (as in the progress bar) and the rest in the
        /// given color, or grey when none.</summary>
        private static void DrawMoonFirst(string line, Vector4? color)
        {
            var sp = line.IndexOf(' ');
            if (sp > 0)
            {
                var moon = line[..sp];
                ImGui.TextColored(ToneOf(moon).A, moon);
                ImGui.SameLine(0, ImGui.CalcTextSize(" ").X);
                line = line[(sp + 1)..];
            }
            if (color is { } c)
                ImGui.TextColored(c, line);
            else
                ImGui.TextDisabled(line);
        }
    }
}
