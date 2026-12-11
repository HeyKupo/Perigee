using ECommons.GameHelpers;
using ICE.ConfigFiles;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.Dailies;
using System.Collections.Generic;

namespace ICE.Ui.MainUi.ModeSelect_Modes
{
    /// <summary>
    /// Dailies mode settings, shown under the mode list when Dailies is selected: perk priorities, moon priority and
    /// the hard-mission opt-in (per character), and whether DoL relics wait for the max research bonus.
    /// </summary>
    internal static class Dailies_Settings
    {
        public static void Draw()
        {
            DrawPerks();
            DrawHardMissions();
            DrawDoLAtMaxBonus();
        }

        /// <summary>This character's override entry, created on first change (same store as Character Settings).</summary>
        private static Config.CharacterOverride OverrideFor(ulong cid)
        {
            if (!C.CharacterOverrides.TryGetValue(cid, out var ov))
                C.CharacterOverrides[cid] = ov = new Config.CharacterOverride();
            return ov;
        }

        internal static bool IsPerksOverridden()
            => C.CharacterOverrides.TryGetValue((ulong)Player.CID, out var ov) && ov.Dailies_Perks != null;

        /// <summary>Per-character perk priorities: reorder with the arrows, tick to enable.</summary>
        private static void DrawPerks()
        {
            var cid = (ulong)Player.CID;
            if (cid == 0)
                return;

            var entries = DailiesPerks.Parse(Char_Info.Dailies_Perks);
            var changed = false;
            ImGui.Text($"Perk priorities (this character{(IsPerksOverridden() ? "" : ", using default")}): top decides, lower ones break ties");
            for (var i = 0; i < entries.Count; i++)
            {
                ImGui.PushID($"perk{i}");
                var e = entries[i];
                var enabled = e.Enabled;
                if (ImGui.ArrowButton("up", ImGuiDir.Up) && i > 0)
                {
                    (entries[i - 1], entries[i]) = (entries[i], entries[i - 1]);
                    changed = true;
                }
                ImGui.SameLine();
                if (ImGui.ArrowButton("down", ImGuiDir.Down) && i < entries.Count - 1)
                {
                    (entries[i + 1], entries[i]) = (entries[i], entries[i + 1]);
                    changed = true;
                }
                ImGui.SameLine();
                if (ImGui.Checkbox($"{i + 1}. {e.Perk}", ref enabled))
                {
                    entries[i] = e with { Enabled = enabled };
                    changed = true;
                }
                ImGui.SameLine();
                ImGui.TextDisabled(PerkHelp(e.Perk));
                ImGui.PopID();
            }
            if (IsPerksOverridden())
            {
                if (ImGui.SmallButton("Reset to default"))
                {
                    C.CharacterOverrides[cid].Dailies_Perks = null;
                    C.Save();
                }
            }

            if (changed)
            {
                var ov = OverrideFor(cid);
                ov.Dailies_Perks = DailiesPerks.Format(entries);
                C.Save();
            }
        }

        internal static bool IsMoonPriorityOverridden()
            => C.CharacterOverrides.TryGetValue((ulong)Player.CID, out var ov) && ov.Dailies_MoonPriority != null;

        /// <summary>
        /// Per-character moon priority for "Moon today", in every mode: among moons about equally good for what the mode
        /// is going for, the higher one wins. Never overrides that (a moon that's the only one with needed research still wins).
        /// Each row also shows what the character wants from that moon (MoonWants): read-only, and editable checkboxes
        /// while the mouse is over the row. Drawn under the mode list (inside the Mode Selection popup), not just for Dailies.
        /// </summary>
        internal static void DrawMoonPriority()
        {
            var cid = (ulong)Player.CID;
            if (cid == 0)
                return;

            var order = MoonChoice.Current();
            var wants = MoonWants.Current();
            var changed = false;
            ImGui.Text($"Moon priority (this character{(IsMoonPriorityOverridden() ? "" : ", using default")}): breaks ties between moons about equally good for this mode's goal");
            ImGuiEx.HelpMarker(
                "Hover a moon to choose what you want from it:\n" +
                "- Credit / Tokens / Dronebits: you want this moon's currency. Among moons the mode's goal can't separate, a moon " +
                "with a want beats one without; when your Dailies perks include Credit, Tokens or Dronebits, the moons with " +
                "that want ticked win that perk.\n" +
                "- Exclude: only use this moon when necessary — when gold completion is part of the goal and it still has " +
                "ungolded missions, or when it's the only moon with research a class still needs (e.g. type VII). " +
                "Turns its Credit / Tokens / Dronebits off (they come back when you untick it).");

            var nameWidth = ImGui.GetFontSize() * 13;
            uint hoveredNow = 0;
            for (var i = 0; i < order.Count; i++)
            {
                var id = order[i];
                ImGui.PushID($"moon{i}");
                var rowStart = ImGui.GetCursorScreenPos();
                var rowWidth = ImGui.GetContentRegionAvail().X;
                var localX = ImGui.GetCursorPosX();
                if (ImGui.ArrowButton("up", ImGuiDir.Up) && i > 0)
                {
                    (order[i - 1], order[i]) = (order[i], order[i - 1]);
                    changed = true;
                }
                ImGui.SameLine();
                if (ImGui.ArrowButton("down", ImGuiDir.Down) && i < order.Count - 1)
                {
                    (order[i + 1], order[i]) = (order[i], order[i + 1]);
                    changed = true;
                }
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"{i + 1}. {CosmicMoonRegistry.GetDisplayName(id)}");
                ImGui.SameLine(localX + nameWidth);
                if (DrawWants(id, wants, _hoveredMoon == id, localX + nameWidth))
                {
                    var ov = OverrideFor(cid);
                    ov.Dailies_MoonWants = MoonWants.Format(wants);
                    C.Save();
                }
                var rowEnd = new Vector2(rowStart.X + rowWidth, ImGui.GetItemRectMax().Y);
                if (ImGui.IsMouseHoveringRect(rowStart, rowEnd))
                    hoveredNow = id;
                ImGui.PopID();
            }
            _hoveredMoon = hoveredNow; // checkboxes show from the next frame on, for the row under the mouse

