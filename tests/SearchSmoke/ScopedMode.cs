using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Indexing;

/// <summary>Partial passes (after a move or copy) add and remove only inside the folders they were given.</summary>
static class ScopedMode
{
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "anaquel-scoped");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(Path.Combine(root, "base", "Docs", "sub"));
        Directory.CreateDirectory(Path.Combine(root, "base", "Otros"));
        File.WriteAllText(Path.Combine(root, "base", "Docs", "a.txt"), "alfa alfa alfa");
        File.WriteAllText(Path.Combine(root, "base", "Docs", "sub", "b.txt"), "beta beta beta");
        File.WriteAllText(Path.Combine(root, "base", "Otros", "c.txt"), "gamma gamma gamma");

        var baseRoot = Path.Combine(root, "base");
        var def = new IndexDefinition { Name = "Base", BaseRoot = baseRoot };
        var dir = IndexLocator.GetIndexDirectory(Path.Combine(root, "idx"), def);
        var indexer = new FolderIndexer(ExtractorRegistry.CreateDefault());
        int Docs() => IndexMetadata.TryLoad(dir).DocumentCount;
        void Step(string label, IndexUpdateResult r) => Console.WriteLine(label + ": added " + r.Added + ", removed " + r.Removed + ", documents " + Docs());

        Step("full", indexer.UpdateAsync(def, baseRoot, dir, false, null, CancellationToken.None).GetAwaiter().GetResult());

        File.WriteAllText(Path.Combine(baseRoot, "Docs", "nuevo.txt"), "delta delta");
        Step("scoped Docs (file copied in), expect +1/-0, 4", indexer.UpdateAsync(def, baseRoot, dir, false, null, CancellationToken.None,
            new[] { new IndexScope("Docs", false) }).GetAwaiter().GetResult());

        File.Delete(Path.Combine(baseRoot, "Docs", "a.txt"));
        Step("scoped Docs (file moved out), expect +0/-1, 3", indexer.UpdateAsync(def, baseRoot, dir, false, null, CancellationToken.None,
            new[] { new IndexScope("Docs", false) }).GetAwaiter().GetResult());

        Directory.Delete(Path.Combine(baseRoot, "Docs", "sub"), true);
        Step("scoped Docs/sub recursive (folder moved out), expect +0/-1, 2", indexer.UpdateAsync(def, baseRoot, dir, false, null, CancellationToken.None,
            new[] { new IndexScope("Docs/sub", true) }).GetAwaiter().GetResult());

        var text = IndexContentReader.TryGetContent(dir, baseRoot, Path.Combine(baseRoot, "Otros", "c.txt"));
        Console.WriteLine("stored content of c.txt: [" + text + "] (expect gamma gamma gamma)");
        File.WriteAllText(Path.Combine(baseRoot, "Otros", "c.txt"), "cambiado");
        Console.WriteLine("after the file changed: " + (IndexContentReader.TryGetContent(dir, baseRoot, Path.Combine(baseRoot, "Otros", "c.txt")) ?? "null") + " (expect null)");
        Console.WriteLine("not indexed: " + (IndexContentReader.TryGetContent(dir, baseRoot, Path.Combine(baseRoot, "Docs", "nuevo2.txt")) ?? "null"));

        Step("scoped root non-recursive, expect +0/-0, 2", indexer.UpdateAsync(def, baseRoot, dir, false, null, CancellationToken.None,
            new[] { new IndexScope("", false) }).GetAwaiter().GetResult());

        // An index written before the rename has the old sidecar name: it is still found, and renamed when saved
        File.Move(Path.Combine(dir, IndexSchema.MetaFileName), Path.Combine(dir, IndexSchema.LegacyMetaFileName));
        var legacyMeta = IndexMetadata.TryLoad(dir);
        Console.WriteLine("legacy sidecar read: " + (legacyMeta != null ? legacyMeta.DocumentCount + " docs" : "NOT FOUND"));
        legacyMeta.Save(dir);
        Console.WriteLine("after save: new=" + File.Exists(Path.Combine(dir, IndexSchema.MetaFileName)) + " legacy=" + File.Exists(Path.Combine(dir, IndexSchema.LegacyMetaFileName)));
    }
}
