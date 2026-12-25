using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search.Scan;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Anaquel
{
    /// <summary>
    /// One searchable PDF from many page images (a scanner folder): pages in the order given, each one turned upright when it was scanned sideways or
    /// upside down, recompressed to JPEG so the PDF is not the size of the TIFFs, and with an invisible text layer like the single-image case.
    /// </summary>
    internal sealed partial class OcrService
    {
        /// <summary>Longest side handed to the recogniser; larger scans are reduced (the picture in the PDF keeps its full size).</summary>
        const int RecogniseMaxSide = 3000;
        /// <summary>Smaller copy used only to decide the orientation.</summary>
        const int OrientationMaxSide = 1800;
        /// <summary>Common words found on a page from which its orientation is trusted without trying the others.</summary>
        const double ConfidentWords = 12;
        const int MaxImageSide = 4000;

        public sealed class ImagesOutcome
        {
            public OcrOutcome Ocr { get; set; }
            public int Rotated { get; set; }
            public int Unreadable { get; set; }
        }

        public async Task<ImagesOutcome> MakeSearchablePdfFromImagesAsync(IReadOnlyList<string> images, string target, IProgress<string> progress, CancellationToken ct,
            int? thickness = null, int? background = null, string language = null)
        {
            await _one.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var engines = Engines(language);
                if (engines.Count == 0)
                    throw new InvalidOperationException("No hay ningún idioma de OCR instalado (Configuración › OCR explica cómo instalarlos).");

                var started = System.Diagnostics.Stopwatch.StartNew();
                var staging = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    var text = new StringBuilder();
                    var outcome = new ImagesOutcome();
                    KeyValuePair<OcrLanguage, OcrEngine>? engine = null;
                    var hint = 0;
                    var document = new ScanPdfWriter();
                    var settings = _settings();
                    var mrc = MrcOptions.From(thickness ?? settings.ScanThickness, background ?? settings.ScanBackground, settings.ScanRemoveSpecks);
                    {
                        for (var i = 0; i < images.Count; i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            progress?.Report("OCR de la carpeta: imagen " + (i + 1) + " de " + images.Count + " — " + Path.GetFileName(images[i]));
                            try
                            {
                                var added = await AddImagePageAsync(document, images[i], engines, engine, hint, mrc, ct).ConfigureAwait(false);
                                if (added.Engine.HasValue) { engine = added.Engine; hint = added.Rotation; }
                                if (added.Rotation != 0) outcome.Rotated++;
                                text.AppendLine(added.Text).AppendLine();
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex) when (ex is ArgumentException || ex is OutOfMemoryException || ex is InvalidOperationException || ex is IOException || ex is System.Runtime.InteropServices.ExternalException)
                            {
                                // A damaged scan must not lose the other hundred pages
                                outcome.Unreadable++;
                                AppLog.Warn("OCR de la carpeta: «" + Path.GetFileName(images[i]) + "» no se pudo usar: " + ex.Message);
                            }
                        }
                        if (document.PageCount == 0) throw new InvalidOperationException("ninguna de las imágenes se pudo leer");
                        var pages = document.PageCount; // not readable once saved
                        document.Save(staging);
                        outcome.Ocr = new OcrOutcome { Text = text.ToString().Trim(), Language = engine?.Key.Name ?? "", Pages = pages };
                    }
                    if (File.Exists(target)) File.Delete(target);
                    File.Move(staging, target);
                    AppLog.Info("OCR de carpeta: " + outcome.Ocr.Pages + " página(s), " + outcome.Rotated + " girada(s), " + outcome.Unreadable + " ilegible(s) → " + target + " (" + started.Elapsed.TotalSeconds.ToString("0.0") + " s)");
                    return outcome;
                }
                finally { try { if (File.Exists(staging)) File.Delete(staging); } catch (IOException) { } }
            }
            finally { _one.Release(); }
        }

        sealed class AddedPage
        {
            public int Rotation;
            public string Text = "";
            public KeyValuePair<OcrLanguage, OcrEngine>? Engine;
        }

        static readonly IScanCodec Jpeg = new GdiJpegCodec();

        async Task<AddedPage> AddImagePageAsync(ScanPdfWriter document, string path, List<KeyValuePair<OcrLanguage, OcrEngine>> engines,
            KeyValuePair<OcrLanguage, OcrEngine>? engine, int hint, MrcOptions mrc, CancellationToken ct)
        {
            using (var source = new Bitmap(path))
            {

                var upright = await ReadUprightAsync(source, engines, engine, hint, ct).ConfigureAwait(false);
                var first = upright.Read;
                var rotation = upright.Rotation;
                var confident = upright.Confident;

                // The page as layers (see MrcBuilder). Its resolution is the scan's, reduced in step with the pixels when the picture was shrunk to MaxImageSide;
                // a missing or silly one (72 dpi, 0) makes the builder fit the page on an A4 sheet instead of a poster
                var sideways = rotation == 1 || rotation == 3;
                double pixelsW = sideways ? source.Height : source.Width;
                var dpi = source.HorizontalResolution;
                MrcPage page;
                using (var turned = Prepare(source, rotation, MaxImageSide))
                {
                    var rgb = ToRgb(turned);
                    page = MrcBuilder.Build(rgb, turned.Width, turned.Height, dpi >= 100 && dpi <= 1200 ? dpi * turned.Width / pixelsW : 0, mrc, Jpeg);
                }

                // The invisible text layer, from the boxes of the recogniser (which saw the page possibly smaller than the picture it now sits on)
                var words = new List<ScanWord>();
                if (first.Result != null)
                    foreach (var line in first.Result.Lines)
                        foreach (var word in line.Words)
                            words.Add(new ScanWord { Text = word.Text, X = word.BoundingRect.X, Y = word.BoundingRect.Y, Width = word.BoundingRect.Width, Height = word.BoundingRect.Height });
                document.AddPage(page, words, first.PixelWidth);
                return new AddedPage { Rotation = rotation, Text = first.Result?.Text ?? "", Engine = confident };
            }
        }

        static byte[] ToRgb(Bitmap bitmap)
        {
            var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                var rgb = new byte[bitmap.Width * bitmap.Height * 3];
                var row = new byte[Math.Abs(data.Stride)];
                for (var y = 0; y < bitmap.Height; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, bitmap.Width * 3);
                    var o = y * bitmap.Width * 3;
                    for (var x = 0; x < bitmap.Width; x++) { rgb[o + x * 3] = row[x * 3 + 2]; rgb[o + x * 3 + 1] = row[x * 3 + 1]; rgb[o + x * 3 + 2] = row[x * 3]; } // GDI+ stores B, G, R
                }
                return rgb;
            }
            finally { bitmap.UnlockBits(data); }
        }

        /// <summary>JPEG with the encoder of Windows (GDI+).</summary>
        sealed class GdiJpegCodec : IScanCodec
        {
            public byte[] EncodeJpeg(byte[] rgb, int width, int height, bool gray, int quality)
            {
                using (var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb))
                {
                    var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                    try
                    {
                        var row = new byte[Math.Abs(data.Stride)];
                        for (var y = 0; y < height; y++)
                        {
                            var o = y * width * 3;
                            for (var x = 0; x < width; x++)
                            {
                                var r = rgb[o + x * 3]; var g = rgb[o + x * 3 + 1]; var b = rgb[o + x * 3 + 2];
                                if (gray) { var v = (byte)((299 * r + 587 * g + 114 * b) / 1000); r = g = b = v; }
                                row[x * 3] = b; row[x * 3 + 1] = g; row[x * 3 + 2] = r;
                            }
                            System.Runtime.InteropServices.Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, width * 3);
                        }
                    }
                    finally { bitmap.UnlockBits(data); }
                    return OcrService.EncodeJpeg(bitmap, quality);
                }
            }
        }

        sealed class Scored
        {
            public double Score;
            /// <summary>Tokens that look like words of a written language (letters only, a natural share of vowels).</summary>
            public int Readable;
            public OcrResult Result;
            public int PixelWidth;
            public KeyValuePair<OcrLanguage, OcrEngine>? Engine;
        }

        sealed class Upright
        {
            public Scored Read;
            /// <summary>Quarter turns clockwise the picture needed to read upright (0 = as it was).</summary>
            public int Rotation;
            /// <summary>The engine, when the page really read as its language (only then is it worth keeping for the next pages).</summary>
            public KeyValuePair<OcrLanguage, OcrEngine>? Confident => Read.Score >= ConfidentWords ? Read.Engine : null;
        }

        /// <summary>
        /// Reads the picture the right way up: as it is, and only when that gives little (a sideways page gives noise) the other three turns on a smaller copy.
        /// Used for scanner folders and for scanned PDFs, whose pages can be stored sideways or upside down too.
        /// </summary>
        /// <param name="engine">The language locked by an earlier page, or null to judge by all of them.</param>
        /// <param name="hint">The turn the last well-read page needed: a document scanned sideways usually is so on every page, so that turn is tried first.</param>
        static async Task<Upright> ReadUprightAsync(Bitmap source, List<KeyValuePair<OcrLanguage, OcrEngine>> engines, KeyValuePair<OcrLanguage, OcrEngine>? engine,
            int hint, CancellationToken ct)
        {
            var first = await ScoreAsync(source, 0, RecogniseMaxSide, engines, engine, ct).ConfigureAwait(false);
            // The language is only locked after a page that really read as that language; a poor page (or a document that changes language) is judged by all of them
            if (engine.HasValue && first.Score < ConfidentWords) first = await ScoreAsync(source, 0, RecogniseMaxSide, engines, null, ct).ConfigureAwait(false);
            if (first.Score >= ConfidentWords) return new Upright { Read = first };

            if (hint != 0)
            {
                var hinted = await ScoreAsync(source, hint, RecogniseMaxSide, engines, engine, ct).ConfigureAwait(false);
                if (hinted.Score >= ConfidentWords && hinted.Score > first.Score * 2 + 4) return new Upright { Read = hinted, Rotation = hint };
            }

            var rotation = 0;
            var best = first.Score;
            var bestReadable = first.Readable;
            foreach (var turn in new[] { 1, 3, 2 }) // 90° clockwise, 90° counter-clockwise, upside down
            {
                var probe = await ScoreAsync(source, turn, OrientationMaxSide, engines, null, ct).ConfigureAwait(false);
                // Clearly better and really readable, not just different noise: a blank or photo-only page stays as it was.
                // A page with a few lines (a title, a dedication) has too few common words, so word-shaped tokens decide there.
                var byCommonWords = probe.Score >= ConfidentWords / 2 && probe.Score > best * 2 + 4;
                var byShape = probe.Readable >= 3 && probe.Readable >= bestReadable * 2 + 2 && probe.Score >= best;
                if (byCommonWords || byShape) { best = Math.Max(best, probe.Score); bestReadable = Math.Max(bestReadable, probe.Readable); rotation = turn; }
            }
            if (rotation != 0) first = await ScoreAsync(source, rotation, RecogniseMaxSide, engines, null, ct).ConfigureAwait(false);
            return new Upright { Read = first, Rotation = rotation };
        }

        /// <summary>Recognises the picture turned <paramref name="turn"/> quarter turns clockwise; the score is how many common words of the language it found.</summary>
        static async Task<Scored> ScoreAsync(Bitmap source, int turn, int maxSide, List<KeyValuePair<OcrLanguage, OcrEngine>> engines,
            KeyValuePair<OcrLanguage, OcrEngine>? fixedEngine, CancellationToken ct)
        {
            using (var prepared = Prepare(source, turn, Math.Min(maxSide, (int)OcrEngine.MaxImageDimension - 1)))
            using (var bitmap = await ToSoftwareBitmapAsync(prepared, ct).ConfigureAwait(false))
            {
                var best = new Scored { PixelWidth = bitmap.PixelWidth };
                foreach (var pair in fixedEngine.HasValue ? new[] { fixedEngine.Value } : engines.ToArray())
                {
                    var result = await pair.Value.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
                    var words = result.Lines.Sum(l => l.Words.Count);
                    var score = words == 0 ? 0 : Anaquel.Feeds.LanguageGuess.Score(result.Text, pair.Key.Name) * words;
                    if (best.Result == null || score > best.Score) { best.Score = score; best.Result = result; best.Engine = pair; }
                }
                best.Readable = best.Result == null ? 0 : best.Result.Lines.SelectMany(l => l.Words).Count(w => Anaquel.Search.Extraction.ImageFolder.LooksLikeWord(w.Text));
                return best;
            }
        }


        /// <summary>A copy turned clockwise by <paramref name="turn"/> quarters and reduced so its longest side is at most <paramref name="maxSide"/>.</summary>
        static Bitmap Prepare(Bitmap source, int turn, int maxSide)
        {
            var longest = Math.Max(source.Width, source.Height);
            var factor = longest > maxSide ? (double)maxSide / longest : 1.0;
            var w = Math.Max(1, (int)Math.Round(source.Width * factor));
            var h = Math.Max(1, (int)Math.Round(source.Height * factor));
            var copy = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            copy.SetResolution(96, 96);
            using (var g = Graphics.FromImage(copy))
            {
                g.Clear(Color.White);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(source, new Rectangle(0, 0, w, h), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel);
            }
            if (turn == 1) copy.RotateFlip(RotateFlipType.Rotate90FlipNone);
            else if (turn == 2) copy.RotateFlip(RotateFlipType.Rotate180FlipNone);
            else if (turn == 3) copy.RotateFlip(RotateFlipType.Rotate270FlipNone);
            return copy;
        }

        static byte[] EncodeJpeg(Bitmap bitmap, long quality)
        {
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using (var parameters = new EncoderParameters(1))
            using (var stream = new MemoryStream())
            {
                parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                bitmap.Save(stream, codec, parameters);
                return stream.ToArray();
            }
        }

        static async Task<SoftwareBitmap> ToSoftwareBitmapAsync(Bitmap bitmap, CancellationToken ct)
        {
            byte[] bytes;
            using (var ms = new MemoryStream())
            {
                bitmap.Save(ms, ImageFormat.Bmp);
                bytes = ms.ToArray();
            }
            using (var stream = new InMemoryRandomAccessStream())
            {
                using (var writer = new DataWriter(stream))
                {
                    writer.WriteBytes(bytes);
                    await writer.StoreAsync().AsTask(ct).ConfigureAwait(false);
                    writer.DetachStream();
                }
                stream.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
                return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(ct).ConfigureAwait(false);
            }
        }
    }
}
