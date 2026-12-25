using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Anaquel.Core.Cli
{
    /// <summary>
    /// Which document comes from which (a summary, an OCR copy, a translation, the notes of a PDF…), in the same file and format as the Windows app
    /// (<c>anaquel-relations.json</c> in the shared folder, else <c>relations.json</c> in the data folder): every document that takes part has a UUID in a
    /// table <c>portable path → UUID</c> and the links are <c>derived UUID → origin UUID</c>. Paths are {Inbox}/x, {Alias}/sub/x or absolute.
    /// </summary>
    internal static class Relations
    {
        public sealed class Link
        {
            public string Derived { get; set; }
            public string Origin { get; set; }
            public string Kind { get; set; }
            public string Created { get; set; }
        }

        sealed class Store
        {
            public Dictionary<string, string> Ids { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public List<Link> Links { get; set; } = new List<Link>();
        }

        static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };
        static readonly object Gate = new object();

        static string FilePath(Env env) =>
            string.IsNullOrWhiteSpace(env.Machine.SharedFolder) ? Path.Combine(env.DataDir, "relations.json") : Path.Combine(env.Machine.SharedFolder, "anaquel-relations.json");

        public static string KeyOf(Env env, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var full = Path.GetFullPath(path);
            var inbox = Path.GetFullPath(env.InboxPath).TrimEnd('/');
            if (full.StartsWith(inbox + "/", StringComparison.Ordinal)) return "{Inbox}/" + full.Substring(inbox.Length + 1);
            return PathAlias.MakePortable(full, env.Machine.Roots);
        }

        public static string PathOf(Env env, string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (key.StartsWith("{Inbox}/", StringComparison.OrdinalIgnoreCase)) return Path.Combine(env.InboxPath, key.Substring("{Inbox}/".Length));
            var resolved = PathAlias.Resolve(key, env.Machine.Roots);
            return resolved.Length > 0 && resolved[0] == '{' ? null : resolved; // an alias this computer does not define
        }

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
            catch (Exception ex) when (ex is JsonException || ex is IOException) { Console.Error.WriteLine("Relaciones: no se pudo leer " + file + ": " + ex.Message); }
            return new Store();
        }

        static void Mutate(Env env, Func<Store, bool> change)
        {
            lock (Gate)
            {
                try
                {
                    var file = FilePath(env);
                    var store = Read(file);
                    if (!change(store)) return;
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    var temp = Path.Combine(Path.GetDirectoryName(file), "~" + Path.GetFileName(file) + "." + Guid.NewGuid().ToString("N") + ".tmp");
                    File.WriteAllText(temp, JsonSerializer.Serialize(store, Json), new UTF8Encoding(false));
                    File.Move(temp, file, overwrite: true);
                }
                catch (Exception ex) { Console.Error.WriteLine("Relaciones: no se pudo guardar: " + ex.Message); }
            }
        }

        static string IdFor(Store store, string key)
        {
            if (!store.Ids.TryGetValue(key, out var id)) store.Ids[key] = id = Guid.NewGuid().ToString("D");
            return id;
        }

        /// <summary>Records that <paramref name="derivedPath"/> was made from <paramref name="originPath"/> (kind: resumen, ocr, traducción, notas, transcripción, unido, reordenado…).</summary>
        public static void Add(Env env, string derivedPath, string originPath, string kind)
        {
            var derived = KeyOf(env, derivedPath);
            var origin = KeyOf(env, originPath);
            if (derived == null || origin == null || string.Equals(derived, origin, StringComparison.OrdinalIgnoreCase)) return;
            Mutate(env, store =>
            {
                var d = IdFor(store, derived);
                var o = IdFor(store, origin);
                store.Links.RemoveAll(l => l.Derived == d && l.Origin == o);
                store.Links.Add(new Link { Derived = d, Origin = o, Kind = kind, Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") });
                return true;
            });
        }

        static string PathFromId(Env env, Store store, string id)
        {
            var key = store.Ids.FirstOrDefault(p => p.Value == id).Key;
            var local = key == null ? null : PathOf(env, key);
            return local != null && (File.Exists(local) || Directory.Exists(local)) ? local : null;
        }

        public static List<KeyValuePair<string, string>> OriginsOf(Env env, string path) => Related(env, path, derived: false);
        public static List<KeyValuePair<string, string>> DerivativesOf(Env env, string path) => Related(env, path, derived: true);

        static List<KeyValuePair<string, string>> Related(Env env, string path, bool derived)
        {
            var result = new List<KeyValuePair<string, string>>();
            var key = KeyOf(env, path);
            if (key == null) return result;
            Store store;
            lock (Gate) store = Read(FilePath(env));
            if (!store.Ids.TryGetValue(key, out var id)) return result;
            foreach (var link in store.Links.Where(l => derived ? l.Origin == id : l.Derived == id))
            {
                var p = PathFromId(env, store, derived ? link.Derived : link.Origin);
                if (p != null) result.Add(new KeyValuePair<string, string>(p, link.Kind));
            }
            return result;
        }

        /// <summary>The UUID of a document (created and stored when it has none): what an anaquel://doc/UUID link needs.</summary>
        public static string IdOf(Env env, string path)
        {
            var key = KeyOf(env, path);
            if (key == null) return null;
            string id = null;
            Mutate(env, store => { var had = store.Ids.ContainsKey(key); id = IdFor(store, key); return !had; });
            return id;
        }

        public static string PathOfId(Env env, string id)
        {
            Store store;
            lock (Gate) store = Read(FilePath(env));
            return PathFromId(env, store, id);
        }

        /// <summary>After a move, rename or delete (the destination is the path itself, gone): the table follows the files; what was deleted loses its UUID and its derived-links.</summary>
        public static void Moved(Env env, IEnumerable<KeyValuePair<string, string>> items)
        {
            var changes = new List<KeyValuePair<string, string>>();
            foreach (var item in items)
            {
                var from = KeyOf(env, item.Key);
                if (from == null) continue;
                var exists = File.Exists(item.Value) || Directory.Exists(item.Value);
                var to = exists ? KeyOf(env, item.Value) : null;
                if (to != null && string.Equals(to, from, StringComparison.OrdinalIgnoreCase)) continue;
                changes.Add(new KeyValuePair<string, string>(from, to));
            }
            if (changes.Count == 0) return;
            Mutate(env, store =>
            {
                var touched = false;
                foreach (var change in changes)
                {
                    var prefix = change.Key + "/";
                    foreach (var key in store.Ids.Keys.Where(k => string.Equals(k, change.Key, StringComparison.OrdinalIgnoreCase) || k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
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

    internal static partial class Commands
    {
        /// <summary>The kind of link that a core command leaves after it makes a document, never failing the work itself.</summary>
        public static void Relate(Env env, string derived, string origin, string kind)
        {
            try { if (File.Exists(derived) && File.Exists(origin)) Relations.Add(env, derived, origin, kind); }
            catch (Exception) { }
        }

        /// <summary>«related FICHERO [--json]»: what it was made from and what was made from it. «related --id UUID»: the path of a document by its id. «related FICHERO --link [--page N]»: its anaquel:// link.</summary>
        public static int RelatedCommand(Env env, Options o)
        {
            if (o.Has("id"))
            {
                var path = Relations.PathOfId(env, o.Get("id"));
                if (o.Has("json")) return PrintJson(new { ok = path != null, path = path ?? "" });
                if (path == null) { Console.Error.WriteLine("No se conoce ese documento (o no está en este equipo)."); return 1; }
                Console.WriteLine(path);
                return 0;
            }
            if (o.Words.Count == 0) { Console.Error.WriteLine("Uso: related FICHERO [--json | --link [--page N]]   ·   related --id UUID"); return 2; }
            var file = Path.GetFullPath(o.Words[0]);
            if (o.Has("link"))
            {
                var id = Relations.IdOf(env, file);
                var page = o.GetInt("page", 0);
                var url = id == null ? null : "anaquel://doc/" + id + (page > 1 ? "#page=" + page : "");
                if (url == null) { Console.Error.WriteLine("Este fichero no admite enlace."); return 2; }
                Console.WriteLine(url);
                return 0;
            }
            var origins = Relations.OriginsOf(env, file);
            var derivatives = Relations.DerivativesOf(env, file);
            if (o.Has("json"))
                return PrintJson(new { ok = true, origins = origins.Select(p => new { path = p.Key, kind = p.Value }).ToArray(), derivatives = derivatives.Select(p => new { path = p.Key, kind = p.Value }).ToArray() });
            foreach (var p in origins) Console.WriteLine("de: " + p.Key + "  (" + p.Value + ")");
            foreach (var p in derivatives) Console.WriteLine("hecho a partir de este: " + p.Key + "  (" + p.Value + ")");
            if (origins.Count + derivatives.Count == 0) Console.WriteLine("Sin documentos relacionados.");
            return 0;
        }
    }
}
