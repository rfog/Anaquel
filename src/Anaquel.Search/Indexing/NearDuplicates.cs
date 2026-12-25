using System.Text;
using Lucene.Net.Index;

namespace Anaquel.Search.Indexing;

/// <summary>An index to look through (the Inbox or a base).</summary>
public sealed class NearDuplicateSource
{
    public string Name { get; set; } = "";
    public string BaseRoot { get; set; } = "";
    public string IndexDirectory { get; set; } = "";
}

public sealed class NearDuplicateFile
{
    public string IndexName { get; set; } = "";
    public string BaseRoot { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public long Size { get; set; }
    public long ModifiedTicks { get; set; }
    public string Hash { get; set; } = "";

    /// <summary>Estimated share of the text this file has in common with the first of its group (1 = the same text).</summary>
    public double Similarity { get; set; }
}

public sealed class NearDuplicateGroup
{
    public List<NearDuplicateFile> Files { get; } = new();
}

/// <summary>
/// A small fingerprint of a text for finding near-duplicates without comparing every pair of documents: every pair of consecutive words is hashed and the
/// smallest hash of each of 128 buckets is kept (one-permutation MinHash), so the share of equal buckets estimates the share of word pairs two texts have in
/// common. Case, accents and punctuation do not matter; single letters are ignored (OCR noise). Same source for the Windows app and the Linux core.
/// </summary>
public static class TextFingerprint
{
    public const int Buckets = 128;

    /// <summary>Texts with fewer word pairs than this say too little to be compared (names, short notes).</summary>
    public const int MinShingles = 100;

    public sealed class Sketch
    {
        public ulong[] Mins { get; set; } = Empty();
        public int Shingles { get; set; }
    }

    static ulong[] Empty()
    {
        var mins = new ulong[Buckets];
        for (var i = 0; i < mins.Length; i++) mins[i] = ulong.MaxValue;
        return mins;
    }

    // Lower case and without accents for Latin text; computed once
    static readonly char[] Fold = BuildFold();

    static char[] BuildFold()
    {
        var table = new char[0x250];
        for (var i = 0; i < table.Length; i++)
        {
            var c = (char)i;
            if (i < 128) { table[i] = char.ToLowerInvariant(c); continue; }
            var decomposed = c.ToString().Normalize(NormalizationForm.FormD);
            table[i] = char.ToLowerInvariant(decomposed.Length > 0 ? decomposed[0] : c);
        }
        return table;
    }

    static ulong Mix(ulong x)
    {
        x += 0x9E3779B97F4A7C15UL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }

    public static Sketch Compute(string text)
    {
        var sketch = new Sketch();
        if (string.IsNullOrEmpty(text)) return sketch;

        var mins = sketch.Mins;
        ulong word = 14695981039346656037UL, previous = 0;
        var length = 0;
        var havePrevious = false;

        void EndWord()
        {
            if (length >= 2)
            {
                if (havePrevious)
                {
                    var h = Mix(previous * 0x9E3779B97F4A7C15UL + word);
                    var bucket = (int)(h >> 57); // top 7 bits: 0..127
                    if (h < mins[bucket]) mins[bucket] = h;
                    sketch.Shingles++;
                }
                previous = word;
                havePrevious = true;
            }
            word = 14695981039346656037UL;
            length = 0;
        }

        foreach (var original in text)
        {
            if (char.IsLetterOrDigit(original))
            {
                var c = original < Fold.Length ? Fold[original] : char.ToLowerInvariant(original);
                word = (word ^ c) * 1099511628211UL;
                length++;
            }
            else if (length > 0) EndWord();
        }
        if (length > 0) EndWord();
        return sketch;
    }

    /// <summary>Estimated share of word pairs the two texts have in common (0..1).</summary>
    public static double Similarity(Sketch a, Sketch b)
    {
        int seen = 0, equal = 0;
        for (var i = 0; i < Buckets; i++)
        {
            var x = a.Mins[i];
            var y = b.Mins[i];
            if (x == ulong.MaxValue && y == ulong.MaxValue) continue;
            seen++;
            if (x == y) equal++;
        }
        return seen == 0 ? 0 : (double)equal / seen;
    }
}

/// <summary>
/// Finds the documents of the indexes that are (nearly) the same text under another name or in another format: it reads the text each index stores, makes a
/// <see cref="TextFingerprint"/> of each (remembered in a cache file by size and date, so only new or changed documents are read again), and compares
/// only the pairs that share part of their fingerprint. Exact copies (same hash) are not reported here: the duplicates window already does.
/// </summary>
public static class NearDuplicateFinder
{
    const int CacheVersion = 1;
    const int MaxBucketSize = 300;

