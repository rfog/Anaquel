using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Indexing;
using Anaquel.Search.Searching;

namespace Anaquel.Core.Cli
{
    // Join and reorder PDFs, their annotations, similar documents and near-duplicates: the same shared code as the Windows app, as commands with --json for the shell
    internal static partial class Commands
    {
        /// <summary>«pdf-merge A.pdf B.pdf… [--out SALIDA]»: one new PDF with them in the order given; without --out it goes to the Inbox as «A (unido).pdf».</summary>
        public static int PdfMerge(Env env, Options o)
        {
            if (o.Words.Count < 2) return PdfPagesResult(o, false, "Uso: pdf-merge A.pdf B.pdf… [--out SALIDA.pdf]");
            var paths = o.Words.Select(Path.GetFullPath).ToList();
            try
            {
                string output;
                if (o.Has("out")) output = Path.GetFullPath(o.Get("out"));
                else { Directory.CreateDirectory(env.InboxPath); output = UniquePath(env.InboxPath, FileNames.Sanitize(Path.GetFileNameWithoutExtension(paths[0])) + " (unido)", ".pdf"); }
                var total = PdfPages.Merge(paths, output);
                foreach (var source in paths) Relate(env, output, source, "unido");
                if (!o.Has("json") && output.StartsWith(env.InboxPath)) Console.WriteLine("Guardado en el Inbox: " + output);
                return PdfPagesResult(o, true, paths.Count + " PDF unidos en " + output + " (" + total + " páginas).", output, total);
            }
            catch (PdfPagesException ex) { return PdfPagesResult(o, false, ex.Message, problem: ex.Problem); }
        }

        /// <summary>«pdf-arrange FICHERO --order 3,1,2 [--out SALIDA]»: the pages in exactly that order (leaving some out drops them); the original is untouched; the new one goes to the Inbox as «Nombre (reordenado).pdf».</summary>
        public static int PdfArrange(Env env, Options o)
        {
            if (o.Words.Count == 0 || !o.Has("order")) return PdfPagesResult(o, false, "Uso: pdf-arrange FICHERO --order 3,1,2 [--out SALIDA.pdf]");
            var path = Path.GetFullPath(o.Words[0]);
            try
            {
                var info = PdfPages.Inspect(path, o.Get("password"));
                var order = o.Get("order").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
                string output;
                if (o.Has("out")) output = Path.GetFullPath(o.Get("out"));
                else { Directory.CreateDirectory(env.InboxPath); output = UniquePath(env.InboxPath, FileNames.Sanitize(Path.GetFileNameWithoutExtension(path)) + " (reordenado)", ".pdf"); }
                var written = PdfPages.Arrange(path, order, output, o.Get("password"));
                Relate(env, output, path, "reordenado");
                if (!o.Has("json") && output.StartsWith(env.InboxPath)) Console.WriteLine("Guardado en el Inbox: " + output);
                return PdfPagesResult(o, true, written + " página(s) de " + info.PageCount + " en " + output + ".", output, written);
            }
            catch (PdfPagesException ex) { return PdfPagesResult(o, false, ex.Message, problem: ex.Problem); }
            catch (FormatException) { return PdfPagesResult(o, false, "--order son números de página separados por comas (3,1,2)."); }
        }

        /// <summary>
        /// «pdf-notes FICHERO»: the annotations of a PDF (highlights with their text, notes, free text). With --json a list; with --markdown [--inbox] the Markdown
        /// (saved as «Nombre - notas.md»); with --pages [--inbox] a PDF with only the annotated pages («Nombre - notas.pdf»).
        /// </summary>
        public static int PdfNotes(Env env, Options o)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Uso: pdf-notes FICHERO [--json] [--markdown [--inbox]] [--extract-pages]"); return 2; }
            var path = Path.GetFullPath(o.Words[0]);
            if (!File.Exists(path)) { Console.Error.WriteLine("No existe " + path); return 2; }
            try
            {
                var name = Path.GetFileName(path);
                if (o.Has("extract-pages"))
                {
                    var pages = PdfAnnotations.PagesWithAnnotations(path);
                    if (pages.Count == 0) { Console.Error.WriteLine(name + " no tiene anotaciones."); return 1; }
                    Directory.CreateDirectory(env.InboxPath);
                    var output = o.Has("out") ? Path.GetFullPath(o.Get("out")) : UniquePath(env.InboxPath, FileNames.Sanitize(Path.GetFileNameWithoutExtension(path)) + " - notas", ".pdf");
                    var written = PdfPages.Extract(path, pages, output, o.Get("password"));
                    Relate(env, output, path, "notas");
                    Console.WriteLine("Guardado en el Inbox: " + output + "  (" + written + " página(s) con anotaciones)");
                    return 0;
                }
                var notes = PdfAnnotations.Read(path);
                if (o.Has("markdown"))
                {
                    var markdown = PdfAnnotations.ToMarkdown(name, notes);
                    if (!o.Has("inbox")) { Console.Write(markdown); return 0; }
                    Directory.CreateDirectory(env.InboxPath);
                    var target = UniquePath(env.InboxPath, FileNames.Sanitize(Path.GetFileNameWithoutExtension(path)) + " - notas", ".md");
                    File.WriteAllText(target, markdown, new System.Text.UTF8Encoding(false));
                    Relate(env, target, path, "notas");
                    Console.WriteLine("Guardado en el Inbox: " + target + "  (" + notes.Count + " anotación(es))");
                    return 0;
                }
                if (o.Has("json")) return PrintJson(new { ok = true, notes = notes.Select(n => new { page = n.Page, kind = n.Kind, quote = n.Quote, comment = n.Comment }).ToArray() });
                foreach (var n in notes) Console.WriteLine("p. " + n.Page + "  " + n.Kind + (n.Quote.Length > 0 ? "  «" + n.Quote + "»" : "") + (n.Comment.Length > 0 ? "  — " + n.Comment : ""));
                if (notes.Count == 0) Console.WriteLine("Sin anotaciones.");
                return 0;
            }
            catch (PdfPagesException ex) { Console.Error.WriteLine(ex.Message); return 2; }
        }