            if (IsMoonPriorityOverridden())
            {
                if (ImGui.SmallButton("Reset to default##moons"))
                {
                    C.CharacterOverrides[cid].Dailies_MoonPriority = null;
                    C.Save();
                }
            }

            if (changed)
            {
                var ov = OverrideFor(cid);
                ov.Dailies_MoonPriority = MoonChoice.Format(order);
                C.Save();
            }
        }

        private static uint _hoveredMoon;

        /// <summary>The slots on a moon's row, left to right; each always sits at the same place, so rows line up.</summary>
        private static readonly MoonWant[] WantSlots =
            { MoonWant.OnlyWhenNecessary, MoonWant.Credit, MoonWant.Tokens, MoonWant.Dronebits };

        private static string SlotLabel(MoonWant w) => w == MoonWant.OnlyWhenNecessary ? "Exclude" : w.ToString();

        /// <summary>
        /// One moon's wants on its priority row, in fixed slots: Exclude, Credit, Tokens, Dronebits (the last two only on
        /// moons that have them). Checkboxes while hovered (Exclude greys the currencies out and keeps their ticks), else
        /// the ticked ones as text in the same slots. Returns true when <paramref name="wants"/> was changed.
        /// </summary>
        private static bool DrawWants(uint moon, Dictionary<uint, MoonWant> wants, bool editable, float startX)
        {
            var current = wants.TryGetValue(moon, out var cw) ? cw : MoonWant.None;
            var offered = MoonWants.Offered(moon) | MoonWant.OnlyWhenNecessary;
            var excluded = current.HasFlag(MoonWant.OnlyWhenNecessary);
            var slotWidth = ImGui.GetFontSize() * 6.5f;

            if (!editable)
            {
                var shown = false;
                for (var s = 0; s < WantSlots.Length; s++)
                {
                    var w = WantSlots[s];
                    // Excluded: only "Excluded" (the currencies are off while it's on).
                    if (!current.HasFlag(w) || (excluded && w != MoonWant.OnlyWhenNecessary))
                        continue;
                    if (shown || s > 0)
                        ImGui.SameLine(startX + s * slotWidth);
                    ImGui.TextUnformatted(w == MoonWant.OnlyWhenNecessary ? "Excluded" : w.ToString());
                    shown = true;
                }
                if (!shown)
                    ImGui.TextDisabled("-");
                return false;
            }

            var updated = current;
            for (var s = 0; s < WantSlots.Length; s++)
            {
                var w = WantSlots[s];
                if (!offered.HasFlag(w))
                    continue;
                if (s > 0)
                    ImGui.SameLine(startX + s * slotWidth);
                var disabled = excluded && w != MoonWant.OnlyWhenNecessary;
                if (disabled)
                    ImGui.BeginDisabled();
                var on = current.HasFlag(w);
                if (ImGui.Checkbox(SlotLabel(w), ref on))
                    updated = on ? updated | w : updated & ~w;
                if (disabled)
                    ImGui.EndDisabled();
                if (w == MoonWant.OnlyWhenNecessary && ImGui.IsItemHovered())
                    ImGui.SetTooltip("Only when necessary: gold completion with ungolded missions here,\nor the only moon with research a class still needs.");
            }

            if (updated == current)
                return false;
            if (updated == MoonWant.None)
                wants.Remove(moon);
            else
                wants[moon] = updated;
            return true;
        }

