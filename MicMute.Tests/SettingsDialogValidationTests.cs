namespace MicMute.Tests;

[TestClass]
public class SettingsDialogValidationTests
{
    // These tests pin the CALL SITES (not just the helper). If a future change
    // removes Config.SanitizePath(...) from ValidateCustomFile, the function
    // would fall through to FileInfo / new Icon(...) on the UNC path, return
    // a different error message (or hang on SMB), and these tests would fail.
    //
    // Without this layer, the existing ConfigSanitizePathTests would still pass
    // on a regression that silently re-introduced the NTLM-leak gap from the
    // 2026-04-25 audit (P1+P2). The exact regression class flagged by the
    // verifier as "tests pin the helper but not the wiring."

    [TestMethod]
    public void ValidateCustomFile_UncBackslash_HardFailsWithSecurityMessage()
    {
        var (hardFail, message) = SettingsDialog.ValidateCustomFile(
            @"\\evil-server\share\icon.ico", ".ico");
        Assert.IsTrue(hardFail, "UNC backslash path must hard-fail");
        Assert.IsNotNull(message);
        Assert.IsTrue(message.Contains("Network paths"),
            $"Expected 'Network paths' in error message; got: {message}");
    }

    [TestMethod]
    public void ValidateCustomFile_UncForwardSlash_HardFailsWithSecurityMessage()
    {
        var (hardFail, message) = SettingsDialog.ValidateCustomFile(
            "//evil-server/share/icon.ico", ".ico");
        Assert.IsTrue(hardFail, "UNC forward-slash variant must hard-fail");
        Assert.IsNotNull(message);
        Assert.IsTrue(message.Contains("Network paths"),
            $"Expected 'Network paths' in error message; got: {message}");
    }

    [TestMethod]
    public void ValidateCustomFile_FileScheme_HardFailsWithSecurityMessage()
    {
        var (hardFail, message) = SettingsDialog.ValidateCustomFile(
            "file://evil-server/share/icon.ico", ".ico");
        Assert.IsTrue(hardFail, "file:// scheme must hard-fail");
        Assert.IsNotNull(message);
        Assert.IsTrue(message.Contains("Network paths"),
            $"Expected 'Network paths' in error message; got: {message}");
    }

    [TestMethod]
    public void ValidateCustomFile_UncWav_HardFailsWithSecurityMessage()
    {
        // Same gate must apply to .wav files (PlaySound on UNC also leaks).
        var (hardFail, message) = SettingsDialog.ValidateCustomFile(
            @"\\evil-server\share\beep.wav", ".wav");
        Assert.IsTrue(hardFail, "UNC .wav path must hard-fail");
        Assert.IsNotNull(message);
        Assert.IsTrue(message.Contains("Network paths"),
            $"Expected 'Network paths' in error message; got: {message}");
    }

    [TestMethod]
    public void ValidateCustomFile_LocalNonexistentPath_FailsWithDifferentMessage()
    {
        // Pin that LOCAL paths get past SanitizePath into the existing validation —
        // if SanitizePath were broadened to reject all paths, this test would fail
        // with the security message instead of the existence message.
        var (hardFail, message) = SettingsDialog.ValidateCustomFile(
            @"C:\definitely-does-not-exist-" + System.Guid.NewGuid().ToString("N") + ".ico",
            ".ico");
        Assert.IsTrue(hardFail, "Missing local file must hard-fail");
        Assert.IsNotNull(message);
        Assert.IsFalse(message.Contains("Network paths"),
            $"Local missing path should NOT trigger network-paths message; got: {message}");
    }

