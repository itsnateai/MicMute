namespace MicMute.Tests;

[TestClass]
public static class TestRun
{
    [AssemblyInitialize]
    public static void KeepOutOfTheRealLog(TestContext _) =>
        Log.RedirectTo(Path.Combine(AppContext.BaseDirectory, "test.log"));
}

internal sealed class FakeMic(string id)
{
    public readonly string Id = id;
    private bool _plugged = true;
    public bool Plugged { get => _plugged; set { _plugged = value; if (!value && DiesWhenUnplugged) Generation++; } }
    /// <summary>
    /// False: like a real USB headset. While it's away, open handles still read its last
    /// state and only refuse to change it, and they work again when it's back.
    /// True: open handles are dead for good.
    /// </summary>
    public bool DiesWhenUnplugged;
    private bool _muted;
    /// <summary>Setting this is another app doing it.</summary>
    public bool Muted { get => _muted; set => Change(value, byApp: false); }
    public bool SilentChanges; // Windows doesn't tell us about changes
    public event Action<bool>? OnChange; // true if the app did it
    public void Change(bool muted, bool byApp)
    {
        if (_muted == muted) return;
        _muted = muted;
        if (!SilentChanges) OnChange?.Invoke(byApp);
    }
    public bool RefusesOpen, IgnoresMute, FailsRead, FailsReadAfterWrite;
    public bool AnotherAppMutesFirst; // in the moment before our next mute
    public bool MutedByApp; // who made the current mute
    public int Generation;
    public readonly List<int> Open = new(); // the generation of each open handle
    public int OpenHandles => Open.Count;
    private bool HasWorkingHandle => Plugged && Open.Contains(Generation);
    /// <summary>Whether the app holds a working handle, so it can see changes others make.</summary>
    public bool Watched => HasWorkingHandle && !FailsRead;
    /// <summary>Whether it will find out that another app changed it.</summary>
    public bool Notices => HasWorkingHandle && (!FailsRead || !SilentChanges);
    /// <summary>Like a restart of the Windows audio service.</summary>
    public void BreakOpenHandles() => Generation++;
    /// <summary>Open handles can still be read, but no longer change anything.</summary>
    public void BreakWrites() => WriteGeneration++;
    public int WriteGeneration;
}

internal sealed class FakeWindows(params FakeMic[] mics) : IMicSystem, IMicSession
{
    public string Default = mics.Length > 0 ? mics[0].Id : "";
    public string Calls = mics.Length > 0 ? mics[0].Id : "";
    public bool Down, SpeakersMuted, CannotTellIfActive;
    /// <summary>Process names reported as actively capturing (for idle auto-mute tests).</summary>
    public List<string> ActiveCaptureProcesses = new();

    private FakeMic? Find(string id) => mics.FirstOrDefault(m => m.Id == id);
    public IMicSession Open() => Down ? null! : this;
    public string GetDefaultId(int role)
    {
        string id = role == 0 ? Default : Calls;
        return Find(id) is { Plugged: false, DiesWhenUnplugged: false } ? "" : id;
    }
    public List<string> GetActiveIds() => mics.Where(m => m.Plugged).Select(m => m.Id).ToList();
    public bool? IsActive(string id) => CannotTellIfActive ? null : Find(id)?.Plugged == true;
    public string GetName(string id) => "Mic " + id;
    public IMicHandle OpenMic(string id)
    {
        var mic = Find(id);
        return mic is null || mic.RefusesOpen || (!mic.Plugged && mic.DiesWhenUnplugged) ? null! : new Handle(mic);
    }
    public void Dispose() { }
    public bool GetSpeakerMute() => SpeakersMuted;
    public bool SetSpeakerMute(bool muted) { SpeakersMuted = muted; return true; }
    public List<string> GetActiveCaptureProcessNames() => new(ActiveCaptureProcesses);

    private sealed class Handle : IMicHandle
    {
        private readonly FakeMic _mic;
        private readonly int _generation, _writeGeneration;
        private bool _disposed;
        private bool Dead => _generation != _mic.Generation || (!_mic.Plugged && _mic.DiesWhenUnplugged);
        public Handle(FakeMic mic) { _mic = mic; _writeGeneration = mic.WriteGeneration; _generation = mic.Generation; mic.Open.Add(_generation); mic.OnChange += Notify; }
        public bool ChangedByOther { get; private set; }
        private void Notify(bool byApp) { if (!Dead) ChangedByOther = !byApp; }
        public string Name => "Mic " + _mic.Id;
        public bool? GetMute()
        {
            Assert.IsFalse(_disposed, "read after release");
            return _mic.FailsRead || Dead ? null : _mic.Muted;
        }
        public bool SetMute(bool muted, out bool changed)
        {
            changed = false;
            Assert.IsFalse(_disposed, "write after release");
            if (Dead || _writeGeneration != _mic.WriteGeneration) return false;
            if (!_mic.Plugged) return muted == _mic.Muted;
            if (muted && _mic.AnotherAppMutesFirst)
            {
                _mic.AnotherAppMutesFirst = false;
                // While it can't be read, the app can't know it had gone live before this.
                if (!_mic.Muted) { _mic.Muted = true; _mic.MutedByApp &= !_mic.Notices; }
            }
            if (!_mic.IgnoresMute)
            {
                changed = _mic.Muted != muted;
                if (changed) _mic.MutedByApp = muted;
                _mic.Change(muted, byApp: true);
            }
            if (_mic.FailsReadAfterWrite) _mic.FailsRead = true;
            return true;
        }
        public void Dispose()
        {
            Assert.IsFalse(_disposed, "released twice");
            _disposed = true;
            _mic.Open.Remove(_generation);
            _mic.OnChange -= Notify;
        }
    }
}
