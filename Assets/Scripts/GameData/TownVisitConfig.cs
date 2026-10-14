using System;

namespace Game.Core
{
    /// <summary>
    /// Tuning and deterministic decision helpers for inter-town villager visits. Plain C#, lives in
    /// Game.Data. Intervals, visit durations, per-town visitor limits, and destination choice are
    /// gameplay decisions, so they live here rather than on the Unity director.
    ///
    /// Defaults are deliberately conservative: most villagers stay home most of the time, at most a
    /// couple are away from any town, departures are staggered, and nobody immediately revisits the
    /// town they just left.
    ///
    /// Unity setup: none. Held as a [SerializeField] TownVisitConfig field by TownTravelDirector.
    /// Runtime API: plain public fields plus NextDelaySeconds / VisitDurationSeconds /
    /// InitialDelaySeconds / ChooseDestination.
    /// </summary>
    [Serializable]
    public class TownVisitConfig
    {
        /// <summary>All town ids in the network, used for destination choice.</summary>
        public string[] TownIds = { "Town", "Harbor", "Meadow" };

        /// <summary>Lower bound of the wait between visits for a resident.</summary>
        public float MinIntervalSeconds = 180f;

        /// <summary>Upper bound of the wait between visits for a resident.</summary>
        public float MaxIntervalSeconds = 360f;

        /// <summary>Lower bound of how long a visit lasts.</summary>
        public float MinVisitSeconds = 30f;

        /// <summary>Upper bound of how long a visit lasts.</summary>
        public float MaxVisitSeconds = 60f;

        /// <summary>Maximum visitors a town accepts from other towns at the same time.</summary>
        public int MaxVisitorsPerTown = 3;

        /// <summary>Maximum residents of one town allowed to be away at the same time.</summary>
        public int MaxAwayPerTown = 2;

        /// <summary>Wait before a blocked or failed visit decision is retried.</summary>
        public float BlockedRetrySeconds = 45f;

        /// <summary>Minimum time between departures from one town, so trips do not burst together.</summary>
        public float MinDepartureGapSeconds = 25f;

        /// <summary>Fraction of the normal interval used for a villager's first visit decision.</summary>
        public float InitialDelayMinFraction = 0.2f;

        /// <summary>Distance from the departure gate at which the walker counts as arrived.</summary>
        public float GateArrivalRadius = 1.4f;

        /// <summary>
        /// Deterministic random time until the next visit decision, in
        /// [MinIntervalSeconds, MaxIntervalSeconds]. Seeded from the npcId and the decision counter so
        /// a restored save makes the same decision and tests need no Unity random.
        /// </summary>
        public float NextDelaySeconds(string npcId, int decisionIndex)
        {
            var random = new Random(Mix(npcId, decisionIndex, 1));
            return MinIntervalSeconds + (float)random.NextDouble() * Math.Max(0f, MaxIntervalSeconds - MinIntervalSeconds);
        }

        /// <summary>Deterministic visit duration in [MinVisitSeconds, MaxVisitSeconds].</summary>
        public float VisitDurationSeconds(string npcId, int decisionIndex)
        {
            var random = new Random(Mix(npcId, decisionIndex, 2));
            return MinVisitSeconds + (float)random.NextDouble() * Math.Max(0f, MaxVisitSeconds - MinVisitSeconds);
        }

        /// <summary>
        /// Deterministic first-visit delay, shortened so a freshly started session sees a few visits
        /// soon, while still staggering villagers apart.
        /// </summary>
        public float InitialDelaySeconds(string npcId)
        {
            var random = new Random(Mix(npcId, 0, 3));
            float minimum = MinIntervalSeconds * Math.Min(Math.Max(0f, InitialDelayMinFraction), 1f);
            return minimum + (float)random.NextDouble() * Math.Max(0f, MaxIntervalSeconds - minimum);
        }

        /// <summary>
        /// Picks one of the eligible destination towns. Avoids the villager's last destination when
        /// there is an alternative, so return trips do not immediately bounce back.
        /// </summary>
        public string ChooseDestination(string npcId, int decisionIndex, string[] candidates, string lastDestination)
        {
            if (candidates == null || candidates.Length == 0)
                return string.Empty;

            int index = (int)((uint)Mix(npcId, decisionIndex, 4) % (uint)candidates.Length);
            if (candidates.Length > 1 && Same(candidates[index], lastDestination))
                index = (index + 1) % candidates.Length;

            return candidates[index];
        }

        private static int Mix(string npcId, int decisionIndex, int salt)
        {
            unchecked
            {
                uint hash = 2166136261u;
                string id = npcId ?? string.Empty;
                for (int i = 0; i < id.Length; i++)
                {
                    hash ^= id[i];
                    hash *= 16777619u;
                }

                hash ^= (uint)decisionIndex * 16777619u;
                hash ^= (uint)salt * 2166136261u;
                return (int)(hash & 0x7fffffffu);
            }
        }

        private static bool Same(string a, string b) =>
            string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
