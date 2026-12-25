using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Anaquel.Feeds;
using Anaquel.Search.Extraction;

namespace Anaquel
{
    /// <summary>Summarise or print to PDF any selected document (list or search results); the result goes to the Inbox and the cache.</summary>
    public partial class MainWindow
    {
        const int MaxSummaryWindows = 5;
        static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };
        static readonly string[] HtmlExtensions = { ".html", ".htm" };

        void InitDocumentActions()
        {
            DocSummaryButton.Click += async (_, __) => await SummarizeSelectedAsync();
            DocPdfButton.Click += async (_, __) => await PdfSelectedAsync();
            PdfPagesButton.Click += (_, __) => OpenPdfPages();
        }

        List<string> SelectedFiles()
        {
            var files = SelectedPaths().Where(File.Exists).ToList();
            if (files.Count == 0) Status.Text = "Selecciona primero uno o más ficheros.";
            return files;
        }

        async Task SummarizeSelectedAsync()
        {
            var files = SelectedFiles();
            if (files.Count == 0) return;
            if (files.Count > MaxSummaryWindows)
            {
                Status.Text = "Se resumen como mucho " + MaxSummaryWindows + " ficheros a la vez (hay " + files.Count + " seleccionados).";
                files = files.Take(MaxSummaryWindows).ToList();
            }

            foreach (var file in files)
            {
                Status.Text = "Leyendo «" + Path.GetFileName(file) + "»…";
                string text;
                try { text = await Task.Run(() => ReadDocumentText(file)); }
                catch (Exception ex)
                {
                    App.Log("SummarizeRead " + file, ex);
                    Status.Text = "No se pudo leer «" + Path.GetFileName(file) + "»: " + ex.Message;
                    continue;
                }
                if (string.IsNullOrWhiteSpace(text))
                {
                    Status.Text = "«" + Path.GetFileName(file) + "» no tiene texto que resumir (¿es una imagen o un PDF escaneado?).";
                    continue;
                }

                App.Info("Resumir documento: " + file + " (" + text.Length + " caracteres de texto)");
                var entry = DocumentEntry(file, text);
                var window = new FeedSummaryWindow(_config, _secrets, entry, Path.GetFileNameWithoutExtension(file) + " - resumen", file) { Owner = this };
                window.Show();
                Status.Text = "Resumiendo «" + Path.GetFileName(file) + "»; el resultado se guarda en el Inbox con «Guardar».";
            }
        }

        async Task PdfSelectedAsync()
        {
            var files = SelectedFiles();
            if (files.Count == 0) return;

            DocPdfButton.IsEnabled = false; // UpdateDocButtons puts it back
            var done = 0;
            var problems = new List<string>();
            try
            {
                var profile = _feeds.CurrentProfile;
                var css = await _feeds.LoadCssAsync(profile, _cssOverride);
                Directory.CreateDirectory(Config.InboxPath);

                foreach (var file in files)
                {
                    var name = Path.GetFileName(file);
                    if (string.Equals(Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase)) { problems.Add(name + " ya es un PDF"); continue; }
                    Status.Text = "Generando el PDF de «" + name + "» (" + (done + problems.Count + 1) + "/" + files.Count + ")…";
                    try
                    {
                        App.Info("PDF de documento: generando para " + file);
                        var html = await Task.Run(() => BuildDocumentHtml(file, css));
                        if (html == null) { problems.Add(name + ": no tiene contenido que imprimir"); continue; }

                        var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, Anaquel.Search.FileNames.Sanitize(Path.GetFileNameWithoutExtension(file)) + ".pdf"), false);
                        await _feeds.Renderer.RenderAsync(html, target, profile, name);
                        CacheMirror.Copy(_config.CacheFolder, target, false);
                        App.Info("PDF de documento: " + file + " → " + target);
                        DocRelations.Add(target, file, "pdf");
                        done++;
                    }
                    catch (Exception ex)
                    {
                        App.Log("DocumentPdf " + file, ex);
                        problems.Add(name + ": " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                App.Log("DocumentPdf", ex);
                problems.Add(ex.Message);
            }
            finally { UpdateDocButtons(); }

            Status.Text = (done > 0 ? done + " PDF creado(s) en el Inbox" : "No se creó ningún PDF") + (problems.Count > 0 ? " — " + string.Join("; ", problems) : ".");
        }

        string ReadDocumentText(string path)
        {
            var ext = Path.GetExtension(path);
            if (!_index.Extractors.TryGet(ext, out var extractor)) throw new InvalidOperationException("no sé leer ficheros «" + ext + "»");
            return NormalizeSpace(extractor.ExtractFile(path));
        }

        /// <summary>The file as an article, so the summary window and prompt treat it like a feed entry.</summary>
        static Anaquel.Feeds.FeedEntry DocumentEntry(string path, string text) =>
            new Anaquel.Feeds.FeedEntry(path, Path.GetFileNameWithoutExtension(path), new Uri(path).AbsoluteUri, File.GetLastWriteTime(path),
                null, TextToHtml(text), "Documento");

        static string TextToHtml(string text) =>
            string.Concat(text.Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => "<p>" + WebUtility.HtmlEncode(p.Trim()).Replace("\n", "<br>") + "</p>"));

        /// <summary>The page to print: an image as it is, a web page's own HTML, anything else as its extracted text.</summary>
        string BuildDocumentHtml(string path, string css)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            string body;
            if (ImageExtensions.Contains(ext)) body = "<p><img src=\"" + WebUtility.HtmlEncode(new Uri(path).AbsoluteUri) + "\" style=\"max-width:100%\"></p>";
            else if (HtmlExtensions.Contains(ext)) body = File.ReadAllText(path);
            else
            {
                var text = ReadDocumentText(path);
                if (string.IsNullOrWhiteSpace(text)) return null;
                body = TextToHtml(text);
            }

            var entry = new Anaquel.Feeds.FeedEntry(path, Path.GetFileNameWithoutExtension(path), "", File.GetLastWriteTime(path), null, body, "Documento");
            return ArticleHtmlBuilder.Build(entry, css);
        }
    }
}
