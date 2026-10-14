using System;
using System.Collections.Generic;

namespace Game.Core
{
    /// <summary>
    /// Application service for inter-town villager travel. Drives every villager's visit state one
    /// town at a time: it advances resident wait timers only while the villager's home town is
    /// loaded, ends visits on time, completes journeys whose town is unloaded when the traveller is
    /// out of sight, enforces the per-town away/visitor limits and departure gap, and picks
    /// destinations deterministically. No Unity dependency, so departure, arrival, return, and
    /// save/load are unit-tested without a scene.
    ///
    /// Unity setup: none. Constructed by GameSession with its TownVisitRepository; the scene's
    /// TownTravelDirector calls Tick once per frame and NpcTownTravel3D reports arrivals.
    ///
    /// Runtime API: Register, TryGet, All, Tick, ReportDeparted, ReportArrivedHome, CancelVisit,
    /// CaptureAll, Apply.
    /// </summary>
    public sealed class TownVisitService
    {
        private readonly TownVisitRepository repository;
        private readonly Dictionary<string, float> departureCooldowns =
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        public TownVisitService(TownVisitRepository repository)
        {
            this.repository = repository ?? throw new ArgumentNullException(nameof(repository));
        }

        public TownVisitState Register(string npcId, string homeTownId, float initialSeconds) =>
            repository.GetOrCreate(npcId, homeTownId, initialSeconds);

        public bool TryGet(string npcId, out TownVisitState state) => repository.TryGet(npcId, out state);

        /// <summary>All registered villager states (population reconciliation).</summary>
        public List<TownVisitState> All => repository.All;

