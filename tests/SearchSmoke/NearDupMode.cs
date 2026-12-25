using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Indexing;

/// <summary>Near-duplicates: one long text, an exact copy, an edited copy (8 % of the words), a noisy copy (20 %, like another OCR), an unrelated text from the same vocabulary and a short note.</summary>
static class NearDupMode
{
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "anaquel-neardup");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);

        var random = new Random(42);
        var vocabulary = Enumerable.Range(0, 4000).Select(i => "palabra" + i.ToString("x")).ToArray();
        string Text(int words) => string.Join(" ", Enumerable.Range(0, words).Select(_ => vocabulary[random.Next(vocabulary.Length)]));

        var a = Text(3000).Split(' ');
        string Damage(double share, string suffix) => string.Join(" ", a.Select(w => random.NextDouble() < share ? w + suffix : w));

        File.WriteAllText(Path.Combine(root, "libro-a.txt"), string.Join(" ", a));
        File.WriteAllText(Path.Combine(root, "otro-nombre.txt"), string.Join(" ", a));
        File.WriteAllText(Path.Combine(root, "libro-a-editado.txt"), Damage(0.08, "ed"));
        File.WriteAllText(Path.Combine(root, "libro-a-ruidoso.txt"), Damage(0.20, "x"));
        File.WriteAllText(Path.Combine(root, "libro-b.txt"), Text(3000));
        File.WriteAllText(Path.Combine(root, "nota-corta.txt"), Text(40));

        var storage = Path.Combine(root, "_index");
        var def = new IndexDefinition { Name = "anaquel-neardup", BaseRoot = root };
        var dir = IndexLocator.GetIndexDirectory(storage, def);
        new FolderIndexer(ExtractorRegistry.CreateDefault()).UpdateAsync(def, root, dir, false, null, CancellationToken.None).GetAwaiter().GetResult();

        var sources = new[] { new NearDuplicateSource { Name = "anaquel-neardup", BaseRoot = root, IndexDirectory = dir } };
        var cache = Path.Combine(root, "_fp.bin");
        var failures = 0;
        void Check(string what, bool ok) { Console.WriteLine((ok ? "OK    " : "FALLO ") + what); if (!ok) failures++; }

        foreach (var threshold in new[] { 0.85, 0.65, 0.40 })
        {
            var started = DateTime.Now;
            var groups = NearDuplicateFinder.Find(sources, cache, threshold, null, CancellationToken.None);
            Console.WriteLine("umbral " + threshold + ": " + groups.Count + " grupo(s) en " + (DateTime.Now - started).TotalMilliseconds.ToString("0") + " ms");
            foreach (var g in groups) Console.WriteLine("   " + string.Join(", ", g.Files.Select(f => Path.GetFileName(f.RelativePath) + " " + (f.Similarity * 100).ToString("0") + "%")));

            var names = groups.SelectMany(g => g.Files).Select(f => Path.GetFileName(f.RelativePath)).ToList();
            Check("libro-b nunca en un grupo (" + threshold + ")", !names.Contains("libro-b.txt"));
            Check("la nota corta nunca (" + threshold + ")", !names.Contains("nota-corta.txt"));
            if (threshold <= 0.65) Check("el editado agrupa con el original (" + threshold + ")", groups.Any(g => g.Files.Any(f => f.RelativePath == "libro-a.txt") && g.Files.Any(f => f.RelativePath == "libro-a-editado.txt")));
            if (threshold <= 0.40) Check("el ruidoso agrupa con el original (" + threshold + ")", groups.Any(g => g.Files.Any(f => f.RelativePath == "libro-a.txt") && g.Files.Any(f => f.RelativePath == "libro-a-ruidoso.txt")));
            if (threshold >= 0.85) Check("el ruidoso NO agrupa con tolerancia estricta", !names.Contains("libro-a-ruidoso.txt"));
        }
        Check("la cache existe", File.Exists(cache));
        var again = DateTime.Now;
        NearDuplicateFinder.Find(sources, cache, 0.65, null, CancellationToken.None);
        Console.WriteLine("segunda pasada (con cache): " + (DateTime.Now - again).TotalMilliseconds.ToString("0") + " ms");
        Console.WriteLine(failures == 0 ? "TODO OK" : failures + " FALLO(S)");
        Environment.Exit(failures == 0 ? 0 : 1);
    }
}
