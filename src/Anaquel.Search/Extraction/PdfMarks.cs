using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Anaquel.Search
{
    /// <summary>An underline or a strike-out over text: the page (1-based), the kind, a colour and the quadrilaterals of the lines it covers (PDF units).</summary>
    public sealed class PdfMark
    {
        public int Page { get; set; }
        /// <summary>«underline» or «strike».</summary>
        public string Kind { get; set; }
        /// <summary>#rrggbb.</summary>
        public string Color { get; set; }
        /// <summary>Each quad is eight numbers in the order of the PDF specification: top-left, top-right, bottom-left, bottom-right.</summary>
        public List<double[]> Quads { get; set; } = new List<double[]>();
    }

    /// <summary>
    /// Writes real /Underline and /StrikeOut annotations into a PDF (the kinds pdf.js cannot create): viewers draw them from the quadrilaterals and the colour,
    /// and the annotations reader of the app finds them like any other. Same source for the Windows app (PDFsharp-GDI) and the Linux core (PDFsharp).
    /// </summary>
    public static class PdfMarks
    {
        /// <summary>Adds the marks to the PDF at <paramref name="path"/> (rewritten in place). Returns how many annotations were written.</summary>
        public static int Apply(string path, IEnumerable<PdfMark> marks)
        {
            var list = (marks ?? Enumerable.Empty<PdfMark>()).Where(m => m != null && m.Page > 0 && m.Quads != null && m.Quads.Any(q => q != null && q.Length >= 8)).ToList();
            if (list.Count == 0) return 0;

            PdfDocument document;
            var bytes = File.ReadAllBytes(path); // read fully: the file is replaced below
            try
            {
                using (var memory = new MemoryStream(bytes)) document = PdfReader.Open(memory, PdfDocumentOpenMode.Modify);
            }
            catch (InvalidOperationException)
            {
                // PDFsharp cannot open some files for modification (e.g. a trailer /Info already in the object table) yet imports their pages fine
                document = new PdfDocument();
                using (var memory = new MemoryStream(bytes))
                using (var source = PdfReader.Open(memory, PdfDocumentOpenMode.Import))
                    for (var i = 0; i < source.PageCount; i++) document.AddPage(source.Pages[i]);
            }

            var written = 0;
            using (document)
            {
                foreach (var mark in list)
                {
                    if (mark.Page > document.PageCount) continue;
                    var page = document.Pages[mark.Page - 1];
                    var quads = mark.Quads.Where(q => q != null && q.Length >= 8).ToList();

                    var all = quads.SelectMany(q => new[] { new[] { q[0], q[1] }, new[] { q[2], q[3] }, new[] { q[4], q[5] }, new[] { q[6], q[7] } }).ToList();
                    var rect = new[] { all.Min(p => p[0]), all.Min(p => p[1]), all.Max(p => p[0]), all.Max(p => p[1]) };

                    var annotation = new PdfDictionary(document);
                    annotation.Elements.SetName("/Type", "/Annot");
                    annotation.Elements.SetName("/Subtype", mark.Kind == "strike" ? "/StrikeOut" : "/Underline");
                    annotation.Elements["/Rect"] = Numbers(document, rect);
                    annotation.Elements["/QuadPoints"] = Numbers(document, quads.SelectMany(q => q.Take(8)).ToArray());
                    annotation.Elements["/C"] = Numbers(document, Rgb(mark.Color));
                    annotation.Elements.SetInteger("/F", 4); // print
                    annotation.Elements.SetString("/T", "Anaquel");
                    annotation.Elements.SetString("/M", "D:" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture));
                    annotation.Elements.SetString("/Contents", "");
                    document.Internals.AddObject(annotation);

                    var annotations = page.Elements.GetArray("/Annots");
                    if (annotations == null)
                    {
                        annotations = new PdfArray(document);
                        page.Elements["/Annots"] = annotations;
                    }
                    annotations.Elements.Add(annotation.Reference);
                    written++;
                }
                if (written > 0)
                {
                    PdfPages.DropOddInfoEntries(document); // a /Title that is not text would make the save fail
                    document.Save(path);
                }
            }
            return written;
        }

        static PdfArray Numbers(PdfDocument document, params double[] values)
        {
            var array = new PdfArray(document);
            foreach (var value in values) array.Elements.Add(new PdfReal(value));
            return array;
        }

        /// <summary>#rrggbb as three numbers from 0 to 1 (a bad value is dark red).</summary>
        static double[] Rgb(string color)
        {
            var hex = (color ?? "").TrimStart('#');
            if (hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
                return new[] { ((value >> 16) & 255) / 255.0, ((value >> 8) & 255) / 255.0, (value & 255) / 255.0 };
            return new[] { 0.85, 0.17, 0.17 };
        }
    }
}
