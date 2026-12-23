namespace MicMute;

/// <summary>
/// Remembers which mics MicMute has muted, so that after a crash or a shutdown the next
/// session knows which mutes are its own. Windows can't say who muted a mic.
/// Kept out of MicMute.ini, which people edit by hand while MicMute is running.
/// </summary>
internal sealed class MuteRecord(string path)
{
    private const int RetryMs = 10_000;
    private string _saved;
    private long _retryAt;
    private bool _failureLogged;

    public MuteRecord() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MicMute", "muted-mics.txt")) { }

    /// <summary>Mic IDs from the last session. Null if there is no record to go by.</summary>
    public List<string> Load()
    {
        try
        {
            if (!File.Exists(path)) return null;
            var ids = File.ReadAllLines(path).Where(line => line != "").ToList();
            _saved = Join(ids);
            return ids;
        }
        catch (Exception ex)
        {
            Log.Warn("Couldn't read the record of muted mics: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Cheap to call every second: only writes when something changed, and waits a while
    /// after a failure.
    /// </summary>
    public void Save(IEnumerable<string> ids)
    {
        if (Environment.TickCount64 >= _retryAt) SaveNow(ids);
    }

    /// <summary>For the last save before closing, which can't be tried again later.</summary>
    public void SaveNow(IEnumerable<string> ids)
    {
        string text = Join(ids);
        if (text == _saved) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path + ".tmp", text);
            File.Move(path + ".tmp", path, overwrite: true);
            _saved = text;
            _retryAt = 0;
            _failureLogged = false;
        }
        catch (Exception ex)
        {
            _retryAt = Environment.TickCount64 + RetryMs;
            if (!_failureLogged) Log.Warn("Couldn't save the record of muted mics: " + ex.Message);
            _failureLogged = true;
        }
    }

    private static string Join(IEnumerable<string> ids) => string.Join("\n", ids.Distinct().Order(StringComparer.Ordinal));
}
