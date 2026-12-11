using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using static ICE.Enums.IceState;

namespace ICE.Scheduler
{
    internal static unsafe partial class SchedulerMain
    {
        internal static bool EnablePlugin()
        {
            State = Start;
            IceLogging.Info($"Setting State to: {State} / Enabling Plugin");
            Mission_Settings.SelectedJob = (uint)Player.Job;
            Mission_Settings.StopAfterHub = false;
            IceLogging.Info($"Player starting job upon pressing the start: {Mission_Settings.SelectedJob}");
            GenericManager.StorePandoraStates();
            Task_Dailies.ResetRun();
            MoonTravel.ResetRun();
            if (CosmicHelper.CurrentLunarMission != 0)
                MoonTravel.SkipAtStart(); // started mid-mission: no travel once it's done
            GoldHop.StartRun();
            RelicClass.StartRun(); // Perigee: Relic Grind picks the class
            return true;
        }
        internal static bool DisablePlugin()
        {
            IceLogging.Debug("Stopping the plugin state", "[Schedular - Disable Plugin]");
            State = IceState.Idle;
            Mission_Settings.StopAfterHub = false;
            P.TaskManager.Abort();
            MoonTravel.Cancel();
            GenericManager.RestorePandoraStates();
            if (P.Navmesh.Installed)
            {
                if (P.Navmesh.IsRunning())
                    P.Navmesh.Stop();
            }

            return true;
        }

        // Debug only settings
        internal static bool DebugOOMMain = false;
        internal static bool DebugOOMSub = false;

        internal static IceState State = Idle;
        internal static MissionAttributes MissionState = MissionAttributes.None;

        internal static void Tick()
        {
            if (FishingPastTimer())
                return;
            if (GoldOutOfReach())
            {
                P.TaskManager.Abort();
                Task_AbandonMission.ForceAbandon = true;
                State = AbandonMission;
                return;
            }
            if (P.TaskManager.NumQueuedTasks == 0 && State != Idle)
            {
                switch (State)
                {
                    case Gambling: Task_Gamba.Enqueue(); break;
                    case Start: Task_CheckState.Enqueue(); break;
                    case Spiritbond: Task_Spiritbond.Enqueue(); break;
                    case Repair: Task_Repair.Enqueue(); break;
                    case HubReturn: Task_HubActivities.Enqueue(); break;
                    case GrabMission:
                        if (Mission_Settings.StopAfterHub)
                        {
                            // Stop after current: the hub check is done, so stop here instead of taking a mission.
                            Mission_Settings.StopAfterHub = false;
                            State = Idle;
                            IceLogging.Info("Stopped after the current mission", "[Scheduler]");
                        }
                        else
                            Task_CheckMissions.Enqueue();
                        break;
                    case Waiting: Task_CheckMissions.EnqueueWaitRecheck(); break;
                    case AbandonMission: Task_AbandonMission.Enqueue(); break;
                    case ExecutingMission: Task_ExecuteMission.Enqueue(); break;
                    case ScoreCheck: Task_CheckScore.Enqueue(); break;
                    case TurninMission: Task_TurninMission.Enqueue(); break;
                    case Craft: Task_Craft.Enqueue(); break;
                    case Gather: Task_Gather.Enqueue(); break;
                    case Fish: Task_Fishing.Enqueue(); break;
                    case DualClass: Task_DualClass.Enqueue(); break;
                    case ManualMode: Task_Manual.Enqueue(); break;
                    case ArtifactSearch: Task_ArtifactSearch.Enqueue_DroneCheck(); break;
                    default: DisablePlugin(); break;
                }
            }
        }
    }
}