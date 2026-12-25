using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Indexing;
using Anaquel.Search.Searching;

/// <summary>Search restricted to chosen files and folders: single files, a folder, both, a very long selection, and the plain search as the control.</summary>
static class SelectionMode
{
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "anaquel-selection");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        var files = new Dictionary<string, string>
        {
            [@"X\f1.txt"] = "alfa beta uno", [@"X\f2.txt"] = "alfa gamma dos", [@"X\S\s1.txt"] = "alfa delta tres", [@"Y\y1.txt"] = "alfa omega cuatro", [@"Y\y2.txt"] = "sin la palabra",
        };
        foreach (var kv in files) { var p = Path.Combine(root, kv.Key); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, kv.Value); }

        var def = new IndexDefinition { Name = "anaquel-selection", BaseRoot = root };
        var dir = IndexLocator.GetIndexDirectory(Path.Combine(root, "_index"), def);
        new FolderIndexer(ExtractorRegistry.CreateDefault()).UpdateAsync(def, root, dir, false, null, CancellationToken.None).GetAwaiter().GetResult();
        var targets = new[] { new SearchTarget("anaquel-selection", dir, root) };
        var service = new SearchService();
        var failures = 0;

        string Names(IReadOnlyList<string> onlyFiles, IReadOnlyList<string> onlyFolders)
        {
            var r = service.SearchAsync(targets, "alfa", 200, CancellationToken.None, null, onlyFiles, onlyFolders).GetAwaiter().GetResult();
            return string.Join(",", r.Hits.Select(h => Path.GetFileName(h.RelativePath)).OrderBy(n => n));
        }
        void Check(string what, string actual, string expected)
        {
            var ok = actual == expected;
            Console.WriteLine((ok ? "OK    " : "FALLO ") + what + " -> [" + actual + "]" + (ok ? "" : "  esperado [" + expected + "]"));
            if (!ok) failures++;
        }

        Check("sin restriccion (control)", Names(null, null), "f1.txt,f2.txt,s1.txt,y1.txt");
        Check("un fichero", Names(new[] { "X/f1.txt" }, null), "f1.txt");
        Check("dos ficheros", Names(new[] { "X/f1.txt", "X/f2.txt" }, null), "f1.txt,f2.txt");
        Check("una carpeta (con su subcarpeta)", Names(null, new[] { "X" }), "f1.txt,f2.txt,s1.txt");
        Check("solo la subcarpeta", Names(null, new[] { "X/S" }), "s1.txt");
        Check("fichero y carpeta mezclados", Names(new[] { "X/f2.txt" }, new[] { "Y" }), "f2.txt,y1.txt");
        Check("mayusculas y barra invertida no importan", Names(new[] { @"x\F1.TXT" }, null), "f1.txt");
        Check("un fichero que no esta indexado", Names(new[] { "X/no-existe.txt" }, null), "");
        Check("1500 elementos (sin limite de clausulas)", Names(Enumerable.Range(0, 1500).Select(i => "Z/f" + i + ".txt").Concat(new[] { "X/f1.txt" }).ToList(), null), "f1.txt");
        Console.WriteLine(failures == 0 ? "TODO OK" : failures + " FALLO(S)");
        Environment.Exit(failures == 0 ? 0 : 1);
    }
}
