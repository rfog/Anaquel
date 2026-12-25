using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Feeds;
using PuppeteerSharp;
using PuppeteerSharp.Media;

namespace Anaquel.Core.Cli
{
    /// <summary>
    /// HTML → PDF with a Chromium-family browser in headless mode, driven through DevTools (the same Page.printToPDF the Windows app uses through
    /// WebView2): header with the article URL and footer with the creation date and «n de total». Scripts are off, because feed HTML is third-party.
    /// </summary>
    internal sealed class PdfRenderer : IAsyncDisposable
    {
        const double MillimetresPerInch = 25.4;
        static readonly string[] Candidates = { "chromium", "chromium-browser", "google-chrome-stable", "google-chrome", "microsoft-edge-stable", "microsoft-edge", "brave-browser", "vivaldi" };

        readonly Env _env;
        IBrowser _browser;

        public PdfRenderer(Env env) { _env = env; }

        /// <summary>ANAQUEL_BROWSER, or the first Chromium, Chrome, Edge, Brave or Vivaldi on the PATH; null when there is none.</summary>
        public static string FindBrowser()
        {
            var chosen = Environment.GetEnvironmentVariable("ANAQUEL_BROWSER");
            if (!string.IsNullOrWhiteSpace(chosen)) return File.Exists(chosen) ? chosen : Tools.Find(chosen);
            return Candidates.Select(Tools.Find).FirstOrDefault(p => p != null);
        }

        async Task<IBrowser> EnsureBrowserAsync()
        {
            if (_browser != null) return _browser;
            var path = FindBrowser() ?? throw new InvalidOperationException("No hay un navegador Chromium para generar PDF: instala «chromium» (pacman -S chromium) o fija ANAQUEL_BROWSER con la ruta de Chrome o Edge.");

            // Its own profile folder, so a running browser of the user is never touched
            var profile = Path.Combine(_env.DataDir, "browser-profile");
            Directory.CreateDirectory(profile);
            _browser = await Puppeteer.LaunchAsync(new LaunchOptions
            {
                Headless = true,
                ExecutablePath = path,
                UserDataDir = profile,
                Args = new[] { "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--hide-scrollbars" },
            });
            return _browser;
        }

        /// <param name="headerText">Shown in the page header (the article URL); the footer carries creation date and «n de total».</param>
        public async Task RenderAsync(string html, string outputPath, PdfProfile profile, string headerText, CancellationToken ct)
        {
            var temp = Path.Combine(_env.DataDir, "temp");
            Directory.CreateDirectory(temp);
            var htmlPath = Path.Combine(temp, "render-" + Guid.NewGuid().ToString("N") + ".html");
            var staging = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPath)), "~" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await File.WriteAllTextAsync(htmlPath, html, new UTF8Encoding(false), ct);
                var browser = await EnsureBrowserAsync();
                await using var page = await browser.NewPageAsync();
                await page.SetJavaScriptEnabledAsync(false);
                await page.GoToAsync(new Uri(htmlPath).AbsoluteUri, new NavigationOptions { WaitUntil = new[] { WaitUntilNavigation.Load }, Timeout = 60_000 });

                var options = new PdfOptions
                {
                    PrintBackground = profile.PrintBackgrounds,
                    Scale = (decimal)profile.Scale,
                    Width = Mm(profile.PageWidthMm),
                    Height = Mm(profile.PageHeightMm),
                    MarginOptions = new MarginOptions { Top = Mm(profile.MarginTopMm), Bottom = Mm(profile.MarginBottomMm), Left = Mm(profile.MarginLeftMm), Right = Mm(profile.MarginRightMm) },
                };
                if (profile.ShowHeaderFooter)
                {
                    options.DisplayHeaderFooter = true;
                    options.HeaderTemplate = "<div style=\"" + TemplateStyle(profile) + "\">" + WebUtility.HtmlEncode(headerText ?? "") + "</div>";
                    options.FooterTemplate = BuildFooterTemplate(profile, DateTimeOffset.Now);
                }

