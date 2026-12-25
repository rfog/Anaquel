using System;
using System.IO;
using System.Linq;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

/// <summary>
/// Builds a PDF of four pages with annotations on some (a highlight with a comment over known words, a sticky note, free text and a hand drawing)
/// and checks what PdfAnnotations reads back, the Markdown it writes, which pages it picks, and that the extracted PDF keeps the annotations
/// (read back with PdfPig, a different library).
/// </summary>
static class Program
{
    static int _failures, _checks;

    static void Check(bool ok, string what)
    {
        _checks++;
        if (!ok) { _failures++; Console.WriteLine("  FALLA: " + what); }
    }

    const double PageHeight = 842;

    static PdfDictionary Annotation(PdfDocument doc, string subtype, double x1, double y1, double x2, double y2, string contents)
    {
        var a = new PdfDictionary(doc);
        a.Elements.SetName("/Type", "/Annot");
        a.Elements.SetName("/Subtype", subtype);
        a.Elements.SetRectangle("/Rect", new PdfRectangle(new XPoint(x1, y1), new XPoint(x2, y2)));
        if (contents != null) a.Elements.SetString("/Contents", contents);
        doc.Internals.AddObject(a);
        return a;
    }

    static PdfArray Numbers(PdfDocument doc, params double[] values)
    {
        var array = new PdfArray(doc);
        foreach (var v in values) array.Elements.Add(new PdfReal(v));
        return array;
    }

    static void Attach(PdfDocument doc, PdfPage page, params PdfDictionary[] annotations)
    {
        var array = new PdfArray(doc);
        foreach (var a in annotations) array.Elements.Add(a.Reference);
        page.Elements["/Annots"] = array;
    }

