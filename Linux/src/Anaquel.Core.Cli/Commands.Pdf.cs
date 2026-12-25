using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Feeds;
using Anaquel.Search;
using Anaquel.Search.Extraction;

namespace Anaquel.Core.Cli
{
    // PDF output: feed articles, any document, captured web pages and translations
    internal static partial class Commands
    {
        /// <summary>A string setting of the config (the shared file when there is one, else config.json).</summary>
        static bool ConfigFlag(Env env, string property)
        {
            var node = LoadConfigNode(env);
            return node[property] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        }

        static string ConfigString(Env env, string property, string fallback)
        {
            var file = RulesStore.SharedFile(env) ?? Path.Combine(env.DataDir, "config.json");
            if (!File.Exists(file)) return fallback;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                return doc.RootElement.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : fallback;
            }
            catch (JsonException) { return fallback; }
        }

        /// <summary>The profile (A4, A5 lectura…) asked for with --profile or chosen in the config, and the stylesheet it uses.</summary>
        static bool TryPdfSetup(Env env, Options o, out PdfProfile profile, out string css)
        {
            var wanted = o.Get("profile") ?? ConfigString(env, "FeedProfile", "A4");
            var profiles = PdfProfile.Defaults();
            profile = profiles.FirstOrDefault(p => string.Equals(p.Name, wanted, StringComparison.OrdinalIgnoreCase));
            css = null;
            if (profile == null) { Console.Error.WriteLine("Perfil «" + wanted + "» desconocido. Los hay: " + string.Join(", ", profiles.Select(p => "«" + p.Name + "»"))); return false; }
            css = ArticleCss.Load(env, profile, o.Get("css") ?? ConfigString(env, "FeedCustomCss", ""));
            return true;
        }

        static string PdfTarget(Env env, Options o, string baseName, bool feedFolder = false)
        {
            if (o.Has("out")) return Path.GetFullPath(o.Get("out"));
            // Feed PDFs may have their own folder (FeedPdfFolder); documents and translations always go to the Inbox, as in the app
            var folder = feedFolder ? PathAlias.Resolve(ConfigString(env, "FeedPdfFolder", ""), env.Machine.Roots) : "";
            if (folder.Length == 0 || !Directory.Exists(folder)) folder = env.InboxPath;
            Directory.CreateDirectory(folder);
            return UniquePath(folder, FileNames.Sanitize(baseName), ".pdf");
        }

        static async Task RenderEntryAsync(Env env, PdfRenderer renderer, FeedEntry entry, PdfProfile profile, string css, string target, string header, CancellationToken ct)
        {
            Say("Creando el PDF (" + profile.Name + ")…");
            var timer = System.Diagnostics.Stopwatch.StartNew();
            await renderer.RenderAsync(ArticleHtmlBuilder.Build(entry, css), target, profile, header, ct);
            Console.WriteLine("PDF: " + target + "  (" + (new FileInfo(target).Length / 1024) + " KB, " + timer.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s)");
        }

        // ---- feeds pdf ----

        static async Task<int> FeedsPdfAsync(Env env, Options o, List<string> args, CancellationToken ct)
        {
            if (args.Count != 2) { Console.Error.WriteLine("Uso: feeds pdf NOMBRE_FUENTE CÓDIGO [--full] [--profile A4|\"A5 lectura\"] [--css ESTILO.css] [--out FICHERO.pdf]"); return 2; }
            if (!TryPdfSetup(env, o, out var profile, out var css)) return 2;
            var entry = await FindEntryAsync(env, args[0], args[1], ct);
            if (entry == null) return 2;
            if (o.Has("full"))
            {
                using var http = NewFeedHttp();
                entry = entry.WithContent((await new FullArticleFetcher(http).FetchPageAsync(entry.Link, ct)).Html);
            }
            else entry = entry.WithContent(FullArticleFetcher.Sanitize(entry.ContentHtml ?? "", entry.Link));

            await using var renderer = new PdfRenderer(env);
            await RenderEntryAsync(env, renderer, entry, profile, css, PdfTarget(env, o, ArticleHtmlBuilder.SuggestFileName(entry), feedFolder: true), entry.Link, ct);

            // Making a PDF counts as having read it, as in the app
            var state = OpenReadState(env);
            state.MarkRead(entry.Id);
            state.Save();
            return 0;
        }

        // ---- feeds html ----

