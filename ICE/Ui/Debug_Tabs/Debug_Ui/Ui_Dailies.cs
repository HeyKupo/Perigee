using Dalamud.Interface.Utility.Raii;
using ECommons.GameHelpers;
using ICE.Ui.MainUi.ModeSelect_Modes;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.Dailies;
using System.Collections.Generic;
using System.Text;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace ICE.Ui.Debug_Tabs.Debug_Ui
{
    /// <summary>
    /// Dailies dry run: what the Dailies mode would pick next and why, built the same way the mode builds it
    /// (same planner, same inputs). Never starts anything.
    /// </summary>
    internal class Ui_Dailies
    {
        private static DailiesPlanner.Plan? _plan;
        private static MoonChoice.Result? _moons;
        private static DateTime _lastMoons = DateTime.MinValue;
        private const double MoonsRefreshSeconds = 15;   // four full plans: not every 2 s
        private static DailiesReader.SuccessInfo? _successes;
        private static bool _autoRefresh = true;
        private static DateTime _lastRefresh = DateTime.MinValue;
        private static string _status = "";

        public static void Draw()
        {
            // Everything scrolls sideways in one child, so long pick notes and table rows stay reachable
            // at any window width.
            var want = ContentWidth();
            if (ImGui.GetContentRegionAvail().X < want)
                ImGui.SetNextWindowContentSize(new Vector2(want, 0));
            using var scroll = ImRaii.Child("##dailiesDryRun", new Vector2(0, 0), false, ImGuiWindowFlags.HorizontalScrollbar);
            if (!scroll.Success)
                return;

            if (GenericHelpers.TryGetAddonMaster<WKSHud>("WKSHud", out var hud) && hud.IsAddonReady)
            {
                if (ImGui.Button("Open Stellar Successes"))
                    hud.Steller();
                ImGui.SameLine();
            }

            // Only read game data on a moon with research loaded; during logout/zoning it disappears mid-read.
            var canRead = Player.Available && PlayerHelper.IsInCosmicZone() && DailiesMissionState.ResearchReady();
            if (ImGui.Button("Refresh") && canRead)
                Refresh();
            ImGui.SameLine();
            ImGui.Checkbox("Auto (2s)", ref _autoRefresh);
            ImGui.SameLine();
            if (ImGui.Button("Copy report"))
                ImGui.SetClipboardText(BuildReport(_plan, _successes, _moons));
            DrawLogSetting();

            ImGui.TextDisabled($"Settings enabled (edit under Mode Selection → Dailies): {SettingsText()}");
            if (!canRead)
                ImGui.TextDisabled("Not on a Cosmic Exploration moon (or research not loaded yet): refresh paused.");
            else if (_autoRefresh && (DateTime.Now - _lastRefresh).TotalSeconds >= 2)
                Refresh();
            if (!string.IsNullOrEmpty(_status))
                ImGui.TextColored(new Vector4(1, 0.6f, 0.3f, 1), _status);

            ImGui.Separator();
            ImGui.Text(_successes == null
                ? "Stellar Successes: not read yet (open the window once)"
                : $"Stellar Successes: {_successes.Points} / {_successes.Target}{(_successes.IsDone ? " — done for today" : "")}");
            DrawMoons();
            DrawPlan();
        }

        /// <summary>"Moon today" for Dailies, one line; the reasoning and other modes are in the Moon choice tab.</summary>
        private static void DrawMoons()
        {
            if (_moons is not { Moons.Count: > 0 } r)
                return;
            var best = r.Moons[0];
            ImGui.TextColored(TitleColor, $"Moon today: {MoonChoice.Summary(best, r.Target)}{(best.Here ? " (you're here)" : "")}");
            ImGui.SameLine();
            ImGui.TextDisabled("(why, and other modes: Ui → Moon choice)");
        }

        private static void Refresh()
        {
            _lastRefresh = DateTime.Now;
            _status = "";
            try
            {
                if (DailiesReader.TryReadSuccesses(out var s))
                    _successes = s;
                if (_moons == null || (DateTime.Now - _lastMoons).TotalSeconds >= MoonsRefreshSeconds)
                {
                    _moons = MoonChoice.Build(ModeSelect.DailiesMode) ?? _moons;
                    _lastMoons = DateTime.Now;
                }
                // Last: the moon plans above reuse the planner's per-plan state.
                var plan = Task_Dailies.BuildPlan(out var notReady);
                if (plan != null)
                    _plan = plan;
                else
                    _status = notReady;
            }
            catch (Exception ex)
            {
                _status = $"Refresh failed: {ex.Message}";
                IceLogging.Error($"[Dailies dry run] {ex}");
            }
        }

        private static void DrawPlan()
        {
            if (_plan == null)
            {
                ImGui.TextDisabled("No plan yet.");
                return;
            }

            var p = _plan;
            ImGui.Text($"Moon: {p.MoonName}   relic cap here: {p.MoonCap}   gold chain: {p.ChainCount?.ToString() ?? "unknown"}");
            foreach (var note in p.Notes)
                ImGui.TextColored(new Vector4(1, 0.8f, 0.3f, 1), note);

            ImGui.Spacing();
            ImGui.Text("Next pick");
            var n = p.Next;
            ImGui.BulletText(n != null
                ? $"{n.Abbrev}{(n.IsLeveling ? $" lv{n.Level}" : "")} → {MissionLabel(n.PickedMission)} ({n.PickedMissionNote})"
                : "Nothing on this moon fits the perks right now.");
            ImGui.BulletText(p.LevelingNote);
            ImGui.Text($"Class order: {string.Join(" > ", p.Order.Select(c => c.Abbrev))}");
            DrawDoneTable();
            DrawGoldRecord();

            ImGui.Spacing();
            DrawClassTable(p);
            ImGui.Spacing();
            DrawPoolTable(p);
            ImGui.Spacing();
            DrawMissionsUp(p);
        }

        private static readonly string[] PoolHeaders = { "Class", "#", "Mission", "Status", "Research", "Usable", "Value", "XP", "Travel", "Cosmo / moon / tokens", "Gold rate / expected" };

        private static uint _poolOpenFor = uint.MaxValue;

        /// <summary>
        /// Each class's pool under its own header, in class order and best first within a class: the missions its pick
        /// was chosen from (on the board, not done today, eligible), so the pick can be compared with what it beat.
        /// The next pick's class opens by itself (again whenever the next pick moves to another class); the rest are
        /// a click away.
        /// </summary>
        private static void DrawPoolTable(DailiesPlanner.Plan p)
        {
            var classes = PoolClasses(p).ToList();
            if (classes.Count == 0)
            {
                ImGui.TextDisabled("Mission pools: no class has missions to pick from.");
                return;
            }

            ImGui.TextColored(TitleColor, p.AtHub
                ? "Mission pools: which mission, per class (at the hub: every DoL mission counts as area)"
                : "Mission pools: which mission, per class");
            var next = p.Next?.Job ?? 0;
            var nextChanged = next != _poolOpenFor;
            _poolOpenFor = next;

            var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit;
            foreach (var c in classes)
            {
                if (nextChanged)
                    ImGui.SetNextItemOpen(c.Job == next, ImGuiCond.Always);
                if (!ImGui.CollapsingHeader($"{c.Abbrev} ({c.Pool.Count}){(c.Job == next ? " (next pick)" : "")}##pool{c.Job}"))
                    continue;
                if (!ImGui.BeginTable($"DailiesPool{c.Job}", PoolHeaders.Length - 1, flags))
                    continue;
                foreach (var h in PoolHeaders.Skip(1))
                    ImGui.TableSetupColumn(h);
                ImGui.TableHeadersRow();
                foreach (var row in ClassPoolRows(c))
                {
                    ImGui.TableNextRow();
                    foreach (var cell in row.Skip(1))
                    {
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(cell);
                    }
                }
                ImGui.EndTable();
            }
        }

        private static IEnumerable<DailiesPlanner.ClassEval> PoolClasses(DailiesPlanner.Plan p)
            => p.Order.Concat(p.Classes.Except(p.Order)).Where(c => c.Pool.Count > 0);

        private static List<string[]> PoolRows(DailiesPlanner.Plan p)
            => PoolClasses(p).SelectMany(ClassPoolRows).ToList();

        private static List<string[]> ClassPoolRows(DailiesPlanner.ClassEval c)
        {
            var rows = new List<string[]>();
            for (var i = 0; i < c.Pool.Count; i++)
            {
                var e = c.Pool[i];
                var m = CosmicHelper.SheetMissionDict[e.Id];
                var tokens = m.TokenItemId != 0 ? $" / {m.TokenItemAmount}" : "";
                rows.Add(new[]
                {
                    i == 0 ? c.Abbrev : "",
                    (i + 1).ToString(),
                    MissionLabel(e.Id),
                    CosmicHandler.MissionStatus(e.Id).ToString(),
                    e.Research,
                    e.Usable.ToString(),
                    e.Value.ToString("0"),
                    e.Xp > 0 ? e.Xp.ToString("0") : "-",
                    TravelText(e),
                    $"{m.CosmoCredit} / {m.LunarCredit}{tokens}",
                    $"{(e.GoldRate < 0 ? "-" : e.GoldRate.ToString("P0"))} / ~{e.Seconds:0}s{(e.Estimated ? " est." : "")}",
                });
            }
            return rows;
        }

        /// <summary>
        /// Critical and provisional missions currently up, one row each, under section headers. Provisionals are
        /// shown only when this character allows them, and only the ones the hard-mission opt-in lets through.
        /// </summary>
        private static void DrawMissionsUp(DailiesPlanner.Plan p)
        {
            var sections = MissionsUp(p);
            if (sections.All(sec => sec.Rows.Count == 0))
            {
                ImGui.TextDisabled("No critical missions up" + (p.Hard.Allowed ? " and no allowed provisional missions up." : "."));
                return;
            }

            var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit;
            if (!ImGui.BeginTable("DailiesMissionsUp", 4, flags))
                return;
            foreach (var h in new[] { "Class", "Mission", "Status", "Cosmo / moon / tokens" })
                ImGui.TableSetupColumn(h);
            TitleRow("Missions up");
            ImGui.TableHeadersRow();

            foreach (var (title, rows) in sections)
            {
                if (rows.Count == 0)
                    continue;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextColored(TitleColor, $"{title} ({rows.Count})");
                foreach (var row in rows)
                {
                    ImGui.TableNextRow();
                    foreach (var cell in row)
                    {
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(cell);
                    }
                }
            }
            ImGui.EndTable();
        }

        private static List<(string Title, List<string[]> Rows)> MissionsUp(DailiesPlanner.Plan p)
        {
            var goldOn = p.Perks.Contains(DailiesPerk.Gold);
            string[] Row(uint id)
            {
                var m = CosmicHelper.SheetMissionDict[id];
                var tokens = m.TokenItemId != 0 ? $" / {m.TokenItemAmount}" : "";
                return new[]
                {
                    string.Join("/", m.Jobs.Select(j => ((Job)j).ToString())),
                    MissionLabel(id),
                    CosmicHandler.MissionStatus(id).ToString(),
                    $"{m.CosmoCredit} / {m.LunarCredit}{tokens}",
                };
            }
            bool Known(uint id) => CosmicHelper.SheetMissionDict.ContainsKey(id);

            var crits = p.CriticalsUp.Where(Known).OrderBy(id => id).Select(Row).ToList();
            var provs = !p.Hard.Allowed ? new List<string[]>()
                : p.ProvisionalsUp.Where(Known)
                    .Where(id => p.Hard.Allows(CosmicHelper.SheetMissionDict[id], goldOn,
                        CosmicHandler.MissionStatus(id) == CosmicHelper.Status.Gold))
                    .OrderBy(id => CosmicHelper.SheetMissionDict[id].Jobs.FirstOrDefault()).ThenBy(id => id)
                    .Select(Row).ToList();
            return new() { ("Critical", crits), ("Provisional (allowed)", provs) };
        }

        private static void DrawClassTable(DailiesPlanner.Plan p)
        {
            var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit;
            if (!ImGui.BeginTable("DailiesClasses", 11, flags))
                return;

            foreach (var h in new[] { "Class", "Lv", "Unlocked", "Relic", "Bonus", "Finish here", "Need types", "Bank types", "Research weights", "Candidate", "Pick" })
                ImGui.TableSetupColumn(h);
            TitleRow("Classes: which class goes next");
            ImGui.TableHeadersRow();

            foreach (var c in p.Classes)
            {
                ImGui.TableNextRow();
                foreach (var cell in ClassCells(c))
                {
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(cell);
                }
            }
            ImGui.EndTable();
        }

        private static string[] ClassCells(DailiesPlanner.ClassEval c) => new[]
        {
            c.Abbrev,
            c.Level.ToString(),
            DailiesPlanner.RankName((uint)c.HighestUnlockedRank),
            c.ResearchAvailable ? $"{c.RelicStage} → {(c.NextThreshold == 0 ? "max" : c.NextThreshold.ToString())}" : $"{c.RelicStage} (no data)",
            c.WaitsForMaxBonus ? $"{c.BonusPct}% (DoL waits)" : $"{c.BonusPct}%",
            c.NextThreshold == 0 ? "maxed" : c.CanCompleteHere ? "yes" : "bank only",
            Types(c.NeedTypes),
            Types(c.BankTypes),
            DailiesPlanner.WeightsText(c),
            c.IsCandidate ? (c.IsLeveling ? "leveling" : "yes") : c.Reason,
            c.PickedMission == 0 ? "-" : $"{MissionLabel(c.PickedMission)} ({c.PickedMissionNote})",
        };

        /// <summary>Dailies log on/off and its folder (see DailiesLog).</summary>
        private static void DrawLogSetting()
        {
            var on = C.Dailies_LogToFile;
            if (ImGui.Checkbox("Write Dailies log", ref on))
            {
                C.Dailies_LogToFile = on;
                C.Save();
            }
            ImGuiEx.HelpMarker("Writes what Dailies decided and how it went to a text file per day, for tuning: " +
                "the moon choice when a run starts, this report at every pick, every mission's result and time, and why a run stopped.");
            ImGui.SameLine();
            var cond = C.Perigee_ConditionsLog;
            if (ImGui.Checkbox("Write conditions log", ref cond))
            {
                C.Perigee_ConditionsLog = cond;
                C.Save();
            }
            ImGuiEx.HelpMarker("For tuning the predictions, any mode: a JSON line per event in conditions-YYYY-MM-DD.jsonl (same folder).\n" +
                "Moons entered / left, Red Alert and Mech Ops state changes (with the game's timer), Red Alert starts against the\n" +
                "forecast made just before, weather changes against the forecast, provisional / timed / weather / critical missions\n" +
                "appearing and leaving the boards, every 15 min each moon's Red Alert outlook, Gold Completion picks and hops\n" +
                "(with each moon's scores), and every mission's result. No names: characters are a short anonymous tag.");
            ImGui.SameLine();
            var fish = C.Perigee_FishLog;
            if (ImGui.Checkbox("Log FSH missions", ref fish))
            {
                C.Perigee_FishLog = fish;
                C.Save();
            }
            ImGuiEx.HelpMarker("For tuning fishing presets: a JSON line per event in fishing-YYYY-MM-DD.jsonl (same folder), only during\n" +
                "FSH missions. Mission start / end, every cast (GP, fishing buffs, bait), bite (seconds since the cast), catch (fish,\n" +
                "seconds since the cast and the bite) and every other game log message there (id and numbers only).\n" +
                "No names: characters are a short anonymous tag.");
            if (!on && !cond && !fish)
                return;
            ImGui.SameLine();
            var folder = C.Dailies_LogFolder;
            ImGui.SetNextItemWidth(360);
            if (ImGui.InputText("Folder##dailiesLogFolder", ref folder, 260))
            {
                C.Dailies_LogFolder = folder;
                C.SaveDebounced();
            }
            ImGui.SameLine();
            if (ImGui.Button("Open##dailiesLogFolder"))
            {
                try
                {
                    System.IO.Directory.CreateDirectory(DailiesLog.Folder);
                    GenericHelpers.ShellStart(DailiesLog.Folder);
                }
                catch (Exception ex)
                {
                    _status = $"Couldn't open the log folder: {ex.Message}";
                }
            }
            if (string.IsNullOrWhiteSpace(C.Dailies_LogFolder))
                ImGui.TextDisabled($"Empty folder = {DailiesLog.DefaultFolder}");
        }

        /// <summary>The Copy report text; also written to the Dailies log at every pick.</summary>
        internal static string BuildReport(DailiesPlanner.Plan? plan, DailiesReader.SuccessInfo? successes, MoonChoice.Result? moons)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Perigee Dailies dry run");
            sb.AppendLine($"settings enabled: {SettingsText()}");
            sb.AppendLine(successes == null ? "stellar successes: not read" : $"stellar successes: {successes.Points}/{successes.Target}");
            if (moons is { Moons.Count: > 0 })
                sb.AppendLine($"moon today: {MoonChoice.Summary(moons.Moons[0], moons.Target)}");
            if (plan != null)
            {
                var p = plan;
                sb.AppendLine($"moon: {p.MoonName} cap={p.MoonCap} chain={p.ChainCount?.ToString() ?? "unknown"}");
                foreach (var note in p.Notes)
                    sb.AppendLine($"note: {note}");
                var n = p.Next;
                sb.AppendLine($"next pick: {(n != null ? $"{n.Abbrev} → {MissionLabel(n.PickedMission)} ({n.PickedMissionNote})" : "none")}");
                sb.AppendLine($"leveling: {p.LevelingNote}");
                sb.AppendLine($"class order: {string.Join(" > ", p.Order.Select(c => c.Abbrev))}");
                sb.AppendLine($"done today: {DoneTodayText()}");
                AppendGoldRecord(sb);
                foreach (var e in DailiesDoneTracker.LogToday((ulong)Player.CID))
                    sb.AppendLine($"  {e.EndedUtc.ToLocalTime():HH:mm} | {MissionLabel(e.Id)} | {JobName(e.Job)} | {CosmicMoonRegistry.GetDisplayName(e.Territory)} | {ResultText(e.Result)} | {(e.Pick.Length > 0 ? e.Pick : "not picked by Dailies")}");
                foreach (var (title, rows) in MissionsUp(p))
                {
                    sb.AppendLine($"{title.ToLowerInvariant()} up: {(rows.Count == 0 ? "none" : "")}");
                    foreach (var row in rows)
                        sb.AppendLine("  " + string.Join(" | ", row));
                }
                sb.AppendLine("classes:");
                sb.AppendLine("class | lv | unlocked | relic | bonus | finish here | need | bank | weights | candidate | pick");
                foreach (var c in p.Classes)
                    sb.AppendLine(string.Join(" | ", ClassCells(c)));
                AppendSupply(sb, p);
                sb.AppendLine(p.AtHub ? "mission pools (at the hub: every DoL mission counts as area):" : "mission pools:");
                sb.AppendLine(string.Join(" | ", PoolHeaders).ToLowerInvariant());
                foreach (var row in PoolRows(p))
                    sb.AppendLine(string.Join(" | ", row));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Every mission each class's research weights counted, on every moon (regular A, plus the EX / EX+ and
        /// provisionals the hard-mission opt-in allows), with what it gives, so a weight can be checked against the
        /// missions behind it.
        /// </summary>
        private static void AppendSupply(StringBuilder sb, DailiesPlanner.Plan p)
        {
            sb.AppendLine("research supply (missions counted for the weights, all moons):");
            foreach (var c in p.Classes.Where(c => c.SupplyMissions.Count > 0))
            {
                sb.AppendLine($"  {c.Abbrev}: {DailiesPlanner.WeightsText(c)}");
                foreach (var id in c.SupplyMissions.OrderBy(id => CosmicHelper.SheetMissionDict[id].TerritoryId)
                    .ThenBy(id => CosmicHelper.SheetMissionDict[id].Rank).ThenBy(id => id))
                {
                    var m = CosmicHelper.SheetMissionDict[id];
                    var moon = CosmicMoonRegistry.TryGetMoon(m.TerritoryId, out var info) ? info.DisplayName : m.TerritoryId.ToString();
                    sb.AppendLine($"    {moon} | {MissionLabel(id)} | {DailiesPlanner.GivesText(m)}");
                }
            }
        }

        // ---------- helpers ----------

        /// <summary>"here (map 140y; nodes 551y)": tier, distance to the map circle's edge (decides the tier), and to the
        /// nearest route node / fishing spot.</summary>
        private static string TravelText(DailiesPlanner.PoolEntry e)
        {
            var tier = DailiesPlanner.TierName(e.Tier);
            if (e.Distance == null && e.MapDistance == null)
                return tier;
            var parts = new List<string>();
            if (e.MapDistance != null)
                parts.Add($"map {e.MapDistance:0}y");
            if (e.Distance != null)
                parts.Add($"nodes {e.Distance:0}y");
            return $"{tier} ({string.Join("; ", parts)})";
        }

        private static readonly Vector4 TitleColor = new(0.6f, 0.8f, 1f, 1);

        /// <summary>
        /// A title row across the whole table, in the header background. The text is drawn over the row instead of
        /// placed in a cell, so it doesn't widen the first column.
        /// </summary>
        private static void TitleRow(string title)
        {
            ImGui.TableNextRow();
            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));
            ImGui.TableSetColumnIndex(0);
            var pos = ImGui.GetCursorScreenPos();
            var height = ImGui.GetTextLineHeight();
            ImGui.Dummy(new Vector2(0, height));
            ImGui.PushClipRect(pos, pos + new Vector2(10000, height), false);
            ImGui.GetWindowDrawList().AddText(pos, ImGui.GetColorU32(TitleColor), title);
            ImGui.PopClipRect();
        }

        /// <summary>Width the widest line or table row needs (measured text plus cell padding).</summary>
        private static float ContentWidth()
        {
            var pad = ImGui.GetStyle().CellPadding.X * 2 + ImGui.GetStyle().ItemSpacing.X;
            float Row(IEnumerable<string> cells) => cells.Sum(c => ImGui.CalcTextSize(c).X + pad);
            var widest = ImGui.CalcTextSize($"Settings enabled (edit under Mode Selection → Dailies): {SettingsText()}").X;
            if (_plan != null)
            {
                foreach (var c in _plan.Classes)
                    widest = Math.Max(widest, Row(ClassCells(c)));
                foreach (var r in PoolRows(_plan))
                    widest = Math.Max(widest, Row(r));
                foreach (var (_, rows) in MissionsUp(_plan))
                    foreach (var r in rows)
                        widest = Math.Max(widest, Row(r));
                var n = _plan.Next;
                if (n != null)
                    widest = Math.Max(widest, ImGui.CalcTextSize($"{n.Abbrev} → {MissionLabel(n.PickedMission)} ({n.PickedMissionNote})").X + 40);
            }
            return widest + 20;
        }

        /// <summary>Only what's on, since that's what drives the picks: "Relic > Credit > Gold (this character); hard missions …; DoL on max bonus".</summary>
        private static string SettingsText()
        {
            var parts = new List<string>();
            var perks = DailiesPerks.Current();
            parts.Add((perks.Count == 0 ? "no perks" : string.Join(" > ", perks))
                + (Dailies_Settings.IsPerksOverridden() ? " (this character)" : " (default)"));
            var hard = DailiesHardMissions.Current();
            if (hard.Allowed)
                parts.Add($"hard missions: {hard.Describe()}");
            if (C.Dailies_DoLAtMaxBonus)
                parts.Add("DoL on max bonus");
            return string.Join("; ", parts);
        }

        /// <summary>This character's gold record per mission (GoldRecord), lowest odds first.</summary>
        private static List<(uint Id, global::ICE.ConfigFiles.Config.MissionGoldRecord R)> GoldRows()
            => GoldRecord.For((ulong)Player.CID).Select(kv => (kv.Key, kv.Value))
                .OrderBy(x => GoldRecord.Odds(x.Value) ?? 2).ThenByDescending(x => x.Value.GoldTries).ThenBy(x => x.Key).ToList();

        private static void DrawGoldRecord()
        {
            var rows = GoldRows();
            var tries = rows.Sum(x => x.R.GoldTries);
            var golds = rows.Sum(x => x.R.Golds);
            if (!ImGui.CollapsingHeader($"Gold record (this character): {golds}/{tries} golds on {rows.Count} missions###dailiesGoldRecord"))
                return;
            ImGui.TextDisabled("Recorded from now on, when a mission ends. A gold try = ended at gold, or Perigee went for gold (Dailies pick, Gold Completion). Not used by the planner yet.");
            if (rows.Count == 0)
                return;
            var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.Resizable;
            if (!ImGui.BeginTable("DailiesGoldRecord", 8, flags))
                return;
            foreach (var h in new[] { "Mission", "Class", "Moon", "Golds / tries", "Avg gold", "Ended", "Last", "" })
                ImGui.TableSetupColumn(h);
            ImGui.TableHeadersRow();
            uint forget = 0;
            var i = 0;
            foreach (var row in GoldRecordCells(rows))
            {
                ImGui.TableNextRow();
                foreach (var cell in row)
                {
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(cell);
                }
                ImGui.TableNextColumn();
                if (ImGui.SmallButton($"Forget##goldRecord{rows[i].Id}"))
                    forget = rows[i].Id;
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Remove this character's record for this mission (e.g. a wrong result).");
                i++;
            }
            ImGui.EndTable();
            if (forget != 0 && C.Perigee_GoldRecords.TryGetValue((ulong)Player.CID, out var mine) && mine.Remove(forget))
                C.Save();
        }

        private static IEnumerable<string[]> GoldRecordCells(List<(uint Id, global::ICE.ConfigFiles.Config.MissionGoldRecord R)> rows)
        {
            foreach (var (id, r) in rows)
            {
                CosmicHelper.SheetMissionDict.TryGetValue(id, out var m);
                yield return new[]
                {
                    MissionLabel(id),
                    m == null || m.Jobs.Count == 0 ? "-" : string.Join("/", m.Jobs.Select(j => JobName(j))),
                    m == null ? "-" : CosmicMoonRegistry.GetDisplayName(m.TerritoryId),
                    r.GoldTries == 0 ? "-" : $"{r.Golds}/{r.GoldTries} ({GoldRecord.Odds(r):P0})",
                    r.GoldTimed == 0 ? "-" : $"{r.GoldSeconds / r.GoldTimed:0} s",
                    r.Ends.ToString(),
                    $"{r.LastResult}, {r.LastUtc.ToLocalTime():MM-dd HH:mm}",
                };
            }
        }

        private static void AppendGoldRecord(StringBuilder sb)
        {
            var rows = GoldRows();
            sb.AppendLine($"gold record (this character): {rows.Sum(x => x.R.Golds)}/{rows.Sum(x => x.R.GoldTries)} golds on {rows.Count} missions");
            if (rows.Count > 0)
                sb.AppendLine("  mission | class | moon | golds / tries | avg gold | ended | last");
            foreach (var row in GoldRecordCells(rows))
                sb.AppendLine("  " + string.Join(" | ", row));
        }

        /// <summary>Done today (skipped by the planner): one row per mission, with what Dailies picked it for.</summary>
        private static void DrawDoneTable()
        {
            var cid = (ulong)Player.CID;
            var log = DailiesDoneTracker.LogToday(cid);
            var done = DailiesDoneTracker.DoneToday(cid);
            var older = done.Where(id => log.All(e => e.Id != id)).ToList();
            var active = DailiesDoneTracker.ActiveMission;
            var count = done.Count + (active != 0 && !done.Contains(active) ? 1 : 0);
            if (!ImGui.CollapsingHeader($"Done today (skipped): {count}###dailiesDone", ImGuiTreeNodeFlags.DefaultOpen))
                return;
            if (count == 0)
            {
                ImGui.TextDisabled("Nothing yet since the daily reset.");
                return;
            }

            var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.Resizable;
            if (!ImGui.BeginTable("DailiesDone", 7, flags))
                return;
            ImGui.TableSetupColumn("Ended");
            ImGui.TableSetupColumn("Mission");
            ImGui.TableSetupColumn("Class");
            ImGui.TableSetupColumn("Moon");
            ImGui.TableSetupColumn("Result");
            ImGui.TableSetupColumn("By");
            ImGui.TableSetupColumn("Why", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();

            void Row(string ended, uint id, string job, string moon, string result, string by, string why)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(ended);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(MissionLabel(id));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(job);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(moon);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(result);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(by);
                ImGui.TableNextColumn(); ImGui.TextWrapped(why);
            }

            foreach (var e in log)
                Row(e.EndedUtc.ToLocalTime().ToString("HH:mm"), e.Id, JobName(e.Job), CosmicMoonRegistry.GetDisplayName(e.Territory),
                    ResultText(e.Result), e.Pick.Length > 0 ? "Dailies" : "hand / other mode", e.Pick.Length > 0 ? e.Pick : "-");
            foreach (var id in older)
                Row("-", id, "-", "-", "-", "-", "ended before details were kept");
            if (active != 0 && !done.Contains(active))
                Row("running", active, ((Job)Player.Job).ToString(), CosmicMoonRegistry.GetDisplayName(Player.Territory.RowId), "-", "-", "in progress");
            ImGui.EndTable();
        }

        private static string JobName(uint job) => job == 0 ? "-" : ((Job)job).ToString();

        private static string ResultText(string rank) => rank switch
        {
            "" or "None" => "no rank",
            _ => rank,
        };

        private static string DoneTodayText()
        {
            var done = DailiesDoneTracker.DoneToday((ulong)Player.CID);
            var text = done.Count == 0 ? "none" : string.Join(", ", done.Select(MissionLabel));
            return DailiesDoneTracker.ActiveMission != 0 ? $"{text} (in progress: {MissionLabel(DailiesDoneTracker.ActiveMission)})" : text;
        }

        private static string Types(List<int> types)
            => types.Count == 0 ? "-" : string.Join(",", types.Select(t => CosmicHelper.ExpDictionary.TryGetValue(t, out var n) ? n : t.ToString()));

        private static string MissionLabel(uint id)
        {
            if (id == 0 || !CosmicHelper.SheetMissionDict.TryGetValue(id, out var m))
                return "-";
            return $"[{(m.IsCritical ? "Critical" : DailiesPlanner.RankName(m.Rank))}] {m.Name} ({id})";
        }
    }
}
