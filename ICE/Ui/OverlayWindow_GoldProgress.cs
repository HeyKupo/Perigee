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
    /// <summary>Perigee's Gold Progress: per-class progress, what's coming up, the soul crystal plan.</summary>
    internal partial class OverlayWindow
    {
        /// <summary>"Gold Progress: 1/11" (classes with every mission golded on all moons). Hover for each class under
        /// Crafters / Gatherers with what's left per moon: gold when fully golded, green for a crafter with a soul crystal.</summary>
        private static void DrawGoldProgress()
        {
            List<GoldPool.ClassProgress> progress;
            try
            {
                progress = GoldPool.Progress();
            }
            catch (Exception e)
            {
                if (EzThrottler.Throttle("Overlay gold progress", 60_000))
                    IceLogging.Error($"Info panel (Gold Progress): {e.Message}");
                return;
            }
            if (progress.Count == 0)
                return;
            var done = progress.Count(p => p.Left == 0);
            var line = $"Gold Progress: {done}/{progress.Count}";
            if (done == progress.Count)
                ImGui.TextColored(new Vector4(1f, 0.82f, 0.25f, 1f), line);
            else
                ImGui.Text(line);
            if (!ImGui.IsItemHovered())
                return;
            ImGui.BeginTooltip();
            try
            {
                var cid = (ulong)Player.CID;
                var board = BoardNow();
                var crafterRows = PlanGoldGroup(progress.Where(p => GoldPool.IsCrafter(p.Job)).ToList(), true, cid, board);
                var gathererRows = PlanGoldGroup(progress.Where(p => !GoldPool.IsCrafter(p.Job)).ToList(), false, cid, board);
                var all = crafterRows.Concat(gathererRows).ToList();
                if (PruneOtherMoons(all))
                    ImGui.TextDisabled("Plenty to do on this moon: other moons only for rare conditions.");
                SpendLineBudget(all);
                DrawGoldGroup("Crafters", crafterRows, true);
                DrawGoldGroup("Gatherers", gathererRows, false);
                DrawCrystalPlan(progress);
                ImGui.Spacing();
                ImGui.TextColored(new Vector4(0.45f, 0.9f, 0.45f, 1f), "Green");
                ImGui.SameLine();
                ImGui.TextDisabled("crafter with a soul crystal, or a gatherer");
                ImGui.TextDisabled("Conditions:");
                ImGui.SameLine();
                ImGui.TextColored(SoonColor(DateTime.UtcNow.AddMinutes(-1)), "now / 5m");
                ImGui.SameLine();
                ImGui.TextColored(SoonColor(DateTime.UtcNow.AddMinutes(15)), "30m");
                ImGui.SameLine();
                ImGui.TextColored(SoonColor(DateTime.UtcNow.AddMinutes(60)), "90m");
                ImGui.SameLine();
                ImGui.TextColored(SoonColor(DateTime.UtcNow.AddMinutes(120)), $"{ConditionSoon.HorizonHours:0}h");
                ImGui.TextColored(RareColor, "*");
                ImGui.SameLine();
                ImGui.TextDisabled("rare condition");
                ImGui.TextColored(RiskColor(1), "!");
                ImGui.SameLine();
                ImGui.TextDisabled("EX+ chain without a soul crystal (usually fails on the last step):");
                ImGui.SameLine();
                ImGui.TextColored(RiskColor(1), "! untried");
                ImGui.SameLine();
                ImGui.TextColored(RiskColor(2), "!! an early step failed");
                ImGui.SameLine();
                ImGui.TextColored(RiskColor(3), "!!! last step failed");
            }
            finally
            {
                ImGui.EndTooltip();
            }
        }

        /// <summary>Mission lines in the whole Gold Progress tooltip (both groups; the class lines with the bars don't
        /// count): about two per class while nothing is golded. Lines are handed out by priority across all classes
        /// (<see cref="GpLine.Prio"/>), so as classes get golded, the ones left show more of what's ahead.</summary>
        private const int MaxMissionLines = 22;

        private enum LineKind { OnBoard, Window, Reroll, NeedPreset, Chain }

        /// <summary>A mission line a class could show. Prio (lower first): 0 on the board now / needs a fishing preset;
        /// 1 a window open now (or within 5 min) or a rare one coming; 2 the class's next window worth heading for;
        /// 3 "on a re-roll" for a soul crystal class with at most one other suggestion, or an EX+ chain warning; 4 other
        /// windows within the horizon you could still reach (rare ones at 1); 5 "on a re-roll" otherwise.</summary>
        private sealed record GpLine(LineKind Kind, int Prio, ConditionSoon.Item? Window = null, int MoreNow = 0);

        /// <summary>One class's row in Gold Progress, planned before drawing (so the line budget covers both groups).</summary>
        private sealed class RowPlan
        {
            public GoldPool.ClassProgress P = null!;
            public List<(uint Step, uint Target)> OnBoard = new();
            public List<(uint Step, uint Target)> Reroll = new();
            public List<uint> NeedPreset = new();
            public (int Risk, string Text)? ChainLine;
            public DateTime? NextUtc;
            public List<GpLine> Lines = new();          // in drawing order
            public HashSet<GpLine> Shown = new();
        }

        /// <summary>Orders a group's classes and lists each one's candidate lines.</summary>
        private static List<RowPlan> PlanGoldGroup(List<GoldPool.ClassProgress> group, bool crafters, ulong cid, HashSet<uint> board)
        {
            var plans = new List<RowPlan>();
            var now = DateTime.UtcNow;
            // Ordered by when there's something to do: classes doable now, then by their soonest window, then nothing
            // within the horizon (a soul crystal class first on a tie), and fully golded classes last. All golded: job order.
            var rows = group.Select(p => GoldRow(p, crafters, cid, board)).ToList();
            foreach (var (p, picks, _, _, onBoard, reroll, nextUtc, condIds) in rows.OrderBy(r => r.Tier).ThenBy(r => r.Soonest)
                         .ThenBy(r => r.Tier < 4 && r.P.Crystal ? 0 : 1).ThenBy(r => r.P.Job))
            {
                var plan = new RowPlan { P = p, OnBoard = onBoard, Reroll = reroll, NextUtc = nextUtc };
                plans.Add(plan);
                if (p.Left == 0)
                    continue;
                if (onBoard.Count > 0)
                    plan.Lines.Add(new(LineKind.OnBoard, 0));
                // Windows: the class's best one (doable now, else the next worth heading for) and the others you could
                // still reach within the horizon. Missions sharing a window (same moon, condition and time, e.g. an EX
                // and an EX+ in the same weather) show as one line, the easiest (lowest rank); then one window per moon
                // (open now first, then rare, then soonest) — on this moon that makes "now on the board" + one upcoming.
                var first = picks.Count > 0 ? picks[0] : default;
                var windows = (first.Item is { } f0 ? new[] { f0 } : Array.Empty<ConditionSoon.Item>())
                    .Concat(ConditionSoon.All(condIds).Where(i => i.ToUtc >= now + ReachTime(i)))
                    .GroupBy(i => (i.Mission.TerritoryId, i.Condition, i.FromUtc))
                    .Select(g => g.OrderBy(i => i.Mission.Rank).First())
                    .GroupBy(i => i.Mission.TerritoryId)
                    .Select(g => g.OrderBy(i => i.FromUtc <= now.AddMinutes(ConditionSoon.NowMinutes) ? 0 : 1)
                                  .ThenBy(i => ConditionSoon.IsRare(i) ? 0 : 1).ThenBy(i => i.FromUtc).First())
                    .OrderBy(i => i.FromUtc)
                    .ToList();
                var nextShown = false;
                foreach (var w in windows)
                {
                    var openNow = w.FromUtc <= now.AddMinutes(ConditionSoon.NowMinutes);
                    // The first window worth heading for (within 30 min, 60 if rare) is the class's "next"; others are extras.
                    var prio = openNow || ConditionSoon.IsRare(w) ? 1
                             : !nextShown && WorthShowing(w) && onBoard.Count == 0 ? 2 : 4;
                    if (prio == 2)
                        nextShown = true;
                    plan.Lines.Add(new(LineKind.Window, prio, w, w.Id == first.Item?.Id ? first.MoreNow : 0));
                }
                // "On a re-roll": only for a soul crystal class or a gatherer (this moon's first). A crafter without a
                // crystal re-rolls anyway by doing what's on the board, and its missions come up on their own. Early
                // (prio 3) only with at most one other suggestion: any board brings some, every mission taken re-rolls it.
                var here = Player.Territory.RowId;
                plan.Reroll = Focus(p)
                    ? reroll.OrderBy(s => SheetMissionDict[s.Step].TerritoryId == here ? 0 : 1).ToList()
                    : new();
                if (plan.Reroll.Count > 0)
                {
                    var suggestions = (onBoard.Count > 0 ? 1 : 0) + (windows.Any(WorthShowing) ? 1 : 0);
                    plan.Lines.Add(new(LineKind.Reroll, suggestions <= 1 ? 3 : 5));
                }
                // Fishing missions tried without an AutoHook preset: left out until one is set (GoldPool.NoFishPreset).
                plan.NeedPreset = !crafters ? p.Ungolded.Where(id => SheetMissionDict.TryGetValue(id, out var nm) && GoldPool.NeedsFishPreset(cid, id, nm)).ToList() : new();
                if (plan.NeedPreset.Count > 0)
                    plan.Lines.Add(new(LineKind.NeedPreset, 0));
                // EX+ chains on a crafter without a crystal: left out of the order and of Gold Completion. Only once the
                // class has nothing else to show, one grey line for the most promising chain, behind a colored warning.
                plan.ChainLine = crafters && !p.Crystal && onBoard.Count == 0 && picks.Count == 0 && nextUtc == null && reroll.Count == 0
                    ? ExPlusChainLine(p, cid, board) : null;
                if (plan.ChainLine != null)
                    plan.Lines.Add(new(LineKind.Chain, 3));
            }
            return plans;
        }

        /// <summary>Classes Gold Progress puts first for spare lines and the only ones with re-roll hints: crafters with their soul
        /// crystal, and gatherers (no crystal needed: every ungolded mission is worth a try, rare conditions included).</summary>
        private static bool Focus(GoldPool.ClassProgress p) => p.Crystal || !GoldPool.IsCrafter(p.Job);

        /// <summary>Tie-break within a priority: crafters holding a soul crystal first while other crafters still wait
        /// for one (finishing frees the crystal), then gatherers, then the other crafters.</summary>
        private static int FocusTier(GoldPool.ClassProgress p, bool crystalsWanted) =>
            p.Crystal ? (crystalsWanted ? 0 : 1) : !GoldPool.IsCrafter(p.Job) ? 1 : 2;

        /// <summary>Drops window lines on other moons that would only pull you away: when most classes left have a
        /// mission on this moon's board ("plenty to do here"), every other-moon window except a rare one for a soul
        /// crystal class or a gatherer; and always, a rare other-moon window for a crafter without a crystal unless a
        /// soul crystal class or a gatherer has a window on that moon too. Returns whether "plenty to do here" is on.</summary>
        private static bool PruneOtherMoons(List<RowPlan> all)
        {
            var here = Player.Territory.RowId;
            var left = all.Where(r => r.P.Left > 0).ToList();
            var busy = left.Count > 0 && left.Count(r => r.OnBoard.Count > 0) * 2 > left.Count;
            static bool Away(GpLine l, uint here) => l.Kind == LineKind.Window && l.Window!.Mission.TerritoryId != here;
            if (busy)
                foreach (var r in left)
                    r.Lines.RemoveAll(l => Away(l, here) && !(Focus(r.P) && ConditionSoon.IsRare(l.Window!)));
            var focusMoons = left.Where(r => Focus(r.P))
                .SelectMany(r => r.Lines.Where(l => Away(l, here)).Select(l => l.Window!.Mission.TerritoryId)).ToHashSet();
            foreach (var r in left.Where(r => !Focus(r.P)))
                r.Lines.RemoveAll(l => Away(l, here) && ConditionSoon.IsRare(l.Window!) && !focusMoons.Contains(l.Window!.Mission.TerritoryId));
            return busy;
        }

        /// <summary>Picks <see cref="MaxMissionLines"/> lines across all classes: by priority, then
        /// <see cref="FocusTier"/>, then display order and the class's own order.</summary>
        private static void SpendLineBudget(List<RowPlan> all)
        {
            var crystalsWanted = all.Any(r => r.P.Left > 0 && !r.P.Crystal && GoldPool.IsCrafter(r.P.Job));
            var chosen = all.Where(r => r.P.Left > 0)
                .SelectMany((r, ri) => r.Lines.Select((l, li) => (Row: r, GpLine: l, Key: (l.Prio, FocusTier(r.P, crystalsWanted), ri, li))))
                .OrderBy(x => x.Key)
                .Take(MaxMissionLines);
            foreach (var x in chosen)
                x.Row.Shown.Add(x.GpLine);
        }

        private static void DrawGoldGroup(string title, List<RowPlan> rows, bool crafters)
        {
            if (rows.Count == 0)
                return;
            ImGui.Text(title);
            ImGui.Indent();
            var gold = new Vector4(1f, 0.82f, 0.25f, 1f);
            var green = new Vector4(0.45f, 0.9f, 0.45f, 1f);
            // Only while the crystal is still in this class's gearset and another crafter without one has work left.
            var canMove = GoldPool.CrystalCanMove();
            foreach (var r in rows)
            {
                var p = r.P;
                if (p.Left == 0)
                {
                    // ★ CRP (62 golded)
                    ImGui.PushStyleColor(ImGuiCol.Text, gold);
                    ImGui.PushFont(UiBuilder.IconFont);
                    ImGui.TextUnformatted(FontAwesomeIcon.Star.ToIconString());
                    ImGui.PopFont();
                    ImGui.PopStyleColor();
                    ImGui.SameLine();
                    var abbrevX = ImGui.GetCursorPosX();
                    ImGui.TextColored(gold, $"{(Job)p.Job}");
                    // The counts line up too: after the widest class abbreviation.
                    ImGui.SameLine();
                    ImGui.SetCursorPosX(abbrevX + GoldPool.AllClasses.Max(j => ImGui.CalcTextSize(((Job)j).ToString()).X) + ImGui.GetStyle().ItemSpacing.X);
                    ImGui.TextDisabled($"({p.Total} golded)" + (p.Crystal && canMove ? " — its soul crystal can move on" : ""));
                    continue;
                }
                // Green: a crafter with a soul crystal, or a gatherer (no crystal needed, every ungolded mission is worth a try).
                var labelX = ImGui.GetCursorPosX();
                if (p.Crystal || !crafters)
                    ImGui.TextColored(green, $"{(Job)p.Job}");
                else
                    ImGui.TextColored(new Vector4(0.85f, 0.85f, 0.85f, 1f), $"{(Job)p.Job}"); // muted white under the white headers
                // Every bar starts at the same place: after the widest class abbreviation.
                ImGui.SameLine();
                ImGui.SetCursorPosX(labelX + GoldPool.AllClasses.Max(j => ImGui.CalcTextSize(((Job)j).ToString()).X) + ImGui.GetStyle().ItemSpacing.X);
                DrawGoldBar(p, gold);
                if (crafters && !p.Crystal && C.SelectedMode == ModeSelect.MissionGoldMode && GoldPool.Active)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled("— untried only");
                }
                // No window listed below: when the next one is, on the class's line.
                if (!r.Shown.Any(l => l.Kind is LineKind.Window or LineKind.OnBoard) && r.NextUtc is { } nx)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled($"— next in {RedAlerts.Span(nx)}");
                }
                if (r.Shown.Count == 0)
                    continue;
                ImGui.Indent();
                foreach (var l in r.Lines.Where(r.Shown.Contains))
                {
                    switch (l.Kind)
                    {
                        case LineKind.OnBoard:
                            DrawMoonFirst(MissionLine("now (on the board)", r.OnBoard), SoonColor(DateTime.UtcNow));
                            break;
                        case LineKind.Window:
                            DrawWindowLine(l.Window!, l.MoreNow, p);
                            break;
                        case LineKind.Reroll:
                            DrawMoonFirst(MissionLine("on a re-roll", r.Reroll), null);
                            break;
                        case LineKind.NeedPreset:
                            DrawMoonFirst(MissionLine("needs a fishing preset", r.NeedPreset.Select(id => (id, id)).ToList()), null);
                            break;
                        case LineKind.Chain when r.ChainLine is { } cl:
                            ImGui.TextColored(RiskColor(cl.Risk), new string('!', cl.Risk));
                            ImGui.SameLine();
                            DrawMoonFirst(cl.Text, null);
                            break;
                    }
                }
                ImGui.Unindent();
            }
            ImGui.Unindent();
        }

        private static void DrawWindowLine(ConditionSoon.Item soon, int more, GoldPool.ClassProgress p)
        {
            var line = ConditionSoon.Text(soon) + UnlocksSuffix(soon.Id, p) + (more > 0 ? $" (+{more} more now)" : "");
            if (line.StartsWith("* "))
            {
                // The rare marker in its own color so it stands out even next to a grey line.
                ImGui.TextColored(RareColor, "*");
                ImGui.SameLine();
                line = line[2..];
            }
            DrawMoonFirst(line, SoonColor(soon.FromUtc));
        }

        /// <summary>Gold Progress lists what can be acted on now, not everything ahead: a window shows only if it opens
        /// within this many minutes (rare ones: <see cref="RareAheadMinutes"/>)…</summary>
        private const double AheadMinutes = 30;
        private const double RareAheadMinutes = 60;

        /// <summary>…and only if it's still open by the time you'd get there and accept it (another moon: a hop and the
        /// walk; this moon: the walk).</summary>
        private static bool WorthShowing(ConditionSoon.Item i)
        {
            var now = DateTime.UtcNow;
            if (i.ToUtc < now + ReachTime(i))
                return false;
            return i.FromUtc <= now.AddMinutes(ConditionSoon.IsRare(i) ? RareAheadMinutes : AheadMinutes);
        }

        /// <summary>Time to get to a window's mission and accept it: another moon a hop and the walk, this moon the walk.</summary>
        private static TimeSpan ReachTime(ConditionSoon.Item i)
            => TimeSpan.FromMinutes(i.Mission.TerritoryId == Player.Territory.RowId ? 0.5 : 2.5);

        /// <summary>A Gold Progress row and its sort key. Missions that count: every ungolded one, except for a crafter
        /// without a soul crystal, where only the untried ones do (Gold Completion skips the rest). Tier 0: one is on this
        /// moon's board now (weather / timed / Red Alert ones only through their condition), or a condition is on or
        /// within 5 min; 1: a window within the horizon (Soonest, to the minute so equal windows tie); 2: only a re-roll
        /// can bring one (no special condition, not on the board); 3: nothing within the horizon; 4: fully golded.</summary>
        private static (GoldPool.ClassProgress P, List<(ConditionSoon.Item Item, int MoreNow)> Picks, int Tier, DateTime Soonest,
            List<(uint Step, uint Target)> OnBoard, List<(uint Step, uint Target)> Reroll, DateTime? NextUtc, List<uint> CondIds) GoldRow(GoldPool.ClassProgress p, bool crafters, ulong cid, HashSet<uint> board)
        {
            if (p.Left == 0)
                return (p, new(), 4, DateTime.MaxValue, new(), new(), null, new());
            var counted = (crafters && !p.Crystal ? p.Ungolded.Where(id => GoldPool.Untried(cid, id) && !GoldPool.ExPlusChain(id)) : p.Ungolded)
                .Where(id => SheetMissionDict.TryGetValue(id, out var m) && !m.Jobs.Any(j => Player.GetLevel((Job)j) < m.Level)
                    && !GoldPool.NeedsFishPreset(cid, id, m))
                .ToList();
            // A sequential can't come up on its own: the step is the mission before it on the board, else the one that
            // starts its chain. A sequential whose earlier mission isn't golded yet is left out: that earlier mission is
            // listed itself, and golding it brings the sequential up in its place.
            var steps = counted.Where(id => !EarlierUngolded(id)).Select(id => (Step: StepFor(id, board), Target: id)).ToList();
            // Everything on this moon's board right now, whatever its kind (a timed or weather one that's up is doable
            // now; it used to show only through its condition, where a rarer one could hide it behind "+1 more now").
            var onBoard = steps.Where(s => board.Contains(s.Step)).ToList();
            var upNow = onBoard.Select(s => s.Target).ToHashSet();
            // Windows come from what you'd actually do: for a sequential, the mission that starts its chain (often
            // timed), so a crystal class whose last missions are a chain's end gets a forecast (it showed "nothing
            // soon" before).
            var condIds = steps.Where(s => !upNow.Contains(s.Target)).Select(s => s.Step).Distinct().ToList();
            // Shown: windows worth acting on (WorthShowing). The next window further out still orders the class and
            // shows as "next in …" on its line.
            var picks = ConditionSoon.Picks(condIds, WorthShowing);
            var later = ConditionSoon.All(condIds).Where(i => i.FromUtc > DateTime.UtcNow).Select(i => (DateTime?)i.FromUtc).Min();
            var reroll = steps.Where(s => !board.Contains(s.Step) && Unconditional(SheetMissionDict[s.Target])).ToList();
            var soonest = picks.Count > 0 ? picks.Min(x => x.Item.FromUtc) : later ?? DateTime.MaxValue;
            var tier = onBoard.Count > 0 || (picks.Count > 0 && soonest <= DateTime.UtcNow.AddMinutes(ConditionSoon.NowMinutes)) ? 0
                     : soonest != DateTime.MaxValue ? 1
                     : reroll.Count > 0 ? 2 : 3;
            var key = tier == 0 ? DateTime.MinValue
                    : tier == 1 ? new DateTime(soonest.Ticks - soonest.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc)
                    : DateTime.MaxValue;
            return (p, picks, tier, key, onBoard, reroll, later, condIds);
        }

        /// <summary>Every mission on this moon's boards right now (all classes); empty off the moons or before the
        /// research data loads.</summary>
        private static HashSet<uint> BoardNow()
        {
            var ids = new HashSet<uint>();
            if (!PlayerHelper.IsInCosmicZone() || !DailiesMissionState.ResearchReady() || !DailiesMissionState.TryRead(out var boards))
                return ids;
            foreach (var j in boards.Values)
                ids.UnionWith(j.Basic.Concat(j.Provisional).Concat(j.Critical).Concat(j.Sequential));
            return ids;
        }

        /// <summary>"label — Sinus: name (+2 more)".</summary>
        private static string MissionLine(string label, List<(uint Step, uint Target)> ids)
        {
            var (step, target) = ids[0];
            var m = SheetMissionDict[step];
            // Only for a sequential whose earlier missions are golded: golding the step again brings it up.
            var name = step == target ? m.Name : $"{m.Name} → unlocks {SheetMissionDict[target].Name}";
            return $"{CosmicMoonRegistry.GetDisplayName(m.TerritoryId).Split(' ')[0]} {label} — {name}" + (ids.Count > 1 ? $" (+{ids.Count - 1} more)" : "");
        }

        /// <summary>
        /// Where soul crystals go next (3 moves a week): the crystal classes in order of how soon they're free (fewest
        /// left), then the crafters without one, most missions needing a crystal first (EX+ chains, and missions
        /// already tried without one), split into the next batch (as many as there are crystals) and later.
        /// </summary>
        private static void DrawCrystalPlan(List<GoldPool.ClassProgress> progress)
        {
            var cid = (ulong)Player.CID;
            var crafters = progress.Where(p => GoldPool.IsCrafter(p.Job)).ToList();
            var holders = crafters.Where(p => p.Crystal).OrderBy(p => p.Left).ToList();
            int Needs(GoldPool.ClassProgress p) => p.Ungolded.Count(id => GoldPool.ExPlusChain(id) || !GoldPool.Untried(cid, id));
            var targets = crafters.Where(p => !p.Crystal && p.Left > 0).Select(p => (P: p, Needs: Needs(p)))
                .Where(x => x.Needs > 0).OrderByDescending(x => x.Needs).ThenByDescending(x => x.P.Left).ToList();
            if (holders.Count == 0 && targets.Count == 0)
                return;
            var green = new Vector4(0.45f, 0.9f, 0.45f, 1f);
            ImGui.Spacing();
            ImGui.Text("Soul crystals");
            ImGui.Indent();
            if (holders.Count > 0)
            {
                ImGui.TextDisabled("free next:");
                foreach (var h in holders)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(green, $"{(Job)h.Job}");
                    ImGui.SameLine(0, 0);
                    ImGui.TextDisabled(h.Left == 0 ? " (free now)" : $" ({h.Left} left)");
                }
            }
            if (targets.Count > 0)
            {
                var batch = Math.Max(1, holders.Count);
                void Row(string label, IEnumerable<(GoldPool.ClassProgress P, int Needs)> xs)
                {
                    ImGui.TextDisabled(label);
                    foreach (var x in xs)
                    {
                        ImGui.SameLine();
                        ImGui.TextColored(new Vector4(0.85f, 0.85f, 0.85f, 1f), $"{(Job)x.P.Job}");
                        ImGui.SameLine(0, 0);
                        ImGui.TextDisabled($" ({x.Needs} need one)");
                    }
                }
                Row("then move to:", targets.Take(batch));
                if (targets.Count > batch)
                    Row("after that:", targets.Skip(batch));
            }
            ImGui.TextDisabled("3 moves a week");
            ImGui.Unindent();
        }

        /// <summary>" → unlocks X" when the condition line is for a chain's earlier mission and X is this class's
        /// ungolded mission further on.</summary>
        private static string UnlocksSuffix(uint stepId, GoldPool.ClassProgress p)
        {
            if (p.Ungolded.Contains(stepId))
                return "";
            var target = GoldPool.ChainOf(stepId).SkipWhile(id => id != stepId).Skip(1).FirstOrDefault(p.Ungolded.Contains);
            return target != 0 && SheetMissionDict.TryGetValue(target, out var t) ? $" → unlocks {t.Name}" : "";
        }

        /// <summary>A sequential whose mission before it isn't golded yet.</summary>
        private static bool EarlierUngolded(uint id) =>
            SheetMissionDict.TryGetValue(id, out var m) && m.IsSequence && m.PreviousMissionId != 0
            && CosmicHandler.MissionStatus(m.PreviousMissionId) != CosmicHelper.Status.Gold;

        /// <summary>What to do for a mission: itself when it's on the board or isn't a sequential; for a sequential, the
        /// nearest mission before it in its chain that's on the board, else the one that starts the chain.</summary>
        private static uint StepFor(uint id, HashSet<uint> board)
        {
            var cur = id;
            for (var hops = 0; hops < 10; hops++)
            {
                if (board.Contains(cur) || !SheetMissionDict.TryGetValue(cur, out var m) || !m.IsSequence
                    || m.PreviousMissionId == 0 || !SheetMissionDict.ContainsKey(m.PreviousMissionId))
                    return cur;
                cur = m.PreviousMissionId;
            }
            return cur;
        }

        /// <summary>No special condition needed: not weather, timed or critical, and for a sequential, neither is the
        /// mission that starts its chain (a sequential only comes up after the one before it).</summary>
        private static bool Unconditional(CosmicInfo m)
        {
            for (var hops = 0; hops < 10; hops++)
            {
                if (m.IsWeather || m.IsTimed || m.IsCritical)
                    return false;
                if (!m.IsSequence || m.PreviousMissionId == 0 || !SheetMissionDict.TryGetValue(m.PreviousMissionId, out var prev))
                    return true;
                m = prev;
            }
            return false;
        }

        /// <summary>Rare conditions (the rarest weather, Red Alerts) stand out in this color.</summary>
        private static readonly Vector4 RareColor = new(1f, 0.45f, 0.85f, 1f);

        /// <summary>A thin bar on the text line: golded share in gold, then what's left on each moon in its tones (most
        /// first), then the percent and each moon's count in its color (the bar's legend; a tooltip can't be hovered).</summary>
        private static void DrawGoldBar(GoldPool.ClassProgress p, Vector4 gold)
        {
            var font = ImGui.GetFontSize();
            var width = font * 10;
            var height = MathF.Max(1, font * 0.1f);
            var muted = new Vector4(gold.X * 0.75f, gold.Y * 0.72f, gold.Z * 0.8f, 1f); // gold, toned down for the bar
            var pos = ImGui.GetCursorScreenPos();
            var top = pos.Y + (ImGui.GetTextLineHeight() - height) / 2;
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(new Vector2(pos.X, top), new Vector2(pos.X + width, top + height), ImGui.GetColorU32(new Vector4(0.15f, 0.15f, 0.15f, 1f)));
            var x = pos.X;
            float Part(int n) => p.Total == 0 ? 0 : width * n / p.Total;
            var g = Part(p.Golded);
            if (g > 0)
                dl.AddRectFilled(new Vector2(x, top), new Vector2(x + g, top + height), ImGui.GetColorU32(muted));
            x += g;
            var moons = p.LeftByMoon.OrderByDescending(kv => kv.Value).ToList();
            foreach (var (moon, n) in moons)
            {
                var w = Part(n);
                var (a, b) = ToneOf(moon);
                uint ca = ImGui.GetColorU32(a), cb = ImGui.GetColorU32(b);
                dl.AddRectFilledMultiColor(new Vector2(x, top), new Vector2(x + w, top + height), ca, cb, cb, ca);
                x += w;
            }
            ImGui.Dummy(new Vector2(width, ImGui.GetTextLineHeight()));
            ImGui.SameLine();
            ImGui.TextColored(muted, $"{(p.Total == 0 ? 0 : Math.Floor(100.0 * p.Golded / p.Total)):0}%");
            foreach (var (moon, n) in moons)
            {
                ImGui.SameLine();
                ImGui.TextColored(ToneOf(moon).A, $"{moon.Split(' ')[0]} {n}");
            }
        }

        /// <summary>! yellow, !! orange, !!! red.</summary>
        private static Vector4 RiskColor(int risk) => risk switch
        {
            >= 3 => new Vector4(1f, 0.35f, 0.3f, 1f),
            2 => new Vector4(1f, 0.6f, 0.2f, 1f),
            _ => new Vector4(1f, 0.9f, 0.3f, 1f),
        };

        /// <summary>The most promising EX+ chain of a crafter without a crystal (fewest warnings, then on the board,
        /// then soonest window): what to do next for it, as a now / window text, and how many more chains. None that's
        /// only on a re-roll: no re-roll lines for a crafter without a crystal.</summary>
        private static (int Risk, string Text)? ExPlusChainLine(GoldPool.ClassProgress p, ulong cid, HashSet<uint> board)
        {
            var chains = p.Ungolded.Where(GoldPool.ExPlusChain).Select(GoldPool.ChainOf).Where(c => c.Count > 0)
                .GroupBy(c => c[0]).Select(g => g.First()).ToList();
            var options = new List<(int Risk, int Order, DateTime At, string Text)>();
            foreach (var chain in chains)
            {
                var target = chain.FirstOrDefault(id => CosmicHandler.MissionStatus(id) != CosmicHelper.Status.Gold);
                if (target == 0 || !SheetMissionDict.TryGetValue(target, out var tm) || tm.Jobs.Any(j => Player.GetLevel((Job)j) < tm.Level))
                    continue;
                var risk = GoldPool.ChainRisk(cid, chain);
                var step = StepFor(target, board);
                var unlocks = step == target ? "" : $" → unlocks {tm.Name}";
                if (board.Contains(step))
                    options.Add((risk, 0, DateTime.MinValue, MissionLine("now (on the board)", new() { (step, target) })));
                else if (ConditionSoon.Pick(new[] { step }) is { } soon)
                    options.Add((risk, 1, soon.FromUtc, ConditionSoon.Text(soon).TrimStart('*', ' ') + unlocks));
            }
            if (options.Count == 0)
                return null;
            var best = options.OrderBy(o => o.Risk).ThenBy(o => o.Order).ThenBy(o => o.At).First();
            return (best.Risk, best.Text + (options.Count > 1 ? $" (+{options.Count - 1} more EX+ chains)" : ""));
        }

        /// <summary>How soon a condition comes: on now or within 5 min — time to head there (orange), within 30 min (amber),
        /// within 90 min (blue), later (grey).</summary>
        private static Vector4 SoonColor(DateTime fromUtc)
        {
            var minutes = (fromUtc - DateTime.UtcNow).TotalMinutes;
            return minutes <= 5 ? new Vector4(1f, 0.55f, 0.2f, 1f)
                 // Further out, more muted: 30m a softer amber (below the bar's gold), 90m a dusty blue.
                 : minutes <= 30 ? new Vector4(0.82f, 0.72f, 0.45f, 1f)
                 : minutes <= 90 ? new Vector4(0.52f, 0.62f, 0.74f, 1f)
                 : new Vector4(0.6f, 0.6f, 0.6f, 1f);
        }
    }
}
