using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Anaquel
{
    /// <summary>
    /// Which document comes from which: a summary, a transcription, an OCR copy, a translation or the notes of a PDF point to the document they were made
    /// from. It is the equivalent of DEVONthink's item IDs, but not tied to the content: every document that takes part gets a UUID, kept in a table
    /// <c>path → UUID</c> that follows moves, renames and deletions (<see cref="Moved"/>, called from the one place every move passes), and the links are
    /// <c>derived UUID → origin UUID</c>. Editing, annotating or re-saving a document therefore does not break anything (a content hash would).
    /// Kept in its own file, <c>anaquel-relations.json</c>, in the shared folder when settings are shared (so every computer sees the same relations),
    /// else in the local data folder. Paths are stored in their portable form ({Alias}/sub, {Inbox}/file).
    /// </summary>
    internal static class DocRelations
    {
        public const string FileName = "anaquel-relations.json";

        public sealed class Link
        {
            public string Derived { get; set; }
            public string Origin { get; set; }
            public string Kind { get; set; }
            public string Created { get; set; }
        }

        sealed class Store
        {
            /// <summary>Portable path → UUID.</summary>
            public Dictionary<string, string> Ids { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public List<Link> Links { get; set; } = new List<Link>();
        }

        static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };
        static readonly object Gate = new object();

        static string FilePath()
        {
            var shared = MachineSettings.Current.SharedFolder;
            return string.IsNullOrWhiteSpace(shared) ? Path.Combine(Config.Dir, "relations.json") : Path.Combine(shared, FileName);
        }

        // ---- paths ----

        /// <summary>The path in the form that is the same on every computer: {Inbox}/x for the Inbox, {Alias}/x for a folder under an alias, else absolute.</summary>
        public static string KeyOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var inbox = Config.InboxPath.TrimEnd('\\', '/');
            if (FileOps.IsSameOrInside(path, inbox) && !FileOps.SamePath(path, inbox))
                return "{Inbox}/" + path.Substring(inbox.Length).TrimStart('\\', '/').Replace('\\', '/');
            return SharedConfig.MakePortable(path, MachineSettings.Current.Roots).Replace('\\', '/');
        }

        /// <summary>The local path of a key, or null when it needs an alias this computer does not define.</summary>
        public static string PathOf(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (key.StartsWith("{Inbox}/", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(Config.InboxPath, key.Substring("{Inbox}/".Length).Replace('/', '\\'));
            var resolved = SharedConfig.Resolve(key, MachineSettings.Current.Roots);
            return resolved != null && resolved.Length > 0 && resolved[0] == '{' ? null : resolved.Replace('/', '\\');
        }

        // ---- the file ----

        static Store Read(string file)
        {
            try
            {
                if (File.Exists(file))
                {
                    var loaded = JsonSerializer.Deserialize<Store>(File.ReadAllText(file), Json);
                    if (loaded != null)
                    {
                        loaded.Ids = new Dictionary<string, string>(loaded.Ids ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
                        loaded.Links = loaded.Links ?? new List<Link>();
                        return loaded;
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException) { AppLog.Warn("Relaciones: no se pudo leer " + file + ": " + ex.Message); }
            return new Store();
        }

        /// <summary>A change applied to the freshest content of the file and written back in one step (temporary file + rename).</summary>
        static void Mutate(Func<Store, bool> change)
        {
            lock (Gate)
            {
                try
                {
                    var file = FilePath();
                    var store = Read(file);
                    if (!change(store)) return;
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    var temp = Path.Combine(Path.GetDirectoryName(file), "~" + Path.GetFileName(file) + "." + Guid.NewGuid().ToString("N") + ".tmp");
                    File.WriteAllText(temp, JsonSerializer.Serialize(store, Json), new System.Text.UTF8Encoding(false));
                    if (File.Exists(file)) File.Replace(temp, file, null); else File.Move(temp, file);
                }
                catch (Exception ex) { AppLog.Warn("Relaciones: no se pudo guardar: " + ex.Message); }
            }
        }

        static string IdFor(Store store, string key)
        {
            string id;
            if (!store.Ids.TryGetValue(key, out id)) store.Ids[key] = id = Guid.NewGuid().ToString("D");
            return id;
        }

        // ---- API ----

        /// <summary>Records that <paramref name="derived"/> was made from <paramref name="origin"/> (kind: resumen, ocr, traducción, notas, transcripción…).</summary>
        public static void Add(string derivedPath, string originPath, string kind)
        {
            var derived = KeyOf(derivedPath);
            var origin = KeyOf(originPath);
            if (derived == null || origin == null || string.Equals(derived, origin, StringComparison.OrdinalIgnoreCase)) return;
            Mutate(store =>
            {
                var d = IdFor(store, derived);
                var o = IdFor(store, origin);
                store.Links.RemoveAll(l => l.Derived == d && l.Origin == o); // making it again replaces the link, it does not stack
                store.Links.Add(new Link { Derived = d, Origin = o, Kind = kind, Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") });
                return true;
            });
        }

        /// <summary>The documents <paramref name="path"/> was made from, as (local path or null when missing, kind).</summary>
        public static List<KeyValuePair<string, string>> OriginsOf(string path)
        {
            var key = KeyOf(path);
            var result = new List<KeyValuePair<string, string>>();
            if (key == null) return result;
            Store store;
            lock (Gate) store = Read(FilePath());
            string id;
            if (!store.Ids.TryGetValue(key, out id)) return result;
            foreach (var link in store.Links.Where(l => l.Derived == id))
                result.Add(new KeyValuePair<string, string>(PathFromId(store, link.Origin), link.Kind));
            return result;
        }

        /// <summary>The documents made from <paramref name="path"/>, as (local path, kind); only those that still exist.</summary>
        public static List<KeyValuePair<string, string>> DerivativesOf(string path)
        {
            var key = KeyOf(path);
            var result = new List<KeyValuePair<string, string>>();
            if (key == null) return result;
            Store store;
            lock (Gate) store = Read(FilePath());
            string id;
            if (!store.Ids.TryGetValue(key, out id)) return result;
            foreach (var link in store.Links.Where(l => l.Origin == id))
            {
                var p = PathFromId(store, link.Derived);
                if (p != null && (File.Exists(p) || Directory.Exists(p))) result.Add(new KeyValuePair<string, string>(p, link.Kind));
            }
            return result;
        }

        /// <summary>
        /// Drops what points to documents that no longer exist: the links whose derived document is gone, and the UUIDs of gone documents that no remaining link
        /// uses. A link whose origin is gone but whose derived document is still there stays (it records where it came from). A document is only judged gone
        /// when the folder that should hold it is reachable here and not empty, and never when it lives under an alias this computer does not define: the file is
        /// shared and another computer may have those folders. With <paramref name="apply"/> false it only counts. Returns (UUIDs removed, links removed).
        /// </summary>
        public static Tuple<int, int> CleanOrphans(bool apply)
        {
            var ids = 0;
            var links = 0;
            Func<Store, bool> prune = store =>
            {
                var missing = new HashSet<string>();
                foreach (var pair in store.Ids)
                    if (IsGone(pair.Key)) missing.Add(pair.Value);
                var known = new HashSet<string>(store.Ids.Values);

                links = store.Links.RemoveAll(l => !known.Contains(l.Derived) || missing.Contains(l.Derived));
                var used = new HashSet<string>(store.Links.SelectMany(l => new[] { l.Derived, l.Origin }));
                foreach (var key in store.Ids.Where(p => missing.Contains(p.Value) && !used.Contains(p.Value)).Select(p => p.Key).ToList())
                {
                    store.Ids.Remove(key);
                    ids++;
                }
                return ids > 0 || links > 0;
            };

            if (apply) Mutate(prune);
            else
            {
                Store copy;
                lock (Gate) copy = Read(FilePath());
                prune(copy);
            }
            return Tuple.Create(ids, links);
        }

        static bool IsGone(string key)
        {
            var local = PathOf(key);
            if (local == null) return false; // an alias this computer lacks: not ours to judge
            if (File.Exists(local) || Directory.Exists(local)) return false;

            string root;
            if (key.StartsWith("{Inbox}/", StringComparison.OrdinalIgnoreCase)) root = Config.InboxPath;
            else if (key.StartsWith("{", StringComparison.Ordinal))
            {
                var close = key.IndexOf('}');
                string aliasRoot;
                root = close > 1 && MachineSettings.Current.Roots.TryGetValue(key.Substring(1, close - 1), out aliasRoot) ? aliasRoot : null;
            }
            else root = Path.GetPathRoot(local);

            try { return root != null && Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any(); }
            catch (Exception) { return false; }
        }

        /// <summary>The UUID of each document (created and stored if it has none yet), in one write: what a link to the document needs.</summary>
        public static Dictionary<string, string> IdsFor(IEnumerable<string> paths)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var keys = paths.Where(p => !string.IsNullOrEmpty(p)).Select(p => new KeyValuePair<string, string>(p, KeyOf(p))).Where(k => k.Value != null).ToList();
            if (keys.Count == 0) return result;
            Mutate(store =>
            {
                var created = false;
                foreach (var item in keys)
                {
                    if (!store.Ids.ContainsKey(item.Value)) created = true;
                    result[item.Key] = IdFor(store, item.Value);
                }
                return created;
            });
            return result;
        }

        /// <summary>The local path of the document with this UUID, or null when it is unknown, was deleted, or lives under an alias this computer lacks.</summary>
        public static string PathOfId(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            Store store;
            lock (Gate) store = Read(FilePath());
            return PathFromId(store, id);
        }

        static string PathFromId(Store store, string id)
        {
            var key = store.Ids.FirstOrDefault(p => p.Value == id).Key;
            var local = key == null ? null : PathOf(key);
            return local != null && (File.Exists(local) || Directory.Exists(local)) ? local : null;
        }

        /// <summary>
        /// After a move, a rename or a delete (the destination is the path itself, now gone): the table follows the files. A folder carries everything under it.
        /// A document that was deleted loses its UUID and the links where it was the derived one; the links where it was the origin stay, so a summary still
        /// knows it came from something (the original is just no longer there).
        /// </summary>
        public static void Moved(IEnumerable<KeyValuePair<string, string>> items)
        {
            var changes = new List<KeyValuePair<string, string>>(); // old key → new key (null = gone)
            foreach (var item in items)
            {
                var from = KeyOf(item.Key);
                if (from == null) continue;
                var exists = File.Exists(item.Value) || Directory.Exists(item.Value);
                var to = exists ? KeyOf(item.Value) : null;
                if (to != null && string.Equals(to, from, StringComparison.OrdinalIgnoreCase)) continue;
                changes.Add(new KeyValuePair<string, string>(from, to));
            }
            if (changes.Count == 0) return;

            Mutate(store =>
            {
                var touched = false;
                foreach (var change in changes)
                {
                    var prefix = change.Key + "/";
                    var affected = store.Ids.Keys.Where(k => string.Equals(k, change.Key, StringComparison.OrdinalIgnoreCase) || k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
                    foreach (var key in affected)
                    {
                        var id = store.Ids[key];
                        store.Ids.Remove(key);
                        touched = true;
                        if (change.Value != null) store.Ids[change.Value + key.Substring(change.Key.Length)] = id;
                        else store.Links.RemoveAll(l => l.Derived == id);
                    }
                }
                return touched;
            });
        }
    }
}
