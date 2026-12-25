using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search.Extraction;

namespace Anaquel
{
    /// <summary>One annotation with the PDF it belongs to.</summary>
    internal sealed class CatalogNote
    {
        public string Path { get; set; }
        public int Page { get; set; }
        public string Kind { get; set; }
        public string Quote { get; set; }
        public string Comment { get; set; }

        /// <summary>When the note was first found (UTC ticks); 0 for notes read before this was recorded, which count as already seen.</summary>
        public long Seen { get; set; }

        public string Document => System.IO.Path.GetFileName(Path);
        /// <summary>What the person sees and searches: the highlighted text and/or what was written.</summary>
        public string Text => Quote.Length > 0 && Comment.Length > 0 ? Quote + "  ›  " + Comment : Quote.Length > 0 ? Quote : Comment;
    }

    /// <summary>
    /// The annotations of many PDFs, read once and remembered: each PDF's notes are cached by (size, modification date) in the local data folder, so opening
    /// the view again only reads what is new or changed. Reading a PDF means parsing its pages, so a first pass over a big library takes a while: it reports
    /// as it goes and can be cancelled. Cloud placeholders are never read (that would download them).
    /// </summary>
    internal static class AnnotationCatalog
    {
        sealed class CacheEntry
        {
            public long Size { get; set; }
            public long Ticks { get; set; }
            public List<PdfNote> Notes { get; set; } = new List<PdfNote>();

            /// <summary>When each note (same order as <see cref="Notes"/>) was first found; absent in caches made before this existed.</summary>
            public List<long> Seen { get; set; }
        }

        static bool Same(PdfNote a, PdfNote b) => a.Page == b.Page && a.Kind == b.Kind && (a.Quote ?? "") == (b.Quote ?? "") && (a.Comment ?? "") == (b.Comment ?? "");

        /// <summary>The cache file: the version of the reader that made it, and the notes of each PDF.</summary>
        sealed class CacheFileModel
        {
            public int Version { get; set; }
            public Dictionary<string, CacheEntry> Entries { get; set; } = new Dictionary<string, CacheEntry>();
        }

        static readonly JsonSerializerOptions Json = new JsonSerializerOptions();
        static string CacheFile => System.IO.Path.Combine(Config.Dir, "annotations-cache.json");

        static Dictionary<string, CacheEntry> LoadCache()
        {
            try
            {
                if (File.Exists(CacheFile))
                {
                    var loaded = JsonSerializer.Deserialize<CacheFileModel>(File.ReadAllText(CacheFile), Json);
                    if (loaded != null && loaded.Version == PdfAnnotations.FormatVersion && loaded.Entries != null)
                        return new Dictionary<string, CacheEntry>(loaded.Entries, StringComparer.OrdinalIgnoreCase);
                    AppLog.Info("Anotaciones: la caché es de otra versión del lector (" + (loaded?.Version ?? 0) + " en vez de " + PdfAnnotations.FormatVersion + "), se rehace"); // also the first format, which had no version
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException) { AppLog.Warn("Anotaciones: caché ilegible, se rehace: " + ex.Message); }
            return new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
        }

        static void SaveCache(Dictionary<string, CacheEntry> cache)
        {
            try
            {
                Directory.CreateDirectory(Config.Dir);
                var temp = CacheFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(new CacheFileModel { Version = PdfAnnotations.FormatVersion, Entries = cache }, Json), new System.Text.UTF8Encoding(false));
                if (File.Exists(CacheFile)) File.Replace(temp, CacheFile, null); else File.Move(temp, CacheFile);
            }
            catch (Exception ex) { AppLog.Warn("Anotaciones: no se pudo guardar la caché: " + ex.Message); }
        }

        static bool IsPlaceholder(FileAttributes attributes) =>
            (attributes & FileAttributes.Offline) != 0 || ((int)attributes & 0x00400000) != 0 /* RECALL_ON_DATA_ACCESS */ || ((int)attributes & 0x00040000) != 0 /* RECALL_ON_OPEN */;

        static IEnumerable<FileInfo> Pdfs(IEnumerable<string> folders)
        {
            foreach (var folder in folders.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(folder, "*.pdf", SearchOption.AllDirectories); }
                catch (Exception) { continue; }
                foreach (var file in files)
                {
                    FileInfo info;
                    try { info = new FileInfo(file); }
                    catch (Exception) { continue; }
                    if (info.Name.StartsWith("~") || IsPlaceholder(info.Attributes)) continue;
                    yield return info;
                }
            }
        }

        /// <summary>
        /// Reads the annotations of every PDF under the folders. <paramref name="found"/> gets each PDF's notes as soon as they are known (also from the cache);
        /// <paramref name="progress"/> gets (done, total). Returns when all are read or the token is cancelled (what was read is kept in the cache).
        /// </summary>
        public static async Task ScanAsync(IEnumerable<string> folders, Action<IList<CatalogNote>> found, Action<int, int> progress, CancellationToken ct)
        {
            await Task.Run(() =>
            {
                var cache = LoadCache();
                var files = Pdfs(folders).ToList();
                var total = files.Count;
                var done = 0;
                var changed = false;
                var gate = new object();
                progress(0, total);

                try
                {
                    Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)), CancellationToken = ct }, info =>
                    {
                        List<PdfNote> notes;
                        List<long> seen;
                        CacheEntry entry;
                        lock (gate) cache.TryGetValue(info.FullName, out entry);
                        if (entry != null && entry.Size == info.Length && entry.Ticks == info.LastWriteTimeUtc.Ticks)
                        {
                            notes = entry.Notes;
                            seen = entry.Seen != null && entry.Seen.Count == notes.Count ? entry.Seen : notes.Select(_ => 0L).ToList(); // made before the date was kept: already seen
                        }
                        else
                        {
                            try { notes = PdfAnnotations.Read(info.FullName); }
                            catch (Exception ex) { AppLog.Info("Anotaciones: no se pudo leer «" + info.Name + "»: " + ex.Message); notes = new List<PdfNote>(); }

                            // A note that was already there keeps its date; only what appeared since gets today's (a PDF annotated again shows just the new notes)
                            var stamp = DateTime.UtcNow.Ticks;
                            seen = notes.Select(n =>
                            {
                                var index = entry == null ? -1 : entry.Notes.FindIndex(o => Same(o, n));
                                return index >= 0 && entry.Seen != null && index < entry.Seen.Count ? entry.Seen[index] : stamp;
                            }).ToList();
                            lock (gate) { cache[info.FullName] = new CacheEntry { Size = info.Length, Ticks = info.LastWriteTimeUtc.Ticks, Notes = notes, Seen = seen }; changed = true; }
                        }

                        if (notes.Count > 0)
                            found(notes.Select((n, i) => new CatalogNote { Path = info.FullName, Page = n.Page, Kind = n.Kind, Quote = n.Quote ?? "", Comment = n.Comment ?? "", Seen = seen[i] }).ToList());
                        int count;
                        lock (gate)
                        {
                            count = ++done;
                            // A first pass over a big library takes hours: what is read must survive a crash or a closed window
                            if (changed && count % 300 == 0) { SaveCache(cache); changed = false; }
                        }
                        if (count % 5 == 0 || count == total) progress(count, total);
                    });
                }
                catch (OperationCanceledException) { } // what was read is still kept below

                if (changed) lock (gate) SaveCache(cache);
            }).ConfigureAwait(false);
        }
    }
}
