using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search.Indexing;

namespace Anaquel.Core.Cli
{
    /// <summary>A stored query (the «Búsquedas» of the tree): same shape as the Windows app. Base and Folder are paths, with {Alias} when shared.</summary>
    internal sealed class SavedSearch
    {
        public string Name { get; set; } = "";
        public string Query { get; set; } = "";
        public string Base { get; set; } = "";
        public string Folder { get; set; } = "";
    }

    internal static partial class Commands
    {
        // ---- the lists in config.json (or anaquel-shared.json, read only here) ----

        static T[] ReadList<T>(Env env, string property)
        {
            var file = RulesStore.SharedFile(env) ?? Path.Combine(env.DataDir, "config.json");
            if (!File.Exists(file)) return new T[0];
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.TryGetProperty(property, out var list) && list.ValueKind == JsonValueKind.Array)
                    return JsonSerializer.Deserialize<T[]>(list.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new T[0];
            }
            catch (JsonException ex) { Console.Error.WriteLine(property + ": " + ex.Message); }
            return new T[0];
        }

        static bool SaveList<T>(Env env, string property, IEnumerable<T> items)
        {
            if (RulesStore.SharedFile(env) != null) { Console.Error.WriteLine("Esta lista vive en la configuración compartida (anaquel-shared.json): edítala desde la aplicación de Windows."); return false; }
            var file = Path.Combine(env.DataDir, "config.json");
            var root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
            root[property] = JsonNode.Parse(JsonSerializer.Serialize(items));
            Directory.CreateDirectory(env.DataDir);
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staging, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
            return true;
        }

