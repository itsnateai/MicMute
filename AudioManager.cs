using System.Runtime.InteropServices;

namespace MicMute;

/// <summary>
/// Manages microphone mute state via Windows Core Audio COM APIs.
/// Also provides speaker mute control for deafen mode.
/// </summary>
internal sealed class AudioManager : IDisposable
{
    // COM GUIDs
    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static readonly Guid IID_IAudioSessionControl2 = new("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D");

    // PKEY_Device_FriendlyName = {A45C254E-DF1C-4EFD-8020-67D146A850E0}, 14
    private static readonly Guid PKEY_FriendlyName_fmtid = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
    private const int PKEY_FriendlyName_pid = 14;

    // IAudioEndpointVolume vtable offsets (after IUnknown 0-2)
    private const int VT_RegisterControlChangeNotify = 3;
    private const int VT_UnregisterControlChangeNotify = 4;
    private const int VT_SetMute = 14;
    private const int VT_GetMute = 15;
    private const int S_FALSE = 1; // SetMute: it was already like that

    // Sent along with every change we make, so MuteWatcher can tell ours from others'.
    private static readonly Guid OurChange = new("5B0C4E0E-6E0B-4B43-9D3C-0F6C5B7A2D41");

    // IMMDeviceEnumerator vtable
    private const int VT_EnumAudioEndpoints = 3;
    private const int VT_GetDefaultAudioEndpoint = 4;
    private const int VT_GetDevice = 5;

    // IMMDevice vtable
    private const int VT_Activate = 3;
    private const int VT_OpenPropertyStore = 4;
    private const int VT_GetId = 5;
    private const int VT_GetState = 6;

    // IMMDeviceCollection vtable
    private const int VT_Collection_GetCount = 3;
    private const int VT_Collection_Item = 4;

    // Audio-session vtables (for idle auto-mute: which apps are capturing).
    private const int VT_GetSessionEnumerator = 5;  // IAudioSessionManager2 (IAudioSessionManager occupies 3-4)
    private const int VT_Sessions_GetCount = 3;      // IAudioSessionEnumerator
    private const int VT_Sessions_GetSession = 4;    // IAudioSessionEnumerator
    private const int VT_Session_GetState = 3;       // IAudioSessionControl
    private const int VT_Session_GetProcessId = 14;  // IAudioSessionControl2 (IAudioSessionControl occupies 3-11)
    private const int AudioSessionStateActive = 1;

    // IPropertyStore vtable
    private const int VT_PropStore_GetValue = 5;

    // Windows keeps separate default mics: one for general use, one for calls.
    private const int ROLE_CONSOLE = 0;
    private const int ROLE_COMMUNICATIONS = 2;
    private const int DEVICE_STATE_ACTIVE = 1;

    /// <summary>
    /// One mic we hold open. Targets are the mics the user asked for and are what
    /// the icon reports. The others are mics we controlled earlier this session:
    /// they keep following mute changes so a default-device switch can't leave one hot.
    /// </summary>
    private sealed class Endpoint
    {
        public string Id;
        public IMicHandle Mic;
        public bool IsTarget;
        public bool LastMuted;
        /// <summary>It was live when we muted it, and nobody else has touched the mute since.</summary>
        public bool MutedByUs { get => field && !Mic.ChangedByOther; set; }
        public bool MuteOnReturn; // an earlier mic that was live when it was unplugged, and then we muted
        public string Name => Mic.Name;
    }

    private readonly IMicSystem _system;
    private List<Endpoint> _endpoints = new();

    public AudioManager() : this(new CoreAudioMics()) { }
    internal AudioManager(IMicSystem system) => _system = system;

    // Mics we muted and then stopped controlling, unmuted again on exit. We keep watching
    // them, and forget one as soon as it goes live or another app changes it: from then on
    // the mute isn't ours. The handle is null while the mic is away.
    private readonly Dictionary<string, IMicHandle> _leftMuted = new();

    private readonly HashSet<string> _writeFailureLogged = new();

    // Mics that were already muted at launch, probably by our last session.
    private readonly HashSet<string> _adopted = new();

    private bool _deafening;
    private bool _stayMutedAfterDeafen; // the user wants to be muted, deafened or not
    private bool _muteAskedFor; // through MicMute, and not just by deafening

    // Whether each mic was live when this deafen first muted it. Kept by ID, so a mic
    // that drops out, or that the user switches away from, is remembered if it returns.
    private readonly Dictionary<string, bool> _liveBeforeDeafen = new();

    // Mics that undeafen should have unmuted but couldn't reach. Done when they return.
    // One that is there but refuses gets a few tries, as it can need a moment after being
    // plugged in. Not more: going live long after the undeafen would be a surprise.
    private readonly HashSet<string> _bringBack = new();
    private readonly Dictionary<string, int> _failedTries = new();
    private const int MaxTries = 3;

    // The ones that were already waiting when this deafen began.
    private readonly HashSet<string> _alreadyWaiting = new();

    // Mics the user switched away from. We only undo our mute there, nothing more.
    private readonly HashSet<string> _letGo = new();

    private readonly HashSet<string> _held = new(); // every mic we have held this session

    private bool _connectedBefore;
    private bool _connectFailureLogged;
    private bool _disposed;

    public bool HasEndpoint => _endpoints.Exists(e => e.IsTarget);

    /// <summary>True when the chosen mic is missing and the Windows default is standing in.</summary>
    public bool UsingFallback { get; private set; }

    /// <summary>
    /// The user wants to be muted but the last attempt didn't take, so a mic may be
    /// live. Stays set until a mute works or the user asks to be unmuted.
    /// </summary>
    public bool MutePending { get; private set; }

    /// <summary>Mute Lock couldn't mute an earlier mic again, so it may be live.</summary>
    public bool EarlierMicLive { get; private set; }

    public bool MayBeLive => MutePending || EarlierMicLive || UncontrolledNames != "";

    /// <summary>
    /// A mic that is already muted when we first connect was muted by us in an
    /// earlier session that never got to unmute it (shutdown, crash). A guess, for when
    /// there is no <see cref="MuteRecord"/> yet. Never applies with every mic under
    /// control, where some may be muted on purpose.
    /// </summary>
    public bool AdoptMuted { get; set; }

    /// <summary>
    /// Mics the last session muted and never unmuted. If this comes late, one we have
    /// already held this session is skipped: what happened to it since counts for more.
    /// </summary>
    public void TakeOver(IEnumerable<string> ids)
    {
        foreach (string id in ids)
            if (!_held.Contains(id)) _leftMuted.TryAdd(id, null);
    }

