using System.Collections;
using System.Collections.Generic;
using Game.Core;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Game.Tests
{
    /// <summary>
    /// Play Mode checks for the three-town network: the direct portal routes between Town, Harbor and
    /// Meadow, the per-town travel director, and the key requirement that a villager's logical visit
    /// spawns and despawns visitor copies across scene loads without touching the player's scene or
    /// active world.
    /// </summary>
    public class ThreeTownTravelPlayModeTests : PlayModeTestBase
    {
        private const string TownScene = "Assets/Scenes/Town.unity";
        private const string HarborScene = "Assets/Scenes/Harbor.unity";
        private const string MeadowScene = "Assets/Scenes/Meadow.unity";

        [UnityTest]
        public IEnumerator Every_Town_Has_Its_Travel_Director_And_Gates()
        {
            yield return LoadScene(TownScene);
            AssertDirector("Town");
            AssertGate("town_to_harbor", "Harbor", "harbor_to_town");
            AssertGate("town_to_meadow", "Meadow", "meadow_to_town");

            yield return LoadScene(HarborScene);
            AssertDirector("Harbor");
            AssertGate("harbor_to_town", "Town", "town_to_harbor");
            AssertGate("harbor_to_meadow", "Meadow", "meadow_to_harbor");

            yield return LoadScene(MeadowScene);
            AssertDirector("Meadow");
            AssertGate("meadow_to_town", "Town", "town_to_meadow");
            AssertGate("meadow_to_harbor", "Harbor", "harbor_to_meadow");
        }

        [UnityTest]
        public IEnumerator Player_Travels_Directly_Between_All_Three_Towns_In_World_A()
        {
            yield return LoadScene(TownScene);

            PortalManager manager = PortalManager.Instance;
            Assert.IsNotNull(manager, "GameBootstrap should provide a PortalManager");
            PlayerController3D player = Object.FindAnyObjectByType<PlayerController3D>();
            Assert.IsNotNull(player, "Town must have a 3D player");

            Assert.IsTrue(manager.TryFindPortal("town_to_harbor", out IPortalRoute toHarbor));
            Assert.IsTrue(manager.TryUsePortal(toHarbor, player.transform), "travel to Harbor should start");
            yield return WaitForScene("Harbor");
            Assert.IsNotNull(Object.FindAnyObjectByType<PlayerController3D>(), "Harbor must have a 3D player");

            yield return WaitForCooldown();
            PlayerController3D harborPlayer = Object.FindAnyObjectByType<PlayerController3D>();
            Assert.IsTrue(manager.TryFindPortal("harbor_to_meadow", out IPortalRoute toMeadow));
            Assert.IsTrue(manager.TryUsePortal(toMeadow, harborPlayer.transform), "travel to Meadow should start");
            yield return WaitForScene("Meadow");
            Assert.IsNotNull(Object.FindAnyObjectByType<PlayerController3D>(), "Meadow must have a 3D player");

            Assert.AreEqual(WorldLayer.WorldA, WorldTravelState.Instance.CurrentWorld,
                "town travel must stay inside World A");
        }

        [UnityTest]
        public IEnumerator Visiting_Villager_Appears_In_Loaded_Town_Without_Duplicates_And_Returns_Home()
        {
            yield return LoadScene(TownScene);

            TownVisitService service = GameSessionHost.Session.TownVisits;
            TownTravelDirector townDirector = Object.FindAnyObjectByType<TownTravelDirector>();
            Assert.IsNotNull(townDirector, "Town must have a travel director");
            NpcTownTravel3D local = FindLocal("Town", "town_npc_2");
            Assert.IsNotNull(local, "Town NPC 2 must carry the travel component");

            string npcId = local.NpcId;
            TownVisitConfig config = townDirector.Config;

            // Force the villager onto a visit to Harbor through the Core state machine, bypassing the
            // randomized decision so the destination is deterministic.
            TownVisitState state = service.Register(npcId, "Town", 0f);
            state.Restore(TownVisitPhase.Resident, "Town", string.Empty, string.Empty, 0, 9999f);
            state.SpendDecision();
            state.BeginVisit("Harbor");
            Assert.AreEqual(TownVisitPhase.WalkingToPortal, state.Phase);
            Assert.IsTrue(service.ReportDeparted(npcId, config));
            yield return null;
            yield return null;

            Assert.IsFalse(local.gameObject.activeInHierarchy,
                "a villager away in another town must be hidden at home");

            yield return LoadScene(HarborScene);

            yield return null;
            yield return null;
            NpcTownTravel3D visitor = FindTravel(npcId);
            Assert.IsNotNull(visitor, "the visiting villager must be present in Harbor");
            Assert.AreEqual(1, CountNpcs(npcId), "a villager must never be duplicated");
            Assert.AreEqual(WorldLayer.WorldA, WorldTravelState.Instance.CurrentWorld);
            Assert.AreEqual("Harbor", SceneManager.GetActiveScene().name,
                "villager travel must not change the player's scene");
            Assert.Greater(state.SecondsRemaining, 0f, "the visitor should still be mid-visit");

            // End the visit and hand the return to the destination director.
            service.Tick(config.MaxVisitSeconds + 0.5f, "Harbor", config, new HashSet<string>());
            Assert.AreEqual(TownVisitPhase.WalkingHome, state.Phase);
            Assert.IsTrue(service.ReportArrivedHome(npcId, config));
            yield return null;
            yield return null;

            Assert.IsNull(FindTravel(npcId), "the visitor copy must leave Harbor once home");

            yield return LoadScene(TownScene);
            yield return null;
            yield return null;

            NpcTownTravel3D returned = FindLocal("Town", npcId);
            Assert.IsNotNull(returned, "the villager must be back in Town");
            Assert.IsTrue(returned.gameObject.activeInHierarchy, "the returned villager must be visible at home");
            Assert.IsTrue(service.TryGet(npcId, out TownVisitState final));
            Assert.IsTrue(final.IsAtHome);
        }

        [UnityTest]
        public IEnumerator Unvisited_Town_Still_Shows_Its_Own_Residents()
        {
            yield return LoadScene(MeadowScene);

            int residents = 0;
            foreach (NpcTownTravel3D travel in
                Object.FindObjectsByType<NpcTownTravel3D>(FindObjectsInactive.Include))
            {
                if (travel.HomeTownId == "Meadow" && travel.gameObject.activeInHierarchy)
                    residents++;
            }

            Assert.AreEqual(6, residents, "Meadow's six residents must appear when their town loads");
        }

        private static void AssertDirector(string townId)
        {
            TownTravelDirector director = Object.FindAnyObjectByType<TownTravelDirector>();
            Assert.IsNotNull(director, townId + " must have a TownTravelDirector");
            Assert.AreEqual(townId, director.TownId);
        }

        private static void AssertGate(string portalId, string destinationScene, string destinationPortalId)
        {
            PortalManager manager = PortalManager.Instance;
            Assert.IsTrue(manager.TryFindPortal(portalId, out IPortalRoute gate),
                "missing gate '" + portalId + "'");
            Assert.AreEqual(destinationScene, gate.DestinationScene);
            Assert.AreEqual(destinationPortalId, gate.DestinationPortalId);
            Assert.IsFalse(gate.ChangesWorld, "town gates must not change the active world");
        }

        private static NpcTownTravel3D FindTravel(string npcId)
        {
            foreach (NpcTownTravel3D travel in
                Object.FindObjectsByType<NpcTownTravel3D>(FindObjectsInactive.Include))
            {
                if (travel.NpcId == npcId)
                    return travel;
            }

            return null;
        }

        private static NpcTownTravel3D FindLocal(string homeTownId, string npcId)
        {
            foreach (NpcTownTravel3D travel in
                Object.FindObjectsByType<NpcTownTravel3D>(FindObjectsInactive.Include))
            {
                if (travel.HomeTownId == homeTownId && travel.NpcId == npcId)
                    return travel;
            }

            return null;
        }

        private static int CountNpcs(string npcId)
        {
            int count = 0;
            foreach (NpcController npc in
                Object.FindObjectsByType<NpcController>(FindObjectsInactive.Include))
            {
                if (npc.NpcId == npcId)
                    count++;
            }

            return count;
        }

        private static IEnumerator WaitForScene(string sceneName)
        {
            for (int i = 0; i < 100; i++)
            {
                if (SceneManager.GetActiveScene().name == sceneName)
                    yield break;
                yield return new WaitForSeconds(0.1f);
            }

            Assert.Fail("Scene '" + sceneName + "' did not load in time.");
        }

        private static IEnumerator WaitForCooldown()
        {
            yield return new WaitForSeconds(0.5f);
            yield return null;
        }

        private static IEnumerator LoadScene(string path)
        {
            AsyncOperation operation = SceneManager.LoadSceneAsync(path, LoadSceneMode.Single);
            while (operation != null && !operation.isDone)
                yield return null;
            yield return null;
            yield return null;
        }
    }
}
