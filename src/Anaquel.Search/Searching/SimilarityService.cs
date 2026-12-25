using Anaquel.Search.Indexing;
using Lucene.Net.Index;
using Lucene.Net.Queries.Mlt;
using Lucene.Net.Search;

namespace Anaquel.Search.Searching;

/// <summary>A document like the one being looked at.</summary>
public sealed class SimilarDocument
{
    public string Path { get; set; } = "";
    public float Score { get; set; }
}

/// <summary>A folder that holds documents like the one being filed, with the evidence for it.</summary>
public sealed class FolderSuggestion
{
    public string Folder { get; set; } = "";

    /// <summary>Sum of the similarity scores of the documents found there; only meaningful to rank suggestions against each other.</summary>
    public double Score { get; set; }

    public int Count { get; set; }

    /// <summary>File names of the most similar documents in the folder, best first.</summary>
    public List<string> Examples { get; } = new();
}

/// <summary>
/// "Where do documents like this one live?": the text of a document becomes a query made of its most characteristic terms
/// (Lucene's MoreLikeThis: frequent in this text, rare in the corpus) run against the indexes, and the similar documents that
/// come back vote for the folders they sit in.
/// </summary>
public sealed class SimilarityService
{
    // Past this much text the extra terms add nothing to the query, only time
    const int MaxTextChars = 60_000;
    const int HitsConsidered = 50;