    /// <summary>Mics that are muted because of us, in use or not. What exit would unmute.</summary>
    public IEnumerable<string> MutedByUs =>
        _endpoints.Where(IsOurs).Select(e => e.Id).Union(_leftMuted.Keys);

    // The one rule for whose mute it is. One that was there at launch counts only while
    // every mic in use has stayed muted since, which has to be seen for the other ones.
    private bool IsOurs(Endpoint ep) => ep.MutedByUs || (_adopted.Contains(ep.Id) && ep.LastMuted
        && _endpoints.TrueForAll(e => !e.IsTarget || e == ep || Read(e) == true));

    /// <summary>Mics that are live and in our hands, so push-to-talk will mute them again.</summary>
    public IEnumerable<string> LiveMics => _endpoints
        .Where(e => !e.Mic.ChangedByOther && e.Mic.GetMute() == false).Select(e => e.Id);

    /// <summary>False until the first mic is found.</summary>
    public bool HasConnected => _connectedBefore;

    /// <summary>
    /// Names of mics we should control but can't open. They may be live. Empty if
    /// none. Describes the last Connect, so it is still set when no mic could be opened.
    /// </summary>
    public string UncontrolledNames { get; private set; } = "";

    /// <summary>Names of the mics currently in charge, for notifications.</summary>
    public string TargetNames =>
        string.Join(" + ", _endpoints.Where(e => e.IsTarget).Select(e => e.Name));

    /// <summary>
    /// Which mics to control. A chosen mic wins while it is connected. Otherwise
    /// both Windows defaults, so whichever one a call app uses is covered.
    /// </summary>
    internal static List<string> PickTargets(string chosenId, bool chosenActive,
        string defaultId, string communicationsId)
    {
        if (!string.IsNullOrEmpty(chosenId) && chosenActive)
            return new List<string> { chosenId };

        var ids = new List<string>();
        if (!string.IsNullOrEmpty(defaultId))
            ids.Add(defaultId);
        if (!string.IsNullOrEmpty(communicationsId) && communicationsId != defaultId)
            ids.Add(communicationsId);
        return ids;
    }

    /// <summary>
    /// Point at the right mics for this device ID (empty = system default). Cheap
    /// enough to call every second: open handles are reused when nothing changed.
    /// </summary>
    /// <param name="reopen">Replace every handle, for when Windows invalidated them.</param>
    /// <param name="dropOthers">Stop controlling earlier mics (the user picked one explicitly).</param>
    public MicLink Connect(string deviceId, bool reopen = false, bool dropOthers = false)
    {
        // Allow re-initialization even after Dispose (e.g. device hotplug)
        _disposed = false;

        using var session = _system.Open();
        if (session == null)
        {
            UncontrolledNames = "";
            return ConnectFailed("Windows audio isn't available");
        }

        CheckLeftMuted(session);

        bool all = deviceId == Config.AllMics;
        bool chosenActive = !string.IsNullOrEmpty(deviceId) && !all && session.IsActive(deviceId) == true;
        var ids = all
            ? session.GetActiveIds()
            : PickTargets(deviceId, chosenActive,
                session.GetDefaultId(ROLE_CONSOLE), session.GetDefaultId(ROLE_COMMUNICATIONS));

        var previous = _endpoints;
        var oldTargets = previous.Where(e => e.IsTarget).Select(e => e.Id).ToHashSet();

        var next = new List<Endpoint>();
        var uncontrolled = new List<string>();
        foreach (string id in ids)
        {
            var ep = (reopen ? null : previous.Find(e => e.Id == id)) ?? Open(session, id);
            if (ep == null)
            {
                uncontrolled.Add(session.GetName(id));
                continue;
            }
            ep.IsTarget = true;
            next.Add(ep);
        }

        string names = string.Join(" + ", uncontrolled);
        if (names != UncontrolledNames && names != "")
            Log.Warn($"Can't control '{names}'; it may be live");
        UncontrolledNames = names;

        if (next.Count == 0)
            return ConnectFailed("no usable microphone");

        foreach (var old in previous)
        {
            if (next.Exists(e => e.Id == old.Id)) continue;
            var ep = dropOthers ? null : !reopen ? old
                : Open(session, old.Id) ?? (old.MuteOnReturn ? old : null);
            if (ep == null)
            {
                if (IsOurs(old)) LeaveMuted(old.Id, old.Mic); // still open, to keep watching it
                if (dropOthers) _letGo.Add(old.Id);
                continue;
            }
            ep.IsTarget = false;
            next.Add(ep);
        }

        foreach (var old in previous)
            if (!next.Contains(old) && !_leftMuted.ContainsValue(old.Mic)) old.Mic.Dispose();

        // An earlier session would have left all of them muted. If only some are, someone
        // muted those on purpose.
        bool adopt = AdoptMuted && !all && !_connectedBefore && next.TrueForAll(e => e.LastMuted);
        foreach (var ep in next)
        {
            _held.Add(ep.Id);
            _letGo.Remove(ep.Id);
            // A reopened mic is a new object; keep what we know about it.
            var old = previous.Find(e => e.Id == ep.Id);
            bool ours = TakeLeftMuted(ep.Id) || old is { MutedByUs: true };
            ep.MutedByUs = ours && ep.LastMuted;
            if (adopt) _adopted.Add(ep.Id);
            ep.MuteOnReturn |= old is { MuteOnReturn: true };
        }
        _connectedBefore = true;

        _endpoints = next;
        foreach (var ep in next.Where(e => e.MuteOnReturn && session.IsActive(e.Id) == true).ToList())
        {
            ep.MuteOnReturn = false;
            if (!ep.IsTarget && !Write(ep, true)) MutePending = true;
        }
        _connectFailureLogged = false;
        UsingFallback = !string.IsNullOrEmpty(deviceId) && !all && !chosenActive;

        return oldTargets.SetEquals(next.Where(e => e.IsTarget).Select(e => e.Id))
            ? MicLink.Unchanged : MicLink.Changed;
    }

    private MicLink ConnectFailed(string reason)
    {
        // Once per outage: this is retried for as long as no mic is plugged in.
        if (!_connectFailureLogged)
        {
            _connectFailureLogged = true;
            Log.Warn("Connect: " + reason);
        }
        Release();
        return MicLink.None;
    }

    public void Release()
    {
        foreach (var ep in _endpoints) Read(ep); // one last look, in case it has gone live
        foreach (var ep in _endpoints.Where(IsOurs).ToList()) LeaveMuted(ep.Id, null);
        foreach (var ep in _endpoints) ep.Mic.Dispose();
        _endpoints.Clear();
        UsingFallback = false;
        MutePending = false;
        EarlierMicLive = false;
    }

