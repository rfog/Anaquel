using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace Anaquel
{
    /// <summary>
    /// "Anotar PDF": the pdf.js viewer of DeskPanel in its own window. The pane on the right keeps using Edge's built-in PDF viewer, which
    /// opens big files faster and with less memory; pdf.js (annotations, saving into the file) is only loaded when asked for.
    /// </summary>
    public partial class MainWindow
    {
        readonly Dictionary<string, PdfAnnotateWindow> _pdfWindows = new Dictionary<string, PdfAnnotateWindow>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The selected PDF (list or search results) or, when there is none, one chosen in a dialog.</summary>
        void OpenPdfAnnotation()
        {
            var pdf = SelectedPaths().FirstOrDefault(p => File.Exists(p) && string.Equals(Path.GetExtension(p), ".pdf", StringComparison.OrdinalIgnoreCase));
            if (pdf == null)
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Title = "PDF a anotar", Filter = "PDF|*.pdf", InitialDirectory = Directory.Exists(_current) ? _current : null };
                if (dialog.ShowDialog(this) != true) return;
                pdf = dialog.FileName;
            }

            OpenPdfInAnnotator(pdf, 0);
        }

        /// <summary>Opens the PDF in the annotation window (one window per PDF), at the given page when it is not 0.</summary>
        void OpenPdfInAnnotator(string pdf, int page)
        {
            if (_pdfWindows.TryGetValue(pdf, out var open))
            {
                open.Activate();
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                if (page > 0) { var jump = open.GoToPageAsync(page); }
                return;
            }

            var window = new PdfAnnotateWindow(pdf, file => { var ignored = SummarizePathAsync(file); }, OnPdfSaved, page);
            _pdfWindows[pdf] = window;
            window.Closed += (_, __) => _pdfWindows.Remove(pdf);
            window.Show();
        }

        /// <summary>The PDF changed on disk: bring its index entry up to date and refresh the preview if it is the one in view.</summary>
        void OnPdfSaved(string path)
        {
            _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(path, path) }, false);
            if (string.Equals(_lastPreview, path, StringComparison.OrdinalIgnoreCase)) { _lastPreview = null; UpdatePreview(); }
        }

        async Task SummarizePathAsync(string file)
        {
            string text;
            try { text = await Task.Run(() => ReadDocumentText(file)); }
            catch (Exception ex)
            {
                App.Log("SummarizeRead " + file, ex);
                Status.Text = "No se pudo leer «" + Path.GetFileName(file) + "»: " + ex.Message;
                return;
            }
            if (string.IsNullOrWhiteSpace(text)) { Status.Text = "«" + Path.GetFileName(file) + "» no tiene texto que resumir (¿PDF escaneado?)."; return; }

            App.Info("Resumir documento: " + file + " (" + text.Length + " caracteres de texto)");
            new FeedSummaryWindow(_config, _secrets, DocumentEntry(file, text), Path.GetFileNameWithoutExtension(file) + " - resumen", file) { Owner = this }.Show();
        }
    }
}
