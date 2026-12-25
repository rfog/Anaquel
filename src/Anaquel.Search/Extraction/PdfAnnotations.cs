using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Annotations;
using UglyToad.PdfPig.Content;

namespace Anaquel.Search.Extraction
{
    /// <summary>One annotation worth keeping: its page, what kind it is, the text it covers (highlights) and what was written in it.</summary>
    public sealed class PdfNote
    {
        public int Page { get; set; }
        public string Kind { get; set; }
        /// <summary>The text under a highlight, underline or strike-out; empty for the others.</summary>
        public string Quote { get; set; } = "";
        /// <summary>What the person wrote (comment of a markup, sticky note, free text).</summary>
        public string Comment { get; set; } = "";
    }

    /// <summary>
    /// Reads the annotations of a PDF (highlights with the text they cover, notes, free text, hand drawing) so they can be listed as Markdown, and tells
    /// which pages have any so those pages can be extracted with <see cref="PdfPages.Extract"/>. Links, form fields and pop-ups are not annotations a person made.
    /// </summary>
    public static class PdfAnnotations
    {
        /// <summary>
        /// Raise this whenever <see cref="Read"/> starts finding something different from before (new kinds, a fix in the quoted text): the annotation
        /// catalogs that apps keep (cached per PDF by size and date) are then discarded and read again instead of keeping the old, outdated result.
        /// </summary>
        public const int FormatVersion = 2;

        static readonly HashSet<AnnotationType> Ignored = new HashSet<AnnotationType>
        {
            AnnotationType.Link, AnnotationType.Widget, AnnotationType.Popup, AnnotationType.Watermark, AnnotationType.PrinterMark, AnnotationType.TrapNet,
        };

        static bool IsMarkup(AnnotationType type) =>
            type == AnnotationType.Highlight || type == AnnotationType.Underline || type == AnnotationType.StrikeOut || type == AnnotationType.Squiggly;

        static string KindName(AnnotationType type)
        {
            switch (type)
            {
                case AnnotationType.Highlight: return "Resaltado";
                case AnnotationType.Underline: return "Subrayado";
                case AnnotationType.StrikeOut: return "Tachado";
                case AnnotationType.Squiggly: return "Subrayado ondulado";
                case AnnotationType.Text: return "Nota";
                case AnnotationType.FreeText: return "Texto";
                case AnnotationType.Ink: return "Dibujo a mano";
                case AnnotationType.Caret: return "Inserción";
                case AnnotationType.Stamp: return "Sello";
                case AnnotationType.FileAttachment: return "Adjunto";
                default: return "Anotación (" + type + ")";
            }
        }

        /// <summary>All the annotations of the document in page order. Throws what PdfPig throws for a damaged or password-protected PDF.</summary>
        public static List<PdfNote> Read(string path)
        {
            var notes = new List<PdfNote>();
            using (var document = PdfDocument.Open(path))
            {
                for (var number = 1; number <= document.NumberOfPages; number++)
                {
                    var page = document.GetPage(number);
                    var annotations = page.GetAnnotations().Where(a => !Ignored.Contains(a.Type)).ToList();
                    if (annotations.Count == 0) continue;

                    List<Word> words = null; // read only when a markup needs the text under it
                    foreach (var annotation in annotations)
                    {
                        var note = new PdfNote { Page = number, Kind = KindName(annotation.Type), Comment = Clean(annotation.Content) };
                        if (IsMarkup(annotation.Type))
                        {
                            if (words == null) words = page.GetWords().ToList();
                            note.Quote = TextUnder(annotation, words);
                        }
                        notes.Add(note);
                    }
                }
            }
            return notes;
        }

        /// <summary>1-based numbers of the pages that have at least one annotation a person made.</summary>
        public static List<int> PagesWithAnnotations(string path)
        {
            var pages = new List<int>();
            using (var document = PdfDocument.Open(path))
            {
                for (var number = 1; number <= document.NumberOfPages; number++)
                    if (document.GetPage(number).GetAnnotations().Any(a => !Ignored.Contains(a.Type))) pages.Add(number);
            }
            return pages;
        }