    /// <summary>
    /// Get the current mute state, read live from Windows. True only if every
    /// target mic is muted. Null if there is no mic or one can't be read.
    /// </summary>
    public bool? GetMute()
    {
        if (!HasEndpoint)
            return null;

        bool all = true, unreadable = false;
        foreach (var ep in _endpoints)
        {
            bool? muted = Read(ep); // earlier mics too, to notice when another app changes them
            if (!ep.IsTarget) continue;
            unreadable |= muted == null;
            all &= muted == true;
        }
        if (!unreadable && !all && !MutePending) // it's live again
        {
            _muteAskedFor = false;
            ForgetMuteOnReturn();
        }
        return unreadable ? null : all;
    }

    /// <summary>
    /// Set the mute state on every mic we control. Returns true only after
    /// reading the state back and finding that it took effect.
    /// </summary>
    public bool SetMute(bool muted)
    {
        MutePending = false;
        EarlierMicLive = false;
        if (!muted) _muteAskedFor = false;
        else if (!_deafening) _muteAskedFor = true;
        if (muted) _bringBack.Clear();
        if (!HasEndpoint)
            return false;

        bool ok = true;
        foreach (var ep in _endpoints.ToArray())
        {
            ep.MuteOnReturn = false;
            if (Write(ep, muted)) continue;
            if (!ep.IsTarget && IsUnplugged(ep.Id))
                ep.MuteOnReturn = muted; // it can't be live while it's away
            else
                ok = false;
        }
        MutePending = muted && !ok;
        return ok;
    }

    public bool GetSpeakerMute() => _system.GetSpeakerMute();
    public bool SetSpeakerMute(bool muted) => _system.SetSpeakerMute(muted);

    /// <summary>Process names of apps actively capturing a mic (for idle auto-mute).</summary>
    public List<string> GetActiveCaptureProcessNames() => _system.GetActiveCaptureProcessNames();

    /// <summary>Call before muting for deafen, so that <see cref="EndDeafen"/> can undo it.</summary>
    public void BeginDeafen()
    {
        _deafening = true;
        _stayMutedAfterDeafen = MutePending || GetMute() == true;
        _liveBeforeDeafen.Clear();
        foreach (string id in _bringBack) _liveBeforeDeafen[id] = true; // still muted from the last one
        _alreadyWaiting.Clear();
        _alreadyWaiting.UnionWith(_bringBack);
        _bringBack.Clear();
    }

    /// <summary>
    /// Unmute only what deafen muted, and only while that mute is still ours. A mic
    /// that was muted before, or that we aren't sure about, stays muted. A mute that
    /// is still failing is only retried if the user wanted it apart from the deafen.
    /// </summary>
    public bool EndDeafen()
    {
        ReopenDeadHandles();
        if (_stayMutedAfterDeafen)
        {
            _bringBack.UnionWith(_alreadyWaiting);
            _bringBack.ExceptWith(_endpoints.Where(e => e.IsTarget).Select(e => e.Id));
        }
        else
        {
            _bringBack.UnionWith(_liveBeforeDeafen.Where(m => m.Value).Select(m => m.Key));
            ForgetMuteOnReturn();
        }
        _failedTries.Clear();
        bool ok = BringBackMics(out _, out _);

        // With the mics in use muted, only an earlier one can still be failing. Leave that
        // one alone unless the user asked for a mute.
        MutePending &= _stayMutedAfterDeafen && (_muteAskedFor || GetMute() != true);
        ForgetDeafen();
        return ok;
    }

    /// <summary>
    /// Unmute the mics that deafen muted, once it's over. One that is unplugged waits until
    /// it's back, and an earlier one waits while the mic in use is muted. Muting cancels it.
    /// </summary>
    /// <param name="inUse">One of them is in use now, so what the icon shows has changed.</param>
    /// <param name="gaveUp">One has now refused too often, and stays muted.</param>
    /// <returns>False if one is there but wouldn't unmute.</returns>
    public bool BringBackMics(out bool inUse, out bool gaveUp)
    {
        inUse = gaveUp = false;
        if (_bringBack.Count == 0) return true;
        using var session = _system.Open();
        if (session == null) return true; // later

        bool ok = true;
        bool IsInUse(string id) => _endpoints.Exists(e => e.IsTarget && e.Id == id);
        foreach (string id in _bringBack.OrderByDescending(IsInUse).ToArray())
        {
            // The ones in use come first. The rest only follow once one of those is live,
            // or they would be live behind an icon that says muted.
            if (!IsInUse(id) && !_endpoints.Exists(e => e.IsTarget && Read(e) == false)) break;
            if (session.IsActive(id) == false) continue; // unplugged: later

            var ep = _endpoints.Find(e => e.Id == id);
            bool held = ep != null;
            if (!held)
            {
                if (!_leftMuted.TryGetValue(id, out var mic))
                {
                    _bringBack.Remove(id); // it's live, or the mute isn't ours any more
                    continue;
                }
                if (mic == null) continue; // away: later
                ep = new Endpoint { Id = id, Mic = mic, MutedByUs = true };
            }
            if (Read(ep) == null) Reopen(ep);
            if (!held) _leftMuted[id] = ep.Mic; // it may be a new handle
            if (Read(ep) == null) continue; // later
            if (!held && !_letGo.Contains(id))
            {
                // It's about to go live, so it has to follow the next mute.
                _leftMuted.Remove(id);
                _endpoints.Add(ep);
                held = true;
            }

            bool done = !ep.MutedByUs || Write(ep, false);
            ok &= done;
            int failed = done ? 0 : _failedTries[id] = _failedTries.GetValueOrDefault(id) + 1;
            if (done || failed == MaxTries) _bringBack.Remove(id);
            gaveUp |= failed == MaxTries;
            inUse |= done && ep.IsTarget;
            if (held) continue;
            _leftMuted[id] = ep.Mic; // it may have been reopened
            if (done) TakeLeftMuted(id);
        }
        return ok;
    }

    /// <summary>A mic in use is still waiting to be unmuted by <see cref="BringBackMics"/>.</summary>
    public bool BringingBackMicInUse => _endpoints.Exists(e => e.IsTarget && _bringBack.Contains(e.Id));

    // Look at the mics we left muted, and forget those whose mute isn't ours any more.
    private void CheckLeftMuted(IMicSession session)
    {
        foreach (string id in _leftMuted.Keys.ToArray())
        {
            var mic = _leftMuted[id];
            bool changed = mic is { ChangedByOther: true };
            if (mic != null && !changed && mic.GetMute() == null)
            {
                mic.Dispose(); // unplugged, or a dead handle
                mic = null;
            }
            if (mic == null && session.IsActive(id) != false) mic = session.OpenMic(id);
            _leftMuted[id] = mic;
            if (changed || mic?.GetMute() == false) TakeLeftMuted(id);
        }
    }

