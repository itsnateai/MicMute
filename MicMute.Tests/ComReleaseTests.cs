using System.Reflection;
using System.Runtime.InteropServices;

namespace MicMute.Tests;

/// <summary>
/// The idle check asks Windows which apps are using a mic, every few seconds of a call. Fake
/// Windows audio objects count what it takes and releases, also when a step fails halfway.
/// </summary>
[TestClass]
public class ComReleaseTests
{
    private sealed class Com
    {
        private delegate int QueryFn(nint self, in Guid iid, out nint result);
        private delegate uint RefFn(nint self);

        public int Refs, Taken;
        public Com? Next;
        public Com?[] Items = [];
        public bool Active, Fails;
        public uint Pid;
        private readonly nint _self = Marshal.AllocHGlobal(nint.Size), _table = Marshal.AllocHGlobal(16 * nint.Size);
        private readonly List<Delegate> _alive = [];

        public Com()
        {
            Marshal.WriteIntPtr(_self, _table);
            Put(0, new QueryFn(Query));
            Put(1, new RefFn(_ => (uint)++Refs));
            Put(2, new RefFn(_ => (uint)--Refs));
        }

        private void Put(int slot, Delegate code)
        {
            _alive.Add(code);
            Marshal.WriteIntPtr(_table, slot * nint.Size, Marshal.GetFunctionPointerForDelegate(code));
        }

        /// <summary>Fill a slot with one of the methods below, as the function type AudioManager calls it by.</summary>
        public Com On(int slot, string type, string method)
        {
            var t = typeof(AudioManager).GetNestedType(type, BindingFlags.NonPublic)!;
            Put(slot, Delegate.CreateDelegate(t, this, typeof(Com).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!));
            return this;
        }

        public nint Give() { Refs++; Taken++; return _self; }
        private static int Hand(Com? to, out nint result)
        {
            result = to?.Give() ?? 0;
            return to == null ? unchecked((int)0x80004005) : 0;
        }
        private int Query(nint _, in Guid iid, out nint result) => Hand(Next, out result);
        private int Enumerate(nint _, int flow, int state, out nint result) => Hand(Next, out result);
        private int Activate(nint _, in Guid iid, int context, nint args, out nint result) => Hand(Next, out result);
        private int Sessions(nint _, out nint result) => Hand(Next, out result);
        private int Item(nint _, int index, out nint result) => Hand(Items[index], out result);
        private int Count(nint _, out int count) { count = Items.Length; return Fails ? -1 : 0; }
        private int State(nint _, out int state) { state = Active ? 1 : 0; return 0; }
        private int ProcessId(nint _, out uint pid) { pid = Pid; return Fails ? -1 : 0; }
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("the mics can't be counted")]
    [DataRow("the apps can't be counted")]
    [DataRow("an app can't be named")]
    [DataRow("the app list is refused")]
    public void TheCallAppCheckReleasesEverythingItTakes(string failure)
    {
        Com App(bool active, uint pid, bool fails = false) => new Com
        {
            Active = active,
            Next = new Com { Pid = pid, Fails = fails }.On(14, "GetSessionProcessIdDelegate", "ProcessId"),
        }.On(3, "GetSessionStateDelegate", "State");

        var live = App(true, (uint)Environment.ProcessId, failure == "an app can't be named");
        var quiet = App(false, (uint)Environment.ProcessId);
        var justClosed = App(true, 0x7FFFFFFC);
        var nameless = App(true, 1);
        nameless.Next = null;
        var sessions = new Com { Items = [live, null, quiet, justClosed, nameless], Fails = failure == "the apps can't be counted" }
            .On(3, "GetCountDelegate", "Count").On(4, "ItemDelegate", "Item");
        var manager = new Com { Next = failure == "the app list is refused" ? null : sessions }.On(5, "GetSessionEnumeratorDelegate", "Sessions");
        var mic = new Com { Next = manager }.On(3, "ActivateDelegate", "Activate");
        var refusing = new Com().On(3, "ActivateDelegate", "Activate");
        var mics = new Com { Items = [refusing, null, mic], Fails = failure == "the mics can't be counted" }
            .On(3, "GetCountDelegate", "Count").On(4, "ItemDelegate", "Item");
        var windows = new Com { Next = mics }.On(3, "EnumEndpointsDelegate", "Enumerate");

        var names = (List<string>)typeof(AudioManager)
            .GetMethod("GetActiveCaptureProcessNames", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [windows.Give()])!;

        string me = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
        CollectionAssert.AreEqual(failure == "" ? new[] { me } : [], names);
        if (failure == "") Assert.IsTrue(live.Next!.Taken == 1 && justClosed.Next!.Taken == 1 && refusing.Taken == 1, "every path must be used");
        Assert.AreEqual(1, windows.Refs, "the caller's own");
        foreach (var (what, com) in new[] { ("mics", mics), ("mic", mic), ("refusing mic", refusing), ("manager", manager), ("sessions", sessions),
            ("live app", live), ("its process", live.Next!), ("quiet app", quiet), ("closed app", justClosed), ("its process", justClosed.Next!), ("nameless app", nameless) })
            Assert.AreEqual(0, com.Refs, what + " not released");
    }
}
