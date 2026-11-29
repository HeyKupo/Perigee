using Dalamud.Interface.Utility.Raii;
using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.Dailies;
using System.Collections.Generic;
using System.Text;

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

        public static void Draw()
        {
            using var scroll = ImRaii.Child("##moonChoice", new Vector2(0, 0), false, ImGuiWindowFlags.HorizontalScrollbar);
            if (!scroll.Success)
                return;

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
                ImGui.SetClipboardText(BuildReport());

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

        private static string BuildReport()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Perigee Moon choice");
            if (_result == null)
                return sb.AppendLine("no result").ToString();
            var r = _result;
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