        /// <summary>
        /// Advances the whole network one frame. <paramref name="loadedTownId"/> is the town scene
        /// currently open; <paramref name="readyNpcIds"/> are local villagers free to leave right now
        /// (for example those whose home schedule is in its away phase).
        /// </summary>
        public void Tick(
            float deltaSeconds,
            string loadedTownId,
            TownVisitConfig config,
            HashSet<string> readyNpcIds)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));
            if (deltaSeconds <= 0f || string.IsNullOrWhiteSpace(loadedTownId))
                return;

            TickDepartureCooldowns(deltaSeconds);

            List<TownVisitState> states = repository.All;
            for (int i = 0; i < states.Count; i++)
                TickState(states[i], deltaSeconds, loadedTownId, config, readyNpcIds);
        }

        /// <summary>Reports that a walker reached its departure gate. Returns false when not walking out.</summary>
        public bool ReportDeparted(string npcId, TownVisitConfig config)
        {
            if (config == null)
                return false;
            if (!repository.TryGet(npcId, out TownVisitState state) ||
                state.Phase != TownVisitPhase.WalkingToPortal)
            {
                return false;
            }

            state.CompleteDeparture(config.VisitDurationSeconds(state.NpcId, state.DecisionCounter));
            return true;
        }

        /// <summary>Reports that a visitor reached its return gate. Returns false when not walking home.</summary>
        public bool ReportArrivedHome(string npcId, TownVisitConfig config)
        {
            if (config == null)
                return false;
            if (!repository.TryGet(npcId, out TownVisitState state) ||
                state.Phase != TownVisitPhase.WalkingHome)
            {
                return false;
            }

            state.CompleteReturn(config.NextDelaySeconds(state.NpcId, state.DecisionCounter));
            return true;
        }

        /// <summary>Gives up an outbound walk (for example a gate is missing) and backs off.</summary>
        public bool CancelVisit(string npcId, TownVisitConfig config)
        {
            if (config == null)
                return false;
            if (!repository.TryGet(npcId, out TownVisitState state) ||
                state.Phase != TownVisitPhase.WalkingToPortal)
            {
                return false;
            }

            state.CancelVisit(config.BlockedRetrySeconds);
            return true;
        }

        /// <summary>Captures every villager's state, including those currently in other towns.</summary>
        public List<TownVisitSnapshot> CaptureAll()
        {
            List<TownVisitState> states = repository.All;
            var snapshots = new List<TownVisitSnapshot>(states.Count);
            for (int i = 0; i < states.Count; i++)
            {
                TownVisitState state = states[i];
                snapshots.Add(new TownVisitSnapshot(
                    state.NpcId, state.HomeTownId, state.Phase, state.CurrentTownId,
                    state.DestinationTownId, state.LastDestinationTownId,
                    state.DecisionCounter, state.SecondsRemaining));
            }

            return snapshots;
        }

        /// <summary>Restores a saved snapshot into the model (used by load).</summary>
        public TownVisitState Apply(TownVisitSnapshot snapshot)
        {
            TownVisitState state = repository.GetOrCreate(
                snapshot.NpcId, snapshot.HomeTownId, snapshot.SecondsRemaining);
            state.Restore(
                snapshot.Phase, snapshot.CurrentTownId, snapshot.DestinationTownId,
                snapshot.LastDestinationTownId, snapshot.DecisionCounter, snapshot.SecondsRemaining);
            return state;
        }

        private void TickState(
            TownVisitState state,
            float deltaSeconds,
            string loadedTownId,
            TownVisitConfig config,
            HashSet<string> readyNpcIds)
        {
            switch (state.Phase)
            {
                case TownVisitPhase.Resident:
                    // Decisions only happen while the villager's home town is open, so the walk to the
                    // gate is always visible; the timer freezes in unloaded towns.
                    if (!state.IsInTown(loadedTownId))
                        return;

                    state.TickTimer(deltaSeconds);
                    if (state.SecondsRemaining > 0f)
                        return;

                    if (!TryBeginVisit(state, config, readyNpcIds))
                        state.SetTimer(config.BlockedRetrySeconds);
                    return;

                case TownVisitPhase.WalkingToPortal:
                    // Still in the home town while walking; only tick when home is unloaded, which
                    // means the player left mid-walk and the trip completes out of sight.
                    if (state.IsInTown(loadedTownId))
                        return;

                    state.CompleteDeparture(
                        config.VisitDurationSeconds(state.NpcId, state.DecisionCounter));
                    return;

                case TownVisitPhase.Visiting:
                    state.TickTimer(deltaSeconds);
                    if (state.SecondsRemaining > 0f)
                        return;

                    if (state.IsInTown(loadedTownId))
                        state.BeginReturn();
                    else
                        state.CompleteReturn(config.NextDelaySeconds(state.NpcId, state.DecisionCounter));
                    return;

                case TownVisitPhase.WalkingHome:
                    // The walk happens in the destination town; complete it unseen when that town is
                    // unloaded so the villager always makes it home.
                    if (state.IsInTown(loadedTownId))
                        return;

                    state.CompleteReturn(config.NextDelaySeconds(state.NpcId, state.DecisionCounter));
                    return;
            }
        }

        private bool TryBeginVisit(
            TownVisitState state,
            TownVisitConfig config,
            HashSet<string> readyNpcIds)
        {
            if (readyNpcIds != null && !readyNpcIds.Contains(state.NpcId))
                return false;
            if (GetDepartureCooldown(state.HomeTownId) > 0f)
                return false;
            if (CountAwayFrom(state.HomeTownId) >= config.MaxAwayPerTown)
                return false;

            string destination = ChooseEligibleDestination(state, config);
            if (string.IsNullOrEmpty(destination))
                return false;

            state.SpendDecision();
            state.BeginVisit(destination);
            departureCooldowns[state.HomeTownId] = Math.Max(0f, config.MinDepartureGapSeconds);
            return true;
        }

        // A destination is eligible while it still has room for one more visitor, counting walkers
        // already on their way there.
        private string ChooseEligibleDestination(TownVisitState state, TownVisitConfig config)
        {
            string[] towns = config.TownIds;
            if (towns == null || towns.Length == 0)
                return string.Empty;

            var candidates = new List<string>(towns.Length);
            for (int i = 0; i < towns.Length; i++)
            {
                string town = towns[i];
                if (string.IsNullOrWhiteSpace(town) || Same(town, state.HomeTownId))
                    continue;
                if (CountPresentIn(town) + CountIncomingTo(town) >= config.MaxVisitorsPerTown)
                    continue;

                candidates.Add(town);
            }

            if (candidates.Count == 0)
                return string.Empty;

            return config.ChooseDestination(
                state.NpcId, state.DecisionCounter, candidates.ToArray(), state.LastDestinationTownId);
        }

        private int CountAwayFrom(string homeTownId)
        {
            int count = 0;
            List<TownVisitState> states = repository.All;
            for (int i = 0; i < states.Count; i++)
            {
                if (Same(states[i].HomeTownId, homeTownId) && states[i].IsAwayFromHome)
                    count++;
            }

            return count;
        }

        private int CountPresentIn(string townId)
        {
            int count = 0;
            List<TownVisitState> states = repository.All;
            for (int i = 0; i < states.Count; i++)
            {
                if (!Same(states[i].HomeTownId, townId) && states[i].IsInTown(townId))
                    count++;
            }

            return count;
        }

        private int CountIncomingTo(string townId)
        {
            int count = 0;
            List<TownVisitState> states = repository.All;
            for (int i = 0; i < states.Count; i++)
            {
                if (states[i].Phase == TownVisitPhase.WalkingToPortal &&
                    Same(states[i].DestinationTownId, townId))
                {
                    count++;
                }
            }

            return count;
        }

        private void TickDepartureCooldowns(float deltaSeconds)
        {
            if (departureCooldowns.Count == 0)
                return;

            var keys = new List<string>(departureCooldowns.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                float remaining = departureCooldowns[keys[i]] - deltaSeconds;
                if (remaining <= 0f)
                    departureCooldowns.Remove(keys[i]);
                else
                    departureCooldowns[keys[i]] = remaining;
            }
        }

        private float GetDepartureCooldown(string townId) =>
            departureCooldowns.TryGetValue(townId, out float remaining) ? remaining : 0f;

        private static bool Same(string a, string b) =>
            string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
