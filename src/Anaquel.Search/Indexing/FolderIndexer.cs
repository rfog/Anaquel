using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using Anaquel.Search.Extraction;
using Lucene.Net.Documents;
using Lucene.Net.Index;
using LuceneDirectory = Lucene.Net.Store.Directory;

namespace Anaquel.Search.Indexing;

/// <summary>
/// Incremental indexer. Documents are keyed by path relative to the index base root, never by absolute path,
/// so an index built on one machine can be copied to another and only updated there.
/// </summary>
public sealed class IndexScope
{
    public IndexScope(string folder, bool recursive) { Folder = folder; Recursive = recursive; }

    /// <summary>Folder relative to the index base root, with "/" separators; empty is the root itself.</summary>
    public string Folder { get; }
    public bool Recursive { get; }
}

public sealed class FolderIndexer
{
    // Cloud placeholder bits (not exposed by System.IO.FileAttributes): opening such a file triggers a download.
    /// <summary>The stored text length of a document that has a name but whose content has not been read yet.</summary>
    public const long PendingTextLength = -2;

    private const int BatchFiles = 500;
    private static readonly TimeSpan BatchTime = TimeSpan.FromSeconds(45);

    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    private static readonly HashSet<string> StoredFieldsForDiff = new(StringComparer.Ordinal)
    {
        IndexSchema.Path, IndexSchema.ModifiedTicks, IndexSchema.Size, IndexSchema.Hash, IndexSchema.TextLength,
    };

    private readonly ExtractorRegistry _extractors;

    public FolderIndexer(ExtractorRegistry extractors) => _extractors = extractors;

    public IReadOnlyList<string> SupportedExtensions => _extractors.SupportedExtensions;

    public Task<IndexUpdateResult> UpdateAsync(
        IndexDefinition definition,
        string resolvedBaseRoot,
        string indexDirectory,
        bool rebuild,
        IProgress<IndexProgress>? progress,
        CancellationToken ct,
        IReadOnlyList<IndexScope>? scopes = null) =>
        Task.Run(() => Update(definition, resolvedBaseRoot, indexDirectory, rebuild, progress, ct, scopes), ct);

