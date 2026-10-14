using System.Collections.Generic;
using Game.Core;
using NUnit.Framework;

namespace Game.Tests
{
    /// <summary>
    /// Engine-free tests for inter-town villager travel: eligibility and limits, departure, the
    /// visit, return trips that must complete while towns are unloaded, and the save/load round trip.
    /// No Unity types are involved; mirrored by `dotnet test`.
    /// </summary>
    public class TownVisitServiceTests
    {
        private static TownVisitConfig Config() => new TownVisitConfig
        {
            TownIds = new[] { "Town", "Harbor", "Meadow" },
            MinIntervalSeconds = 10f,
            MaxIntervalSeconds = 20f,
            MinVisitSeconds = 5f,
            MaxVisitSeconds = 6f,
            MaxVisitorsPerTown = 3,
            MaxAwayPerTown = 2,
            BlockedRetrySeconds = 7f,
            MinDepartureGapSeconds = 0f,
            InitialDelayMinFraction = 0f,
            GateArrivalRadius = 1.4f,
        };

        private static HashSet<string> AllReady(params string[] ids) =>
            new HashSet<string>(ids, System.StringComparer.OrdinalIgnoreCase);

        private static TownVisitService ServiceWith(string id, string home, float seconds = 0f)
        {
            var service = new TownVisitService(new TownVisitRepository());
            service.Register(id, home, seconds);
            return service;
        }

        [Test]
        public void Register_Is_Idempotent_And_Case_Insensitive()
        {
            var service = new TownVisitService(new TownVisitRepository());

            TownVisitState first = service.Register("town_npc_1", "Town", 5f);
            TownVisitState second = service.Register("TOWN_NPC_1", "Town", 99f);

            Assert.AreSame(first, second, "a villager must never get two travel states");
            Assert.AreEqual(1, service.All.Count);
            Assert.AreEqual(5f, first.SecondsRemaining, "re-registering must not reset the timer");
        }

        [Test]
        public void Resident_Decides_Only_While_Home_Town_Is_Loaded()
        {
            TownVisitConfig config = Config();
            TownVisitService service = ServiceWith("town_npc_1", "Town");
            TownVisitState state = service.All[0];

            service.Tick(1f, "Harbor", config, AllReady("town_npc_1"));
            Assert.AreEqual(TownVisitPhase.Resident, state.Phase,
                "the visit decision must wait until the villager's home town is open");

            service.Tick(1f, "Town", config, AllReady("town_npc_1"));
            Assert.AreEqual(TownVisitPhase.WalkingToPortal, state.Phase);
            Assert.IsTrue(state.IsInTown("Town"));
            Assert.AreNotEqual(string.Empty, state.DestinationTownId);
            Assert.AreNotEqual("Town", state.DestinationTownId);
        }

        [Test]
        public void Resident_Decides_Only_When_Free_To_Leave()
        {
            TownVisitConfig config = Config();
            TownVisitService service = ServiceWith("town_npc_1", "Town");
            TownVisitState state = service.All[0];

            service.Tick(1f, "Town", config, AllReady());
            Assert.AreEqual(TownVisitPhase.Resident, state.Phase);
            Assert.AreEqual(config.BlockedRetrySeconds, state.SecondsRemaining, 0.0001f,
                "a villager busy with its home schedule retries later");

            service.Tick(config.BlockedRetrySeconds, "Town", config, AllReady("town_npc_1"));
            Assert.AreEqual(TownVisitPhase.WalkingToPortal, state.Phase);
        }

        [Test]
        public void Departure_Then_Visit_Then_Visible_Return()
        {
            TownVisitConfig config = Config();
            TownVisitService service = ServiceWith("town_npc_1", "Town");
            TownVisitState state = service.All[0];

            service.Tick(1f, "Town", config, AllReady("town_npc_1"));
            string destination = state.DestinationTownId;

            Assert.IsTrue(service.ReportDeparted("town_npc_1", config));
            Assert.AreEqual(TownVisitPhase.Visiting, state.Phase);
            Assert.IsTrue(state.IsInTown(destination));
            Assert.GreaterOrEqual(state.SecondsRemaining, config.MinVisitSeconds);
            Assert.LessOrEqual(state.SecondsRemaining, config.MaxVisitSeconds);

            service.Tick(config.MaxVisitSeconds + 0.1f, destination, config, AllReady());
            Assert.AreEqual(TownVisitPhase.WalkingHome, state.Phase, "the visit ends in its own town");

            Assert.IsTrue(service.ReportArrivedHome("town_npc_1", config));
            Assert.AreEqual(TownVisitPhase.Resident, state.Phase);
            Assert.IsTrue(state.IsAtHome);
            Assert.AreEqual(string.Empty, state.DestinationTownId);
            Assert.AreEqual(destination, state.LastDestinationTownId);
        }