                await page.PdfAsync(staging, options);
                File.Move(staging, outputPath); // printed to a private temp file and moved in one step: the destination never shows a partial PDF
            }
            finally
            {
                TryDelete(htmlPath);
                TryDelete(staging);
            }
        }

        static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture) + "mm";

        static string BuildFooterTemplate(PdfProfile profile, DateTimeOffset created)
        {
            var date = created.ToString("d MMMM yyyy, HH:mm", new CultureInfo("es-ES"));
            return "<div style=\"" + TemplateStyle(profile) + "display:flex;justify-content:space-between;\">" +
                   "<span>Creado el " + WebUtility.HtmlEncode(date) + "</span>" +
                   "<span><span class=\"pageNumber\"></span> de <span class=\"totalPages\"></span></span></div>";
        }

        // Header/footer templates render outside the page body: no inherited CSS and an unset font size makes the text invisible
        static string TemplateStyle(PdfProfile profile) =>
            "width:100%;box-sizing:border-box;font-family:'Segoe UI','DejaVu Sans',Arial,sans-serif;font-size:8px;color:#5e6b7a;" +
            "white-space:nowrap;overflow:hidden;text-overflow:ellipsis;-webkit-print-color-adjust:exact;" +
            string.Format(CultureInfo.InvariantCulture, "padding:0 {0}mm 0 {1}mm;", profile.MarginRightMm, profile.MarginLeftMm);

        static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } }

        public async ValueTask DisposeAsync()
        {
            if (_browser != null) { try { await _browser.CloseAsync(); } catch (Exception) { } _browser.Dispose(); }
        }
    }

    /// <summary>The article stylesheets: the built-in ones are copied to {datos}/css the first time (later edits are never overwritten), plus an optional extra one on top.</summary>
    internal static class ArticleCss
    {
        public static string Folder(Env env) => Path.Combine(env.DataDir, "css");

        /// <summary>Where the user's own stylesheets live: the shared folder when this computer shares settings, the local one otherwise (created if missing).</summary>
        public static string CustomFolder(Env env)
        {
            EnsureBuiltIn(env);
            var shared = string.IsNullOrWhiteSpace(env.Machine.SharedFolder) ? null : Path.Combine(env.Machine.SharedFolder, "css");
            if (shared != null) { try { Directory.CreateDirectory(shared); return shared; } catch (IOException) { } }
            return Folder(env);
        }

        static void EnsureBuiltIn(Env env)
        {
            Directory.CreateDirectory(Folder(env));
            var assembly = Assembly.GetExecutingAssembly();
            foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Anaquel.Assets.css.", StringComparison.Ordinal) && n.EndsWith(".css", StringComparison.OrdinalIgnoreCase)))
            {
                var target = Path.Combine(Folder(env), resource.Substring("Anaquel.Assets.css.".Length));
                if (File.Exists(target)) continue;
                using var stream = assembly.GetManifestResourceStream(resource);
                using var output = File.Create(target);
                stream.CopyTo(output);
            }
        }

        /// <summary>Every stylesheet that can be chosen: the local folder and, with shared settings, the shared one (a name in both is listed once).</summary>
        public static List<string> List(Env env)
        {
            EnsureBuiltIn(env);
            var names = new HashSet<string>(Directory.GetFiles(Folder(env), "*.css").Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
            var shared = string.IsNullOrWhiteSpace(env.Machine.SharedFolder) ? null : Path.Combine(env.Machine.SharedFolder, "css");
            try { if (shared != null && Directory.Exists(shared)) foreach (var file in Directory.GetFiles(shared, "*.css")) names.Add(Path.GetFileName(file)); }
            catch (IOException) { }
            return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static string Read(Env env, string file)
        {
            var name = Path.GetFileName(file ?? "");
            var shared = string.IsNullOrWhiteSpace(env.Machine.SharedFolder) ? null : Path.Combine(env.Machine.SharedFolder, "css");
            // A shared copy wins over a local one, except for the built-in sheets (only local)
            if (shared != null && !new[] { "default.css", "reader.css" }.Contains(name, StringComparer.OrdinalIgnoreCase) && File.Exists(Path.Combine(shared, name))) return File.ReadAllText(Path.Combine(shared, name));
            var local = Path.Combine(Folder(env), name);
            return File.Exists(local) ? File.ReadAllText(local) : "";
        }

        /// <summary>The profile's stylesheet followed by the extra one, so the extra rules win.</summary>
        public static string Load(Env env, PdfProfile profile, string extraFile)
        {
            EnsureBuiltIn(env);
            var css = Read(env, profile.CssFile);
            if (!string.IsNullOrWhiteSpace(extraFile))
            {
                var extra = Read(env, extraFile);
                if (extra.Length > 0) css += "\n/* extra: " + extraFile + " */\n" + extra;
            }
            return css;
        }
    }
}
