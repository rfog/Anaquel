using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search.Extraction;
using Anaquel.Search.Scan;

namespace Anaquel.Core.Cli
{
    /// <summary>
    /// One searchable PDF from many page images (a scanner folder), the same recipe as the Windows app: pages in natural name order, pages scanned sideways
    /// or upside down turned upright, and every page stored as MRC layers (ink mask in CCITT G4 + small colour layer + low-resolution background, see
    /// <see cref="MrcBuilder"/>) with the words Tesseract reads as an invisible text layer. ImageMagick reads the images and encodes the JPEG layers;
    /// without it the images go to Tesseract as they are (plain PDF, no turning, no compression).
    /// </summary>
    internal sealed class ScanPdfBuilder
    {
        const int MaxImageSide = 4000;
        const int OrientationSide = 1800;
        /// <summary>Orientation confidence (Tesseract's own scale) from which its verdict is trusted.</summary>
        const double OsdConfidence = 1.5;
        /// <summary>Word confidence (0–100) from which a recognised word counts as really read.</summary>
        const double ConfidentWordScore = 70;
        /// <summary>Words below this confidence are noise, not text for the invisible layer.</summary>
        const double MinimumWordConfidence = 20;

        static readonly IDictionary<string, string> SingleThread = new Dictionary<string, string> { ["OMP_THREAD_LIMIT"] = "1" };
        static readonly string[] ExtraExtensions = { ".webp" };

        readonly string _languages;
        readonly string _magick;
        readonly MrcOptions _options;

        public int Rotated;
        public int Unreadable;

        public ScanPdfBuilder(string languages, MrcOptions options = null)
        {
            _languages = languages;
            _options = options ?? new MrcOptions();
            _magick = Tools.Find("magick");
        }

        public static string[] ExtraImageExtensions => ExtraExtensions;
        public bool HasMagick => _magick != null;

        sealed class BuiltPage
        {
            public MrcPage Page;
            public List<ScanWord> Words;
            public int ImageWidth;
        }

        public async Task<int> BuildAsync(IReadOnlyList<string> images, string output, Action<string> progress, CancellationToken ct)
        {
            var work = Path.Combine(Path.GetTempPath(), "anaquel-scan-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                if (_magick == null) return await BuildPlainAsync(images, output, work, progress, ct);

                var codec = new MagickCodec(_magick);
                var options = _options;
                var pages = new BuiltPage[images.Count];
                var done = 0;
                // A page in memory is several hundred MB while it is analysed: few at a time, however many cores there are
                var degree = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
                await Parallel.ForEachAsync(Enumerable.Range(0, images.Count), new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = ct }, async (i, token) =>
                {
                    try { pages[i] = await BuildPageAsync(images[i], i, work, codec, options, token); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        // A damaged scan must not lose the other hundred pages
                        Interlocked.Increment(ref Unreadable);
                        Console.Error.WriteLine("«" + Path.GetFileName(images[i]) + "» no se pudo usar: " + ex.Message);
                    }
                    progress?.Invoke("Páginas preparadas: " + Interlocked.Increment(ref done) + " de " + images.Count);
                });

                var writer = new ScanPdfWriter();
                foreach (var built in pages.Where(p => p != null)) writer.AddPage(built.Page, built.Words, built.ImageWidth);
                if (writer.PageCount == 0) throw new InvalidOperationException("ninguna de las imágenes se pudo leer");

                var staging = Path.Combine(work, "out.pdf");
                writer.Save(staging);
                File.Copy(staging, output, overwrite: false);
                return writer.PageCount;
            }
            finally { try { Directory.Delete(work, true); } catch (Exception) { } }
        }

        async Task<BuiltPage> BuildPageAsync(string path, int index, string work, MagickCodec codec, MrcOptions options, CancellationToken ct)
        {
            var turn = await DetectTurnAsync(path, index, work, ct);
            if (turn != 0) Interlocked.Increment(ref Rotated);

            // Upright pixels at most 4000 px wide: the layers are made from them, and Tesseract reads the very same pixels so its boxes need no conversion
            var scan = await Task.Run(() => codec.Load(path, turn, MaxImageSide), ct);
            var gray = Path.Combine(work, "g" + index + ".pgm");
            WriteGray(gray, scan);
            var run = await Tools.RunAsync("tesseract", new[] { gray, "stdout", "-l", _languages, "tsv" }, TimeSpan.FromMinutes(5), ct, SingleThread);
            try { File.Delete(gray); } catch (IOException) { }
            if (!run.Ok) throw new InvalidOperationException("tesseract: " + FirstLine(run.Error));

            var page = await Task.Run(() => MrcBuilder.Build(scan.Rgb, scan.Width, scan.Height, scan.Dpi, options, codec), ct);
            return new BuiltPage { Page = page, Words = ParseWords(run.Output), ImageWidth = scan.Width };
        }

        static void WriteGray(string path, ScanImage scan)
        {
            var n = scan.Width * scan.Height;
            var gray = new byte[n];
            for (int i = 0, j = 0; i < n; i++, j += 3) gray[i] = (byte)((299 * scan.Rgb[j] + 587 * scan.Rgb[j + 1] + 114 * scan.Rgb[j + 2]) / 1000);
            using var f = File.Create(path);
            var head = Encoding.ASCII.GetBytes("P5\n" + scan.Width + " " + scan.Height + "\n255\n");
            f.Write(head, 0, head.Length);
            f.Write(gray, 0, n);
        }