        /// <summary>«similar FICHERO [--max 8] [--json]»: the documents of the indexes most like this one (by its text and its name).</summary>
        public static async Task<int> SimilarAsync(Env env, Options o, CancellationToken ct)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Uso: similar FICHERO [--max 8] [--base NOMBRE] [--json]"); return 2; }
            var path = Path.GetFullPath(o.Words[0]);
            if (!File.Exists(path)) { Console.Error.WriteLine("No existe " + path); return 2; }
            var targets = Selected(env, o, onlyWithIndex: true).Select(d => new SearchTarget(d.Name, env.DirectoryFor(d), d.BaseRoot)).ToList();
            if (targets.Count == 0) { Console.Error.WriteLine("No hay índices donde buscar."); return 2; }

            string text = "";
            try { var registry = LinuxExtractors.Create(); if (registry.TryGet(Path.GetExtension(path), out var extractor)) text = extractor.ExtractFile(path) ?? ""; }
            catch (Exception) { }
            var found = await new SimilarityService().FindAsync(targets, text, Path.GetFileName(path), new HashSet<string>(StringComparer.OrdinalIgnoreCase) { path }, o.GetInt("max", 8), ct);
            if (o.Has("json")) return PrintJson(new { ok = true, documents = found.Select(d => new { path = d.Path, score = d.Score }).ToArray() });
            foreach (var d in found) Console.WriteLine(d.Score.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture).PadLeft(6) + "  " + d.Path);
            if (found.Count == 0) Console.WriteLine("No hay documentos parecidos.");
            return 0;
        }

        /// <summary>«near-duplicates [--threshold 0.65] [--base NOMBRE…] [--json]»: documents whose text is almost the same (not the same bytes: another scan, another format), grouped.</summary>
        public static int NearDuplicates(Env env, Options o, CancellationToken ct)
        {
            var threshold = double.TryParse(o.Get("threshold"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : 0.65;
            var sources = Selected(env, o, onlyWithIndex: true).Select(d => new NearDuplicateSource { Name = d.Name, BaseRoot = d.BaseRoot, IndexDirectory = env.DirectoryFor(d) }).ToList();
            if (sources.Count == 0) { Console.Error.WriteLine("No hay índices donde buscar."); return 2; }
            Directory.CreateDirectory(env.DataDir);
            var groups = NearDuplicateFinder.Find(sources, Path.Combine(env.DataDir, "near-duplicates.cache"), threshold, null, ct);
            var shown = groups.Select(g => g.Files.Where(f => File.Exists(Path.Combine(f.BaseRoot, f.RelativePath))).ToList()).Where(files => files.Count > 1).ToList();
            if (o.Has("json"))
                return PrintJson(new { ok = true, threshold, groups = shown.Select(files => files.Select(f => new { index = f.IndexName, relative = f.RelativePath, path = Path.Combine(f.BaseRoot, f.RelativePath), size = f.Size, similarity = f.Similarity }).ToArray()).ToArray() });
            foreach (var files in shown)
            {
                Console.WriteLine();
                foreach (var f in files) Console.WriteLine("  " + (f.Similarity * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture).PadLeft(3) + " %  [" + f.IndexName + "] " + f.RelativePath);
            }
            Console.WriteLine("\n" + shown.Count + " grupo(s) con un parecido de " + (threshold * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " % o más.");
            return 0;
        }
    }
}
