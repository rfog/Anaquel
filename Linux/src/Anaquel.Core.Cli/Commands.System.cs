using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Scan;

namespace Anaquel.Core.Cli
{
    // Orders that wrap programs of the Linux desktop (Tesseract, gio, wl-paste, Spectacle…)
    internal static partial class Commands
    {
        // ---- ocr ----

        /// <summary>Gives the indexer its OCR: cached text always counts, and with --ocr scanned PDFs without text are recognised now.</summary>
        static async Task SetUpOcrAsync(Env env, Options o, CancellationToken ct)
        {
            if (!Tools.Exists("tesseract") || !Tools.Exists("pdftoppm"))
            {
                if (o.Has("ocr")) Console.Error.WriteLine("--ocr necesita «tesseract» y «pdftoppm» (poppler) en el PATH: se indexa sin OCR.");
                return;
            }
            var ocrConfig = LoadOcrConfig(env);
            var enabled = o.Has("ocr") || ocrConfig.AutoOnIndex;
            var maxPages = o.Has("ocr-max-pages") ? o.GetInt("ocr-max-pages", 60) : (ocrConfig.MaxPages > 0 ? ocrConfig.MaxPages : 60);
            var languages = await TesseractOcr.ResolveLanguagesAsync(ToTesseractLanguagesOr(o.Get("lang"), env), ct);
            if (languages.Length == 0) { Console.Error.WriteLine("Tesseract no tiene ningún idioma instalado (tesseract-data-*): se indexa sin OCR."); return; }
            ExtractionServices.Ocr = new TesseractOcr(Path.Combine(env.DataDir, "ocr-cache"), enabled, languages, maxPages);
            if (enabled) Console.WriteLine("OCR activado (" + languages + ", hasta " + maxPages + " páginas por PDF).");
        }

        // ---- trash ----

        /// <summary>Sends files to the desktop trash (freedesktop), so Dolphin can restore them; never deletes for good.</summary>
        public static async Task<int> TrashAsync(Env env, Options o, CancellationToken ct)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Faltan los ficheros a mandar a la papelera."); return 2; }
            if (!Tools.Exists("gio")) { Console.Error.WriteLine("Falta «gio» (Arch: pacman -S glib2)."); return 2; }
            var failed = 0;
            foreach (var word in o.Words)
            {
                var path = Path.GetFullPath(word);
                if (!File.Exists(path) && !Directory.Exists(path)) { Console.Error.WriteLine("No existe " + path); failed++; continue; }
                var run = await Tools.RunAsync("gio", new[] { "trash", "--", path }, TimeSpan.FromSeconds(60), ct);
                if (run.Ok) { Relations.Moved(env, new[] { new KeyValuePair<string, string>(path, path) }); Console.WriteLine("A la papelera: " + path); }
                else { Console.Error.WriteLine("No se pudo mandar a la papelera " + path + ": " + FirstLineOf(run.Error)); failed++; }
            }
            return failed == 0 ? 0 : 1;
        }

        // ---- primary (selected text) ----

