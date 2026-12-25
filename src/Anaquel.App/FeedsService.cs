using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Feeds;

namespace Anaquel
{
    /// <summary>RSS feeds as a database: fetching, the local read state, styles and printing profiles.</summary>
    internal sealed class FeedsService : IDisposable
    {
        readonly Config _config;
        readonly HttpClient _http;
        readonly FeedReader _reader;
        readonly FullArticleFetcher _fullArticles;
        readonly Dictionary<string, IReadOnlyList<FeedEntry>> _cache = new Dictionary<string, IReadOnlyList<FeedEntry>>(StringComparer.OrdinalIgnoreCase);
        readonly List<PdfProfile> _profiles = PdfProfile.Defaults();

        public ReadStateStore ReadState { get; }
        public FeedPdfRenderer Renderer { get; } = new FeedPdfRenderer();

        public FeedsService(Config config)
        {
            _config = config;
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("Anaquel/1.0 (lector RSS personal)");
            _reader = new FeedReader(_http);
            _fullArticles = new FullArticleFetcher(_http);
            ReadState = OpenReadState();
        }

        /// <summary>The read state lives in its own file in the shared folder (one for all computers) when settings are shared, otherwise in the local data folder.</summary>
        static ReadStateStore OpenReadState()
        {
            var local = Path.Combine(Config.Dir, "feeds-read-state.json");
            var sharedFolder = MachineSettings.Current.SharedFolder;
            if (string.IsNullOrWhiteSpace(sharedFolder))
            {
                var onlyLocal = new ReadStateStore(local);
                onlyLocal.Load();
                return onlyLocal;
            }

            var shared = Path.Combine(sharedFolder, "anaquel-feeds-read.json");
            var store = new ReadStateStore(shared);
            try
            {
                store.Load();
                // What this computer had marked before sharing joins the shared file once; the old file is kept aside so it cannot bring back marks removed later
                if (File.Exists(local))
                {
                    store.Import(local);
                    store.Save();
                    File.Move(local, local + ".migrado");
                    AppLog.Info("Feeds leídos: el estado local pasa al fichero compartido " + shared);
                }
                AppLog.Info("Feeds leídos: estado compartido en " + shared);
            }
            catch (Exception ex) { AppLog.Warn("No se pudo usar el estado de leídos compartido " + shared, ex); }
            return store;
        }

        public IReadOnlyList<PdfProfile> Profiles => _profiles;

        public PdfProfile CurrentProfile =>
            _profiles.FirstOrDefault(p => p.Name == _config.FeedProfile) ?? _profiles.First();

        public static string CssFolder => Path.Combine(Config.Dir, "css");

        // SHA-256 of the text (line breaks removed, trimmed) of every built-in version shipped before the current one. When a built-in changes, the hash of the
        // version being replaced is added here, so installations that never touched their copy follow the change.
        static readonly System.Collections.Generic.Dictionary<string, string[]> OldBuiltIns = new System.Collections.Generic.Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["default.css"] = new[]
            {
                "71c6dabd8f9862d04a2f785ca494566e534a1e0fc1416f659c7d4db704f3bc41", "7b28a9347de3acc7d55058430711eb11e741c3f65b4afd60817c0f6c467a9e12",
                "96d89fa8714bbbbb31a7288dd038106eeef762efd623b89aa5342fed23f51e2b",
            },
            ["reader.css"] = new[]
            {
                "b73c964656a83a33dda3eb90eb79dd196b852b2519f5562c87470f3cc8c48bb9", "7688e599d91c282dc1867dc0b3fe6e8fdb378a73d017d8ee369b815c5a6f5b19",
                "648e74f502670dc4cfd8218122dabb366f8bfeb3cf28da82ac057a536c7f492c",
            },
        };

