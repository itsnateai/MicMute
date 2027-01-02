using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace MicMute.Tests;

/// <summary>
/// Runs the real tray app with fake mics and speakers, on a hidden desktop so no
/// icon or bubble shows up on the screen of whoever runs the tests.
/// </summary>
[TestClass]
[DoNotParallelize]
public class TrayAppTests
{
    protected virtual bool HandlesDieWhenUnplugged => false;

    [TestInitialize]
    public void SetUpMics() => _a.DiesWhenUnplugged = _b.DiesWhenUnplugged = HandlesDieWhenUnplugged;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktop(string name, nint device, nint devmode, int flags, uint access, nint security);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadDesktop(nint desktop);

    private static readonly nint HiddenDesktop = CreateDesktop("MicMuteTests", 0, 0, 0, 0x10000000 /*GENERIC_ALL*/, 0);

    private readonly FakeMic _a = new("A"), _b = new("B");

    private sealed class App(TrayApp app, FakeWindows windows)
    {
        public readonly FakeWindows Windows = windows;
        private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Instance;
        private void Call(string method, params object?[] args) =>
            typeof(TrayApp).GetMethod(method, Any)!.Invoke(app, args);
        private object? Get(string field) => typeof(TrayApp).GetField(field, Any)!.GetValue(app);

        public void Press() => Call("ToggleMute");
        public void Deafen() => Call("ToggleDeafen");
        public void Tick(int times = 1) { for (int i = 0; i < times; i++) Call("OnSyncTick", null, EventArgs.Empty); }
        public void LeftClick() => Call("HandleUserToggleClick");
        public void Talk(bool keyDown)
        {
            typeof(TrayApp).GetField("_pttUniversalDown", Any)!.SetValue(app, keyDown);
            Call("SetMuteState", !keyDown, true);
        }
        public void MiddleClick() => Call("OnTrayMouseClick", null, new MouseEventArgs(MouseButtons.Middle, 1, 0, 0, 0));
        public void Reinit() => Call("ReinitMic");
        public void Pick(string id) => Call("SelectDevice", id);
        public void Exit() => Call("ExitApplication");
        public bool SavedAsMuted => ((Config)Get("_config")!).LastMuteState;
        public bool IconMuted => (bool)Get("_muted")!;
        public string Tooltip => ((NotifyIcon)Get("_trayIcon")!).Text;
        public string Bubble => (string?)typeof(OsdForm).GetField("_customText", Any)!.GetValue(Get("_osdForm")) ?? "";
        public string Pinned => (string?)typeof(OsdForm).GetField("_pinnedText", Any)!.GetValue(Get("_osdForm")) ?? "";
        public Config Settings => (Config)Get("_config")!;

        // The real Settings window, opened the way the tray menu does it.
        public SettingsDialog Dialog => (SettingsDialog)Get("_settingsDialog")!;
        public void OpenSettings() { Call("ShowSettingsDialog"); Application.DoEvents(); }
        public void ApplySettings() => typeof(SettingsDialog).GetMethod("ApplySettings", Any)!.Invoke(Dialog, null);
        public void Click(string button) => All(Dialog).OfType<Button>().Single(b => b.Text == button).PerformClick();
        public bool Recording => typeof(SettingsDialog).GetField("_capturingCancel", Any)!.GetValue(Dialog) != null;
        public ComboBox ModeBox => (ComboBox)typeof(SettingsDialog).GetField("_ddlMode", Any)!.GetValue(Dialog)!;
        public TextBox HotkeyBox(string label) => All(Dialog).OfType<Label>().Single(l => l.Text == label).Parent!.Controls.OfType<TextBox>().Single();
        public static void Raise(Control on, string handler, EventArgs e) => typeof(Control).GetMethod(handler, Any)!.Invoke(on, [e]);
        private static IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(c => All(c).Prepend(c));
        public void SwitchMode(string mode) => Call("SetMode", mode);

        public void IndicatorOption(Action<Config> change) => Call("SetIndicatorOption", change);
        public void MoveIndicator() => Call("ToggleIndicatorEditMode");
        public void RightClickIndicator() => typeof(IndicatorForm).GetMethod("OnMouseDown", Any)!
            .Invoke(Get("_indicator"), [new MouseEventArgs(MouseButtons.Right, 1, 0, 0, 0)]);
        public bool IndicatorHotkey => (bool)Get("_indicatorHotkeyRegistered")!;
        public string[] IndicatorMenu => [.. ((ContextMenuStrip)Get("_trayMenu")!).Items.OfType<ToolStripMenuItem>()
            .Single(i => i.Text == "Status Indicator").DropDownItems.OfType<ToolStripMenuItem>().Select(i => i.Text!)];

        /// <summary>The auto-mute check, with the last key or mouse input this long ago.</summary>
        public void IdleCheck(int idleSeconds, int sinceWarningSeconds = 0)
        {
            uint now = unchecked((uint)Environment.TickCount);
            typeof(TrayApp).GetField("_lastInputTick", Any)!.SetValue(app, () => (uint?)unchecked(now - (uint)idleSeconds * 1000));
            if (sinceWarningSeconds > 0)
                typeof(TrayApp).GetField("_autoMuteWarnedTick", Any)!.SetValue(app, unchecked(now - (uint)sinceWarningSeconds * 1000));
            Call("OnAutoMuteTick", null, EventArgs.Empty);
        }
        public bool HotkeyPolling => Get("_pttUniversalTimer") is System.Windows.Forms.Timer { Enabled: true };
    }

    private static Mutex TakeHotkey(out string hotkey)
    {
        long giveUp = Environment.TickCount64 + 60_000;
        for (int key = 24; ; key = key == 13 ? 24 : key - 1)
        {
            Assert.IsTrue(Environment.TickCount64 < giveUp, "other programs hold all of Ctrl+Alt+Shift+F13 to F24");
            hotkey = "^!+F" + key;
            var turn = new Mutex(false, "MicMuteTests-F" + key);
            bool ours;
            try { ours = turn.WaitOne(50); }
            catch (AbandonedMutexException) { ours = true; }
            if (ours)
            {
                // Another program on this PC may have it.
                Assert.IsTrue(Config.ParseHotkey(hotkey, out uint mods, out uint vk));
                if (NativeMethods.RegisterHotKey(0, 1, mods, vk))
                {
                    NativeMethods.UnregisterHotKey(0, 1);
                    return turn;
                }
                turn.ReleaseMutex();
            }
            turn.Dispose();
        }
    }

    private readonly string _record = Path.Combine(Path.GetTempPath(), $"micmute-test-{Guid.NewGuid():N}.txt");

    [TestCleanup]
    public void DeleteTheRecord()
    {
        File.Delete(_record);
        File.Delete(_record + ".tmp"); // left by a save that was made to fail
    }

