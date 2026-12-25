using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Indexing;
using Anaquel.Search.Searching;

namespace Anaquel
{
    /// <summary>
    /// Every "database" (the inbox and each base) has its own Lucene index under the local profile. Indexes are only written
    /// from the Indexes window, never while browsing, so the explorer and the sync clients never contend with the writer.
    /// </summary>
    internal sealed class IndexService
    {
        readonly FolderIndexer _indexer = new FolderIndexer(ExtractorRegistry.CreateDefault());
        readonly SearchService _search = new SearchService();
        readonly SimilarityService _similar = new SimilarityService();

        public ExtractorRegistry Extractors { get; } = ExtractorRegistry.CreateDefault();

        readonly Config _config;

        public IndexService(Config config) { _config = config; }

        public static string DefaultStorageFolder => Path.Combine(Config.Dir, "Indexes");

        /// <summary>The configured folder, or the default under the local profile when none is set.</summary>
        public static string Effective(string configured) => string.IsNullOrWhiteSpace(configured) ? DefaultStorageFolder : configured;

        public string StorageFolder => Effective(_config.IndexFolder);

        int _updating;

        /// <summary>Only one indexing run at a time across every window: Lucene allows a single writer per index.</summary>
        public bool TryBeginUpdate() => Interlocked.CompareExchange(ref _updating, 1, 0) == 0;

        public void EndUpdate() => Interlocked.Exchange(ref _updating, 0);

        public IReadOnlyList<IndexDefinition> Definitions(Config config)
        {
            var list = new List<IndexDefinition> { new IndexDefinition { Name = "Inbox", BaseRoot = Config.InboxPath, PortableId = "{Inbox}", DownloadOnlineFiles = MachineSettings.Current.DownloadOnlineFiles, NamesFirst = MachineSettings.Current.NamesFirst } };
            foreach (var b in config.Bases) list.Add(DefinitionFor(b));
            return list;
        }

        /// <summary>The index of a base. Its folder name comes from the base's portable form, so copying the index to another computer keeps it valid.</summary>
        public static IndexDefinition DefinitionFor(string baseRoot)
        {
            var leaf = Path.GetFileName(baseRoot.TrimEnd(Path.DirectorySeparatorChar));
            return new IndexDefinition
            {
                Name = leaf.Length > 0 ? leaf : baseRoot,
                BaseRoot = baseRoot,
                PortableId = SharedConfig.MakePortable(baseRoot, MachineSettings.Current.Roots),
                DownloadOnlineFiles = MachineSettings.Current.DownloadOnlineFiles,
                NamesFirst = MachineSettings.Current.NamesFirst,
            };
        }

        public string DirectoryFor(IndexDefinition definition)
        {
            var directory = IndexLocator.GetIndexDirectory(StorageFolder, definition);
            if (!Directory.Exists(directory))
            {
                // Indexes made before the portable naming carry the hash of the full local path: rename once
                var legacy = IndexLocator.GetIndexDirectory(StorageFolder, definition, absolute: true);
                if (!string.Equals(legacy, directory, StringComparison.OrdinalIgnoreCase) && Directory.Exists(legacy))
                {
                    try { Directory.Move(legacy, directory); AppLog.Info("Índice de «" + definition.Name + "» renombrado a su nombre portable: " + Path.GetFileName(directory)); }
                    catch (Exception ex) { AppLog.Warn("No se pudo renombrar el índice " + legacy, ex); }
                }
            }
            return directory;
        }

        /// <summary>
        /// Deletes the index of a base that is being removed from the list (it can always be rebuilt). Returns the bytes freed, or -1 when it was
        /// not deleted (an update is running, or a file is locked): the message says why.
        /// </summary>
        public long DeleteIndexOf(string baseRoot, out string message)
        {
            message = null;
            var directory = DirectoryFor(DefinitionFor(baseRoot));
            if (!Directory.Exists(directory)) return 0;

            if (!TryBeginUpdate()) { message = "hay una actualización de índices en curso"; return -1; }
            try
            {
                var size = IndexStorage.SizeOf(new[] { directory });
                Directory.Delete(directory, true);
                AppLog.Info("Índice borrado al quitar la base " + baseRoot + " (" + IndexStorage.FormatSize(size) + ")");
                return size;
            }
            catch (Exception ex)
            {
                AppLog.Warn("No se pudo borrar el índice de " + baseRoot, ex);
                message = ex.Message;
                return -1;
            }
            finally { EndUpdate(); }
        }

