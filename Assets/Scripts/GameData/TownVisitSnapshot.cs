namespace Game.Core
{
    /// <summary>
    /// Immutable capture of one villager's inter-town visit state for saving. Plain struct, lives in
    /// Game.Data. Includes villagers who are currently in another town, which scene-only NPC save
    /// entries cannot represent.
    ///
    /// Unity setup: none.
    /// </summary>
    public readonly struct TownVisitSnapshot
    {
        public readonly string NpcId;
        public readonly string HomeTownId;
        public readonly TownVisitPhase Phase;
        public readonly string CurrentTownId;
        public readonly string DestinationTownId;
        public readonly string LastDestinationTownId;
        public readonly int DecisionCounter;
        public readonly float SecondsRemaining;

        public TownVisitSnapshot(
            string npcId,
            string homeTownId,
            TownVisitPhase phase,
            string currentTownId,
            string destinationTownId,
            string lastDestinationTownId,
            int decisionCounter,
            float secondsRemaining)
        {
            NpcId = npcId;
            HomeTownId = homeTownId;
            Phase = phase;
            CurrentTownId = currentTownId;
            DestinationTownId = destinationTownId;
            LastDestinationTownId = lastDestinationTownId;
            DecisionCounter = decisionCounter;
            SecondsRemaining = secondsRemaining;
        }
    }
}