        static bool SameFolder(string a, string b) => string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.Ordinal);

        // ---- favorites ----

        /// <summary>Folders pinned for quick access. A folder that no longer exists is kept in the list (it may be on an unmounted drive) and marked.</summary>
        public static int Favorites(Env env, Options o)
        {
            var sub = o.Words.Count > 0 ? o.Words[0].ToLowerInvariant() : "list";
            var args = o.Words.Skip(1).ToList();
            var favorites = ReadList<string>(env, "FavoriteFolders").Select(f => PathAlias.Resolve(f, env.Machine.Roots)).ToList();
            switch (sub)
            {
                case "list":
                    if (favorites.Count == 0) { Console.WriteLine("No hay carpetas favoritas. Añade una con: favorites add CARPETA"); return 0; }
                    foreach (var f in favorites) Console.WriteLine("  " + (Directory.Exists(f) ? "★ " : "? ") + f + (Directory.Exists(f) ? "" : "   (no existe ahora)"));
                    return 0;
                case "add":
                {
                    if (args.Count != 1) { Console.Error.WriteLine("Uso: favorites add CARPETA"); return 2; }
                    var folder = Path.GetFullPath(args[0]).TrimEnd('/');
                    if (!Directory.Exists(folder)) { Console.Error.WriteLine("No existe la carpeta " + folder); return 2; }
                    if (favorites.Any(f => SameFolder(f, folder))) { Console.WriteLine("Ya era favorita."); return 0; }
                    favorites.Add(folder);
                    if (!SaveList(env, "FavoriteFolders", favorites)) return 1;
                    Console.WriteLine("Favorita: " + folder);
                    return 0;
                }
                case "remove":
                {
                    if (args.Count != 1) { Console.Error.WriteLine("Uso: favorites remove CARPETA"); return 2; }
                    var folder = Path.GetFullPath(args[0]).TrimEnd('/');
                    if (favorites.RemoveAll(f => SameFolder(f, folder)) == 0) { Console.Error.WriteLine("No estaba en las favoritas."); return 2; }
                    if (!SaveList(env, "FavoriteFolders", favorites)) return 1;
                    Console.WriteLine("Quitada de las favoritas: " + folder);
                    return 0;
                }
                default: Console.Error.WriteLine("Subórdenes de «favorites»: list, add, remove."); return 2;
            }
        }

        // ---- searches ----

        /// <summary>Saved searches: a query, optionally limited to a base and a folder inside it. «run» searches again, so it is always current.</summary>
        public static async Task<int> SearchesAsync(Env env, Options o, CancellationToken ct)
        {
            var sub = o.Words.Count > 0 ? o.Words[0].ToLowerInvariant() : "list";
            var args = o.Words.Skip(1).ToList();
            var searches = ReadList<SavedSearch>(env, "SavedSearches").ToList();
            switch (sub)
            {
                case "list" when o.Has("json"):
                    return PrintJson(new { searches = searches.Select(s => new { name = s.Name, query = s.Query, baseRoot = PathAlias.Resolve(s.Base, env.Machine.Roots), folder = PathAlias.Resolve(s.Folder, env.Machine.Roots) }).ToArray() });
                case "list":
                    if (searches.Count == 0) { Console.WriteLine("No hay búsquedas guardadas. Crea una con: searches add NOMBRE \"consulta\" [--base N] [--folder CARPETA]"); return 0; }
                    foreach (var s in searches)
                        Console.WriteLine("  " + s.Name.PadRight(24) + " " + s.Query + (s.Base.Length > 0 ? "   [" + PathAlias.Resolve(s.Base, env.Machine.Roots) + (s.Folder.Length > 0 ? " › " + PathAlias.Resolve(s.Folder, env.Machine.Roots) : "") + "]" : ""));
                    return 0;
                case "add":
                {
                    if (args.Count < 2) { Console.Error.WriteLine("Uso: searches add NOMBRE CONSULTA… [--base NOMBRE_DE_ÍNDICE] [--folder CARPETA_RELATIVA]"); return 2; }
                    if (searches.Any(s => string.Equals(s.Name, args[0], StringComparison.OrdinalIgnoreCase))) { Console.Error.WriteLine("Ya hay una búsqueda llamada «" + args[0] + "»."); return 2; }
                    var search = new SavedSearch { Name = args[0], Query = string.Join(" ", args.Skip(1)) };
                    if (o.Has("base"))
                    {
                        var chosen = Selected(env, o, onlyWithIndex: true);
                        if (chosen.Count != 1) { Console.Error.WriteLine("--base «" + o.Get("base") + "» no coincide con un índice (mira «where»)."); return 2; }
                        search.Base = chosen[0].BaseRoot;
                        if (o.Has("folder")) search.Folder = Path.Combine(chosen[0].BaseRoot, o.Get("folder").Trim('/'));
                    }
                    else if (o.Has("folder")) { Console.Error.WriteLine("--folder necesita --base."); return 2; }
                    searches.Add(search);
                    if (!SaveList(env, "SavedSearches", searches)) return 1;
                    Console.WriteLine("Búsqueda guardada: " + search.Name);
                    return 0;
                }
                case "remove":
                {
                    if (args.Count != 1) { Console.Error.WriteLine("Uso: searches remove NOMBRE"); return 2; }
                    if (searches.RemoveAll(s => string.Equals(s.Name, args[0], StringComparison.OrdinalIgnoreCase)) == 0) { Console.Error.WriteLine("No hay ninguna búsqueda llamada «" + args[0] + "»."); return 2; }
                    if (!SaveList(env, "SavedSearches", searches)) return 1;
                    Console.WriteLine("Búsqueda quitada: " + args[0]);
                    return 0;
                }
                case "run":
                {
                    if (args.Count != 1) { Console.Error.WriteLine("Uso: searches run NOMBRE [--max N]"); return 2; }
                    var search = searches.FirstOrDefault(s => string.Equals(s.Name, args[0], StringComparison.OrdinalIgnoreCase));
                    if (search == null) { Console.Error.WriteLine("No hay ninguna búsqueda llamada «" + args[0] + "» (mira: searches list)."); return 2; }

                    // Base and Folder are paths; the search takes the index name and a folder relative to its base
                    var run = new List<string> { "--max", o.GetInt("max", 20).ToString() };
                    if (search.Base.Length > 0)
                    {
                        var baseRoot = Path.GetFullPath(PathAlias.Resolve(search.Base, env.Machine.Roots)).TrimEnd('/');
                        var definition = Selected(env, new Options(), onlyWithIndex: true).FirstOrDefault(d => SameFolder(Path.GetFullPath(d.BaseRoot), baseRoot));
                        if (definition == null) { Console.Error.WriteLine("La base de esta búsqueda (" + baseRoot + ") no tiene índice en este equipo."); return 2; }
                        run.Add("--base"); run.Add(definition.Name);
                        if (search.Folder.Length > 0)
                        {
                            var folder = Path.GetFullPath(PathAlias.Resolve(search.Folder, env.Machine.Roots)).TrimEnd('/');
                            if (folder.StartsWith(baseRoot + "/", StringComparison.Ordinal)) { run.Add("--folder"); run.Add(folder.Substring(baseRoot.Length + 1)); }
                        }
                    }
                    if (o.Has("json")) run.Add("--json");
                    run.Add(search.Query);
                    Console.Error.WriteLine("Búsqueda «" + search.Name + "»: " + search.Query);
                    return await SearchAsync(env, Options.Parse(run.ToArray()), ct);
                }
                default: Console.Error.WriteLine("Subórdenes de «searches»: list, add, remove, run."); return 2;
            }
        }
    }
}
