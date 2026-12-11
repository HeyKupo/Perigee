using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Utility.Raii;
using ECommons.Automation.NeoTaskManager;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Component.GUI;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.Dailies;
using System.Collections.Generic;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace ICE.Utilities
{
    /// <summary>
    /// Moon-to-moon travel: walk to this moon's Cruisingway, pick "Travel to another cosmic exploration area." (option 0),
    /// then fire the moon list's Blast Off (WKSPlanetSelect callback 11, moon index, instance) and say Yes to
    /// "Travel to the selected destination?". Clicking a moon or the instance in the list fires nothing; Blast Off
    /// carries both. Moon index = left-to-right order in the list = ExpeditionTabIndex (Sinus 0 … Auxesia 3).
    /// Moons have a single instance now (new moons start with several), so the instance is always 1.
    /// Used by the "Go to" buttons and, once per run, at Start (go to Moon today first).
    /// </summary>
    internal static unsafe class MoonTravel
    {
        private const string Tag = "[Moon travel]";
        private const string ChatTag = "[Perigee]";
        private const string PlanetSelect = "WKSPlanetSelect";
        private const int BlastOffCallback = 11;
        private const uint Instance = 1;
        private const float TalkDistance = 4f;

        /// <summary>Cruisingway on each moon (Sinus: the upper level; the lower-level Drivingway only goes to Bestways).</summary>
        private static readonly Dictionary<uint, (uint Id, Vector3 Pos)> Cruisingway = new()
        {
            [1237] = (1052624, new(-42.01f, 11.87f, -95.75f)),
            [1291] = (1052625, new(277.33f, 52.03f, -377.46f)),
            [1310] = (1052644, new(-204.43f, 0.50f, 66.48f)),
            [1319] = (1056818, new(366.11f, 204.14f, 395.62f)),
        };

        private static uint _target;
        private static DateTime _busyUntil = DateTime.MinValue;
        private static bool _atStartDone;

        /// <summary>
        /// A trip is under way. A run must not be stopped while this is true (the loading screen has no player and
        /// briefly no moon). Times out on its own so a stuck trip can't hold that off forever.
        /// </summary>
        public static bool Busy => _target != 0 && DateTime.Now < _busyUntil && P.TaskManager.IsBusy;

        /// <summary>On Start: allows the one trip at Start again.</summary>
        public static void ResetRun()
        {
            _atStartDone = false;
            _target = 0;
        }

        /// <summary>
        /// Perigee was stopped: forget a trip in progress (its tasks were aborted). Without this, a Start within a few
        /// minutes saw a stale trip, skipped "go to Moon today" as "already travelling" and started a mission here.
        /// </summary>
        public static void Cancel() => _target = 0;

        public static bool CanTravel(uint target, out string why)
        {
            why = "";
            var here = Player.Available ? Player.Territory.RowId : 0;
            if (!Player.Available || !PlayerHelper.IsInCosmicZone())
                why = "not on a moon";
            else if (here == target)
                why = "you're already there";
            else if (!CosmicMoonRegistry.TryGetMoon(target, out _))
                why = "unknown moon";
            else if (!Cruisingway.ContainsKey(here))
                why = "no Cruisingway known on this moon";
            else if (CosmicHelper.CurrentLunarMission != 0)
                why = "a mission is active";
            else if (Busy)
                why = "already travelling";
            else if (!P.Navmesh.Installed)
                why = "vnavmesh isn't installed";
            return why.Length == 0;
        }

        /// <summary>The "Go to" button: travel now, outside a run.</summary>
        public static void Go(uint target)
        {
            if (SchedulerMain.State != IceState.Idle)
            {
                IceLogging.ChatError("Stop Perigee first to travel by hand.", ChatTag);
                return;
            }
            if (!CanTravel(target, out var why))
            {
                IceLogging.ChatError($"Can't travel to {CosmicMoonRegistry.GetDisplayName(target)}: {why}.", ChatTag);
                return;
            }
            Enqueue(target);
        }

        /// <summary>Gold Completion hopping (GoldHop): travel during a run. False with the reason when it can't.</summary>
        public static bool TryHop(uint target, out string why)
        {
            if (!CanTravel(target, out why))
                return false;
            Enqueue(target);
            return true;
        }

        public static void Stop()
        {
            if (_target == 0)
                return;
            IceLogging.Info("Travel stopped", Tag);
            _target = 0;
            P.TaskManager.Abort();
            if (P.Navmesh.Installed && P.Navmesh.IsRunning())
                P.Navmesh.Stop();
        }

        /// <summary>The run started in the middle of a mission: "travel at start" is for a run's start, not for after
        /// that mission (it could leave right after a gold that brought up a wanted sequential here).</summary>
        public static void SkipAtStart() => _atStartDone = true;

        /// <summary>
        /// At Start, once per run: if Moon today for the mode isn't this moon, go there first. True when a trip was queued
        /// (the run stays in Start and checks its state again on arrival).
        /// </summary>
        public static bool TryEnqueueAtStart(ModeSelect mode)
        {
            if (_atStartDone || !C.MoonTravel_AtStart)
                return false;
            _atStartDone = true;
            if (!MoonChoice.Modes.Contains(mode))
                return false;
            // Gold Completion: something it would take is on this moon's board → stay (the pick decides, then hops).
            if (mode == ModeSelect.MissionGoldMode && GoldPool.Active && DailiesMissionState.TryRead(out var boards))
            {
                var cid = (ulong)Player.CID;
                var crystals = GoldPool.Crystals();
                var up = boards.Values.SelectMany(jm => jm.Basic.Concat(jm.Provisional).Concat(jm.Sequential).Concat(jm.Critical));
                if (up.Any(id => CosmicHelper.SheetMissionDict.TryGetValue(id, out var m) && GoldPool.WantsOrSpawns(cid, id, m, crystals)))
                {
                    IceLogging.Info("Something to gold on this board: staying instead of going to Moon today", Tag);
                    return false;
                }
            }

            MoonChoice.Result? result;
            try
            {
                result = MoonChoice.Build(mode);
            }
            catch (Exception e)
            {
                IceLogging.Error($"Moon today failed, staying here: {e.Message}", Tag);
                return false;
            }
            if (result is not { Moons.Count: > 0 })
            {
                IceLogging.Info("Moon today isn't known yet (research not loaded), staying here", Tag);
                return false;
            }

            var best = result.Moons[0];
            if (best.Here)
            {
                IceLogging.Info($"Moon today is {best.Name}, and we're here", Tag);
                return false;
            }
            if (!CanTravel(best.Territory, out var why))
            {
                IceLogging.Info($"Moon today is {best.Name}, but not travelling: {why}", Tag);
                return false;
            }
            IceLogging.ChatInfo($"Moon today is {best.Name}: travelling there first.", ChatTag);
            Enqueue(best.Territory);
            return true;
        }

        private static void Enqueue(uint target)
        {
            var from = Player.Territory.RowId;
            var npc = Cruisingway[from];
            _target = target;
            _busyUntil = DateTime.Now.AddMinutes(4);
            var step = new TaskManagerConfiguration(timeLimitMS: 120_000, abortOnTimeout: true);

            P.TaskManager.EnqueueMulti
            (
                new(() => Begin(from, target), "Moon travel: start"),
                new(() => RouteTo(npc.Pos), "Moon travel: route to Cruisingway"),
                new(() => Task_NavmeshMove.Task_NavTo(npc.Pos, distance: TalkDistance, npcLoc: npc.Pos), "Moon travel: walk to Cruisingway", step),
                new(() => TalkTo(npc.Id), "Moon travel: talk to Cruisingway", step),
                new(() => PickTravel(), "Moon travel: travel to another area", step),
                new(() => BlastOff(target), "Moon travel: blast off", step),
                new(() => Confirm(target), "Moon travel: confirm", step),
                new(() => Arrived(target), "Moon travel: arriving", step)
            );
        }

        // Perigee: small random pauses at the Cruisingway, as a player takes: before talking once there, before
        // blasting off (longer the further the target is in the moon list — Sinus, Phaenna, Oizys, Auxesia — as a
        // player clicks across and waits for it to scroll), and before answering the confirm.
        private static DateTime _waitUntil = DateTime.MinValue;
        private static string _waitFor = "";

        /// <summary>False until a random pause for this step has passed (set the first time it's asked).</summary>
        private static bool Paused(string step, double minSeconds, double maxSeconds)
        {
            if (_waitFor != step)
            {
                _waitFor = step;
                _waitUntil = DateTime.Now.AddSeconds(minSeconds + Random.Shared.NextDouble() * (maxSeconds - minSeconds));
            }
            return DateTime.Now < _waitUntil;
        }

        private static bool? Begin(uint from, uint target)
        {
            _waitFor = "";
            IceLogging.Info($"Travelling {CosmicMoonRegistry.GetDisplayName(from)} → {CosmicMoonRegistry.GetDisplayName(target)}", Tag);
            return true;
        }

        /// <summary>From afar, let the navmesh task pick the best way (stellar return, aethernet, direct); it inserts its steps next.</summary>
        private static bool? RouteTo(Vector3 pos)
        {
            if (Player.DistanceTo(pos) > 20)
                Task_NavmeshMove.Enqueue_NavmeshTask(pos, true, TalkDistance);
            return true;
        }

        private static bool? TalkTo(uint npcId)
        {
            if (Ready("SelectString") || Ready(PlanetSelect))
                return true;
            if (ClickTalk())
                return false;
            if (Paused("talk", 0.4, 1.3))
                return false;
            if (EzThrottler.Throttle("Moon travel: talk", 1000) && Utils.TryGetObjectByDataId(npcId, out var obj))
            {
                Utils.TargetgameObject(obj);
                Utils.InteractWithObject(obj);
            }
            return false;
        }

        /// <summary>Cruisingway's menu: travel / return to Bestways / small talk / nothing (the same on every moon).</summary>
        private const int CruisingwayMenuEntries = 4;

        /// <summary>"Travel to the selected destination?" in the game's language (as Lifestream matches it).</summary>
        private static string ConfirmText()
            => Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRow(17015).Text.ExtractText().Trim();

        private static bool? PickTravel()
        {
            if (Ready(PlanetSelect))
                return true;
            if (GenericHelpers.TryGetAddonMaster<SelectString>("SelectString", out var menu) && menu.IsAddonReady)
            {
                if (!EzThrottler.Throttle("Moon travel: menu", 1000))
                    return false;
                // Travel is the first of Cruisingway's four entries on every moon. Any other menu shape (a patch, or a
                // different NPC's menu) stops here instead of picking blind.
                if (menu.Entries.Length != CruisingwayMenuEntries)
                    return Fail($"Cruisingway's menu isn't the expected one (menu: {string.Join(" | ", menu.Entries.Select(e => e.Text))})");
                IceLogging.Debug($"Picking \"{menu.Entries[0].Text}\"", Tag);
                menu.Entries[0].Select();
                return false;
            }
            ClickTalk();
            return false;
        }

        private static bool? BlastOff(uint target)
        {
            if (Ready("SelectYesno") || Leaving(target))
                return true;
            if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>(PlanetSelect, out var list) || !GenericHelpers.IsAddonReady(list))
                return false;
            if (!CosmicMoonRegistry.TryGetMoon(target, out var moon))
                return Fail($"unknown moon {target}");

            var index = moon.ExpeditionTabIndex;
            var hereIndex = CosmicMoonRegistry.TryGetMoon(Player.Territory.RowId, out var hereMoon) ? hereMoon.ExpeditionTabIndex : index;
            var steps = Math.Abs(index - hereIndex);
            if (Paused("blast off", 0.8 + 0.5 * steps, 1.8 + 0.9 * steps))
                return false;
            // value[21] looks like the unlocked-moons bitmask (15 with all four unlocked).
            if (list->AtkValuesCount > 21 && (list->AtkValues[21].UInt & (1u << index)) == 0)
                return Fail($"{moon.DisplayName} doesn't look unlocked on this character (moon list value[21] = {list->AtkValues[21].UInt})");

            if (EzThrottler.Throttle("Moon travel: blast off", 1500))
            {
                IceLogging.Debug($"Blast off: {BlastOffCallback}, {index}, {Instance}", Tag);
                ECommons.Automation.Callback.Fire(list, true, BlastOffCallback, (uint)index, Instance);
            }
            return false;
        }

        private static bool? Confirm(uint target)
        {
            if (Leaving(target))
                return true;
            if (GenericHelpers.TryGetAddonMaster<SelectYesno>("SelectYesno", out var yesno) && yesno.IsAddonReady
                && EzThrottler.Throttle("Moon travel: yes", 1000))
            {
                // Only the travel confirm; anything else is left for the player (and the step times out).
                var wanted = ConfirmText();
                if (yesno.Text.Trim() == wanted)
                {
                    if (Paused("confirm", 0.3, 0.9))
                        return false;
                    yesno.Yes();
                }
                else if (EzThrottler.Throttle("Moon travel: other prompt", 10_000))
                    IceLogging.Warning($"A prompt that isn't the travel confirm is open, not answering it: \"{yesno.Text}\" (expected \"{wanted}\")", Tag);
            }
            return false;
        }

        private static bool? Arrived(uint target)
        {
            if (!Player.Available || Player.Territory.RowId != target || !PlayerHelper.IsScreenReady())
                return false;
            IceLogging.Info($"Arrived on {CosmicMoonRegistry.GetDisplayName(target)}", Tag);
            _target = 0;
            return true;
        }

        private static bool Leaving(uint target)
            => Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51]
               || (Player.Available && Player.Territory.RowId == target);

        private static bool? Fail(string why)
        {
            IceLogging.ChatError($"Moon travel stopped: {why}.", ChatTag);
            _target = 0;
            GenericHelpers.Safe(() =>
            {
                if (GenericHelpers.TryGetAddonByName<AtkUnitBase>(PlanetSelect, out var list) && GenericHelpers.IsAddonReady(list))
                    list->Close(true);
            });
            P.TaskManager.Tasks.Clear();
            return true;
        }

        private static bool ClickTalk()
        {
            if (GenericHelpers.TryGetAddonMaster<Talk>("Talk", out var talk) && talk.IsAddonReady)
            {
                if (EzThrottler.Throttle("Moon travel: talk click", 300))
                    talk.Click();
                return true;
            }
            return false;
        }

        private static bool Ready(string addon)
            => GenericHelpers.TryGetAddonByName<AtkUnitBase>(addon, out var a) && GenericHelpers.IsAddonReady(a);

        /// <summary>Whether the travel buttons show: not while Perigee is running a mode (Start goes to Moon today on its
        /// own), except "Stop travel" during a trip. Callers check it before placing the button on a line.</summary>
        public static bool ShowButtons => Busy || SchedulerMain.State == IceState.Idle;

        /// <summary>"Go to [moon]" (or "Stop travel" while travelling). Disabled with the reason as a tooltip when it can't go.</summary>
        public static void DrawGoButton(uint target, string name, string id)
        {
            if (Busy)
            {
                if (ImGui.SmallButton($"Stop travel##{id}"))
                    Stop();
                return;
            }
            if (!ShowButtons)
                return;
            var can = CanTravel(target, out var why);
            using (ImRaii.Disabled(!can))
            {
                if (ImGui.SmallButton($"Go to {name}##{id}"))
                    Go(target);
            }
            if (!can && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(why);
            else if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Right-click to go to another moon");
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                ImGui.OpenPopup($"MoonTravelPick##{id}");
            DrawMoonMenu(id);
        }

        /// <summary>A small "Go to…" button that opens the moon menu (when you're already on the suggested moon).</summary>
        public static void DrawGoMenuButton(string id)
        {
            if (Busy)
            {
                if (ImGui.SmallButton($"Stop travel##{id}"))
                    Stop();
                return;
            }
            if (!ShowButtons)
                return;
            if (ImGui.SmallButton($"Go to…##{id}"))
                ImGui.OpenPopup($"MoonTravelPick##{id}");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Go to another moon");
            DrawMoonMenu(id);
        }

        /// <summary>The moon menu: every other moon, greyed out with the reason when travel there isn't possible.</summary>
        private static void DrawMoonMenu(string id)
        {
            if (!ImGui.BeginPopup($"MoonTravelPick##{id}"))
                return;
            try
            {
                ImGui.TextDisabled("Go to");
                var here = Player.Territory.RowId;
                foreach (var moon in CosmicMoonRegistry.All)
                {
                    if (moon.TerritoryId == here)
                        continue;
                    var can = CanTravel(moon.TerritoryId, out var why);
                    using (ImRaii.Disabled(!can))
                    {
                        if (ImGui.Selectable($"{moon.DisplayName}##{id}{moon.TerritoryId}"))
                            Go(moon.TerritoryId);
                    }
                    if (!can && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui.SetTooltip(why);
                }
            }
            finally
            {
                ImGui.EndPopup();
            }
        }
    }
}
