using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search.Extraction;

namespace Anaquel.Core.Cli
{
    /// <summary>
    /// OCR with the system's Tesseract. PDFs are rasterised with pdftoppm (poppler) page by page; images go straight in.
    /// Recognised text is cached by path+size+date, so an index pass never runs OCR twice on the same file (an empty cache file means «tried, nothing»).
    /// </summary>
    internal sealed class TesseractOcr : IOcrProvider
    {
        static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".webp", ".gif" };
        static readonly IDictionary<string, string> SingleThread = new Dictionary<string, string> { ["OMP_THREAD_LIMIT"] = "1" };

        readonly string _cacheDir;
        readonly bool _enabled;
        readonly int _maxPages;
        readonly int _dpi;

        public string Languages { get; }

        public TesseractOcr(string cacheDir, bool enabled, string languages, int maxPages, int dpi = 300)
        {
            _cacheDir = cacheDir;
            _enabled = enabled;
            _maxPages = maxPages;
            _dpi = dpi;
            Languages = languages;
        }

        public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        /// <summary>The wanted languages (default spa+eng+fra) that are actually installed; Tesseract refuses the whole run over one missing pack.</summary>
        public static async Task<string> ResolveLanguagesAsync(string wanted, CancellationToken ct)
        {
            var listed = await Tools.RunAsync("tesseract", new[] { "--list-langs" }, TimeSpan.FromSeconds(20), ct);
            var installed = new HashSet<string>(listed.Output.Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0));
            var chosen = (string.IsNullOrWhiteSpace(wanted) ? "spa+eng+fra" : wanted).Split('+').Where(installed.Contains).ToList();
            return chosen.Count == 0 ? (installed.Contains("eng") ? "eng" : "") : string.Join("+", chosen);
        }

        // ---- IOcrProvider (called by the indexer, synchronously) ----

        public bool CanProvide(string path)
        {
            var cached = CachePath(path);
            return File.Exists(cached) ? new FileInfo(cached).Length > 0 : _enabled;
        }

        public string GetText(string path)
        {
            var cached = CachePath(path);
            if (File.Exists(cached)) { var text = File.ReadAllText(cached); return string.IsNullOrWhiteSpace(text) ? null : text; }
            if (!_enabled) return null;
            try
            {
                var text = RecogniseAsync(path, CancellationToken.None).GetAwaiter().GetResult();
                Directory.CreateDirectory(_cacheDir);
                File.WriteAllText(cached, text ?? "");
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
            catch (Exception) { return null; }
        }

        string CachePath(string path)
        {
            var info = new FileInfo(path);
            var key = path + "|" + (info.Exists ? info.Length : 0) + "|" + (info.Exists ? info.LastWriteTimeUtc.Ticks : 0) + "|" + Languages;
            using var sha = SHA1.Create();
            return Path.Combine(_cacheDir, Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))) + ".txt");
        }

        // ---- recognition ----

        /// <summary>The text of an image or of every page of a PDF (up to the page limit), pages separated by a form feed like Tesseract does.</summary>
        public async Task<string> RecogniseAsync(string path, CancellationToken ct)
        {
            if (IsImage(path)) return (await TextOfImageAsync(path, ct)) ?? "";

            var work = NewWorkDir();
            try
            {
                var pages = await RasterisePdfAsync(path, work, ct);
                var texts = new string[pages.Count];
                var degree = Math.Max(1, Environment.ProcessorCount / 2);
                await Parallel.ForEachAsync(Enumerable.Range(0, pages.Count), new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = ct },
                    async (i, token) => texts[i] = await TextOfImageAsync(pages[i], token) ?? "");
                return string.Join("\f", texts);
            }
            finally { TryDelete(work); }
        }

        /// <summary>Writes a PDF that looks like the original with the recognised text underneath (so it can be searched and selected).</summary>
        public async Task<int> MakeSearchablePdfAsync(string path, string output, CancellationToken ct)
        {
            var work = NewWorkDir();
            try
            {
                var images = IsImage(path) ? new List<string> { path } : await RasterisePdfAsync(path, work, ct);
                if (images.Count == 0) throw new InvalidOperationException("No se pudo leer ninguna página.");

                // One image path per line: Tesseract reads that as a multi-page input and writes a single PDF
                var list = Path.Combine(work, "pages.txt");
                File.WriteAllLines(list, images);
                var basePath = Path.Combine(work, "out");
                var run = await Tools.RunAsync("tesseract", new[] { list, basePath, "-l", Languages, "pdf" }, TimeSpan.FromMinutes(Math.Max(5, images.Count * 2)), ct);
                if (!run.Ok || !File.Exists(basePath + ".pdf")) throw new InvalidOperationException("tesseract: " + FirstLine(run.Error));
                File.Copy(basePath + ".pdf", output, overwrite: false);
                return images.Count;
            }
            finally { TryDelete(work); }
        }

        async Task<List<string>> RasterisePdfAsync(string pdf, string work, CancellationToken ct)
        {
            var args = new List<string> { "-r", _dpi.ToString(), "-gray", "-png" };
            if (_maxPages > 0) { args.Add("-l"); args.Add(_maxPages.ToString()); }
            args.Add(pdf);
            args.Add(Path.Combine(work, "p"));
            var run = await Tools.RunAsync("pdftoppm", args, TimeSpan.FromMinutes(10), ct);
            if (!run.Ok) throw new InvalidOperationException("pdftoppm: " + FirstLine(run.Error));
            return Directory.GetFiles(work, "p-*.png").OrderBy(f => f, StringComparer.Ordinal).ToList();
        }

        async Task<string> TextOfImageAsync(string image, CancellationToken ct)
        {
            var run = await Tools.RunAsync("tesseract", new[] { image, "stdout", "-l", Languages }, TimeSpan.FromMinutes(3), ct, SingleThread);
            if (!run.Ok) throw new InvalidOperationException("tesseract: " + FirstLine(run.Error));
            return run.Output;
        }

        static string NewWorkDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "anaquel-ocr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void TryDelete(string dir) { try { Directory.Delete(dir, true); } catch { } }

        static string FirstLine(string text) => (text ?? "").Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "falló sin mensaje";
    }
}
