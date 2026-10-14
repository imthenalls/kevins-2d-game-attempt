using System;
using System.Collections.Generic;

namespace Game.Core
{
    /// <summary>
    /// Stores one <see cref="TownVisitState"/> per stable npcId. Plain C#, lives in Game.Data.
    ///
    /// Unity setup: none. Owned by GameSession.
    ///
    /// Runtime API: GetOrCreate, TryGet, All.
    /// </summary>
    public sealed class TownVisitRepository
    {
        private readonly Dictionary<string, TownVisitState> byId =
            new Dictionary<string, TownVisitState>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Returns the existing state for the id, or creates a resident state at home.</summary>
        public TownVisitState GetOrCreate(string npcId, string homeTownId, float initialSeconds)
        {
            if (byId.TryGetValue(npcId, out TownVisitState existing))
                return existing;

            var state = new TownVisitState(npcId, homeTownId, initialSeconds);
            byId[npcId] = state;
            return state;
        }

        public bool TryGet(string npcId, out TownVisitState state)
        {
            if (string.IsNullOrWhiteSpace(npcId))
            {
                state = null;
                return false;
            }

            return byId.TryGetValue(npcId, out state);
        }

        /// <summary>All registered villager states. Used for population reconciliation and saving.</summary>
        public List<TownVisitState> All
        {
            get
            {
                var list = new List<TownVisitState>(byId.Count);
                foreach (TownVisitState state in byId.Values)
                    list.Add(state);
                return list;
            }
        }
    }
}