        /// <summary>Words of Tesseract's TSV output (level 5): left, top, width, height in the pixels of the image it read.</summary>
        static List<ScanWord> ParseWords(string tsv)
        {
            var words = new List<ScanWord>();
            foreach (var line in tsv.Split('\n').Skip(1))
            {
                var c = line.TrimEnd('\r').Split('\t'); // level page block par line word left top width height conf text
                if (c.Length < 12 || c[0] != "5" || string.IsNullOrWhiteSpace(c[11])) continue;
                if (!double.TryParse(c[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var confidence) || confidence < MinimumWordConfidence) continue;
                words.Add(new ScanWord
                {
                    Text = c[11],
                    X = double.Parse(c[6], CultureInfo.InvariantCulture), Y = double.Parse(c[7], CultureInfo.InvariantCulture),
                    Width = double.Parse(c[8], CultureInfo.InvariantCulture), Height = double.Parse(c[9], CultureInfo.InvariantCulture),
                });
            }
            return words;
        }

        /// <summary>Without ImageMagick: the images go to Tesseract as they are and it writes the PDF (one path per line makes a multi-page input).</summary>
        async Task<int> BuildPlainAsync(IReadOnlyList<string> images, string output, string work, Action<string> progress, CancellationToken ct)
        {
            progress?.Invoke("Reconociendo el texto de " + images.Count + " páginas…");
            var list = Path.Combine(work, "pages.txt");
            File.WriteAllLines(list, images);
            var basePath = Path.Combine(work, "out");
            var run = await Tools.RunAsync("tesseract", new[] { list, basePath, "-l", _languages, "pdf" }, TimeSpan.FromMinutes(Math.Max(10, images.Count * 2)), ct);
            if (!run.Ok || !File.Exists(basePath + ".pdf")) throw new InvalidOperationException("tesseract: " + FirstLine(run.Error));
            File.Copy(basePath + ".pdf", output, overwrite: false);
            return images.Count;
        }

        /// <summary>Degrees clockwise to turn the page so it reads upright, judged on a small grey copy.</summary>
        async Task<int> DetectTurnAsync(string path, int index, string work, CancellationToken ct)
        {
            // Grey and stretched to full contrast: yellowed paper otherwise leaves the recogniser too unsure of small print to judge the orientation
            var thumb = Path.Combine(work, "t" + index + ".png");
            var made = await Tools.RunAsync(_magick, new[] { path + "[0]", "-auto-orient", "-resize", OrientationSide + "x" + OrientationSide + ">", "-colorspace", "Gray", "-normalize", thumb }, TimeSpan.FromMinutes(2), ct);
            if (!made.Ok) throw new InvalidOperationException("magick: " + FirstLine(made.Error));
            var turn = await DetectRotationAsync(thumb, ct);
            try { File.Delete(thumb); } catch (IOException) { }
            return turn;
        }
        /// <summary>Degrees clockwise to turn the page so it reads upright: Tesseract's orientation detection, and for a page with too little text for that, the readable words each orientation gives.</summary>
        async Task<int> DetectRotationAsync(string thumb, CancellationToken ct)
        {
            var osd = await Tools.RunAsync("tesseract", new[] { thumb, "stdout", "--psm", "0" }, TimeSpan.FromMinutes(2), ct, SingleThread);
            if (osd.Ok)
            {
                var rotate = Regex.Match(osd.Output, @"Rotate:\s*(\d+)");
                var confidence = Regex.Match(osd.Output, @"Orientation confidence:\s*([\d.]+)");
                if (rotate.Success && confidence.Success && double.Parse(confidence.Groups[1].Value, CultureInfo.InvariantCulture) >= OsdConfidence)
                    return int.Parse(rotate.Groups[1].Value, CultureInfo.InvariantCulture) % 360;
            }

            // A few lines only (a title, a dedication): read it in the four orientations; the right one gives clearly more word-shaped tokens
            var best = await ReadableWordsAsync(thumb, 0, ct);
            var bestTurn = 0;
            var baseline = best;
            foreach (var turn in new[] { 90, 270, 180 })
            {
                var count = await ReadableWordsAsync(thumb, turn, ct);
                if (count >= 3 && count >= baseline * 2 + 2 && count > best) { best = count; bestTurn = turn; }
            }
            return bestTurn;
        }

        async Task<int> ReadableWordsAsync(string thumb, int turn, CancellationToken ct)
        {
            var image = thumb;
            if (turn != 0)
            {
                image = Path.Combine(Path.GetDirectoryName(thumb), Path.GetFileNameWithoutExtension(thumb) + "-r" + turn + ".png");
                var rotated = await Tools.RunAsync(_magick, new[] { thumb, "-rotate", turn.ToString(CultureInfo.InvariantCulture), image }, TimeSpan.FromMinutes(1), ct);
                if (!rotated.Ok) return 0;
            }
            // psm 11 (sparse text) finds the few lines of a title page, and unlike the default layout analysis it applies no orientation detection of its own,
            // which would make every orientation read well. The per-word confidence is what separates reading from noise: sideways text still yields
            // word-shaped fragments, but with low confidence
            var run = await Tools.RunAsync("tesseract", new[] { image, "stdout", "-l", _languages, "--psm", "11", "tsv" }, TimeSpan.FromMinutes(2), ct, SingleThread);
            if (turn != 0) { try { File.Delete(image); } catch (IOException) { } }
            if (!run.Ok) return 0;

            var count = 0;
            foreach (var line in run.Output.Split('\n').Skip(1))
            {
                var columns = line.TrimEnd('\r').Split('\t'); // level page block par line word left top width height conf text
                if (columns.Length < 12) continue;
                if (double.TryParse(columns[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var confidence) && confidence >= ConfidentWordScore && ImageFolder.LooksLikeWord(columns[11])) count++;
            }
            return count;
        }

        static string FirstLine(string text) => (text ?? "").Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "falló sin mensaje";
    }
}
