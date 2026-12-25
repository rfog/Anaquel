using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PdfSharp.Drawing;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;
using Sharp = PdfSharp.Pdf;
using SharpIO = PdfSharp.Pdf.IO;
using WPdf = Windows.Data.Pdf;

namespace Anaquel
{
    /// <summary>
    /// Searchable PDF from a scanned PDF or an image: every page keeps its look and gets an invisible text layer placed word by word
    /// from the boxes the Windows OCR engine returns, so the text can be found, selected and copied in any PDF viewer.
    /// </summary>
    internal sealed partial class OcrService
    {
        /// <param name="source">A scanned PDF (its pages stay as they are) or an image (it becomes a one-page PDF).</param>
        /// <param name="target">New file; the source is never modified.</param>
        /// <param name="language">Two-letter key of a language chosen by hand; null = the active ones, told apart by the first page.</param>
        public async Task<OcrOutcome> MakeSearchablePdfAsync(string source, string target, IProgress<string> progress, CancellationToken ct, string language = null)
        {
            await _one.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var engines = Engines(language);
                if (engines.Count == 0) throw NoEngine(language);

                var name = Path.GetFileName(source);
                var started = System.Diagnostics.Stopwatch.StartNew();
                var staging = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    var outcome = IsPdf(source) ? await SearchableFromPdfAsync(source, staging, name, engines, progress, ct).ConfigureAwait(false)
                                                : await SearchableFromImageAsync(source, staging, engines, ct).ConfigureAwait(false);
                    if (File.Exists(target)) File.Delete(target);
                    File.Move(staging, target);
                    OcrCache.Write(source, outcome.Text);
                    AppLog.Info("OCR a PDF «" + name + "»: " + outcome.Pages + " página(s), idioma " + outcome.Language + " → " + target + " (" + started.Elapsed.TotalSeconds.ToString("0.0") + " s)");
                    return outcome;
                }
                finally { try { if (File.Exists(staging)) File.Delete(staging); } catch (IOException) { } }
            }
            finally { _one.Release(); }
        }

        async Task<OcrOutcome> SearchableFromImageAsync(string path, string staging, List<KeyValuePair<OcrLanguage, OcrEngine>> engines, CancellationToken ct)
        {
            var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct).ConfigureAwait(false);
            using (var stream = await file.OpenAsync(FileAccessMode.Read).AsTask(ct).ConfigureAwait(false))
            {
                var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
                using (var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(ct).ConfigureAwait(false))
                {
                    var picked = await PickLanguageResultAsync(engines, bitmap, ct).ConfigureAwait(false);
                    var result = picked.Item2;

                    using (var document = new Sharp.PdfDocument())
                    using (var image = XImage.FromFile(path))
                    {
                        // 72 points per inch; without a usable resolution an A4 scan at 150 dpi is the usual case
                        var dpi = image.HorizontalResolution >= 36 && image.HorizontalResolution <= 1200 ? image.HorizontalResolution : 150.0;
                        var scale = 72.0 / dpi;
                        var page = document.AddPage();
                        page.Width = XUnit.FromPoint(bitmap.PixelWidth * scale);
                        page.Height = XUnit.FromPoint(bitmap.PixelHeight * scale);
                        using (var gfx = XGraphics.FromPdfPage(page))
                        {
                            // Text first, picture on top: the words stay selectable but can never show through
                            DrawInvisibleWords(gfx, result, scale);
                            gfx.DrawImage(image, 0, 0, page.Width.Point, page.Height.Point);
                        }
                        document.Save(staging);
                    }
                    return new OcrOutcome { Text = result.Text.Trim(), Language = picked.Item1.Name, Pages = 1 };
                }
            }
        }

        async Task<OcrOutcome> SearchableFromPdfAsync(string path, string staging, string name, List<KeyValuePair<OcrLanguage, OcrEngine>> engines, IProgress<string> progress, CancellationToken ct)
        {
            var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct).ConfigureAwait(false);
            var viewer = await WPdf.PdfDocument.LoadFromFileAsync(file).AsTask(ct).ConfigureAwait(false);

            Sharp.PdfDocument document;
            string rebuilt = null;
            try { document = SharpIO.PdfReader.Open(path, SharpIO.PdfDocumentOpenMode.Modify); }
            catch (InvalidOperationException)
            {
                // Some PDFs cannot be opened for modification (broken trailer /Info) but their pages import fine: work on a rebuilt copy of the pages
                try
                {
                    rebuilt = staging + ".rebuilt";
                    Anaquel.Search.PdfPages.Extract(path, Enumerable.Range(1, Anaquel.Search.PdfPages.Inspect(path).PageCount), rebuilt);
                    document = SharpIO.PdfReader.Open(rebuilt, SharpIO.PdfDocumentOpenMode.Modify);
                }
                catch (Exception ex2) { TryDelete(rebuilt); throw new InvalidOperationException("no se puede modificar este PDF (¿está protegido o dañado?): " + ex2.Message); }
            }
            catch (Exception ex) { throw new InvalidOperationException("no se puede modificar este PDF (¿está protegido o dañado?): " + ex.Message); }

            try
            {
            using (document)
            {
                var total = (int)Math.Min(viewer.PageCount, (uint)document.PageCount);
                var limit = _settings().MaxPages;
                if (limit > 0 && limit < total) total = limit;

                var text = new StringBuilder();
                KeyValuePair<OcrLanguage, OcrEngine>? engine = null;
                OcrLanguage chosen = null;
                int hint = 0, turned = 0;
                for (var i = 0; i < total; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report("OCR a PDF «" + name + "»: página " + (i + 1) + " de " + total);
                    using (var wpage = viewer.GetPage((uint)i))
                    using (var picture = await RenderPageAsync(wpage, ct).ConfigureAwait(false))
                    {
                        var read = await ReadUprightAsync(picture, engines, engine, hint, ct).ConfigureAwait(false);
                        if (read.Confident.HasValue) { engine = read.Confident; hint = read.Rotation; }
                        if (chosen == null || read.Confident.HasValue) chosen = read.Read.Engine?.Key;
                        if (read.Rotation != 0) turned++;
                        if (read.Read.Result == null) continue;
                        text.AppendLine(read.Read.Result.Text).AppendLine();

                        var page = document.Pages[i];
                        // The page was rendered as it is displayed, that is already turned by its /Rotate. If it only read upright turned further, that turn
                        // is added to its /Rotate, so the new PDF shows it the right way up; the text goes into the page as it is stored
                        var rotate = (((page.Rotate + 90 * read.Rotation) % 360) + 360) % 360;
                        if (read.Rotation != 0) page.Rotate = rotate;
                        // Stored size from the MediaBox: PdfPage.Width/Height may already report the turned page
                        double storedWidth = page.MediaBox.Width, storedHeight = page.MediaBox.Height;
                        var displayedWidth = rotate == 90 || rotate == 270 ? storedHeight : storedWidth;
                        using (var gfx = XGraphics.FromPdfPage(page, DebugVisibleWords ? XGraphicsPdfPageOptions.Append : XGraphicsPdfPageOptions.Prepend)) // under the scanned picture, as OCR software does
                            DrawInvisibleWords(gfx, read.Read.Result, displayedWidth / read.Read.PixelWidth, rotate, storedWidth, storedHeight);
                    }
                }
                Anaquel.Search.PdfPages.DropOddInfoEntries(document); // a /Title that is not text would make the save fail
                document.Save(staging);
                if (turned > 0) AppLog.Info("OCR a PDF «" + name + "»: " + turned + " página(s) estaban de lado o boca abajo; se han girado");
                return new OcrOutcome { Text = text.ToString().Trim(), Language = chosen?.Name ?? "", Pages = total };
            }
            }
            finally { TryDelete(rebuilt); }
        }

        /// <summary>The page as it is displayed (turned by its /Rotate), at the width the OCR reads, as a picture that can be turned to find its orientation.</summary>
        async Task<System.Drawing.Bitmap> RenderPageAsync(WPdf.PdfPage page, CancellationToken ct)
        {
            using (var stream = new InMemoryRandomAccessStream())
            {
                var width = (uint)Math.Min(_settings().RenderWidth, OcrEngine.MaxImageDimension - 1);
                if (page.Size.Height * width / page.Size.Width > OcrEngine.MaxImageDimension - 1) width = (uint)((OcrEngine.MaxImageDimension - 1) / page.Size.Height * page.Size.Width);
                await page.RenderToStreamAsync(stream, new WPdf.PdfPageRenderOptions { DestinationWidth = width, BackgroundColor = new Windows.UI.Color { A = 255, R = 255, G = 255, B = 255 } }).AsTask(ct).ConfigureAwait(false);
                stream.Seek(0);
                var bytes = new byte[(int)stream.Size];
                using (var reader = new DataReader(stream)) { await reader.LoadAsync((uint)bytes.Length).AsTask(ct).ConfigureAwait(false); reader.ReadBytes(bytes); reader.DetachStream(); }
                using (var memory = new MemoryStream(bytes))
                using (var decoded = new System.Drawing.Bitmap(memory))
                    return new System.Drawing.Bitmap(decoded); // a Bitmap keeps reading its stream; the copy does not need it
            }
        }

        static void TryDelete(string file)
        {
            try { if (file != null && File.Exists(file)) File.Delete(file); } catch (IOException) { }
        }

        /// <summary>Like PickLanguageAsync but keeps the whole result, since the word boxes are needed.</summary>
        static async Task<Tuple<OcrLanguage, OcrResult>> PickLanguageResultAsync(List<KeyValuePair<OcrLanguage, OcrEngine>> engines, SoftwareBitmap bitmap, CancellationToken ct)
        {
            var best = engines[0].Key;
            OcrResult bestResult = null;
            var bestScore = -1.0;
            foreach (var pair in engines)
            {
                var result = await pair.Value.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
                var score = engines.Count == 1 ? 0 : Anaquel.Feeds.LanguageGuess.Score(result.Text, pair.Key.Name);
                if (bestResult == null || score > bestScore) { best = pair.Key; bestResult = result; bestScore = score; }
            }
            return Tuple.Create(best, bestResult);
        }

        /// <summary>Only for checking by eye that the words land on the print: makes the otherwise invisible text red.</summary>
        internal static bool DebugVisibleWords = false;

        /// <summary>Writes every recognised word with fully transparent ink, stretched to the width of its box so selecting it matches the print.</summary>
        static void DrawInvisibleWords(XGraphics gfx, OcrResult result, double pointsPerPixel) { DrawInvisibleWords(gfx, result, pointsPerPixel, 0, 0, 0); }

        /// <summary>
        /// The boxes are in pixels of the page as displayed. A page with /Rotate 90, 180 or 270 stores its content unturned, so each word is moved to
        /// where that place is in the stored page and written turned back by the same angle: displayed, it reads upright over the print.
        /// </summary>
        /// <param name="rotate">The page's /Rotate (0, 90, 180, 270).</param>
        /// <param name="pageWidth">Stored (unturned) page size in points; only needed when rotate is not 0.</param>
        static void DrawInvisibleWords(XGraphics gfx, OcrResult result, double pointsPerPixel, int rotate, double pageWidth, double pageHeight)
        {
            var ink = new XSolidBrush(DebugVisibleWords ? XColor.FromArgb(255, 255, 0, 0) : XColor.FromArgb(0, 0, 0, 0));
            var fonts = new Dictionary<int, XFont>();
            foreach (var line in result.Lines)
                foreach (var word in line.Words)
                {
                    var box = word.BoundingRect;
                    var w = box.Width * pointsPerPixel;
                    var h = box.Height * pointsPerPixel;
                    if (w <= 0 || h <= 0 || string.IsNullOrWhiteSpace(word.Text)) continue;

                    var size = Math.Max(2.0, Math.Round(h * 0.85 * 2) / 2); // half-point steps, so fonts are reused
                    var key = (int)(size * 2);
                    if (!fonts.TryGetValue(key, out var font))
                        fonts[key] = font = new XFont("Arial", size, XFontStyleEx.Regular, new XPdfFontOptions(Sharp.PdfFontEncoding.Unicode));

                    var natural = gfx.MeasureString(word.Text, font).Width;
                    if (natural <= 0) continue;
                    var stretch = Math.Max(0.1, Math.Min(10.0, w / natural));

                    // Top-left corner of the box in the displayed page, then in the stored one
                    double xd = box.X * pointsPerPixel, yd = box.Y * pointsPerPixel, xu = xd, yu = yd;
                    if (rotate == 90) { xu = yd; yu = pageHeight - xd; }
                    else if (rotate == 180) { xu = pageWidth - xd; yu = pageHeight - yd; }
                    else if (rotate == 270) { xu = pageWidth - yd; yu = xd; }
                    // PDFsharp sizes the drawing surface of a page that was opened turned 90/270 by its DISPLAYED size (it reports 178x300 for a stored 300x178 sheet)
                    // and flips y with that height, so what is drawn lands off by the difference. That size comes from the /Rotate the page had when it was opened,
                    // not the one set since (a sideways page turned upright still reports the swapped size), so compare with the stored height instead of using the angle
                    if (pageHeight > 0) yu += gfx.PageSize.Height - pageHeight;

                    var state = gfx.Save();
                    gfx.TranslateTransform(xu, yu);
                    if (rotate != 0) gfx.RotateTransform(-rotate);
                    gfx.ScaleTransform(stretch, 1);
                    gfx.DrawString(word.Text + " ", font, ink, 0, 0, XStringFormats.TopLeft); // the space keeps extractors from gluing words together
                    gfx.Restore(state);
                }
        }
    }
}
