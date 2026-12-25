using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Anaquel.Remote;

public sealed class WebHit
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Index { get; set; } = "";
    public string Extension { get; set; } = "";

    /// <summary>Text with U+0001 / U+0002 around the matches.</summary>
    public string Snippet { get; set; } = "";
}

public sealed class WebSearchResult
{
    public int Total { get; set; }
    public List<WebHit> Hits { get; set; } = new();
}

public sealed class WebPreview
{
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";

    /// <summary>Flat list: start, length, start, length…</summary>
    public int[] Matches { get; set; } = Array.Empty<int>();
    public bool Truncated { get; set; }
}

/// <summary>A file of the Inbox, to be read and filed from the web.</summary>
public sealed class WebInboxItem
{
    /// <summary>The backend sets the file name; the server replaces it with a signed id.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Extension { get; set; } = "";
    public long Size { get; set; }
    public string Modified { get; set; } = "";
}

/// <summary>A folder of a base where an Inbox file can go. Named by base and path inside it; the server turns that into a signed id.</summary>
public sealed class WebFolder
{
    public string Id { get; set; } = "";
    public string Base { get; set; } = "";
    public string Relative { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>"Base › parent" for telling apart folders with the same name.</summary>
    public string Where { get; set; } = "";

    /// <summary>"parecido", "favorita", "reciente" or empty.</summary>
    public string Kind { get; set; } = "";
    public string Reason { get; set; } = "";
}

/// <summary>What the web server needs from the application. Paths never leave it: files are named by index and path relative to its base.</summary>
public interface IWebBackend
{
    /// <summary>"salt:hash" as made by <see cref="PasswordHasher"/>; empty = no password set, so nobody can log in.</summary>
    string PasswordHash { get; }
    bool AllowDownloads { get; }
    IReadOnlyList<string> PublishedIndexes();
    Task<WebSearchResult> SearchAsync(string query, string index, int max, CancellationToken ct);
    Task<WebPreview> PreviewAsync(string index, string relativePath, string query, CancellationToken ct);

    /// <summary>The full path when the file is in a published index and inside its base; null otherwise.</summary>
    string ResolveFile(string index, string relativePath);

    /// <summary>The folder of the pdf.js viewer (with build/ and web/), to read PDFs in the browser; null when it is not there.</summary>
    string PdfViewerFolder { get; }

    /// <summary>Whether phones and browsers may send files and notes to the Inbox.</summary>
    bool AllowUploads { get; }

    /// <summary>SHA-256 (hex) of the key that clients without a session (shortcuts, the browser extension) send as «Authorization: Bearer»; empty = none was made.</summary>
    string UploadTokenHash { get; }

    long MaxUploadBytes { get; }

    /// <summary>The public certificate (DER) of the local authority that signed the HTTPS certificate, offered at /ca.cer so a device can install it; null when HTTPS is off.</summary>
    byte[] CaCertificate { get; }

    /// <summary>Stores the body in the Inbox. Returns the name it got. Throws <see cref="InvalidOperationException"/> with a message for the client when it is refused.</summary>
    Task<string> SaveUploadAsync(string name, Stream body, long length, string contentType);

    /// <summary>A note (text, with its page and title) and/or a capture of the page ("pdf", "md" or "both") in the Inbox. Returns what was done.</summary>
    Task<string> SaveNoteAsync(string title, string url, string text, string capture);

    // ---- filing the Inbox: only with a session, and only when allowed in the settings ----

    /// <summary>Whether the Inbox may be read and filed (moved, renamed, sent to the Recycle Bin) from the web.</summary>
    bool AllowInbox { get; }

    /// <summary>The files at the top of the Inbox, newest first (Id = file name).</summary>
    IReadOnlyList<WebInboxItem> InboxItems();

    /// <summary>The full path of a file at the top of the Inbox; null when the name is not one or the Inbox may not be filed.</summary>
    string ResolveInboxFile(string name);

