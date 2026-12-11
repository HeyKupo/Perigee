using Dalamud.Bindings.ImPlot;
using Dalamud.Game.ClientState.Conditions;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using FFXIVClientStructs.FFXIV.Component.GUI;
using ICE.Scheduler.Handlers.PictoStuff;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.GatheringHelper;
using ICE.Utilities.GatheringHelper.RouteLoader;
using Lumina.Excel.Sheets;
using System.Collections.Generic;
using System.Threading.Tasks;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace ICE.Scheduler.Tasks
{
    /// <summary>Perigee's stuck recovery (called from CheckIfIsStuck): step aside / jump a limited number of times per
    /// snag, then stop. Kept apart from ICE's file.</summary>
    internal partial class Task_NavmeshMove
    {
        // Perigee: stuck recovery with a limit (from the HoH hoard script's stuck watcher: no repeat of the same
        // move into the same snag). Stuck again within StuckSamePlace yalms of the last stuck = the same snag.
        private const float StuckSamePlace = 4f, NudgeSide = 4f, NudgeBack = 2f;
        private static Vector3? _stuckAt;
        private static int _stuckCount;
        private static DateTime _nudgeUntil = DateTime.MinValue;

        /// <summary>
        /// Perigee: one recovery per stuck, at most two of each kind per snag, then give up. Step aside (a navmesh point
        /// 4 y to the side and 2 y back, alternating sides) and plan a new path — a new path from the same spot is
        /// usually the same path back into the snag; jump (if "Jump if stuck" is on) for the low walls and enclosures
        /// jumping clears. Order: step aside, jump, step aside, jump. Still stuck in the same place after that: stop
        /// moving and stop Perigee, so it never keeps bumping into a wall where others can see it.
        /// </summary>
        private static unsafe void Unstick(Vector3 target)
        {
            if (!EzThrottler.Throttle("Perigee: unstick", 1000))
                return;
            var here = Player.Position;
            if (_stuckAt is { } at && Vector2.Distance(new Vector2(at.X, at.Z), new Vector2(here.X, here.Z)) < StuckSamePlace)
                _stuckCount++;
            else
                _stuckCount = 1;
            _stuckAt = here;
            ResetInfo();

            var plan = C.JumpIfStuck_V2 ? new[] { "aside", "jump", "aside", "jump" } : new[] { "aside", "aside" };
            var moon = CosmicMoonRegistry.GetDisplayName(Player.Territory.RowId);
            if (_stuckCount > plan.Length)
            {
                P.Navmesh.Stop();
                IceLogging.ChatInfo($"Stuck near {here.X:0}, {here.Z:0} on {moon}: stepped aside / jumped {plan.Length}× without getting free. " +
                                    "Stopped so it doesn't keep bumping into it; move away a bit and start again.", "[Perigee]");
                Utilities.Conditions.ConditionsLog.Write("stuck", ("x", Math.Round(here.X, 1)), ("y", Math.Round(here.Y, 1)), ("z", Math.Round(here.Z, 1)),
                    ("attempt", _stuckCount), ("action", "gave up"), ("targetX", Math.Round(target.X, 1)), ("targetZ", Math.Round(target.Z, 1)));
                _stuckAt = null;
                _stuckCount = 0;
                if (Utilities.MoonTravel.Busy)
                    Utilities.MoonTravel.Stop();
                SchedulerMain.DisablePlugin();
                return;
            }

            var action = plan[_stuckCount - 1];
            IceLogging.Info($"Stuck ({_stuckCount}/{plan.Length}) near {here.X:0}, {here.Z:0}: {(action == "jump" ? "jumping" : "stepping aside, new path")}");
            Utilities.Conditions.ConditionsLog.Write("stuck", ("x", Math.Round(here.X, 1)), ("y", Math.Round(here.Y, 1)), ("z", Math.Round(here.Z, 1)),
                ("attempt", _stuckCount), ("action", action), ("targetX", Math.Round(target.X, 1)), ("targetZ", Math.Round(target.Z, 1)));
            if (action == "jump")
            {
                isJumpInProgress = true;
                ActionManager.Instance()->UseAction(ActionType.GeneralAction, 2);
                return;
            }

            // Step aside: 4 y to one side (alternating) and 2 y back from the way to the target, on the mesh.
            var dx = target.X - here.X;
            var dz = target.Z - here.Z;
            var len = MathF.Sqrt(dx * dx + dz * dz);
            P.Navmesh.Stop();
            if (len < 0.1f)
                return; // next tick plans a new path
            dx /= len;
            dz /= len;
            var side = _stuckCount % 4 == 1 ? 1f : -1f;
            var x = here.X - dz * side * NudgeSide - dx * NudgeBack;
            var z = here.Z + dx * side * NudgeSide - dz * NudgeBack;
            Vector3? point = null;
            try { point = P.Navmesh.NearestPoint(new Vector3(x, here.Y, z), 3, 5); } catch { }
            if (point is { } p)
            {
                P.Navmesh.PathfindAndMoveTo(p, false);
                _nudgeUntil = DateTime.Now.AddSeconds(2.5);
            }
        }
    }
}