        /// <summary>The text selected anywhere on screen, with no Ctrl+C: the X11/Wayland primary selection.</summary>
        public static async Task<int> PrimaryAsync(Env env, Options o, CancellationToken ct)
        {
            ToolResult run;
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) && Tools.Exists("wl-paste"))
                run = await Tools.RunAsync("wl-paste", new[] { "--primary", "--no-newline" }, TimeSpan.FromSeconds(5), ct);
            else if (Tools.Exists("xclip"))
                run = await Tools.RunAsync("xclip", new[] { "-o", "-selection", "primary" }, TimeSpan.FromSeconds(5), ct);
            else if (Tools.Exists("wl-paste"))
                run = await Tools.RunAsync("wl-paste", new[] { "--primary", "--no-newline" }, TimeSpan.FromSeconds(5), ct);
            else { Console.Error.WriteLine("Falta «wl-paste» (Wayland: pacman -S wl-clipboard) o «xclip» (X11: pacman -S xclip)."); return 2; }

            var text = run.Output ?? "";
            if (!run.Ok || string.IsNullOrWhiteSpace(text)) { Console.Error.WriteLine(run.Ok ? "No hay texto seleccionado." : "No se pudo leer la selección: " + FirstLineOf(run.Error)); return 1; }

            if (!o.Has("inbox")) { Console.Write(text); return 0; }
            Directory.CreateDirectory(env.InboxPath);
            var target = UniquePath(env.InboxPath, "seleccion-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), ".txt");
            File.WriteAllText(target, text.TrimEnd() + "\n");
            Console.WriteLine("Guardado en el Inbox: " + target);
            return 0;
        }

        // ---- screenshot ----

        /// <summary>A screenshot through Spectacle (on Wayland nothing else may capture the screen): region by default, --full for the whole screen.</summary>
        public static async Task<int> ScreenshotAsync(Env env, Options o, CancellationToken ct)
        {
            if (!Tools.Exists("spectacle")) { Console.Error.WriteLine("Falta «spectacle» (Arch: pacman -S spectacle)."); return 2; }
            var target = o.Get("out");
            if (target == null) { Directory.CreateDirectory(env.InboxPath); target = UniquePath(env.InboxPath, "captura-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), ".png"); }
            target = Path.GetFullPath(target);
            if (File.Exists(target)) { Console.Error.WriteLine("Ya existe " + target + " (no se sobrescribe)."); return 2; }

            // -b background mode (no window), -n no notification, -r region / -f full screen, -o output file
            var run = await Tools.RunAsync("spectacle", new[] { "-b", "-n", o.Has("full") ? "-f" : "-r", "-o", target }, TimeSpan.FromMinutes(2), ct);
            if (!File.Exists(target) || new FileInfo(target).Length == 0)
            {
                Console.Error.WriteLine(run.Ok ? "Captura cancelada." : "Spectacle: " + FirstLineOf(run.Error));
                return 1;
            }
            Console.WriteLine("Captura: " + target);
            return 0;
        }

        static string UniquePath(string folder, string name, string extension)
        {
            var path = Path.Combine(folder, name + extension);
            for (var i = 2; File.Exists(path); i++) path = Path.Combine(folder, name + " (" + i + ")" + extension);
            return path;
        }

        static string FirstLineOf(string text) => (text ?? "").Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "sin mensaje";

        /// <summary>«ocr CARPETA --pdf»: a folder that is almost only page images (a scanner dump) becomes ONE searchable PDF in the Inbox, as in the Windows app.</summary>
        static async Task<int> OcrFolderAsync(Env env, Options o, string folder, string languages, CancellationToken ct)
        {
            if (!o.Has("pdf")) { Console.Error.WriteLine("Una carpeta solo se convierte con --pdf (un único PDF con todas sus imágenes)."); return 2; }
            var analysis = ImageFolder.Analyze(folder, ScanPdfBuilder.ExtraImageExtensions);
            var share = (int)Math.Round(analysis.Share * 100);
            if (!analysis.LooksScanned)
            {
                Console.Error.WriteLine("«" + Path.GetFileName(folder.TrimEnd('/', '\\')) + "» no parece una carpeta de páginas escaneadas (" + share + " % de imágenes; hace falta al menos " + (int)Math.Round(ImageFolder.MinimumShare * 100) + " %).");
                return 2;
            }

            Directory.CreateDirectory(env.InboxPath);
            var name = FileNames.Sanitize(Path.GetFileName(folder.TrimEnd('/', '\\')));
            var output = o.Has("out") ? Path.GetFullPath(o.Get("out")) : UniquePath(env.InboxPath, (name.Length > 0 ? name : "Escaneo") + " - OCR", ".pdf");
            if (File.Exists(output)) { Console.Error.WriteLine("Ya existe " + output + " (no se sobrescribe)."); return 2; }

            // Text weight and background quality: the settings (same ones as Windows), overridden by --thickness / --background / --specks
            var config = LoadOcrConfig(env);
            int Pick(string flag, string[] names, int fallback)
            {
                var given = o.Get(flag);
                if (given == null) return fallback;
                var i = Array.FindIndex(names, x => x.Equals(given, StringComparison.OrdinalIgnoreCase));
                return i >= 0 ? i : int.TryParse(given, out i) && i >= 0 && i <= 2 ? i : fallback;
            }
            var scanOptions = MrcOptions.From(Pick("thickness", new[] { "thin", "normal", "bold" }, config.ScanThickness), Pick("background", new[] { "compact", "normal", "fine" }, config.ScanBackground),
                o.Has("specks") ? !string.Equals(o.Get("specks"), "off", StringComparison.OrdinalIgnoreCase) && o.Get("specks") != "0" : config.ScanRemoveSpecks);
            var builder = new ScanPdfBuilder(languages, scanOptions);
            if (!builder.HasMagick) Console.Error.WriteLine("Sin ImageMagick («magick») las páginas no se enderezan ni se recomprimen (Arch: pacman -S imagemagick).");
            var timer = Stopwatch.StartNew();
            Console.Error.WriteLine(analysis.Images.Count + " imágenes en la carpeta (" + share + " %).");
            var pages = await builder.BuildAsync(analysis.Images, output, message => Console.Error.WriteLine(message), ct);
            // A folder of pages has no single original: no link
            Console.WriteLine("PDF con texto: " + output + " (" + pages + " página(s), " + builder.Rotated + " enderezada(s), " + builder.Unreadable + " ilegible(s), " + languages + ", " + timer.Elapsed.TotalSeconds.ToString("0.0") + " s, " + new FileInfo(output).Length / 1024 + " KB)");
            return 0;
        }

        public static async Task<int> OcrAsync(Env env, Options o, CancellationToken ct)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Falta el fichero (PDF o imagen)."); return 2; }
            var path = Path.GetFullPath(o.Words[0]);
            var isFolder = Directory.Exists(path);
            if (!isFolder && !File.Exists(path)) { Console.Error.WriteLine("No existe " + path); return 2; }
            foreach (var tool in isFolder ? new[] { "tesseract" } : new[] { "tesseract", "pdftoppm" })
                if (!Tools.Exists(tool)) { Console.Error.WriteLine("Falta «" + tool + "» (Arch: pacman -S tesseract poppler)."); return 2; }

            var languages = await TesseractOcr.ResolveLanguagesAsync(ToTesseractLanguagesOr(o.Get("lang"), env), ct);
            if (languages.Length == 0) { Console.Error.WriteLine("Tesseract no tiene idiomas instalados (pacman -S tesseract-data-spa tesseract-data-eng)."); return 2; }
            if (isFolder) return await OcrFolderAsync(env, o, path, languages, ct);
            var ocr = new TesseractOcr(Path.Combine(env.DataDir, "ocr-cache"), true, languages, o.Has("max-pages") ? o.GetInt("max-pages", 0) : LoadOcrConfig(env).MaxPages);
            var timer = Stopwatch.StartNew();

            if (o.Has("pdf"))
            {
                // «--pdf» is a switch (translate and capture use it too), so the file is named with --out; without it «Name - OCR.pdf» goes to the Inbox, as in the app
                Directory.CreateDirectory(env.InboxPath);
                var output = o.Has("out") ? Path.GetFullPath(o.Get("out")) : UniquePath(env.InboxPath, FileNames.Sanitize(Path.GetFileNameWithoutExtension(path)) + " - OCR", ".pdf");
                if (File.Exists(output)) { Console.Error.WriteLine("Ya existe " + output + " (no se sobrescribe)."); return 2; }
                var pages = await ocr.MakeSearchablePdfAsync(path, output, ct);
                Relate(env, output, path, "ocr");
                Console.WriteLine("PDF con texto: " + output + " (" + pages + " página(s), " + languages + ", " + timer.Elapsed.TotalSeconds.ToString("0.0") + " s)");
                return 0;
            }

            var text = await ocr.RecogniseAsync(path, ct);
            if (o.Has("inbox"))
            {
                Directory.CreateDirectory(env.InboxPath);
                var target = UniquePath(env.InboxPath, FileNames.Sanitize(Path.GetFileNameWithoutExtension(path)) + " - OCR", ".txt");
                await File.WriteAllTextAsync(target, text.Replace("\f", "\n\n"), new UTF8Encoding(false), ct);
                Relate(env, target, path, "ocr");
                Console.WriteLine("Texto reconocido: " + target + " (" + text.Count(char.IsLetterOrDigit) + " caracteres, " + languages + ", " + timer.Elapsed.TotalSeconds.ToString("0.0") + " s)");
                return 0;
            }
            Console.Write(text.Replace("\f", "\n\n"));
            Console.Error.WriteLine("(" + text.Count(char.IsLetterOrDigit) + " caracteres, " + languages + ", " + timer.Elapsed.TotalSeconds.ToString("0.0") + " s)");
            return 0;
        }
    }
}
