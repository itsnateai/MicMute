namespace MicMute.Tests;

[TestClass]
public class AudioManagerTests
{
    private readonly FakeMic _a = new("A"), _b = new("B");
    private FakeWindows _windows = null!;
    private AudioManager _audio = null!;

    [TestInitialize]
    public void Setup()
    {
        _windows = new FakeWindows(_a, _b);
        _audio = new AudioManager(_windows);
    }

    [TestCleanup]
    public void EveryHandleIsReleased()
    {
        _audio.Dispose();
        Assert.AreEqual(0, _a.OpenHandles + _b.OpenHandles, "leaked handles");
    }

    [TestMethod]
    public void AMicThatWontOpenIsNamedEvenWhenItIsTheOnlyOne()
    {
        _a.RefusesOpen = true;
        Assert.AreEqual(MicLink.None, _audio.Connect(""));
        Assert.AreEqual("Mic A", _audio.UncontrolledNames);
        _audio.Release(); // what the app does when the mic is gone
        Assert.AreEqual("Mic A", _audio.UncontrolledNames);

        _a.RefusesOpen = false;
        Assert.AreEqual(MicLink.Changed, _audio.Connect(""));
        Assert.AreEqual("", _audio.UncontrolledNames);
    }

    [TestMethod]
    public void ACallsMicThatWontOpenIsNamedWhileTheOtherIsMuted()
    {
        _windows.Calls = "B";
        _b.RefusesOpen = true;
        _audio.Connect("");
        Assert.IsTrue(_audio.SetMute(true));
        Assert.AreEqual("Mic B", _audio.UncontrolledNames);
    }

    [TestMethod]
    public void NoAudioServiceIsNotReportedAsALiveMic()
    {
        _windows.Down = true;
        Assert.AreEqual(MicLink.None, _audio.Connect(""));
        Assert.AreEqual("", _audio.UncontrolledNames);
    }

