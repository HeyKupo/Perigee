using Dalamud.Interface.Utility.Raii;
using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.Dailies;
using System.Collections.Generic;
using System.Text;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace ICE.Ui.Debug_Tabs.Debug_Ui
{
    /// <summary>
    /// Moon choice: which moon pays off most for a mode's goal (MoonChoice), with the reasoning — the goal it judged,
    /// every moon's score and the classes / missions behind it. Defaults to the selected mode; any mode can be previewed.
    /// Read-only.
    /// </summary>
    internal class Ui_MoonChoice
    {
        private static ModeSelect? _mode;               // null = follow the selected mode
        private static MoonChoice.Result? _result;
        private static ModeSelect _resultMode;
        private static bool _autoRefresh = true;
        private static DateTime _lastRefresh = DateTime.MinValue;
        private const double RefreshSeconds = 15;       // four full plans: not every frame
        private static string _status = "";

        private static readonly Vector4 TitleColor = new(0.6f, 0.8f, 1f, 1);

        private static string _travelCapture = "";

        /// <summary>
        /// Data for moon travel: nearby NPCs (id, position) and any open travel menu's entries. Used to build the
        /// Cruisingway / Drivingway steps; run it at each moon's hub and at Bestways Burrow with the menu open.
        /// </summary>
        private static void DrawTravelCapture()
        {
            if (!ImGui.CollapsingHeader("Travel capture (data for moon travel)"))
                return;
            ImGui.TextWrapped("Stand next to Cruisingway (or Drivingway), talk to it until its destination menu is open, then press Capture and Copy.");
            if (ImGui.Button("Capture##travel"))
                _travelCapture = CaptureTravel();
            ImGui.SameLine();
            if (ImGui.Button("Copy##travel"))
                ImGui.SetClipboardText(_travelCapture);
            if (_travelCapture.Length > 0)
                ImGui.TextUnformatted(_travelCapture);
            DrawCallbackLog();
            ImGui.Separator();
        }

        /// <summary>Window callbacks (FireCallback) as they fire: how the moon list selects a moon, an instance and blasts off.</summary>
        private static void DrawCallbackLog()
        {
            ImGui.Spacing();
            var on = CallbackLogger.Enabled;
            if (ImGui.Checkbox("Log window callbacks##travel", ref on))
                CallbackLogger.SetEnabled(on);
            ImGui.SameLine();
            if (ImGui.Button("Copy log##travel"))
                ImGui.SetClipboardText(string.Join("\n", CallbackLogger.Snapshot()));
            ImGui.SameLine();
            if (ImGui.Button("Clear log##travel"))
                CallbackLogger.Clear();
            ImGui.TextWrapped("Turn it on, open the moon list, click a different moon, change the instance, then Blast Off. Turn it off afterwards.");
            foreach (var line in CallbackLogger.Snapshot())
                ImGui.TextUnformatted(line);
        }

        private static string CaptureTravel()
        {
            var sb = new StringBuilder();
            var territory = Player.Territory.RowId;
            sb.AppendLine($"Territory {territory} ({CosmicMoonRegistry.GetDisplayName(territory)}), you at {Player.Position.X:F2}, {Player.Position.Y:F2}, {Player.Position.Z:F2}");
            foreach (var o in Svc.Objects.Where(o => o.ObjectKind == ObjectKind.EventNpc && Player.DistanceTo(o.Position) < 40)
                         .OrderBy(o => Player.DistanceTo(o.Position)))
                sb.AppendLine($"NPC {o.Name.TextValue} [{o.BaseId}] at {o.Position.X:F2}, {o.Position.Y:F2}, {o.Position.Z:F2} ({Player.DistanceTo(o.Position):F1}y)");
            if (GenericHelpers.TryGetAddonMaster<SelectString>("SelectString", out var ss) && ss.IsAddonReady)
            {
                sb.AppendLine("SelectString:");
                for (var i = 0; i < ss.Entries.Length; i++)
                    sb.AppendLine($"  {i}: {ss.Entries[i].Text}");
            }
            if (GenericHelpers.TryGetAddonMaster<SelectIconString>("SelectIconString", out var si) && si.IsAddonReady)
            {
                sb.AppendLine("SelectIconString:");
                for (var i = 0; i < si.Entries.Length; i++)
                    sb.AppendLine($"  {i}: {si.Entries[i].Text}");
            }
            if (GenericHelpers.TryGetAddonMaster<SelectYesno>("SelectYesno", out var yn) && yn.IsAddonReady)
                sb.AppendLine("SelectYesno is open (a confirm prompt)");
            CaptureOpenAddons(sb);
            return sb.ToString();
        }

        /// <summary>Every visible game window that isn't HUD: its name, values and texts (the moon list isn't a SelectString).</summary>
        private static unsafe void CaptureOpenAddons(StringBuilder sb)
        {
            string[] skip = ["NamePlate", "ChatLog", "ChatLogPanel_0", "ChatLogPanel_1", "ChatLogPanel_2", "ChatLogPanel_3",
                             "SelectString", "SelectIconString", "Talk", "ScreenFrameSystem", "ScreenInfoFront", "ScreenInfoBack"];
            var units = &RaptureAtkUnitManager.Instance()->AtkUnitManager.AllLoadedUnitsList;
            for (var i = 0; i < units->Count; i++)
            {
                var unit = units->Entries[i].Value;
                if (unit == null || !unit->IsVisible)
                    continue;
                var name = unit->NameString;
                if (string.IsNullOrEmpty(name) || name.StartsWith('_') || skip.Contains(name))
                    continue;
                sb.AppendLine($"Addon {name} ({unit->AtkValuesCount} values)");
                for (var v = 0; v < unit->AtkValuesCount && v < 80; v++)
                {
                    var text = AtkValueText(unit->AtkValues[v]);
                    if (!string.IsNullOrEmpty(text))
                        sb.AppendLine($"  value[{v}] = {text}");
                }
                var texts = new List<string>();
                CollectTexts(&unit->UldManager, texts, 0);
                foreach (var tx in texts.Take(60))
                    sb.AppendLine($"  text: {tx}");
            }
        }

        private static unsafe void CollectTexts(AtkUldManager* uld, List<string> texts, int depth)
        {
            if (uld == null || depth > 4)
                return;
            for (var n = 0; n < uld->NodeListCount; n++)
            {
                var node = uld->NodeList[n];
                if (node == null)
                    continue;
                if (node->Type == NodeType.Text)
                {
                    var text = ((AtkTextNode*)node)->NodeText.ToString();
                    if (!string.IsNullOrWhiteSpace(text) && !texts.Contains(text))
                        texts.Add(text);
                }
                else if ((int)node->Type >= 1000)
                {
                    var component = ((AtkComponentNode*)node)->Component;
                    if (component != null)
                        CollectTexts(&component->UldManager, texts, depth + 1);
                }
            }
        }

        private static string AtkValueText(AtkValue v)
        {
            try
            {
                var type = (int)v.Type & 0x1F;
                if (type == (int)AtkValueType.String)
                    return v.String.AsReadOnlySeStringSpan().ToString();
                if (type == (int)AtkValueType.Int)
                    return $"int {v.Int}";
                if (type == (int)AtkValueType.UInt)
                    return $"uint {v.UInt}";
                if (type == (int)AtkValueType.Bool)
                    return $"bool {v.Byte != 0}";
                return "";
            }
            catch (Exception ex)
            {
                return $"<error: {ex.Message}>";
            }
        }

        public static void Draw()
        {
            using var scroll = ImRaii.Child("##moonChoice", new Vector2(0, 0), false, ImGuiWindowFlags.HorizontalScrollbar);
            if (!scroll.Success)
                return;

            DrawTravelCapture();

            var selected = C.SelectedMode;
            var mode = _mode ?? (MoonChoice.Modes.Contains(selected) ? selected : ModeSelect.DailiesMode);
            ImGui.SetNextItemWidth(200);
            if (ImGui.BeginCombo("Mode", MoonChoice.ModeName(mode) + (_mode == null ? " (selected)" : "")))
            {
                if (ImGui.Selectable($"Follow the selected mode ({MoonChoice.ModeName(selected)})", _mode == null))
                    _mode = null;
                foreach (var m in MoonChoice.Modes)
                    if (ImGui.Selectable(MoonChoice.ModeName(m), _mode == m))
                        _mode = m;
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            var canRead = Player.Available && PlayerHelper.IsInCosmicZone() && DailiesMissionState.ResearchReady();
            if (ImGui.Button("Refresh") && canRead)
                Refresh(mode);
            ImGui.SameLine();
            ImGui.Checkbox($"Auto ({RefreshSeconds:0}s)", ref _autoRefresh);
            ImGui.SameLine();
            if (ImGui.Button("Copy report"))
                ImGui.SetClipboardText(BuildReport(_result));

            if (!canRead)
                ImGui.TextDisabled("Not on a Cosmic Exploration moon (or research not loaded yet): refresh paused.");
            else if (_result == null || _resultMode != mode || (_autoRefresh && (DateTime.Now - _lastRefresh).TotalSeconds >= RefreshSeconds))
                Refresh(mode);
            if (!string.IsNullOrEmpty(_status))
                ImGui.TextColored(new Vector4(1, 0.6f, 0.3f, 1), _status);
            if (!MoonChoice.Modes.Contains(selected) && _mode == null)
                ImGui.TextDisabled($"{MoonChoice.ModeName(selected)}: you choose the missions, so there's no recommendation; showing Dailies.");

            if (_result == null || _resultMode != mode)
                return;

            ImGui.Separator();
            var r = _result;
            ImGui.Text($"{MoonChoice.ModeName(r.Target.Mode)}: {r.Target.Description}");
            ImGui.TextDisabled($"Moon priority: {string.Join(" > ", MoonChoice.Current().Select(CosmicMoonRegistry.GetDisplayName))} (breaks ties between moons about equally good for the goal)");
            if (r.Moons.Count == 0)
                return;
            var best = r.Moons[0];
            ImGui.TextColored(TitleColor, $"Moon today: {MoonChoice.Summary(best, r.Target)}{(best.Here ? " (you're here)" : "")}");
            if ((!best.Here || MoonTravel.Busy) && MoonTravel.ShowButtons)
            {
                ImGui.SameLine();
                MoonTravel.DrawGoButton(best.Territory, best.Name, "moonchoice");
            }
            ImGui.Spacing();

            var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit;
            if (!ImGui.BeginTable("MoonChoice", Headers.Length, flags))
                return;
            foreach (var h in Headers)
                ImGui.TableSetupColumn(h);
            ImGui.TableHeadersRow();
            foreach (var row in Rows(r))
            {
                ImGui.TableNextRow();
                foreach (var cell in row)
                {
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(cell);
                }
            }
            ImGui.EndTable();
            ImGui.TextDisabled("Every eligible mission on each moon counts (boards and what's up can't be seen from elsewhere); this moon is judged the same way.");
        }

        private static void Refresh(ModeSelect mode)
        {
            _lastRefresh = DateTime.Now;
            _status = "";
            try
            {
                _result = MoonChoice.Build(mode);
                _resultMode = mode;
                if (_result == null)
                    _status = "Research not loaded yet, or this mode has nothing to judge.";
                // The Dailies tab's plan reuses the planner's per-plan state; it rebuilds on its own next refresh.
            }
            catch (Exception ex)
            {
                _status = $"Refresh failed: {ex.Message}";
                IceLogging.Error($"[Moon choice] {ex}");
            }
        }

        private static readonly string[] Headers = { "#", "Moon", "Priority", "Why", "Scores (by perk)", "Classes (best missions: id = score)", "Note" };

        private static List<string[]> Rows(MoonChoice.Result r)
        {
            var rows = new List<string[]>();
            for (var i = 0; i < r.Moons.Count; i++)
            {
                var m = r.Moons[i];
                rows.Add(new[]
                {
                    (i + 1).ToString(),
                    m.Name + (m.Here ? " (here)" : ""),
                    (m.Priority + 1).ToString(),
                    MoonChoice.Summary(m, r.Target),
                    string.Join("  ", m.Scores.Select(kv => $"{kv.Key} {kv.Value:0}")),
                    m.Parts.Count == 0 ? "-" : string.Join("; ", m.Parts.Select(p =>
                        $"{p.Class.Abbrev} {p.Score:0} ({string.Join(", ", p.Top.Select(t => $"{t.Id} = {t.Measure:0}"))})")),
                    m.Note,
                });
            }
            return rows;
        }

        /// <summary>The Copy report text; also written to the Dailies log when a run starts.</summary>
        internal static string BuildReport(MoonChoice.Result? result)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Perigee Moon choice");
            if (result == null)
                return sb.AppendLine("no result").ToString();
            var r = result;
            sb.AppendLine($"mode: {MoonChoice.ModeName(r.Target.Mode)} — {r.Target.Description}");
            sb.AppendLine($"moon priority: {string.Join(" > ", MoonChoice.Current().Select(CosmicMoonRegistry.GetDisplayName))}");
            if (r.Moons.Count > 0)
                sb.AppendLine($"moon today: {MoonChoice.Summary(r.Moons[0], r.Target)}");
            sb.AppendLine(string.Join(" | ", Headers).ToLowerInvariant());
            foreach (var row in Rows(r))
                sb.AppendLine(string.Join(" | ", row));
            return sb.ToString();
        }
    }
}
