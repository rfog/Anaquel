using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Anaquel.Search;
using Anaquel.Search.Extraction;

namespace Anaquel
{
    /// <summary>
    /// «Anotaciones del PDF» of the context menu: the annotations of the selected PDFs as a Markdown note («Nombre - notas.md»), or only the pages that
    /// have annotations (highlights, notes, free text, hand drawing) as a new PDF («Nombre - notas.pdf»), both in the Inbox. The pages are copied whole,
    /// so the annotations and the scribbles travel with them; the original is not touched.
    /// </summary>
    public partial class MainWindow
    {
        List<string> SelectedPdfs() => SelectedPaths().Where(p => File.Exists(p) && OcrService.IsPdf(p)).ToList();

        async Task ExtractPdfNotesToMarkdownAsync()
        {
            var pdfs = SelectedPdfs();
            if (pdfs.Count == 0) { Status.Text = "Selecciona uno o más PDF."; return; }

            var created = new List<string>();
            var problems = new List<string>();
            foreach (var pdf in pdfs)
            {
                var name = Path.GetFileName(pdf);
                Status.Text = "Leyendo las anotaciones de «" + name + "»…";
                try
                {
                    var notes = await Task.Run(() => PdfAnnotations.Read(pdf));
                    if (notes.Count == 0) { problems.Add(name + ": no tiene anotaciones"); continue; }

                    var target = WriteInboxFile(Path.GetFileNameWithoutExtension(pdf) + " - notas.md", staging =>
                        File.WriteAllText(staging, PdfAnnotations.ToMarkdown(name, notes), new UTF8Encoding(false)));
                    created.Add(target);
                    DocRelations.Add(target, pdf, "notas");
                    AppLog.Info("Anotaciones de «" + name + "»: " + notes.Count + " → " + target);
                }
                catch (Exception ex)
                {
                    App.Log("PdfNotes.Markdown " + pdf, ex);
                    problems.Add(name + ": " + ex.Message);
                }
            }
            FinishPdfNotes(created, problems, "nota(s) en Markdown");
        }

        async Task ExtractAnnotatedPagesAsync()
        {
            var pdfs = SelectedPdfs();
            if (pdfs.Count == 0) { Status.Text = "Selecciona uno o más PDF."; return; }

            var created = new List<string>();
            var problems = new List<string>();
            foreach (var pdf in pdfs)
            {
                var name = Path.GetFileName(pdf);
                Status.Text = "Buscando las páginas con anotaciones de «" + name + "»…";
                try
                {
                    var pages = await Task.Run(() => PdfAnnotations.PagesWithAnnotations(pdf));
                    if (pages.Count == 0) { problems.Add(name + ": no tiene anotaciones"); continue; }

                    var target = WriteInboxFile(Path.GetFileNameWithoutExtension(pdf) + " - notas.pdf", staging =>
                        PdfPages.Extract(pdf, pages, staging));
                    created.Add(target);
                    DocRelations.Add(target, pdf, "notas");
                    AppLog.Info("Páginas con anotaciones de «" + name + "»: " + PdfPages.DescribePages(pages) + " → " + target);
                }
                catch (PdfPagesException ex)
                {
                    problems.Add(name + ": " + ex.Message);
                }
                catch (Exception ex)
                {
                    App.Log("PdfNotes.Pages " + pdf, ex);
                    problems.Add(name + ": " + ex.Message);
                }
            }
            FinishPdfNotes(created, problems, "PDF con las páginas anotadas");
        }

        /// <summary>Builds the file next to its destination under a temporary name, then renames it in: nobody (a sync client) sees it half written. The name is made unique.</summary>
        string WriteInboxFile(string name, Action<string> write)
        {
            Directory.CreateDirectory(Config.InboxPath);
            var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, Anaquel.Search.FileNames.Sanitize(name)), false);
            var staging = Path.Combine(Config.InboxPath, "~" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                write(staging);
                File.Move(staging, target);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
            CacheMirror.Copy(_config.CacheFolder, target, false);
            return target;
        }

        void FinishPdfNotes(List<string> created, List<string> problems, string what)
        {
            if (created.Count > 0)
            {
                _ = IndexAfterTransferAsync(created.ConvertAll(f => new KeyValuePair<string, string>(f, f)), false);
                _ = _list.RefreshAsync();
            }
            Status.Text = (created.Count > 0 ? created.Count + " " + what + " en el Inbox" : "No se creó nada")
                + (problems.Count > 0 ? " — " + string.Join("; ", problems) : ".");
        }
    }
}
