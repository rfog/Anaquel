using System.Text.Json;

namespace Anaquel.Feeds;

/// <summary>
/// "Read" state: entries already handled, independent of whatever read flag the feed service keeps. It is a plain id → date map; old marks
/// are dropped on save because those entries have long left the feeds. The file may live in a synced folder shared by several computers, so
/// loading and saving merge with what is on disk: a mark made elsewhere is kept, and only a mark removed here is removed.
/// </summary>
public sealed class ReadStateStore
{
    readonly string _path;
    readonly object _gate = new object();
    Dictionary<string, DateTimeOffset> _marks = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

    // Marks removed since the last save: the merge must not bring them back from the file.
    readonly HashSet<string> _removed = new HashSet<string>(StringComparer.Ordinal);

    public ReadStateStore(string path) { _path = path; }

    static Dictionary<string, DateTimeOffset> ReadFile(string path)
    {
        if (!File.Exists(path)) return new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        try
        {
            var loaded = JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(path));
            if (loaded != null) return new Dictionary<string, DateTimeOffset>(loaded, StringComparer.Ordinal);
        }
        catch (JsonException) { } // a damaged file only means everything shows as unread again
        catch (IOException) { }   // a file the sync client is writing right now: the next merge will get it
        return new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
    }

    public void Load()
    {
        lock (_gate)
        {
            _marks = ReadFile(_path);
            _removed.Clear();
        }
    }

    /// <summary>Adds the marks of another file (older state kept in a previous place) without overwriting newer ones.</summary>
    public void Import(string otherPath)
    {
        lock (_gate)
            foreach (var pair in ReadFile(otherPath))
                if (!_marks.ContainsKey(pair.Key)) _marks[pair.Key] = pair.Value;
    }

    /// <summary>Brings in what other computers marked since this one last looked.</summary>
    public void Merge()
    {
        lock (_gate)
            foreach (var pair in ReadFile(_path))
                if (!_removed.Contains(pair.Key) && !_marks.ContainsKey(pair.Key)) _marks[pair.Key] = pair.Value;
    }

    public bool IsRead(string id) { lock (_gate) return _marks.ContainsKey(id); }

    public void MarkRead(string id) { lock (_gate) { _marks[id] = DateTimeOffset.UtcNow; _removed.Remove(id); } }

    public void MarkUnread(string id) { lock (_gate) { _marks.Remove(id); _removed.Add(id); } }

    public void Save(int retentionDays = 180)
    {
        lock (_gate)
        {
            Merge();
            var cutoff = DateTimeOffset.UtcNow.AddDays(-Math.Max(retentionDays, 1));
            foreach (var stale in _marks.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList()) _marks.Remove(stale);

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(_path)));
            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp"; // unique: two computers must not fight over one temp name
            File.WriteAllText(temp, JsonSerializer.Serialize(_marks));
            if (File.Exists(_path)) File.Replace(temp, _path, null);
            else File.Move(temp, _path);
            _removed.Clear();
        }
    }
}