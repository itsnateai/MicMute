namespace MicMute.Tests;

/// <summary>Up to 2.5.0 one hotkey served both modes. Files written then must keep working.</summary>
[TestClass]
public class ConfigHotkeyPerModeTests
{
    [TestMethod]
    public void ANewInstallTalksWithRightCtrl()
    {
        string path = Path.Combine(Path.GetTempPath(), $"micmute-test-{Guid.NewGuid():N}.ini");
        try
        {
            for (int pass = 0; pass < 2; pass++) // without a file, and with the one it writes
            {
                var config = new Config(path);
                config.Load();
                Assert.AreEqual("toggle #^+a RCtrl", $"{config.Mode} {config.ToggleHotkey} {config.PttHotkey}");
                Assert.IsTrue(config.Save());
            }
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    // files from 2.5.0 and older
    [DataRow("Mode=toggle;Hotkey=!F9", "!F9", "!F9")]
    [DataRow("Mode=push-to-talk;Hotkey=!F9", "!F9", "!F9")]
    [DataRow("Mode=push-to-talk;Hotkey=MButton", "#^+a", "MButton")] // can't work in Toggle mode
    [DataRow("Mode=push-to-talk;Hotkey=RCtrl", "#^+a", "RCtrl")]
    [DataRow("Mode=push-to-talk;Hotkey=V", "#^+a", "V")]
    [DataRow("Mode=toggle;Hotkey=XButton1", "#^+a", "XButton1")]
    [DataRow("Mode=toggle;Hotkey=V", "#^+a", "V")] // set for Push-to-Talk, then switched from the tray
    [DataRow("Mode=toggle;Hotkey=RCtrl", "#^+a", "RCtrl")]
    [DataRow("Mode=push-to-talk;Hotkey=MButton;DeafenHotkey=#^+a", "", "MButton")] // the default is taken
    [DataRow("Mode=toggle;Hotkey=V;DeafenHotkey=+^#A", "", "V")]
    [DataRow("Mode=push-to-talk;Hotkey=MButton;DeafenHotkey=^+a", "#^+a", "MButton")]
    [DataRow("Mode=toggle;Hotkey=", "", "")] // cleared on purpose
    [DataRow("Mode=toggle;Hotkey=nonsense", "nonsense", "nonsense")] // still reported, not hidden
    [DataRow("Mode=toggle", "#^+a", "#^+a")]
    // files from now on
    [DataRow("Mode=toggle;Hotkey=!F9;PttHotkey=MButton", "!F9", "MButton")]
    [DataRow("Mode=push-to-talk;Hotkey=!F9;PttHotkey=RCtrl", "!F9", "RCtrl")]
    [DataRow("Mode=toggle;Hotkey=!F9;PttHotkey=V", "!F9", "V")]
    [DataRow("Mode=push-to-talk;Hotkey=!F9;PttHotkey=", "!F9", "")]
    [DataRow("Mode=push-to-talk;Hotkey=!F9;PttHotkey=?", "!F9", "?")] // the / key, typed by hand
    [DataRow("Mode=push-to-talk;Hotkey=;PttHotkey=MButton", "", "MButton")]
    public void EachModeGetsItsHotkey(string ini, string toggle, string talk)
    {
        string path = Path.Combine(Path.GetTempPath(), $"micmute-test-{Guid.NewGuid():N}.ini");
        try
        {
            File.WriteAllText(path, "[General]\r\n" + ini.Replace(";", "\r\n") + "\r\n");
            for (int pass = 0; pass < 2; pass++) // as loaded, and after a save
            {
                var config = new Config(path);
                config.Load();
                string mode = config.Mode;
                config.Mode = "toggle";
                Assert.AreEqual(toggle, config.Hotkey);
                config.Mode = "push-to-talk";
                Assert.AreEqual(talk, config.Hotkey);
                config.Mode = mode;
                Assert.IsTrue(config.Save());
            }
        }
        finally { File.Delete(path); }
    }
}