    sealed class Entry
    {
        public NearDuplicateFile File = new();
        public TextFingerprint.Sketch Sketch = new();
    }

    static readonly HashSet<string> MetaFields = new(StringComparer.Ordinal) { IndexSchema.Path, IndexSchema.Size, IndexSchema.Hash, IndexSchema.ModifiedTicks };
    static readonly HashSet<string> ContentOnly = new(StringComparer.Ordinal) { IndexSchema.Content };

    public static List<NearDuplicateGroup> Find(IReadOnlyList<NearDuplicateSource> sources, string cacheFile, double threshold, Action<int, int>? progress, CancellationToken ct)
    {
        var cache = LoadCache(cacheFile);
        var entries = new List<Entry>();
        var changed = false;
        try
        {
            var total = 0;
            foreach (var source in sources) total += CountDocs(source);
            var done = 0;
            progress?.Invoke(0, total);

            foreach (var source in sources)
            {
                if (!System.IO.Directory.Exists(source.IndexDirectory)) continue;
                using var directory = Lucene.Net.Store.FSDirectory.Open(source.IndexDirectory);
                if (!DirectoryReader.IndexExists(directory)) continue;
                using var reader = DirectoryReader.Open(directory);
                var live = MultiFields.GetLiveDocs(reader);

                for (var docId = 0; docId < reader.MaxDoc; docId++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (live is not null && !live.Get(docId)) continue;
                    if (++done % 200 == 0) progress?.Invoke(done, total);

                    var meta = reader.Document(docId, MetaFields);
                    var path = meta.Get(IndexSchema.Path);
                    var hash = meta.Get(IndexSchema.Hash);
                    if (path is null || hash is null) continue;
                    var size = long.TryParse(meta.Get(IndexSchema.Size), out var s) ? s : -1;
                    var ticks = long.TryParse(meta.Get(IndexSchema.ModifiedTicks), out var t) ? t : 0;
                    if (size <= 0) continue;

                    var key = (source.BaseRoot + "|" + path).ToUpperInvariant();
                    TextFingerprint.Sketch? sketch = null;
                    if (cache.TryGetValue(key, out var cached) && cached.Size == size && cached.Ticks == ticks) sketch = cached.Sketch;
                    else
                    {
                        var text = reader.Document(docId, ContentOnly).Get(IndexSchema.Content) ?? "";
                        sketch = TextFingerprint.Compute(text);
                        cache[key] = new Cached { Size = size, Ticks = ticks, Sketch = sketch };
                        changed = true;
                        if (done % 2000 == 0) { SaveCache(cacheFile, cache); changed = false; } // what was read survives a crash or a closed window
                    }
                    if (sketch.Shingles < TextFingerprint.MinShingles) continue;

                    entries.Add(new Entry
                    {
                        Sketch = sketch,
                        File = new NearDuplicateFile { IndexName = source.Name, BaseRoot = source.BaseRoot, RelativePath = path, Size = size, ModifiedTicks = ticks, Hash = hash },
                    });
                }
            }
            progress?.Invoke(total, total);
        }
        finally
        {
            if (changed) SaveCache(cacheFile, cache);
        }

        return Group(entries, threshold, ct);
    }

    static int CountDocs(NearDuplicateSource source)
    {
        try
        {
            if (!System.IO.Directory.Exists(source.IndexDirectory)) return 0;
            using var directory = Lucene.Net.Store.FSDirectory.Open(source.IndexDirectory);
            if (!DirectoryReader.IndexExists(directory)) return 0;
            using var reader = DirectoryReader.Open(directory);
            return reader.NumDocs;
        }
        catch (Exception) { return 0; }
    }

    static List<NearDuplicateGroup> Group(List<Entry> entries, double threshold, CancellationToken ct)
    {
        // Exact copies share one fingerprint: compare one of each, and put the copies back afterwards
        var representatives = new List<Entry>();
        var copies = new Dictionary<Entry, List<Entry>>();
        var byHash = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.File.Hash.Length > 0 && byHash.TryGetValue(entry.File.Hash, out var first))
            {
                if (!copies.TryGetValue(first, out var list)) copies[first] = list = new List<Entry>();
                list.Add(entry);
            }
            else
            {
                if (entry.File.Hash.Length > 0) byHash[entry.File.Hash] = entry;
                representatives.Add(entry);
            }
        }