    [TestMethod]
    public void AFailedMuteStaysPendingUntilItWorks()
    {
        _audio.Connect("");
        _a.IgnoresMute = true;
        Assert.IsFalse(_audio.SetMute(true));
        Assert.IsTrue(_audio.MutePending);
        Assert.AreEqual(false, _audio.GetMute());

        _audio.Connect(""); // the once-a-second check must not forget it
        _audio.Connect("", reopen: true);
        Assert.IsTrue(_audio.MutePending);

        _a.IgnoresMute = false;
        Assert.IsTrue(_audio.SetMute(true));
        Assert.IsFalse(_audio.MutePending);
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    public void AskingToUnmuteCancelsAPendingMute()
    {
        _audio.Connect("");
        _a.IgnoresMute = true;
        _audio.SetMute(true);
        _audio.SetMute(false);
        Assert.IsFalse(_audio.MutePending);
    }

    [TestMethod]
    public void ANewMicThatWontMuteStaysPendingAfterASwitch()
    {
        _audio.Connect("");
        _audio.SetMute(true);
        _b.IgnoresMute = true;
        _windows.Default = _windows.Calls = "B";
        Assert.AreEqual(MicLink.Changed, _audio.Connect(""));
        Assert.IsFalse(_audio.SetMute(true));
        Assert.IsTrue(_audio.MutePending);
        Assert.IsTrue(_a.Muted, "the earlier mic stays muted");
    }

    [TestMethod]
    public void MuteLockAlsoCoversEarlierMics()
    {
        _audio.Connect("");
        _windows.Default = _windows.Calls = "B";
        _audio.Connect("");
        _audio.SetMute(true);

        _a.Muted = false; // another app
        Assert.AreEqual(true, _audio.GetMute(), "the icon only follows B");
        Assert.IsTrue(_audio.RemuteEarlierMics());
        Assert.IsTrue(_a.Muted);

        _a.Muted = false;
        _a.IgnoresMute = true;
        Assert.IsFalse(_audio.RemuteEarlierMics());
        _a.Plugged = false; // gone, so it can't be live
        Assert.IsTrue(_audio.RemuteEarlierMics());
    }

    [TestMethod]
    public void AnEarlierMicWithADeadHandleIsReopenedAndMuted()
    {
        _audio.Connect("");
        _windows.Default = _windows.Calls = "B";
        _audio.Connect("");
        _audio.SetMute(true);
        _a.Muted = false;
        _a.BreakOpenHandles();
        Assert.IsTrue(_audio.RemuteEarlierMics());
        Assert.IsTrue(_a.Muted);

        _a.Muted = false;
        _a.BreakOpenHandles();
        Assert.IsTrue(_audio.SetMute(true));
        Assert.IsTrue(_a.Muted);

        _a.FailsRead = true; // there, but can't be checked: not a success
        Assert.IsFalse(_audio.RemuteEarlierMics());
        Assert.IsTrue(_audio.EarlierMicLive);
        Assert.IsFalse(_audio.SetMute(true));
    }

    [TestMethod]
    public void AnEarlierMicIsNotForgottenWhenWindowsCannotSayIfItIsThere()
    {
        _audio.Connect("");
        _windows.Default = _windows.Calls = "B";
        _audio.Connect("");
        _a.BreakOpenHandles();
        _windows.CannotTellIfActive = true;
        Assert.IsFalse(_audio.SetMute(true));
        Assert.IsTrue(_audio.MutePending);
        Assert.IsFalse(_audio.RemuteEarlierMics());

        _windows.CannotTellIfActive = false;
        Assert.IsTrue(_audio.SetMute(true));
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    public void AMicMutedAtLaunchStaysMutedOnExitOnceAnotherWentLive()
    {
        _a.Muted = _b.Muted = true;
        _windows.Calls = "B";
        _audio.AdoptMuted = true;
        _audio.Connect("");
        _a.Muted = false;
        _audio.GetMute();
        _audio.RestoreMutedMics();
        Assert.IsTrue(_b.Muted);
    }

    [TestMethod]
    public void UndeafenRestoresAMicWhoseHandleHadDied()
    {
        _audio.Connect("");
        _windows.Default = _windows.Calls = "B";
        _audio.Connect("");
        _a.BreakOpenHandles();
        _audio.BeginDeafen();
        Assert.IsTrue(_audio.SetMute(true));
        Assert.IsTrue(_a.Muted && _b.Muted);
        Assert.IsTrue(_audio.EndDeafen());
        Assert.IsFalse(_a.Muted || _b.Muted);
    }

    [TestMethod]
    public void UndeafenRestoresTheMicInUseIfItsHandleJustDied()
    {
        _audio.Connect("");
        _audio.BeginDeafen();
        _audio.SetMute(true);
        _a.BreakOpenHandles();
        Assert.IsTrue(_audio.EndDeafen());
        Assert.IsFalse(_a.Muted);
    }

    [TestMethod]
    public void UndeafenLeavesAMuteThatAnotherAppMadeMeanwhile()
    {
        _audio.Connect("");
        _audio.BeginDeafen();
        _audio.SetMute(true);
        _a.Muted = false;
        _audio.GetMute();
        _a.Muted = true; // someone else's
        _audio.EndDeafen();
        Assert.IsTrue(_a.Muted);

        _a.Muted = false;
        _a.IgnoresMute = true;
        _audio.BeginDeafen();
        Assert.IsFalse(_audio.SetMute(true));
        _a.IgnoresMute = false;
        _a.Muted = true; // someone else's, before the failed deafen is undone
        _audio.EndDeafen();
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    public void MuteLockWhileDeafenedDoesNotMakeAMutedMicGoLiveLater()
    {
        _b.Muted = true;
        _audio.Connect(Config.AllMics);
        _audio.BeginDeafen();
        _audio.SetMute(true);
        _b.Muted = false; // another app
        _audio.SetMute(true); // Mute Lock
        _audio.EndDeafen();
        Assert.IsFalse(_a.Muted);
        Assert.IsTrue(_b.Muted, "was muted before the deafen");
    }

    [TestMethod]
    public void ExitUnmutesOnlyWhatWeMuted()
    {
        _b.Muted = true; // muted on purpose, before MicMute
        _audio.Connect(Config.AllMics);
        _audio.SetMute(true);
        _audio.RestoreMutedMics();
        Assert.IsFalse(_a.Muted);
        Assert.IsTrue(_b.Muted);
    }

    [TestMethod]
    public void ExitUnmutesOursEvenIfAnotherMicWentLive()
    {
        _audio.Connect(Config.AllMics);
        _audio.SetMute(true);
        _b.Muted = false;
        Assert.AreEqual(false, _audio.GetMute());
        _audio.RestoreMutedMics();
        Assert.IsFalse(_a.Muted);
    }

    [TestMethod]
    public void AMuteMadeByAnotherAppIsNotOurs()
    {
        _audio.Connect("");
        _audio.SetMute(true);
        _a.Muted = false;
        _audio.GetMute();  // we see it go live
        _a.Muted = true;   // and someone else mutes it
        _audio.GetMute();
        _audio.RestoreMutedMics();
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AMuteAnotherAppMakesJustBeforeOursIsNotOurs(bool deafen)
    {
        _audio.Connect("");
        if (deafen) _audio.BeginDeafen();
        _a.AnotherAppMutesFirst = true;
        Assert.IsTrue(_audio.SetMute(true));
        if (deafen) _audio.EndDeafen();
        Assert.IsTrue(_a.Muted, "undeafen undid it");
        _audio.RestoreMutedMics();
        Assert.IsTrue(_a.Muted, "exit undid it");
    }

    [TestMethod]
    public void AMuteThatDidNothingAndCouldNotBeCheckedIsNotOurs()
    {
        _audio.Connect("");
        _a.IgnoresMute = _a.FailsReadAfterWrite = true;
        Assert.IsFalse(_audio.SetMute(true));
        _a.IgnoresMute = _a.FailsReadAfterWrite = _a.FailsRead = false;
        _a.Muted = true; // another app
        _audio.RestoreMutedMics();
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    public void AnUnmuteThatCouldNotBeCheckedEndsOurMute()
    {
        _audio.Connect("");
        _audio.SetMute(true);
        _a.FailsRead = true;
        Assert.IsFalse(_audio.SetMute(false));
        Assert.IsFalse(_a.Muted);
        _a.Muted = true; // another app
        _a.FailsRead = false;
        _audio.RestoreMutedMics();
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ACallsMicMutedAtLaunchIsAdoptedOnlyIfTheDefaultWasMutedToo(bool defaultMuted)
    {
        _a.Muted = defaultMuted;
        _b.Muted = true;
        _windows.Calls = "B";
        _audio.AdoptMuted = true;
        _audio.Connect("");
        _audio.SetMute(true);
        _audio.RestoreMutedMics();
        Assert.IsFalse(_a.Muted);
        Assert.AreEqual(!defaultMuted, _b.Muted);
    }

    [TestMethod]
    public void AMicMutedAtLaunchIsUnmutedOnExitEvenIfItsHandleHadDied()
    {
        _a.Muted = true;
        _audio.AdoptMuted = true;
        _audio.Connect("");
        _a.BreakOpenHandles();
        _audio.RestoreMutedMics();
        Assert.IsFalse(_a.Muted);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AnUnmuteAndMuteByAnotherAppBetweenTwoLooksIsNotOurs(bool unreadable)
    {
        _audio.Connect("");
        _audio.BeginDeafen();
        _audio.SetMute(true);
        _a.FailsRead = unreadable;
        _a.Muted = false; // another app
        _a.Muted = true;
        _audio.GetMute();
        _a.FailsRead = false;
        _audio.EndDeafen();
        Assert.IsTrue(_a.Muted, "undeafen undid it");
        _audio.RestoreMutedMics();
        Assert.IsTrue(_a.Muted, "exit undid it");

        // Once we have unmuted and muted it ourselves, it's ours again.
        _audio.SetMute(false);
        _audio.SetMute(true);
        _audio.RestoreMutedMics();
        Assert.IsFalse(_a.Muted);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void MutedAtLaunchIsUndoneOnExitOnlyIfAdopted(bool adopt, bool mutedAfterExit)
    {
        _a.Muted = true;
        _audio.AdoptMuted = adopt;
        _audio.Connect("");
        _audio.RestoreMutedMics();
        Assert.AreEqual(mutedAfterExit, _a.Muted);
    }

    [TestMethod]
    public void AdoptingOnlyAppliesAtLaunch()
    {
        _b.Muted = true;
        _audio.AdoptMuted = true;
        _audio.Connect("");
        _windows.Default = _windows.Calls = "B";
        _audio.Connect("");
        _audio.RestoreMutedMics();
        Assert.IsTrue(_b.Muted);
    }

    [TestMethod]
    public void NothingIsAdoptedIfAllMicrophonesWasPickedBeforeTheFirstMicAppeared()
    {
        _a.Muted = true;
        _audio.AdoptMuted = true;
        _windows.Down = true;
        Assert.AreEqual(MicLink.None, _audio.Connect(""));
        _windows.Down = false;
        _audio.Connect(Config.AllMics);
        _audio.SetMute(true);
        _audio.RestoreMutedMics();
        Assert.IsTrue(_a.Muted);
        Assert.IsFalse(_b.Muted);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ExitUnmutesAMicWhoseHandleCanOnlyBeRead(bool switchedAway)
    {
        _audio.Connect("");
        _audio.SetMute(true);
        if (switchedAway) _audio.Connect("B", dropOthers: true);
        _a.BreakWrites();
        _audio.RestoreMutedMics();
        Assert.IsFalse(_a.Muted);
    }

    [TestMethod]
    public void AMuteIsRetriedWithANewHandleWhenTheOldOneCanOnlyBeRead()
    {
        _audio.Connect("");
        _a.BreakWrites();
        Assert.IsTrue(_audio.SetMute(true));
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    public void AMicSwitchedAwayFromIsBroughtBackEvenIfItsHandleCanOnlyBeRead()
    {
        _audio.Connect("");
        _audio.BeginDeafen();
        _audio.SetMute(true);
        _audio.Connect("B", dropOthers: true);
        _audio.SetMute(true);
        _a.BreakWrites();
        Assert.IsTrue(_audio.EndDeafen());
        Assert.IsFalse(_a.Muted || _b.Muted);
    }

    [TestMethod]
    [DataRow("switch")]
    [DataRow("lost")]
    [DataRow("unplugged")]
    public void AMicMutedAtLaunchIsNotForgottenWhenItIsLetGo(string how)
    {
        _a.Muted = true;
        _audio.AdoptMuted = true;
        _audio.Connect("");
        if (how == "switch") _audio.Connect("B", dropOthers: true);
        if (how == "lost") _audio.Release();
        if (how == "unplugged")
        {
            _windows.Default = _windows.Calls = "B";
            _audio.Connect("");
            _a.Plugged = false;
            _audio.SetMute(true);
            _a.Plugged = true;
        }
        CollectionAssert.Contains(_audio.MutedByUs.ToList(), "A");
        _audio.RestoreMutedMics();
        Assert.IsFalse(_a.Muted);
    }

    [TestMethod]
    public void AGuessIsOverForGoodOnceAnotherAppChangesAMicWeLetGoOf()
    {
        _a.Muted = true;
        _audio.AdoptMuted = true;
        _audio.Connect("");
        _audio.Connect("B", dropOthers: true);
        _a.Muted = false; // another app
        _a.Muted = true;
        _audio.Connect("B");
        _audio.Connect("A", dropOthers: true);
        _audio.RestoreMutedMics();
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    public void AnotherAppsMuteIsRememberedWhenTheHandleThenDies()
    {
        _audio.Connect("");
        _audio.SetMute(true);
        _a.Muted = false; // another app, between two looks
        _a.Muted = true;
        _a.BreakOpenHandles();
        _audio.RestoreMutedMics();
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(true)]
    public void AVolumeChangeByAnotherAppIsNotAMute(bool? mutedAtFirst)
    {
        nint data = System.Runtime.InteropServices.Marshal.AllocHGlobal(32);
        try
        {
            var watcher = new AudioManager.MuteWatcher();
            watcher.StartFrom(mutedAtFirst); // null: it couldn't be read yet
            void Notify(bool muted)
            {
                System.Runtime.InteropServices.Marshal.Copy(new byte[32], 0, data, 32); // someone else's: no GUID
                System.Runtime.InteropServices.Marshal.WriteInt32(data, 16, muted ? 1 : 0);
                watcher.OnNotify(data);
            }
            Notify(true);
            Assert.IsFalse(watcher.ChangedByOther);
            Notify(false);
            Assert.IsTrue(watcher.ChangedByOther);
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(data); }
    }

    [TestMethod]
    public void NothingIsGuessedAtExitWhileAnotherMicInUseCannotBeRead()
    {
        _a.Muted = _b.Muted = true;
        _windows.Calls = "B";
        _audio.AdoptMuted = true;
        _audio.Connect("");
        _b.SilentChanges = _b.FailsRead = true;
        _b.Muted = false; // the user, so the mutes weren't left over after all
        _audio.RestoreMutedMics();
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    public void ARecordReadLateDoesNotOverrideWhatHappenedMeanwhile()
    {
        _a.Muted = _a.SilentChanges = true;
        _audio.Connect("");
        _a.Muted = false; // the user
        _audio.GetMute();
        _a.Muted = true; // and again on purpose
        _audio.GetMute();
        _audio.TakeOver(new[] { "A" });
        _audio.Connect("");
        _audio.RestoreMutedMics();
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OnlyAMicKnownToBeLiveThroughUsCountsAsLive(bool changedByAnotherApp)
    {
        _audio.Connect("");
        CollectionAssert.AreEqual(new[] { "A" }, _audio.LiveMics.ToList());
        if (changedByAnotherApp) _a.Muted = true; // not looked at yet
        else _a.FailsRead = true;
        Assert.IsFalse(_audio.LiveMics.Any());
    }

    [TestMethod]
    public void ARecordWindowsWontLetUsSeeIsNotTakenForAMissingOne()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"micmute-test-{Guid.NewGuid():N}"));
        var file = new FileInfo(Path.Combine(folder.FullName, "muted-mics.txt"));
        File.WriteAllText(file.FullName, "A");
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var denyFile = new System.Security.AccessControl.FileSystemAccessRule(user, System.Security.AccessControl.FileSystemRights.Read, System.Security.AccessControl.AccessControlType.Deny);
        var denyFolder = new System.Security.AccessControl.FileSystemAccessRule(user, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        var fileRules = file.GetAccessControl();
        var folderRules = folder.GetAccessControl();
        try
        {
            fileRules.AddAccessRule(denyFile); file.SetAccessControl(fileRules);
            folderRules.AddAccessRule(denyFolder); folder.SetAccessControl(folderRules);
            Assert.IsFalse(File.Exists(file.FullName), "the case this is about");
            var record = new MuteRecord(file.FullName);
            Assert.IsNull(record.Load());
            Assert.IsTrue(record.Unread);
        }
        finally
        {
            folderRules.RemoveAccessRule(denyFolder); folder.SetAccessControl(folderRules);
            fileRules.RemoveAccessRule(denyFile); file.SetAccessControl(fileRules);
            file.Delete();
            folder.Delete();
        }
        Assert.IsNull(new MuteRecord(file.FullName).Load());
        var missing = new MuteRecord(file.FullName);
        missing.Load();
        Assert.IsFalse(missing.Unread, "really missing");
    }

    [TestMethod]
    public void AMicMutedAtLaunchThatIsAwayAtExitIsLeftForTheNextSession()
    {
        _a.Muted = true;
        _audio.AdoptMuted = true;
        _audio.Connect("");
        _windows.Default = _windows.Calls = "B";
        _audio.Connect("");
        _audio.SetMute(true);
        _a.Plugged = false;
        _audio.RestoreMutedMics();
        Assert.IsFalse(_b.Muted);
        CollectionAssert.AreEqual(new[] { "A" }, _audio.MutedByUs.ToList());
    }

    [TestMethod]
    public void AnEarlierMicNeverComesBackBeforeTheOneInUse()
    {
        _audio.Connect("");
        _audio.BeginDeafen();
        _audio.SetMute(true);
        _windows.Default = _windows.Calls = "B";
        _audio.Connect("");
        _audio.SetMute(true);
        _b.BreakOpenHandles();
        _windows.CannotTellIfActive = true; // so B can't be reached, and both have to wait
        _audio.EndDeafen();
        Assert.IsTrue(_a.Muted && _b.Muted);

        _windows.CannotTellIfActive = false;
        _b.IgnoresMute = true;
        Assert.IsFalse(_audio.BringBackMics(out _, out _));
        Assert.IsTrue(_a.Muted, "live behind a muted icon");

        _b.IgnoresMute = false;
        Assert.IsTrue(_audio.BringBackMics(out _, out _));
        Assert.IsFalse(_a.Muted || _b.Muted);
    }

    [TestMethod]
    public void LettingGoOfAMicLooksAtItOneLastTime()
    {
        _a.SilentChanges = true;
        _audio.Connect("");
        _audio.SetMute(true);
        _a.Muted = false; // the user, in Windows
        _audio.Release();
        Assert.IsFalse(_audio.MutedByUs.Any());
    }

    [TestMethod]
    public void AGuessThatNoLongerHoldsIsNotPassedOnToTheNextSession()
    {
        _a.Muted = _b.Muted = true;
        _windows.Calls = "B";
        _audio.AdoptMuted = true;
        _audio.Connect("");
        CollectionAssert.AreEquivalent(new[] { "A", "B" }, _audio.MutedByUs.ToList(), "still likely");
        _a.Muted = false; // the user, in Windows
        _audio.GetMute();
        Assert.IsFalse(_audio.MutedByUs.Contains("B"));
        _audio.RestoreMutedMics();
        Assert.IsTrue(_b.Muted);
        Assert.IsFalse(_audio.MutedByUs.Any());
    }

    [TestMethod]
    public void AMicFromLastTimeThatIsLiveAgainIsNotOursAnyMore()
    {
        _windows.Default = _windows.Calls = "B";
        _audio.TakeOver(new[] { "A" });
        _audio.Connect("");
        Assert.IsFalse(_audio.MutedByUs.Any());
        _a.Muted = true; // the user, in Windows
        _audio.Connect("");
        _audio.RestoreMutedMics();
        Assert.IsTrue(_a.Muted);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AMicTheUserSwitchedAwayFromIsStillWatched(bool changedByAnotherApp)
    {
        _audio.Connect("");
        _audio.SetMute(true);
        _audio.Connect("B", dropOthers: true);
        if (changedByAnotherApp)
        {
            _a.Muted = false;
            _a.Muted = true;
        }
        _audio.Connect("B");
        _audio.RestoreMutedMics();
        Assert.AreEqual(changedByAnotherApp, _a.Muted);
    }

    [TestMethod]
    public void TheRecordCatchesUpAfterAFailedWrite()
    {
        string path = Path.Combine(Path.GetTempPath(), $"micmute-test-{Guid.NewGuid():N}.txt");
        try
        {
            var record = new MuteRecord(path);
            record.Save(new[] { "A" });
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                record.Save(Array.Empty<string>()); // can't replace it now
            Assert.AreEqual("A", File.ReadAllText(path));
            record.SaveNow(Array.Empty<string>());
            Assert.AreEqual("", File.ReadAllText(path));
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }
    }

    [TestMethod]
    public void ExitUnmutesAMicWhoseHandleHadDied()
    {
        _audio.Connect("");
        _audio.SetMute(true);
        _a.BreakOpenHandles();
        _audio.RestoreMutedMics();
        Assert.IsFalse(_a.Muted);
    }

    [TestMethod]
    public void AMuteThatWorkedButCouldNotBeCheckedIsStillUndoneOnExit()
    {
        _audio.Connect("");
        _a.FailsReadAfterWrite = true;
        Assert.IsFalse(_audio.SetMute(true));
        Assert.IsTrue(_a.Muted);

        _a.FailsRead = _a.FailsReadAfterWrite = false;
        _audio.Connect("B", dropOthers: true);
        _audio.RestoreMutedMics();
        Assert.IsFalse(_a.Muted);
    }

    [TestMethod]
    public void AMicUnpluggedWhileMutedIsUnmutedOnExitIfItIsBack()
    {
        _audio.Connect("");
        _audio.SetMute(true);
        _audio.Release();
        _audio.RestoreMutedMics();
        Assert.IsFalse(_a.Muted);
    }

    [TestMethod]
    [DataRow("push-to-talk", "no", false, true)]
    [DataRow("push-to-talk", "unmuted", false, true)]
    [DataRow("push-to-talk", "last", false, true)]
    [DataRow("toggle", "yes", false, true)]
    [DataRow("toggle", "unmuted", true, false)]
    [DataRow("toggle", "last", true, true)]
    [DataRow("toggle", "last", false, false)]
    [DataRow("toggle", "no", true, null)]
    public void StartupPreference(string mode, string startMuted, bool last, bool? expected) =>
        Assert.AreEqual(expected, TrayApp.StartupMute(mode, startMuted, last));

    // Reads the real mic and never changes it. Off unless asked for, so that the
    // normal run doesn't depend on hardware.
    [TestMethod]
    public void RealWindowsAudioCanBeRead()
    {
        if (Environment.GetEnvironmentVariable("MICMUTE_HARDWARE_TESTS") != "1")
            Assert.Inconclusive("set MICMUTE_HARDWARE_TESTS=1 to run");
        using var real = new AudioManager();
        if (real.Connect("") == MicLink.None)
            Assert.Inconclusive("no microphone on this machine");
        bool? before = real.GetMute();
        Assert.IsNotNull(before);
        Assert.AreNotEqual("", real.TargetNames);
        Assert.AreEqual(MicLink.Unchanged, real.Connect(""));
        Assert.AreEqual(MicLink.Unchanged, real.Connect("", reopen: true));
        Assert.AreEqual(before, real.GetMute());
    }

    // The same: reads only.
    [TestMethod]
    public void RealCallAppCheckLeaksNothing()
    {
        if (Environment.GetEnvironmentVariable("MICMUTE_HARDWARE_TESTS") != "1")
            Assert.Inconclusive("set MICMUTE_HARDWARE_TESTS=1 to run");
        using var real = new AudioManager();
        (int Handles, long Kb) InUse()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            return (me.HandleCount, me.PrivateMemorySize64 / 1024);
        }
        for (int i = 0; i < 200; i++) real.GetActiveCaptureProcessNames();
        var before = InUse();
        int using_ = 0, times = 0;
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); times < 2000 && clock.Elapsed.TotalSeconds < 20; times++)
            using_ += real.GetActiveCaptureProcessNames().Count;
        var after = InUse();
        string counts = $"{times} checks, {using_} apps seen using a mic, handles {before.Handles} -> {after.Handles}, memory {before.Kb} -> {after.Kb} KB";
        Console.WriteLine(counts);
        Assert.IsTrue(after.Handles - before.Handles < 50 && after.Kb - before.Kb < 4096, counts);
    }
}
