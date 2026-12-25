using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Indexing;
using Anaquel.Search.Searching;

static class Program
{
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--similar") { SimilarMode.Run(); return; }
        if (args.Length == 1 && args[0] == "--scoped") { ScopedMode.Run(); return; }
        if (args.Length == 1 && args[0] == "--neardup") { NearDupMode.Run(); return; }
        if (args.Length == 1 && args[0] == "--selection") { SelectionMode.Run(); return; }

        if (args.Length == 2 && args[0] == "--pdf")
        {
            var extractor = new PdfTextExtractor();
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine(extractor.ExtractFile(args[1]));
            return;
        }

        if (args.Length == 0) { Console.WriteLine("Usage: SearchSmoke <folder> [query] | --similar | --scoped | --neardup | --selection | --pdf <file>"); return; }
        var baseRoot = args[0];
        var query = args.Length > 1 ? args[1] : "de";
        var storage = Path.Combine(Path.GetTempPath(), "anaquel-smoke-index");
        if (Directory.Exists(storage)) Directory.Delete(storage, true);

        var def = new IndexDefinition { Name = "Prueba", BaseRoot = baseRoot };
        var dir = IndexLocator.GetIndexDirectory(storage, def);
        var indexer = new FolderIndexer(ExtractorRegistry.CreateDefault());
        var sw = Stopwatch.StartNew();
        var result = indexer.UpdateAsync(def, baseRoot, dir, false, null, CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine("1st pass: " + result);
        foreach (var f in result.Failures.Take(5)) Console.WriteLine("  fail: " + f);

        result = indexer.UpdateAsync(def, baseRoot, dir, false, null, CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine("2nd pass (incremental): " + result);

        var meta = IndexMetadata.TryLoad(dir);
        Console.WriteLine("metadata docs=" + meta?.DocumentCount + " updated=" + meta?.LastUpdatedUtc);

        var search = new SearchService();
        var found = search.SearchAsync(new[] { new SearchTarget(def.Name, dir, baseRoot) }, query, 5).GetAwaiter().GetResult();
        Console.WriteLine("query '" + query + "': total=" + found.TotalHits + " terms=" + string.Join(",", found.HighlightTerms));
        foreach (var h in found.Hits)
        {
            Console.WriteLine(" - " + h.RelativePath + " [" + h.Extension + "] " + h.Score.ToString("0.00"));
            Console.WriteLine("     " + h.Snippet.Replace(SearchHit.HighlightStart, '[').Replace(SearchHit.HighlightEnd, ']').Substring(0, Math.Min(140, h.Snippet.Length)));
        }

        var matches = TermMatcher.FindAll("La canci\u00f3n del A\u00f1o, cancion y CANCI\u00d3N; cafe\u0301 caf\u00e9", new[] { "cancion", "cafe" });
        Console.WriteLine("TermMatcher: " + string.Join(" ", matches.Select(m => m.Offset + "+" + m.Length)));
        Console.WriteLine("total time " + sw.Elapsed);
    }
}