    Task<WebPreview> InboxPreviewAsync(string name, CancellationToken ct);

    /// <summary>Where the file could go: folders with similar documents, then favourites and recent ones.</summary>
    Task<IReadOnlyList<WebFolder>> SuggestDestinationsAsync(string name);

    /// <summary>Folders of the bases whose name has every word of <paramref name="text"/>.</summary>
    IReadOnlyList<WebFolder> FindDestinations(string text);

    /// <summary>The three changes; each throws <see cref="InvalidOperationException"/> with a message for the client when it cannot be done. Return what was done.</summary>
    Task<string> MoveFromInboxAsync(string name, string baseName, string relativeFolder);
    Task<string> RenameInInboxAsync(string name, string newNameWithoutExtension);
    Task<string> RecycleFromInboxAsync(string name);
}

/// <summary>The key for clients that cannot log in: random, shown once, only its hash is kept.</summary>
public static class UploadToken
{
    public static string Create() => Convert.ToBase64String(RandomBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static string Hash(string token)
    {
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(token)).Select(b => b.ToString("x2")));
    }

    public static bool Verify(string token, string storedHash) =>
        !string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(storedHash) && PasswordHasher.FixedEquals(Encoding.ASCII.GetBytes(Hash(token)), Encoding.ASCII.GetBytes(storedHash));

    static byte[] RandomBytes(int count)
    {
        var bytes = new byte[count];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        return bytes;
    }
}

public static class PasswordHasher
{
    const int Iterations = 210_000;

    public static string Hash(string password)
    {
        var salt = new byte[16];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(salt);
        return Convert.ToBase64String(salt) + ":" + Convert.ToBase64String(Derive(password, salt));
    }

    public static bool Verify(string password, string stored)
    {
        if (string.IsNullOrEmpty(stored) || string.IsNullOrEmpty(password)) return false;
        var parts = stored.Split(':');
        if (parts.Length != 2) return false;
        try { return FixedEquals(Derive(password, Convert.FromBase64String(parts[0])), Convert.FromBase64String(parts[1])); }
        catch (FormatException) { return false; }
    }

    static byte[] Derive(string password, byte[] salt)
    {
        using var kdf = new Rfc2898DeriveBytes(password, salt, Iterations, HashAlgorithmName.SHA256);
        return kdf.GetBytes(32);
    }

    internal static bool FixedEquals(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        var diff = 0;
        for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }
}

/// <summary>
/// Read-only web interface: password login, search in the published indexes, text preview with the matches, optional download.
/// Local network only by design (plain HTTP): reach it from outside through a VPN.
/// </summary>
public sealed class WebServer : IDisposable
{
    const int MaxResults = 200;

    readonly IWebBackend _backend;
    readonly MiniHttpServer _http;
    readonly byte[] _idKey = new byte[32];
    readonly Dictionary<string, DateTime> _sessions = new();
    readonly Dictionary<string, (int Fails, DateTime LockedUntil, int Locks)> _failures = new();
    readonly Dictionary<string, (DateTime Window, int Count)> _rate = new();
    readonly object _gate = new();

    public Action<string> Log { get; set; }

    public WebServer(IWebBackend backend)
    {
        _backend = backend;
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(_idKey);
        _http = new MiniHttpServer(HandleAsync) { UploadLimit = () => _backend.AllowUploads ? _backend.MaxUploadBytes : 0 };
    }

    /// <param name="certificate">HTTPS with this certificate; null = plain HTTP.</param>
    public void Start(bool lan, int port, X509Certificate2 certificate = null)
    {
        _http.Log = m => Log?.Invoke(m);
        _http.Start(lan ? IPAddress.Any : IPAddress.Loopback, port, certificate);
    }

    public void Stop() => _http.Stop();

    public void Dispose() => _http.Dispose();

    // ---- ids: the client never sees a path ----