        /// <summary>The entry as the page the PDF is made from (with the chosen style), printed for the preview or, with --inbox, saved as an .html file in the Inbox (the «favourite» of the Windows app).</summary>
        static async Task<int> FeedsHtmlAsync(Env env, Options o, List<string> args, CancellationToken ct)
        {
            if (args.Count != 2) { Console.Error.WriteLine("Uso: feeds html NOMBRE_FUENTE CÓDIGO [--full] [--css ESTILO.css] [--inbox]"); return 2; }
            if (!TryPdfSetup(env, o, out _, out var css)) return 2;
            var entry = await FindEntryAsync(env, args[0], args[1], ct);
            if (entry == null) return 2;
            if (o.Has("full"))
            {
                using var http = NewFeedHttp();
                entry = entry.WithContent((await new FullArticleFetcher(http).FetchPageAsync(entry.Link, ct)).Html);
            }
            else entry = entry.WithContent(FullArticleFetcher.Sanitize(entry.ContentHtml ?? "", entry.Link));

            var html = ArticleHtmlBuilder.Build(entry, css);
            // The original address as base, so the images and relative links of the article still resolve
            if (!string.IsNullOrEmpty(entry.Link) && html.IndexOf("<base", StringComparison.OrdinalIgnoreCase) < 0)
            {
                var head = html.IndexOf("<head>", StringComparison.OrdinalIgnoreCase);
                if (head >= 0) html = html.Insert(head + 6, "<base href=\"" + WebUtility.HtmlEncode(entry.Link) + "\">");
            }
            if (!o.Has("inbox")) { Console.Write(html); return 0; }

            Directory.CreateDirectory(env.InboxPath);
            var target = UniquePath(env.InboxPath, FileNames.Sanitize(ArticleHtmlBuilder.SuggestFileName(entry)), ".html");
            var staging = Path.Combine(env.InboxPath, "~" + Guid.NewGuid().ToString("N") + ".tmp");
            await File.WriteAllTextAsync(staging, html, new UTF8Encoding(false), ct);
            File.Move(staging, target);
            Console.WriteLine("Guardado en el Inbox: " + target);
            return 0;
        }

        // ---- pdf (any document) ----

        public static async Task<int> PdfAsync(Env env, Options o, CancellationToken ct)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Faltan los ficheros: pdf FICHERO… [--profile A4|\"A5 lectura\"] [--css ESTILO.css]"); return 2; }
            if (!TryPdfSetup(env, o, out var profile, out var css)) return 2;

            var failed = 0;
            await using var renderer = new PdfRenderer(env);
            foreach (var word in o.Words)
            {
                var path = Path.GetFullPath(word);
                var name = Path.GetFileName(path);
                try
                {
                    if (string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine(name + ": ya es un PDF"); failed++; continue; }
                    if (ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
                    {
                        var image = "<p><img src=\"" + WebUtility.HtmlEncode(new Uri(path).AbsoluteUri) + "\" style=\"max-width:100%\"></p>";
                        var entry = new FeedEntry(path, Path.GetFileNameWithoutExtension(path), "", File.GetLastWriteTime(path), null, image, "Documento");
                        await RenderEntryAsync(env, renderer, entry, profile, css, PdfTarget(env, o, Path.GetFileNameWithoutExtension(path)), name, ct);
                        continue;
                    }
                    var document = DocumentEntry(path, out var problem);
                    if (document == null) { Console.Error.WriteLine(name + ": " + problem); failed++; continue; }
                    await RenderEntryAsync(env, renderer, document, profile, css, PdfTarget(env, o, Path.GetFileNameWithoutExtension(path)), name, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Console.Error.WriteLine(name + ": " + ex.Message); failed++; }
            }
            return failed == 0 ? 0 : 1;
        }

        // ---- capture (web page → PDF and/or Markdown) ----

        public static async Task<int> CaptureAsync(Env env, Options o, CancellationToken ct)
        {
            if (o.Words.Count != 1 || !Uri.TryCreate(o.Words[0], UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            { Console.Error.WriteLine("Uso: capture https://dirección/de/la/página [--pdf] [--md]   (sin opciones, las dos cosas)"); return 2; }
            var wantPdf = o.Has("pdf") || !o.Has("md");
            var wantMd = o.Has("md") || !o.Has("pdf");
            PdfProfile profile = null; string css = null;
            if (wantPdf && !TryPdfSetup(env, o, out profile, out css)) return 2;

            Say("Descargando la página…");
            using var http = NewFeedHttp();
            var article = await new FullArticleFetcher(http).FetchPageAsync(uri.AbsoluteUri, ct);
            var title = string.IsNullOrWhiteSpace(article.Title) ? uri.Host : article.Title.Trim();
            var entry = new FeedEntry(uri.AbsoluteUri, title, uri.AbsoluteUri, article.Published.HasValue ? new DateTimeOffset(article.Published.Value) : (DateTimeOffset?)null, article.Author, article.Html, article.SiteName ?? "Web");

            Directory.CreateDirectory(env.InboxPath);
            var baseName = FileNames.Sanitize(ArticleHtmlBuilder.SuggestFileName(entry));
            var chosen = baseName; // one name for both files, free for both
            for (var n = 2; File.Exists(Path.Combine(env.InboxPath, chosen + ".pdf")) || File.Exists(Path.Combine(env.InboxPath, chosen + ".md")); n++) chosen = baseName + " (" + n + ")";

            if (wantPdf)
            {
                await using var renderer = new PdfRenderer(env);
                await RenderEntryAsync(env, renderer, entry, profile, css, Path.Combine(env.InboxPath, chosen + ".pdf"), uri.AbsoluteUri, ct);
            }
            if (wantMd)
            {
                var target = Path.Combine(env.InboxPath, chosen + ".md");
                await File.WriteAllTextAsync(target, MarkdownExport.FromArticle(article, uri.AbsoluteUri), new UTF8Encoding(false), ct);
                Console.WriteLine("Markdown: " + target);
            }
            return 0;
        }
    }
}