        // Locality-sensitive hashing: documents that agree on a whole band of buckets become candidates. Fewer rows per band finds looser matches.
        var rows = threshold >= 0.6 ? 4 : 2;
        var bands = TextFingerprint.Buckets / rows;
        var bucketsByKey = new Dictionary<ulong, List<int>>();
        for (var i = 0; i < representatives.Count; i++)
        {
            var mins = representatives[i].Sketch.Mins;
            for (var band = 0; band < bands; band++)
            {
                ulong key = (ulong)band + 1;
                var complete = true;
                for (var r = 0; r < rows; r++)
                {
                    var value = mins[band * rows + r];
                    if (value == ulong.MaxValue) { complete = false; break; }
                    key = key * 0x100000001B3UL ^ value;
                }
                if (!complete) continue;
                if (!bucketsByKey.TryGetValue(key, out var list)) bucketsByKey[key] = list = new List<int>();
                list.Add(i);
            }
        }

        var parent = Enumerable.Range(0, representatives.Count).ToArray();
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }

        var tested = new HashSet<long>();
        foreach (var list in bucketsByKey.Values)
        {
            ct.ThrowIfCancellationRequested();
            if (list.Count < 2 || list.Count > MaxBucketSize) continue; // a huge bucket is boilerplate shared by everything, not a copy
            for (var a = 0; a < list.Count; a++)
                for (var b = a + 1; b < list.Count; b++)
                {
                    int i = list[a], j = list[b];
                    if (!tested.Add(((long)Math.Min(i, j) << 32) | (uint)Math.Max(i, j))) continue;
                    if (TextFingerprint.Similarity(representatives[i].Sketch, representatives[j].Sketch) >= threshold) parent[Find(i)] = Find(j);
                }
        }

        var groups = new List<NearDuplicateGroup>();
        foreach (var members in Enumerable.Range(0, representatives.Count).GroupBy(Find).Where(g => g.Count() > 1))
        {
            var ordered = members.OrderByDescending(i => representatives[i].File.Size).ToList();
            var reference = representatives[ordered[0]];
            var group = new NearDuplicateGroup();
            foreach (var index in ordered)
            {
                var entry = representatives[index];
                var similarity = TextFingerprint.Similarity(entry.Sketch, reference.Sketch);
                entry.File.Similarity = entry == reference ? 1 : similarity;
                group.Files.Add(entry.File);
                if (copies.TryGetValue(entry, out var same))
                    foreach (var copy in same) { copy.File.Similarity = entry.File.Similarity; group.Files.Add(copy.File); }
            }
            groups.Add(group);
        }
        return groups.OrderByDescending(g => g.Files.Count).ThenByDescending(g => g.Files[0].Size).ToList();
    }

    // ---- the fingerprint cache: one binary file, written by temporary file + rename ----

    sealed class Cached
    {
        public long Size { get; set; }
        public long Ticks { get; set; }
        public TextFingerprint.Sketch Sketch { get; set; } = new();
    }

    static Dictionary<string, Cached> LoadCache(string file)
    {
        var map = new Dictionary<string, Cached>(StringComparer.Ordinal);
        try
        {
            if (!System.IO.File.Exists(file)) return map;
            using var reader = new BinaryReader(System.IO.File.OpenRead(file), Encoding.UTF8);
            if (reader.ReadInt32() != CacheVersion) return map;
            var count = reader.ReadInt32();
            for (var i = 0; i < count; i++)
            {
                var key = reader.ReadString();
                var cached = new Cached { Size = reader.ReadInt64(), Ticks = reader.ReadInt64() };
                cached.Sketch.Shingles = reader.ReadInt32();
                for (var b = 0; b < TextFingerprint.Buckets; b++) cached.Sketch.Mins[b] = reader.ReadUInt64();
                map[key] = cached;
            }
        }
        catch (Exception ex) when (ex is IOException || ex is EndOfStreamException || ex is FormatException) { map.Clear(); } // unreadable: it is rebuilt
        return map;
    }

    static void SaveCache(string file, Dictionary<string, Cached> map)
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var writer = new BinaryWriter(System.IO.File.Create(temp), Encoding.UTF8))
            {
                writer.Write(CacheVersion);
                writer.Write(map.Count);
                foreach (var pair in map)
                {
                    writer.Write(pair.Key);
                    writer.Write(pair.Value.Size);
                    writer.Write(pair.Value.Ticks);
                    writer.Write(pair.Value.Sketch.Shingles);
                    foreach (var value in pair.Value.Sketch.Mins) writer.Write(value);
                }
            }
            if (System.IO.File.Exists(file)) System.IO.File.Replace(temp, file, null); else System.IO.File.Move(temp, file);
        }
        catch (Exception) { /* a cache that cannot be written only costs time next time */ }
    }
}
