using Lucene.Net.Index;
using Lucene.Net.Search;
using LuceneDirectory = Lucene.Net.Store.Directory;

namespace Anaquel.Search.Indexing;

/// <summary>Reads back the text the indexer stored for a file, so a preview does not have to extract it again.</summary>
public static class IndexContentReader
{
    /// <returns>The stored text, or null when the file is not in the index or has changed since it was indexed.</returns>
    public static string? TryGetContent(string indexDirectory, string baseRoot, string fullPath)
    {
        var info = new FileInfo(fullPath);
        if (!info.Exists || !System.IO.Directory.Exists(indexDirectory))
        {
            return null;
        }

        var relative = Compat.RelativePath(baseRoot, fullPath).Replace((char)92, '/');
        using LuceneDirectory directory = Lucene.Net.Store.FSDirectory.Open(indexDirectory);
        if (!DirectoryReader.IndexExists(directory))
        {
            return null;
        }

        using var reader = DirectoryReader.Open(directory);
        var searcher = new IndexSearcher(reader);
        var hits = searcher.Search(new TermQuery(new Term(IndexSchema.PathKey, IndexSchema.MakeKey(relative))), 1);
        if (hits.TotalHits == 0)
        {
            return null;
        }

        var doc = searcher.Doc(hits.ScoreDocs[0].Doc);
        if (doc.Get(IndexSchema.TextLength) == FolderIndexer.PendingTextLength.ToString(System.Globalization.CultureInfo.InvariantCulture)) return null; // name only: the caller reads the file
        var sameSize = long.TryParse(doc.Get(IndexSchema.Size), out var size) && size == info.Length;
        var sameTime = long.TryParse(doc.Get(IndexSchema.ModifiedTicks), out var ticks) && ticks == info.LastWriteTimeUtc.Ticks;
        return sameSize && sameTime ? doc.Get(IndexSchema.Content) : null;
    }
}