        /// <summary>The words whose centre falls inside any of the quadrilaterals of the markup, quad by quad (a highlight over several lines has several).</summary>
        static string TextUnder(Annotation annotation, List<Word> words)
        {
            var rectangles = new List<double[]>(); // left, bottom, right, top
            if (annotation.QuadPoints != null)
                foreach (var quad in annotation.QuadPoints)
                {
                    var points = quad.Points; // a span: walked, not queried
                    if (points.Length == 0) continue;
                    double left = double.MaxValue, bottom = double.MaxValue, right = double.MinValue, top = double.MinValue;
                    for (var i = 0; i < points.Length; i++)
                    {
                        left = Math.Min(left, points[i].X); right = Math.Max(right, points[i].X);
                        bottom = Math.Min(bottom, points[i].Y); top = Math.Max(top, points[i].Y);
                    }
                    rectangles.Add(new[] { left, bottom, right, top });
                }
            if (rectangles.Count == 0)
            {
                var r = annotation.Rectangle;
                rectangles.Add(new[] { r.Left, r.Bottom, r.Right, r.Top });
            }

            var taken = new HashSet<Word>();
            var text = new StringBuilder();
            foreach (var rectangle in rectangles)
            {
                var inside = words.Where(w =>
                {
                    var cx = (w.BoundingBox.Left + w.BoundingBox.Right) / 2;
                    var cy = (w.BoundingBox.Bottom + w.BoundingBox.Top) / 2;
                    return cx >= rectangle[0] && cx <= rectangle[2] && cy >= rectangle[1] && cy <= rectangle[3] && !taken.Contains(w);
                }).ToList(); // the order the document gives its words (a sort by position scrambles a line: ascenders make each word's top differ)
                foreach (var word in inside)
                {
                    taken.Add(word);
                    if (text.Length > 0) text.Append(' ');
                    text.Append(word.Text);
                }
            }
            return Clean(text.ToString());
        }

        static string Clean(string text) =>
            string.IsNullOrWhiteSpace(text) ? "" : System.Text.RegularExpressions.Regex.Replace(text.Replace('\0', ' '), @"\s+", " ").Trim();

        /// <summary>The annotations as a Markdown note: one section per page, a line per annotation.</summary>
        public static string ToMarkdown(string pdfName, IReadOnlyList<PdfNote> notes)
        {
            var title = System.IO.Path.GetFileNameWithoutExtension(pdfName);
            var md = new StringBuilder();
            md.Append("---\n")
              .Append("fuente: \"").Append(pdfName.Replace("\"", "'")).Append("\"\n")
              .Append("generado: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append('\n')
              .Append("anotaciones: ").Append(notes.Count).Append('\n')
              .Append("---\n\n")
              .Append("# Notas de «").Append(title).Append("»\n");

            if (notes.Count == 0) return md.Append("\nEl PDF no tiene anotaciones.\n").ToString();

            foreach (var page in notes.GroupBy(n => n.Page).OrderBy(g => g.Key))
            {
                md.Append("\n## Página ").Append(page.Key).Append("\n\n");
                foreach (var note in page)
                {
                    md.Append("- **").Append(note.Kind).Append(note.Quote.Length > 0 || note.Comment.Length > 0 ? ":**" : "**");
                    if (note.Quote.Length > 0) md.Append(" «").Append(note.Quote).Append('»');
                    if (note.Quote.Length == 0 && note.Comment.Length > 0) md.Append(' ').Append(note.Comment);
                    md.Append('\n');
                    if (note.Quote.Length > 0 && note.Comment.Length > 0) md.Append("  - Comentario: ").Append(note.Comment).Append('\n');
                }
            }
            return md.ToString();
        }
    }
}
