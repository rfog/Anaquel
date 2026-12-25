using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;
using System.Windows;

namespace Anaquel
{
    /// <summary>"OCR" button: recognise the text of the selected scanned PDFs and images; the text is kept and, for PDFs, indexed.</summary>
    public partial class MainWindow
    {
        readonly OcrService _ocr;
        CancellationTokenSource _ocrCts;

        /// <param name="language">Two-letter key of a language chosen by hand («OCR en un idioma concreto»); null = the active languages.</param>
        /// <summary>The installed languages, each with «Reconocer el texto» and «OCR a PDF», for a document whose language is known and not among the active ones.</summary>
        void FillOcrLanguageMenu()
        {
            _ocrLanguageItem.Items.Clear();
            var installed = OcrService.Languages().Where(l => l.Installed).ToList();
            if (installed.Count == 0)
            {
                _ocrLanguageItem.Items.Add(new MenuItem { Header = "No hay idiomas de OCR instalados (Configuración › OCR)", IsEnabled = false });
                return;
            }

            foreach (var language in installed)
            {
                var key = language.Key;
                var item = new MenuItem { Header = language.Title };
                item.Items.Add(Entry("Reconocer el texto (OCR)", () => { var task = RunOcrAsync(key); }, PackIconKind.TextRecognition));
                item.Items.Add(Entry("OCR a PDF", () => { var task = RunOcrPdfAsync(key); }, PackIconKind.FileSearchOutline));
                _ocrLanguageItem.Items.Add(item);
            }
        }

        async Task RunOcrAsync(string language = null)
        {
            // While it runs, the same button cancels
            if (_ocrCts != null) { _ocrCts.Cancel(); return; }

            var files = SelectedFiles().Where(f => OcrService.IsPdf(f) || OcrService.IsImage(f)).ToList();
            if (files.Count == 0) { Status.Text = "Selecciona PDFs o imágenes (png, jpg, tif, bmp, gif) para reconocer su texto."; return; }

            var installed = OcrService.Languages().Where(l => l.Installed).ToList();
            if (installed.Count == 0)
            {
                Status.Text = "Windows no tiene ningún idioma de OCR instalado: Configuración › OCR explica cómo añadirlos.";
                OpenSettings("ocr");
                return;
            }

            _ocrCts = new CancellationTokenSource();
            var ct = _ocrCts.Token;
            OcrButton.ToolTip = "Cancelar el reconocimiento en curso";
            var progress = new Progress<string>(m => Status.Text = m);
            var done = 0;
            OcrOutcome last = null;
            string lastFile = null;
            try
            {
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    Status.Text = "OCR «" + Path.GetFileName(file) + "» (" + (done + 1) + "/" + files.Count + ")…";
                    AppLog.Info("OCR: " + file);
                    try
                    {
                        last = await _ocr.RecognizeAsync(file, progress, ct, language);
                        lastFile = file;
                        done++;
                        // The text is cached now: index the file again so a PDF becomes searchable by its content
                        if (OcrService.IsPdf(file)) _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(file, file) }, false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        AppLog.Warn("OCR «" + Path.GetFileName(file) + "» falló: " + ex.Message);
                        Status.Text = "OCR de «" + Path.GetFileName(file) + "»: " + ex.Message;
                    }
                }
                Status.Text = done + " de " + files.Count + " reconocido(s)" + (done > 0 && files.Any(OcrService.IsPdf) ? "; los PDF ya se buscan por su contenido." : ".");
                if (files.Count == 1 && last != null) ShowOcrResult(lastFile, last);
            }
            catch (OperationCanceledException)
            {
                AppLog.Warn("OCR: cancelado");
                Status.Text = "OCR cancelado.";
            }
            finally
            {
                _ocrCts.Dispose();
                _ocrCts = null;
                OcrButton.ToolTip = "Reconocer el texto (OCR) de los PDF escaneados o imágenes seleccionados";
            }
        }

        void ShowOcrResult(string file, OcrOutcome outcome)
        {
            if (outcome.Text.Length == 0) { Status.Text = "OCR de «" + Path.GetFileName(file) + "»: no se reconoció texto."; return; }
            new OcrResultWindow(file, outcome, text => SaveOcrText(file, text)) { Owner = this }.Show();
        }

        /// <summary>The recognised text as a .txt in the Inbox, next to the other documents.</summary>
        string SaveOcrText(string file, string text)
        {
            Directory.CreateDirectory(Config.InboxPath);
            var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, Anaquel.Search.FileNames.Sanitize(Path.GetFileNameWithoutExtension(file)) + " - OCR.txt"), false);
            File.WriteAllText(target, text, new System.Text.UTF8Encoding(true));
            CacheMirror.Copy(_config.CacheFolder, target, false);
            AppLog.Info("OCR: texto guardado en " + target);
            DocRelations.Add(target, file, "ocr");
            return target;
        }
    }
}