    private void ForgetMuteOnReturn()
    {
        foreach (var ep in _endpoints) ep.MuteOnReturn = false;
    }

    private void LeaveMuted(string id, IMicHandle mic)
    {
        if (_leftMuted.TryGetValue(id, out var before) && before != mic) before?.Dispose();
        _leftMuted[id] = mic;
        _adopted.Remove(id); // tracked here from now on
    }

    // Stop tracking a mic we left muted. True if the mute was still ours.
    private bool TakeLeftMuted(string id)
    {
        if (!_leftMuted.Remove(id, out var mic)) return false;
        bool ours = mic is not { ChangedByOther: true };
        mic?.Dispose();
        return ours;
    }

    /// <summary>The user is muting by hand while deafened, so undeafen must not undo it.</summary>
    public void KeepMutedAfterDeafen()
    {
        _stayMutedAfterDeafen = _muteAskedFor = true;
        _alreadyWaiting.Clear();
    }

    /// <summary>Forget the deafen without touching any mic.</summary>
    public void ForgetDeafen()
    {
        _deafening = false;
        _liveBeforeDeafen.Clear();
    }

    /// <summary>
    /// For Mute Lock: mute again any earlier mic that something else unmuted. The
    /// icon only follows the targets, so nothing else would notice. False if one stayed live.
    /// </summary>
    public bool RemuteEarlierMics()
    {
        bool ok = true;
        foreach (var ep in _endpoints)
        {
            if (ep.IsTarget) continue;
            if (Read(ep) == true || IsUnplugged(ep.Id)) continue; // unplugged, so it can't be live
            ok &= Write(ep, true);
        }
        EarlierMicLive = !ok;
        return ok;
    }

    // The only way to tell. An unplugged mic's open handle can still read its last state;
    // it just won't change it. False if Windows can't say.
    private bool IsUnplugged(string id)
    {
        using var session = _system.Open();
        return session?.IsActive(id) == false;
    }

    private void ReopenDeadHandles()
    {
        foreach (var ep in _endpoints)
            if (Read(ep) == null) Reopen(ep);
    }

    // A mic that can't be read may only have a dead handle, so try a new one.
    // False if it's unplugged. Null if we can't tell, which must not count as gone.
    private bool? Reopen(Endpoint ep)
    {
        using var session = _system.Open();
        bool? active = session?.IsActive(ep.Id);
        if (active == true && session.OpenMic(ep.Id) is { } fresh)
        {
            ep.MutedByUs = ep.MutedByUs; // the old handle may know that another app changed it
            ep.Mic.Dispose();
            ep.Mic = fresh;
        }
        return active;
    }

    /// <summary>
    /// Unmute the mics we muted, including ones we stopped controlling, so
    /// quitting doesn't leave the user with a mic that is mysteriously silent.
    /// </summary>
    public void RestoreMutedMics()
    {
        ReopenDeadHandles();
        // Only ours: a mic that was muted some other way stays muted.
        foreach (var ep in _endpoints.Where(IsOurs).ToList())
        {
            if (!IsUnplugged(ep.Id) && Write(ep, false)) continue;
            ep.MutedByUs = false;
            LeaveMuted(ep.Id, null); // for another try below, or the next session
        }

        if (_leftMuted.Count == 0) return;
        using var session = _system.Open();
        if (session == null) return;
        CheckLeftMuted(session);
        foreach (string id in _leftMuted.Keys.ToArray())
        {
            if (_leftMuted[id] is not { } mic || session.IsActive(id) == false) continue; // away: left for the next session
            var ep = new Endpoint { Id = id, Mic = mic };
            bool done = Write(ep, false);
            _leftMuted[id] = ep.Mic; // it may have been reopened
            if (done) TakeLeftMuted(id);
        }
    }

    private Endpoint Open(IMicSession session, string id)
    {
        var mic = session.OpenMic(id);
        if (mic == null) return null;
        var ep = new Endpoint { Id = id, Mic = mic };
        if (Read(ep) != null) return ep;
        mic.Dispose(); // no usable mute control on this one
        return null;
    }

    private bool? Read(Endpoint ep)
    {
        if (ep.Mic.ChangedByOther) _adopted.Remove(ep.Id);
        bool? muted = ep.Mic.GetMute();
        if (muted == null) return null;
        ep.LastMuted = muted.Value;
        if (!ep.LastMuted) WentLive(ep);
        return muted;
    }

    // A later mute isn't ours unless we do it.
    private void WentLive(Endpoint ep)
    {
        ep.MutedByUs = false;
        _adopted.Remove(ep.Id);
    }

    private bool Write(Endpoint ep, bool muted)
    {
        // The handle may be dead, or still read but no longer take changes.
        if (TryWrite(ep, muted) || (Reopen(ep) == true && TryWrite(ep, muted)))
        {
            _writeFailureLogged.Remove(ep.Id);
            return true;
        }
        if (_writeFailureLogged.Add(ep.Id)) // retried every second, so log the first of a run only
            Log.Warn($"SetMute({muted}) did not take effect on '{ep.Name}'");
        return false;
    }

    private bool TryWrite(Endpoint ep, bool muted)
    {
        bool? before = Read(ep);
        bool wasLive = before == false;
        if (_deafening && muted && before != null) _liveBeforeDeafen.TryAdd(ep.Id, wasLive);
        bool accepted = ep.Mic.SetMute(muted, out bool changed);
        // Noted before the check below, which can fail even though the mute worked.
        // If Windows says nothing changed, another app muted it just before we did.
        if (accepted && changed && muted && wasLive) ep.MutedByUs = true;
        if (accepted && changed && !muted) WentLive(ep);
        return accepted && Read(ep) == muted;
    }

    // ── Windows Core Audio ───────────────────────────────────────────────

    internal sealed class CoreAudioMics : IMicSystem
    {
        public IMicSession Open()
        {
            nint pEnum = CreateEnumerator();
            return pEnum == 0 ? null : new Session(pEnum);
        }

        public bool GetSpeakerMute() => ReadSpeakerMute();
        public bool SetSpeakerMute(bool muted) => WriteSpeakerMute(muted);

        public List<string> GetActiveCaptureProcessNames()
        {
            nint pEnum = CreateEnumerator();
            if (pEnum == 0) return new List<string>();
            try { return AudioManager.GetActiveCaptureProcessNames(pEnum); }
            finally { Marshal.Release(pEnum); }
        }

