using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Feeds;
using Anaquel.Search.Extraction;
using Windows.Data.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Anaquel
{
    /// <summary>The recognised text of a file is kept here (one text file per document version) so it is never computed twice.</summary>
    internal static class OcrCache
    {
        static string Folder => Path.Combine(Config.Dir, "ocr");

        static string FileFor(string path)
        {
            var info = new FileInfo(path);
            using (var sha = SHA1.Create())
            {
                var key = path.ToUpperInvariant() + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks; // changes when the file changes
                return Path.Combine(Folder, BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key)), 0, 10).Replace("-", "") + ".txt");
            }
        }

        /// <summary>True when OCR was already tried on this version of the file (the text may be empty).</summary>
        public static bool Attempted(string path) { try { return File.Exists(FileFor(path)); } catch (IOException) { return false; } }

        public static string Read(string path)
        {
            try { var file = FileFor(path); return File.Exists(file) ? File.ReadAllText(file, Encoding.UTF8) : null; }
            catch (IOException) { return null; }
        }

        public static void Write(string path, string text)
        {
            Directory.CreateDirectory(Folder);
            var file = FileFor(path);
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(staging, text ?? "", new UTF8Encoding(false));
                if (File.Exists(file)) File.Delete(file);
                File.Move(staging, file);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }
    }

    internal sealed class OcrLanguage
    {
        public string Tag;       // es-ES
        public string Name;      // español (the name LanguageGuess uses)
        public bool Installed;

        /// <summary>It has a list of common words, so a document can be recognised as being in it; the others are only used when chosen by hand.</summary>
        public bool Detectable;

        /// <summary>One of the languages the settings offer (with an install command), as opposed to another pack that happens to be installed.</summary>
        public bool Offered;

        /// <summary>Two letters: "es" for es-ES, es-MX…</summary>
        public string Key => Tag.Substring(0, 2).ToLowerInvariant();
        public string Title => Name.Length > 0 ? char.ToUpperInvariant(Name[0]) + Name.Substring(1) : Name;
        public string Capability => "Language.OCR~~~" + Tag + "~0.0.1.0";
    }

    internal sealed class OcrOutcome
    {
        public string Text = "";
        public string Language = "";
        public int Pages;
    }

    /// <summary>
    /// Text recognition with the OCR engine of Windows (Windows.Media.Ocr): local, no extra software. The language is chosen per
    /// document among the enabled ones (Spanish, English, French) by recognising the first page with each and keeping the one whose
    /// result looks most like that language. PDF pages are drawn with Windows.Data.Pdf.
    /// </summary>
    internal sealed partial class OcrService : IOcrProvider
    {
        public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".gif" };

        static readonly OcrLanguage[] Known =
        {
            new OcrLanguage { Tag = "es-ES", Name = "español" },
            new OcrLanguage { Tag = "en-US", Name = "inglés" },
            new OcrLanguage { Tag = "fr-FR", Name = "francés" },
            new OcrLanguage { Tag = "de-DE", Name = "alemán" },
            new OcrLanguage { Tag = "it-IT", Name = "italiano" },
            new OcrLanguage { Tag = "pt-PT", Name = "portugués" },
            new OcrLanguage { Tag = "nl-NL", Name = "neerlandés" },
        };

        readonly Func<OcrSettings> _settings;
        readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1); // the engine is heavy: one document at a time

        public OcrService(Func<OcrSettings> settings) { _settings = settings; }

        /// <summary>
        /// The languages the settings offer (Spanish, English, French, German, Italian, Portuguese, Dutch) with whether their OCR pack is installed in this Windows,
        /// followed by any other pack that is installed (Polish, Japanese…): those cannot be told apart by their common words, so they are only used when chosen
        /// by hand with «OCR en un idioma concreto».
        /// </summary>
        public static List<OcrLanguage> Languages()
        {
            var installed = new List<string>();
            try { installed = OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList(); }
            catch (Exception ex) { AppLog.Warn("OCR: no se pudieron listar los idiomas", ex); }

            var list = Known.Select(k => new OcrLanguage
            {
                Tag = k.Tag, Name = k.Name, Offered = true, Detectable = LanguageGuess.Supports(k.Name),
                Installed = installed.Any(t => t.StartsWith(k.Key, StringComparison.OrdinalIgnoreCase)),
            }).ToList();

            foreach (var tag in installed)
            {
                if (tag.Length < 2 || list.Any(l => tag.StartsWith(l.Key, StringComparison.OrdinalIgnoreCase))) continue;
                string name;
                try { name = new Language(tag).DisplayName.ToLowerInvariant(); } catch (Exception) { name = tag; }
                list.Add(new OcrLanguage { Tag = tag, Name = name, Installed = true });
            }
            return list;
        }

        /// <summary>The engines to try: the active languages (at most <see cref="OcrSettings.MaxActive"/>), or only <paramref name="forcedKey"/> when a language was chosen by hand.</summary>
        List<KeyValuePair<OcrLanguage, OcrEngine>> Engines(string forcedKey = null)
        {
            var wanted = forcedKey != null ? new List<string> { forcedKey } : _settings().ActiveKeys();
            var engines = new List<KeyValuePair<OcrLanguage, OcrEngine>>();
            foreach (var language in Languages().Where(l => l.Installed && wanted.Contains(l.Key)))
            {
                var engine = OcrEngine.AvailableRecognizerLanguages.Where(l => l.LanguageTag.StartsWith(language.Key, StringComparison.OrdinalIgnoreCase))
                    .Select(l => OcrEngine.TryCreateFromLanguage(l)).FirstOrDefault(e => e != null);
                if (engine != null) engines.Add(new KeyValuePair<OcrLanguage, OcrEngine>(language, engine));
            }
            return engines;
        }

        static InvalidOperationException NoEngine(string forcedKey) => new InvalidOperationException(forcedKey != null
            ? "El idioma elegido no está instalado en Windows (Configuración › OCR explica cómo instalarlo)."
            : "No hay ningún idioma de OCR activo e instalado (Configuración › OCR explica cómo elegirlos e instalarlos).");

        public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());
        public static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

        // ---- IOcrProvider: used by the indexer for PDFs without text ----

        public string GetText(string path)
        {
            var cached = OcrCache.Read(path);
            if (cached != null) return cached.Length == 0 ? null : cached;
            if (!_settings().AutoOnIndex) return null;

            try
            {
                var outcome = Task.Run(() => RecognizeAsync(path, null, CancellationToken.None)).GetAwaiter().GetResult();
                return outcome.Text.Length == 0 ? null : outcome.Text;
            }
            catch (Exception ex)
            {
                AppLog.Warn("OCR al indexar: " + path + ": " + ex.Message);
                return null;
            }
        }

        public bool CanProvide(string path)
        {
            var cached = OcrCache.Read(path);
            if (cached != null) return cached.Length > 0;
            return _settings().AutoOnIndex;
        }

        // ---- Recognition ----

        /// <param name="language">Two-letter key of a language chosen by hand; null = the active ones, told apart by the first page.</param>
        public async Task<OcrOutcome> RecognizeAsync(string path, IProgress<string> progress, CancellationToken ct, string language = null)
        {
            await _one.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var engines = Engines(language);
                if (engines.Count == 0) throw NoEngine(language);

                var name = Path.GetFileName(path);
                var started = System.Diagnostics.Stopwatch.StartNew();
                var outcome = IsPdf(path) ? await RecognizePdfAsync(path, name, engines, progress, ct).ConfigureAwait(false)
                                          : await RecognizeImageAsync(path, engines, ct).ConfigureAwait(false);
                OcrCache.Write(path, outcome.Text);
                AppLog.Info("OCR «" + name + "»: " + outcome.Pages + " página(s), idioma " + outcome.Language + ", " + outcome.Text.Length + " caracteres (" + started.Elapsed.TotalSeconds.ToString("0.0") + " s)");
                return outcome;
            }
            finally { _one.Release(); }
        }

        async Task<OcrOutcome> RecognizeImageAsync(string path, List<KeyValuePair<OcrLanguage, OcrEngine>> engines, CancellationToken ct)
        {
            var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct).ConfigureAwait(false);
            using (var stream = await file.OpenAsync(FileAccessMode.Read).AsTask(ct).ConfigureAwait(false))
            {
                var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
                using (var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(ct).ConfigureAwait(false))
                {
                    var (language, text) = await PickLanguageAsync(engines, bitmap, ct).ConfigureAwait(false);
                    return new OcrOutcome { Text = text.Trim(), Language = language.Name, Pages = 1 };
                }
            }
        }

        async Task<OcrOutcome> RecognizePdfAsync(string path, string name, List<KeyValuePair<OcrLanguage, OcrEngine>> engines, IProgress<string> progress, CancellationToken ct)
        {
            var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct).ConfigureAwait(false);
            var pdf = await PdfDocument.LoadFromFileAsync(file).AsTask(ct).ConfigureAwait(false);
            var total = (int)pdf.PageCount;
            var limit = _settings().MaxPages;
            if (limit > 0 && limit < total) total = limit;

            var text = new StringBuilder();
            KeyValuePair<OcrLanguage, OcrEngine>? engine = null;
            OcrLanguage chosen = null;
            int hint = 0, turned = 0;
            for (var i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report("OCR «" + name + "»: página " + (i + 1) + " de " + total);
                using (var page = pdf.GetPage((uint)i))
                using (var picture = await RenderPageAsync(page, ct).ConfigureAwait(false))
                {
                    // Scans are often stored sideways or upside down: read each page the right way up
                    var read = await ReadUprightAsync(picture, engines, engine, hint, ct).ConfigureAwait(false);
                    if (read.Confident.HasValue) { engine = read.Confident; hint = read.Rotation; }
                    if (chosen == null || read.Confident.HasValue) chosen = read.Read.Engine?.Key;
                    if (read.Rotation != 0) turned++;
                    text.AppendLine(read.Read.Result?.Text ?? "").AppendLine();
                }
            }
            if (turned > 0) AppLog.Info("OCR «" + name + "»: " + turned + " página(s) estaban de lado o boca abajo; se han leído giradas");
            return new OcrOutcome { Text = text.ToString().Trim(), Language = chosen?.Name ?? "", Pages = total };
        }

        /// <summary>Recognises the bitmap with every engine and keeps the language whose text looks most like that language.</summary>
        static async Task<(OcrLanguage, string)> PickLanguageAsync(List<KeyValuePair<OcrLanguage, OcrEngine>> engines, SoftwareBitmap bitmap, CancellationToken ct)
        {
            if (engines.Count == 1)
            {
                var only = await engines[0].Value.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
                return (engines[0].Key, only.Text);
            }

            OcrLanguage best = engines[0].Key;
            var bestText = "";
            var bestScore = -1.0;
            foreach (var pair in engines)
            {
                var result = await pair.Value.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
                var score = LanguageGuess.Score(result.Text, pair.Key.Name);
                if (score > bestScore) { best = pair.Key; bestText = result.Text; bestScore = score; }
            }
            return (best, bestText);
        }
    }
}