    private IndexUpdateResult Update(
        IndexDefinition definition,
        string baseRoot,
        string indexDirectory,
        bool rebuild,
        IProgress<IndexProgress>? progress,
        CancellationToken ct,
        IReadOnlyList<IndexScope>? scopes)
    {
        var stopwatch = Stopwatch.StartNew();
        var result = new IndexUpdateResult();

        if (!System.IO.Directory.Exists(baseRoot))
        {
            throw new DirectoryNotFoundException($"Base folder not found: {baseRoot}");
        }

        var metadata = IndexMetadata.TryLoad(indexDirectory);
        if (metadata is not null && metadata.SchemaVersion != IndexSchema.Version)
        {
            // An index written with a different analyzer or field layout cannot be patched incrementally.
            rebuild = true;
        }

        if (rebuild && System.IO.Directory.Exists(indexDirectory))
        {
            System.IO.Directory.Delete(indexDirectory, recursive: true);
        }

        System.IO.Directory.CreateDirectory(indexDirectory);

        progress?.Report(new IndexProgress("Enumerando ficheros", 0, 0, null));
        var online = new List<FileInfo>();
        var files = scopes is null ? EnumerateCandidates(definition, baseRoot, ct, online) : EnumerateScopes(definition, baseRoot, scopes, ct, online);

        using LuceneDirectory directory = Lucene.Net.Store.FSDirectory.Open(indexDirectory);
        var existing = LoadExistingState(directory);

        using var analyzer = IndexSchema.CreateAnalyzer();
        var config = new IndexWriterConfig(IndexSchema.MatchVersion, analyzer) { OpenMode = OpenMode.CREATE_OR_APPEND };
        using var writer = new IndexWriter(directory, config);

        var seenKeys = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var processed = 0;

        // A file that exists but is only in the cloud is not gone: its entry stays. When it is new or changed it is downloaded and indexed if
        // the setting allows (reading it makes the sync client fetch it); otherwise it waits until it is on disk.
        var toDownload = new List<FileInfo>();
        foreach (var file in online.GroupBy(o => o.FullName, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
        {
            var onlineKey = IndexSchema.MakeKey(Compat.RelativePath(baseRoot, file.FullName).Replace((char)92, (char)47));
            seenKeys[onlineKey] = 0;
            var current = existing.TryGetValue(onlineKey, out var known) && known.Size == file.Length && known.ModifiedTicks == file.LastWriteTimeUtc.Ticks;
            if (current || !definition.DownloadOnlineFiles) { result.OnlineKept++; continue; }
            toDownload.Add(file);
        }
        result.OnlineDownloaded = toDownload.Count;
        if (toDownload.Count > 0) files = files.Concat(toDownload).ToList();

        // Work is saved in batches, with the metadata, so a partial index is already searchable and a pause, a crash or a closed window loses
        // at most the last batch. Without this a long first pass kept everything in memory until the very end.
        var commitGate = new object();
        var sinceCommit = 0;
        var lastCommit = DateTime.UtcNow;

        void SaveMetadata() => new IndexMetadata
        {
            SchemaVersion = IndexSchema.Version,
            Name = definition.Name,
            BaseRoot = definition.BaseRoot,
            LastUpdatedUtc = DateTimeOffset.UtcNow,
            DocumentCount = Math.Max(0, writer.NumDocs),
            LastUpdatedOnMachine = Environment.MachineName,
        }.Save(indexDirectory);

        void Checkpoint(bool force = false)
        {
            var count = force ? sinceCommit : Interlocked.Increment(ref sinceCommit);
            if (!force && count < BatchFiles && DateTime.UtcNow - lastCommit < BatchTime) return;
            lock (commitGate)
            {
                if (!force && Volatile.Read(ref sinceCommit) < BatchFiles && DateTime.UtcNow - lastCommit < BatchTime) return; // another worker just did it
                if (force && sinceCommit == 0) return;
                writer.Commit();
                SaveMetadata();
                Interlocked.Exchange(ref sinceCommit, 0);
                lastCommit = DateTime.UtcNow;
            }
        }

        var options = new ParallelOptions
        {
            CancellationToken = ct,

            // PDF extraction is CPU-bound, but leaving cores free keeps the desktop responsive during long rebuilds.
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2),
        };

        try
        {
            if (definition.NamesFirst && scopes is null)
            {
                // Phase 1: every new file by name, with no reading. Listing is all a cloud mount needs for this.
                var fresh = files.Where(f => !existing.ContainsKey(IndexSchema.MakeKey(Compat.RelativePath(baseRoot, f.FullName).Replace((char)92, (char)47)))).ToList();
                var named = 0;
                var namesOptions = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount) };
                Parallel.ForEach(fresh, namesOptions, file =>
                {
                    var relative = Compat.RelativePath(baseRoot, file.FullName).Replace((char)92, (char)47);
                    var key = IndexSchema.MakeKey(relative);
                    try
                    {
                        writer.UpdateDocument(new Term(IndexSchema.PathKey, key), BuildPendingDocument(relative, key, file.Extension, file.LastWriteTimeUtc.Ticks, file.Length));
                        Interlocked.Increment(ref result.NameOnly);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        lock (result.Failures) result.Failures.Add($"{relative}: {ex.Message}");
                    }
                    Checkpoint();
                    var done = Interlocked.Increment(ref named);
                    if (done % 200 == 0 || done == fresh.Count) progress?.Report(new IndexProgress("Nombres de ficheros", done, fresh.Count, relative));
                });

                // Phase 2 order: the newest first and, among those, the smallest, so the most useful content arrives early
                files = files.OrderByDescending(f => f.LastWriteTimeUtc).ThenBy(f => f.Length).ToList();
            }

            Parallel.ForEach(files, options, file =>
            {
                var relative = Compat.RelativePath(baseRoot, file.FullName).Replace('\\', '/');
                var key = IndexSchema.MakeKey(relative);
                seenKeys[key] = 0;

                try
                {
                    ProcessFile(writer, file, relative, key, existing, result);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    lock (result.Failures)
                    {
                        result.Failures.Add($"{relative}: {ex.Message}");
                    }
                }

                Checkpoint();
                var done = Interlocked.Increment(ref processed);
                if (done % 25 == 0 || done == files.Count)
                {
                    progress?.Report(new IndexProgress(definition.NamesFirst && scopes is null ? "Contenido" : "Indexando", done, files.Count, relative));
                }
            });
        }
        catch (OperationCanceledException)
        {
            // A pause: what is done is kept and searchable, and the next pass continues from here
            Checkpoint(force: true);
            throw;
        }

