using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Remote;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Searching;

namespace Anaquel
{
    /// <summary>Web interface settings of this computer. Never shared: they open a port, and the password hash lives in the secret store.</summary>
    internal sealed class WebSettings
    {
        public bool Enabled { get; set; }

        /// <summary>True = reachable from the local network; false = only from this computer.</summary>
        public bool Lan { get; set; } = true;

        public int Port { get; set; } = 8787;
        public bool AllowDownloads { get; set; }

        /// <summary>Phones, the browser extension and the web page itself may send files and notes to the Inbox.</summary>
        public bool AllowUploads { get; set; }

        public int MaxUploadMB { get; set; } = 500;

        /// <summary>Serve over HTTPS with the certificate made in Configuración › Web (needed to install the page as an app, use the microphone and the Android share menu).</summary>
        public bool Https { get; set; }

        /// <summary>Names or addresses added to the certificate besides this computer's own (for instance its address inside the VPN).</summary>
        public string HttpsNames { get; set; } = "";

        /// <summary>Only these indexes (by name) can be searched from the web.</summary>
        public List<string> PublishedIndexes { get; set; } = new List<string>();

        /// <summary>The Inbox can be read and filed from the web with the password (moved into the bases, renamed, sent to the Recycle Bin). Off by default.</summary>
        public bool AllowInbox { get; set; }
    }

    /// <summary>The changes to the Inbox asked for from the web, done by the main window as its own buttons do them (undo, index, relations, tree).</summary>
    internal interface IInboxFiling
    {
        Task<string> MoveAsync(string file, string folder);
        Task<string> RenameAsync(string file, string target);
        Task<string> RecycleAsync(string file);

        /// <summary>Every folder of the bases (the catalog of the move dialog), rescanned when it is old.</summary>
        IReadOnlyList<FolderEntry> Folders();
    }

    internal static class WebSecrets
    {
        public const string PasswordHash = "web-password-hash";

        /// <summary>SHA-256 of the key used by clients that cannot log in (shortcuts on a phone, the browser extension).</summary>
        public const string UploadTokenHash = "web-upload-token-hash";
    }

    /// <summary>The application side of the web interface: searches the published indexes and never exposes a path.</summary>
    internal sealed class WebBackend : IWebBackend
    {
        const int PreviewChars = 2_000_000;
        readonly Config _config;
        readonly IndexService _index;
        readonly SecretStore _secrets;

        readonly Func<string, bool, bool, Task<string>> _captureWeb;
        readonly Action<string, string> _received;
        readonly IInboxFiling _filing;

        /// <param name="captureWeb">Saves a page as PDF and/or Markdown in the Inbox (runs on the interface thread).</param>
        /// <param name="received">Called with the path and a description of every file this backend puts in the Inbox.</param>
        /// <param name="filing">Does the moves, renames and deletions of the Inbox asked for from the web; null = filing is not offered.</param>
        public WebBackend(Config config, IndexService index, SecretStore secrets, Func<string, bool, bool, Task<string>> captureWeb, Action<string, string> received, IInboxFiling filing = null)
        {
            _config = config;
            _index = index;
            _secrets = secrets;
            _captureWeb = captureWeb;
            _received = received;
            _filing = filing;
        }

        public string PasswordHash => _secrets.Get(WebSecrets.PasswordHash) ?? "";

        public bool AllowDownloads => MachineSettings.Current.Web.AllowDownloads;

        public bool AllowUploads => MachineSettings.Current.Web.AllowUploads;

        public string UploadTokenHash => _secrets.Get(WebSecrets.UploadTokenHash) ?? "";

        public long MaxUploadBytes => Math.Max(1, MachineSettings.Current.Web.MaxUploadMB) * 1024L * 1024L;

        public byte[] CaCertificate
        {
            get
            {
                try { return MachineSettings.Current.Web.Https && File.Exists(WebCertificates.CaFile) ? File.ReadAllBytes(WebCertificates.CaFile) : null; }
                catch (IOException) { return null; }
            }
        }

