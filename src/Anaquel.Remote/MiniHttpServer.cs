using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Anaquel.Remote;

public sealed class HttpRequest
{
    public string Method = "";
    public string Path = "";
    public readonly Dictionary<string, string> Query = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
    public string Body = "";
    public string RemoteIp = "";

    /// <summary>The request came over TLS (so cookies can be marked Secure).</summary>
    public bool Tls;

    /// <summary>For an upload (POST /api/upload) the body is not read into <see cref="Body"/> but left to be streamed by the handler, <see cref="BodyLength"/> bytes of it.</summary>
    public Stream BodyStream;
    public long BodyLength;

    /// <summary>The declared body is bigger than the server allows for this request; nothing was read.</summary>
    public bool BodyTooLarge;

    public string Header(string name) => Headers.TryGetValue(name, out var v) ? v : "";

    public string Cookie(string name)
    {
        foreach (var part in Header("Cookie").Split(';'))
        {
            var eq = part.IndexOf('=');
            if (eq > 0 && part.Substring(0, eq).Trim() == name) return part.Substring(eq + 1).Trim();
        }
        return "";
    }

    public string Q(string name) => Query.TryGetValue(name, out var v) ? v : "";
}

public sealed class HttpResponse
{
    public int Status = 200;
    public string ContentType = "text/plain; charset=utf-8";
    public readonly Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
    public byte[] Body = Array.Empty<byte>();

    /// <summary>When set, sent instead of <see cref="Body"/> (a download); closed after sending.</summary>
    public Stream BodyStream;
    public long BodyLength;

    static readonly System.Text.Json.JsonSerializerOptions CamelCase = new() { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };

    public static HttpResponse Json(object value, int status = 200) => new()
    {
        Status = status,
        ContentType = "application/json; charset=utf-8",
        Body = Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(value, CamelCase)),
    };

    public static HttpResponse Error(int status, string message) => Json(new { error = message }, status);
}

/// <summary>
/// A small HTTP/1.1 server on a TcpListener: one request per connection, no TLS. It exists because .NET Framework has no Kestrel and
/// HttpListener needs an administrator's URL reservation to listen on the network; a TcpListener does not.
/// </summary>
public sealed class MiniHttpServer : IDisposable
{
    const int MaxHeaderBytes = 64 * 1024; // the address of /compartir carries the selected text of a page
    const int MaxBodyBytes = 64 * 1024;
    const int MaxNoteBytes = 2 * 1024 * 1024;

    readonly Func<HttpRequest, Task<HttpResponse>> _handler;
    readonly SemaphoreSlim _slots = new(64, 64);
    readonly List<TcpListener> _listeners = new();
    CancellationTokenSource _cts;
    X509Certificate2 _certificate;

    public MiniHttpServer(Func<HttpRequest, Task<HttpResponse>> handler) { _handler = handler; }

    public Action<string> Log { get; set; }

    /// <summary>The biggest upload accepted right now, in bytes; 0 = uploads are off.</summary>
    public Func<long> UploadLimit { get; set; } = () => 0;

    /// <param name="certificate">When given, every connection is TLS (HTTPS) with this certificate; null = plain HTTP.</param>
    public void Start(IPAddress address, int port, X509Certificate2 certificate = null)
    {
        Stop();
        _certificate = certificate;
        _cts = new CancellationTokenSource();
        var main = new TcpListener(address, port);
        main.Start(64);
        _listeners.Add(main);
        _ = AcceptLoopAsync(main, _cts.Token);

        // Browsers on this computer try «localhost» as IPv6 (::1) first: refused, they fall back to IPv4 after ~250 ms, and with one request per connection
        // that was paid on every request. ::1 never leaves the computer; IPv6 on the network stays off (a public IPv6 address could be reachable from outside).
        try
        {
            var loopback6 = new TcpListener(IPAddress.IPv6Loopback, port);
            loopback6.Start(64);
            _listeners.Add(loopback6);
            _ = AcceptLoopAsync(loopback6, _cts.Token);
        }
        catch (SocketException) { } // no IPv6 on this computer
    }