        [Test]
        public void Return_Completes_While_The_Visited_Town_Is_Unloaded()
        {
            TownVisitConfig config = Config();
            TownVisitService service = ServiceWith("town_npc_1", "Town");
            TownVisitState state = service.All[0];

            service.Tick(1f, "Town", config, AllReady("town_npc_1"));
            service.ReportDeparted("town_npc_1", config);

            // The player left and is back home: the visiting town is unloaded, so the walk home is
            // completed out of sight and the villager is reliably back home afterwards.
            service.Tick(config.MaxVisitSeconds + 0.1f, "Town", config, AllReady());

            Assert.AreEqual(TownVisitPhase.Resident, state.Phase);
            Assert.IsTrue(state.IsAtHome);
        }

        [Test]
        public void Departure_Completes_While_The_Home_Town_Is_Unloaded()
        {
            TownVisitConfig config = Config();
            TownVisitService service = ServiceWith("town_npc_1", "Town");
            TownVisitState state = service.All[0];

            service.Tick(1f, "Town", config, AllReady("town_npc_1"));
            string destination = state.DestinationTownId;
            Assert.AreEqual(TownVisitPhase.WalkingToPortal, state.Phase);

            // The player left mid-walk and opened the destination town: the departure completes
            // out of sight and the villager is a visitor there.
            service.Tick(0.1f, destination, config, AllReady());

            Assert.AreEqual(TownVisitPhase.Visiting, state.Phase);
            Assert.IsTrue(state.IsInTown(destination));
        }

        [Test]
        public void Max_Away_Per_Town_Limits_Departures()
        {
            TownVisitConfig config = Config();
            config.MaxAwayPerTown = 2;
            var service = new TownVisitService(new TownVisitRepository());
            service.Register("town_npc_1", "Town", 0f);
            service.Register("town_npc_2", "Town", 0f);
            service.Register("town_npc_3", "Town", 0f);

            service.Tick(1f, "Town", config, AllReady("town_npc_1", "town_npc_2", "town_npc_3"));

            int walking = 0;
            int waiting = 0;
            foreach (TownVisitState state in service.All)
            {
                if (state.Phase == TownVisitPhase.WalkingToPortal)
                    walking++;
                else if (state.Phase == TownVisitPhase.Resident)
                    waiting++;
            }

            Assert.AreEqual(2, walking, "at most MaxAwayPerTown residents may be away");
            Assert.AreEqual(1, waiting, "the blocked villager stays home and retries");
        }

        [Test]
        public void Max_Visitors_Per_Town_Blocks_A_Full_Destination()
        {
            var config = new TownVisitConfig
            {
                TownIds = new[] { "Harbor", "Meadow" },
                MinIntervalSeconds = 10f,
                MaxIntervalSeconds = 10f,
                MinVisitSeconds = 30f,
                MaxVisitSeconds = 30f,
                MaxVisitorsPerTown = 1,
                MaxAwayPerTown = 5,
                BlockedRetrySeconds = 4f,
                MinDepartureGapSeconds = 0f,
                InitialDelayMinFraction = 0f,
            };
            var service = new TownVisitService(new TownVisitRepository());
            service.Register("harbor_npc_1", "Harbor", 0f);
            service.Register("harbor_npc_2", "Harbor", 0f);

            service.Tick(1f, "Harbor", config, AllReady("harbor_npc_1", "harbor_npc_2"));

            int walking = 0;
            foreach (TownVisitState state in service.All)
                if (state.Phase == TownVisitPhase.WalkingToPortal)
                    walking++;

            Assert.AreEqual(1, walking, "only one visitor may be en route to the only other town");
        }

        [Test]
        public void Departure_Gap_Staggers_Trips()
        {
            TownVisitConfig config = Config();
            config.MinDepartureGapSeconds = 50f;
            config.MaxAwayPerTown = 5;
            var service = new TownVisitService(new TownVisitRepository());
            service.Register("town_npc_1", "Town", 0f);
            service.Register("town_npc_2", "Town", 0f);

            service.Tick(1f, "Town", config, AllReady("town_npc_1", "town_npc_2"));

            int walking = 0;
            foreach (TownVisitState state in service.All)
                if (state.Phase == TownVisitPhase.WalkingToPortal)
                    walking++;
            Assert.AreEqual(1, walking, "one departure must not follow the other immediately");

            TownVisitState blocked = service.All[0].Phase == TownVisitPhase.Resident
                ? service.All[0]
                : service.All[1];
            service.Tick(config.BlockedRetrySeconds + 0.1f, "Town", config, AllReady("town_npc_1", "town_npc_2"));
            Assert.AreEqual(TownVisitPhase.Resident, blocked.Phase);

            service.Tick(50f, "Town", config, AllReady("town_npc_1", "town_npc_2"));
            Assert.AreEqual(TownVisitPhase.WalkingToPortal, blocked.Phase, "once the gap passes the retry departs");
        }