    string MakeId(string index, string relative)
    {
        var payload = Encoding.UTF8.GetBytes(index + "\n" + relative);
        using var hmac = new HMACSHA256(_idKey);
        var mac = hmac.ComputeHash(payload).Take(16).ToArray();
        return B64(payload) + "." + B64(mac);
    }

    bool TryReadId(string id, out string index, out string relative)
    {
        index = relative = "";
        var parts = (id ?? "").Split('.');
        if (parts.Length != 2) return false;
        try
        {
            var payload = FromB64(parts[0]);
            using var hmac = new HMACSHA256(_idKey);
            if (!PasswordHasher.FixedEquals(hmac.ComputeHash(payload).Take(16).ToArray(), FromB64(parts[1]))) return false;
            var text = Encoding.UTF8.GetString(payload).Split('\n');
            if (text.Length != 2) return false;
            index = text[0];
            relative = text[1];
            return true;
        }
        catch (FormatException) { return false; }
    }

    static string B64(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static byte[] FromB64(string text)
    {
        text = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(text + new string('=', (4 - text.Length % 4) % 4));
    }

    // ---- requests ----

    async Task<HttpResponse> HandleAsync(HttpRequest request)
    {
        // Reading a PDF asks for many small pieces (one connection each): with a session they do not count towards the limit, which is there for strangers
        var pdfPiece = request.Path == "/api/pdf" && IsAuthenticated(request);
        if (!pdfPiece && RateLimited(request.RemoteIp)) return Secure(HttpResponse.Error(429, "Demasiadas peticiones."));
        if (request.Path.StartsWith("/pdfjs/", StringComparison.Ordinal) && (request.Method == "GET" || request.Method == "HEAD")) return PdfViewerFile(request.Path);
        HttpResponse response;
        if (request.Path == "/ca.cer" && (request.Method == "GET" || request.Method == "HEAD"))
        {
            // Public information (no key in it): a phone opens this address once, accepts the warning, and installs the certificate
            var ca = _backend.CaCertificate;
            if (ca == null) response = HttpResponse.Error(404, "No hay certificado.");
            else
            {
                response = new HttpResponse { ContentType = "application/x-x509-ca-cert", Body = ca };
                response.Headers["Content-Disposition"] = "attachment; filename=\"anaquel-ca.cer\"";
            }
        }
        else if (request.Path == "/compartir-recibir")
        {
            // What Android shares is read by the service worker; this only answers when it is not running yet (the very first share after installing)
            response = new HttpResponse { Status = 303 };
            response.Headers["Location"] = "/?compartido=" + Uri.EscapeDataString("Abre Anaquel una vez desde su icono y vuelve a compartir.");
        }
        else if (request.Path.StartsWith("/api/", StringComparison.Ordinal)) response = await HandleApiAsync(request);
        else if (request.Method == "GET" || request.Method == "HEAD") response = Static(request.Path);
        else response = HttpResponse.Error(405, "Método no permitido.");
        return Secure(response);
    }

    static HttpResponse Secure(HttpResponse response)
    {
        // media-src blob: lets the page play back a voice note recorded in it before sending it
        response.Headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; media-src 'self' blob:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["X-Frame-Options"] = "DENY";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Cache-Control"] = "no-store";
        return response;
    }

    HttpResponse Static(string path)
    {
        var name = path == "/" ? "index.html" : path == "/compartir" ? "share.html" : path.TrimStart('/');
        if (name.Contains("..") || name.Contains("/") || name.Contains("\\")) return HttpResponse.Error(404, "No encontrado.");
        using var stream = typeof(WebServer).Assembly.GetManifestResourceStream("Anaquel.Remote.wwwroot." + name);
        if (stream == null) return HttpResponse.Error(404, "No encontrado.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var type = name.EndsWith(".html") ? "text/html; charset=utf-8" : name.EndsWith(".js") ? "text/javascript; charset=utf-8"
                 : name.EndsWith(".css") ? "text/css; charset=utf-8" : name.EndsWith(".svg") ? "image/svg+xml" : name.EndsWith(".png") ? "image/png"
                 : name.EndsWith(".webmanifest") ? "application/manifest+json; charset=utf-8" : "application/octet-stream";
        return new HttpResponse { ContentType = type, Body = memory.ToArray() };
    }

    static readonly Dictionary<string, string> ViewerTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".mjs"] = "text/javascript; charset=utf-8", [".js"] = "text/javascript; charset=utf-8", [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json", [".ftl"] = "text/plain; charset=utf-8", [".svg"] = "image/svg+xml", [".png"] = "image/png", [".gif"] = "image/gif",
        [".wasm"] = "application/wasm", [".ttf"] = "font/ttf", [".otf"] = "font/otf", [".pfb"] = "application/octet-stream", [".bcmap"] = "application/octet-stream",
        [".icc"] = "application/octet-stream",
    };

    /// <summary>
    /// The pdf.js viewer, a public library (no document in it: the PDF comes from /api/pdf, with the session). It keeps its own policy (scripts of the
    /// origin, its worker, WebAssembly, blob: images) and may be cached a day, so a phone over the VPN does not fetch its megabytes for every PDF.
    /// viewer.html gets Anaquel's script and style for the web: read only, and fetched in pieces.
    /// </summary>
    HttpResponse PdfViewerFile(string path)
    {
        var root = _backend.PdfViewerFolder;
        HttpResponse response = null;
        if (root != null)
        {
            var folder = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var candidate = Path.GetFullPath(Path.Combine(folder, path.Substring("/pdfjs/".Length).Replace('/', Path.DirectorySeparatorChar)));
            if (candidate.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
            {
                var type = ViewerTypes.TryGetValue(Path.GetExtension(candidate), out var known) ? known : "application/octet-stream";
                var bytes = File.ReadAllBytes(candidate);
                if (path == "/pdfjs/web/viewer.html")
                {
                    var html = Encoding.UTF8.GetString(bytes);
                    var hook = "<link rel=\"stylesheet\" href=\"/pdfviewer.css\" />\n<script src=\"/pdfviewer.js\"></script>\n";
                    var at = html.IndexOf("<script src=\"../build/pdf.mjs\"", StringComparison.Ordinal);
                    bytes = Encoding.UTF8.GetBytes(at < 0 ? html : html.Insert(at, hook)); // before the viewer's modules: our script must hear «webviewerloaded»
                }
                response = new HttpResponse { ContentType = type, Body = bytes };
            }
        }
        response ??= HttpResponse.Error(404, "No encontrado.");
        Secure(response);
        response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; worker-src 'self' blob:; style-src 'self'; img-src 'self' blob: data:; media-src blob:; font-src 'self' data:; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        if (response.Status == 200 && path != "/pdfjs/web/viewer.html") response.Headers["Cache-Control"] = "private, max-age=86400";
        return response;
    }

    /// <summary>
    /// A PDF for the viewer, whole or by pieces (one «Range: bytes=a-b»), so a big document starts showing after its first pages arrive instead of after all of it.
    /// </summary>
    HttpResponse PdfFile(HttpRequest request, string full)
    {
        var length = new FileInfo(full).Length;
        long start = 0, end = length - 1;
        var partial = false;
        var range = request.Header("Range");
        if (range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) && !range.Contains(","))
        {
            var spec = range.Substring(6).Split('-');
            if (spec.Length == 2)
            {
                if (spec[0].Length == 0 && long.TryParse(spec[1], out var suffix)) { start = Math.Max(0, length - suffix); partial = true; } // the last n bytes
                else if (long.TryParse(spec[0], out var from))
                {
                    start = from;
                    if (spec[1].Length > 0 && long.TryParse(spec[1], out var to)) end = Math.Min(to, length - 1);
                    partial = true;
                }
            }
            if (partial && (start >= length || start > end))
            {
                var refused = HttpResponse.Error(416, "Rango no válido.");
                refused.Headers["Content-Range"] = "bytes */" + length;
                return refused;
            }
        }

        var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = start;
        var response = new HttpResponse { Status = partial ? 206 : 200, ContentType = "application/pdf", BodyStream = stream, BodyLength = end - start + 1 };
        response.Headers["Accept-Ranges"] = "bytes";
        if (partial) response.Headers["Content-Range"] = "bytes " + start + "-" + end + "/" + length;
        response.Headers["Content-Disposition"] = "inline; filename*=UTF-8''" + Uri.EscapeDataString(Path.GetFileName(full));
        return response;
    }

    bool RateLimited(string ip)
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            _rate.TryGetValue(ip, out var entry);
            if (now - entry.Window > TimeSpan.FromMinutes(1)) entry = (now, 0);
            entry.Count++;
            _rate[ip] = entry;
            if (_rate.Count > 2000) foreach (var old in _rate.Where(r => now - r.Value.Window > TimeSpan.FromMinutes(2)).Select(r => r.Key).ToList()) _rate.Remove(old);
            return entry.Count > 600;
        }
    }

    bool IsAuthenticated(HttpRequest request)
    {
        var token = request.Cookie("aq_session");
        if (token.Length == 0) return false;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(token, out var expires) || expires < DateTime.UtcNow) { _sessions.Remove(token); return false; }
            _sessions[token] = DateTime.UtcNow.AddDays(30); // sliding
            return true;
        }
    }

    async Task<HttpResponse> HandleApiAsync(HttpRequest request)
    {
        var path = request.Path;

        // Clients that cannot keep a session (shortcuts on a phone, the browser extension) send the upload key. A browser never adds that header by itself,
        // so a request that carries a valid key does not need the anti-forgery header; a wrong key counts as a failed login.
        var bearerValid = false;
        var authorization = request.Header("Authorization");
        if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            if (Locked(request.RemoteIp)) return HttpResponse.Error(429, "Demasiados intentos. Espera unos minutos.");
            bearerValid = UploadToken.Verify(authorization.Substring(7).Trim(), _backend.UploadTokenHash);
            if (!bearerValid)
            {
                await RegisterFailureAsync(request.RemoteIp, "clave de envío incorrecta");
                return HttpResponse.Error(401, "Clave incorrecta.");
            }
        }
        if (request.Method == "POST" && !bearerValid && request.Header("X-Anaquel") != "1") return HttpResponse.Error(403, "Falta la cabecera de seguridad.");

        if (path == "/api/session" && request.Method == "GET")
            return HttpResponse.Json(new { authenticated = IsAuthenticated(request), hasPassword = !string.IsNullOrEmpty(_backend.PasswordHash), downloads = _backend.AllowDownloads, uploads = _backend.AllowUploads, pdfViewer = _backend.PdfViewerFolder != null, inbox = _backend.AllowInbox });

        if ((path == "/api/upload" || path == "/api/note") && request.Method == "POST") return await ReceiveAsync(request, bearerValid);

        if (path == "/api/login" && request.Method == "POST") return await LoginAsync(request);

        if (path == "/api/logout" && request.Method == "POST")
        {
            var token = request.Cookie("aq_session");
            lock (_gate) _sessions.Remove(token);
            var response = HttpResponse.Json(new { ok = true });
            response.Headers["Set-Cookie"] = "aq_session=; Path=/; Max-Age=0; HttpOnly; SameSite=Strict";
            return response;
        }

        if (!IsAuthenticated(request)) return HttpResponse.Error(401, "Hay que iniciar sesión.");
        // Filing the Inbox changes files: a session only (never the upload key, which stops above), and the setting must allow it
        if (path.StartsWith("/api/inbox", StringComparison.Ordinal)) return await InboxAsync(request);
        if (request.Method != "GET") return HttpResponse.Error(405, "Método no permitido.");

        switch (path)
        {
            case "/api/indexes":
                return HttpResponse.Json(_backend.PublishedIndexes());

            case "/api/search":
            {
                var query = request.Q("q").Trim();
                if (query.Length == 0) return HttpResponse.Json(new WebSearchResult());
                if (query.Length > 500) return HttpResponse.Error(400, "La búsqueda es demasiado larga.");
                var index = request.Q("idx");
                if (index.Length > 0 && !_backend.PublishedIndexes().Contains(index)) return HttpResponse.Error(400, "Índice no disponible.");
                var max = int.TryParse(request.Q("max"), out var m) ? Math.Max(1, Math.Min(m, MaxResults)) : 50;
                var result = await _backend.SearchAsync(query, index, max, CancellationToken.None);
                foreach (var hit in result.Hits) hit.Id = MakeId(hit.Index, hit.Id); // the backend put the relative path here
                return HttpResponse.Json(result);
            }

            case "/api/preview":
            {
                if (!TryReadId(request.Q("id"), out var index, out var relative)) return HttpResponse.Error(400, "Identificador no válido.");
                if (index == InboxIndex)
                {
                    if (!_backend.AllowInbox) return HttpResponse.Error(403, "Ordenar el Inbox desde la web está desactivado.");
                    var inboxPreview = await _backend.InboxPreviewAsync(relative, CancellationToken.None);
                    return inboxPreview == null ? HttpResponse.Error(404, "El fichero ya no está en el Inbox.") : HttpResponse.Json(inboxPreview);
                }
                if (!_backend.PublishedIndexes().Contains(index)) return HttpResponse.Error(403, "Índice no disponible.");
                var preview = await _backend.PreviewAsync(index, relative, request.Q("t"), CancellationToken.None);
                return preview == null ? HttpResponse.Error(404, "El fichero ya no está.") : HttpResponse.Json(preview);
            }

            case "/api/file":
            {
                if (!_backend.AllowDownloads) return HttpResponse.Error(403, "Las descargas están desactivadas.");
                if (!TryReadId(request.Q("id"), out var index, out var relative)) return HttpResponse.Error(400, "Identificador no válido.");
                var full = _backend.ResolveFile(index, relative);
                if (full == null || !File.Exists(full)) return HttpResponse.Error(404, "El fichero ya no está.");
                var info = new FileInfo(full);
                var response = new HttpResponse { ContentType = "application/octet-stream", BodyStream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), BodyLength = info.Length };
                response.Headers["Content-Disposition"] = "attachment; filename*=UTF-8''" + Uri.EscapeDataString(info.Name);
                return response;
            }

            case "/api/pdf":
            {
                // Reading it puts its bytes on the device, so it is a download as far as the settings go
                if (!_backend.AllowDownloads) return HttpResponse.Error(403, "Las descargas están desactivadas.");
                if (!TryReadId(request.Q("id"), out var index, out var relative)) return HttpResponse.Error(400, "Identificador no válido.");
                var full = index == InboxIndex ? _backend.ResolveInboxFile(relative) : _backend.ResolveFile(index, relative); // a PDF of the Inbox can be read before filing it
                if (full == null || !File.Exists(full)) return HttpResponse.Error(404, "El fichero ya no está.");
                if (!string.Equals(Path.GetExtension(full), ".pdf", StringComparison.OrdinalIgnoreCase)) return HttpResponse.Error(400, "No es un PDF.");
                return PdfFile(request, full);
            }
        }
        return HttpResponse.Error(404, "No encontrado.");
    }

    // ---- filing the Inbox ----

    /// <summary>Index name of the signed ids of Inbox files (a character no index name has, so a search id can never pass for one).</summary>
    const string InboxIndex = "\u0001inbox";
    /// <summary>Prefix of the signed ids of destination folders, followed by the base's index name.</summary>
    const string DestinationPrefix = "\u0001dest:";

    async Task<HttpResponse> InboxAsync(HttpRequest request)
    {
        if (!_backend.AllowInbox) return HttpResponse.Error(403, "Ordenar el Inbox desde la web está desactivado en Anaquel.");
        var path = request.Path;
        try
        {
            if (request.Method == "GET")
            {
                switch (path)
                {
                    case "/api/inbox":
                        var items = _backend.InboxItems();
                        foreach (var item in items) item.Id = MakeId(InboxIndex, item.Id);
                        return HttpResponse.Json(new { items });

                    case "/api/inbox/suggest":
                        if (!TryReadId(request.Q("id"), out var index, out var name) || index != InboxIndex) return HttpResponse.Error(400, "Identificador no válido.");
                        return HttpResponse.Json(SignFolders(await _backend.SuggestDestinationsAsync(name)));

                    case "/api/inbox/folders":
                        var text = request.Q("q").Trim();
                        if (text.Length > 200) return HttpResponse.Error(400, "La búsqueda es demasiado larga.");
                        return HttpResponse.Json(SignFolders(_backend.FindDestinations(text)));
                }
                return HttpResponse.Error(404, "No encontrado.");
            }
            if (request.Method != "POST") return HttpResponse.Error(405, "Método no permitido.");

            JsonElement root;
            try { root = JsonDocument.Parse(request.Body ?? "").RootElement; }
            catch (Exception) { return HttpResponse.Error(400, "Petición no válida."); }
            string Text(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            if (!TryReadId(Text("id"), out var itemIndex, out var file) || itemIndex != InboxIndex) return HttpResponse.Error(400, "Identificador no válido.");

            string message;
            switch (path)
            {
                case "/api/inbox/move":
                    if (!TryReadId(Text("dest"), out var destination, out var relative) || !destination.StartsWith(DestinationPrefix, StringComparison.Ordinal))
                        return HttpResponse.Error(400, "Carpeta no válida.");
                    message = await _backend.MoveFromInboxAsync(file, destination.Substring(DestinationPrefix.Length), relative);
                    break;
                case "/api/inbox/rename":
                    message = await _backend.RenameInInboxAsync(file, Text("name"));
                    break;
                case "/api/inbox/trash":
                    message = await _backend.RecycleFromInboxAsync(file);
                    break;
                default:
                    return HttpResponse.Error(404, "No encontrado.");
            }
            Log?.Invoke("Web: Inbox «" + file + "»: " + message + " (desde " + request.RemoteIp + ")");
            return HttpResponse.Json(new { ok = true, message });
        }
        catch (InvalidOperationException ex) { return HttpResponse.Error(400, ex.Message); } // a refusal with a message meant for the client
    }

    IReadOnlyList<WebFolder> SignFolders(IReadOnlyList<WebFolder> folders)
    {
        foreach (var folder in folders) folder.Id = MakeId(DestinationPrefix + folder.Base, folder.Relative);
        return folders;
    }

    // ---- receiving: files and notes for the Inbox ----

    static readonly JsonSerializerOptions NoteJson = new() { PropertyNameCaseInsensitive = true };

    async Task<HttpResponse> ReceiveAsync(HttpRequest request, bool bearerValid)
    {
        if (!bearerValid && !IsAuthenticated(request)) return HttpResponse.Error(401, "Hay que iniciar sesión o enviar la clave de envío.");
        if (!_backend.AllowUploads) return HttpResponse.Error(403, "El envío al Inbox está desactivado en Anaquel.");
        if (request.BodyTooLarge) return HttpResponse.Error(413, "El fichero es más grande de lo permitido (" + _backend.MaxUploadBytes / (1024 * 1024) + " MB).");

        try
        {
            if (request.Path == "/api/upload")
            {
                if (request.BodyStream == null || request.BodyLength <= 0) return HttpResponse.Error(400, "No hay fichero en la petición.");
                var name = request.Q("name");
                if (name.Length == 0) name = Uri.UnescapeDataString(request.Header("X-Filename"));
                var saved = await _backend.SaveUploadAsync(name, request.BodyStream, request.BodyLength, request.Header("Content-Type"));
                Log?.Invoke("Web: recibido «" + saved + "» (" + request.BodyLength + " bytes) desde " + request.RemoteIp);
                return HttpResponse.Json(new { ok = true, name = saved, size = request.BodyLength });
            }

            JsonElement root;
            try { root = JsonDocument.Parse(request.Body).RootElement; }
            catch (Exception) { return HttpResponse.Error(400, "Petición no válida."); }
            string Text(string key, int max)
            {
                if (!root.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.String) return "";
                var s = (v.GetString() ?? "").Trim();
                return s.Length > max ? s.Substring(0, max) : s;
            }

            var url = Text("url", 2000);
            if (url.Length > 0 && !(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                return HttpResponse.Error(400, "La dirección tiene que empezar por http:// o https://.");
            var message = await _backend.SaveNoteAsync(Text("title", 300), url, Text("text", 1_500_000), Text("capture", 10));
            Log?.Invoke("Web: nota recibida desde " + request.RemoteIp + ": " + message);
            return HttpResponse.Json(new { ok = true, message });
        }
        catch (InvalidOperationException ex) { return HttpResponse.Error(400, ex.Message); } // a refusal with a message meant for the client
    }

    bool Locked(string ip)
    {
        lock (_gate) return _failures.TryGetValue(ip, out var f) && f.LockedUntil > DateTime.UtcNow;
    }

    /// <summary>A wrong password or key: a pause, and after five in a row the address is locked out for minutes (doubling up to an hour).</summary>
    async Task RegisterFailureAsync(string ip, string what)
    {
        await Task.Delay(500);
        lock (_gate)
        {
            _failures.TryGetValue(ip, out var f);
            f.Fails++;
            if (f.Fails >= 5)
            {
                f.Locks++;
                f.Fails = 0;
                f.LockedUntil = DateTime.UtcNow.AddMinutes(Math.Min(60, 5 * (1 << Math.Min(f.Locks - 1, 4)))); // 5 min, doubling, 1 h at most
                Log?.Invoke("Web: " + ip + " bloqueada tras varios intentos fallidos");
            }
            _failures[ip] = f;
        }
        Log?.Invoke("Web: " + what + " desde " + ip);
    }

    async Task<HttpResponse> LoginAsync(HttpRequest request)
    {
        var ip = request.RemoteIp;
        if (Locked(ip)) return HttpResponse.Error(429, "Demasiados intentos. Espera unos minutos.");

        string password = "";
        try { password = JsonDocument.Parse(request.Body).RootElement.GetProperty("password").GetString() ?? ""; }
        catch (Exception) { return HttpResponse.Error(400, "Petición no válida."); }

        var ok = await Task.Run(() => PasswordHasher.Verify(password, _backend.PasswordHash));
        if (!ok)
        {
            await RegisterFailureAsync(ip, "contraseña incorrecta");
            return HttpResponse.Error(401, "Contraseña incorrecta.");
        }

        var token = B64(RandomBytes(32));
        lock (_gate)
        {
            _failures.Remove(ip);
            _sessions[token] = DateTime.UtcNow.AddDays(30);
        }
        Log?.Invoke("Web: sesión iniciada desde " + ip);
        var response = HttpResponse.Json(new { ok = true });
        response.Headers["Set-Cookie"] = "aq_session=" + token + "; Path=/; Max-Age=2592000; HttpOnly; SameSite=Strict" + (request.Tls ? "; Secure" : "");
        return response;
    }

    static byte[] RandomBytes(int count)
    {
        var bytes = new byte[count];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        return bytes;
    }
}
