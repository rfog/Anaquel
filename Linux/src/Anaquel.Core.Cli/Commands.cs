using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Indexing;
using Anaquel.Search.Searching;
using Lucene.Net.Index;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        // ---- helpers ----

        /// <summary>Lower case without accents, the way the index folds names and text.</summary>
        static string Fold(string text)
        {
            var decomposed = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (var c in decomposed)
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        static List<IndexDefinition> Selected(Env env, Options o, bool onlyWithIndex)
        {
            var wanted = o.GetAll("base");
            var all = env.AllDefinitions();
            // Indexes present in the store but not configured here (copied from another computer, or made with --base) are searchable too
            if (onlyWithIndex && Directory.Exists(env.StoreDir))
                foreach (var dir in Directory.GetDirectories(env.StoreDir))
                {
                    var meta = IndexMetadata.TryLoad(dir);
                    if (meta == null || all.Any(d => string.Equals(env.DirectoryFor(d), dir, StringComparison.OrdinalIgnoreCase))) continue;
                    all.Add(env.ForeignDefinition(meta, dir));
                }
            var chosen = wanted.Count == 0 ? all : all.Where(d => wanted.Any(w => string.Equals(w, d.Name, StringComparison.OrdinalIgnoreCase))).ToList();
            return onlyWithIndex ? chosen.Where(env.HasIndex).ToList() : chosen;
        }

        static string Size(long bytes) => bytes < 1024 ? bytes + " B" : bytes < 1024 * 1024 ? (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB"
            : (bytes / 1048576.0).ToString("0.#", CultureInfo.InvariantCulture) + " MB";

        // ---- where ----

        public static int Where(Env env)
        {
            Console.WriteLine("Datos:        " + env.DataDir);
            Console.WriteLine("Índices en:   " + env.StoreDir);
            Console.WriteLine("Inbox:        " + env.InboxPath);
            Console.WriteLine("Carpeta compartida: " + (string.IsNullOrEmpty(env.Machine.SharedFolder) ? "(ninguna)" : env.Machine.SharedFolder));
            Console.WriteLine("Alias de este equipo:" + (env.Machine.Roots.Count == 0 ? " (ninguno)" : ""));
            foreach (var r in env.Machine.Roots) Console.WriteLine("  {" + r.Key + "} = " + r.Value);
            Console.WriteLine("NamesFirst:   " + env.Machine.NamesFirst);
            Console.WriteLine();
            Console.WriteLine("Bases e índices (el nombre de la carpeta del índice tiene que coincidir con el de Windows para que uno copiado valga):");
            foreach (var d in env.AllDefinitions())
            {
                var dir = env.DirectoryFor(d);
                var meta = IndexMetadata.TryLoad(dir);
                Console.WriteLine("  " + d.Name.PadRight(24) + (Directory.Exists(d.BaseRoot) ? "  base OK " : "  base NO EXISTE ") + d.BaseRoot);
                Console.WriteLine("  " + "".PadRight(24) + "  identidad: " + (string.IsNullOrEmpty(d.PortableId) ? d.BaseRoot : d.PortableId));
                Console.WriteLine("  " + "".PadRight(24) + "  índice:    " + Path.GetFileName(dir) + (meta == null ? "  (sin crear)" : "  (" + meta.DocumentCount + " documentos, " + meta.LastUpdatedUtc.ToLocalTime().ToString("g") + ", " + meta.LastUpdatedOnMachine + ")"));
            }
            return 0;
        }

        // ---- index ----

        public static async Task<int> IndexAsync(Env env, Options o, CancellationToken ct)
        {
            var definitions = new List<IndexDefinition>();
            foreach (var path in o.GetAll("base")) definitions.Add(env.DefinitionFor(Path.GetFullPath(path)));
            // --known: every base this computer knows (configured, or with an index in the store), which is what the shell's «update indexes» uses
            if (o.Has("known")) definitions = KnownBases(env).Where(d => d.PortableId != "{Inbox}" && Directory.Exists(d.BaseRoot)).ToList();
            if (o.Has("known") && !o.Has("no-inbox") && Directory.Exists(env.InboxPath)) definitions.Insert(0, env.InboxDefinition());
            else if (o.Has("all") || definitions.Count == 0)
            {
                definitions = env.Bases().Select(env.DefinitionFor).ToList();
                if (!o.Has("no-inbox") && Directory.Exists(env.InboxPath)) definitions.Insert(0, env.InboxDefinition());
            }
            if (definitions.Count == 0) { Console.Error.WriteLine("No hay bases: usa --base RUTA o define Bases en config.json / en la configuración compartida."); return 2; }

            await SetUpOcrAsync(env, o, ct);
            var indexer = new FolderIndexer(LinuxExtractors.Create());
            Directory.CreateDirectory(env.StoreDir);
            foreach (var d in definitions)
            {
                if (o.Has("names-first")) d.NamesFirst = true;
                if (!Directory.Exists(d.BaseRoot)) { Console.Error.WriteLine("Se salta «" + d.Name + "»: no existe " + d.BaseRoot); continue; }

                Console.WriteLine("Índice «" + d.Name + "» (" + (o.Has("rebuild") ? "reconstruyendo" : "actualizando") + ") " + d.BaseRoot + (d.NamesFirst ? "  [nombres primero]" : ""));
                var last = DateTime.MinValue;
                var progress = new SyncProgress<IndexProgress>(p =>
                {
                    if (DateTime.UtcNow - last < TimeSpan.FromMilliseconds(700)) return;
                    last = DateTime.UtcNow;
                    var current = p.CurrentFile == null ? "" : " — " + (p.CurrentFile.Length > 60 ? "…" + p.CurrentFile.Substring(p.CurrentFile.Length - 59) : p.CurrentFile);
                    Console.Error.Write("\r" + (p.Phase + (p.Total > 0 ? " " + p.Processed + "/" + p.Total : "") + current).PadRight(110).Substring(0, 110));
                });

                var timer = Stopwatch.StartNew();
                try
                {
                    var result = await indexer.UpdateAsync(d, d.BaseRoot, env.DirectoryFor(d), o.Has("rebuild"), progress, ct);
                    Console.Error.Write("\r".PadRight(112) + "\r");
                    Console.WriteLine("  " + result);
                    foreach (var f in result.Failures.Take(5)) Console.WriteLine("  ! " + f);
                    if (result.Failures.Count > 5) Console.WriteLine("  … y " + (result.Failures.Count - 5) + " fallos más");
                }
                catch (OperationCanceledException)
                {
                    Console.Error.Write("\r".PadRight(112) + "\r");
                    Console.WriteLine("  En pausa tras " + timer.Elapsed.TotalSeconds.ToString("0") + " s: lo hecho está guardado (y ya se puede buscar); vuelve a ejecutar para continuar.");
                    return 130;
                }
            }
            return 0;
        }

        // ---- search ----

        public static async Task<int> SearchAsync(Env env, Options o, CancellationToken ct)
        {
            var query = string.Join(" ", o.Words).Trim();
            if (query.Length == 0) { Console.Error.WriteLine("Falta la consulta."); return 2; }

            var definitions = Selected(env, o, onlyWithIndex: true);
            if (definitions.Count == 0) { Console.Error.WriteLine("No hay índices (¿has ejecutado «index»? ¿coincide --base?)."); return 2; }

            var targets = definitions.Select(d => new SearchTarget(d.Name, env.DirectoryFor(d), d.BaseRoot)).ToList();
            var folder = o.Get("folder");
            if (!string.IsNullOrEmpty(folder) && targets.Count != 1) { Console.Error.WriteLine("--folder necesita un solo índice: añade --base NOMBRE."); return 2; }

            var timer = Stopwatch.StartNew();
            var result = await new SearchService().SearchAsync(targets, query, o.GetInt("max", 20), ct, folder);
            if (o.Has("json")) return SearchJson(result, o);
            Console.WriteLine(result.TotalHits + " resultado(s) en " + targets.Count + " índice(s), " + timer.ElapsedMilliseconds + " ms" + (result.Hits.Count < result.TotalHits ? " (se muestran " + result.Hits.Count + ")" : ""));
            var rank = 0;
            foreach (var hit in result.Hits)
            {
                Console.WriteLine();
                Console.WriteLine((++rank).ToString().PadLeft(3) + ". " + hit.RelativePath + "   [" + hit.IndexName + ", " + hit.Score.ToString("0.00", CultureInfo.InvariantCulture) + "]" + (File.Exists(hit.FullPath) ? "" : "  (no existe en este equipo)"));
                var snippet = (hit.Snippet ?? "").Replace(SearchHit.HighlightStart.ToString(), "«").Replace(SearchHit.HighlightEnd.ToString(), "»").Replace("\r", " ").Replace("\n", " ").Trim();
                if (snippet.Length > 240) snippet = snippet.Substring(0, 240) + "…";
                if (snippet.Length > 0) Console.WriteLine("       " + snippet);
            }
            return 0;
        }

        // ---- names ----

        public static int Names(Env env, Options o)
        {
            var words = o.Words.Select(Fold).Where(w => w.Length > 0).ToList();
            if (words.Count == 0) { Console.Error.WriteLine("Faltan las palabras a buscar."); return 2; }

            var timer = Stopwatch.StartNew();
            var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var onlyFolder = (o.Get("folder") ?? "").Trim('/');
            var hits = new List<(string BaseName, string Relative, bool InName)>();
            var total = 0;
            foreach (var d in Selected(env, o, onlyWithIndex: true))
            {
                roots[d.Name] = d.BaseRoot;
                foreach (var path in IndexInventory.ReadPaths(env.DirectoryFor(d)))
                {
                    if (onlyFolder.Length > 0 && !path.StartsWith(onlyFolder + "/", StringComparison.Ordinal)) continue;
                    var folded = Fold(path);
                    if (!words.All(folded.Contains)) continue;
                    total++;
                    if (hits.Count < 5000) hits.Add((d.Name, path, words.All(Fold(Path.GetFileName(path)).Contains)));
                }
            }
            var max = o.GetInt("max", 50);
            var ordered = hits.OrderByDescending(h => h.InName).ThenBy(h => h.Relative, StringComparer.CurrentCultureIgnoreCase).Take(max).ToList();
            if (o.Has("json"))
                return PrintJson(new { total, hits = ordered.Select(h => new { path = Path.Combine(roots[h.BaseName], h.Relative), relative = h.Relative, name = Path.GetFileName(h.Relative), index = h.BaseName }).ToArray() });
            Console.WriteLine(total + " resultado(s), " + timer.ElapsedMilliseconds + " ms" + (ordered.Count < total ? " (se muestran " + ordered.Count + ")" : ""));
            foreach (var h in ordered) Console.WriteLine("  [" + h.BaseName + "] " + h.Relative);
            return 0;
        }

        // ---- info ----

        public static int Info(Env env, Options o)
        {
            var directories = new List<string>();
            if (o.Has("index")) directories.Add(o.Get("index"));
            else if (Directory.Exists(env.StoreDir)) directories.AddRange(Directory.GetDirectories(env.StoreDir).Where(d => File.Exists(Path.Combine(d, IndexSchema.MetaFileName)) || File.Exists(Path.Combine(d, IndexSchema.LegacyMetaFileName))));
            if (directories.Count == 0) { Console.WriteLine("No hay índices en " + env.StoreDir + "."); return 0; }

            Console.WriteLine("Versión de esquema de esta biblioteca: " + IndexSchema.Version);
            var problems = 0;
            foreach (var dir in directories)
            {
                var meta = IndexMetadata.TryLoad(dir);
                Console.WriteLine();
                Console.WriteLine(Path.GetFileName(dir));
                if (meta == null) { Console.WriteLine("  SIN metadata (no es un índice de Anaquel, o está a medias)"); problems++; continue; }
                Console.WriteLine("  Nombre: " + meta.Name + "   Base cuando se creó: " + meta.BaseRoot);
                Console.WriteLine("  Actualizado: " + meta.LastUpdatedUtc.ToLocalTime().ToString("g") + " en " + meta.LastUpdatedOnMachine + "   Documentos según la metadata: " + meta.DocumentCount);
                Console.WriteLine("  Esquema: " + meta.SchemaVersion + (meta.SchemaVersion == IndexSchema.Version ? "  OK" : "  ¡DISTINTO! (se reconstruiría)"));
                if (meta.SchemaVersion != IndexSchema.Version) problems++;

                try
                {
                    using var lucene = Lucene.Net.Store.FSDirectory.Open(dir);
                    if (!DirectoryReader.IndexExists(lucene)) { Console.WriteLine("  Lucene: no hay índice dentro"); problems++; continue; }
                    using var reader = DirectoryReader.Open(lucene);
                    var live = MultiFields.GetLiveDocs(reader);
                    var fields = new HashSet<string> { IndexSchema.Path, IndexSchema.TextLength };
                    int docs = 0, pending = 0, empty = 0;
                    var samples = new List<string>();
                    for (var i = 0; i < reader.MaxDoc; i++)
                    {
                        if (live != null && !live.Get(i)) continue;
                        docs++;
                        var doc = reader.Document(i, fields);
                        var len = doc.Get(IndexSchema.TextLength);
                        if (len == "-2") pending++; else if (len == "0") empty++;
                        if (samples.Count < 3) samples.Add(doc.Get(IndexSchema.Path));
                    }
                    Console.WriteLine("  Lucene abre bien: " + docs + " documentos vivos (" + pending + " con el contenido pendiente, " + empty + " sin texto)");
                    Console.WriteLine("  Ejemplos: " + string.Join("  |  ", samples));
                }
                catch (Exception ex) { Console.WriteLine("  Lucene NO abre el índice: " + ex.Message); problems++; }
            }
            Console.WriteLine();
            Console.WriteLine(problems == 0 ? "Todos los índices son compatibles con esta compilación." : problems + " problema(s).");
            return problems == 0 ? 0 : 1;
        }
    }

    /// <summary>Progress&lt;T&gt; posts to a synchronisation context asynchronously; a console tool wants the callback right here, right now.</summary>
    internal sealed class SyncProgress<T> : IProgress<T>
    {
        readonly Action<T> _handler;
        public SyncProgress(Action<T> handler) { _handler = handler; }
        public void Report(T value) { try { _handler(value); } catch (Exception) { } }
    }
}