        /// <summary>The certificate to serve HTTPS with, or null when HTTPS is off or none was made.</summary>
        public System.Security.Cryptography.X509Certificates.X509Certificate2 ServerCertificate =>
            MachineSettings.Current.Web.Https ? WebCertificates.LoadServer(_secrets) : null;

        /// <summary>Issues the server certificate again when it is about to end or misses an address of this computer (see <see cref="WebCertificates.RenewIfNeeded"/>).</summary>
        public string RenewCertificateIfNeeded()
        {
            if (!MachineSettings.Current.Web.Https) return null;
            try
            {
                string problem;
                return WebCertificates.RenewIfNeeded(_secrets, WebCertificates.ParseExtraNames(MachineSettings.Current.Web.HttpsNames, out problem));
            }
            catch (Exception ex) { AppLog.Error("Certificado web: no se pudo renovar", ex); return null; }
        }

        public bool LegacyCertificate => MachineSettings.Current.Web.Https && WebCertificates.IsLegacy(_secrets);

        // Programs that run when double-clicked: the Inbox must never collect them from the network
        static readonly HashSet<string> Blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".bat", ".cmd", ".com", ".scr", ".msi", ".msp", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".lnk", ".hta", ".jar", ".reg", ".dll", ".cpl", ".pif", ".appx", ".msix", ".url",
        };

        static string ExtensionFor(string contentType)
        {
            switch ((contentType ?? "").Split(';')[0].Trim().ToLowerInvariant())
            {
                case "application/pdf": return ".pdf";
                case "image/jpeg": return ".jpg";
                case "image/png": return ".png";
                case "image/heic": return ".heic";
                case "image/gif": return ".gif";
                case "image/webp": return ".webp";
                case "text/plain": return ".txt";
                case "text/markdown": return ".md";
                case "text/html": return ".html";
                case "application/zip": return ".zip";
                case "audio/mpeg": return ".mp3";
                case "audio/mp4": case "audio/x-m4a": return ".m4a";
                case "audio/wav": case "audio/x-wav": return ".wav";
                case "application/vnd.openxmlformats-officedocument.wordprocessingml.document": return ".docx";
                default: return "";
            }
        }