        public IndexMetadata MetadataFor(IndexDefinition definition) => IndexMetadata.TryLoad(DirectoryFor(definition));

        public async Task<IndexUpdateResult> UpdateAsync(IndexDefinition definition, bool rebuild, IProgress<IndexProgress> progress, CancellationToken ct)
        {
            AppLog.Info("Índice «" + definition.Name + "»: " + (rebuild ? "reconstruyendo" : "actualizando") + " " + definition.BaseRoot);
            try
            {
                var result = await _indexer.UpdateAsync(definition, definition.BaseRoot, DirectoryFor(definition), rebuild, progress, ct);
                LogResult(definition, result);
                return result;
            }
            catch (OperationCanceledException)
            {
                AppLog.Warn("Índice «" + definition.Name + "»: cancelado");
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Error("Índice «" + definition.Name + "»: la actualización falló", ex);
                throw;
            }
        }

        const int MaxLoggedFiles = 300;

        /// <summary>The run's summary, then one line per file that failed (error) or yielded no text (warning), with its full path.</summary>
        void LogResult(IndexDefinition definition, IndexUpdateResult result)
        {
            AppLog.Info("Índice «" + definition.Name + "»: " + result);
            LogFiles(definition, result.Failures, "ERROR al leer");
            LogFiles(definition, result.Warnings, "Aviso");
        }

        void LogFiles(IndexDefinition definition, List<string> lines, string label)
        {
            var failure = label.StartsWith("ERROR");
            foreach (var line in lines.Take(MaxLoggedFiles))
            {
                // Each line is "relative/path: reason": show the full path so the file can be found
                var split = line.IndexOf(": ", StringComparison.Ordinal);
                var text = split < 0 ? line : Path.Combine(definition.BaseRoot, line.Substring(0, split).Replace('/', (char)92)) + " — " + line.Substring(split + 2);
                var message = "Índice «" + definition.Name + "» " + label + ": " + text;
                if (failure) AppLog.Error(message); else AppLog.Warn(message);
            }
            if (lines.Count > MaxLoggedFiles) AppLog.Warn("Índice «" + definition.Name + "»: … y " + (lines.Count - MaxLoggedFiles) + " más (" + label + ")");
        }

        /// <summary>
        /// After files were moved or copied: refreshes only the folders involved (where they landed and, for a move, where they left),
        /// and only in databases whose index already exists. Returns the names of the indexes updated; an index busy with another
        /// run is skipped (the next full update catches up).
        /// </summary>
        public async Task<List<string>> UpdateAfterTransferAsync(IReadOnlyList<KeyValuePair<string, string>> items, bool moved)
        {
            var updated = new List<string>();
            foreach (var definition in Definitions(_config).Where(d => MetadataFor(d) != null))
            {
                var scopes = new List<IndexScope>();
                void Add(string path, bool isFolder)
                {
                    if (!FileOps.IsSameOrInside(path, definition.BaseRoot)) return;
                    var folder = isFolder ? path : Path.GetDirectoryName(path);
                    var relative = folder.Length <= definition.BaseRoot.TrimEnd((char)92).Length ? "" : folder.Substring(definition.BaseRoot.TrimEnd((char)92).Length).Trim((char)92, (char)47).Replace((char)92, (char)47);
                    if (!scopes.Any(s => s.Recursive == isFolder && string.Equals(s.Folder, relative, StringComparison.OrdinalIgnoreCase))) scopes.Add(new IndexScope(relative, isFolder));
                }

                foreach (var item in items)
                {
                    var folder = Directory.Exists(item.Value); // the destination tells whether the item is a folder, even when the source is gone
                    Add(item.Value, folder);
                    if (moved) Add(item.Key, folder);
                }
                if (scopes.Count == 0) continue;

                if (!TryBeginUpdate()) { AppLog.Info("Índice «" + definition.Name + "» ocupado: no se actualiza tras mover o copiar"); continue; }
                try
                {
                    var result = await _indexer.UpdateAsync(definition, definition.BaseRoot, DirectoryFor(definition), false, null, CancellationToken.None, scopes);
                    AppLog.Info("Índice «" + definition.Name + "» tras mover o copiar: " + result);
                    LogFiles(definition, result.Failures, "ERROR al leer");
                    LogFiles(definition, result.Warnings, "Aviso");
                    updated.Add(definition.Name);
                }
                catch (Exception ex) { AppLog.Error("Índice «" + definition.Name + "» tras mover o copiar", ex); }
                finally { EndUpdate(); }
            }
            return updated;
        }

