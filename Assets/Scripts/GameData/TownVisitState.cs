using System;

namespace Game.Core
{
    /// <summary>
    /// Authoritative, saveable inter-town visit state for one villager: home town, current town,
    /// journey phase, timers, and the last destination. It owns the transitions; the
    /// <see cref="TownVisitService"/> decides when they happen (eligibility, limits, randomness), and
    /// the Unity facades only walk bodies to gates and spawn the matching population. No Unity
    /// dependency, so travel eligibility and round trips are unit-tested without a scene.
    ///
    /// Unity setup: none. Owned by GameSession (via TownVisitRepository); the TownTravelDirector and
    /// NpcTownTravel3D components read the phase and report arrival/departure back.
    ///
    /// Runtime API: Phase, CurrentTownId, DestinationTownId, SecondsRemaining, IsAtHome, IsInTown,
    /// BeginVisit, CompleteDeparture, BeginReturn, CompleteReturn, CancelVisit, Restore.
    /// </summary>
    public sealed class TownVisitState
    {
        public string NpcId { get; }
        public string HomeTownId { get; }
        public string CurrentTownId { get; private set; }
        public TownVisitPhase Phase { get; private set; }

        /// <summary>Town being visited (or walked to) during an active trip; empty while resident.</summary>
        public string DestinationTownId { get; private set; }

        /// <summary>Last completed destination, used to avoid immediate repeat visits.</summary>
        public string LastDestinationTownId { get; private set; }

        /// <summary>Number of visits started; seeds deterministic interval/duration decisions.</summary>
        public int DecisionCounter { get; private set; }

        /// <summary>Visit timer, resident wait timer, or retry timer, depending on the phase.</summary>
        public float SecondsRemaining { get; private set; }

        /// <summary>Fired when the phase, location, or destination changes. Tick does not raise it.</summary>
        public event Action<TownVisitState> Changed;

        public TownVisitState(string npcId, string homeTownId, float initialSeconds)
        {
            if (string.IsNullOrWhiteSpace(npcId))
                throw new ArgumentException("A stable npcId is required.", nameof(npcId));
            if (string.IsNullOrWhiteSpace(homeTownId))
                throw new ArgumentException("A home town id is required.", nameof(homeTownId));

            NpcId = npcId;
            HomeTownId = homeTownId;
            CurrentTownId = homeTownId;
            DestinationTownId = string.Empty;
            LastDestinationTownId = string.Empty;
            Phase = TownVisitPhase.Resident;
            SecondsRemaining = Math.Max(0f, initialSeconds);
        }

        /// <summary>True while the villager is at home following its normal schedule.</summary>
        public bool IsAtHome => Phase == TownVisitPhase.Resident && IsInTown(HomeTownId);

        /// <summary>True when the villager is away, walking to a gate, or walking home.</summary>
        public bool IsAwayFromHome => !IsAtHome;

        /// <summary>True while the villager is walking to or from a gate (a facade drives it).</summary>
        public bool IsWalking => Phase == TownVisitPhase.WalkingToPortal || Phase == TownVisitPhase.WalkingHome;

        public bool IsInTown(string townId) =>
            !string.IsNullOrWhiteSpace(townId) &&
            string.Equals(CurrentTownId, townId, StringComparison.OrdinalIgnoreCase);

        /// <summary>Advances the current phase timer without changing phase.</summary>
        public void TickTimer(float deltaSeconds)
        {
            if (deltaSeconds <= 0f || SecondsRemaining <= 0f)
                return;

            SecondsRemaining = Math.Max(0f, SecondsRemaining - deltaSeconds);
        }

        /// <summary>Replaces the timer (a blocked visit decision backs off for a retry delay).</summary>
        public void SetTimer(float seconds)
        {
            float next = Math.Max(0f, seconds);
            if (Math.Abs(next - SecondsRemaining) < 0.0001f)
                return;

            SecondsRemaining = next;
            Changed?.Invoke(this);
        }

        /// <summary>Counts one visit decision; seeds the deterministic duration/destination picks.</summary>
        public void SpendDecision() => DecisionCounter++;

        /// <summary>Enters <see cref="TownVisitPhase.WalkingToPortal"/> for the chosen destination.</summary>
        public void BeginVisit(string destinationTownId)
        {
            if (string.IsNullOrWhiteSpace(destinationTownId))
                throw new ArgumentException("A destination town id is required.", nameof(destinationTownId));

            DestinationTownId = destinationTownId;
            Phase = TownVisitPhase.WalkingToPortal;
            SecondsRemaining = 0f;
            Changed?.Invoke(this);
        }

        /// <summary>The facade reached the gate (or the trip completed while unloaded): move to the destination.</summary>
        public void CompleteDeparture(float visitSeconds)
        {
            if (Phase != TownVisitPhase.WalkingToPortal)
                return;

            CurrentTownId = DestinationTownId;
            Phase = TownVisitPhase.Visiting;
            SecondsRemaining = Math.Max(0f, visitSeconds);
            Changed?.Invoke(this);
        }

        /// <summary>The visit expired in a loaded town: walk back to the gate.</summary>
        public void BeginReturn()
        {
            if (Phase != TownVisitPhase.Visiting)
                return;

            Phase = TownVisitPhase.WalkingHome;
            SecondsRemaining = 0f;
            Changed?.Invoke(this);
        }

        /// <summary>The facade reached the return gate (or returned while unloaded): back home.</summary>
        public void CompleteReturn(float nextDelaySeconds)
        {
            if (Phase != TownVisitPhase.Visiting && Phase != TownVisitPhase.WalkingHome)
                return;

            LastDestinationTownId = DestinationTownId;
            DestinationTownId = string.Empty;
            CurrentTownId = HomeTownId;
            Phase = TownVisitPhase.Resident;
            SecondsRemaining = Math.Max(0f, nextDelaySeconds);
            Changed?.Invoke(this);
        }

        /// <summary>Gives up an outbound walk (a missing gate) without travelling.</summary>
        public void CancelVisit(float retrySeconds)
        {
            if (Phase != TownVisitPhase.WalkingToPortal)
                return;

            DestinationTownId = string.Empty;
            CurrentTownId = HomeTownId;
            Phase = TownVisitPhase.Resident;
            SecondsRemaining = Math.Max(0f, retrySeconds);
            Changed?.Invoke(this);
        }

        /// <summary>Restores a saved snapshot (used by load).</summary>
        public void Restore(
            TownVisitPhase phase,
            string currentTownId,
            string destinationTownId,
            string lastDestinationTownId,
            int decisionCounter,
            float secondsRemaining)
        {
            Phase = phase;
            CurrentTownId = string.IsNullOrWhiteSpace(currentTownId) ? HomeTownId : currentTownId.Trim();
            DestinationTownId = destinationTownId != null ? destinationTownId.Trim() : string.Empty;
            LastDestinationTownId = lastDestinationTownId != null ? lastDestinationTownId.Trim() : string.Empty;
            DecisionCounter = Math.Max(0, decisionCounter);
            SecondsRemaining = Math.Max(0f, secondsRemaining);
            Changed?.Invoke(this);
        }
    }
}
