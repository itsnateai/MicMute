namespace MicMute.Tests;

[TestClass]
public class HotkeyWatchTests
{
    private readonly HotkeyWatch _watch = new(0x41, 0);
    private bool Poll(bool down, bool mods = true) => _watch.Poll(down, () => mods);

    [TestMethod]
    public void OnePressActsOnceWhoeverSeesItFirst()
    {
        Assert.IsTrue(Poll(true));
        Assert.IsFalse(_watch.Hotkey());
        Assert.IsFalse(Poll(true));
        Poll(false);
        Assert.IsTrue(_watch.Hotkey());
        Assert.IsFalse(Poll(true));
    }

    [TestMethod]
    public void AQuickSecondPressCountsWhenThePollMissedTheRelease()
    {
        Assert.IsTrue(_watch.Hotkey());
        Assert.IsFalse(Poll(true));
        Assert.IsTrue(_watch.Hotkey());

        Poll(false);
        Assert.IsTrue(Poll(true));
        Assert.IsFalse(_watch.Hotkey(), "same press");
        Assert.IsTrue(_watch.Hotkey(), "next press");
    }

    [TestMethod]
    public void AKeyHeldWhenPollingStartsIsNotAPress()
    {
        _watch.StartPolling(true);
        Assert.IsFalse(Poll(true));
        Poll(false);
        Assert.IsTrue(Poll(true));
    }

    [TestMethod]
    public void WrongModifiersAreIgnored() => Assert.IsFalse(Poll(true, mods: false));
}