        [Test]
        public void CancelVisit_Ends_A_Walk_Without_Travelling()
        {
            TownVisitConfig config = Config();
            TownVisitService service = ServiceWith("town_npc_1", "Town");
            TownVisitState state = service.All[0];

            service.Tick(1f, "Town", config, AllReady("town_npc_1"));
            Assert.AreEqual(TownVisitPhase.WalkingToPortal, state.Phase);

            Assert.IsTrue(service.CancelVisit("town_npc_1", config));
            Assert.AreEqual(TownVisitPhase.Resident, state.Phase);
            Assert.IsTrue(state.IsAtHome);
            Assert.AreEqual(config.BlockedRetrySeconds, state.SecondsRemaining, 0.0001f);
        }

        [Test]
        public void Capture_And_Apply_Round_Trip_Restores_Location_And_Phase()
        {
            TownVisitConfig config = Config();
            TownVisitService service = ServiceWith("town_npc_1", "Town");
            TownVisitState state = service.All[0];

            service.Tick(1f, "Town", config, AllReady("town_npc_1"));
            string destination = state.DestinationTownId;
            service.ReportDeparted("town_npc_1", config);
            state.TickTimer(1.5f);

            List<TownVisitSnapshot> snapshots = service.CaptureAll();
            Assert.AreEqual(1, snapshots.Count);

            var restoredService = new TownVisitService(new TownVisitRepository());
            TownVisitState restored = restoredService.Apply(snapshots[0]);

            Assert.AreEqual("town_npc_1", restored.NpcId);
            Assert.AreEqual("Town", restored.HomeTownId);
            Assert.AreEqual(destination, restored.CurrentTownId);
            Assert.AreEqual(TownVisitPhase.Visiting, restored.Phase);
            Assert.AreEqual(destination, restored.DestinationTownId);
            Assert.AreEqual(state.SecondsRemaining, restored.SecondsRemaining, 0.0001f);
            Assert.AreEqual(state.DecisionCounter, restored.DecisionCounter);
        }

        [Test]
        public void Snapshot_Outside_The_Loaded_Scene_Keeps_The_Villager_Away()
        {
            TownVisitConfig config = Config();
            TownVisitService service = ServiceWith("town_npc_1", "Town");
            service.Tick(1f, "Town", config, AllReady("town_npc_1"));
            string destination = service.All[0].DestinationTownId;
            service.ReportDeparted("town_npc_1", config);

            // A save taken in the home town still lists the villager at the destination.
            TownVisitSnapshot snapshot = service.CaptureAll()[0];
            var loaded = new TownVisitService(new TownVisitRepository());
            TownVisitState restored = loaded.Apply(snapshot);

            Assert.IsTrue(restored.IsInTown(destination));
            Assert.IsFalse(restored.IsAtHome);
        }

        [Test]
        public void Initial_Delay_Is_Deterministic_And_Bounded()
        {
            TownVisitConfig config = Config();
            config.InitialDelayMinFraction = 0.5f;

            float first = config.InitialDelaySeconds("harbor_npc_1");
            float again = config.InitialDelaySeconds("harbor_npc_1");
            float other = config.InitialDelaySeconds("harbor_npc_2");

            Assert.AreEqual(first, again, 0.0001f, "the same villager always gets the same first delay");
            Assert.GreaterOrEqual(first, config.MinIntervalSeconds * 0.5f);
            Assert.LessOrEqual(first, config.MaxIntervalSeconds);
            Assert.AreNotEqual(first, other, "different villagers are staggered apart");
        }

        [Test]
        public void Destination_Avoids_An_Immediate_Repeat()
        {
            TownVisitConfig config = Config();
            string[] candidates = { "Harbor", "Meadow" };

            Assert.AreEqual("Meadow", config.ChooseDestination("town_npc_1", 1, candidates, "Harbor"));
            Assert.AreEqual("Harbor", config.ChooseDestination("town_npc_1", 1, candidates, "Meadow"));
        }

        [Test]
        public void Visit_Duration_Is_Bounded_And_Varies_By_Decision()
        {
            TownVisitConfig config = Config();

            float first = config.VisitDurationSeconds("town_npc_1", 1);
            float second = config.VisitDurationSeconds("town_npc_1", 2);

            Assert.GreaterOrEqual(first, config.MinVisitSeconds);
            Assert.LessOrEqual(first, config.MaxVisitSeconds);
            Assert.AreNotEqual(first, second, "visit lengths must not be identical for every decision");
        }
    }
}