    // Words that carry no topic in Spanish or English; without them every document looks a little like every other
    static readonly HashSet<string> StopWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "de", "la", "el", "en", "y", "a", "los", "las", "del", "se", "que", "por", "un", "una", "con", "para", "es", "al", "lo", "como",
        "mas", "o", "pero", "sus", "le", "ya", "este", "esta", "esto", "si", "entre", "cuando", "muy", "sin", "sobre", "tambien", "me", "hasta",
        "hay", "donde", "quien", "desde", "todo", "nos", "durante", "todos", "uno", "les", "ni", "contra", "otros", "ese", "eso", "ante",
        "ellos", "e", "esto", "mi", "antes", "algunos", "unos", "otro", "otras", "otra", "tanto", "esa", "estos", "mucho", "quienes", "nada",
        "muchos", "cual", "poco", "ella", "estar", "estas", "algunas", "algo", "nosotros", "son", "ser", "fue", "han", "era", "sea", "tiene",
        "the", "of", "and", "to", "in", "is", "that", "it", "for", "was", "on", "are", "as", "with", "his", "they", "at", "be", "this", "from",
        "or", "had", "by", "not", "but", "what", "all", "were", "we", "when", "your", "can", "said", "there", "use", "an", "each", "which",
    };

    public Task<IReadOnlyList<FolderSuggestion>> SuggestAsync(
        IReadOnlyList<SearchTarget> targets,
        string text,
        string fileName,
        ISet<string> excludeFiles,
        ISet<string> excludeFolders,
        int maxFolders,
        CancellationToken ct = default) =>
        Task.Run(() => Suggest(targets, text, fileName, excludeFiles, excludeFolders, maxFolders), ct);

    static IReadOnlyList<FolderSuggestion> Suggest(
        IReadOnlyList<SearchTarget> targets, string text, string fileName, ISet<string> excludeFiles, ISet<string> excludeFolders, int maxFolders)
    {
        var folders = new Dictionary<string, FolderSuggestion>(StringComparer.OrdinalIgnoreCase);
        ForEachSimilar(targets, text, fileName, HitsConsidered, (full, score) =>
        {
            // The index can be older than the disk: only files that are still there can say anything about a folder
            if (excludeFiles.Contains(full) || !File.Exists(full)) return;
            var folder = Path.GetDirectoryName(full);
            if (folder == null || excludeFolders.Contains(folder)) return;

            if (!folders.TryGetValue(folder, out var suggestion)) folders[folder] = suggestion = new FolderSuggestion { Folder = folder };
            suggestion.Score += score;
            suggestion.Count++;
            if (suggestion.Examples.Count < 3) suggestion.Examples.Add(Path.GetFileName(full));
        });

        var ranked = folders.Values.OrderByDescending(s => s.Score).ToList();
        if (ranked.Count == 0) return ranked;

        // A folder with a tenth of the best one's evidence is noise (a stray shared word), not a second candidate
        var floor = ranked[0].Score * 0.1;
        return ranked.Where(s => s.Score >= floor).Take(maxFolders).ToList();
    }

    /// <summary>The documents most like this text, best first (files that are gone from disk and the excluded ones left out).</summary>
    public Task<IReadOnlyList<SimilarDocument>> FindAsync(
        IReadOnlyList<SearchTarget> targets, string text, string fileName, ISet<string> excludeFiles, int max, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<SimilarDocument>>(() =>
        {
            var found = new List<SimilarDocument>();
            ForEachSimilar(targets, text, fileName, max + excludeFiles.Count + 20, (full, score) =>
            {
                if (excludeFiles.Contains(full) || !File.Exists(full) || found.Any(d => string.Equals(d.Path, full, StringComparison.OrdinalIgnoreCase))) return;
                found.Add(new SimilarDocument { Path = full, Score = score });
            });
            return found.Take(max).ToList();
        }, ct);

    static void ForEachSimilar(IReadOnlyList<SearchTarget> targets, string text, string fileName, int hits, Action<string, float> each)
    {
        // The file name is part of what characterises a document ("factura-luz-marzo"), and the only part when it has no text layer
        var title = Path.GetFileNameWithoutExtension(fileName ?? "").Replace('_', ' ').Replace('-', ' ').Replace('.', ' ');
        var all = title + "\n" + (text ?? "");
        if (all.Length > MaxTextChars) all = all.Substring(0, MaxTextChars);
        if (all.Trim().Length < 3) return;

        var opened = new List<(SearchTarget Target, DirectoryReader Reader, Lucene.Net.Store.Directory Directory)>();
        try
        {
            foreach (var target in targets)
            {
                var directory = Lucene.Net.Store.FSDirectory.Open(target.IndexDirectory);
                if (!DirectoryReader.IndexExists(directory)) { directory.Dispose(); continue; }
                opened.Add((target, DirectoryReader.Open(directory), directory));
            }
            if (opened.Count == 0) return;

            // One MultiReader so term rarity (idf) is measured over the whole corpus, not per index
            using var multi = new MultiReader(opened.Select(o => (IndexReader)o.Reader).ToArray(), false);
            using var analyzer = IndexSchema.CreateAnalyzer();
            var searcher = new IndexSearcher(multi);

            var mlt = new MoreLikeThis(multi)
            {
                Analyzer = analyzer,
                FieldNames = new[] { IndexSchema.Content },
                MinTermFreq = all.Length < 2_000 ? 1 : 2, // short texts repeat nothing; do not discard all their terms
                MinDocFreq = 1,
                MinWordLen = 3,
                MaxQueryTerms = 30,
                MaxNumTokensParsed = 20_000,
                StopWords = StopWords,

                // A term present in most documents says nothing about which folder this one belongs to
                MaxDocFreq = Math.Max(2, (int)(multi.NumDocs * 0.4)),
            };

            var query = mlt.Like(new StringReader(all), IndexSchema.Content);
            var top = searcher.Search(query, hits);

            // Doc ids in a MultiReader are the sub-readers' ids offset by the preceding sub-readers' MaxDoc
            var bases = new int[opened.Count];
            for (var i = 1; i < opened.Count; i++) bases[i] = bases[i - 1] + opened[i - 1].Reader.MaxDoc;

            foreach (var hit in top.ScoreDocs)
            {
                var owner = Array.FindLastIndex(bases, b => b <= hit.Doc);
                var relative = searcher.Doc(hit.Doc).Get(IndexSchema.Path) ?? "";
                each(Path.GetFullPath(Path.Combine(opened[owner].Target.ResolvedBaseRoot, relative.Replace('/', Path.DirectorySeparatorChar))), hit.Score);
            }
        }
        finally
        {
            foreach (var (_, reader, directory) in opened) { reader.Dispose(); directory.Dispose(); }
        }
    }
}
