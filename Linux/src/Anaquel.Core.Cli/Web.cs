using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Remote;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Indexing;
using Anaquel.Search.Searching;

namespace Anaquel.Core.Cli
{
    /// <summary>Same fields as the Windows app's machine.json › Web, so one hand-written file can serve both.</summary>
    internal sealed class WebSettings
    {
        public bool Enabled { get; set; }
        public bool Lan { get; set; } = true;
        public int Port { get; set; } = 8787;
        public bool AllowDownloads { get; set; }

        /// <summary>Phones, the browser extension and the web page may send files and notes to the Inbox.</summary>
        public bool AllowUploads { get; set; }
        public int MaxUploadMB { get; set; } = 500;

        /// <summary>The Inbox can be read and filed from the web with the password (off by default).</summary>
        public bool AllowInbox { get; set; }

        /// <summary>Only these indexes (by name) can be searched from the web.</summary>
        public List<string> PublishedIndexes { get; set; } = new List<string>();
    }

    /// <summary>The Linux side of the web interface: searches the published indexes and never exposes a path.</summary>
    internal sealed partial class WebBackend : IWebBackend
    {
        const int PreviewChars = 2_000_000;
        readonly Env _env;
        readonly List<IndexDefinition> _published;
        readonly string _passwordHash;
        readonly ExtractorRegistry _extractors = LinuxExtractors.Create();

        public WebBackend(Env env, List<IndexDefinition> published, string passwordHash, bool allowDownloads)
        {
            _env = env;
            _published = published;
            _passwordHash = passwordHash;
            AllowDownloads = allowDownloads;
        }

        public string PasswordHash => _passwordHash;
        public bool AllowDownloads { get; }

        // The newer web features of the Windows app (pdf.js reader, uploads, the Inbox desk and HTTPS with its own authority) are not offered here yet: the interface asks for them

        List<IndexDefinition> Only(string index) =>
            _published.Where(d => string.IsNullOrEmpty(index) || string.Equals(d.Name, index, StringComparison.OrdinalIgnoreCase)).ToList();

        public IReadOnlyList<string> PublishedIndexes() => _published.Select(d => d.Name).ToList();

        public async Task<WebSearchResult> SearchAsync(string query, string index, int max, CancellationToken ct)
        {
            var targets = Only(index).Select(d => new SearchTarget(d.Name, _env.DirectoryFor(d), d.BaseRoot)).ToList();
            var result = new WebSearchResult();
            if (targets.Count == 0) return result;

            var found = await new SearchService().SearchAsync(targets, query, max, ct);
            result.Total = found.TotalHits;
            foreach (var hit in found.Hits)
            {
                var folder = Path.GetDirectoryName(hit.RelativePath.Replace('/', Path.DirectorySeparatorChar)) ?? "";
                result.Hits.Add(new WebHit { Id = hit.RelativePath, Name = hit.FileName, Folder = folder, Index = hit.IndexName, Extension = hit.Extension, Snippet = hit.Snippet });
            }
            return result;
        }

        public async Task<WebPreview> PreviewAsync(string index, string relativePath, string query, CancellationToken ct)
        {
            var definition = Only(index).FirstOrDefault();
            var full = ResolveFile(index, relativePath);
            if (definition == null || full == null || !File.Exists(full)) return null;

            var text = await Task.Run(() =>
            {
                var indexed = IndexContentReader.TryGetContent(_env.DirectoryFor(definition), definition.BaseRoot, full);
                if (!string.IsNullOrEmpty(indexed)) return indexed;
                return _extractors.TryGet(Path.GetExtension(full), out var extractor) ? extractor.ExtractFile(full) : "";
            }, ct) ?? "";

            var truncated = text.Length > PreviewChars;
            if (truncated) text = text.Substring(0, PreviewChars);

            var matches = new List<int>();
            if (!string.IsNullOrWhiteSpace(query))
            {
                var targets = new List<SearchTarget> { new SearchTarget(definition.Name, _env.DirectoryFor(definition), definition.BaseRoot) };
                var terms = (await new SearchService().SearchAsync(targets, query, 1, ct)).HighlightTerms;
                foreach (var (offset, length) in TermMatcher.FindAll(text, terms)) { matches.Add(offset); matches.Add(length); }
            }
            return new WebPreview { Name = Path.GetFileName(full), Text = text, Matches = matches.ToArray(), Truncated = truncated };
        }

        /// <summary>The file inside a published base, or null. Linux paths are case sensitive and a link can lead out of the base, so both are checked.</summary>
        public string ResolveFile(string index, string relativePath)
        {
            var definition = Only(index).FirstOrDefault();
            if (definition == null || string.IsNullOrEmpty(relativePath) || relativePath.Contains("..")) return null;

            var root = Path.GetFullPath(definition.BaseRoot).TrimEnd('/');
            var full = Path.GetFullPath(Path.Combine(root, relativePath.Replace('\\', '/')));
            if (!full.StartsWith(root + "/", StringComparison.Ordinal)) return null;
            return LeavesRootThroughLink(root, full) ? null : full;
        }

