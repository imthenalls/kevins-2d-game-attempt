using NUnit.Framework;

namespace Game.Tests
{
    /// <summary>
    /// Guards the three-town gate naming convention: the builder authors portal ids as
    /// "&lt;fromTown&gt;_to_&lt;toTown&gt;" in lowercase, and both the runtime director and the editor
    /// builder resolve gates through this one helper. A drift between the two would silently stop
    /// villagers from finding their departure portal.
    ///
    /// Unity setup: none. Runs in EditMode with no scene.
    /// </summary>
    public class TownTravelNamingTests
    {
        [TestCase("Town", "Harbor", "town_to_harbor")]
        [TestCase("Harbor", "Town", "harbor_to_town")]
        [TestCase("Harbor", "Meadow", "harbor_to_meadow")]
        [TestCase("Meadow", "Harbor", "meadow_to_harbor")]
        [TestCase("Town", "Meadow", "town_to_meadow")]
        [TestCase("Meadow", "Town", "meadow_to_town")]
        public void Gate_Id_Is_Lowercase_From_To(string from, string to, string expected)
        {
            Assert.AreEqual(expected, TownTravelDirector.GateId(from, to));
        }

        [Test]
        public void Gate_Id_Is_Symmetric_When_Direction_Reverses()
        {
            Assert.AreNotEqual(
                TownTravelDirector.GateId("Town", "Harbor"),
                TownTravelDirector.GateId("Harbor", "Town"));
        }
    }
}