        private sealed class Session(nint pEnum) : IMicSession
        {
            public string GetDefaultId(int role) => AudioManager.GetDefaultId(pEnum, role);
            public List<string> GetActiveIds() => AudioManager.GetActiveIds(pEnum);
            public bool? IsActive(string id) => AudioManager.IsActive(pEnum, id);
            public string GetName(string id) => AudioManager.GetName(pEnum, id);
            public IMicHandle OpenMic(string id) => AudioManager.OpenMic(pEnum, id);
            public void Dispose() => Marshal.Release(pEnum);
        }
    }

    /// <summary>
    /// Windows calls this, on one of its own threads, when a mic's mute or volume changes.
    /// It only takes a note. It must never block, throw, or call back into Windows audio.
    /// </summary>
    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(nint pData);
    }

    internal sealed class MuteWatcher : IAudioEndpointVolumeCallback
    {
        private const int Unknown = -1;
        private int _muted = Unknown;
        public volatile bool ChangedByOther;

        /// <summary>What it was to begin with, if that could be read and nothing has changed it yet.</summary>
        public void StartFrom(bool? muted)
        {
            if (muted != null) Interlocked.CompareExchange(ref _muted, muted.Value ? 1 : 0, Unknown);
        }

        public int OnNotify(nint pData)
        {
            if (pData == 0) return 0;
            // AUDIO_VOLUME_NOTIFICATION_DATA starts with the GUID, then the mute state.
            int now = Marshal.ReadInt32(pData, 16) != 0 ? 1 : 0;
            int before = Interlocked.Exchange(ref _muted, now);
            if (before == now || before == Unknown) return 0; // only the volume changed, or we can't tell
            ChangedByOther = Marshal.PtrToStructure<Guid>(pData) != OurChange;
            return 0;
        }
    }

    private sealed class CoreAudioMic : IMicHandle
    {
        private readonly string name;
        private readonly nint pVolume;
        private readonly MuteWatcher _watcher = new();
        private readonly nint _pNotify; // 0 if Windows won't notify us; everything else still works

        public CoreAudioMic(string name, nint pVolume)
        {
            this.name = name;
            this.pVolume = pVolume;
            try
            {
                nint p = Marshal.GetComInterfaceForObject<MuteWatcher, IAudioEndpointVolumeCallback>(_watcher);
                int hr = ComCall_Notify(pVolume, VT_RegisterControlChangeNotify, p);
                if (hr >= 0) _pNotify = p;
                else
                {
                    Marshal.Release(p);
                    Log.Warn($"Can't watch '{name}' for mute changes, hr=0x{hr:X8}");
                }
            }
            catch (Exception ex) { Log.Warn("Can't watch for mute changes: " + ex.Message); }
            _watcher.StartFrom(GetMute());
        }

        public string Name => name;
        public bool ChangedByOther => _watcher.ChangedByOther;
        internal bool Watching => _pNotify != 0;

        public bool? GetMute()
        {
            try { return ComCall_GetMute(pVolume, out int muted) < 0 ? null : muted != 0; }
            catch (Exception ex)
            {
                Log.Warn("GetMute threw: " + ex.Message);
                return null;
            }
        }

        public bool SetMute(bool muted, out bool changed)
        {
            try
            {
                int hr = ComCall_SetMute(pVolume, muted ? 1 : 0);
                changed = hr >= 0 && hr != S_FALSE;
                if (changed) _watcher.ChangedByOther = false; // the notification can come a moment later
                return hr >= 0;
            }
            catch (Exception ex)
            {
                changed = false;
                Log.Warn("SetMute threw: " + ex.Message);
                return false;
            }
        }

        public void Dispose()
        {
            if (_pNotify != 0)
            {
                try { ComCall_Notify(pVolume, VT_UnregisterControlChangeNotify, _pNotify); }
                catch (Exception ex) { Log.Warn("Unregister threw: " + ex.Message); }
                Marshal.Release(_pNotify);
            }
            Marshal.Release(pVolume);
        }
    }

    private static nint CreateEnumerator()
    {
        var clsid = CLSID_MMDeviceEnumerator;
        var iid = IID_IMMDeviceEnumerator;
        int hr = CoCreateInstance(ref clsid, 0, 1 /*CLSCTX_INPROC_SERVER*/, ref iid, out nint pEnum);
        return hr < 0 ? 0 : pEnum;
    }

    // ── Idle auto-mute: which apps are actively capturing the mic ────────
    // All capture devices are scanned, so a call routed through a virtual mic
    // is still seen. Returns process names of sessions in the Active state.
    // Ported from @WolverStones' MicMute fork.

    private static List<string> GetActiveCaptureProcessNames(nint pEnum)
    {
        var names = new List<string>();
        int hr = ComCall_EnumEndpoints(pEnum, out nint pCollection);
        if (hr < 0 || pCollection == 0)
            return names;
        try
        {
            if (ComCall_GetCount(pCollection, out int count) < 0)
                return names;
            for (int i = 0; i < count; i++)
            {
                if (ComCall_Item(pCollection, i, out nint pDev) < 0 || pDev == 0)
                    continue;
                try { AddActiveSessionProcessNames(pDev, names); }
                finally { Marshal.Release(pDev); }
            }
        }
        finally { Marshal.Release(pCollection); }
        return names;
    }

    private static void AddActiveSessionProcessNames(nint pDev, List<string> names)
    {
        int hr = ComCall_ActivateInterface(pDev, IID_IAudioSessionManager2, out nint pManager);
        if (hr < 0 || pManager == 0)
            return;
        try
        {
            nint managerVtable = Marshal.ReadIntPtr(pManager);
            nint enumeratorFn = Marshal.ReadIntPtr(managerVtable, VT_GetSessionEnumerator * nint.Size);
            var getEnumerator = Marshal.GetDelegateForFunctionPointer<GetSessionEnumeratorDelegate>(enumeratorFn);
            if (getEnumerator(pManager, out nint pSessions) < 0 || pSessions == 0)
                return;
            try
            {
                nint sessionsVtable = Marshal.ReadIntPtr(pSessions);
                nint countFn = Marshal.ReadIntPtr(sessionsVtable, VT_Sessions_GetCount * nint.Size);
                nint itemFn = Marshal.ReadIntPtr(sessionsVtable, VT_Sessions_GetSession * nint.Size);
                var getCount = Marshal.GetDelegateForFunctionPointer<GetCountDelegate>(countFn);
                var getSession = Marshal.GetDelegateForFunctionPointer<ItemDelegate>(itemFn);
                if (getCount(pSessions, out int count) < 0)
                    return;
                for (int i = 0; i < count; i++)
                {
                    if (getSession(pSessions, i, out nint pControl) < 0 || pControl == 0)
                        continue;
                    try
                    {
                        string name = GetActiveSessionProcessName(pControl);
                        if (name != null)
                            names.Add(name);
                    }
                    finally { Marshal.Release(pControl); }
                }
            }
            finally { Marshal.Release(pSessions); }
        }
        finally { Marshal.Release(pManager); }
    }

    private static string GetActiveSessionProcessName(nint pControl)
    {
        nint vtable = Marshal.ReadIntPtr(pControl);
        nint stateFn = Marshal.ReadIntPtr(vtable, VT_Session_GetState * nint.Size);
        var getState = Marshal.GetDelegateForFunctionPointer<GetSessionStateDelegate>(stateFn);
        if (getState(pControl, out int state) < 0 || state != AudioSessionStateActive)
            return null;

        var iid = IID_IAudioSessionControl2;
        if (Marshal.QueryInterface(pControl, in iid, out nint pControl2) < 0 || pControl2 == 0)
            return null;
        try
        {
            nint vtable2 = Marshal.ReadIntPtr(pControl2);
            nint pidFn = Marshal.ReadIntPtr(vtable2, VT_Session_GetProcessId * nint.Size);
            var getProcessId = Marshal.GetDelegateForFunctionPointer<GetSessionProcessIdDelegate>(pidFn);
            if (getProcessId(pControl2, out uint pid) < 0 || pid == 0)
                return null;

            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (ArgumentException) { return null; }        // process exited after enumeration
        catch (InvalidOperationException) { return null; }
        finally { Marshal.Release(pControl2); }
    }

    private static string GetDefaultId(nint pEnum, int role)
    {
        int hr = ComCall_GetDefaultEndpoint(pEnum, role, out nint pDev);
        if (hr < 0 || pDev == 0) return "";
        try { return GetDeviceId(pDev); }
        finally { Marshal.Release(pDev); }
    }

    private static List<string> GetActiveIds(nint pEnum)
    {
        var ids = new List<string>();
        int hr = ComCall_EnumEndpoints(pEnum, out nint pCollection);
        if (pCollection == 0) return ids;
        try
        {
            if (hr < 0 || ComCall_GetCount(pCollection, out int count) < 0) return ids;
            for (int i = 0; i < count; i++)
            {
                if (ComCall_Item(pCollection, i, out nint pDev) < 0 || pDev == 0) continue;
                try
                {
                    string id = GetDeviceId(pDev);
                    if (id != "") ids.Add(id);
                }
                finally { Marshal.Release(pDev); }
            }
        }
        finally { Marshal.Release(pCollection); }
        return ids;
    }

    // GetDevice also succeeds for unplugged mics, so the state has to be checked.
    private static bool? IsActive(nint pEnum, string id)
    {
        const int E_NOTFOUND = unchecked((int)0x80070490);
        int hr = ComCall_GetDevice(pEnum, id, out nint pDev);
        if (hr == E_NOTFOUND) return false;
        if (hr < 0 || pDev == 0) return null;
        try { return ComCall_GetState(pDev, out int state) < 0 ? null : state == DEVICE_STATE_ACTIVE; }
        finally { Marshal.Release(pDev); }
    }

    private static string GetName(nint pEnum, string id)
    {
        int hr = ComCall_GetDevice(pEnum, id, out nint pDev);
        if (hr < 0 || pDev == 0) return "a microphone";
        try
        {
            string name = GetDeviceFriendlyName(pDev);
            return string.IsNullOrEmpty(name) ? "a microphone" : name;
        }
        finally { Marshal.Release(pDev); }
    }

    private static CoreAudioMic OpenMic(nint pEnum, string id)
    {
        int hr = ComCall_GetDevice(pEnum, id, out nint pDev);
        if (hr < 0 || pDev == 0) return null;
        try
        {
            hr = ComCall_Activate(pDev, out nint pAEV);
            // A1-F02 / A4-F02: if Activate fails but driver wrote pAEV non-zero, release defensively
            if (hr < 0 || pAEV == 0)
            {
                if (pAEV != 0) Marshal.Release(pAEV);
                return null;
            }
            string name = GetDeviceFriendlyName(pDev);
            return new CoreAudioMic(string.IsNullOrEmpty(name) ? "microphone" : name, pAEV);
        }
        finally
        {
            Marshal.Release(pDev);
        }
    }

    /// <summary>
    /// Enumerate active capture (microphone) devices.
    /// </summary>
    public static List<AudioDevice> EnumerateCaptureDevices()
    {
        var devices = new List<AudioDevice>();

        var clsid = CLSID_MMDeviceEnumerator;
        var iid = IID_IMMDeviceEnumerator;
        int hr = CoCreateInstance(ref clsid, 0, 1, ref iid, out nint pEnum);
        if (hr < 0 || pEnum == 0)
            return devices;

        try
        {
            // EnumAudioEndpoints(eCapture=1, DEVICE_STATE_ACTIVE=1)
            hr = ComCall_EnumEndpoints(pEnum, out nint pCollection);

            // A1-F15: move the early-return inside the inner try so the finally's
            // Marshal.Release(pCollection) runs even on HRESULT-violation where the
            // driver may have written a non-zero pCollection before failing.
            try
            {
                if (hr < 0 || pCollection == 0)
                    return devices;

                hr = ComCall_GetCount(pCollection, out int count);
                if (hr < 0)
                    return devices;

                for (int i = 0; i < count; i++)
                {
                    hr = ComCall_Item(pCollection, i, out nint pDev);
                    if (hr < 0 || pDev == 0)
                        continue;

                    try
                    {
                        string devId = GetDeviceId(pDev);
                        string name = GetDeviceFriendlyName(pDev);
                        if (!string.IsNullOrEmpty(devId) && !string.IsNullOrEmpty(name))
                            devices.Add(new AudioDevice(name, devId));
                    }
                    finally
                    {
                        Marshal.Release(pDev);
                    }
                }
            }
            finally
            {
                if (pCollection != 0) Marshal.Release(pCollection);
            }
        }
        finally
        {
            Marshal.Release(pEnum);
        }

        return devices;
    }

    /// <summary>
    /// Get speaker (render) mute state for deafen mode.
    /// </summary>
    private static bool ReadSpeakerMute()
    {
        nint pAEV = GetDefaultRenderEndpointVolume();
        if (pAEV == 0)
            return false;
        try
        {
            int hr = ComCall_GetMute(pAEV, out int muted);
            return hr >= 0 && muted != 0;
        }
        catch (Exception ex)
        {
            Log.Warn("ReadSpeakerMute threw: " + ex.Message);
            return false;
        }
        finally
        {
            Marshal.Release(pAEV);
        }
    }

    /// <summary>
    /// Set speaker (render) mute state for deafen mode.
    /// </summary>
    /// <returns>True if Windows accepted the change.</returns>
    private static bool WriteSpeakerMute(bool muted)
    {
        nint pAEV = GetDefaultRenderEndpointVolume();
        if (pAEV == 0)
            return false;
        try
        {
            return ComCall_SetMute(pAEV, muted ? 1 : 0) >= 0;
        }
        catch (Exception ex)
        {
            Log.Warn("WriteSpeakerMute threw: " + ex.Message);
            return false;
        }
        finally
        {
            Marshal.Release(pAEV);
        }
    }

    private static nint GetDefaultRenderEndpointVolume()
    {
        var clsid = CLSID_MMDeviceEnumerator;
        var iid = IID_IMMDeviceEnumerator;
        int hr = CoCreateInstance(ref clsid, 0, 1, ref iid, out nint pEnum);
        if (hr < 0 || pEnum == 0)
            return 0;

        try
        {
            // GetDefaultAudioEndpoint(eRender=0, eConsole=0)
            hr = ComCall_GetDefaultRenderEndpoint(pEnum, out nint pDev);
            if (hr < 0 || pDev == 0)
                return 0;

            try
            {
                hr = ComCall_Activate(pDev, out nint pAEV);
                // A3-F12: log on failure so bad service state doesn't look like "no speakers"
                // A1-F03: if driver wrote pAEV non-zero before failing, release defensively
                if (hr < 0)
                {
                    Log.Warn($"GetDefaultRenderEndpointVolume: Activate failed, hr=0x{hr:X8}");
                    if (pAEV != 0) Marshal.Release(pAEV);
                    return 0;
                }
                return pAEV;
            }
            finally
            {
                Marshal.Release(pDev);
            }
        }
        finally
        {
            Marshal.Release(pEnum);
        }
    }

    private static string GetDeviceId(nint pDev)
    {
        // IMMDevice::GetId
        nint vtable = Marshal.ReadIntPtr(pDev);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_GetId * nint.Size);
        var getId = Marshal.GetDelegateForFunctionPointer<GetIdDelegate>(fnPtr);
        int hr = getId(pDev, out nint pIdStr);
        if (hr < 0 || pIdStr == 0)
            return "";
        // A4-F04: ensure FreeCoTaskMem runs even if PtrToStringUni throws
        try
        {
            return Marshal.PtrToStringUni(pIdStr) ?? "";
        }
        finally
        {
            Marshal.FreeCoTaskMem(pIdStr);
        }
    }

    private static string GetDeviceFriendlyName(nint pDev)
    {
        // IMMDevice::OpenPropertyStore(STGM_READ=0)
        nint vtable = Marshal.ReadIntPtr(pDev);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_OpenPropertyStore * nint.Size);
        var openProps = Marshal.GetDelegateForFunctionPointer<OpenPropertyStoreDelegate>(fnPtr);
        int hr = openProps(pDev, 0, out nint pStore);
        if (hr < 0 || pStore == 0)
            return "";

        try
        {
            // Build PROPERTYKEY struct
            byte[] pkeyBytes = new byte[20];
            PKEY_FriendlyName_fmtid.TryWriteBytes(pkeyBytes);
            BitConverter.TryWriteBytes(pkeyBytes.AsSpan(16), PKEY_FriendlyName_pid);

            // Allocate PROPVARIANT (24 bytes)
            nint pv = Marshal.AllocCoTaskMem(24);
            for (int i = 0; i < 24; i++)
                Marshal.WriteByte(pv, i, 0);

            try
            {
                nint storeVtable = Marshal.ReadIntPtr(pStore);
                nint getValuePtr = Marshal.ReadIntPtr(storeVtable, VT_PropStore_GetValue * nint.Size);

                nint pkeyMem = Marshal.AllocCoTaskMem(20);
                try
                {
                    Marshal.Copy(pkeyBytes, 0, pkeyMem, 20);
                    var getValue = Marshal.GetDelegateForFunctionPointer<GetValueDelegate>(getValuePtr);
                    hr = getValue(pStore, pkeyMem, pv);
                    if (hr < 0)
                        return "";

                    short vt = Marshal.ReadInt16(pv);
                    if (vt == 31) // VT_LPWSTR
                    {
                        nint pStr = Marshal.ReadIntPtr(pv, 8);
                        return pStr != 0 ? (Marshal.PtrToStringUni(pStr) ?? "") : "";
                    }
                    return "";
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pkeyMem);
                }
            }
            finally
            {
                // A1-F01: PropVariantClear unconditional — handles HRESULT-violation where
                // callee wrote VT+payload before failing; must precede FreeCoTaskMem.
                PropVariantClear(pv);
                Marshal.FreeCoTaskMem(pv);
            }
        }
        finally
        {
            Marshal.Release(pStore);
        }
    }

    // COM call helpers using manual vtable dispatch

    private static int ComCall_GetDefaultEndpoint(nint pEnum, int role, out nint pDev)
    {
        // IMMDeviceEnumerator::GetDefaultAudioEndpoint(eCapture=1, role)
        nint vtable = Marshal.ReadIntPtr(pEnum);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_GetDefaultAudioEndpoint * nint.Size);
        var fn = Marshal.GetDelegateForFunctionPointer<GetDefaultEndpointDelegate>(fnPtr);
        return fn(pEnum, 1, role, out pDev);
    }

    private static int ComCall_GetDefaultRenderEndpoint(nint pEnum, out nint pDev)
    {
        // IMMDeviceEnumerator::GetDefaultAudioEndpoint(eRender=0, eConsole=0)
        nint vtable = Marshal.ReadIntPtr(pEnum);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_GetDefaultAudioEndpoint * nint.Size);
        var fn = Marshal.GetDelegateForFunctionPointer<GetDefaultEndpointDelegate>(fnPtr);
        return fn(pEnum, 0, 0, out pDev);
    }

    private static int ComCall_GetDevice(nint pEnum, string deviceId, out nint pDev)
    {
        nint vtable = Marshal.ReadIntPtr(pEnum);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_GetDevice * nint.Size);
        var fn = Marshal.GetDelegateForFunctionPointer<GetDeviceDelegate>(fnPtr);
        return fn(pEnum, deviceId, out pDev);
    }

    private static int ComCall_GetState(nint pDev, out int state)
    {
        // IMMDevice::GetState
        nint vtable = Marshal.ReadIntPtr(pDev);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_GetState * nint.Size);
        var fn = Marshal.GetDelegateForFunctionPointer<GetStateDelegate>(fnPtr);
        return fn(pDev, out state);
    }

    private static int ComCall_EnumEndpoints(nint pEnum, out nint pCollection)
    {
        nint vtable = Marshal.ReadIntPtr(pEnum);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_EnumAudioEndpoints * nint.Size);
        var fn = Marshal.GetDelegateForFunctionPointer<EnumEndpointsDelegate>(fnPtr);
        return fn(pEnum, 1, 1, out pCollection); // eCapture=1, ACTIVE=1
    }

    private static int ComCall_GetCount(nint pCollection, out int count)
    {
        nint vtable = Marshal.ReadIntPtr(pCollection);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_Collection_GetCount * nint.Size);
        var fn = Marshal.GetDelegateForFunctionPointer<GetCountDelegate>(fnPtr);
        return fn(pCollection, out count);
    }

    private static int ComCall_Item(nint pCollection, int index, out nint pDev)
    {
        nint vtable = Marshal.ReadIntPtr(pCollection);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_Collection_Item * nint.Size);
        var fn = Marshal.GetDelegateForFunctionPointer<ItemDelegate>(fnPtr);
        return fn(pCollection, index, out pDev);
    }

    private static int ComCall_Activate(nint pDev, out nint pAEV)
    {
        nint vtable = Marshal.ReadIntPtr(pDev);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_Activate * nint.Size);
        var fn = Marshal.GetDelegateForFunctionPointer<ActivateDelegate>(fnPtr);
        var iidAEV = IID_IAudioEndpointVolume;
        return fn(pDev, in iidAEV, 1, 0, out pAEV);
    }

    private static int ComCall_ActivateInterface(nint pDev, Guid iid, out nint pInterface)
    {
        nint vtable = Marshal.ReadIntPtr(pDev);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_Activate * nint.Size);
        var fn = Marshal.GetDelegateForFunctionPointer<ActivateDelegate>(fnPtr);
        return fn(pDev, in iid, 1, 0, out pInterface);
    }

    private static int ComCall_GetMute(nint pAEV, out int muted)
    {
        nint vtable = Marshal.ReadIntPtr(pAEV);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_GetMute * nint.Size);
        var fn = Marshal.GetDelegateForFunctionPointer<GetMuteDelegate>(fnPtr);
        return fn(pAEV, out muted);
    }

    private static int ComCall_SetMute(nint pAEV, int muted)
    {
        nint vtable = Marshal.ReadIntPtr(pAEV);
        nint fnPtr = Marshal.ReadIntPtr(vtable, VT_SetMute * nint.Size);
        var fn = Marshal.GetDelegateForFunctionPointer<SetMuteDelegate>(fnPtr);
        return fn(pAEV, muted, in OurChange);
    }

    // RegisterControlChangeNotify and UnregisterControlChangeNotify
    private static int ComCall_Notify(nint pAEV, int slot, nint pNotify)
    {
        nint vtable = Marshal.ReadIntPtr(pAEV);
        nint fnPtr = Marshal.ReadIntPtr(vtable, slot * nint.Size);
        var fn = Marshal.GetDelegateForFunctionPointer<ControlChangeNotifyDelegate>(fnPtr);
        return fn(pAEV, pNotify);
    }

    // COM delegates
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDefaultEndpointDelegate(nint pThis, int dataFlow, int role, out nint ppEndpoint);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int GetDeviceDelegate(nint pThis, [MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out nint ppDevice);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumEndpointsDelegate(nint pThis, int dataFlow, int stateMask, out nint ppDevices);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetCountDelegate(nint pThis, out int count);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ItemDelegate(nint pThis, int nDevice, out nint ppDevice);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ActivateDelegate(nint pThis, in Guid iid, int dwClsCtx, nint pActivationParams, out nint ppInterface);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetMuteDelegate(nint pThis, out int pbMute);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetMuteDelegate(nint pThis, int bMute, in Guid pguidEventContext);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ControlChangeNotifyDelegate(nint pThis, nint pNotify);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetStateDelegate(nint pThis, out int pdwState);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetIdDelegate(nint pThis, out nint ppwstrId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int OpenPropertyStoreDelegate(nint pThis, int stgmAccess, out nint ppProperties);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetValueDelegate(nint pThis, nint key, nint pv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSessionEnumeratorDelegate(nint pThis, out nint ppSessionEnum);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSessionStateDelegate(nint pThis, out int pState);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSessionProcessIdDelegate(nint pThis, out uint pRetVal);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid rclsid, nint pUnkOuter, int dwClsContext, ref Guid riid, out nint ppv);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(nint pvar);

    public void Dispose()
    {
        if (!_disposed)
        {
            Release();
            foreach (var mic in _leftMuted.Values) mic?.Dispose();
            _leftMuted.Clear();
            _disposed = true;
        }
    }
}

/// <summary>What AudioManager needs from Windows. Tests swap in a fake.</summary>
internal interface IMicSystem
{
    /// <summary>Null if Windows audio isn't available.</summary>
    IMicSession Open();
    bool GetSpeakerMute();
    /// <summary>True if Windows accepted the change.</summary>
    bool SetSpeakerMute(bool muted);
    /// <summary>Process names of apps actively capturing any mic (for idle auto-mute).</summary>
    List<string> GetActiveCaptureProcessNames();
}

internal interface IMicSession : IDisposable
{
    string GetDefaultId(int role);
    List<string> GetActiveIds();
    /// <summary>Null if Windows couldn't say, which doesn't mean it's unplugged.</summary>
    bool? IsActive(string id);
    string GetName(string id);
    /// <summary>Null if Windows won't give us its volume control.</summary>
    IMicHandle OpenMic(string id);
}

internal interface IMicHandle : IDisposable
{
    string Name { get; }
    /// <summary>Null if it can't be read.</summary>
    bool? GetMute();
    /// <summary>True if Windows accepted the change, which doesn't prove it took effect.</summary>
    /// <param name="changed">False if Windows says it was already like that.</param>
    bool SetMute(bool muted, out bool changed);
    /// <summary>Another app has changed the mute since we last did, as far as Windows told us.</summary>
    bool ChangedByOther { get; }
}

internal sealed record AudioDevice(string Name, string Id);

/// <summary>Result of <see cref="AudioManager.Connect"/>.</summary>
internal enum MicLink
{
    None,
    Unchanged,
    Changed,
}