    // Each call is one session, from launch to a crash unless the test calls Exit.
    private void Run(string ini, Action<App> test)
    {
        string path = Path.Combine(Path.GetTempPath(), $"micmute-test-{Guid.NewGuid():N}.ini");
        // A hotkey nobody uses. Hotkeys are shared by the whole machine, so runs that
        // overlap each take a different one.
        using var turn = TakeHotkey(out string hotkey);
        File.WriteAllText(path, $"[General]\r\nHotkey={hotkey}\r\n" + ini.Replace("{hotkey}", hotkey).Replace(";", "\r\n") + "\r\n");
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Assert.IsTrue(HiddenDesktop != 0 && SetThreadDesktop(HiddenDesktop), "no hidden desktop");
                var windows = new FakeWindows(_a, _b);
                using var app = new TrayApp(new Config(path), new AudioManager(windows), new MuteRecord(_record));
                _ = app.Handle; // registers the hotkey
                test(new App(app, windows));
            }
            catch (Exception ex) { error = (ex as TargetInvocationException)?.InnerException ?? ex; }
        });
        thread.SetApartmentState(ApartmentState.MTA); // STA creates a window first, which pins the desktop
        thread.Start();
        bool finished = thread.Join(20_000);
        turn.ReleaseMutex();
        File.Delete(path);
        Assert.IsTrue(finished, "timed out");
        if (error != null) throw new AssertFailedException(error.ToString());
        Assert.AreEqual(0, _a.OpenHandles + _b.OpenHandles, "leaked handles");
    }

    [TestMethod]
    public void UndeafenPutsTheMicBackAsItWas() => Run("Mode=toggle", app =>
    {
        app.Deafen();
        Assert.IsTrue(_a.Muted && app.Windows.SpeakersMuted);
        app.Deafen();
        Assert.IsFalse(_a.Muted || app.Windows.SpeakersMuted, "was live before");

        app.Press();
        Assert.IsTrue(_a.Muted);
        app.Deafen();
        app.Deafen();
        Assert.IsTrue(_a.Muted, "was muted before, so it must not go live");
        Assert.IsFalse(app.Windows.SpeakersMuted);
        StringAssert.Contains(app.Bubble, "still muted");
    });

    [TestMethod]
    public void UndeafenInPushToTalkLeavesTheMicOff() => Run("Mode=push-to-talk", app =>
    {
        Assert.IsTrue(_a.Muted, "starts muted");
        app.Deafen();
        app.Deafen();
        Assert.IsTrue(_a.Muted);
        Assert.IsTrue(app.IconMuted);
    });

    [TestMethod]
    public void UndeafenKeepsStickyPushToTalkOpen() => Run("Mode=push-to-talk", app =>
    {
        app.LeftClick();
        Assert.IsFalse(_a.Muted);
        StringAssert.Contains(app.Pinned, "listening");
        app.Deafen();
        Assert.IsTrue(_a.Muted);
        Assert.AreEqual("", app.Pinned, "must not say it is listening");
        app.Deafen();
        Assert.IsFalse(_a.Muted);
        StringAssert.Contains(app.Pinned, "listening");
    });

    [TestMethod]
    public void DeafenSaysSoWhenAMicCannotBeMuted() => Run("DeviceId=*;OSD_WhileMuted=1", app =>
    {
        _b.RefusesOpen = true;
        app.Reinit();
        app.Deafen();
        Assert.IsTrue(_a.Muted && app.Windows.SpeakersMuted);
        StringAssert.Contains(app.Bubble, "can't mute Mic B");
        StringAssert.Contains(app.Pinned, "except Mic B");
        StringAssert.Contains(app.Tooltip, "may be live");
    });

    [TestMethod]
    public void AnAbortedDeafenChangesNothingLater() => Run("", app =>
    {
        _a.IgnoresMute = true;
        app.Deafen();
        StringAssert.Contains(app.Bubble, "aborted");
        _a.IgnoresMute = false;
        app.Tick(3);
        Assert.IsFalse(_a.Muted || app.Windows.SpeakersMuted);
    });

    [TestMethod]
    public void UndeafenRestoresEachMicSeparately()
    {
        _b.Muted = true;
        Run("DeviceId=*", app =>
        {
            app.Deafen();
            Assert.IsTrue(_a.Muted && _b.Muted);
            app.Deafen();
            Assert.IsFalse(_a.Muted);
            Assert.IsTrue(_b.Muted, "was muted before");
        });
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void UndeafenAfterSwitchingMicUsesTheNewMicsOwnState(bool newMicWasMuted)
    {
        _b.Muted = newMicWasMuted;
        Run("", app =>
        {
            app.Deafen();
            app.Pick("B");
            Assert.IsTrue(_b.Muted);
            app.Deafen();
            Assert.AreEqual(newMicWasMuted, _b.Muted);
            Assert.AreEqual(newMicWasMuted, app.IconMuted);
        });
    }

    [TestMethod]
    public void MutingByHandWhileDeafenedOutlastsTheDeafen() => Run("MuteLock=1", app =>
    {
        app.Deafen();
        app.Press();
        app.Press();
        _a.Muted = false; // another app, and Mute Lock mutes it again
        app.Tick();
        Assert.IsTrue(_a.Muted);
        app.Deafen();
        Assert.IsTrue(_a.Muted);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SwitchingToALiveMicWhileDeafenedKeepsTheUserMuted(bool mutedByHandWhileDeafened) => Run("", app =>
    {
        if (!mutedByHandWhileDeafened) app.Press();
        app.Deafen();
        if (mutedByHandWhileDeafened) { app.Press(); app.Press(); }
        app.Pick("B");
        app.Deafen();
        Assert.IsTrue(_b.Muted && app.IconMuted);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AMuteByHandWhileDeafenedThatFailsAtFirstStillSticks(bool undeafenBeforeItWorks) => Run("", app =>
    {
        app.Deafen();
        app.Press(); // live again
        _a.IgnoresMute = true;
        app.Press(); // mute, which fails
        if (undeafenBeforeItWorks) app.Deafen();
        _a.IgnoresMute = false;
        app.Tick();
        if (!undeafenBeforeItWorks) app.Deafen();
        Assert.IsTrue(_a.Muted && app.IconMuted);
    });

    [TestMethod]
    [DataRow("")]
    [DataRow("DeviceId=*")]
    [DataRow("DeviceId=A")]
    public void AHeadsetThatDropsOutWhileDeafenedComesBackLive(string ini) => Run(ini, app =>
    {
        app.Deafen();
        _a.Plugged = false;
        app.Windows.Default = app.Windows.Calls = "B";
        app.Tick(3);
        Assert.IsTrue(_b.Muted && app.IconMuted);
        _a.Plugged = true;
        app.Windows.Default = app.Windows.Calls = "A";
        app.Tick();
        Assert.IsTrue(_a.Muted && app.IconMuted, "still deafened");
        app.Deafen();
        Assert.IsFalse(_a.Muted || _b.Muted || app.IconMuted);
    });

    [TestMethod]
    public void AHeadsetMutedBeforeTheDeafenStaysMutedAfterDroppingOut()
    {
        _a.Muted = true;
        Run("DeviceId=*", app =>
        {
            app.Deafen();
            _a.Plugged = false;
            app.Tick(3);
            _a.Plugged = true;
            app.Tick();
            app.Deafen();
            Assert.IsTrue(_a.Muted);
            Assert.IsFalse(_b.Muted);
        });
    }

    private void Unplug(App app, FakeMic mic, string newDefault)
    {
        mic.Plugged = false;
        app.Windows.Default = app.Windows.Calls = newDefault;
        app.Tick();
    }

    private void PlugIn(App app, FakeMic mic, bool asDefault)
    {
        mic.Plugged = true;
        if (asDefault) app.Windows.Default = app.Windows.Calls = mic.Id;
        app.Tick();
    }

    [TestMethod]
    [DataRow("", true)]
    [DataRow("", false)]
    [DataRow("DeviceId=*", true)]
    [DataRow("DeviceId=A", false)]
    public void AHeadsetUnpluggedDuringUndeafenComesBackLive(string ini, bool asDefault) => Run(ini, app =>
    {
        app.Deafen();
        Unplug(app, _a, "B");
        app.Deafen();
        Assert.IsTrue(!_b.Muted && _a.Muted);
        app.Tick(3);
        PlugIn(app, _a, asDefault);
        Assert.IsFalse(_a.Muted || _b.Muted || app.IconMuted);
        _a.Muted = true; // another app, later on: only brought back once
        app.Tick(2);
        Assert.IsTrue(_a.Muted);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AHeadsetUnpluggedDuringUndeafenStaysMutedIfTheUserMutesMeanwhile(bool unmuteAgain) => Run("", app =>
    {
        app.Deafen();
        Unplug(app, _a, "B");
        app.Deafen();
        app.Press();
        if (unmuteAgain) app.Press();
        PlugIn(app, _a, asDefault: true);
        Assert.IsTrue(_a.Muted && app.IconMuted);
    });

    [TestMethod]
    public void AHeadsetComingBackNeverGoesLiveWhileTheIconSaysMuted() => Run("", app =>
    {
        app.Deafen();
        Unplug(app, _a, "B");
        app.Deafen();
        _b.Muted = true; // another app
        app.Tick();
        PlugIn(app, _a, asDefault: false);
        Assert.IsTrue(_a.Muted && _b.Muted && app.IconMuted);
        PlugIn(app, _a, asDefault: true);
        Assert.IsTrue(_a.Muted && app.IconMuted);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AHeadsetBroughtBackFollowsTheNextMuteUnlessTheUserSwitchedAwayFromIt(bool switchedAway) => Run("", app =>
    {
        app.Deafen();
        if (switchedAway) app.Pick("B");
        else Unplug(app, _a, "B");
        app.Deafen();
        PlugIn(app, _a, asDefault: false);
        Assert.IsFalse(_a.Muted || _b.Muted);
        app.Press();
        Assert.IsTrue(_b.Muted && app.IconMuted);
        Assert.AreEqual(!switchedAway, _a.Muted);
    });

    [TestMethod]
    public void AHeadsetIsNotBroughtBackJustAfterAnotherAppMutedTheMicInUse() => Run("", app =>
    {
        app.Deafen();
        Unplug(app, _a, "B");
        app.Deafen();
        _b.Muted = true; // another app, in the same second
        PlugIn(app, _a, asDefault: false);
        Assert.IsTrue(_a.Muted && app.IconMuted);
        _b.Muted = false;
        app.Tick(2);
        Assert.IsFalse(_a.Muted || app.IconMuted);
    });

    [TestMethod]
    [DataRow("DeviceId=A")]
    [DataRow("DeviceId=*")]
    [DataRow("DeviceId=A;MuteLock=1")]
    public void EverythingWorksWhileALiveHeadsetIsUnplugged(string ini) => Run(ini, app =>
    {
        Unplug(app, _a, "B");
        for (int i = 0; i < 2; i++)
        {
            app.Deafen();
            StringAssert.StartsWith(app.Bubble, "DEAFENED");
            Assert.IsTrue(_b.Muted && app.IconMuted && app.Windows.SpeakersMuted);
            app.Tick(4);
            Assert.IsFalse(app.Tooltip.Contains("may be live") || app.Bubble.Contains("may be live"), app.Bubble);
            app.Deafen();
            StringAssert.Contains(app.Bubble, "restored");
            Assert.IsFalse(_b.Muted || app.IconMuted || app.Windows.SpeakersMuted);
            app.Press();
            app.Tick(4);
            Assert.IsTrue(_b.Muted && app.IconMuted);
            Assert.IsFalse(app.Tooltip.Contains("may be live") || app.Bubble.Contains("may be live"), app.Bubble);
            app.Press();
            Assert.IsFalse(_b.Muted || app.IconMuted);
        }
    });

    [TestMethod]
    public void NothingIsReportedAsFailedWhileADeafenedHeadsetIsAway() => Run("DeviceId=A", app =>
    {
        app.Deafen();
        Unplug(app, _a, "B");
        app.Deafen();
        StringAssert.Contains(app.Bubble, "restored");
        app.Tick(5);
        Assert.IsFalse(app.Bubble.Contains("Couldn't"), app.Bubble);
        PlugIn(app, _a, asDefault: false);
        Assert.IsFalse(_a.Muted || _b.Muted || app.IconMuted);
    });

    [TestMethod]
    [DataRow("")]
    [DataRow("DeviceId=*")]
    public void AHeadsetUnpluggedJustBeforeUndeafenComesBackLive(string ini) => Run(ini, app =>
    {
        app.Deafen();
        _a.Plugged = false;
        app.Windows.Default = app.Windows.Calls = "B";
        app.Deafen(); // before the next tick has noticed
        app.Tick(2);
        PlugIn(app, _a, asDefault: true);
        Assert.IsFalse(_a.Muted || _b.Muted || app.IconMuted);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AHeadsetWaitsWhileTheMicStandingInIsMuted(bool deafenTwice)
    {
        _b.Muted = !deafenTwice; // on purpose, in Windows
        Run("", app =>
        {
            app.Deafen();
            Unplug(app, _a, "B");
            app.Deafen();
            if (deafenTwice)
            {
                _b.Muted = true;
                app.Tick();
                app.Deafen();
                app.Deafen();
            }
            PlugIn(app, _a, asDefault: false);
            Assert.IsTrue(_a.Muted && _b.Muted && app.IconMuted, "never live behind a muted icon");
            _b.Muted = false;
            app.Tick(2);
            Assert.IsFalse(_a.Muted || app.IconMuted);
        });
    }

    [TestMethod]
    public void AHeadsetPluggedInAsTheMainMicStaysMutedIfTheIconSaidMuted() => Run("", app =>
    {
        app.Deafen();
        Unplug(app, _a, "B");
        app.Deafen();
        _b.Muted = true; // another app
        app.Tick();
        app.Deafen();
        PlugIn(app, _a, asDefault: true);
        app.Deafen();
        app.Tick(2);
        Assert.IsTrue(_a.Muted && app.IconMuted);
        app.Press();
        Assert.IsFalse(_a.Muted || app.IconMuted);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AHeadsetThatWasLiveWhenUnpluggedIsMutedOnReturnIfTheUserMutedMeanwhile(bool deafen) => Run("", app =>
    {
        Unplug(app, _a, "B");
        if (deafen) app.Deafen(); else app.Press();
        app.Tick(3);
        PlugIn(app, _a, asDefault: false);
        Assert.IsTrue(_a.Muted && _b.Muted && app.IconMuted, "live behind a muted icon");
        if (deafen) app.Deafen(); else app.Press();
        Assert.IsFalse(_a.Muted || _b.Muted || app.IconMuted);

        Unplug(app, _a, "B");
        app.Press();
        app.Press();
        PlugIn(app, _a, asDefault: false);
        app.Tick(2);
        Assert.IsFalse(_a.Muted, "the user isn't muted any more");
    });

    [TestMethod]
    public void AHotkeyPressMeansUnmuteWhileAnUndeafenIsStillFinishing() => Run("", app =>
    {
        app.Deafen();
        _a.IgnoresMute = true;
        app.Deafen();
        StringAssert.Contains(app.Bubble, "unmute failed");
        Assert.IsTrue(app.IconMuted);
        _a.IgnoresMute = false;
        app.Press();
        Assert.IsFalse(_a.Muted || app.IconMuted);
    });

    [TestMethod]
    public void AMicThatGoesLiveLateSaysSoAndIsSavedAsLive() => Run("StartMuted=last", app =>
    {
        app.Deafen();
        _a.IgnoresMute = true;
        app.Deafen();
        Assert.IsTrue(app.IconMuted && app.SavedAsMuted);
        _a.IgnoresMute = false;
        app.Tick();
        Assert.IsFalse(_a.Muted || app.IconMuted || app.SavedAsMuted);
        StringAssert.Contains(app.Bubble, "live again");
    });

    [TestMethod]
    public void AMicThatRefusesToUnmuteDoesNotGoLiveMuchLater() => Run("", app =>
    {
        app.Deafen();
        _a.IgnoresMute = true;
        app.Deafen();
        app.Tick(5);
        StringAssert.Contains(app.Bubble, "Couldn't unmute");
        _a.IgnoresMute = false;
        app.Tick(5);
        Assert.IsTrue(_a.Muted && app.IconMuted, "by now the user may rely on it");
        app.Press();
        Assert.IsFalse(_a.Muted || app.IconMuted);
    });

    [TestMethod]
    public void MuteLockStillGuardsAnEarlierMicWhileTheOneInUseWontUnmute() => Run("MuteLock=1", app =>
    {
        app.Windows.Default = app.Windows.Calls = "B";
        app.Tick();
        app.Windows.Default = app.Windows.Calls = "A";
        app.Tick();
        app.Deafen();
        Assert.IsTrue(_a.Muted && _b.Muted);
        _a.IgnoresMute = true;
        app.Deafen();
        _b.Muted = false; // another app
        app.Tick(4);
        Assert.IsTrue(_b.Muted && app.IconMuted);
    });

    [TestMethod]
    public void MuteLockDoesNotLetAWaitingHeadsetSlipThrough()
    {
        _b.Muted = true;
        Run("MuteLock=1", app =>
        {
            app.Deafen();
            Unplug(app, _a, "B");
            app.Deafen();
            PlugIn(app, _a, asDefault: false);
            Assert.IsTrue(_a.Muted && app.IconMuted);
            bool wentLive = false;
            _a.OnChange += _ => wentLive |= !_a.Muted;
            _b.Muted = false; // another app
            app.Tick(4);
            Assert.IsTrue(_a.Muted && _b.Muted && app.IconMuted);
            Assert.IsFalse(wentLive);
        });
    }

    [TestMethod]
    public void MuteLockDoesNotUndoAHeadsetComingBackLate() => Run("MuteLock=1", app =>
    {
        app.Deafen();
        Unplug(app, _a, "B");
        app.Deafen();
        _a.IgnoresMute = true;
        PlugIn(app, _a, asDefault: true);
        app.Tick();
        Assert.IsTrue(app.IconMuted);
        _a.IgnoresMute = false; // before the third and last try
        app.Tick(3);
        Assert.IsFalse(_a.Muted || _b.Muted || app.IconMuted);
    });

    [TestMethod]
    public void ADefaultHeadsetComesBackLiveWhenTheCallsMicStoodIn() => Run("", app =>
    {
        app.Windows.Calls = "B";
        app.Tick();
        app.Deafen();
        _a.Plugged = false; // still named as the default, so it can't be opened
        app.Tick();
        app.Deafen(); // within a second of that
        PlugIn(app, _a, asDefault: false);
        Assert.IsFalse(_a.Muted || _b.Muted || app.IconMuted);
    });

    [TestMethod]
    public void AHeadsetThatWontUnmuteAtFirstIsTriedAgain() => Run("", app =>
    {
        app.Deafen();
        Unplug(app, _a, "B");
        app.Deafen();
        _a.IgnoresMute = true;
        PlugIn(app, _a, asDefault: false);
        app.Tick();
        _a.IgnoresMute = false; // it needed a moment
        app.Tick();
        Assert.IsFalse(_a.Muted);
    });

    [TestMethod]
    public void DeafeningAgainWhileTheHeadsetIsAwayStillRemembersIt() => Run("", app =>
    {
        app.Deafen();
        Unplug(app, _a, "B");
        app.Deafen();
        app.Deafen();
        PlugIn(app, _a, asDefault: true);
        Assert.IsTrue(_a.Muted && app.IconMuted, "deafened");
        app.Deafen();
        Assert.IsFalse(_a.Muted || _b.Muted || app.IconMuted);
    });

    [TestMethod]
    public void InPushToTalkAHeadsetThatComesBackStaysOff() => Run("Mode=push-to-talk", app =>
    {
        app.LeftClick(); // held open
        app.Deafen();
        Unplug(app, _a, "B");
        app.Deafen();
        app.LeftClick();
        PlugIn(app, _a, asDefault: false);
        Assert.IsTrue(_a.Muted);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void UndeafenAfterSwitchingMicAlsoBringsBackTheFirstOne(bool newMicWasMuted)
    {
        _b.Muted = newMicWasMuted;
        Run("", app =>
        {
            app.Deafen();
            app.Pick("B");
            app.Deafen();
            Assert.AreEqual(newMicWasMuted, _b.Muted);
            Assert.AreEqual(newMicWasMuted, _a.Muted, "not live while the icon says muted");
        });
    }

    [TestMethod]
    public void UndeafenAfterSwitchingMicLeavesAMuteAnotherAppMade()
    {
        _a.Muted = true;
        Run("", app =>
        {
            _a.Muted = false;
            app.Tick();
            _a.AnotherAppMutesFirst = true;
            app.Deafen();
            app.Pick("B");
            app.Deafen();
            Assert.IsTrue(_a.Muted && !_b.Muted);
        });
    }

    [TestMethod]
    public void SwitchingMicAwayAndBackWhileDeafenedStillUndeafens() => Run("", app =>
    {
        app.Deafen();
        app.Pick("B");
        app.Pick("A");
        Assert.IsTrue(_a.Muted);
        app.Deafen();
        Assert.IsFalse(_a.Muted || app.IconMuted);
    });

    [TestMethod]
    public void UndeafenKeepsRetryingAMuteTheUserMadeBeforeTheDeafen() => Run("MuteLock=1", app =>
    {
        app.Press();
        app.Deafen();
        _a.Muted = false; // another app, and it won't mute again
        _a.IgnoresMute = true;
        app.Tick(4);
        app.Deafen();
        _a.IgnoresMute = false;
        app.Tick();
        Assert.IsTrue(_a.Muted && app.IconMuted);
    });

    [TestMethod]
    public void UndeafenKeepsRetryingTheMicInUseWhoeverMutedTheLastOne()
    {
        _a.Muted = true; // since before MicMute started
        Run("", app =>
        {
            app.Deafen();
            _b.IgnoresMute = true;
            app.Windows.Default = app.Windows.Calls = "B";
            app.Tick();
            Assert.IsFalse(app.IconMuted);
            app.Deafen();
            _b.IgnoresMute = false;
            app.Tick();
            Assert.IsTrue(_b.Muted && app.IconMuted);
        });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AnAbortedDeafenDoesNotLaterMuteAnEarlierMicNobodyAskedFor(bool askedButSinceUnmuted)
    {
        _b.Muted = true; // by someone else
        Run("", app =>
        {
            if (askedButSinceUnmuted)
            {
                app.Press();
                _a.Muted = false; // another app, and without Mute Lock that stands
                app.Tick();
                Assert.IsFalse(app.IconMuted);
            }
            app.Windows.Default = app.Windows.Calls = "B";
            app.Tick();
            Assert.IsTrue(app.IconMuted && !_a.Muted);
            _a.IgnoresMute = true;
            app.Deafen();
            StringAssert.Contains(app.Bubble, "aborted");
            _a.IgnoresMute = false;
            app.Tick(3);
            Assert.IsFalse(_a.Muted || app.Windows.SpeakersMuted);
            Assert.IsTrue(_b.Muted);
        });
    }

    [TestMethod]
    public void PickingAMicAgainAfterMutingByHandKeepsItMuted() => Run("", app =>
    {
        app.Deafen();
        app.Pick("B");
        app.Press(); // live
        app.Press(); // muted by hand
        app.Pick("A");
        app.Deafen();
        Assert.IsTrue(_a.Muted && app.IconMuted);
    });

    [TestMethod]
    public void UndeafenNeverLeavesAnEarlierMicLiveBehindAMutedIcon()
    {
        _b.Muted = true;
        Run("", app =>
        {
            app.Deafen();
            app.Windows.Default = app.Windows.Calls = "B";
            app.Tick();
            app.Deafen();
            Assert.IsTrue(app.IconMuted && _a.Muted && _b.Muted);
        });
    }

    [TestMethod]
    public void TheTooltipSaysSoForAsLongAsAnEarlierMicMayBeLive() => Run("MuteLock=1;OSD_WhileMuted=1", app =>
    {
        app.Press();
        app.Windows.Default = app.Windows.Calls = "B";
        app.Tick();
        _a.Muted = false;
        _a.IgnoresMute = true;
        app.Tick(3);
        StringAssert.Contains(app.Tooltip, "may be live");
        StringAssert.Contains(app.Pinned, "may be live");
        _a.IgnoresMute = false;
        app.Tick();
        Assert.IsFalse(app.Tooltip.Contains("may be live") || app.Pinned.Contains("may be live"));
        Assert.IsFalse(app.Bubble.Contains("may be live"), "the warning is over: " + app.Bubble);
    });

    [TestMethod]
    public void AnAbortedDeafenKeepsAnEarlierMuteRequestGoing() => Run("", app =>
    {
        _a.IgnoresMute = true;
        app.Press();
        app.Deafen();
        Assert.IsFalse(app.Windows.SpeakersMuted);
        _a.IgnoresMute = false;
        app.Tick();
        Assert.IsTrue(_a.Muted && app.IconMuted);
    });

    [TestMethod]
    public void AnAbortedDeafenWhileMutedStillRetriesAnEarlierMic() => Run("", app =>
    {
        app.Press();
        app.Windows.Default = app.Windows.Calls = "B";
        app.Tick();
        _a.Muted = false; // another app opens the earlier mic, and it won't mute
        _a.IgnoresMute = true;
        app.Deafen();
        Assert.IsFalse(app.Windows.SpeakersMuted);
        _a.IgnoresMute = false;
        app.Tick();
        Assert.IsTrue(_a.Muted && _b.Muted && app.IconMuted);
    });

    [TestMethod]
    public void AnAbortedDeafenUndoesTheMicsItDidMute() => Run("DeviceId=*", app =>
    {
        _b.IgnoresMute = true;
        app.Deafen();
        Assert.IsFalse(_a.Muted || _b.Muted || app.IconMuted);
    });

    [TestMethod]
    public void MuteLockKeepsTryingToUnmute() => Run("MuteLock=1", app =>
    {
        _a.Muted = _a.IgnoresMute = true; // another app mutes it and it won't come back
        app.Tick(6);
        _a.IgnoresMute = false;
        app.Tick();
        Assert.IsFalse(_a.Muted);
    });

    [TestMethod]
    public void AnEarlierMicWarningIsNotCovered() => Run("MuteLock=1", app =>
    {
        app.Press();
        app.Windows.Default = app.Windows.Calls = "B";
        app.Tick();
        _a.Muted = false;
        _a.IgnoresMute = true;
        app.Tick();
        app.Reinit();
        StringAssert.Contains(app.Bubble, "may be live");
    });

    [TestMethod]
    public void AFailedMuteIsRetriedAndTheIconNeverLies() => Run("", app =>
    {
        _a.IgnoresMute = true;
        app.Press();
        Assert.IsFalse(app.IconMuted);
        StringAssert.Contains(app.Bubble, "may be live");
        app.Tick(3);
        Assert.IsFalse(app.IconMuted);
        _a.IgnoresMute = false;
        app.Tick();
        Assert.IsTrue(_a.Muted && app.IconMuted);
    });

    [TestMethod]
    public void PressingAgainWhileAMuteIsFailingStillMeansMute() => Run("", app =>
    {
        _a.IgnoresMute = true;
        app.Press();
        _a.IgnoresMute = false;
        app.Press(); // the retry succeeds first; this must not flip it back to live
        Assert.IsTrue(_a.Muted && app.IconMuted);
        app.Press();
        Assert.IsFalse(_a.Muted || app.IconMuted);
    });

    [TestMethod]
    [DataRow("Mode=toggle")]
    [DataRow("Mode=toggle;MuteLock=1")]
    [DataRow("Mode=push-to-talk")]
    public void ANewMicThatWontMuteAtFirstIsMutedWhenItCan(string ini) => Run(ini, app =>
    {
        if (!_a.Muted) app.Press();
        _b.IgnoresMute = true;
        app.Windows.Default = app.Windows.Calls = "B";
        app.Tick();
        Assert.IsFalse(app.IconMuted);
        StringAssert.Contains(app.Bubble, "Couldn't mute Mic B");
        app.Reinit();
        StringAssert.Contains(app.Bubble, "Couldn't mute Mic B", "not covered by a success message");
        app.Pick("");
        StringAssert.Contains(app.Bubble, "Couldn't mute Mic B");
        app.Tick(5);
        _b.IgnoresMute = false;
        app.Tick();
        Assert.IsTrue(_b.Muted && app.IconMuted);
    });

    [TestMethod]
    public void MuteLockMutesAnEarlierMicAgain() => Run("MuteLock=1", app =>
    {
        app.Press();
        app.Windows.Default = app.Windows.Calls = "B";
        app.Tick();
        Assert.IsTrue(_b.Muted);
        _a.Muted = false; // another app
        app.Tick();
        Assert.IsTrue(_a.Muted);
    });

    [TestMethod]
    public void MuteLockShowsLiveWhenItCannotHoldTheMute() => Run("MuteLock=1", app =>
    {
        app.Press();
        _a.Muted = false;
        _a.IgnoresMute = true;
        app.Tick(4);
        Assert.IsFalse(app.IconMuted);
        StringAssert.Contains(app.Bubble, "may be live");
        _a.IgnoresMute = false;
        app.Tick();
        Assert.IsTrue(_a.Muted && app.IconMuted);
    });

    [TestMethod]
    public void AMicThatWontOpenIsNotCalledMissing() => Run("", app =>
    {
        _a.RefusesOpen = true;
        app.Reinit();
        StringAssert.Contains(app.Bubble, "can't mute Mic A");
        app.Press();
        StringAssert.Contains(app.Bubble, "can't mute Mic A");
    });

    [TestMethod]
    public void StartingWithAMicThatWontOpenWarns()
    {
        _a.RefusesOpen = true;
        Run("", app => StringAssert.Contains(app.Bubble, "can't mute Mic A"));
    }

    [TestMethod]
    public void StartingMutedWarnsAndRetriesIfItFails()
    {
        _a.IgnoresMute = true;
        Run("StartMuted=yes", app =>
        {
            Assert.IsFalse(app.IconMuted);
            StringAssert.Contains(app.Bubble, "Couldn't mute");
            _a.IgnoresMute = false;
            app.Tick();
            Assert.IsTrue(_a.Muted && app.IconMuted);
        });
    }

    [TestMethod]
    public void OtherMessagesNeverCoverALiveMicWarning()
    {
        _a.IgnoresMute = true;
        // The same key for both, so the second can't be registered.
        Run("StartMuted=yes;DeafenHotkey={hotkey}", app =>
        {
            StringAssert.Contains(app.Bubble, "Couldn't mute Mic A");
            StringAssert.Contains(app.Bubble, "hotkey");
            _a.IgnoresMute = false;
            app.Tick();
            Assert.AreEqual("The microphone is muted now.", app.Bubble);
        });
    }

    [TestMethod]
    public void AnOldWarningIsNotShownAgainForADifferentMic() => Run("MuteLock=1", app =>
    {
        _a.IgnoresMute = true;
        app.Press();
        StringAssert.Contains(app.Bubble, "Couldn't mute Mic A");
        app.Pick("B");
        Assert.IsTrue(_b.Muted && app.IconMuted);
        _b.Muted = false; // another app
        _b.IgnoresMute = true;
        app.Tick(4);
        StringAssert.Contains(app.Bubble, "couldn't keep your mic muted");
        Assert.IsFalse(app.Bubble.Contains("Mic A"), app.Bubble);
    });

    [TestMethod]
    public void StartingUnmutedCoversEveryMic()
    {
        _a.Muted = true;
        Run("DeviceId=*;StartMuted=unmuted", app => Assert.IsFalse(_a.Muted || _b.Muted));
    }

    [TestMethod]
    public void ThePushToTalkKeyWorksAgainAfterAnotherAppMutesStickyMode() => Run("Mode=push-to-talk", app =>
    {
        app.LeftClick();
        Assert.IsFalse(app.HotkeyPolling);
        _a.Muted = true;
        app.Tick();
        Assert.IsTrue(app.HotkeyPolling);
    });

    [TestMethod]
    public void ExitRestoresOnlyWhatMicMuteMuted()
    {
        _b.Muted = true;
        Run("DeviceId=*", app =>
        {
            app.Press();
            app.Exit();
            Assert.IsFalse(_a.Muted);
            Assert.IsTrue(_b.Muted);
        });
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("DeviceId=*")]
    public void AfterACrashExitUnmutesOnlyTheMicsMicMuteHadMuted(string ini)
    {
        _b.Muted = true; // on purpose, before any of this
        Run(ini, app => { app.Windows.Calls = "B"; app.Tick(); app.Press(); app.Tick(); });
        Assert.IsTrue(_a.Muted && _b.Muted);
        Run(ini, app =>
        {
            app.Windows.Calls = "B";
            app.Tick();
            Assert.IsTrue(app.IconMuted);
            app.Exit();
        });
        Assert.IsFalse(_a.Muted);
        Assert.IsTrue(_b.Muted, "this one wasn't MicMute's");
    }

    [TestMethod]
    public void AMicMutedInWindowsWhileMicMuteWasClosedStaysMuted()
    {
        Run("", app => { app.Press(); app.Tick(); app.Exit(); });
        Assert.IsFalse(_a.Muted);
        _a.Muted = true; // in Windows
        Run("", app => { app.Tick(); app.Exit(); });
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    public void AHeadsetThatWasAwayAtExitIsUnmutedByTheNextOne()
    {
        Run("", app =>
        {
            app.Press();
            Unplug(app, _a, "B");
            app.Exit();
        });
        Assert.IsTrue(_a.Muted && !_b.Muted);
        _a.Plugged = true;
        Run("", app => { app.Tick(); app.Exit(); });
        Assert.IsFalse(_a.Muted);
    }

    [TestMethod]
    public void PushToTalkIsRememberedWithoutWritingOnEveryPress()
    {
        Run("Mode=push-to-talk", app =>
        {
            app.Tick();
            Assert.AreEqual("A", File.ReadAllText(_record));
            File.Delete(_record);
            for (int i = 0; i < 4; i++) { app.Talk(true); app.Tick(); app.Talk(false); app.Tick(); }
            Assert.IsFalse(File.Exists(_record), "written again");
            app.Exit();
            Assert.AreEqual("", File.ReadAllText(_record));
        });
    }

    [TestMethod]
    public void AMuteJustBeforeACrashIsRemembered()
    {
        Run("", app => { app.Tick(); app.Exit(); }); // so there is a record
        Run("", app =>
        {
            app.Press();
            Assert.AreEqual("A", File.ReadAllText(_record), "saved at once");
        });
        Run("", app => app.Exit());
        Assert.IsFalse(_a.Muted);
    }

    [TestMethod]
    public void PushToTalkForgetsAMicTheUserSwitchedAwayFromWhileItWasLive()
    {
        Run("Mode=push-to-talk", app =>
        {
            app.Tick();
            app.LeftClick(); // held open
            app.Tick();
            app.Pick("B");
            app.Tick();
            Assert.IsFalse(_a.Muted);
            Assert.AreEqual("", File.ReadAllText(_record));
            app.LeftClick();
            app.Tick();
            Assert.AreEqual("B", File.ReadAllText(_record));
        });
    }

    [TestMethod]
    public void AMicHeldOpenInPushToTalkIsNotClaimedAfterACrash()
    {
        string atTheCrash = "";
        Run("Mode=push-to-talk", app =>
        {
            app.Tick();
            app.LeftClick();
            app.Tick();
            atTheCrash = File.ReadAllText(_record);
        });
        File.WriteAllText(_record, atTheCrash); // a real crash doesn't get to save on the way out
        Assert.IsFalse(_a.Muted);
        _a.Muted = true; // the user, in Windows
        Run("", app => { app.Tick(); app.Exit(); });
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    public void AMuteThatOnlyPartlyWorkedIsSavedAtOnce() => Run("DeviceId=*", app =>
    {
        _b.IgnoresMute = true;
        app.Press();
        Assert.AreEqual("A", File.ReadAllText(_record));
    });

    [TestMethod]
    public void WithoutAMicThereIsNoRecordSoTheNextSessionStillGuesses()
    {
        _a.Muted = true; // left by a version that kept no record
        _a.Plugged = _b.Plugged = false;
        Run("", app => { app.Tick(20); app.Exit(); });
        Assert.IsFalse(File.Exists(_record));
        _a.Plugged = _b.Plugged = true;
        Run("", app => { app.Tick(); app.Exit(); });
        Assert.IsFalse(_a.Muted);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)] // Windows would let us replace this one
    public void ARecordThatCantBeReadAtLaunchIsReadLaterAndNeverOverwritten(bool notAllowed)
    {
        _b.Muted = true; // MicMute's, from last time
        _a.Muted = true; // on purpose
        File.WriteAllText(_record, "B");
        var file = new FileInfo(_record);
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny);
        void Deny(bool on)
        {
            var rules = file.GetAccessControl();
            if (on) rules.AddAccessRule(deny); else rules.RemoveAccessRule(deny);
            file.SetAccessControl(rules);
        }
        FileStream? locked = null;
        if (notAllowed) Deny(true);
        else locked = File.Open(_record, FileMode.Open, FileAccess.Read, FileShare.None);
        Run("", app =>
        {
            app.Tick(2);
            if (notAllowed) Deny(false);
            locked?.Dispose();
            Assert.AreEqual("B", File.ReadAllText(_record));
            app.Tick();
            app.Exit();
        });
        Assert.IsFalse(_b.Muted);
        Assert.IsTrue(_a.Muted, "there was a record, so no guessing");
    }

    [TestMethod]
    public void ExitSavesTheRecordEvenJustAfterAFailedSave()
    {
        Run("", app =>
        {
            app.Press();
            using (File.Open(_record, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                app.Press(); // unmute, and the record is locked
                app.Tick();
            }
            Assert.AreEqual("A", File.ReadAllText(_record));
            app.Exit();
            Assert.AreEqual("", File.ReadAllText(_record));
        });
    }

    [TestMethod]
    public void NothingBreaksIfTheRecordCannotBeSaved()
    {
        Directory.CreateDirectory(_record); // in the way
        try
        {
            Run("", app => { app.Press(); app.Tick(2); app.Exit(); });
            Assert.IsFalse(_a.Muted);
        }
        finally { Directory.Delete(_record); }
    }

    [TestMethod]
    public void AMicLeftMutedByAShutdownIsUnmutedOnExit()
    {
        _a.Muted = true;
        Run("", app =>
        {
            Assert.IsTrue(app.IconMuted);
            app.Exit();
            Assert.IsFalse(_a.Muted);
        });
    }

    [TestMethod]
    public void AnIdleCallIsWarnedFirstAndThenMuted() => Run("Mode=toggle;AutoMute_Enabled=1;AutoMute_Minutes=1;AutoMute_Sound=0", app =>
    {
        app.Windows.ActiveCaptureProcesses.Add("discord");
        app.IdleCheck(40);
        Assert.AreEqual("", app.Bubble, "too early to warn");
        app.IdleCheck(46);
        StringAssert.Contains(app.Bubble, "auto-mutes in 15 s");
        app.IdleCheck(61, sinceWarningSeconds: 5);
        Assert.IsFalse(_a.Muted, "the warning must last its full 15 seconds");
        app.IdleCheck(62, sinceWarningSeconds: 16);
        Assert.IsTrue(_a.Muted && app.IconMuted);
        StringAssert.Contains(app.Bubble, "auto-muted");
    });

    [TestMethod]
    public void MovingTheMouseAfterTheWarningKeepsTheMicLive() => Run("Mode=toggle;AutoMute_Enabled=1;AutoMute_Minutes=1;AutoMute_Sound=0", app =>
    {
        app.Windows.ActiveCaptureProcesses.Add("discord");
        app.IdleCheck(46);
        app.IdleCheck(1);
        app.IdleCheck(62, sinceWarningSeconds: 16); // idle again: this one is a new warning
        Assert.IsFalse(_a.Muted);
    });

    [TestMethod]
    [DataRow("Mode=toggle;AutoMute_Enabled=0", "discord")]
    [DataRow("Mode=push-to-talk;AutoMute_Enabled=1", "discord")]
    [DataRow("Mode=toggle;AutoMute_Enabled=1", "obs64")]
    public void AutoMuteStaysOutOfTheWay(string ini, string app_) => Run(ini + ";AutoMute_Minutes=1;AutoMute_Sound=0", app =>
    {
        app.Talk(keyDown: true);
        app.Windows.ActiveCaptureProcesses.Add(app_);
        app.IdleCheck(62);
        app.IdleCheck(80, sinceWarningSeconds: 16);
        Assert.IsFalse(_a.Muted);
    });

    [TestMethod]
    public void TheIndicatorTakesItsHotkeyOnlyWhileItIsOn() => Run("Indicator_EditHotkey=#{hotkey}", app =>
    {
        Assert.IsFalse(app.IndicatorHotkey, "the indicator is off");
        app.IndicatorOption(c => c.IndicatorEnabled = true);
        Assert.IsTrue(app.IndicatorHotkey);
        app.IndicatorOption(c => c.IndicatorEnabled = false);
        Assert.IsFalse(app.IndicatorHotkey);
    });

    [TestMethod]
    public void RightClickingTheIndicatorSavesAndTheMenuSaysSo() => Run("Indicator_Enabled=1;Indicator_EditHotkey=#{hotkey}", app =>
    {
        app.MoveIndicator();
        CollectionAssert.Contains(app.IndicatorMenu, "Save position");
        app.RightClickIndicator();
        CollectionAssert.Contains(app.IndicatorMenu, "Move indicator…");
        StringAssert.Contains(app.Bubble, "Position saved");
    });

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void APositionThatCantBeSavedIsNotCalledSaved(bool rightClick) => Run("Indicator_Enabled=1", app =>
    {
        typeof(Config).GetField("_iniPath", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(app.Settings, Path.Combine(Environment.ProcessPath!, "MicMute.ini")); // inside a file: can't exist
        app.MoveIndicator();
        if (rightClick) app.RightClickIndicator(); else app.MoveIndicator();
        StringAssert.Contains(app.Bubble, "couldn't be saved");
        CollectionAssert.Contains(app.IndicatorMenu, "Move indicator…");
    });

    [TestMethod]
    public void LeavingPushToTalkSaysThatAMouseButtonStopsWorking() => Run("Mode=push-to-talk", app =>
    {
        app.SwitchMode("toggle");
        app.Settings.Hotkey = "XButton1"; // only possible by editing the file
        app.SwitchMode("push-to-talk");
        app.SwitchMode("toggle");
        StringAssert.Contains(app.Bubble, "Mouse buttons only work in Push-to-Talk mode");
    });

    [TestMethod]
    public void SettingsDoesNotOpenRecordingAHotkey() => Run("Mode=toggle", app =>
    {
        app.OpenSettings();
        Assert.IsFalse(app.Recording, "the next key combo pressed would become the hotkey");
        Assert.IsNull(app.Dialog.ActiveControl, "a mouse wheel or a letter must not change a setting either");
        app.OpenSettings(); // again, while it is open
        Assert.IsNull(app.Dialog.ActiveControl);
        App.Raise(app.HotkeyBox("Toggle Mute"), "OnClick", EventArgs.Empty);
        Assert.IsTrue(app.Recording, "a click still starts it");
    });

    [TestMethod]
    public void PushToTalkOnAMouseButtonCanBeSetUpInSettings() => Run("Mode=toggle", app =>
    {
        app.OpenSettings();
        app.ModeBox.SelectedItem = "Push-to-Talk";
        Assert.IsTrue(app.Settings.Mode == "toggle" && !_a.Muted, "nothing changes before Save or Apply");
        var box = app.HotkeyBox("Push to Talk");
        App.Raise(box, "OnClick", EventArgs.Empty);
        App.Raise(box, "OnMouseDown", new MouseEventArgs(MouseButtons.XButton1, 1, 5, 5, 0));
        Assert.AreEqual("Mouse Back", box.Text);

        app.ApplySettings();
        Assert.AreEqual("push-to-talk", app.Settings.Mode);
        Assert.AreEqual("XButton1", app.Settings.Hotkey);
        Assert.IsTrue(_a.Muted && app.IconMuted, "Push-to-Talk mutes until the key is held");
        Assert.IsTrue(app.HotkeyPolling, "the mouse button must be live straight away");
        Assert.AreEqual("Mode: Push-to-Talk\nHold Mouse Back to talk", app.Bubble, "the key that was just set");
        var saved = new Config((string)typeof(Config).GetField("_iniPath", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(app.Settings)!);
        saved.Load();
        Assert.AreEqual("push-to-talk XButton1", saved.Mode + " " + saved.Hotkey);
    });

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? type, string title);
    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint window, int message, nint w, nint l);

    [TestMethod]
    public void EachModeKeepsItsOwnHotkey() => Run("Mode=toggle", app =>
    {
        string toggle = app.Settings.Hotkey;
        app.SwitchMode("push-to-talk");
        app.Settings.Hotkey = "MButton";
        app.SwitchMode("toggle");
        Assert.AreEqual(toggle, app.Settings.Hotkey);
        Assert.IsFalse(app.HotkeyPolling);
        Assert.AreEqual("Mode: Toggle", app.Bubble, "no complaint about the mouse button");
        app.SwitchMode("push-to-talk");
        Assert.AreEqual("MButton", app.Settings.Hotkey);
        Assert.IsTrue(app.HotkeyPolling);
    });

    [TestMethod]
    public void AModeWithoutAHotkeySaysSo() => Run("Mode=push-to-talk;PttHotkey=MButton", app =>
    {
        app.Settings.ToggleHotkey = "";
        app.SwitchMode("toggle");
        Assert.AreEqual("No hotkey is set for Toggle.\nYou can pick one in Settings.", app.Bubble);
        app.Settings.PttHotkey = "";
        app.SwitchMode("push-to-talk");
        Assert.AreEqual("No hotkey is set for Push-to-Talk.\nYou can pick one in Settings.", app.Bubble);
    });

    [TestMethod]
    public void TheHotkeyBoxFollowsTheModeInSettings() => Run("Mode=toggle", app =>
    {
        app.OpenSettings();
        string toggle = app.HotkeyBox("Toggle Mute").Text;
        app.ModeBox.SelectedItem = "Push-to-Talk";
        var box = app.HotkeyBox("Push to Talk");
        Assert.AreEqual(toggle, box.Text, "the same until another one is set");
        App.Raise(box, "OnClick", EventArgs.Empty);
        App.Raise(box, "OnMouseDown", new MouseEventArgs(MouseButtons.Middle, 1, 5, 5, 0));
        string talk = box.Text;
        Assert.AreNotEqual(toggle, talk);
        app.ModeBox.SelectedItem = "Toggle";
        Assert.AreEqual(toggle, box.Text);
        app.ModeBox.SelectedItem = "Push-to-Talk";
        Assert.AreEqual(talk, box.Text);

        app.ModeBox.SelectedItem = "Toggle";
        app.ApplySettings();
        var saved = new Config((string)typeof(Config).GetField("_iniPath", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(app.Settings)!);
        saved.Load();
        Assert.AreEqual(toggle, Config.HotkeyToReadable(saved.Hotkey));
        saved.Mode = "push-to-talk";
        Assert.AreEqual("MButton", saved.Hotkey, "set in the same visit, so it is saved too");
    });

    [TestMethod]
    [DataRow("RCtrl", "Right Ctrl")]
    [DataRow("MButton", "Middle Click")]
    [DataRow("^!F9", "Ctrl+Alt+F9")]
    public void SwitchingToPushToTalkSaysWhatToHold(string key, string name) => Run("Mode=toggle;PttHotkey=" + key, app =>
    {
        app.SwitchMode("push-to-talk");
        Assert.AreEqual($"Mode: Push-to-Talk\nHold {name} to talk", app.Bubble);
        app.SwitchMode("toggle");
        Assert.AreEqual("Mode: Toggle", app.Bubble);
    });

    [TestMethod]
    public void AMiddleClickOnTheTrayIconNeverLeavesTheMicLive() => Run("Mode=push-to-talk;PttHotkey=MButton", app =>
    {
        // The same button is the talk key: pressing it opens the mic, letting go switches the mode.
        app.Talk(true);
        Assert.IsFalse(_a.Muted);
        app.MiddleClick();
        Assert.AreEqual("toggle", app.Settings.Mode);
        Assert.IsTrue(_a.Muted);
        app.MiddleClick();
        Assert.AreEqual("push-to-talk", app.Settings.Mode);
        Assert.IsTrue(_a.Muted);
    });

    [TestMethod]
    public void TheHotkeyBoxTeachesWhatToPress() => Run("Mode=toggle", app =>
    {
        app.OpenSettings();
        var box = app.HotkeyBox("Toggle Mute");
        string before = box.Text;
        var tips = (ToolTip)typeof(SettingsDialog).GetField("_fileRowTooltip", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(app.Dialog)!;
        string hover = tips.GetToolTip(box)!;
        void Down(Keys keys) => App.Raise(box, "OnKeyDown", new KeyEventArgs(keys));
        void Up(Keys keys) => App.Raise(box, "OnKeyUp", new KeyEventArgs(keys));
        App.Raise(box, "OnClick", EventArgs.Empty);

        Down(Keys.ControlKey | Keys.Control); // the start of a combo is no mistake
        Assert.AreEqual("Ctrl+…", box.Text);
        Assert.AreNotEqual(UiTokens.ErrorTint, box.BackColor);
        Down(Keys.ShiftKey | Keys.Control | Keys.Shift);
        Assert.AreEqual("Ctrl+Shift+…", box.Text);
        Up(Keys.ShiftKey | Keys.Control);
        Up(Keys.ControlKey);
        Assert.AreEqual(before, box.Text, "let go without a key");
        Down(Keys.ControlKey | Keys.Control);
        App.Raise(box, "OnLostFocus", EventArgs.Empty); // the PC was locked: the key coming up is never seen
        Assert.AreEqual(before, box.Text);

        Down(Keys.V);
        Up(Keys.V);
        Assert.AreEqual("Add Ctrl+Shift", box.Text);
        StringAssert.Contains(tips.GetToolTip(box), "Ctrl+Shift+V", "with the key that was pressed");
        App.Raise(box, "OnMouseDown", new MouseEventArgs(MouseButtons.Middle, 1, 5, 5, 0));
        Assert.AreEqual("Push-to-Talk only", box.Text);
        StringAssert.Contains(tips.GetToolTip(box), "Mouse buttons");

        Down(Keys.V | Keys.Control | Keys.Shift);
        Assert.AreEqual("Ctrl+Shift+V", box.Text);
        Assert.AreEqual(hover, tips.GetToolTip(box), "the explanation goes away");
    });

    [TestMethod]
    public void SwitchingModeWhileRecordingDoesNotMixUpTheHotkeys() => Run("Mode=push-to-talk", app =>
    {
        string toggle = Config.HotkeyToReadable(app.Settings.Hotkey);
        app.Settings.Hotkey = "MButton";
        app.OpenSettings();
        var box = app.HotkeyBox("Push to Talk");
        app.Dialog.ActiveControl = box; // recording
        Assert.IsTrue(app.Recording);
        app.SwitchMode("toggle"); // from the tray
        Assert.IsFalse(app.Recording);
        Assert.AreEqual(toggle, box.Text);
    });

    [TestMethod]
    [DataRow("")]
    [DataRow(";PttHotkey=RCtrl")] // only the Toggle hotkey clashes, and that one isn't on screen
    public void SaveKeepsSettingsOpenWhenTheHotkeyIsRefused(string ptt) => Run("Mode=toggle" + ptt, app =>
    {
        app.OpenSettings();
        var settings = app.Dialog;
        bool warned = false;
        using var clickOk = new System.Windows.Forms.Timer { Interval = 50 };
        clickOk.Tick += (_, _) =>
        {
            nint warning = FindWindow("#32770", "MicMute — Duplicate hotkey");
            if (warning != 0) { warned = true; PostMessage(warning, 0x0010 /*WM_CLOSE*/, 0, 0); }
        };
        clickOk.Start();

        var deafen = typeof(SettingsDialog).GetField("_capturedDeafenHK", BindingFlags.NonPublic | BindingFlags.Instance)!;
        deafen.SetValue(settings, app.Settings.Hotkey); // the same key for two things
        app.ModeBox.SelectedItem = "Push-to-Talk";
        app.Click("Save");
        Assert.IsTrue(warned);
        Assert.IsTrue(!settings.IsDisposed && settings.Visible, "the rest of what was changed is lost");
        Assert.AreEqual("Push-to-Talk", app.ModeBox.SelectedItem);
        Assert.AreEqual("toggle", app.Settings.Mode, "nothing is saved yet");

        deafen.SetValue(settings, "");
        app.Click("Save");
        Assert.IsTrue(settings.IsDisposed, "a save that works still closes it");
    });

    [TestMethod]
    public void ClosingSettingsWithoutSavingKeepsTheMode() => Run("Mode=toggle", app =>
    {
        app.OpenSettings();
        app.ModeBox.SelectedItem = "Push-to-Talk";
        app.Dialog.Close();
        Assert.IsTrue(app.Settings.Mode == "toggle" && !_a.Muted);
    });

    [TestMethod]
    public void AModeSwitchFromTheTrayIsNotUndoneByOpenSettings() => Run("Mode=toggle", app =>
    {
        app.OpenSettings();
        app.SwitchMode("push-to-talk");
        Assert.AreEqual("Push-to-Talk", app.ModeBox.SelectedItem);
        app.ApplySettings();
        Assert.AreEqual("push-to-talk", app.Settings.Mode);
    });

    [TestMethod]
    public void GoingBackToToggleInSettingsLeavesTheMicOff() => Run("Mode=push-to-talk", app =>
    {
        Assert.IsTrue(_a.Muted);
        app.LeftClick(); // sticky: held open
        Assert.IsFalse(_a.Muted);
        app.OpenSettings();
        app.ModeBox.SelectedItem = "Toggle";
        app.ApplySettings();
        Assert.AreEqual("toggle", app.Settings.Mode);
        Assert.IsTrue(_a.Muted && app.IconMuted, "the same as switching from the tray menu");
        Assert.AreEqual("", app.Pinned);
    });

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hwnd, int message, nint wParam, ref NativeMethods.RECT suggested);

    [TestMethod]
    public void TheIndicatorIsRedrawnWhenItLandsOnAMonitorWithAnotherScale() => Run("Indicator_Enabled=1;Indicator_ShowWhenLive=1", app =>
    {
        using var indicator = new IndicatorForm(app.Settings);
        indicator.SetMuted(true);
        int Width() { NativeMethods.GetWindowRect(indicator.Handle, out var r); return r.Right - r.Left; }
        int drawn = Width();
        // WinForms gives the window the size Windows suggests; only a new drawing makes it fit the icon again.
        var suggested = new NativeMethods.RECT { Left = 10, Top = 10, Right = 210, Bottom = 210 };
        const int WM_DPICHANGED = 0x02E0;
        SendMessage(indicator.Handle, WM_DPICHANGED, 144 | 144 << 16, ref suggested);
        Assert.AreEqual(drawn, Width());
    });

    [DllImport("user32.dll")]
    private static extern int GetGuiResources(nint process, int kind);

    // Without a garbage collection first: what is only cleaned up by one counts as a leak here.
    private static (int Drawing, int Windows, int Handles) InUse()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        return (GetGuiResources(me.Handle, 0), GetGuiResources(me.Handle, 1), me.HandleCount);
    }

    [TestMethod]
    [DataRow("indicator", 60)]
    [DataRow("moving the indicator", 60)]
    [DataRow("indicator on another monitor", 60)]
    [DataRow("auto-mute", 60)]
    [DataRow("mode", 60)]
    public void UsingItManyTimesLeaksNothing(string feature, int times)
    {
        if (HandlesDieWhenUnplugged) return; // nothing is unplugged here, so once is enough
        Run("Mode=toggle;Indicator_Enabled=1;AutoMute_Enabled=1;AutoMute_Minutes=1;AutoMute_Sound=0", app =>
        {
            app.Windows.ActiveCaptureProcesses.Add("discord");
            using var other = new IndicatorForm(app.Settings);
            Action once = feature switch
            {
                "indicator" => () =>
                {
                    app.Press(); // muted: shown, with the on-screen bubble
                    app.IndicatorOption(c => c.IndicatorStyle = c.IndicatorStyle == "icon" ? "dot" : "icon");
                    app.Press();
                    app.IndicatorOption(c => c.IndicatorShowWhenLive = !c.IndicatorShowWhenLive);
                },
                "moving the indicator" => () => { app.MoveIndicator(); app.RightClickIndicator(); app.MoveIndicator(); app.MoveIndicator(); },
                "indicator on another monitor" => () =>
                {
                    var suggested = new NativeMethods.RECT { Left = 10, Top = 10, Right = 60, Bottom = 60 };
                    SendMessage(other.Handle, 0x02E0, 144 | 144 << 16, ref suggested);
                    SendMessage(other.Handle, 0x02E0, 96 | 96 << 16, ref suggested);
                },
                "auto-mute" => () => { app.IdleCheck(46); app.IdleCheck(62, sinceWarningSeconds: 16); Assert.IsTrue(_a.Muted); app.Press(); },
                _ => () => { app.SwitchMode("push-to-talk"); app.SwitchMode("toggle"); app.Press(); },
            };
            void Do(int n) { for (int i = 0; i < n; i++) { once(); Application.DoEvents(); } }

            Do(5); // fonts, caches and code that load once
            var before = InUse();
            Do(times);
            var after = InUse();
            string counts = $"{feature} x{times}: drawing objects {before.Drawing} -> {after.Drawing}, windows {before.Windows} -> {after.Windows}, handles {before.Handles} -> {after.Handles}";
            Console.WriteLine(counts);
            int allowed = 10; // Windows itself varies by a few
            Assert.IsTrue(after.Drawing - before.Drawing < allowed && after.Windows - before.Windows < allowed && after.Handles - before.Handles < allowed, counts);
        });
    }
}

/// <summary>The same tests with mics whose open handles don't survive being unplugged.</summary>
[TestClass]
[DoNotParallelize]
public class TrayAppTestsWithHandlesThatDie : TrayAppTests
{
    protected override bool HandlesDieWhenUnplugged => true;
}
