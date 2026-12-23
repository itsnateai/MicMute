using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MicMute.Tests;

/// <summary>
/// Real Windows notifications, on a device named in MICMUTE_TEST_DEVICE: a mic or an idle
/// speaker output that isn't a default. Off unless asked for,
/// because it changes the mute on that device. It puts it back afterwards.
/// </summary>
[TestClass]
[DoNotParallelize]
public class HardwareNotifyTests
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class Enumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumerator
    {
        void EnumAudioEndpoints();
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(in Guid iid, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        void OpenPropertyStore();
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVolume
    {
        void Register(); void Unregister(); void Channels(); void SetDb();
        [PreserveSig] int SetVolume(float level, nint context);
        void GetDb();
        [PreserveSig] int GetVolume(out float level);
        void A(); void B(); void C(); void D();
        [PreserveSig] int SetMute(int muted, nint context);
        [PreserveSig] int GetMute(out int muted);
    }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMeter { [PreserveSig] int GetPeakValue(out float peak); }

    private static bool Soon(Func<bool> check)
    {
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 2000; Thread.Sleep(1)) if (check()) return true;
        return false;
    }

    [TestMethod]
    public void WindowsSaysWhoMutedIt()
    {
        string? id = Environment.GetEnvironmentVariable("MICMUTE_TEST_DEVICE");
        if (string.IsNullOrEmpty(id)) Assert.Inconclusive("set MICMUTE_TEST_DEVICE to run");
        int seconds = int.Parse(Environment.GetEnvironmentVariable("MICMUTE_TEST_SECONDS") ?? "5");

        var windows = (IEnumerator)new Enumerator();
        Assert.IsTrue(windows.GetDevice(id, out var device) >= 0);
        int flow = id.StartsWith("{0.0.1.") ? 1 : 0; // mic or speakers
        foreach (int role in new[] { 0, 2 })
            if (windows.GetDefaultAudioEndpoint(flow, role, out var inUse) >= 0 && inUse.GetId(out string usedId) >= 0)
                Assert.AreNotEqual(id.ToLowerInvariant(), usedId.ToLowerInvariant(), "in use: pick an idle device");
        device.Activate(typeof(IMeter).GUID, 1, 0, out object meter);
        ((IMeter)meter).GetPeakValue(out float peak);
        if (flow == 0) Assert.AreEqual(0f, peak, "something is playing on it");
        device.Activate(typeof(IVolume).GUID, 1, 0, out object o);
        var other = (IVolume)o; // stands in for another app
        other.GetMute(out int before);
        try
        {
            other.SetMute(0, 0);
            using var session = new AudioManager.CoreAudioMics().Open();
            using (var mic = session.OpenMic(id))
            {
                Assert.IsTrue((bool)mic.GetType().GetProperty("Watching", (System.Reflection.BindingFlags)(-1))!.GetValue(mic)!, "not watching");
                Assert.IsTrue(mic.SetMute(true, out bool changed) && changed, "a real change");
                Assert.IsTrue(mic.SetMute(true, out changed) && !changed, "already muted");
                Thread.Sleep(100);
                Assert.IsFalse(mic.ChangedByOther, "ours");
                other.GetVolume(out float level);
                other.SetVolume(level, 0);
                Thread.Sleep(100);
                Assert.IsFalse(mic.ChangedByOther, "a volume change isn't a mute");
                other.SetMute(0, 0);
                other.SetMute(1, 0);
                Assert.IsTrue(Soon(() => mic.ChangedByOther), "unmuted and muted by another app");
                mic.SetMute(false, out _);
                mic.SetMute(true, out _);
                Assert.IsTrue(Soon(() => !mic.ChangedByOther), "ours again");
            }

            // Notifications arriving while handles are opened, used and released.
            int flips = 0, opened = 0;
            Exception? error = null;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            void Loop(Action body)
            {
                try { while (!stop.IsCancellationRequested) body(); }
                catch (Exception ex) { error = ex; stop.Cancel(); }
            }
            Process.GetCurrentProcess().Refresh();
            int handlesBefore = Process.GetCurrentProcess().HandleCount;
            var threads = new[]
            {
                new Thread(() => Loop(() => { other.SetMute(++flips & 1, 0); })),
                new Thread(() => Loop(() =>
                {
                    using var s = new AudioManager.CoreAudioMics().Open();
                    using var mic = s.OpenMic(id);
                    mic.SetMute(true, out _); _ = mic.GetMute(); _ = mic.ChangedByOther;
                    if (++opened % 50 == 0) { GC.Collect(); GC.WaitForPendingFinalizers(); }
                })),
            };
            foreach (var t in threads) t.Start();
            foreach (var t in threads) Assert.IsTrue(t.Join(TimeSpan.FromSeconds(seconds + 20)), "stuck");
            Assert.IsNull(error, error?.ToString());
            GC.Collect(); GC.WaitForPendingFinalizers();
            using var me = Process.GetCurrentProcess();
            Console.WriteLine($"{flips} changes, {opened} handles opened and released, Windows handles {handlesBefore} -> {me.HandleCount}");
            Assert.IsTrue(opened > 100 && flips > 100, "too few to mean anything");
            Assert.IsTrue(me.HandleCount < handlesBefore + 100, $"leak: {handlesBefore} -> {me.HandleCount}");
        }
        finally { other.SetMute(before, 0); }
    }
}
