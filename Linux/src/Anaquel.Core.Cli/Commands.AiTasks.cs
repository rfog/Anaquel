using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Ai;
using Anaquel.Feeds;
using Anaquel.Search;
using Anaquel.Search.Extraction;

namespace Anaquel.Core.Cli
{
    // Summaries, translations and «ask your documents»: the Windows app's logic over the model chosen with «ai set»
    internal static partial class Commands
    {
        static readonly string[] HtmlExtensions = { ".html", ".htm", ".xhtml" };
        static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".webp", ".gif" };

        static void Say(string message) => Console.Error.WriteLine("  " + message);

        /// <summary>The file the last SaveOrPrint wrote, so the caller can record where it came from.</summary>
        [ThreadStatic] static string _lastSaved;

        /// <summary>Plain text paragraphs as HTML, which is what the summariser and the translator take.</summary>
        static string TextToHtml(string text) =>
            string.Join("\n", text.Replace("\r\n", "\n").Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => "<p>" + WebUtility.HtmlEncode(p.Trim()).Replace("\n", "<br>") + "</p>"));

        /// <summary>The document as a feed entry (what both AI features work on), or null with a reason.</summary>
        static FeedEntry DocumentEntry(string path, out string problem)
        {
            problem = null;
            var name = Path.GetFileName(path);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (!File.Exists(path)) { problem = "no existe"; return null; }
            if (ImageExtensions.Contains(ext)) { problem = "una imagen no tiene texto (usa antes «ocr»)"; return null; }

            string body;
            if (HtmlExtensions.Contains(ext)) body = FullArticleFetcher.Sanitize(File.ReadAllText(path), new Uri(Path.GetFullPath(path)).AbsoluteUri);
            else
            {
                var registry = LinuxExtractors.Create();
                var text = registry.TryGet(ext, out var extractor) ? extractor.ExtractFile(path) : null;
                if (string.IsNullOrWhiteSpace(text)) { problem = "no se pudo sacar texto (¿escaneado? usa antes «ocr»)"; return null; }
                body = TextToHtml(text);
            }
            return new FeedEntry(path, Path.GetFileNameWithoutExtension(path), new Uri(Path.GetFullPath(path)).AbsoluteUri, File.GetLastWriteTime(path), null, body, "Documento");
        }

        static async Task<int> SaveOrPrintAsync(Env env, Options o, string markdown, string baseName)
        {
            if (!o.Has("inbox")) { Console.Write(markdown); return 0; }
            Directory.CreateDirectory(env.InboxPath);
            var target = UniquePath(env.InboxPath, FileNames.Sanitize(baseName, 100), ".md");
            await File.WriteAllTextAsync(target, markdown, new UTF8Encoding(false));
            _lastSaved = target;
            Console.WriteLine("Guardado en el Inbox: " + target);
            return 0;
        }

        // ---- summarize / translate (documents) ----

        public static async Task<int> SummarizeAsync(Env env, Options o, CancellationToken ct)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Faltan los ficheros a resumir."); return 2; }
            return await ForEachDocumentAsync(env, o, ct, AiTasks.Summary, (entry, client, model, ai) => SummarizeEntryAsync(env, o, entry, client, model, ai, "{0} - resumen", ct));
        }

        public static async Task<int> TranslateAsync(Env env, Options o, CancellationToken ct)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Faltan los ficheros a traducir."); return 2; }
            // html, text and Markdown are translated in their own format; the rest (PDF, Word, ePub…) is laid out again and printed as a PDF, as in the Windows app
            var sameFormat = o.Words.Where(w => !o.Has("pdf") && DocumentTranslator.KindOf(Path.GetExtension(w)) != DocumentKind.None).ToList();
            var others = o.Words.Except(sameFormat).ToList();
            var failed = 0;

            if (sameFormat.Count > 0)
            {
                try
                {
                    var (client, model, ai) = await AiSetup.CreateAsync(env, AiTasks.Translate, ct, o.Get("model"));
                    foreach (var word in sameFormat)
                        if (await TranslateSameFormatAsync(env, o, Path.GetFullPath(word), client, model, ai, ct) != 0) failed++;
                }
                catch (LlmException ex) { Console.Error.WriteLine("IA: " + ex.Message); return 1; }
            }

            if (others.Count > 0)
            {
                var rest = new Options();
                foreach (var flag in o.Flags) rest.Flags[flag.Key] = flag.Value;
                rest.Flags["pdf"] = new List<string> { "true" };
                foreach (var word in others) rest.Words.Add(word);
                if (await ForEachDocumentAsync(env, rest, ct, AiTasks.Translate, (entry, client, model, ai) => TranslateEntryAsync(env, rest, entry, client, model, ai, "{0}_ES", ct)) != 0) failed++;
            }
            return failed == 0 ? 0 : 1;
        }

        static async Task<int> TranslateSameFormatAsync(Env env, Options o, string path, ILlmClient client, string model, AiSettings ai, CancellationToken ct)
        {
            var name = Path.GetFileName(path);
            if (!File.Exists(path)) { Console.Error.WriteLine(name + ": no existe"); return 1; }
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var content = TextFileIo.Read(path);
            var outcome = await DocumentTranslator.TranslateAsync(client, model, null, ai.Temperature, DocumentTranslator.KindOf(Path.GetExtension(path)), content.Text, ct, Say, AppLog.Info);
            if (outcome.Text == null) { Console.Error.WriteLine(name + ": " + outcome.Status); return outcome.Status.Contains("ya está en español") ? 0 : 1; }

            string target;
            if (o.Has("out")) target = Path.GetFullPath(o.Get("out"));
            else
            {
                Directory.CreateDirectory(env.InboxPath);
                target = UniquePath(env.InboxPath, FileNames.Sanitize(Path.GetFileNameWithoutExtension(path) + "_ES", 100), Path.GetExtension(path));
            }
            TextFileIo.Write(target, outcome.Text, content.Bom, content.NewLine);
            _lastSaved = target;
            Say(outcome.Status + " (" + timer.Elapsed.TotalSeconds.ToString("0") + " s)");
            Console.WriteLine("Guardado en el Inbox: " + target);
            Relate(env, target, path, "traducción");
            return 0;
        }

        static async Task<int> ForEachDocumentAsync(Env env, Options o, CancellationToken ct, string task, Func<FeedEntry, ILlmClient, string, AiSettings, Task<int>> work)
        {
            try
            {
                var (client, model, ai) = await AiSetup.CreateAsync(env, task, ct, o.Get("model"));
                var failed = 0;
                foreach (var word in o.Words)
                {
                    var entry = DocumentEntry(Path.GetFullPath(word), out var problem);
                    if (entry == null) { Console.Error.WriteLine(Path.GetFileName(word) + ": " + problem); failed++; continue; }
                    if (await work(entry, client, model, ai) != 0) failed++;
                }
                return failed == 0 ? 0 : 1;
            }
            catch (LlmException ex) { Console.Error.WriteLine("IA: " + ex.Message); return 1; }
        }

        static async Task<int> SummarizeEntryAsync(Env env, Options o, FeedEntry entry, ILlmClient client, string model, AiSettings ai, string nameFormat, CancellationToken ct)
        {
            var outcome = await FeedSummarizer.GenerateAsync(client, model, null, ai.Temperature, ai.Language, entry, ct, Say);
            if (outcome.Markdown == null) { Console.Error.WriteLine(entry.Title + ": " + outcome.Status); return 1; }
            Say(outcome.Status);
            _lastSaved = null;
            var saved = await SaveOrPrintAsync(env, o, outcome.Markdown, string.Format(nameFormat, entry.Title));
            if (saved == 0 && _lastSaved != null) Relate(env, _lastSaved, entry.Id, "resumen");
            return saved;
        }

        static async Task<int> TranslateEntryAsync(Env env, Options o, FeedEntry entry, ILlmClient client, string model, AiSettings ai, string nameFormat, CancellationToken ct)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var outcome = await FeedTranslator.TranslateAsync(client, model, null, ai.Temperature, entry, ct, Say, AppLog.Info);
            if (outcome.Result == null) { Console.Error.WriteLine(entry.Title + ": " + outcome.Status); return outcome.Status.Contains("ya está en español") ? 0 : 1; }

            var translated = outcome.Result;
            if (o.Has("pdf"))
            {
                if (!TryPdfSetup(env, o, out var profile, out var css)) return 2;
                Say(outcome.Status + " (" + timer.Elapsed.TotalSeconds.ToString("0") + " s)");
                await using var renderer = new PdfRenderer(env);
                var pdfTarget = PdfTarget(env, o, string.Format(nameFormat, entry.Title));
                await RenderEntryAsync(env, renderer, translated.Entry, profile, css, pdfTarget, string.IsNullOrEmpty(entry.Link) ? entry.Title : entry.Link, ct);
                Relate(env, pdfTarget, entry.Id, "traducción");
                return 0;
            }
            // The translator already ends the content with its note, worded for the PDF the Windows app makes; this is a Markdown document
            var html = translated.Entry.ContentHtml.Replace("Este PDF", "Este documento");
            var markdown = MarkdownExport.FromArticle(new FetchedArticle { Title = translated.Entry.Title, Author = entry.Author, Published = entry.Published?.DateTime, SiteName = entry.SourceName, Html = html }, entry.Link);
            Say(outcome.Status + " (" + timer.Elapsed.TotalSeconds.ToString("0") + " s)");
            _lastSaved = null;
            var written = await SaveOrPrintAsync(env, o, markdown, string.Format(nameFormat, entry.Title));
            if (written == 0 && _lastSaved != null) Relate(env, _lastSaved, entry.Id, "traducción");
            return written;
        }

        // ---- feeds summarize / translate ----

        static async Task<int> FeedsAiAsync(Env env, Options o, List<string> args, string task, CancellationToken ct)
        {
            if (args.Count != 2) { Console.Error.WriteLine("Uso: feeds " + (task == AiTasks.Summary ? "summarize" : "translate") + " NOMBRE_FUENTE CÓDIGO [--full] [--inbox]"); return 2; }
            var entry = await FindEntryAsync(env, args[0], args[1], ct);
            if (entry == null) return 2;
            try
            {
                if (o.Has("full"))
                {
                    using var http = NewFeedHttp();
                    var page = await new FullArticleFetcher(http).FetchPageAsync(entry.Link, ct);
                    entry = entry.WithContent(page.Html);
                }
                var (client, model, ai) = await AiSetup.CreateAsync(env, task, ct, o.Get("model"));
                return task == AiTasks.Summary
                    ? await SummarizeEntryAsync(env, o, entry, client, model, ai, "{0} - resumen", ct)
                    : await TranslateEntryAsync(env, o, entry, client, model, ai, "{0}_ES", ct);
            }
            catch (LlmException ex) { Console.Error.WriteLine("IA: " + ex.Message); return 1; }
        }

        // ---- ask ----

        public static async Task<int> AskAsync(Env env, Options o, CancellationToken ct)
        {
            var question = string.Join(" ", o.Words).Trim();
            if (question.Length == 0) { Console.Error.WriteLine("Falta la pregunta: ask «¿Qué dice el contrato sobre la fianza?» [--base NOMBRE] [--folder CARPETA] [--file FICHERO…] [--inbox]"); return 2; }

            var scope = Selected(env, o, onlyWithIndex: true);
            var files = o.GetAll("file").Select(Path.GetFullPath).ToList();
            if (files.Count == 0 && scope.Count == 0) { Console.Error.WriteLine("No hay índices donde buscar (¿has ejecutado «index»? ¿coincide --base?)."); return 2; }

            try
            {
                var (client, model, ai) = await AiSetup.CreateAsync(env, AiTasks.Ask, ct, o.Get("model"));
                var index = new IndexService(env, scope);
                var budget = Math.Max(4000, Math.Min(client.MaxInputChars - 3500, 22000));

                var context = files.Count > 0
                    ? await AskService.BuildForFilesAsync(index, files, question, budget, ai.Language, client, model, Say, ct)
                    : await AskService.BuildAsync(index, scope, question, budget, ai.Language, client, model, Say, ct, o.Get("folder"));

                if (context.Groups.Count > 0) Say("Buscado: " + AskService.DescribeTerms(context.Groups) + (context.Expanded ? "" : "  (sin ayuda del modelo)"));
                foreach (var skipped in context.Skipped) Say("sin texto, se omite: " + skipped);
                if (context.Sources.Count == 0)
                {
                    Console.Error.WriteLine(context.DocumentsFound == 0 ? "No he encontrado documentos que respondan a la pregunta." : "Los documentos encontrados no tienen extractos útiles.");
                    return 1;
                }

                Say("Preguntando a " + client.DisplayName + " (" + model + ") con " + context.Sources.Count + " documento(s)…");
                var answer = await client.CompleteAsync(context.System, context.Prompt, model, Math.Min(ai.Temperature, 0.3), ct);
                if (o.Has("inbox"))
                {
                    var note = AskService.ToNote(question, answer, context.Sources, client.DisplayName + " / " + model);
                    return await SaveOrPrintAsync(env, o, note, "Pregunta - " + question.Substring(0, Math.Min(60, question.Length)));
                }

                if (o.Has("json"))
                    return PrintJson(new
                    {
                        answer = answer.Trim(),
                        expanded = context.Expanded,
                        searched = AskService.DescribeTerms(context.Groups),
                        sources = context.Sources.Select(s => new { number = s.Number, name = s.Name, path = s.FullPath, index = s.IndexName }).ToArray(),
                    });
                Console.WriteLine(answer.Trim());
                Console.WriteLine("\nFuentes:");
                foreach (var source in context.Sources) Console.WriteLine("  " + source.Label + "   " + source.FullPath);
                return 0;
            }
            catch (LlmException ex) { Console.Error.WriteLine("IA: " + ex.Message); return 1; }
        }
    }
}
