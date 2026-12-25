using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Anaquel
{
    internal sealed class McpException : Exception
    {
        public McpException(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>How this computer reaches DEVONthink on the Mac (per computer: config.json, never the shared file). The token is in the SecretStore.</summary>
    internal sealed class DevonthinkSettings
    {
        /// <summary>Shows the «DEVONthink» branch under the Inbox.</summary>
        public bool Enabled { get; set; }

        /// <summary>Name or IP of the Mac (LAN or VPN). Its MCP server listens on every interface.</summary>
        public string Host { get; set; } = "";
        public int Port { get; set; } = 8420;
        public int MaxResults { get; set; } = 200;

        /// <summary>The databases read last time, and which of them the tree shows. Empty = read them when the branch opens, and show all.</summary>
        public List<DevonthinkDatabase> Databases { get; set; } = new List<DevonthinkDatabase>();
    }

    internal sealed class DevonthinkDatabase
    {
        public string Name { get; set; } = "";
        public string Uuid { get; set; } = "";
        public string RootUuid { get; set; } = "";
        public bool Show { get; set; } = true;
    }

    /// <summary>A database or group in the tree: what the list shows when it is selected.</summary>
    internal sealed class DevonthinkGroup
    {
        public DevonthinkGroup(string databaseUuid, string databaseName, string groupUuid, string title, bool isDatabase)
        {
            DatabaseUuid = databaseUuid;
            DatabaseName = databaseName;
            GroupUuid = groupUuid;
            Title = title;
            IsDatabase = isDatabase;
        }

        public string DatabaseUuid { get; }
        public string DatabaseName { get; }
        public string GroupUuid { get; }
        public string Title { get; }
        public bool IsDatabase { get; }
        public string Path => IsDatabase ? DatabaseName : DatabaseName + " › " + Title;
    }

    /// <summary>A record of DEVONthink in the list: a group to go into, or a document to preview as text.</summary>
    internal sealed class DevonthinkItem
    {
        public DevonthinkItem(string uuid, string name, string type, string kind, DateTime modified, string databaseUuid, string databaseName, string location)
        {
            Uuid = uuid;
            Name = name;
            Type = type;
            Kind = kind;
            Modified = modified;
            DatabaseUuid = databaseUuid;
            DatabaseName = databaseName;
            Location = location;
        }

        public string Uuid { get; }
        public string Name { get; }
        public string Type { get; }
        public string Kind { get; }
        public DateTime Modified { get; }
        public string DatabaseUuid { get; }
        public string DatabaseName { get; }
        public string Location { get; }

        /// <summary>Set for search results, whose rows say where each record is.</summary>
        public bool ShowWhere { get; set; }

        /// <summary>Groups and smart groups (whose type DEVONthink spells in more than one way): they hold records instead of being a document.</summary>
        public bool IsGroup => Type.IndexOf("group", StringComparison.OrdinalIgnoreCase) >= 0 || Kind.IndexOf("group", StringComparison.OrdinalIgnoreCase) >= 0;
        public bool IsDatabase => Kind == DevonthinkService.DatabaseKind;
        public string ItemUrl => "x-devonthink-item://" + Uuid;
        public string Icon => IsDatabase ? "Database" : IsGroup ? (Kind.IndexOf("smart", StringComparison.OrdinalIgnoreCase) >= 0 ? "FolderSearchOutline" : "FolderOutline") : "FileDocumentOutline";

        public string Details => string.Join(" · ", new[]
        {
            IsDatabase ? Kind : IsGroup ? (Kind.IndexOf("smart", StringComparison.OrdinalIgnoreCase) >= 0 ? "Grupo inteligente" : "Grupo") : Kind,
            Modified == DateTime.MinValue ? "" : Modified.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
            ShowWhere ? DatabaseName + (Location.Length > 1 ? " " + Location : "") : "",
        }.Where(part => !string.IsNullOrWhiteSpace(part)));

        public string Tooltip => Name + "\n" + DatabaseName + Location;
        public override string ToString() => Name;
    }

    internal sealed class DevonthinkSearchResult
    {
        public DevonthinkSearchResult(List<DevonthinkItem> items, int total) { Items = items; Total = total; }
        public List<DevonthinkItem> Items { get; }
        public int Total { get; }
    }

    /// <summary>
    /// A minimal MCP client over HTTP (JSON-RPC in POST bodies; the answer is plain JSON or a one-event stream) with a bearer token. Ported from
    /// AnaquelMac (MacMcpClient.cs, itself from DeskPanel for macOS), with a configurable host: here DEVONthink runs on another computer. Used per
    /// operation (connect, call, dispose), so there is no session to keep alive between clicks.
    /// </summary>
    internal sealed class McpClient : IDisposable
    {
        const string ProtocolVersion = "2025-03-26";

        // One HttpClient for the process; each operation has its own timeout through the cancellation token
        static readonly HttpClient Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        readonly Uri _endpoint;
        readonly string _token;
        string _sessionId;
        int _nextId;

        McpClient(Uri endpoint, string token)
        {
            _endpoint = endpoint;
            _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        }

        public static Uri EndpointFor(string host, int port)
        {
            var name = (host ?? "").Trim();
            if (name.Length == 0) throw new McpException("Falta el nombre o la IP del Mac (Configuración › DEVONthink).");
            // An IPv6 address goes between brackets in a URL
            if (name.Contains(":") && !name.StartsWith("[")) name = "[" + name + "]";
            if (!Uri.TryCreate("http://" + name + ":" + port + "/mcp", UriKind.Absolute, out var uri))
                throw new McpException("«" + host + "» no es un nombre ni una IP válidos.");
            return uri;
        }

        public static async Task<McpClient> ConnectAsync(string host, int port, string token, CancellationToken ct)
        {
            var client = new McpClient(EndpointFor(host, port), token);
            await client.RequestAsync("initialize", new JsonObject
            {
                ["protocolVersion"] = ProtocolVersion,
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "Anaquel", ["version"] = "1" },
            }, ct).ConfigureAwait(false);
            await client.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, ct).ConfigureAwait(false);
            return client;
        }

        /// <summary>Calls a tool and returns the text of its answer (DEVONthink answers with one JSON document as text).</summary>
        public async Task<string> CallToolAsync(string name, JsonObject arguments, CancellationToken ct)
        {
            var result = await RequestAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments }, ct).ConfigureAwait(false);
            var text = string.Concat((result?["content"] as JsonArray ?? new JsonArray())
                .Select(part => part?["type"]?.GetValue<string>() == "text" ? part["text"]?.GetValue<string>() : null)
                .Where(t => t != null));
            if (result?["isError"]?.GetValue<bool>() == true) throw new McpException("DEVONthink devolvió un error en «" + name + "»: " + text);
            return text;
        }

        public void Dispose() { } // the HttpClient is shared; a session is not closed explicitly (the server drops idle ones)

        async Task<JsonNode> RequestAsync(string method, JsonObject parameters, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref _nextId);
            var response = await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }, ct).ConfigureAwait(false)
                           ?? throw new McpException("El servidor MCP no respondió a «" + method + "».");
            var error = response["error"];
            if (error != null) throw new McpException("Error MCP en «" + method + "»: " + (error["message"]?.GetValue<string>() ?? error.ToJsonString()));
            return response["result"];
        }

        async Task<JsonNode> SendAsync(JsonObject message, CancellationToken ct)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, _endpoint) { Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json") })
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                if (_token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                if (_sessionId != null) request.Headers.Add("Mcp-Session-Id", _sessionId);

                HttpResponseMessage response;
                try { response = await Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false); }
                catch (HttpRequestException ex)
                {
                    throw new McpException("No se pudo conectar con DEVONthink en " + _endpoint.Host + ":" + _endpoint.Port +
                                           " (¿está el Mac encendido y despierto, DEVONthink abierto y su servidor MCP activo?): " + Innermost(ex), ex);
                }

                using (response)
                {
                    if (response.Headers.TryGetValues("Mcp-Session-Id", out var session)) _sessionId = session.FirstOrDefault();
                    if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                        throw new McpException("El servidor MCP de DEVONthink rechazó el token (401). Revisa el token en Configuración › DEVONthink.");
                    var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw new McpException("El servidor MCP de DEVONthink respondió HTTP " + (int)response.StatusCode + ": " + (body.Length > 200 ? body.Substring(0, 200) + "…" : body));
                    if (message["id"] == null || string.IsNullOrWhiteSpace(body)) return null;

                    if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
                    {
                        // Each event carries one message in its data: lines; the one with an id is the answer
                        foreach (var data in body.Split('\n').Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l.Substring(5).Trim()))
                        {
                            var node = JsonNode.Parse(data);
                            if (node?["id"] != null) return node;
                        }
                        return null;
                    }

                    return JsonNode.Parse(body);
                }
            }
        }

        static string Innermost(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            return ex.Message;
        }
    }

    /// <summary>
    /// DEVONthink of the Mac through its MCP server, read-only tools only (databases, children of a group, search, the text of a record), as
    /// AnaquelMac does. Each operation opens its own session. The record's file is on the Mac, so the preview is its text sent over the network.
    /// </summary>
    internal static class DevonthinkService
    {
        public const string TokenSecret = "devonthink-mcp-token";
        public const string DatabaseKind = "Base de datos";

        public static async Task<List<DevonthinkDatabase>> ReadDatabasesAsync(DevonthinkSettings settings, string token, CancellationToken ct)
        {
            using (var client = await McpClient.ConnectAsync(settings.Host, settings.Port, token, ct).ConfigureAwait(false))
            {
                var databases = new List<DevonthinkDatabase>();
                foreach (var entry in Array(JsonNode.Parse(await client.CallToolAsync("get_databases", new JsonObject(), ct).ConfigureAwait(false))))
                {
                    var uuid = entry?["uuid"]?.GetValue<string>();
                    if (string.IsNullOrEmpty(uuid)) continue;
                    databases.Add(new DevonthinkDatabase
                    {
                        Name = entry["name"]?.GetValue<string>() ?? uuid,
                        Uuid = uuid,
                        RootUuid = entry["rootUUID"]?.GetValue<string>() ?? "",
                    });
                }
                return databases.OrderBy(database => database.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }

        /// <summary>Everything inside a group (pages of 500 until the total), groups first.</summary>
        public static async Task<List<DevonthinkItem>> ChildrenAsync(DevonthinkSettings settings, string token, string groupUuid, CancellationToken ct)
        {
            using (var client = await McpClient.ConnectAsync(settings.Host, settings.Port, token, ct).ConfigureAwait(false))
            {
                var items = new List<DevonthinkItem>();
                for (var offset = 0; ; offset += 500)
                {
                    var page = JsonNode.Parse(await client.CallToolAsync("get_record_children",
                        new JsonObject { ["uuid"] = groupUuid, ["offset"] = offset, ["limit"] = 500 }, ct).ConfigureAwait(false));
                    var batch = page?["items"] as JsonArray ?? new JsonArray();
                    items.AddRange(batch.Select(ToItem).Where(item => item != null));
                    var total = page?["total"]?.GetValue<int>() ?? 0;
                    if (batch.Count == 0 || offset + batch.Count >= total || offset >= 50000) break;
                }
                return items.OrderBy(item => item.IsGroup ? 0 : 1).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }

        /// <param name="databaseUuid">Null = every open database.</param>
        /// <param name="groupUuid">Only inside this group (and its subgroups), or null.</param>
        public static async Task<DevonthinkSearchResult> SearchAsync(DevonthinkSettings settings, string token, string query, string databaseUuid, string groupUuid, CancellationToken ct)
        {
            using (var client = await McpClient.ConnectAsync(settings.Host, settings.Port, token, ct).ConfigureAwait(false))
            {
                var arguments = new JsonObject { ["query"] = query, ["limit"] = Math.Max(1, Math.Min(settings.MaxResults, 1000)) };
                if (!string.IsNullOrEmpty(databaseUuid)) arguments["database_uuid"] = databaseUuid;
                if (!string.IsNullOrEmpty(groupUuid)) arguments["group_uuid"] = groupUuid;
                var root = JsonNode.Parse(await client.CallToolAsync("search_records", arguments, ct).ConfigureAwait(false)) ?? throw new McpException("Respuesta vacía de search_records.");
                var items = (root["results"] as JsonArray ?? new JsonArray()).Select(ToItem).Where(item => item != null).ToList();
                foreach (var item in items) item.ShowWhere = true;
                return new DevonthinkSearchResult(items, root["total"]?.GetValue<int>() ?? items.Count);
            }
        }

        /// <summary>
        /// The text of a document, for the preview: <c>get_record_text</c> (its plain text, which DEVONthink also has for PDFs) and, when that gives
        /// nothing, <c>extract_record_content</c>. Their answers are read loosely (plain text, or JSON with the text in a field or in sections),
        /// because only the browsing tools were measured on the Mac. Null when neither gives text.
        /// </summary>
        public static async Task<string> TextAsync(DevonthinkSettings settings, string token, string uuid, CancellationToken ct)
        {
            using (var client = await McpClient.ConnectAsync(settings.Host, settings.Port, token, ct).ConfigureAwait(false))
            {
                McpException first = null;
                foreach (var tool in new[] { "get_record_text", "extract_record_content" })
                {
                    try
                    {
                        var text = TextOf(await client.CallToolAsync(tool, new JsonObject { ["uuid"] = uuid }, ct).ConfigureAwait(false));
                        if (!string.IsNullOrWhiteSpace(text)) return text;
                    }
                    catch (McpException ex) { first = first ?? ex; }
                }
                if (first != null) throw first;
                return null;
            }
        }

        /// <summary>The text inside a tool's answer: the answer itself, or the first text field of its JSON, or its sections joined.</summary>
        internal static string TextOf(string answer)
        {
            if (string.IsNullOrWhiteSpace(answer)) return null;
            var trimmed = answer.TrimStart();
            if (!trimmed.StartsWith("{") && !trimmed.StartsWith("[")) return answer;
            JsonNode node;
            try { node = JsonNode.Parse(answer); }
            catch (System.Text.Json.JsonException) { return answer; }
            return FromNode(node) ?? answer;
        }

        static string FromNode(JsonNode node)
        {
            if (node is JsonValue value) return value.TryGetValue<string>(out var s) ? s : null;
            if (node is JsonArray array)
            {
                var parts = array.Select(FromNode).Where(part => !string.IsNullOrWhiteSpace(part)).ToList();
                return parts.Count == 0 ? null : string.Join("\n\n", parts);
            }
            if (node is JsonObject obj)
            {
                foreach (var key in new[] { "text", "plainText", "plain_text", "content", "markdown", "body" })
                {
                    var found = obj[key] == null ? null : FromNode(obj[key]);
                    if (!string.IsNullOrWhiteSpace(found)) return found;
                }
                foreach (var key in new[] { "sections", "pages", "chunks", "items" })
                {
                    var found = obj[key] == null ? null : FromNode(obj[key]);
                    if (!string.IsNullOrWhiteSpace(found)) return found;
                }
            }
            return null;
        }

        static IEnumerable<JsonNode> Array(JsonNode node) => node as JsonArray ?? (node?["databases"] as JsonArray) ?? new JsonArray();

        static DevonthinkItem ToItem(JsonNode node)
        {
            var uuid = node?["uuid"]?.GetValue<string>();
            if (string.IsNullOrEmpty(uuid)) return null;
            string Text(string name) => node[name]?.GetValue<string>() ?? "";
            var modified = DateTime.TryParse(Text("modificationDate"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeLocal, out var date)
                ? date : DateTime.MinValue;
            return new DevonthinkItem(uuid, Text("name"), Text("type"), Text("kind"), modified, Text("databaseUUID"), Text("databaseName"), Text("location"));
        }
    }
}
