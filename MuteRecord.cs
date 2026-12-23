namespace MicMute;

/// <summary>
/// Remembers which mics MicMute has muted, so that after a crash or a shutdown the next
/// session knows which mutes are its own. Windows can't say who muted a mic.
/// Kept out of MicMute.ini, which people edit by hand while MicMute is running.
/// </summary>
internal sealed class MuteRecord(string path)
{
    private string _saved;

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

    /// <summary>Cheap to call every second: only writes when something changed.</summary>
    /// <param name="keepOld">Only add. For push-to-talk, which mutes and unmutes all the time.</param>
    public void Save(IEnumerable<string> ids, bool keepOld = false)
    {
        if (keepOld && _saved != null) ids = ids.Union(_saved.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        string text = Join(ids);
        if (text == _saved) return;
        _saved = text; // even if it fails below, so a read-only disk isn't tried every second
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path + ".tmp", text);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) { Log.Warn("Couldn't save the record of muted mics: " + ex.Message); }
    }

    private static string Join(IEnumerable<string> ids) => string.Join("\n", ids.Distinct().Order(StringComparer.Ordinal));
}