        static bool IsUnmodifiedOldBuiltIn(string file, string path)
        {
            string[] known;
            if (!OldBuiltIns.TryGetValue(file, out known)) return false;
            try
            {
                var text = File.ReadAllText(path).Replace("\r", "").Trim();
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    var hash = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
                    return known.Contains(hash);
                }
            }
            catch (IOException) { return false; }
        }

        /// <summary>Writes the built-in stylesheets to the css folder the first time; copies that are exactly an old built-in are updated, edited ones never overwritten.</summary>
        public static void EnsureCss()
        {
            Directory.CreateDirectory(CssFolder);
            var assembly = Assembly.GetExecutingAssembly();
            foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".css", StringComparison.OrdinalIgnoreCase)))
            {
                // Resource names look like "Anaquel.Assets.css.default.css"
                var parts = resource.Split('.');
                var file = parts[parts.Length - 2] + ".css";
                var target = Path.Combine(CssFolder, file);
                // An installed copy that is exactly an earlier built-in version was never edited: it is brought up to date. An edited one is left alone.
                if (File.Exists(target) && !IsUnmodifiedOldBuiltIn(file, target)) continue;
                using (var stream = assembly.GetManifestResourceStream(resource))
                using (var output = File.Create(target)) stream.CopyTo(output);
            }
        }

        /// <summary>
        /// css folder inside the shared configuration folder (Configurar › Sincronizar), where the custom stylesheets live so every installation
        /// uses the same ones; null when settings are not shared. The two built-in sheets stay local.
        /// </summary>
        public static string SharedCssFolder
        {
            get
            {
                var shared = MachineSettings.Current.SharedFolder;
                return string.IsNullOrWhiteSpace(shared) ? null : Path.Combine(shared, "css");
            }
        }

        /// <summary>Where the user keeps custom stylesheets: the shared folder when there is one, otherwise the local one.</summary>
        public static string CustomCssFolder => SharedCssFolder ?? CssFolder;

        static readonly string[] BuiltInCss = { "default.css", "reader.css", "personalizado-ejemplo.css" };

        /// <summary>Copies the custom stylesheets that exist only locally to the shared folder (never overwriting), so an installation that already had some shares them.</summary>
        static void ShareLocalCss()
        {
            var shared = SharedCssFolder;
            if (shared == null) return;
            try
            {
                Directory.CreateDirectory(shared);
                foreach (var file in Directory.GetFiles(CssFolder, "*.css"))
                {
                    var name = Path.GetFileName(file);
                    if (BuiltInCss.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    var target = Path.Combine(shared, name);
                    if (File.Exists(target)) continue;
                    File.Copy(file, target);
                    AppLog.Info("CSS personalizado compartido: " + name + " → " + shared);
                }
            }
            catch (Exception ex) { AppLog.Warn("No se pudo compartir el CSS personalizado en " + shared, ex); }
        }

        public static List<string> CssFiles()
        {
            EnsureCss();
            ShareLocalCss();
            var names = new HashSet<string>(Directory.GetFiles(CssFolder, "*.css").Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
            var shared = SharedCssFolder;
            try { if (shared != null && Directory.Exists(shared)) foreach (var file in Directory.GetFiles(shared, "*.css")) names.Add(Path.GetFileName(file)); }
            catch (Exception ex) { AppLog.Warn("No se pudo leer la carpeta de CSS compartida " + shared, ex); }
            return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>The profile's stylesheet followed by the extra one, so the extra rules win.</summary>
        /// <param name="extraOverride">Replaces only the extra layer: null keeps the configured one, "" means none, otherwise the named file.</param>
        public async Task<string> LoadCssAsync(PdfProfile profile, string extraOverride = null)
        {
            EnsureCss();
            var css = await ReadCssAsync(profile.CssFile);
            var extraFile = extraOverride ?? _config.FeedCustomCss;
            if (!string.IsNullOrWhiteSpace(extraFile))
            {
                var extra = await ReadCssAsync(extraFile);
                if (extra.Length > 0) css += "\n/* extra: " + extraFile + " */\n" + extra;
            }
            return css;
        }

        /// <summary>A stylesheet by name: the shared one wins over a local copy (the built-in sheets are only local).</summary>
        static Task<string> ReadCssAsync(string file)
        {
            var name = Path.GetFileName(file ?? "");
            var local = Path.Combine(CssFolder, name);
            var shared = SharedCssFolder;
            return Task.Run(() =>
            {
                try
                {
                    if (shared != null && !BuiltInCss.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        var path = Path.Combine(shared, name);
                        if (File.Exists(path)) return File.ReadAllText(path);
                    }
                }
                catch (Exception ex) { AppLog.Warn("No se pudo leer el CSS compartido " + name, ex); }
                return File.Exists(local) ? File.ReadAllText(local) : "";
            });
        }

        /// <summary>Entries of one source; the last download is reused unless <paramref name="force"/> is set.</summary>
        public async Task<IReadOnlyList<FeedEntry>> FetchAsync(FeedSource source, bool force)
        {
            if (!force && _cache.TryGetValue(source.Url, out var cached)) return cached;
            AppLog.Info("Feed «" + source.Name + "»: descargando " + source.Url);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var entries = await _reader.ReadAsync(source.Url, source.Name);
            AppLog.Info("Feed «" + source.Name + "»: " + entries.Count + " entradas (" + timer.ElapsedMilliseconds + " ms)");
            _cache[source.Url] = entries;
            return entries;
        }

        public int UnreadCount(FeedSource source) =>
            _cache.TryGetValue(source.Url, out var entries) ? entries.Count(e => !ReadState.IsRead(e.Id)) : -1;

        public Task<string> FullArticleAsync(FeedEntry entry) => _fullArticles.FetchAsync(entry.Link);
        public Task<FetchedArticle> FetchPageAsync(string url, System.Threading.CancellationToken ct) => _fullArticles.FetchPageAsync(url, ct);

        public void SaveReadState()
        {
            try { ReadState.Save(); }
            catch (Exception ex) { App.Log("ReadState.Save", ex); }
        }

        public void Dispose()
        {
            Renderer.Dispose();
            _http.Dispose();
        }
    }
}
