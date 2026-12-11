using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using static ICE.Enums.IceState;

namespace ICE.Scheduler
{
    /// <summary>Perigee's checks run first on every scheduler tick (see Tick): a fishing mission past its timer, and
    /// Gold Completion's "gold out of reach" for time-attack missions. Kept apart from ICE's file.</summary>
    internal static unsafe partial class SchedulerMain
    {
        /// <summary>
        /// Perigee: in Gold Completion, a time-attack mission (score = time left) can't gold once the time left is below
        /// the gold score (a tenth of the score per second: Full Bloom Fountain gold 4000 = 6:40 left). Abandon it then
        /// instead of playing out the rest of the timer — unless its weather / time window would still be open when the
        /// timer runs out: an abandoned mission can't be taken again until another mission is completed, while a finished
        /// one (any rank, or out of time) can be retried right away, so playing it out keeps another try in this window.
        /// On a gatherer, also played out when regaining the GP would take longer than the time left: finishing refills GP,
        /// abandoning doesn't, so the next mission would start short (and a finish still counts).
        /// </summary>
        private static bool GoldOutOfReach()
        {
            if (_playingOut != 0 && CosmicHelper.CurrentLunarMission == 0)
                _playingOut = 0; // that try ended: the next one is judged afresh
            if (Mission_Settings.Mode != ModeSelect.MissionGoldMode || State is not (ExecutingMission or Fish or Gather or DualClass or ScoreCheck))
                return false;
            var id = CosmicHelper.CurrentLunarMission;
            if (id == 0 || !CosmicHelper.SheetMissionDict.TryGetValue(id, out var m)
                || !m.Attributes.HasFlag(MissionAttributes.Score_TimeRemaining) || m.GoldScore == 0)
                return false;
            if (CosmicHandler.MissionSecondsLeft() is not { } left || left <= 0 || left * 10 >= m.GoldScore)
                return false;
            // Decided once per try (this runs every frame): playing it out, or check at most every 30 s.
            if (_playingOut == id || !ECommons.Throttlers.EzThrottler.Throttle("Perigee: gold out of reach", 30_000))
                return false;
            if ((m.IsWeather || m.IsTimed)
                && Utilities.Conditions.ConditionSoon.All(new[] { id }).FirstOrDefault(w => w.FromUtc <= DateTime.UtcNow) is { } window
                && DateTime.UtcNow.AddSeconds(left + RetryMarginSeconds) < window.ToUtc)
            {
                _playingOut = id;
                IceLogging.ChatInfo($"{m.Name}: gold is out of reach this try; playing it out so it can be retried while the window is open (until {window.ToUtc.ToLocalTime():t}).", "[Perigee]");
                Utilities.Conditions.ConditionsLog.Write("gold_out_of_reach", ("id", id), ("name", m.Name), ("secondsLeft", left),
                    ("goldScore", m.GoldScore), ("action", "play out"), ("windowEndsUtc", window.ToUtc.ToString("o")));
                return false;
            }
            if (GpWait.RefillSeconds() is { } refill && refill > left)
            {
                _playingOut = id;
                IceLogging.ChatInfo($"{m.Name}: gold is out of reach this try; playing it out, since finishing refills GP and regaining it would take longer ({refill / 60}:{refill % 60:00}).", "[Perigee]");
                Utilities.Conditions.ConditionsLog.Write("gold_out_of_reach", ("id", id), ("name", m.Name), ("secondsLeft", left),
                    ("goldScore", m.GoldScore), ("action", "play out"), ("gpRefillSeconds", refill));
                return false;
            }
            IceLogging.ChatInfo($"{m.Name}: gold is out of reach ({left / 60}:{left % 60:00} left, gold needs {m.GoldScore / 600}:{m.GoldScore / 10 % 60:00}); abandoning.", "[Perigee]");
            Utilities.Conditions.ConditionsLog.Write("gold_out_of_reach", ("id", id), ("name", m.Name), ("secondsLeft", left), ("goldScore", m.GoldScore), ("action", "abandon"));
            return true;
        }

        /// <summary>Time to turn in / accept again, on top of the time left, for a retry to still start inside the window.</summary>
        private const int RetryMarginSeconds = 30;
        /// <summary>The mission being played out this try (0 = none).</summary>
        private static uint _playingOut;

        private static bool _stoppingFish;

        /// <summary>
        /// Perigee: a fishing mission whose timer ran out: a bite after that doesn't count, so stop fishing and go to the
        /// score check (turn in or abandon) instead of waiting for it. True while this is in hand.
        /// </summary>
        private static bool FishingPastTimer()
        {
            if (State is not (ExecutingMission or Fish or DualClass or Gather) || Player.Job != (Job)18
                || CosmicHelper.CurrentLunarMission == 0 || CosmicHandler.MissionSecondsLeft() is not { } left || left > 0)
            {
                _stoppingFish = false;
                return false;
            }
            if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Gathering])
            {
                if (!_stoppingFish)
                {
                    _stoppingFish = true;
                    P.TaskManager.Abort();
                    IceLogging.Info("Mission timer ran out while fishing: stopping (a late bite doesn't count)", "[Scheduler]");
                }
                Task_DualClass.StopFishing();
                return true;
            }
            if (_stoppingFish)
            {
                _stoppingFish = false;
                State = Start; // the state check reports a timed-out mission (turned in with its rank) or abandons it
                return true;
            }
            return false;
        }
    }
}
