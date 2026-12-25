using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Feeds;
using Anaquel.Search;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        // ---- where the feeds live: the same files as the Windows app ----

        static string SharedConfigFile(Env env) =>
            !string.IsNullOrWhiteSpace(env.Machine.SharedFolder) && File.Exists(Path.Combine(env.Machine.SharedFolder, "anaquel-shared.json"))
                ? Path.Combine(env.Machine.SharedFolder, "anaquel-shared.json") : null;

        static List<FeedSource> FeedSources(Env env)
        {
            var file = SharedConfigFile(env) ?? Path.Combine(env.DataDir, "config.json");
            if (!File.Exists(file)) return new List<FeedSource>();
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("FeedSources", out var list) || list.ValueKind != JsonValueKind.Array) return new List<FeedSource>();
            return list.EnumerateArray()
                .Select(e => new FeedSource { Name = e.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "", Url = e.TryGetProperty("Url", out var u) ? u.GetString() ?? "" : "" })
                .Where(s => s.Url.Length > 0).ToList();
        }

        /// <summary>Writes only the FeedSources of the local config.json (the rest of the file is kept). With shared settings the list belongs to the shared file, which is edited from Windows.</summary>
        static bool SaveFeedSources(Env env, List<FeedSource> sources)
        {
            if (SharedConfigFile(env) != null) { Console.Error.WriteLine("Las fuentes viven en la configuración compartida (anaquel-shared.json): edítalas desde la aplicación de Windows."); return false; }
            var file = Path.Combine(env.DataDir, "config.json");
            var root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
            root["FeedSources"] = new JsonArray(sources.Select(s => (JsonNode)new JsonObject { ["Name"] = s.Name, ["Url"] = s.Url }).ToArray());
            Directory.CreateDirectory(env.DataDir);
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staging, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
            return true;
        }

        static ReadStateStore OpenReadState(Env env)
        {
            var store = new ReadStateStore(!string.IsNullOrWhiteSpace(env.Machine.SharedFolder) && Directory.Exists(env.Machine.SharedFolder)
                ? Path.Combine(env.Machine.SharedFolder, "anaquel-feeds-read.json") : Path.Combine(env.DataDir, "feeds-read-state.json"));
            store.Load();
            return store;
        }

        static HttpClient NewFeedHttp()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Anaquel/1.0 (lector RSS personal)");
            return http;
        }

        /// <summary>Eight hex digits of the entry id: short enough to type, and what «mark» and «article» take.</summary>
        static string EntryCode(FeedEntry entry)
        {
            using var sha = SHA1.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(entry.Id ?? "")), 0, 4).Replace("-", "").ToLowerInvariant();
        }

        static List<FeedSource> PickSources(Env env, string name, out string error)
        {
            error = null;
            var all = FeedSources(env);
            if (all.Count == 0) { error = "No hay fuentes. Añade una con: feeds add NOMBRE URL."; return all; }
            if (string.IsNullOrEmpty(name)) return all;
            var chosen = all.Where(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (chosen.Count == 0) error = "No hay ninguna fuente llamada «" + name + "» (mira: feeds list).";
            return chosen;
        }

        static IEnumerable<FeedEntry> Ordered(IEnumerable<FeedEntry> entries, bool oldestFirst) =>
            oldestFirst ? entries.OrderBy(e => e.Published.HasValue ? 0 : 1).ThenBy(e => e.Published)
                        : entries.OrderBy(e => e.Published.HasValue ? 0 : 1).ThenByDescending(e => e.Published);

        // ---- feeds ----

        public static async Task<int> FeedsAsync(Env env, Options o, CancellationToken ct)
        {
            var sub = o.Words.Count > 0 ? o.Words[0].ToLowerInvariant() : "list";
            var args = o.Words.Skip(1).ToList();
            switch (sub)
            {
                case "list": return o.Has("json") ? PrintJson(new { sources = FeedSources(env).Select(s => new { name = s.Name, url = s.Url }).ToArray() }) : FeedsList(env);
                case "add": return FeedsAdd(env, args);
                case "remove": return FeedsRemove(env, args);
                case "fetch": return await FeedsFetchAsync(env, o, args, ct);
                case "article": return await FeedsArticleAsync(env, o, args, ct);
                case "mark": return await FeedsMarkAsync(env, o, args, all: false, ct);
                case "mark-all": return await FeedsMarkAsync(env, o, args, all: true, ct);
                case "styles": return PrintJson(new { styles = ArticleCss.List(env), current = ConfigString(env, "FeedCustomCss", ""), folder = ArticleCss.CustomFolder(env), autoRead = ConfigFlag(env, "FeedAutoReadOnNext") });
                case "html": return await FeedsHtmlAsync(env, o, args, ct);
                case "pdf": return await FeedsPdfAsync(env, o, args, ct);
                case "summarize": return await FeedsAiAsync(env, o, args, AiTasks.Summary, ct);
                case "translate": return await FeedsAiAsync(env, o, args, AiTasks.Translate, ct);
                default: Console.Error.WriteLine("Subórdenes de «feeds»: list, add, remove, fetch, article, pdf, summarize, translate, mark, mark-all."); return 2;
            }
        }

        static int FeedsList(Env env)
        {
            var sources = FeedSources(env);
            if (sources.Count == 0) { Console.WriteLine("No hay fuentes. Añade una con: feeds add NOMBRE URL"); return 0; }
            foreach (var s in sources) Console.WriteLine("  " + s.Name.PadRight(28) + " " + s.Url);
            return 0;
        }

        static int FeedsAdd(Env env, List<string> args)
        {
            if (args.Count != 2 || !Uri.TryCreate(args[1], UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            { Console.Error.WriteLine("Uso: feeds add NOMBRE https://dirección/del/feed"); return 2; }
            var sources = FeedSources(env);
            if (sources.Any(s => string.Equals(s.Name, args[0], StringComparison.OrdinalIgnoreCase) || string.Equals(s.Url, args[1], StringComparison.OrdinalIgnoreCase)))
            { Console.Error.WriteLine("Ya existe una fuente con ese nombre o esa dirección."); return 2; }
            sources.Add(new FeedSource { Name = args[0], Url = args[1] });
            if (!SaveFeedSources(env, sources)) return 1;
            Console.WriteLine("Fuente añadida: " + args[0]);
            return 0;
        }

        static int FeedsRemove(Env env, List<string> args)
        {
            if (args.Count != 1) { Console.Error.WriteLine("Uso: feeds remove NOMBRE"); return 2; }
            var sources = FeedSources(env);
            var removed = sources.RemoveAll(s => string.Equals(s.Name, args[0], StringComparison.OrdinalIgnoreCase));
            if (removed == 0) { Console.Error.WriteLine("No hay ninguna fuente llamada «" + args[0] + "»."); return 2; }
            if (!SaveFeedSources(env, sources)) return 1;
            Console.WriteLine("Fuente quitada: " + args[0]);
            return 0;
        }

        static async Task<int> FeedsFetchAsync(Env env, Options o, List<string> args, CancellationToken ct)
        {
            var sources = PickSources(env, args.FirstOrDefault(), out var error);
            if (error != null) { Console.Error.WriteLine(error); return 2; }

            using var http = NewFeedHttp();
            var reader = new FeedReader(http);
            var state = OpenReadState(env);
            var max = o.GetInt("max", 30);
            var failures = 0;
            var jsonSources = new List<object>();
            foreach (var source in sources)
            {
                try
                {
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    var entries = (await reader.ReadAsync(source.Url, source.Name, ct)).ToList();
                    var unread = entries.Count(e => !state.IsRead(e.Id));
                    if (o.Has("json"))
                    {
                        // Same selection and order as the text output, with what the shell needs to show a list and open an entry
                        var listed = Ordered(Ordered(entries.Where(e => !o.Has("unread") || !state.IsRead(e.Id)), oldestFirst: false).Take(max).ToList(), !o.Has("newest-first")).ToList();
                        jsonSources.Add(new { name = source.Name, url = source.Url, unread, total = entries.Count, entries = listed.Select(e => new { code = EntryCode(e), title = e.Title, link = e.Link, published = e.Published?.ToString("o") ?? "", read = state.IsRead(e.Id) }).ToArray() });
                        continue;
                    }
                    Console.WriteLine();
                    Console.WriteLine(source.Name + "  (" + unread + " sin leer de " + entries.Count + ", " + timer.ElapsedMilliseconds + " ms)");

                    // Newest max entries, shown oldest to newest like the app does (--newest-first reverses)
                    var shown = Ordered(entries.Where(e => !o.Has("unread") || !state.IsRead(e.Id)), oldestFirst: false).Take(max).ToList();
                    foreach (var e in Ordered(shown, !o.Has("newest-first")))
                    {
                        var date = e.Published.HasValue ? e.Published.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "          ";
                        Console.WriteLine("  " + EntryCode(e) + " " + (state.IsRead(e.Id) ? " " : "*") + " " + date + "  " + e.Title);
                        if (o.Has("mark-read")) state.MarkRead(e.Id);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { failures++; Console.Error.WriteLine(source.Name + ": " + ex.Message); }
            }
            if (o.Has("json")) { PrintJson(new { sources = jsonSources.ToArray() }); return failures == 0 ? 0 : 1; }
            if (o.Has("mark-read")) { state.Save(); Console.WriteLine("\nMarcadas como leídas."); }
            return failures == 0 ? 0 : 1;
        }

        static async Task<FeedEntry> FindEntryAsync(Env env, string sourceName, string code, CancellationToken ct)
        {
            var sources = PickSources(env, sourceName, out var error);
            if (error != null) { Console.Error.WriteLine(error); return null; }
            using var http = NewFeedHttp();
            var entries = await new FeedReader(http).ReadAsync(sources[0].Url, sources[0].Name, ct);
            var found = entries.Where(e => EntryCode(e).StartsWith(code.ToLowerInvariant(), StringComparison.Ordinal)).ToList();
            if (found.Count != 1) { Console.Error.WriteLine(found.Count == 0 ? "No hay ninguna entrada con el código «" + code + "» en esa fuente." : "El código «" + code + "» es ambiguo: escribe más caracteres."); return null; }
            return found[0];
        }

        static async Task<int> FeedsArticleAsync(Env env, Options o, List<string> args, CancellationToken ct)
        {
            if (args.Count != 2) { Console.Error.WriteLine("Uso: feeds article NOMBRE_FUENTE CÓDIGO [--full] [--inbox]"); return 2; }
            var entry = await FindEntryAsync(env, args[0], args[1], ct);
            if (entry == null) return 2;

            FetchedArticle article;
            if (o.Has("full"))
            {
                using var http = NewFeedHttp();
                article = await new FullArticleFetcher(http).FetchPageAsync(entry.Link, ct);
                article.Title = string.IsNullOrWhiteSpace(article.Title) ? entry.Title : article.Title;
            }
            else
                article = new FetchedArticle { Title = entry.Title, Author = entry.Author, Published = entry.Published?.DateTime, SiteName = entry.SourceName, Html = FullArticleFetcher.Sanitize(entry.ContentHtml ?? "", entry.Link) };

            var markdown = MarkdownExport.FromArticle(article, entry.Link);
            if (!o.Has("inbox")) { Console.Write(markdown); return 0; }

            Directory.CreateDirectory(env.InboxPath);
            var target = UniquePath(env.InboxPath, FileNames.Sanitize(entry.Title, 100), ".md");
            File.WriteAllText(target, markdown, new UTF8Encoding(false));
            Console.WriteLine("Guardado en el Inbox: " + target);
            return 0;
        }

        static async Task<int> FeedsMarkAsync(Env env, Options o, List<string> args, bool all, CancellationToken ct)
        {
            if (args.Count < (all ? 1 : 2)) { Console.Error.WriteLine(all ? "Uso: feeds mark-all NOMBRE_FUENTE [--unread]" : "Uso: feeds mark NOMBRE_FUENTE CÓDIGO… [--unread]"); return 2; }
            var sources = PickSources(env, args[0], out var error);
            if (error != null) { Console.Error.WriteLine(error); return 2; }

            using var http = NewFeedHttp();
            var entries = await new FeedReader(http).ReadAsync(sources[0].Url, sources[0].Name, ct);
            var state = OpenReadState(env);
            var wanted = all ? entries.ToList() : args.Skip(1).Select(code => entries.Where(e => EntryCode(e).StartsWith(code.ToLowerInvariant(), StringComparison.Ordinal)).ToList()).SelectMany(m => m).ToList();
            if (!all && wanted.Count == 0) { Console.Error.WriteLine("Ninguno de esos códigos está en la fuente."); return 2; }

            foreach (var e in wanted) { if (o.Has("unread")) state.MarkUnread(e.Id); else state.MarkRead(e.Id); }
            state.Save();
            Console.WriteLine(wanted.Count + " entrada(s) marcadas como " + (o.Has("unread") ? "no leídas" : "leídas") + ".");
            return 0;
        }
    }
}