        foreach (var key in existing.Keys.Where(k => !seenKeys.ContainsKey(k) && (scopes is null || InScope(k, scopes))))
        {
            writer.DeleteDocuments(new Term(IndexSchema.PathKey, key));
            result.Removed++;
        }

        progress?.Report(new IndexProgress("Guardando índice", files.Count, files.Count, null));
        writer.Commit();

        SaveMetadata();

        result.Elapsed = stopwatch.Elapsed;
        return result;
    }

    private void ProcessFile(
        IndexWriter writer,
        FileInfo file,
        string relative,
        string key,
        IReadOnlyDictionary<string, ExistingDoc> existing,
        IndexUpdateResult result)
    {
        var ticks = file.LastWriteTimeUtc.Ticks;
        var size = file.Length;
        var isPdf = string.Equals(file.Extension, ".pdf", StringComparison.OrdinalIgnoreCase);
        var ocr = ExtractionServices.Ocr;

        if (existing.TryGetValue(key, out var previous))
        {
            // A PDF that had no text may have some now (OCR was run on it, or turned on): index it again even though the file is unchanged
            var retryForOcr = isPdf && ocr is not null && previous.TextLength == 0 && ocr.CanProvide(file.FullName);

            // Known by name only (a paused names-first pass): the content still has to be read, even though the file has not changed
            var pending = previous.TextLength == PendingTextLength;
            if (pending) retryForOcr = true;

            if (!retryForOcr && previous.Size == size && previous.ModifiedTicks == ticks)
            {
                Interlocked.Increment(ref result.Unchanged);
                return;
            }

            // Sync clients and copies between machines often rewrite timestamps without changing content.
            // Hashing is far cheaper than re-extracting a PDF, so check content identity before doing real work.
            if (!retryForOcr && previous.Size == size && previous.Hash is not null)
            {
                var hash = ComputeHash(file.FullName);
                if (string.Equals(hash, previous.Hash, StringComparison.Ordinal) && previous.Content is not null)
                {
                    writer.UpdateDocument(new Term(IndexSchema.PathKey, key),
                        BuildDocument(relative, key, file.Extension, ticks, size, hash, previous.Content));
                    Interlocked.Increment(ref result.MetadataOnly);
                    return;
                }
            }
        }

        var contentHash = ComputeHash(file.FullName);
        var text = _extractors.TryGet(file.Extension, out var extractor) ? extractor.ExtractFile(file.FullName) : "";
        if (isPdf && ocr is not null && string.IsNullOrWhiteSpace(text))
        {
            var recognised = ocr.GetText(file.FullName);
            if (!string.IsNullOrWhiteSpace(recognised)) { text = recognised; Interlocked.Increment(ref result.Ocr); }
        }
        if (extractor is not null && size > 0 && string.IsNullOrWhiteSpace(text))
        {
            lock (result.Warnings) result.Warnings.Add(relative + ": sin texto extraíble (¿PDF escaneado, protegido o vacío?): se indexa solo por nombre" + (ocr is null ? "" : " (el OCR no dio texto o está desactivado)"));
        }
        writer.UpdateDocument(new Term(IndexSchema.PathKey, key),
            BuildDocument(relative, key, file.Extension, ticks, size, contentHash, text));

        if (previous is null)
        {
            Interlocked.Increment(ref result.Added);
        }
        else
        {
            Interlocked.Increment(ref result.Updated);
        }
    }

    /// <summary>A partial pass walks only these folders, so nothing outside them is added or removed.</summary>
    private List<FileInfo> EnumerateScopes(IndexDefinition definition, string baseRoot, IReadOnlyList<IndexScope> scopes, CancellationToken ct, List<FileInfo> online)
    {
        var unique = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var scope in scopes)
        {
            var one = new IndexDefinition
            {
                Name = definition.Name,
                BaseRoot = definition.BaseRoot,
                Extensions = definition.Extensions,
                SkipCloudPlaceholders = definition.SkipCloudPlaceholders,
                DownloadOnlineFiles = definition.DownloadOnlineFiles,
                Recursive = scope.Recursive,
                IncludedFolders = new List<string> { scope.Folder },
            };
            foreach (var file in EnumerateCandidates(one, baseRoot, ct, online)) unique[file.FullName] = file;
        }

        return unique.Values.ToList();
    }

    private static bool InScope(string key, IReadOnlyList<IndexScope> scopes)
    {
        foreach (var scope in scopes)
        {
            var folder = scope.Folder.Replace((char)92, '/').Trim('/');
            var prefix = folder.Length == 0 ? "" : IndexSchema.MakeKey(folder) + "/";
            if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (scope.Recursive || key.IndexOf('/', prefix.Length) < 0) return true;
        }

        return false;
    }

    private List<FileInfo> EnumerateCandidates(IndexDefinition definition, string baseRoot, CancellationToken ct, List<FileInfo> online)
    {
        // An empty list means "every supported type", so new extractors apply to hand-written definitions too.
        var extensions = definition.Extensions.Count == 0
            ? null
            : new HashSet<string>(
                definition.Extensions.Select(e => e.StartsWith(".") ? e : "." + e),
                StringComparer.OrdinalIgnoreCase);

        var unique = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in NormalizeIncludedFolders(definition.IncludedFolders))
        {
            var full = folder.Length == 0 ? baseRoot : Path.Combine(baseRoot, folder.Replace('/', Path.DirectorySeparatorChar));
            if (!System.IO.Directory.Exists(full))
            {
                continue;
            }

            foreach (var path in EnumerateFilesSafe(full, definition.Recursive))
            {
                ct.ThrowIfCancellationRequested();
                var info = new FileInfo(path);
                if (extensions is not null && !extensions.Contains(info.Extension) || !_extractors.IsSupported(info.Extension))
                {
                    continue;
                }

                if (definition.SkipCloudPlaceholders && IsCloudPlaceholder(info))
                {
                    online.Add(info); // not indexed now, but it exists: the caller must not treat it as deleted
                    continue;
                }

                if (!unique.ContainsKey(info.FullName)) unique[info.FullName] = info;
            }
        }

        return unique.Values.ToList();
    }

    /// <summary>Walks a tree skipping hidden and system entries and anything unreadable (what EnumerationOptions did on modern .NET).</summary>
    private static IEnumerable<string> EnumerateFilesSafe(string root, bool recursive)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            string[] files;
            try { files = System.IO.Directory.GetFiles(folder); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { continue; }

            foreach (var file in files)
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(file); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { continue; }
                if ((attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0) yield return file;
            }

            if (!recursive) continue;
            string[] subfolders;
            try { subfolders = System.IO.Directory.GetDirectories(folder); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { continue; }
            foreach (var sub in subfolders)
            {
                try { if ((File.GetAttributes(sub) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue; }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { continue; }
                pending.Push(sub);
            }
        }
    }

    /// <summary>Drops folders already covered by a selected ancestor, so overlapping selections are not walked twice.</summary>
    public static List<string> NormalizeIncludedFolders(IEnumerable<string> folders)
    {
        var cleaned = folders
            .Select(f => f.Replace('\\', '/').Trim('/').Trim())
            .Where(f => f != ".")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f.Length)
            .ToList();

        if (cleaned.Count == 0 || cleaned.Contains(""))
        {
            return new List<string> { "" };
        }

        var result = new List<string>();
        foreach (var folder in cleaned)
        {
            if (!result.Any(parent => folder.StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(folder);
            }
        }

        return result;
    }

    private static bool IsCloudPlaceholder(FileInfo info)
    {
        var attributes = info.Attributes;
        return (attributes & (FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) != 0;
    }

    private static Dictionary<string, ExistingDoc> LoadExistingState(LuceneDirectory directory)
    {
        var state = new Dictionary<string, ExistingDoc>(StringComparer.Ordinal);
        if (!DirectoryReader.IndexExists(directory))
        {
            return state;
        }

        using var reader = DirectoryReader.Open(directory);
        var liveDocs = MultiFields.GetLiveDocs(reader);
        for (var docId = 0; docId < reader.MaxDoc; docId++)
        {
            if (liveDocs is not null && !liveDocs.Get(docId))
            {
                continue;
            }

            // Loading only the diff fields avoids pulling every stored content blob into memory.
            var doc = reader.Document(docId, StoredFieldsForDiff);
            var path = doc.Get(IndexSchema.Path);
            if (path is null)
            {
                continue;
            }

            state[IndexSchema.MakeKey(path)] = new ExistingDoc(
                long.TryParse(doc.Get(IndexSchema.ModifiedTicks), out var ticks) ? ticks : 0,
                long.TryParse(doc.Get(IndexSchema.Size), out var size) ? size : -1,
                doc.Get(IndexSchema.Hash),
                new Lazy<string?>(() => LoadContent(directory, path)),
                long.TryParse(doc.Get(IndexSchema.TextLength), out var textLength) ? textLength : -1);
        }

        return state;
    }

    // Content is only needed for the rare metadata-only rewrite, so it is fetched lazily with its own reader.
    private static string? LoadContent(LuceneDirectory directory, string path)
    {
        using var reader = DirectoryReader.Open(directory);
        var searcher = new Lucene.Net.Search.IndexSearcher(reader);
        var hits = searcher.Search(new Lucene.Net.Search.TermQuery(new Term(IndexSchema.PathKey, IndexSchema.MakeKey(path))), 1);
        return hits.TotalHits == 0 ? null : searcher.Doc(hits.ScoreDocs[0].Doc).Get(IndexSchema.Content);
    }

    /// <summary>
    /// A file known by name only (textlen -2, no hash, no content): found by name and listed everywhere, and its content is read in a later
    /// pass. No hash on purpose, so the duplicate finder never pairs two of them by size alone.
    /// </summary>
    private static Document BuildPendingDocument(string relative, string key, string extension, long ticks, long size)
    {
        return new Document
        {
            new StringField(IndexSchema.PathKey, key, Field.Store.NO),
            new StoredField(IndexSchema.Path, relative),
            new TextField(IndexSchema.Name, Path.GetFileName(relative), Field.Store.YES),
            new StringField(IndexSchema.Extension, extension.ToLowerInvariant(), Field.Store.YES),
            new StoredField(IndexSchema.ModifiedTicks, ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new StoredField(IndexSchema.Size, size.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new StoredField(IndexSchema.TextLength, PendingTextLength.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new TextField(IndexSchema.Content, "", Field.Store.YES),
        };
    }

    private static Document BuildDocument(string relative, string key, string extension, long ticks, long size, string hash, string content)
    {
        return new Document
        {
            new StringField(IndexSchema.PathKey, key, Field.Store.NO),
            new StoredField(IndexSchema.Path, relative),
            new TextField(IndexSchema.Name, Path.GetFileName(relative), Field.Store.YES),
            new StringField(IndexSchema.Extension, extension.ToLowerInvariant(), Field.Store.YES),
            new StoredField(IndexSchema.ModifiedTicks, ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new StoredField(IndexSchema.Size, size.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new StoredField(IndexSchema.Hash, hash),
            new StoredField(IndexSchema.TextLength, content.Trim().Length.ToString(System.Globalization.CultureInfo.InvariantCulture)),

            // Stored so the highlighter can build snippets without re-extracting PDFs at query time.
            new TextField(IndexSchema.Content, content, Field.Store.YES),
        };
    }

    private static string ComputeHash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        using var sha = SHA256.Create();
        return Compat.ToHex(sha.ComputeHash(stream));
    }

    private sealed record ExistingDoc(long ModifiedTicks, long Size, string? Hash, Lazy<string?> LazyContent, long TextLength)
    {
        public string? Content => LazyContent.Value;
    }
}
