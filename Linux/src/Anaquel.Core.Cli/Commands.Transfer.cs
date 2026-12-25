using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Indexing;
using Anaquel.Search.Searching;

namespace Anaquel.Core.Cli
{
    internal sealed class TransferItem { public string From { get; set; } public string To { get; set; } }

    /// <summary>One «move» or «copy» run, remembered so «undo» can put it back (the last 30, kept in a file so it survives the program).</summary>
    internal sealed class UndoEntry
    {
        public bool Copy { get; set; }
        public string Label { get; set; } = "";
        public List<TransferItem> Items { get; set; } = new List<TransferItem>();
    }

    // Move, copy and undo with the Windows app's behaviour: a name already taken gets «(2)», nothing is overwritten, the touched folders of every
    // index that exists are re-read right away, and the destination goes to the recent folders
    internal static partial class Commands
    {
        const int UndoDepth = 30;
        const int RecentDepth = 8;

        static string UndoLog(Env env) => Path.Combine(env.DataDir, "undo.json");

        static List<UndoEntry> LoadUndo(Env env)
        {
            try { if (File.Exists(UndoLog(env))) return JsonSerializer.Deserialize<List<UndoEntry>>(File.ReadAllText(UndoLog(env))) ?? new List<UndoEntry>(); }
            catch (JsonException) { }
            return new List<UndoEntry>();
        }

        static void SaveUndo(Env env, List<UndoEntry> entries)
        {
            Directory.CreateDirectory(env.DataDir);
            File.WriteAllText(UndoLog(env), JsonSerializer.Serialize(entries.Skip(Math.Max(0, entries.Count - UndoDepth)).ToList()), new UTF8Encoding(false));
        }

