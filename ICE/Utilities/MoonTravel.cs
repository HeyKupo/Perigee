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

        private static bool? Begin(uint from, uint target)
        {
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
                    yesno.Yes();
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

        /// <summary>"Go to [moon]" (or "Stop travel" while travelling). Disabled with the reason as a tooltip when it can't go.</summary>
        public static void DrawGoButton(uint target, string name, string id)
        {
            if (Busy)
            {
                if (ImGui.SmallButton($"Stop travel##{id}"))
                    Stop();
                return;
            }
            var idle = SchedulerMain.State == IceState.Idle;
            var can = CanTravel(target, out var why);
            if (!idle)
                why = "Perigee is running (Start goes to Moon today on its own)";
            using (ImRaii.Disabled(!idle || !can))
            {
                if (ImGui.SmallButton($"Go to {name}##{id}"))
                    Go(target);
            }
            if ((!idle || !can) && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(why);
        }
    }
}