    /// <summary>The core build of PDFsharp has no GDI to find fonts: this finds a TrueType Arial (or a stand-in) on Windows, macOS or Linux to draw the test text.</summary>
    sealed class TestFontResolver : IFontResolver
    {
        static readonly string[] Candidates =
        {
            @"C:\Windows\Fonts\arial.ttf", "/System/Library/Fonts/Supplemental/Arial.ttf", "/Library/Fonts/Arial.ttf", "/usr/share/fonts/truetype/msttcorefonts/Arial.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
        };
        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) => new FontResolverInfo("test-font");
        public byte[] GetFont(string faceName) => File.ReadAllBytes(Candidates.First(File.Exists));
    }

    static string Build(string path)
    {
        if (GlobalFontSettings.FontResolver == null) GlobalFontSettings.FontResolver = new TestFontResolver();
        var doc = new PdfDocument();
        var font = new XFont("Arial", 14);
        for (var i = 1; i <= 4; i++)
        {
            var page = doc.AddPage();
            page.Size = PdfSharp.PageSize.A4;
            using (var gfx = XGraphics.FromPdfPage(page))
            {
                gfx.DrawString("Pagina " + i + " alfa beta gamma delta", font, XBrushes.Black, new XPoint(72, 100));
                gfx.DrawString("segunda linea epsilon zeta eta", font, XBrushes.Black, new XPoint(72, 130));
            }
        }

        // Page 1: highlight over the first line (a comment too) plus a link, which must be ignored
        var highlight = Annotation(doc, "/Highlight", 60, PageHeight - 112, 520, PageHeight - 88, "importante");
        highlight.Elements["/QuadPoints"] = Numbers(doc, 60, PageHeight - 88, 520, PageHeight - 88, 60, PageHeight - 112, 520, PageHeight - 112);
        var link = Annotation(doc, "/Link", 60, 60, 200, 80, null);
        Attach(doc, doc.Pages[0], highlight, link);

        // Page 3: sticky note, free text and a hand drawing
        var note = Annotation(doc, "/Text", 300, 300, 320, 320, "revisar esta cifra");
        var free = Annotation(doc, "/FreeText", 100, 400, 300, 430, "texto libre escrito encima");
        var ink = Annotation(doc, "/Ink", 100, 500, 300, 560, null);
        ink.Elements["/InkList"] = new PdfArray(doc);
        Attach(doc, doc.Pages[2], note, free, ink);

        doc.Save(path);
        return path;
    }

    static int Main(string[] args)
    {
        if (args.Length > 1 && args[1] == "arrange-all") // every sequence of 1-4 pages: which orders make Arrange fail?
        {
            var bad = 0;
            for (var len = 1; len <= 4; len++)
                for (var code = 0; code < Math.Pow(4, len); code++)
                {
                    var order = new System.Collections.Generic.List<int>();
                    int c = code; for (var k = 0; k < len; k++, c /= 4) order.Add(c % 4 + 1);
                    var outFile = Path.Combine(Path.GetTempPath(), "arrange-all.pdf");
                    File.Delete(outFile);
                    try { Anaquel.Search.PdfPages.Arrange(args[0], order, outFile); }
                    catch (Exception ex) { bad++; Console.WriteLine(string.Join(",", order) + " -> " + ex.Message); }
                }
            Console.WriteLine(bad + " failing orders");
            return 0;
        }
        if (args.Length > 1 && args[1] == "rotate") { Anaquel.Search.PdfPages.Rotate(args[0], new[] { 1 }, 90); Console.WriteLine("rotated page 1 (in place)"); return 0; } // PdfNotesSmoke COPY rotate
        if (args.Length > 1 && args[1] == "mark") { var n = Anaquel.Search.PdfMarks.Apply(args[0], new[] { new Anaquel.Search.PdfMark { Page = 1, Kind = "underline", Color = "#1E66D0", Quads = { new double[] { 100, 700, 300, 700, 100, 690, 300, 690 } } } }); Console.WriteLine(n + " marks written (in place)"); return 0; } // PdfNotesSmoke COPY mark
        if (args.Length > 2 && args[1] == "arrange") // PdfNotesSmoke FILE arrange 2,1,3 OUT: reorder any PDF
        {
            var order = args[2].Split(',').Select(int.Parse).ToList();
            Console.WriteLine(Anaquel.Search.PdfPages.Arrange(args[0], order, args[3]) + " pages written");
            return 0;
        }
        if (args.Length > 1 && args[1] == "read") { Console.WriteLine(PdfAnnotations.ToMarkdown(Path.GetFileName(args[0]), PdfAnnotations.Read(args[0]))); return 0; } // inspect any PDF: PdfNotesSmoke FILE read
        var dir = Path.Combine(Path.GetTempPath(), "pdfnotes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var source = Build(Path.Combine(dir, "Libro de prueba.pdf"));
            var before = File.ReadAllBytes(source);
            if (args.Length > 0) File.Copy(source, args[0], true); // optional: keep the sample, to try the app on it

            var notes = PdfAnnotations.Read(source);
            Check(notes.Count == 4, "4 anotaciones leídas (el enlace no cuenta), salieron " + notes.Count);
            Check(notes.All(n => n.Page == 1 || n.Page == 3), "solo las páginas 1 y 3");

            var highlighted = notes.FirstOrDefault(n => n.Kind == "Resaltado");
            Check(highlighted != null && highlighted.Quote.Contains("alfa") && highlighted.Quote.Contains("Pagina"), "el resaltado trae el texto de debajo: «" + (highlighted == null ? "" : highlighted.Quote) + "»");
            Check(highlighted != null && !highlighted.Quote.Contains("epsilon"), "no trae el texto de la segunda línea");
            Check(highlighted != null && highlighted.Comment == "importante", "el comentario del resaltado");
            Check(notes.Any(n => n.Kind == "Nota" && n.Comment == "revisar esta cifra"), "la nota adhesiva");
            Check(notes.Any(n => n.Kind == "Texto" && n.Comment.Contains("texto libre")), "el texto libre");
            Check(notes.Any(n => n.Kind == "Dibujo a mano"), "el dibujo a mano");

            var markdown = PdfAnnotations.ToMarkdown("Libro de prueba.pdf", notes);
            Console.WriteLine(markdown);
            Check(markdown.Contains("## Página 1") && markdown.Contains("## Página 3") && !markdown.Contains("## Página 2"), "el Markdown tiene solo las páginas con anotaciones");
            Check(markdown.Contains("- **Resaltado:** «") && markdown.Contains("Comentario: importante"), "línea de resaltado con su comentario");

            var pages = PdfAnnotations.PagesWithAnnotations(source);
            Check(pages.SequenceEqual(new[] { 1, 3 }), "páginas con anotaciones: " + string.Join(",", pages));

            var output = Path.Combine(dir, "Libro de prueba - notas.pdf");
            var written = Anaquel.Search.PdfPages.Extract(source, pages, output);
            Check(written == 2, "se extrajeron 2 páginas, salieron " + written);
            using (var extracted = UglyToad.PdfPig.PdfDocument.Open(output))
            {
                Check(extracted.NumberOfPages == 2, "el PDF extraído tiene 2 páginas");
                var first = extracted.GetPage(1);
                var second = extracted.GetPage(2);
                Check(first.Text.Contains("Pagina 1"), "la primera es la página 1: " + first.Text.Substring(0, Math.Min(20, first.Text.Length)));
                Check(second.Text.Contains("Pagina 3"), "la segunda es la página 3");
                Check(first.GetAnnotations().Count(a => a.Type == UglyToad.PdfPig.Annotations.AnnotationType.Highlight) == 1, "el resaltado sigue en la página extraída");
                var kinds = second.GetAnnotations().Select(a => a.Type).ToList();
                Check(kinds.Contains(UglyToad.PdfPig.Annotations.AnnotationType.Ink) && kinds.Contains(UglyToad.PdfPig.Annotations.AnnotationType.FreeText) && kinds.Contains(UglyToad.PdfPig.Annotations.AnnotationType.Text),
                    "el dibujo, el texto libre y la nota siguen en la página 3 extraída (" + string.Join(",", kinds) + ")");
            }
            Check(File.ReadAllBytes(source).SequenceEqual(before), "el original no se tocó");

            // Merging and reordering: the order asked for is the order written, and the annotations travel with their pages
            var merged = Path.Combine(dir, "unido.pdf");
            var mergedPages = Anaquel.Search.PdfPages.Merge(new[] { source, source }, merged);
            Check(mergedPages == 8, "unir dos PDF de 4 páginas da 8, dio " + mergedPages);
            using (var doc = UglyToad.PdfPig.PdfDocument.Open(merged))
            {
                Check(doc.NumberOfPages == 8 && doc.GetPage(5).Text.Contains("Pagina 1"), "la segunda copia empieza en la página 5");
                Check(doc.GetPage(1).GetAnnotations().Any(a => a.Type == UglyToad.PdfPig.Annotations.AnnotationType.Highlight)
                    && doc.GetPage(7).GetAnnotations().Any(a => a.Type == UglyToad.PdfPig.Annotations.AnnotationType.Ink), "las anotaciones siguen en las páginas unidas");
            }
            var arranged = Path.Combine(dir, "reordenado.pdf");
            Anaquel.Search.PdfPages.Arrange(source, new[] { 3, 1, 1 }, arranged);
            using (var doc = UglyToad.PdfPig.PdfDocument.Open(arranged))
            {
                Check(doc.NumberOfPages == 3, "reordenar 3,1,1 da 3 páginas");
                Check(doc.GetPage(1).Text.Contains("Pagina 3") && doc.GetPage(2).Text.Contains("Pagina 1") && doc.GetPage(3).Text.Contains("Pagina 1"), "el orden pedido es el escrito (con una página repetida)");
                Check(doc.GetPage(1).GetAnnotations().Any(a => a.Type == UglyToad.PdfPig.Annotations.AnnotationType.FreeText), "la página 3 conserva sus anotaciones");
            }
            var refused = false;
            try { Anaquel.Search.PdfPages.Arrange(source, new[] { 9 }, Path.Combine(dir, "mal.pdf")); } catch (Anaquel.Search.PdfPagesException) { refused = true; }
            Check(refused && !File.Exists(Path.Combine(dir, "mal.pdf")), "una página que no existe se rechaza sin dejar fichero");
            Check(File.ReadAllBytes(source).SequenceEqual(before), "unir y reordenar no tocan el original");

            // A PDF with no annotations: nothing to list
            var plain = Path.Combine(dir, "limpio.pdf");
            var clean = new PdfDocument(); clean.AddPage(); clean.Save(plain);
            Check(PdfAnnotations.Read(plain).Count == 0 && PdfAnnotations.PagesWithAnnotations(plain).Count == 0, "un PDF sin anotaciones no devuelve nada");
            Check(PdfAnnotations.ToMarkdown("limpio.pdf", new PdfNote[0]).Contains("no tiene anotaciones"), "el Markdown lo dice");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }

        Console.WriteLine(_failures == 0 ? "OK: " + _checks + " comprobaciones" : _failures + " fallos de " + _checks);
        return _failures == 0 ? 0 : 1;
    }
}
