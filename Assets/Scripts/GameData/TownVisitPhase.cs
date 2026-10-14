namespace Game.Core
{
    /// <summary>
    /// Lifecycle of a villager's inter-town visit. Authoritative in Game.Data; the Unity facades
    /// (TownTravelDirector / NpcTownTravel3D) only move bodies and spawn copies for these phases.
    ///
    /// Unity setup: none. Part of <see cref="TownVisitState"/>.
    /// </summary>
    public enum TownVisitPhase
    {
        /// <summary>At home, following the normal home schedule. The visit timer counts down.</summary>
        Resident = 0,

        /// <summary>In the home town, walking to the town's departure gate for the chosen destination.</summary>
        WalkingToPortal = 1,

        /// <summary>Staying in the destination town. The visit timer counts down.</summary>
        Visiting = 2,

        /// <summary>In the destination town, walking back to its departure gate to return home.</summary>
        WalkingHome = 3,
    }
}