        /// <summary>The text the index already holds for this file (instant), or null when it is not indexed or changed since.</summary>
        public string TryGetIndexedContent(string fullPath)
        {
            try
            {
                var definition = Definitions(_config).Where(d => FileOps.IsSameOrInside(fullPath, d.BaseRoot) && MetadataFor(d) != null).OrderByDescending(d => d.BaseRoot.Length).FirstOrDefault();
                return definition == null ? null : IndexContentReader.TryGetContent(DirectoryFor(definition), definition.BaseRoot, fullPath);
            }
            catch (Exception ex) { AppLog.Warn("Contenido del índice para la vista previa", ex); return null; }
        }

        /// <summary>Only indexes that have been built at least once can be searched.</summary>
        public List<SearchTarget> Targets(IEnumerable<IndexDefinition> definitions) =>
            definitions.Where(d => MetadataFor(d) != null)
                       .Select(d => new SearchTarget(d.Name, DirectoryFor(d), d.BaseRoot))
                       .ToList();

        const long MaxBytesToReadForSuggestions = 60L * 1024 * 1024;

        /// <summary>
        /// Folders (other than where the files are now, and never the Inbox) that hold documents similar to <paramref name="sources"/>.
        /// Several files vote together; only the first few are read, since more adds time without changing the answer.
        /// </summary>
        public async Task<IReadOnlyList<FolderSuggestion>> SuggestFoldersAsync(Config config, IReadOnlyList<string> sources)
        {
            var definitions = Definitions(config).Where(d => !FileOps.SamePath(d.BaseRoot, Config.InboxPath)).ToList();
            var targets = Targets(definitions);
            if (targets.Count == 0 || sources.Count == 0) return new List<FolderSuggestion>();

            var excludeFiles = new HashSet<string>(sources, StringComparer.OrdinalIgnoreCase);
            var excludeFolders = new HashSet<string>(
                sources.Select(s => Path.GetDirectoryName(s.TrimEnd((char)92, (char)47))).Where(f => f != null).Concat(new[] { Config.InboxPath }),
                StringComparer.OrdinalIgnoreCase);

            var merged = new Dictionary<string, FolderSuggestion>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources.Take(3))
            {
                var text = await Task.Run(() => ReadText(source));
                var found = await _similar.SuggestAsync(targets, text, Path.GetFileName(source.TrimEnd((char)92, (char)47)), excludeFiles, excludeFolders, 6);
                foreach (var s in found)
                {
                    if (!merged.TryGetValue(s.Folder, out var total)) merged[s.Folder] = total = new FolderSuggestion { Folder = s.Folder };
                    total.Score += s.Score;
                    total.Count += s.Count;
                    foreach (var example in s.Examples) if (total.Examples.Count < 3 && !total.Examples.Contains(example)) total.Examples.Add(example);
                }
            }
            return merged.Values.OrderByDescending(s => s.Score).Take(6).ToList();
        }

        /// <summary>The documents of the indexed bases (and the Inbox) most like <paramref name="source"/>, best first.</summary>
        public async Task<IReadOnlyList<SimilarDocument>> SimilarDocumentsAsync(Config config, string source, int max)
        {
            var targets = Targets(Definitions(config));
            if (targets.Count == 0) return new List<SimilarDocument>();
            var text = await Task.Run(() => ReadText(source));
            return await _similar.FindAsync(targets, text, Path.GetFileName(source), new HashSet<string>(new[] { source }, StringComparer.OrdinalIgnoreCase), max);
        }

        string ReadText(string path)
        {
            try
            {
                if (Directory.Exists(path) || new FileInfo(path).Length > MaxBytesToReadForSuggestions) return ""; // the file name still counts
                return Extractors.TryGet(Path.GetExtension(path), out var extractor) ? extractor.ExtractFile(path) : "";
            }
            catch (Exception ex) { App.Log("ReadText " + path, ex); return ""; }
        }

        public Task<SearchResult> SearchAsync(IReadOnlyList<SearchTarget> targets, string query, int max, CancellationToken ct, string folderPrefix = null,
            IReadOnlyList<string> onlyFiles = null, IReadOnlyList<string> onlyFolders = null) =>
            _search.SearchAsync(targets, query, max, ct, folderPrefix, onlyFiles, onlyFolders);
    }
}