    [TestMethod]
    public void Help_NamesOnlyMenuItemsThatExist()
    {
        string help = (string)typeof(HelpWindow).GetField("s_helpText",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        Assert.IsFalse(help.Contains("Change Hotkey"), "there is no such menu item");
        StringAssert.Contains(help, "Settings… → Hotkeys");
    }

    [TestMethod]
    public void Settings_OpensCenteredAtItsFinalSize()
    {
        // WinForms centers with the size the window has before OnLoad fits it to its content, so at
        // 150% on a 1080p screen its lower edge opened below the screen.
        int above = -1, below = -1;
        System.Exception? failure = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                string ini = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"micmute-test-{System.Guid.NewGuid():N}.ini");
                using var dialog = new SettingsDialog(new Config(ini), () => { });
                _ = dialog.Handle; // never shown, so it can't take the focus from whoever is at the PC
                typeof(SettingsDialog).GetMethod("OnLoad", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(dialog, new object[] { System.EventArgs.Empty });
                var area = System.Windows.Forms.Screen.FromControl(dialog).WorkingArea;
                above = dialog.Top - area.Top;
                below = area.Bottom - dialog.Bottom;
            }
            catch (System.Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.IsNull(failure, failure?.ToString());
        Assert.IsTrue(above >= 0 && System.Math.Abs(above - below) <= 2,
            $"The window must be centered at its final size: {above}px above it, {below}px below it.");
    }

    [TestMethod]
    [DataRow("Toggle Mute", true)]
    [DataRow("Toggle Mute", false)]
    [DataRow("Deafen Mute", true)]
    [DataRow("Deafen Mute", false)]
    public void HotkeyBox_RefusalFitsInTheBox(string cell, bool mouse)
    {
        // The box is narrow and a TextBox cuts off what doesn't fit, so a long refusal can't be read.
        string shown = "", before = "", after = "";
        int textWidth = -1, boxWidth = -1;
        System.Exception? failure = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                string ini = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"micmute-test-{System.Guid.NewGuid():N}.ini");
                using var dialog = new SettingsDialog(new Config(ini) { Mode = "toggle" }, () => { });
                _ = dialog.Handle; // never shown, so it can't take the focus from whoever is at the PC
                const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(SettingsDialog).GetMethod("OnLoad", Any)!.Invoke(dialog, new object[] { System.EventArgs.Empty });

                var box = Descendants(dialog).OfType<System.Windows.Forms.Label>().Single(l => l.Text == cell)
                    .Parent!.Controls.OfType<System.Windows.Forms.TextBox>().Single();
                void Raise(string handler, System.EventArgs e) =>
                    typeof(System.Windows.Forms.Control).GetMethod(handler, Any)!.Invoke(box, new object[] { e });
                before = box.Text;
                Raise("OnEnter", System.EventArgs.Empty); // starts the capture
                for (int press = 0; press < 2; press++) // the second one while the first message is still up
                {
                    if (mouse)
                        Raise("OnMouseDown", new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.XButton1, 1, 5, 5, 0));
                    else
                        Raise("OnKeyDown", new System.Windows.Forms.KeyEventArgs(System.Windows.Forms.Keys.ControlKey));
                }

                shown = box.Text;
                Assert.AreNotEqual(before, shown, "the press must be refused with a message");
                textWidth = System.Windows.Forms.TextRenderer.MeasureText(shown, box.Font, System.Drawing.Size.Empty,
                    System.Windows.Forms.TextFormatFlags.NoPadding | System.Windows.Forms.TextFormatFlags.SingleLine).Width;
                boxWidth = box.ClientSize.Width;

                // Let the message run out.
                var timers = (System.Collections.IEnumerable)typeof(SettingsDialog).GetField("_activeRejectTimers", Any)!.GetValue(dialog)!;
                var timer = timers.Cast<System.Windows.Forms.Timer>().Single();
                typeof(System.Windows.Forms.Timer).GetMethod("OnTick", Any)!.Invoke(timer, new object[] { System.EventArgs.Empty });
                after = box.Text;
            }
            catch (System.Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.IsNull(failure, failure?.ToString());
        Assert.IsTrue(textWidth + 4 <= boxWidth, $"'{shown}' is {textWidth}px wide, the box only {boxWidth}px.");
        Assert.AreEqual(before, after, "the hotkey must come back when the message runs out");
    }

    private static System.Collections.Generic.IEnumerable<System.Windows.Forms.Control> Descendants(System.Windows.Forms.Control root) =>
        root.Controls.Cast<System.Windows.Forms.Control>().SelectMany(c => Descendants(c).Prepend(c));
}
