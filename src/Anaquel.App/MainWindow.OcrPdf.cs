using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Anaquel
{
    /// <summary>"OCR a PDF" button: a searchable copy (original look + invisible text) of each selected scanned PDF or image, in the Inbox.</summary>
    public partial class MainWindow
    {
        /// <param name="language">Two-letter key of a language chosen by hand («OCR en un idioma concreto»); null = the active languages.</param>
        async Task RunOcrPdfAsync(string language = null)
        {
            // While it runs, the same button cancels
            if (_ocrCts != null) { _ocrCts.Cancel(); return; }

            var selected = SelectedPaths();
            var files = selected.Where(File.Exists).Where(f => OcrService.IsPdf(f) || OcrService.IsImage(f)).ToList();

            // Nothing picked (or one folder picked): a folder that is almost all page images is a scanner dump, and becomes ONE PDF
            if (files.Count == 0)
            {
                var folder = selected.Count == 1 && Directory.Exists(selected[0]) ? selected[0]
                    : selected.Count == 0 && ResultsPanel.Visibility != Visibility.Visible && ListHost.Visibility == Visibility.Visible && Directory.Exists(_current) ? _current : null;
                if (folder != null) { await RunOcrFolderPdfAsync(folder, language); return; }
                Status.Text = "Selecciona PDFs escaneados o imágenes (png, jpg, tif, bmp, gif) para crear su PDF con texto, o sitúate en una carpeta de páginas escaneadas para crear un único PDF con todas.";
                return;
            }

            if (!EnsureOcrLanguage()) return;

            _ocrCts = new CancellationTokenSource();
            var ct = _ocrCts.Token;
            OcrPdfButton.ToolTip = "Cancelar el reconocimiento en curso";
            var progress = new Progress<string>(m => Status.Text = m);
            var created = new List<string>();
            var problems = new List<string>();
            try
            {
                Directory.CreateDirectory(Config.InboxPath);
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(file);
                    Status.Text = "OCR a PDF «" + name + "» (" + (created.Count + problems.Count + 1) + "/" + files.Count + ")…";
                    try
                    {
                        var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, Anaquel.Search.FileNames.Sanitize(Path.GetFileNameWithoutExtension(file)) + " - OCR.pdf"), false);
                        var outcome = await _ocr.MakeSearchablePdfAsync(file, target, progress, ct, language);
                        if (outcome.Text.Length == 0) { problems.Add(name + ": no se reconoció texto"); File.Delete(target); continue; }
                        CacheMirror.Copy(_config.CacheFolder, target, false);
                        created.Add(target);
                        DocRelations.Add(target, file, "ocr");
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        AppLog.Warn("OCR a PDF «" + name + "» falló: " + ex.Message);
                        problems.Add(name + ": " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                AppLog.Warn("OCR a PDF: cancelado");
                problems.Add("cancelado");
            }
            finally
            {
                _ocrCts.Dispose();
                _ocrCts = null;
                OcrPdfButton.ToolTip = "Crear en el Inbox un PDF con texto (buscable y seleccionable) a partir de los PDF escaneados o imágenes seleccionados";
            }

            if (created.Count > 0) _ = IndexAfterTransferAsync(created.ConvertAll(f => new KeyValuePair<string, string>(f, f)), false);
            Status.Text = (created.Count > 0 ? created.Count + " PDF con texto creado(s) en el Inbox" : "No se creó ningún PDF") + (problems.Count > 0 ? " — " + string.Join("; ", problems) : ".");
        }

        bool EnsureOcrLanguage()
        {
            if (OcrService.Languages().Any(l => l.Installed)) return true;
            Status.Text = "Windows no tiene ningún idioma de OCR instalado: Configuración › OCR explica cómo añadirlos.";
            OpenSettings("ocr");
            return false;
        }

        /// <summary>All the page images of a folder (natural name order, sideways pages turned upright) as one searchable PDF in the Inbox.</summary>
        async Task RunOcrFolderPdfAsync(string folder, string language = null)
        {
            Anaquel.Search.Extraction.ImageFolder.Analysis analysis;
            try { analysis = Anaquel.Search.Extraction.ImageFolder.Analyze(folder); }
            catch (Exception ex) { Status.Text = "No se pudo leer la carpeta: " + ex.Message; return; }

            var folderName = Path.GetFileName(folder.TrimEnd((char)92, (char)47));
            if (!analysis.LooksScanned)
            {
                Status.Text = "«" + folderName + "» no parece una carpeta de páginas escaneadas (" + (int)Math.Round(analysis.Share * 100) + " % de imágenes; hace falta al menos "
                    + (int)Math.Round(Anaquel.Search.Extraction.ImageFolder.MinimumShare * 100) + " %). Selecciona los ficheros que quieras convertir.";
                return;
            }
            if (!EnsureOcrLanguage()) return;

            // The usual values of Configurar › OCR come preselected: Enter alone goes on, Escape gives up
            var ocr = _config.Ocr;
            var chosen = ScanOptionsWindow.Ask(this, folderName, analysis.Images.Count, ocr.ScanThickness, ocr.ScanBackground);
            if (chosen == null) { Status.Text = "OCR de la carpeta cancelado."; return; }

            _ocrCts = new CancellationTokenSource();
            var ct = _ocrCts.Token;
            OcrPdfButton.ToolTip = "Cancelar el reconocimiento en curso";
            var progress = new Progress<string>(m => Status.Text = m);
            string created = null;
            string problem = null;
            try
            {
                Directory.CreateDirectory(Config.InboxPath);
                var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, Anaquel.Search.FileNames.Sanitize(folderName.Length > 0 ? folderName : "Escaneo") + " - OCR.pdf"), false);
                Status.Text = "OCR a PDF de la carpeta «" + folderName + "» (" + analysis.Images.Count + " imágenes)…";
                var outcome = await _ocr.MakeSearchablePdfFromImagesAsync(analysis.Images, target, progress, ct, chosen.Value.Thickness, chosen.Value.Background, language);
                CacheMirror.Copy(_config.CacheFolder, target, false);
                created = target;
                var notes = new List<string>();
                if (outcome.Rotated > 0) notes.Add(outcome.Rotated + " página(s) enderezada(s)");
                if (outcome.Unreadable > 0) notes.Add(outcome.Unreadable + " imagen(es) ilegible(s) omitida(s)");
                if (analysis.Others > 0) notes.Add(analysis.Others + " fichero(s) que no son imágenes, sin incluir");
                problem = notes.Count > 0 ? string.Join("; ", notes) : null;
            }
            catch (OperationCanceledException) { AppLog.Warn("OCR de carpeta: cancelado"); problem = "cancelado"; }
            catch (Exception ex)
            {
                AppLog.Warn("OCR de carpeta «" + folderName + "» falló: " + ex.Message);
                problem = ex.Message;
            }
            finally
            {
                _ocrCts.Dispose();
                _ocrCts = null;
                OcrPdfButton.ToolTip = "Crear en el Inbox un PDF con texto (buscable y seleccionable) a partir de los PDF escaneados o imágenes seleccionados, o de todas las imágenes de la carpeta si es de páginas escaneadas";
            }

            if (created != null) _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(created, created) }, false);
            Status.Text = (created != null ? "PDF con texto creado en el Inbox: " + Path.GetFileName(created) : "No se creó el PDF") + (problem != null ? " — " + problem : ".");
        }
    }
}