        /// <summary>Per-character opt-in for provisional / EX / EX+ missions; sub-options only when allowed.</summary>
        private static void DrawHardMissions()
        {
            var cid = (ulong)Player.CID;
            if (cid == 0)
                return;
            var h = DailiesHardMissions.Current();
            var changed = false;

            changed |= ImGui.Checkbox("Allow provisional / EX / EX+ missions (this character)", ref h.Allowed);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Only if you know this character can gold them (gear, melds, soul crystal, food/tincture).\nA miss costs an extra mission; a failed mission is skipped for the rest of the run.\nProvisional missions are the only source of Exploration Tokens.");
            if (h.Allowed)
            {
                ImGui.Indent();
                changed |= ImGui.Checkbox("A-rank provisionals (DoH)", ref h.ProvisionalA);
                var wasDoL = h.DoL;
                changed |= ImGui.Checkbox("DoL provisionals and EX / EX+ on these classes:", ref h.DoL);
                if (h.DoL && !wasDoL && h.DoLJobs.Count == 0)
                    h.DoLJobs.UnionWith(DailiesHardMissions.DoLJobsAll);
                if (h.DoL)
                {
                    foreach (var job in DailiesHardMissions.DoLJobsAll)
                    {
                        ImGui.SameLine();
                        var on = h.DoLJobs.Contains(job);
                        if (ImGui.Checkbox($"{(Job)job}##dol", ref on))
                        {
                            if (on) h.DoLJobs.Add(job); else h.DoLJobs.Remove(job);
                            changed = true;
                        }
                    }
                }
                changed |= ImGui.Checkbox("DoH EX (provisional or not)", ref h.DoHEx);
                changed |= ImGui.Checkbox("DoH EX+ on these classes:", ref h.DoHExPlus);
                if (h.DoHExPlus)
                {
                    foreach (var job in DailiesHardMissions.DoHJobs)
                    {
                        ImGui.SameLine();
                        var on = h.ExPlusJobs.Contains(job);
                        if (ImGui.Checkbox($"{(Job)job}##explus", ref on))
                        {
                            if (on) h.ExPlusJobs.Add(job); else h.ExPlusJobs.Remove(job);
                            changed = true;
                        }
                    }
                }
                // Only meaningful when gold completion is a goal, so only shown with the Gold perk enabled.
                if (DailiesPerks.Current().Contains(DailiesPerk.Gold))
                {
                    ImGui.Text("Skip if golded:");
                    if (ImGui.IsItemHovered())
                    {
                        // Name the character's other enabled perks, the reasons a golded mission would otherwise be repeated.
                        var others = DailiesPerks.Current()
                            .Where(x => x != DailiesPerk.Gold).Select(x => x.ToString().ToLowerInvariant()).ToList();
                        var why = others.Count == 0 ? "" : $" for {string.Join(", ", others)}";
                        ImGui.SetTooltip($"Ticked classes: their provisional / EX / EX+ missions are offered only while ungolded,\nnot repeated{why} once golded.");
                    }
                    foreach (var job in DailiesHardMissions.DoHJobs.Concat(DailiesHardMissions.DoLJobsAll))
                    {
                        ImGui.SameLine();
                        var on = h.GoldOnlyJobs.Contains(job);
                        if (ImGui.Checkbox($"{(Job)job}##goldonly", ref on))
                        {
                            if (on) h.GoldOnlyJobs.Add(job); else h.GoldOnlyJobs.Remove(job);
                            changed = true;
                        }
                    }
                }
                ImGui.Unindent();
            }

            if (changed)
            {
                var ov = OverrideFor(cid);
                ov.Dailies_HardMissions = h.Format();
                C.Save();
            }
        }

        private static string PerkHelp(DailiesPerk perk) => perk switch
        {
            DailiesPerk.Relic => "class by relic bonus, mission by research value (scarcer types weigh more)",
            DailiesPerk.Gold => "ungolded first, crits that are up; above Credit/Dronebits: also ungolded D-B and dual-class",
            DailiesPerk.Credit => "keep the chain, then most Cosmocredit / moon credit",
            DailiesPerk.Tokens => DailiesHardMissions.Current().Allowed
                ? "most Exploration Tokens (from provisional missions)"
                : "most Exploration Tokens — needs provisional missions allowed below",
            DailiesPerk.Leveling => "classes below 100, most XP first; above Credit/Dronebits: may break the chain, else only at 0 golds",
            DailiesPerk.Dronebits => "keep the chain (bits need 1+ golds), then most Dronebits; ignored at the cap",
            _ => "",
        };

        private static void DrawDoLAtMaxBonus()
        {
            var atMaxBonus = C.Dailies_DoLAtMaxBonus;
            if (ImGui.Checkbox("Level DoL relics on max research bonus (150%)", ref atMaxBonus))
            {
                C.Dailies_DoLAtMaxBonus = atMaxBonus;
                C.Save();
            }
        }
    }
}
