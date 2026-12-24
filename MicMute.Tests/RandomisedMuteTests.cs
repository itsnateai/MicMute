namespace MicMute.Tests;

/// <summary>
/// Random sequences of everything that can happen to the mics, checking after each
/// step that no mic goes live unless the user asked for it, and that undeafen and exit
/// do bring back the mics that only MicMute muted.
/// </summary>
[TestClass]
public class RandomisedMuteTests
{
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public void NoMicGoesLiveUnasked(int block)
    {
        for (int seed = block * 10_000; seed < block * 10_000 + 5_000; seed++)
            RunOne(seed);
    }

    private static void RunOne(int seed)
    {
        var random = new Random(seed);
        var mics = new[] { new FakeMic("A"), new FakeMic("B"), new FakeMic("C") };
        bool silent = random.Next(3) == 0;
        foreach (var mic in mics) { mic.Muted = random.Next(4) == 0; mic.SilentChanges = silent; mic.DiesWhenUnplugged = random.Next(2) == 0; }
        // Sometimes the first mic only turns up later.
        if (random.Next(8) == 0) foreach (var mic in mics) mic.Plugged = false;
        var leftMuted = new HashSet<FakeMic>(); // taken to be from an earlier session
        var windows = new FakeWindows(mics) { Calls = mics[random.Next(2)].Id };
        string chosen = random.Next(3) switch { 0 => "", 1 => Config.AllMics, _ => "B" };
        bool adopt = chosen != Config.AllMics;
        var audio = new AudioManager(windows) { AdoptMuted = adopt };
        var steps = new List<string> { $"start '{chosen}' muted: {string.Join(",", mics.Where(m => m.Muted).Select(m => m.Id))} plugged={mics[0].Plugged}" };

        bool connected = false, wantMuted = false, deafened = false, mutedByHand = false;
        var liveSinceDeafen = new HashSet<FakeMic>();
        var liveAtDeafen = new HashSet<FakeMic>();
        // Couldn't be read, or was changed unseen, so MicMute may rightly not know whose mute it is.
        var unsure = new HashSet<FakeMic>();
        bool askedToMute = false;
        // Left muted by an undeafen because they were away. May, or must, go live on return.
        var mayReturn = new HashSet<FakeMic>();
        var mustReturn = new HashSet<FakeMic>();
        var alreadyWaiting = new HashSet<FakeMic>(); // when the current deafen began
        void ForgetReturning() { mayReturn.Clear(); mustReturn.Clear(); }

        void Fail(string why) => Assert.Fail($"seed {seed}: {why}\n{string.Join("\n", steps)}\n" +
            string.Join(" ", mics.Select(m => $"{m.Id}:{(m.Muted ? "muted" : "LIVE")}")));

        // What TrayApp does whenever the mic may have changed.
        void Connect(bool reopen, bool picked)
        {
            bool had = audio.HasEndpoint;
            bool want = wantMuted || audio.MutePending;
            var link = audio.Connect(chosen, reopen, picked);
            if (link != MicLink.None && !connected)
            {
                connected = true;
                // Only what it finds on first connecting, and never with every mic.
                if (adopt && chosen != Config.AllMics && mics.Where(m => m.Watched).All(m => m.Muted))
                    leftMuted.UnionWith(mics.Where(m => m.Watched && m.Muted));
            }
            if (link == MicLink.None) { audio.Release(); if (deafened) { audio.ForgetDeafen(); deafened = false; } wantMuted = had && want; return; }
            askedToMute |= want && !deafened;
            if (link == MicLink.Changed || reopen ? want : audio.MutePending)
            {
                audio.SetMute(true);
                ForgetReturning();
            }
            else audio.BringBackMics(out _, out _);
            wantMuted = audio.GetMute() ?? false;
        }

        void Undeafen(string step, bool[] before, bool[] owned)
        {
            audio.EndDeafen();
            deafened = false;
            wantMuted = audio.GetMute() ?? false;
            if (audio.MutePending && !askedToMute && audio.GetMute() == true) { steps.Add(step); Fail("still trying to mute, but nobody asked"); }
            for (int m = 0; m < mics.Length; m++)
            {
                bool inUse = audio.TargetNames.Split(" + ").Contains("Mic " + mics[m].Id) || audio.GetMute() == false;
                // Even one that is live now: if it's out of reach, the app can't know that. Undoing a
                // mute it could have noticed still fails, below.
                if (alreadyWaiting.Contains(mics[m]) || (!mutedByHand && liveSinceDeafen.Contains(mics[m]))) mayReturn.Add(mics[m]);
                if (inUse && mics[m].Muted && owned[m] && liveAtDeafen.Contains(mics[m])
                    && !mics[m].IgnoresMute && !unsure.Contains(mics[m]) && !mutedByHand && !windows.CannotTellIfActive)
                {
                    if (mics[m].Plugged) { steps.Add(step); Fail($"undeafen left {mics[m].Id} muted"); }
                    if (audio.GetMute() == false) mustReturn.Add(mics[m]);
                }
                if (!before[m] || mics[m].Muted) continue;
                steps.Add(step);
                if (mutedByHand && !alreadyWaiting.Contains(mics[m])) Fail($"undeafen opened {mics[m].Id}, but the user was muted");
                if (!liveSinceDeafen.Contains(mics[m])) Fail($"undeafen opened {mics[m].Id}, which was muted before");
                if (!owned[m]) Fail($"undeafen undid someone else's mute of {mics[m].Id}");
                steps.RemoveAt(steps.Count - 1);
            }
        }

        Connect(false, false);
        for (int i = 0; i < 30; i++)
        {
            var mic = mics[random.Next(mics.Length)];
            var before = mics.Select(m => m.Muted).ToArray();
            var owned = mics.Select(m => m.MutedByApp).ToArray();
            string step;
            bool mayUnmute = false;
            switch (random.Next(16))
            {
                case 0 or 1:
                    step = "mute";
                    askedToMute = true;
                    ForgetReturning();
                    if (deafened) { audio.KeepMutedAfterDeafen(); mutedByHand = true; alreadyWaiting.Clear(); }
                    bool ok = audio.SetMute(true);
                    wantMuted = audio.GetMute() ?? false;
                    if (ok && audio.GetMute() == false) { steps.Add(step); Fail("said it was muted"); }
                    break;
                case 2:
                    step = "unmute"; mayUnmute = true;
                    audio.SetMute(false);
                    wantMuted = audio.GetMute() ?? false;
                    break;
                case 3 or 4 when !deafened:
                    step = "deafen";
                    mutedByHand = audio.MutePending || audio.GetMute() == true;
                    liveSinceDeafen = mics.Where(m => !m.Muted).ToHashSet();
                    liveAtDeafen = mics.Where(m => !m.Muted && m.Watched).ToHashSet();
                    liveSinceDeafen.UnionWith(mayReturn);
                    alreadyWaiting = mayReturn.ToHashSet();
                    liveAtDeafen.UnionWith(mustReturn);
                    ForgetReturning();
                    audio.BeginDeafen();
                    deafened = true;
                    if (audio.SetMute(true)) { wantMuted = true; break; }
                    step += " (failed)"; mayUnmute = true;
                    Undeafen(step, before, owned);
                    break;
                case 5 when deafened:
                    step = "undeafen"; mayUnmute = true;
                    Connect(audio.GetMute() == null, false); // like the app, make sure it's the right mic
                    if (!deafened) break;
                    Undeafen(step, before, owned);
                    break;
                case 6:
                    step = "other app toggles " + mic.Id; mayUnmute = true;
                    mic.Muted = !mic.Muted;
                    // It can't know about a change made while it wasn't connected to the mic.
                    if (mic.Notices) mic.MutedByApp = false;
                    else unsure.Add(mic);
                    if (!mic.Muted) liveSinceDeafen.Add(mic);
                    // Sometimes it's changed back before the next once-a-second look.
                    if (mic.Notices && !mic.SilentChanges && random.Next(3) == 0)
                    {
                        step += " and back";
                        mic.Muted = !mic.Muted;
                        leftMuted.Remove(mic);
                    }
                    Connect(false, false); // the next once-a-second look
                    if (!mic.Muted && mic.Watched) leftMuted.Remove(mic); // it saw that
                    break;
                case 7:
                    step = "default -> " + mic.Id;
                    windows.Default = mic.Id;
                    if (random.Next(2) == 0) windows.Calls = mic.Id;
                    Connect(false, false);
                    break;
                case 8:
                    chosen = random.Next(3) switch { 0 => "", 1 => Config.AllMics, _ => mic.Id };
                    step = $"pick '{chosen}'";
                    Connect(false, true);
                    break;
                case 9:
                    mic.Plugged = !mic.Plugged;
                    // Windows usually moves to another mic by itself.
                    if (!mic.Plugged && random.Next(4) != 0 && mics.FirstOrDefault(m => m.Plugged) is { } standIn)
                    {
                        if (windows.Default == mic.Id) windows.Default = standIn.Id;
                        if (windows.Calls == mic.Id) windows.Calls = standIn.Id;
                    }
                    step = $"{mic.Id} plugged={mic.Plugged}";
                    Connect(false, false);
                    break;
                case 10:
                    mic.IgnoresMute = !mic.IgnoresMute;
                    mustReturn.Remove(mic);
                    step = $"{mic.Id} ignores mute={mic.IgnoresMute}";
                    break;
                case 11:
                    mic.BreakOpenHandles();
                    step = $"{mic.Id} handle dies";
                    break;
                case 12:
                    windows.CannotTellIfActive = !windows.CannotTellIfActive;
                    step = $"windows can't tell={windows.CannotTellIfActive}";
                    break;
                case 13:
                    mic.FailsRead = !mic.FailsRead;
                    unsure.Add(mic);
                    step = $"{mic.Id} unreadable={mic.FailsRead}";
                    Connect(false, false); // the next once-a-second look
                    break;
                case 14:
                    mic.AnotherAppMutesFirst = true;
                    step = $"another app will mute {mic.Id} just before MicMute does";
                    break;
                default:
                    step = "tick";
                    Connect(audio.GetMute() == null, false);
                    if (wantMuted) audio.RemuteEarlierMics();
                    mustReturn.RemoveWhere(m => !m.Muted || unsure.Contains(m) || windows.CannotTellIfActive);
                    // With no mic in use it waits: the hotkey couldn't mute it again.
                    if (audio.HasEndpoint && !wantMuted && !deafened && mustReturn.FirstOrDefault(m => m.Plugged) is { } stuck)
                    { steps.Add(step); Fail($"{stuck.Id} came back but stayed muted"); }
                    break;
            }
            steps.Add(step);
            foreach (var m in mics) if (!m.Muted) liveSinceDeafen.Add(m);
            for (int m = 0; m < mics.Length; m++)
                if (!mayUnmute && before[m] && !mics[m].Muted)
                {
                    if (!mayReturn.Remove(mics[m])) Fail($"{mics[m].Id} went live");
                    if (audio.GetMute() == true) Fail($"{mics[m].Id} came back live behind a muted icon");
                    if (!owned[m]) Fail($"coming back undid someone else's mute of {mics[m].Id}");
                }
        }

        var atExit = mics.Select(m => m.Muted).ToArray();
        var ownedAtExit = mics.Select(m => m.MutedByApp).ToArray();
        audio.RestoreMutedMics();
        steps.Add("exit");
        for (int m = 0; m < mics.Length; m++)
            if (atExit[m] && !mics[m].Muted && !ownedAtExit[m] && !leftMuted.Contains(mics[m]))
                Fail($"exit undid someone else's mute of {mics[m].Id}");
            else if (mics[m].Muted && ownedAtExit[m] && mics[m].Plugged && !mics[m].IgnoresMute
                && !unsure.Contains(mics[m]) && !windows.CannotTellIfActive)
                Fail($"exit left {mics[m].Id} muted");
        audio.Dispose();
        if (mics.Sum(m => m.OpenHandles) != 0) Fail("leaked handles");
    }
}