        /// <summary>True when the file, or any folder on the way to it, is a symbolic link pointing outside the base.</summary>
        static bool LeavesRootThroughLink(string root, string full)
        {
            try
            {
                var current = root;
                foreach (var part in full.Substring(root.Length + 1).Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    current = current + "/" + part;
                    var info = new FileInfo(current);
                    if (info.LinkTarget == null) continue;
                    var real = info.ResolveLinkTarget(true);
                    var target = Path.GetFullPath(real?.FullName ?? current);
                    if (target != root && !target.StartsWith(root + "/", StringComparison.Ordinal)) return true;
                }
                return false;
            }
            catch (Exception) { return true; }
        }
    }

    internal static partial class Commands
    {
        static string PasswordFile(Env env) => Path.Combine(env.DataDir, "web-password");

        // ---- web-password ----

        /// <summary>Sets the web interface password: only its PBKDF2 hash is stored, in a file only this user can read.</summary>
        public static int WebPassword(Env env, Options o)
        {
            string Ask(string prompt)
            {
                Console.Error.Write(prompt);
                if (Console.IsInputRedirected) return Console.In.ReadLine() ?? "";
                var typed = new System.Text.StringBuilder();
                ConsoleKeyInfo key;
                while ((key = Console.ReadKey(intercept: true)).Key != ConsoleKey.Enter)
                {
                    if (key.Key == ConsoleKey.Backspace) { if (typed.Length > 0) typed.Length--; }
                    else if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
                }
                Console.Error.WriteLine();
                return typed.ToString();
            }

            var password = Ask("Contraseña nueva (mínimo 10 caracteres): ");
            if (password.Length < 10) { Console.Error.WriteLine("Demasiado corta: mínimo 10 caracteres."); return 2; }
            if (!Console.IsInputRedirected && Ask("Repítela: ") != password) { Console.Error.WriteLine("No coinciden."); return 2; }

            Directory.CreateDirectory(env.DataDir);
            var file = PasswordFile(env);
            File.WriteAllText(file, PasswordHasher.Hash(password));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Console.WriteLine("Contraseña guardada (solo su hash) en " + file);
            return 0;
        }

        // ---- serve ----

        public static async Task<int> ServeAsync(Env env, Options o, CancellationToken ct)
        {
            var web = env.Machine.Web ?? new WebSettings();
            var names = o.GetAll("publish");
            if (names.Count == 0) names = web.PublishedIndexes ?? new List<string>();
            if (names.Count == 0) { Console.Error.WriteLine("Indica qué índices publicar: --publish NOMBRE (repetible), o «Web.PublishedIndexes» en machine.json. Nada se publica por defecto."); return 2; }

            var published = Selected(env, new Options(), onlyWithIndex: true).Where(d => names.Any(n => string.Equals(n, d.Name, StringComparison.OrdinalIgnoreCase))).ToList();
            var missing = names.Where(n => !published.Any(d => string.Equals(d.Name, n, StringComparison.OrdinalIgnoreCase))).ToList();
            if (missing.Count > 0) { Console.Error.WriteLine("No hay índice con ese nombre: " + string.Join(", ", missing) + " (mira «info» o «where»)."); return 2; }

            var hash = File.Exists(PasswordFile(env)) ? File.ReadAllText(PasswordFile(env)).Trim() : "";
            if (hash.Length == 0) Console.Error.WriteLine("Aviso: no hay contraseña, así que nadie podrá entrar. Ejecuta «web-password».");

            // Local only unless asked: the page is plain HTTP, so keep it off the network on purpose
            var lan = o.Has("lan") || (web.Enabled && web.Lan);
            var port = o.GetInt("port", web.Port);
            var backend = new WebBackend(env, published, hash, o.Has("downloads") || web.AllowDownloads);

            using var server = new WebServer(backend) { Log = m => Console.Error.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + m) };
            try { server.Start(lan, port); }
            catch (Exception ex) { Console.Error.WriteLine("No se pudo abrir el puerto " + port + ": " + ex.Message); return 1; }

            Console.WriteLine("Interfaz web: http://" + (lan ? LocalAddress() : "localhost") + ":" + port + (lan ? "  (red local)" : "  (solo este equipo)"));
            Console.WriteLine("Publicado: " + string.Join(", ", published.Select(d => d.Name)) + (backend.AllowDownloads ? "  [descargas permitidas]" : "") + ". Ctrl+C para parar.");
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
            return 0;
        }

        static string LocalAddress()
        {
            try
            {
                foreach (var address in Dns.GetHostEntry(Dns.GetHostName()).AddressList)
                    if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address)) return address.ToString();
            }
            catch (Exception) { }
            return "localhost";
        }
    }
}
