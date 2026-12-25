using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Anaquel
{
    /// <summary>
    /// Where the reading of each PDF (and Markdown note) of the Inbox stopped. Kept in its own small file (anaquel-pdf-positions.json in the shared folder when settings are
    /// shared, so every computer resumes in the same page; otherwise in the local data folder) so it never clutters the main settings or the feeds' read state.
    /// Keys are paths relative to the Inbox with «/», which is the same on every computer that syncs it. Every change is read-modify-write against the
    /// file on disk, so two computers do not overwrite each other's entries.
    /// </summary>
    internal static class PdfPositions
    {
        public const string FileName = "anaquel-pdf-positions.json";

        sealed class Entry
        {
            public int Page { get; set; }
            public int Total { get; set; }
            public string Updated { get; set; }

            /// <summary>Markdown only: how far into block <see cref="Page"/> (0..1); PDFs leave it out.</summary>
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public double? Within { get; set; }
        }

        /// <summary>Only the most recently read PDFs are remembered, so the file does not grow for ever.</summary>
        public const int MaxEntries = 100;

        static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };
        static readonly object Gate = new object();

        static string FilePath()
        {
            var shared = MachineSettings.Current.SharedFolder;
            return string.IsNullOrWhiteSpace(shared) ? Path.Combine(Config.Dir, "pdf-positions.json") : Path.Combine(shared, FileName);
        }

        /// <summary>Path relative to the Inbox with «/», or null when the path is not inside it.</summary>
        public static string KeyOf(string path)
        {
            try
            {
                var inbox = Config.InboxPath.TrimEnd('\\', '/');
                if (string.IsNullOrEmpty(path) || !FileOps.IsSameOrInside(path, inbox) || FileOps.SamePath(path, inbox)) return null;
                return path.Substring(inbox.Length).TrimStart('\\', '/').Replace('\\', '/');
            }
            catch (Exception) { return null; }
        }

        public static bool IsInboxMarkdown(string path) =>
            path != null && string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase) && KeyOf(path) != null;

        public static bool IsInboxPdf(string path) =>
            path != null && string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase) && KeyOf(path) != null;

        static Dictionary<string, Entry> Read(string file)
        {
            try
            {
                if (File.Exists(file))
                {
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file), Json);
                    if (loaded != null) return new Dictionary<string, Entry>(loaded, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException) { AppLog.Warn("Posiciones de PDF: no se pudo leer " + file + ": " + ex.Message); }
            return new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Applies a change to the freshest content of the file and writes it back in one step (temporary file + rename).</summary>
        static void Mutate(Func<Dictionary<string, Entry>, bool> change)
        {
            lock (Gate)
            {
                try
                {
                    var file = FilePath();
                    var map = Read(file);
                    if (!change(map)) return;
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    var temp = Path.Combine(Path.GetDirectoryName(file), "~" + Path.GetFileName(file) + "." + Guid.NewGuid().ToString("N") + ".tmp");
                    File.WriteAllText(temp, JsonSerializer.Serialize(map, Json), new System.Text.UTF8Encoding(false));
                    if (File.Exists(file)) File.Replace(temp, file, null); else File.Move(temp, file);
                }
                catch (Exception ex) { AppLog.Warn("Posiciones de PDF: no se pudo guardar: " + ex.Message); }
            }
        }

        /// <summary>Keeps the <see cref="MaxEntries"/> most recently updated entries (the date format sorts as text).</summary>
        static bool Trim(Dictionary<string, Entry> map)
        {
            if (map.Count <= MaxEntries) return false;
            foreach (var old in map.OrderByDescending(e => e.Value.Updated ?? "").Skip(MaxEntries).Select(e => e.Key).ToList()) map.Remove(old);
            return true;
        }

        /// <summary>
        /// Entries of PDFs that are no longer in the Inbox (deleted or moved outside Anaquel) and, in the same write, the excess over <see cref="MaxEntries"/>.
        /// Nothing is judged orphan while the Inbox folder is missing or empty (an unsynced folder would look like "everything was deleted").
        /// With <paramref name="apply"/> false it only counts. Returns how many entries go.
        /// </summary>
        public static int CleanOrphans(bool apply)
        {
            var removed = 0;
            Mutate(map =>
            {
                var inbox = Config.InboxPath;
                var reachable = Directory.Exists(inbox) && Directory.EnumerateFileSystemEntries(inbox).Any();
                var gone = reachable ? map.Keys.Where(k => !File.Exists(Path.Combine(inbox, k.Replace('/', '\\')))).ToList() : new List<string>();
                var copy = new Dictionary<string, Entry>(map, StringComparer.OrdinalIgnoreCase);
                foreach (var key in gone) copy.Remove(key);
                Trim(copy);
                removed = map.Count - copy.Count;
                if (!apply || removed == 0) return false;
                map.Clear();
                foreach (var pair in copy) map[pair.Key] = pair.Value;
                return true;
            });
            return removed;
        }

        /// <summary>The page to resume at (1-based), or 0 when nothing is remembered.</summary>
        public static int PageFor(string path)
        {
            var key = KeyOf(path);
            if (key == null) return 0;
            lock (Gate)
                return Read(FilePath()).TryGetValue(key, out var entry) && entry.Page > 1 ? entry.Page : 0;
        }

        /// <summary>Remembers where the reading stopped; the first page is the default, so it just clears the entry.</summary>
        public static void Remember(string path, int page, int total)
        {
            var key = KeyOf(path);
            if (key == null || total <= 0) return;
            Mutate(map =>
            {
                if (page <= 1) return map.Remove(key);
                map[key] = new Entry { Page = Math.Min(page, total), Total = total, Updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
                Trim(map);
                return true;
            });
        }

        /// <summary>Markdown: the block (1-based, among the page's top-level elements) at the top of the view and how far into it; (0, 0) = the start.</summary>
        public static (int Block, double Within) SpotFor(string path)
        {
            var key = KeyOf(path);
            if (key == null) return (0, 0);
            lock (Gate)
                return Read(FilePath()).TryGetValue(key, out var entry) && entry.Page > 0 ? (entry.Page, entry.Within ?? 0) : (0, 0);
        }

        /// <summary>Markdown: remembers the block at the top of the view; block 0 (the start) clears the entry.</summary>
        public static void RememberSpot(string path, int block, int total, double within)
        {
            var key = KeyOf(path);
            if (key == null || total <= 0) return;
            Mutate(map =>
            {
                if (block <= 0) return map.Remove(key);
                map[key] = new Entry { Page = Math.Min(block, total), Total = total, Within = Math.Round(Math.Max(0, Math.Min(1, within)), 4), Updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
                Trim(map);
                return true;
            });
        }

        /// <summary>
        /// After a move (or a delete: the destination is the same path, now gone): entries of what left the Inbox are dropped, and those of what stayed
        /// inside it under another name follow it. Folders carry every PDF under them.
        /// </summary>
        public static void Moved(IEnumerable<KeyValuePair<string, string>> items)
        {
            var changes = new List<KeyValuePair<string, string>>(); // old key -> new key (null = drop)
            foreach (var item in items)
            {
                var from = KeyOf(item.Key);
                if (from == null) continue;
                var exists = File.Exists(item.Value) || Directory.Exists(item.Value);
                var to = exists ? KeyOf(item.Value) : null;
                if (to != null && string.Equals(to, from, StringComparison.OrdinalIgnoreCase)) continue; // nothing moved
                changes.Add(new KeyValuePair<string, string>(from, to));
            }
            if (changes.Count == 0) return;

            Mutate(map =>
            {
                var touched = false;
                foreach (var change in changes)
                {
                    var prefix = change.Key + "/";
                    var moving = new List<string>();
                    foreach (var key in map.Keys)
                        if (string.Equals(key, change.Key, StringComparison.OrdinalIgnoreCase) || key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) moving.Add(key);
                    foreach (var key in moving)
                    {
                        var entry = map[key];
                        map.Remove(key);
                        touched = true;
                        if (change.Value != null) map[change.Value + key.Substring(change.Key.Length)] = entry;
                    }
                }
                return touched;
            });
        }
    }
}