    public void Stop()
    {
        _cts?.Cancel();
        foreach (var listener in _listeners) try { listener.Stop(); } catch (Exception) { }
        _listeners.Clear();
    }

    public void Dispose() => Stop();

    async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(); }
            catch (Exception) { return; } // stopped
            _ = HandleAsync(client, ct);
        }
    }

    async Task HandleAsync(TcpClient client, CancellationToken serverCt)
    {
        if (!await _slots.WaitAsync(0)) { client.Close(); return; } // too many at once
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var registration = timeout.Token.Register(() => { try { client.Close(); } catch (Exception) { } });
        try
        {
            using (client)
            {
                // Headers and body go in separate writes: with Nagle's algorithm the second waits for the client's delayed ACK (~200 ms per request),
                // which made every piece of a PDF slow even on this computer
                client.NoDelay = true;
                Stream stream = client.GetStream();
                var tls = _certificate != null;
                if (tls)
                {
                    var ssl = new SslStream(stream, false);
                    await ssl.AuthenticateAsServerAsync(_certificate, false, SslProtocols.Tls12, false); // a plain-HTTP client on this port fails here and is dropped
                    stream = ssl;
                }
                var request = await ReadRequestAsync(stream, client, tls);
                if (request?.BodyStream != null) timeout.CancelAfter(TimeSpan.FromMinutes(30)); // a big upload may take a while
                HttpResponse response;
                if (request == null) response = HttpResponse.Error(400, "Petición no válida.");
                else
                {
                    try { response = await _handler(request); }
                    catch (Exception ex)
                    {
                        Log?.Invoke("Error en " + request.Method + " " + request.Path + ": " + ex);
                        response = HttpResponse.Error(500, "Error interno."); // the detail goes to the log, never to the client
                    }
                }
                timeout.CancelAfter(TimeSpan.FromMinutes(30)); // a large download may take a while
                await WriteResponseAsync(stream, response, request?.Method == "HEAD");
            }
        }
        catch (Exception) { /* the client went away or timed out */ }
        finally { _slots.Release(); }
    }

    async Task<HttpRequest> ReadRequestAsync(Stream stream, TcpClient client, bool tls)
    {
        var buffer = new byte[MaxHeaderBytes];
        var length = 0;
        var headerEnd = -1;
        while (headerEnd < 0)
        {
            if (length == buffer.Length) return null;
            var read = await stream.ReadAsync(buffer, length, buffer.Length - length);
            if (read == 0) return null;
            length += read;
            headerEnd = IndexOf(buffer, length, new byte[] { 13, 10, 13, 10 });
        }

        var head = Encoding.ASCII.GetString(buffer, 0, headerEnd);
        var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.")) return null;

        var request = new HttpRequest { Tls = tls, Method = first[0].ToUpperInvariant(), RemoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "" };
        var target = first[1];
        var q = target.IndexOf('?');
        request.Path = Uri.UnescapeDataString(q >= 0 ? target.Substring(0, q) : target);
        if (q >= 0)
            foreach (var pair in target.Substring(q + 1).Split('&'))
            {
                if (pair.Length == 0) continue;
                var eq = pair.IndexOf('=');
                var key = Uri.UnescapeDataString((eq >= 0 ? pair.Substring(0, eq) : pair).Replace('+', ' '));
                var value = eq >= 0 ? Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' ')) : "";
                request.Query[key] = value;
            }

        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0) request.Headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
        }
        if (request.Headers.ContainsKey("Transfer-Encoding")) return null; // chunked bodies are not supported

        if (request.Headers.TryGetValue("Content-Length", out var lengthText))
        {
            if (!long.TryParse(lengthText, out var declared) || declared < 0) return null;
            if (request.Method == "POST" && request.Path == "/api/upload")
            {
                request.BodyLength = declared;
                var limit = UploadLimit();
                if (limit <= 0 || declared > limit) { request.BodyTooLarge = true; return request; }
                var buffered = (int)Math.Min(declared, length - (headerEnd + 4));
                var prefix = new byte[Math.Max(0, buffered)];
                if (prefix.Length > 0) Array.Copy(buffer, headerEnd + 4, prefix, 0, prefix.Length);
                request.BodyStream = new LimitedBodyStream(stream, prefix, declared);
                return request;
            }
            if (declared > (request.Path == "/api/note" ? MaxNoteBytes : MaxBodyBytes)) return null;
            var bodyLength = (int)declared;
            var body = new byte[bodyLength];
            var have = Math.Min(bodyLength, length - (headerEnd + 4));
            if (have > 0) Array.Copy(buffer, headerEnd + 4, body, 0, have);
            while (have < bodyLength)
            {
                var read = await stream.ReadAsync(body, have, bodyLength - have);
                if (read == 0) return null;
                have += read;
            }
            request.Body = Encoding.UTF8.GetString(body);
        }
        return request;
    }

    /// <summary>The request body as a read-only stream: what was already read together with the headers, then the connection, up to the declared length.</summary>
    sealed class LimitedBodyStream : Stream
    {
        readonly Stream _network;
        readonly byte[] _prefix;
        int _prefixAt;
        long _remaining;

        public LimitedBodyStream(Stream network, byte[] prefix, long length) { _network = network; _prefix = prefix; _remaining = length; }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (_remaining <= 0 || count == 0) return 0;
            count = (int)Math.Min(count, _remaining);
            int read;
            if (_prefixAt < _prefix.Length)
            {
                read = Math.Min(count, _prefix.Length - _prefixAt);
                Array.Copy(_prefix, _prefixAt, buffer, offset, read);
                _prefixAt += read;
            }
            else read = await _network.ReadAsync(buffer, offset, count, cancellationToken);
            _remaining -= read;
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    static int IndexOf(byte[] data, int length, byte[] pattern)
    {
        for (var i = 0; i <= length - pattern.Length; i++)
        {
            var match = true;
            for (var j = 0; j < pattern.Length && match; j++) match = data[i + j] == pattern[j];
            if (match) return i;
        }
        return -1;
    }

    static string Reason(int status) => status switch
    {
        200 => "OK", 204 => "No Content", 206 => "Partial Content", 303 => "See Other", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found",
        405 => "Method Not Allowed", 413 => "Payload Too Large", 416 => "Range Not Satisfiable", 429 => "Too Many Requests", _ => status >= 500 ? "Internal Server Error" : "OK",
    };

    static async Task WriteResponseAsync(Stream stream, HttpResponse response, bool headOnly)
    {
        var length = response.BodyStream != null ? response.BodyLength : response.Body.Length;
        var head = new StringBuilder();
        head.Append("HTTP/1.1 ").Append(response.Status).Append(' ').Append(Reason(response.Status)).Append("\r\n");
        head.Append("Content-Type: ").Append(response.ContentType).Append("\r\n");
        head.Append("Content-Length: ").Append(length).Append("\r\n");
        head.Append("Connection: close\r\n");
        foreach (var header in response.Headers) head.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
        head.Append("\r\n");
        var bytes = Encoding.ASCII.GetBytes(head.ToString());
        await stream.WriteAsync(bytes, 0, bytes.Length);
        if (headOnly) { response.BodyStream?.Dispose(); return; }

        if (response.BodyStream != null)
        {
            using (response.BodyStream)
            {
                // Never more than announced: a range of a file is its stream, already at the start, with the length of the range
                var chunk = new byte[64 * 1024];
                var left = response.BodyLength;
                int read;
                while (left > 0 && (read = await response.BodyStream.ReadAsync(chunk, 0, (int)Math.Min(chunk.Length, left))) > 0)
                {
                    await stream.WriteAsync(chunk, 0, read);
                    left -= read;
                }
            }
        }
        else if (response.Body.Length > 0) await stream.WriteAsync(response.Body, 0, response.Body.Length);
        await stream.FlushAsync();
    }
}