        /// <summary>Recent destinations are per computer: they are written to the local config.json even when the other lists are shared.</summary>
        static List<string> LoadRecents(Env env)
        {
            var file = Path.Combine(env.DataDir, "config.json");
            if (!File.Exists(file)) return new List<string>();
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.TryGetProperty("RecentFolders", out var list) && list.ValueKind == JsonValueKind.Array)
                    return list.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToList();
            }
            catch (JsonException) { }
            return new List<string>();
        }

        static void RememberFolder(Env env, string folder)
        {
            var recents = LoadRecents(env);
            recents.RemoveAll(p => SameFolder(p, folder));
            recents.Insert(0, folder);
            if (recents.Count > RecentDepth) recents.RemoveRange(RecentDepth, recents.Count - RecentDepth);

            var file = Path.Combine(env.DataDir, "config.json");
            var root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
            root["RecentFolders"] = JsonNode.Parse(JsonSerializer.Serialize(recents));
            Directory.CreateDirectory(env.DataDir);
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staging, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
        }

        /// <summary>
        /// Re-reads, in every base that has an index, only the folders a move or copy touched (where things landed and, for a move, where they came from),
        /// so a search sees the change at once without a full pass. Returns the names of the indexes updated.
        /// </summary>
        static async Task<List<string>> ReindexAfterTransferAsync(Env env, IEnumerable<TransferItem> items, bool moved, CancellationToken ct, Action<string> log)
        {
            var updated = new List<string>();
            var list = items.ToList();
            if (list.Count == 0) return updated;

            await SetUpOcrAsync(env, new Options(), ct); // text recognised earlier counts, nothing is recognised now
            var indexer = new FolderIndexer(LinuxExtractors.Create());
            foreach (var definition in KnownBases(env).Where(env.HasIndex))
            {
                var root = Path.GetFullPath(definition.BaseRoot).TrimEnd('/');
                var scopes = new List<IndexScope>();
                void Add(string path, bool isFolder)
                {
                    if (path != root && !path.StartsWith(root + "/", StringComparison.Ordinal)) return;
                    var folder = isFolder ? path : Path.GetDirectoryName(path);
                    var relative = folder.Length <= root.Length ? "" : folder.Substring(root.Length).Trim('/');
                    if (!scopes.Any(s => s.Recursive == isFolder && s.Folder == relative)) scopes.Add(new IndexScope(relative, isFolder));
                }
                foreach (var item in list)
                {
                    var isFolder = Directory.Exists(item.To); // the destination tells, even when the source is gone
                    Add(item.To, isFolder);
                    if (moved) Add(item.From, isFolder);
                }
                if (scopes.Count == 0) continue;

                try
                {
                    var result = await indexer.UpdateAsync(definition, definition.BaseRoot, env.DirectoryFor(definition), false, null, ct, scopes);
                    updated.Add(definition.Name);
                    log("Índice «" + definition.Name + "»: " + result);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { log("Índice «" + definition.Name + "» no se actualizó (¿otra actualización en curso?): " + ex.Message + ". «index» lo pondrá al día."); }
            }
            return updated;
        }

        // ---- move / copy ----

        public static async Task<int> TransferAsync(Env env, Options o, bool move, CancellationToken ct)
        {
            var verb = move ? "move" : "copy";
            if (o.Words.Count < 2) { Console.Error.WriteLine("Uso: " + verb + " CARPETA_DESTINO FICHERO… [--create] [--no-index] [--json]"); return 2; }
            var destination = Path.GetFullPath(o.Words[0]).TrimEnd('/');
            if (!Directory.Exists(destination))
            {
                if (!o.Has("create")) { Console.Error.WriteLine("No existe la carpeta de destino " + destination + " (--create la crea)."); return 2; }
                Directory.CreateDirectory(destination);
            }

            var done = new List<TransferItem>();
            var failed = new List<(string Path, string Error)>();
            foreach (var word in o.Words.Skip(1))
            {
                var source = Path.GetFullPath(word).TrimEnd('/');
                try
                {
                    if (!File.Exists(source) && !Directory.Exists(source)) throw new FileNotFoundException("no existe");
                    var target = move ? FileOps.Move(source, destination) : FileOps.Copy(source, destination);
                    if (move && target == source) { failed.Add((source, "ya estaba en esa carpeta")); continue; }
                    done.Add(new TransferItem { From = source, To = target });
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException) { failed.Add((source, ex.Message)); }
            }

            if (move && done.Count > 0) Relations.Moved(env, done.Select(d => new KeyValuePair<string, string>(d.From, d.To)));
            var updated = new List<string>();
            if (done.Count > 0)
            {
                var undo = LoadUndo(env);
                undo.Add(new UndoEntry { Copy = !move, Label = Path.GetFileName(destination), Items = done });
                SaveUndo(env, undo);
                RememberFolder(env, destination);
                if (!o.Has("no-index")) updated = await ReindexAfterTransferAsync(env, done, move, ct, m => { if (!o.Has("json")) Say(m); });
            }

            if (o.Has("json"))
                PrintJson(new { moved = move, destination, items = done.Select(i => new { from = i.From, to = i.To }).ToArray(), failed = failed.Select(f => new { path = f.Path, error = f.Error }).ToArray(), indexed = updated.ToArray() });
            else
            {
                foreach (var item in done) Console.WriteLine((move ? "Movido: " : "Copiado: ") + item.From + " → " + item.To);
                foreach (var f in failed) Console.Error.WriteLine("No se pudo con " + f.Path + ": " + f.Error);
                if (done.Count > 0) Console.WriteLine("«undo» lo deshace." + (updated.Count > 0 ? " Índices al día: " + string.Join(", ", updated) + "." : ""));
            }
            return failed.Count == 0 ? 0 : 1;
        }

        public static async Task<int> UndoAsync(Env env, Options o, CancellationToken ct)
        {
            var entries = LoadUndo(env);
            if (entries.Count == 0) { if (o.Has("json")) return PrintJson(new { undone = false }); Console.WriteLine("No hay nada que deshacer."); return 0; }

            var entry = entries[entries.Count - 1];
            entries.RemoveAt(entries.Count - 1);
            SaveUndo(env, entries);

            var restored = new List<TransferItem>();
            var problems = new List<string>();
            foreach (var item in Enumerable.Reverse(entry.Items))
            {
                try
                {
                    var isFolder = Directory.Exists(item.To);
                    if (!File.Exists(item.To) && !isFolder) { problems.Add("ya no está: " + item.To); continue; }
                    if (entry.Copy)
                    {
                        // A copy is undone by sending it to the trash, never by deleting it
                        if (await TrashQuietlyAsync(item.To, ct)) restored.Add(new TransferItem { From = item.To, To = item.To });
                        else problems.Add("no se pudo mandar a la papelera: " + item.To);
                        continue;
                    }
                    // Back to its folder under its first name, or «(2)» when that name is taken now
                    var back = FileOps.UniquePath(item.From, isFolder);
                    Directory.CreateDirectory(Path.GetDirectoryName(back));
                    if (isFolder) Directory.Move(item.To, back); else File.Move(item.To, back);
                    restored.Add(new TransferItem { From = item.To, To = back });
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { problems.Add(item.To + ": " + ex.Message); }
            }

            if (restored.Count > 0) Relations.Moved(env, restored.Select(r => new KeyValuePair<string, string>(r.From, r.To)));
            var updated = new List<string>();
            if (restored.Count > 0 && !o.Has("no-index"))
                updated = await ReindexAfterTransferAsync(env, restored, moved: true, ct, m => { if (!o.Has("json")) Say(m); });

            if (o.Has("json")) return PrintJson(new { undone = true, copy = entry.Copy, label = entry.Label, restored = restored.Count, problems = problems.ToArray(), indexed = updated.ToArray() });
            Console.WriteLine((entry.Copy ? "Copias a la papelera: " : "Devueltos a su sitio: ") + restored.Count + " de " + entry.Items.Count + (updated.Count > 0 ? ". Índices al día: " + string.Join(", ", updated) + "." : ""));
            foreach (var p in problems) Console.Error.WriteLine("  " + p);
            return problems.Count == 0 ? 0 : 1;
        }

        // ---- folders (the catalogue for «go to») and suggest (where do documents like this live) ----

        /// <summary>Every folder of every indexed base, taken from the indexes (no walk of the disk, which on a cloud drive would take minutes), with the favourites and recents.</summary>
        public static int Folders(Env env, Options o)
        {
            var folders = new List<object>();
            foreach (var d in KnownBases(env).Where(env.HasIndex).Where(d => o.GetAll("base").Count == 0 || o.GetAll("base").Contains(d.Name, StringComparer.OrdinalIgnoreCase)))
            {
                var root = Path.GetFullPath(d.BaseRoot).TrimEnd('/');
                var dirs = new HashSet<string>(StringComparer.Ordinal) { "" };
                foreach (var path in IndexInventory.ReadPaths(env.DirectoryFor(d)))
                {
                    var slash = path.LastIndexOf('/');
                    while (slash > 0) { var folder = path.Substring(0, slash); if (!dirs.Add(folder)) break; slash = folder.LastIndexOf('/'); }
                }
                foreach (var relative in dirs) folders.Add(new { path = relative.Length == 0 ? root : root + "/" + relative, @base = d.Name, relative });
            }
            // The Inbox has no index but it is where things are filed from and to: it is always offered, with its subfolders (it is small, so they are read from the disk)
            var inbox = Path.GetFullPath(env.InboxPath).TrimEnd('/');
            if (Directory.Exists(inbox))
            {
                folders.Insert(0, new { path = inbox, @base = "Inbox", relative = "" });
                foreach (var sub in Directory.EnumerateDirectories(inbox, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).OrderBy(p => p, StringComparer.Ordinal))
                    folders.Add(new { path = sub, @base = "Inbox", relative = sub.Substring(inbox.Length + 1) });
            }
            // A base with no index cannot list its folders without walking a disk that may be in the cloud: only its root is offered
            foreach (var d in KnownBases(env).Where(d => !env.HasIndex(d) && d.PortableId != "{Inbox}" && Directory.Exists(d.BaseRoot)))
                folders.Add(new { path = Path.GetFullPath(d.BaseRoot).TrimEnd('/'), @base = d.Name, relative = "" });
            return PrintJson(new
            {
                favorites = ReadList<string>(env, "FavoriteFolders").Select(f => PathAlias.Resolve(f, env.Machine.Roots)).Where(Directory.Exists).ToArray(),
                recents = LoadRecents(env).Where(Directory.Exists).ToArray(),
                folders = folders.ToArray(),
            });
        }

        /// <summary>The folders that hold documents like the given files (Lucene's «more like this» over the indexes); the Inbox is not a destination.</summary>
        public static async Task<int> SuggestAsync(Env env, Options o, CancellationToken ct)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Uso: suggest FICHERO… --json"); return 2; }
            var bases = KnownBases(env).Where(d => d.PortableId != "{Inbox}" && env.HasIndex(d)).ToList();
            var sources = o.Words.Select(Path.GetFullPath).ToList();
            if (bases.Count == 0) return PrintJson(new { suggestions = new object[0] });

            var index = new IndexService(env, bases);
            var targets = index.Targets(bases);
            var excludeFiles = new HashSet<string>(sources, StringComparer.Ordinal);
            var excludeFolders = new HashSet<string>(sources.Select(s => Path.GetDirectoryName(s)).Where(f => f != null).Concat(new[] { env.InboxPath }), StringComparer.Ordinal);

            var merged = new Dictionary<string, FolderSuggestion>(StringComparer.Ordinal);
            foreach (var source in sources.Take(3))
            {
                string text = "";
                try
                {
                    if (File.Exists(source) && new FileInfo(source).Length <= 60L * 1024 * 1024 && index.Extractors.TryGet(Path.GetExtension(source), out var extractor)) text = extractor.ExtractFile(source) ?? "";
                }
                catch (Exception) { } // the file name still counts
                foreach (var s in await new SimilarityService().SuggestAsync(targets, text, Path.GetFileName(source), excludeFiles, excludeFolders, 6, ct))
                {
                    if (!merged.TryGetValue(s.Folder, out var total)) merged[s.Folder] = total = new FolderSuggestion { Folder = s.Folder };
                    total.Score += s.Score;
                    total.Count += s.Count;
                    foreach (var example in s.Examples) if (total.Examples.Count < 3 && !total.Examples.Contains(example)) total.Examples.Add(example);
                }
            }
            return PrintJson(new { suggestions = merged.Values.OrderByDescending(s => s.Score).Take(6).Select(s => new { folder = s.Folder, score = s.Score, count = s.Count, examples = s.Examples }).ToArray() });
        }
    }
}

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        /// <summary>
        /// Brings the indexes up to date after a move or copy done with --no-index: «reindex FROM TO [FROM TO…]» (--copy when nothing left its place).
        /// The shell does the move first and this afterwards, in the background, so the window is not held while files are read, which on a cloud drive is slow.
        /// </summary>
        public static async Task<int> ReindexAsync(Env env, Options o, CancellationToken ct)
        {
            if (o.Words.Count == 0 || o.Words.Count % 2 != 0) { Console.Error.WriteLine("Uso: reindex ORIGEN DESTINO [ORIGEN DESTINO…] [--copy]"); return 2; }
            var items = new List<TransferItem>();
            for (var i = 0; i < o.Words.Count; i += 2) items.Add(new TransferItem { From = Path.GetFullPath(o.Words[i]), To = Path.GetFullPath(o.Words[i + 1]) });
            var updated = await ReindexAfterTransferAsync(env, items, moved: !o.Has("copy"), ct, m => { if (!o.Has("json")) Say(m); });
            return o.Has("json") ? PrintJson(new { indexed = updated.ToArray() }) : 0;
        }
    }
}
