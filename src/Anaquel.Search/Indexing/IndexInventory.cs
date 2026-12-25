using Lucene.Net.Index;
using LuceneDirectory = Lucene.Net.Store.Directory;

namespace Anaquel.Search.Indexing;

public sealed record IndexedFileInfo(string RelativePath, long Size, string Hash, long ModifiedTicks);

/// <summary>What an index knows about every file it holds (path, size, content hash, date), read without touching the files.</summary>
public static class IndexInventory
{
    private static readonly HashSet<string> Fields = new(StringComparer.Ordinal)
    {
        IndexSchema.Path, IndexSchema.Size, IndexSchema.Hash, IndexSchema.ModifiedTicks,
    };

    private static readonly HashSet<string> PathOnly = new(StringComparer.Ordinal) { IndexSchema.Path };

    /// <summary>Only the relative paths (with "/") of every file in an index: what a file-name search needs, much lighter than <see cref="Read"/>.</summary>
    public static List<string> ReadPaths(string indexDirectory)
    {
        var paths = new List<string>();
        if (!System.IO.Directory.Exists(indexDirectory)) return paths;

        using LuceneDirectory directory = Lucene.Net.Store.FSDirectory.Open(indexDirectory);
        if (!DirectoryReader.IndexExists(directory)) return paths;

        using var reader = DirectoryReader.Open(directory);
        var liveDocs = MultiFields.GetLiveDocs(reader);
        for (var docId = 0; docId < reader.MaxDoc; docId++)
        {
            if (liveDocs is not null && !liveDocs.Get(docId)) continue;
            var path = reader.Document(docId, PathOnly).Get(IndexSchema.Path);
            if (path is not null) paths.Add(path);
        }
        return paths;
    }

    public static List<IndexedFileInfo> Read(string indexDirectory)
    {
        var files = new List<IndexedFileInfo>();
        if (!System.IO.Directory.Exists(indexDirectory))
        {
            return files;
        }

        using LuceneDirectory directory = Lucene.Net.Store.FSDirectory.Open(indexDirectory);
        if (!DirectoryReader.IndexExists(directory))
        {
            return files;
        }

        using var reader = DirectoryReader.Open(directory);
        var liveDocs = MultiFields.GetLiveDocs(reader);
        for (var docId = 0; docId < reader.MaxDoc; docId++)
        {
            if (liveDocs is not null && !liveDocs.Get(docId))
            {
                continue;
            }

            var doc = reader.Document(docId, Fields);
            var path = doc.Get(IndexSchema.Path);
            var hash = doc.Get(IndexSchema.Hash);
            if (path is null || hash is null)
            {
                continue;
            }

            files.Add(new IndexedFileInfo(
                path,
                long.TryParse(doc.Get(IndexSchema.Size), out var size) ? size : -1,
                hash,
                long.TryParse(doc.Get(IndexSchema.ModifiedTicks), out var ticks) ? ticks : 0));
        }

        return files;
    }
}