        public async Task<string> SaveUploadAsync(string name, Stream body, long length, string contentType)
        {
            var leaf = Path.GetFileName((name ?? "").Replace('/', '\\'));
            var ext = new string(Path.GetExtension(leaf).Where(c => char.IsLetterOrDigit(c) || c == '.').ToArray());
            if (ext.Length > 12) ext = "";
            if (ext.Length == 0) ext = ExtensionFor(contentType);
            if (Blocked.Contains(ext)) throw new InvalidOperationException("No se aceptan ficheros de tipo " + ext + ".");
            var stem = Anaquel.Search.FileNames.Sanitize(Path.GetFileNameWithoutExtension(leaf));
            if (stem.Length == 0) stem = "Archivo " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
            if (stem.Length > 150) stem = stem.Substring(0, 150).TrimEnd();

            var inbox = Config.InboxPath;
            Directory.CreateDirectory(inbox);
            var temp = Path.Combine(inbox, "~" + Guid.NewGuid().ToString("N") + ".tmp"); // the Inbox watcher ignores ~ files until they are renamed
            long total = 0;
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await body.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await file.WriteAsync(buffer, 0, read);
                        total += read;
                    }
                }
                if (total != length) throw new InvalidOperationException("La subida se cortó antes de terminar.");
                var target = FileOps.UniquePath(Path.Combine(inbox, stem + ext), false);
                File.Move(temp, target);
                _received(target, "Recibido por la web");
                return Path.GetFileName(target);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public async Task<string> SaveNoteAsync(string title, string url, string text, string capture)
        {
            var done = new List<string>();
            if (url.Length > 0 && capture.Length > 0)
            {
                var pdf = capture == "pdf" || capture == "both";
                var markdown = capture == "md" || capture == "both";
                if (!pdf && !markdown) throw new InvalidOperationException("La captura tiene que ser pdf, md o both.");
                try { done.Add(await _captureWeb(url, pdf, markdown)); }
                catch (Exception ex) { throw new InvalidOperationException("No se pudo capturar la página: " + ex.Message); }
            }

            if (text.Length > 0 || (url.Length > 0 && capture.Length == 0))
            {
                var heading = title.Length > 0 ? title : url.Length > 0 ? new Uri(url).Host : "";
                var first = text.Length > 0 ? text.TrimStart() : heading;
                if (first.StartsWith("#")) first = first.Split('\n')[0].TrimStart('#', ' '); // a note that opens with a heading (the web's quick note with a title) is named by it
                first = first.Replace("\r", " ").Replace("\n", " ").Trim();
                var words = Anaquel.Search.FileNames.Sanitize(first.Length > 60 ? first.Substring(0, 60) : first).Trim();
                var inbox = Config.InboxPath;
                Directory.CreateDirectory(inbox);
                var target = FileOps.UniquePath(Path.Combine(inbox, "Nota " + DateTime.Now.ToString("yyyy-MM-dd HH.mm") + (words.Length > 0 ? " - " + words : "") + ".md"), false);

                var md = new System.Text.StringBuilder();
                md.Append("---\n").Append("capturado: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append('\n');
                if (url.Length > 0 || title.Length > 0) md.Append("origen: ").Append((title + (title.Length > 0 && url.Length > 0 ? " — " : "") + url).Replace("\r", " ").Replace("\n", " ")).Append('\n');
                md.Append("---\n\n");
                md.Append(text.Length > 0 ? text : "[" + heading + "](" + url + ")").Append('\n');

                var temp = Path.Combine(inbox, "~" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.WriteAllText(temp, md.ToString(), new System.Text.UTF8Encoding(false));
                    File.Move(temp, target);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                _received(target, "Nota recibida por la web");
                done.Add("Nota guardada: " + Path.GetFileName(target));
            }

            if (done.Count == 0) throw new InvalidOperationException("No hay nada que guardar: faltan el texto o la dirección.");
            return string.Join(" · ", done);
        }

        List<IndexDefinition> Published(string only = null)
        {
            var allowed = MachineSettings.Current.Web.PublishedIndexes;
            return _index.Definitions(_config)
                .Where(d => allowed.Contains(d.Name, StringComparer.OrdinalIgnoreCase) && _index.MetadataFor(d) != null)
                .Where(d => string.IsNullOrEmpty(only) || string.Equals(d.Name, only, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        public IReadOnlyList<string> PublishedIndexes() => Published().Select(d => d.Name).ToList();

        public async Task<WebSearchResult> SearchAsync(string query, string index, int max, CancellationToken ct)
        {
            var targets = _index.Targets(Published(index));
            var result = new WebSearchResult();
            if (targets.Count == 0) return result;

            var found = await _index.SearchAsync(targets, query, max, ct);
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
            var full = ResolveFile(index, relativePath);
            if (full == null || !File.Exists(full)) return null;

            var text = await Task.Run(() =>
            {
                var indexed = _index.TryGetIndexedContent(full);
                if (indexed != null) return indexed;
                return _index.Extractors.TryGet(Path.GetExtension(full), out var extractor) ? extractor.ExtractFile(full) : "";
            }, ct);

            var truncated = text.Length > PreviewChars;
            if (truncated) text = text.Substring(0, PreviewChars);

            var matches = new List<int>();
            if (!string.IsNullOrWhiteSpace(query))
            {
                var terms = (await _index.SearchAsync(_index.Targets(Published(index)), query, 1, ct)).HighlightTerms;
                foreach (var (offset, length) in TermMatcher.FindAll(text, terms)) { matches.Add(offset); matches.Add(length); }
            }
            return new WebPreview { Name = Path.GetFileName(full), Text = text, Matches = matches.ToArray(), Truncated = truncated };
        }

        // ---- filing the Inbox from the web ----

        public bool AllowInbox => _filing != null && MachineSettings.Current.Web.AllowInbox;

        /// <summary>What the Inbox shows as its documents: not hidden or system files, nor ones being written (temporary names) or Windows' own.</summary>
        static bool Listed(FileInfo f) =>
            (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !f.Name.StartsWith("~") && !f.Name.StartsWith(".")
            && !f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) && !f.Name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
            && !new[] { ".tmp", ".part", ".crdownload", ".partial" }.Contains(f.Extension.ToLowerInvariant());

        public IReadOnlyList<WebInboxItem> InboxItems()
        {
            var inbox = Config.InboxPath;
            if (!AllowInbox || !Directory.Exists(inbox)) return new List<WebInboxItem>();
            return new DirectoryInfo(inbox).EnumerateFiles().Where(Listed).OrderByDescending(f => f.LastWriteTimeUtc).Take(500)
                .Select(f => new WebInboxItem { Id = f.Name, Name = f.Name, Extension = f.Extension.ToLowerInvariant(), Size = f.Length, Modified = f.LastWriteTime.ToString("dd/MM/yyyy HH:mm") })
                .ToList();
        }

        public string ResolveInboxFile(string name)
        {
            if (!AllowInbox || string.IsNullOrEmpty(name) || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            var info = new FileInfo(Path.Combine(Config.InboxPath, name));
            return info.Exists && Listed(info) ? info.FullName : null;
        }

        string InboxFileOrThrow(string name) => ResolveInboxFile(name) ?? throw new InvalidOperationException("«" + name + "» ya no está en el Inbox.");

        public async Task<WebPreview> InboxPreviewAsync(string name, CancellationToken ct)
        {
            var full = ResolveInboxFile(name);
            if (full == null) return null;
            var text = await Task.Run(() =>
            {
                var indexed = _index.TryGetIndexedContent(full);
                if (indexed != null) return indexed;
                return _index.Extractors.TryGet(Path.GetExtension(full), out var extractor) ? extractor.ExtractFile(full) : "";
            }, ct);
            var truncated = text.Length > PreviewChars;
            return new WebPreview { Name = name, Text = truncated ? text.Substring(0, PreviewChars) : text, Truncated = truncated };
        }

        /// <summary>The bases a file may be filed into: never the Inbox, which is an index too.</summary>
        List<IndexDefinition> FilingBases() =>
            _index.Definitions(_config).Where(d => !FileOps.SamePath(d.BaseRoot, Config.InboxPath) && Directory.Exists(d.BaseRoot)).ToList();

        /// <summary>A folder as the web names it: base (the most specific when bases nest) and path inside it. Null for the Inbox and anything outside the bases.</summary>
        static WebFolder FolderFor(string path, List<IndexDefinition> bases, string kind, string reason)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var full = Path.GetFullPath(path).TrimEnd('\\', '/');
            if (!Directory.Exists(full) || FileOps.IsSameOrInside(full, Config.InboxPath)) return null;
            var owner = bases.Where(b => FileOps.IsSameOrInside(full, b.BaseRoot)).OrderByDescending(b => b.BaseRoot.Length).FirstOrDefault();
            if (owner == null) return null;
            var relative = FileOps.SamePath(full, owner.BaseRoot) ? "" : full.Substring(owner.BaseRoot.TrimEnd('\\', '/').Length).TrimStart('\\', '/');
            var parent = Path.GetDirectoryName(relative) ?? "";
            return new WebFolder
            {
                Base = owner.Name,
                Relative = relative.Replace('\\', '/'),
                Name = relative.Length == 0 ? owner.Name : Path.GetFileName(full),
                Where = relative.Length == 0 ? "base" : owner.Name + (parent.Length > 0 ? " › " + parent.Replace("\\", " › ") : ""),
                Kind = kind,
                Reason = reason,
            };
        }

        /// <summary>Back from the web's name of a folder to the folder: it must be inside that base, exist, and not be (or be inside) the Inbox.</summary>
        string ResolveDestination(string baseName, string relative)
        {
            var owner = FilingBases().FirstOrDefault(b => string.Equals(b.Name, baseName, StringComparison.OrdinalIgnoreCase));
            if (owner == null || relative == null || relative.Contains("..")) return null;
            var full = Path.GetFullPath(Path.Combine(owner.BaseRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
            return FileOps.IsSameOrInside(full, owner.BaseRoot) && !FileOps.IsSameOrInside(full, Config.InboxPath) && Directory.Exists(full) ? full : null;
        }

        public async Task<IReadOnlyList<WebFolder>> SuggestDestinationsAsync(string name)
        {
            var file = InboxFileOrThrow(name);
            var bases = FilingBases();
            var result = new List<WebFolder>();
            void Add(WebFolder folder)
            {
                if (folder != null && !result.Any(r => r.Base == folder.Base && string.Equals(r.Relative, folder.Relative, StringComparison.OrdinalIgnoreCase))) result.Add(folder);
            }

            if (_config.SuggestFolders)
            {
                try
                {
                    // Same «more like this» as the desktop's move dialog, with the same patience: without an answer in 10 s, favourites and recent ones go alone
                    var search = _index.SuggestFoldersAsync(_config, new List<string> { file });
                    if (await Task.WhenAny(search, Task.Delay(TimeSpan.FromSeconds(10))) == search)
                        foreach (var s in search.Result)
                            Add(FolderFor(s.Folder, bases, "parecido", "≈ " + s.Count + (s.Count == 1 ? " parecido" : " parecidos") + (s.Examples.Count > 0 ? ": " + string.Join(", ", s.Examples) : "")));
                }
                catch (Exception ex) { AppLog.Warn("Web: sugerencias para «" + name + "»: " + ex.Message); }
            }
            foreach (var folder in _config.FavoriteFolders.ToList()) Add(FolderFor(folder, bases, "favorita", ""));
            foreach (var folder in _config.RecentFolders.ToList()) Add(FolderFor(folder, bases, "reciente", ""));
            return result;
        }

        public IReadOnlyList<WebFolder> FindDestinations(string text)
        {
            var tokens = TermMatcher.Normalize(text ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (!AllowInbox || tokens.Length == 0) return new List<WebFolder>();
            var bases = FilingBases();
            var first = tokens[0];
            return _filing.Folders()
                .Where(e => tokens.All(t => e.Key.Contains(t)))
                .OrderBy(e => e.LeafKey.StartsWith(first, StringComparison.Ordinal) ? 0 : e.LeafKey.Contains(first) ? 1 : 2)
                .ThenBy(e => e.FullPath.Length)
                .Select(e => FolderFor(e.FullPath, bases, "", ""))
                .Where(f => f != null)
                .Take(30)
                .ToList();
        }

        public Task<string> MoveFromInboxAsync(string name, string baseName, string relativeFolder)
        {
            var file = InboxFileOrThrow(name);
            var folder = ResolveDestination(baseName, relativeFolder) ?? throw new InvalidOperationException("Esa carpeta ya no existe o no está en una base.");
            return _filing.MoveAsync(file, folder);
        }

        public Task<string> RenameInInboxAsync(string name, string newNameWithoutExtension)
        {
            var file = InboxFileOrThrow(name);
            var clean = (newNameWithoutExtension ?? "").Trim().TrimEnd('.');
            if (clean.Length == 0) throw new InvalidOperationException("Escribe el nombre nuevo.");
            if (clean.Length > 200) throw new InvalidOperationException("El nombre es demasiado largo.");
            if (clean.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidOperationException("El nombre no puede llevar \\ / : * ? \" < > |");
            var target = Path.Combine(Path.GetDirectoryName(file), clean + Path.GetExtension(file)); // the extension stays: it says what the file is
            if (string.Equals(target, file, StringComparison.Ordinal)) throw new InvalidOperationException("El nombre no ha cambiado.");
            if (File.Exists(target) && !string.Equals(target, file, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Ya hay un «" + Path.GetFileName(target) + "» en el Inbox.");
            return _filing.RenameAsync(file, target);
        }

        public Task<string> RecycleFromInboxAsync(string name) => _filing.RecycleAsync(InboxFileOrThrow(name));

        /// <summary>The pdf.js copied next to the exe (the same the desktop viewer uses).</summary>
        public string PdfViewerFolder
        {
            get
            {
                var folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pdfjs");
                return File.Exists(Path.Combine(folder, "web", "viewer.html")) ? folder : null;
            }
        }

        public string ResolveFile(string index, string relativePath)
        {
            var definition = Published(index).FirstOrDefault();
            if (definition == null || string.IsNullOrEmpty(relativePath) || relativePath.Contains("..")) return null;
            var full = Path.GetFullPath(Path.Combine(definition.BaseRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            return FileOps.IsSameOrInside(full, definition.BaseRoot) && !FileOps.SamePath(full, definition.BaseRoot) ? full : null;
        }
    }

    /// <summary>Starts and stops the web server from the settings of this computer.</summary>
    internal sealed class WebServerManager : IDisposable
    {
        readonly Func<WebBackend> _backend;
        readonly Action<string, string> _notify;
        WebServer _server;
        string _running = "";

        public WebServerManager(Func<WebBackend> backend, Action<string, string> notify) { _backend = backend; _notify = notify; }

        public string Url { get; private set; } = "";

        bool _legacyWarned;

        /// <summary>
        /// Applies the settings: starts, restarts (port, scope or certificate changed) or stops the server. A failure (port taken) goes to the log and a balloon.
        /// Also called twice a day, so a renewed certificate is put to use without restarting Anaquel.
        /// </summary>
        public void Apply()
        {
            var web = MachineSettings.Current.Web;
            var backend = web.Enabled ? _backend() : null;
            backend?.RenewCertificateIfNeeded();
            if (backend != null && backend.LegacyCertificate && !_legacyWarned)
            {
                _legacyWarned = true;
                AppLog.Warn("Interfaz web: el certificado HTTPS es de una versión anterior (dura 10 años); el iPhone y el iPad no lo aceptan. Hay que crear uno nuevo en Configuración › Web");
                _notify("Certificado HTTPS antiguo", "El iPhone y el iPad no aceptan el certificado actual. Crea uno nuevo en Configuración › Web (después se renovará solo).");
            }
            var certificate = backend?.ServerCertificate;
            var wanted = web.Enabled ? (web.Lan ? "lan:" : "local:") + web.Port + (web.Https ? ":tls:" + (certificate?.Thumbprint ?? "sin-certificado") : "") : "";
            if (wanted == _running) return;

            _server?.Dispose();
            _server = null;
            _running = "";
            Url = "";
            if (!web.Enabled) { AppLog.Info("Interfaz web: parada"); return; }

            if (web.Https && certificate == null)
            {
                // Never fall back to plain HTTP behind the user's back
                AppLog.Warn("Interfaz web: HTTPS activado pero no hay certificado; no se inicia");
                _notify("Interfaz web no disponible", "Falta el certificado HTTPS: créalo en Configuración › Web.");
                return;
            }

            try
            {
                var server = new WebServer(backend) { Log = AppLog.Info };
                server.Start(web.Lan, web.Port, certificate);
                _server = server;
                _running = wanted;
                Url = (web.Https ? "https://" : "http://") + (web.Lan ? LocalAddress() : "localhost") + ":" + web.Port;
                AppLog.Info("Interfaz web escuchando en " + Url + (web.Lan ? " (red local)" : " (solo este equipo)"));
            }
            catch (Exception ex)
            {
                App.Log("WebServerManager", ex);
                _notify("Interfaz web no disponible", "No se pudo abrir el puerto " + web.Port + ": " + ex.Message);
            }
        }

        static string LocalAddress()
        {
            try
            {
                foreach (var address in System.Net.Dns.GetHostEntry(System.Net.Dns.GetHostName()).AddressList)
                    if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(address)) return address.ToString();
            }
            catch (Exception) { }
            return "localhost";
        }

        public void Dispose() { _server?.Dispose(); _server = null; }
    }
}
