namespace MicMute.Tests;

[TestClass]
public class PickTargetsTests
{
    private static string Pick(string chosen, bool active, string def, string comms) =>
        string.Join(",", AudioManager.PickTargets(chosen, active, def, comms));

    [TestMethod]
    [DataRow("", false, "A", "A", "A")]     // one default for everything
    [DataRow("", false, "A", "B", "A,B")]   // separate calls default: control both
    [DataRow("", false, "", "B", "B")]
    [DataRow("", false, "", "", "")]        // no mic at all
    [DataRow("C", true, "A", "B", "C")]     // chosen mic is the only one touched
    [DataRow("C", false, "A", "B", "A,B")]  // chosen mic unplugged: defaults stand in
    [DataRow("C", false, "", "", "")]
    public void PicksTheRightMics(string chosen, bool active, string def, string comms, string expected) =>
        Assert.AreEqual(expected, Pick(chosen, active, def, comms));
}
