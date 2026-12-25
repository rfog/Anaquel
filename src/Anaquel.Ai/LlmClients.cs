using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Anaquel.Ai;

public sealed class LlmException : Exception
{
    public LlmException(string message, Exception inner = null) : base(message, inner) { }
}

/// <summary>A client that may answer with another model than the one asked for (a task's model with the default one behind it).</summary>
public interface ISubstitutingLlmClient
{
    /// <summary>The model that answered the last requests made with <paramref name="requested"/>.</summary>
    string ModelUsed(string requested);
}

public static class LlmModels
{
    /// <summary>The model to name in what is written (notes, logs): the one that really answered.</summary>
    public static string Used(ILlmClient client, string requested) => client is ISubstitutingLlmClient substituting ? substituting.ModelUsed(requested) : requested;
}

public interface ILlmClient
{
    string DisplayName { get; }

    /// <summary>Model ids the provider offers for text generation.</summary>
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct);

    Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct);

    /// <summary>Approximate characters of input one request may carry; drives how long texts are split.</summary>
    int MaxInputChars { get; }
}

/// <summary>Shared HTTP plumbing: one client, per-request timeouts, and errors that never echo credentials.</summary>
public abstract class LlmClientBase : ILlmClient
{
    // One HttpClient for the process (sockets are not released on dispose); per-request timeouts via CancellationToken.
    static readonly HttpClient Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

    static LlmClientBase()
    {
        // .NET Framework may default to old TLS versions; the providers require 1.2 or later
        System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
    }

    public abstract string DisplayName { get; }
    public abstract int MaxInputChars { get; }

    public abstract Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct);

    public abstract Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct);

    protected static async Task<JsonNode> SendAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken ct)
    {
        using (var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeoutSource.CancelAfter(timeout);
            try
            {
                using (var response = await Http.SendAsync(request, timeoutSource.Token).ConfigureAwait(false))
                {
                    var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw new LlmException("HTTP " + (int)response.StatusCode + ": " + ExtractError(body));

                    return JsonNode.Parse(body) ?? throw new LlmException("Respuesta vacía del servidor.");
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new LlmException("Tiempo de espera agotado (" + timeout.TotalSeconds.ToString("0") + " s).");
            }
            catch (HttpRequestException ex)
            {
                throw new LlmException("No se pudo conectar: " + ex.Message, ex);
            }
            catch (JsonException ex)
            {
                throw new LlmException("La respuesta del servidor no es JSON válido.", ex);
            }
        }
    }

    protected static HttpRequestMessage Json(HttpMethod method, string url, JsonNode body = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (body != null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return request;
    }

    // Providers put the useful part under error.message / error; a short excerpt is enough for the user.
    static string ExtractError(string body)
    {
        try
        {
            var node = JsonNode.Parse(body);
            var message = node?["error"]?["message"]?.GetValue<string>() ?? node?["error"]?.ToString() ?? node?["message"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(message)) return message.Length > 400 ? message.Substring(0, 400) + "…" : message;
        }
        catch (JsonException) { } // not JSON: fall through to the raw excerpt

        return body.Length > 300 ? body.Substring(0, 300) + "…" : body;
    }
}

/// <summary>
/// Sampling and reasoning for the LM Studio models whose id contains <see cref="Match"/> (the first one that matches wins). Empty fields
/// leave the request as it was: the caller's temperature, nothing else sent.
/// </summary>
public sealed class LmStudioProfile
{
    public string Match { get; set; } = "";

    /// <summary>Replaces the caller's temperature (some models loop with the low ones used for translating).</summary>
    public double? Temperature { get; set; }
    public double? TopP { get; set; }
    public int? TopK { get; set; }
    public int? MaxOutputTokens { get; set; }

    /// <summary>The «reasoning» of LM Studio's own API for every task ("off", "on", "low", "medium", "high"; "" = not sent).</summary>
    public string Reasoning { get; set; } = "";

    /// <summary>Per task ("summary", "translate", "ask"), over <see cref="Reasoning"/>.</summary>
    public Dictionary<string, string> TaskReasoning { get; set; } = new Dictionary<string, string>();

    public string ReasoningFor(string task) =>
        task != null && TaskReasoning != null && TaskReasoning.TryGetValue(task, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : (Reasoning ?? "").Trim();

    /// <summary>
    /// Measured with LM Studio on a Mac M5 Max: Gemma 4 loops with a low temperature and only thinks when it helps (questions about
    /// documents); gpt-oss summarises worse with «low» (wrong dates, facts swapped round).
    /// </summary>
    public static List<LmStudioProfile> Defaults() => new List<LmStudioProfile>
    {
        new LmStudioProfile
        {
            Match = "gemma-4", Temperature = 1.0, TopP = 0.95, TopK = 64, Reasoning = "off",
            TaskReasoning = new Dictionary<string, string> { ["ask"] = "on" },
        },
        new LmStudioProfile { Match = "gpt-oss", Reasoning = "medium" },
    };

    public static LmStudioProfile For(IEnumerable<LmStudioProfile> profiles, string model) =>
        profiles?.FirstOrDefault(p => p != null && !string.IsNullOrWhiteSpace(p.Match) && (model ?? "").IndexOf(p.Match.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
}

/// <summary>How the LM Studio client talks to the server; null = the OpenAI-compatible API, as before (and for other servers).</summary>
public sealed class LmStudioOptions
{
    /// <summary>LM Studio's own API (POST /api/v1/chat): the only one that applies «reasoning», and the one that says when an answer was cut.</summary>
    public bool NativeApi { get; set; } = true;
    public List<LmStudioProfile> Profiles { get; set; } = LmStudioProfile.Defaults();

    /// <summary>The task the client is for ("summary", "translate", "ask"; null = none), which picks the profile's reasoning.</summary>
    public string Task { get; set; }

    /// <summary>When the profile does not say. Reasoning counts too, so it is generous.</summary>
    public int MaxOutputTokens { get; set; } = 16384;
}

/// <summary>LM Studio (and any OpenAI-compatible local server such as Ollama).</summary>
public sealed class LmStudioClient : LlmClientBase
{
    readonly string _baseUrl;
    readonly string _serverUrl;
    readonly string _token;
    readonly LmStudioOptions _options;

    public LmStudioClient(string baseUrl, string token, LmStudioOptions options = null)
    {
        var url = baseUrl.Trim().TrimEnd('/');

        // People paste either http://host:1234 or http://host:1234/v1; the OpenAI API lives under /v1, LM Studio's own under /api/v1.
        _baseUrl = url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? url : url + "/v1";
        _serverUrl = _baseUrl.Substring(0, _baseUrl.Length - "/v1".Length);
        _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        _options = options;
    }

    public override string DisplayName => "LM Studio";

    // Local models often run with 8-32k tokens of context; stay well inside it and let the splitter do the rest.
    public override int MaxInputChars => 24_000;

    public override async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
    {
        var json = await SendAsync(Authorize(Json(HttpMethod.Get, _baseUrl + "/models")), TimeSpan.FromSeconds(20), ct);
        var data = json["data"]?.AsArray();
        if (data == null) return new List<string>();
        return data.Select(m => m?["id"]?.GetValue<string>())
                   .Where(id => !string.IsNullOrWhiteSpace(id) && id.IndexOf("embed", StringComparison.OrdinalIgnoreCase) < 0)
                   .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                   .ToList();
    }

    public override async Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct)
    {
        if (_options != null && _options.NativeApi) return await CompleteNativeAsync(system, prompt, model, temperature, ct);

        var profile = LmStudioProfile.For(_options?.Profiles, model);
        var body = new JsonObject
        {
            ["model"] = model,
            ["temperature"] = profile?.Temperature ?? temperature,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = prompt }),
        };

        // Loading a model on first use (JIT) can take minutes, and a long text is generated at local speeds.
        var json = await SendAsync(Authorize(Json(HttpMethod.Post, _baseUrl + "/chat/completions", body)), TimeSpan.FromMinutes(30), ct);
        var text = json["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(text) ? throw new LlmException("El modelo no devolvió texto.") : text.Trim();
    }

    async Task<string> CompleteNativeAsync(string system, string prompt, string model, double temperature, CancellationToken ct)
    {
        var profile = LmStudioProfile.For(_options.Profiles, model);
        var maxTokens = profile?.MaxOutputTokens ?? _options.MaxOutputTokens;
        var body = new JsonObject
        {
            ["model"] = model,
            ["system_prompt"] = system,
            ["input"] = prompt,
            ["temperature"] = profile?.Temperature ?? temperature,
            ["max_output_tokens"] = maxTokens,
            ["stream"] = false,
            ["store"] = false,
        };
        if (profile?.TopP != null) body["top_p"] = profile.TopP.Value;
        if (profile?.TopK != null) body["top_k"] = profile.TopK.Value;
        var reasoning = profile?.ReasoningFor(_options.Task) ?? "";
        // A value the model does not support comes back as an HTTP error, which is shown as it is
        if (reasoning.Length > 0) body["reasoning"] = reasoning;

        var json = await SendAsync(Authorize(Json(HttpMethod.Post, _serverUrl + "/api/v1/chat", body)), TimeSpan.FromMinutes(30), ct);
        var text = new StringBuilder();
        foreach (var item in json["output"]?.AsArray() ?? new JsonArray())
        {
            if (item?["type"]?.GetValue<string>() != "message") continue; // "reasoning" items are the thinking
            var content = item["content"];
            if (content is JsonValue) text.Append(content.GetValue<string>());
            else if (content is JsonArray parts) foreach (var part in parts) text.Append(part?["text"]?.GetValue<string>());
        }

        // No finish reason in this API: an answer that used every token it was allowed was cut short
        var stats = json["stats"];
        var used = stats?["total_output_tokens"]?.GetValue<int>() ?? 0;
        if (used >= maxTokens)
        {
            var thinking = stats?["reasoning_output_tokens"]?.GetValue<int>() ?? 0;
            throw new LlmException("La respuesta de " + model + " se cortó: llegó al tope de " + maxTokens + " tokens de salida" +
                                   (thinking > 0 ? " (" + thinking + " de ellos razonando)" : "") + ".");
        }

        return text.Length == 0 || string.IsNullOrWhiteSpace(text.ToString()) ? throw new LlmException("El modelo no devolvió texto.") : text.ToString().Trim();
    }

    HttpRequestMessage Authorize(HttpRequestMessage request)
    {
        if (_token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return request;
    }
}

public sealed class GeminiClient : LlmClientBase
{
    const string DefaultBaseUrl = "https://generativelanguage.googleapis.com/v1beta";
    readonly string _apiKey;
    readonly string _baseUrl;

    /// <param name="baseUrl">Only for tests against a local mock; the real endpoint is the default.</param>
    public GeminiClient(string apiKey, string baseUrl = null)
    {
        _apiKey = apiKey.Trim();
        _baseUrl = (baseUrl ?? DefaultBaseUrl).TrimEnd('/');
    }

    public override string DisplayName => "Gemini";

    public override int MaxInputChars => 300_000;

    public override async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
    {
        var models = new List<string>();
        string pageToken = null;
        do
        {
            var url = _baseUrl + "/models?pageSize=1000" + (pageToken == null ? "" : "&pageToken=" + Uri.EscapeDataString(pageToken));
            var json = await SendAsync(WithKey(Json(HttpMethod.Get, url)), TimeSpan.FromSeconds(30), ct);
            foreach (var model in json["models"]?.AsArray() ?? new JsonArray())
            {
                var methods = model?["supportedGenerationMethods"]?.AsArray().Select(m => m?.GetValue<string>()).ToList();
                var name = model?["name"]?.GetValue<string>();
                if (name != null && methods != null && methods.Contains("generateContent"))
                    models.Add(name.StartsWith("models/") ? name.Substring("models/".Length) : name);
            }

            pageToken = json["nextPageToken"]?.GetValue<string>();
        }
        while (!string.IsNullOrEmpty(pageToken));

        return models.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public override async Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = system }) },
            ["contents"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray(new JsonObject { ["text"] = prompt }),
            }),
            ["generationConfig"] = new JsonObject { ["temperature"] = temperature },
        };

        var json = await SendAsync(WithKey(Json(HttpMethod.Post, _baseUrl + "/models/" + Uri.EscapeDataString(model) + ":generateContent", body)),
            TimeSpan.FromMinutes(10), ct);

        var parts = json["candidates"]?[0]?["content"]?["parts"]?.AsArray();
        var text = parts == null ? null : string.Concat(parts.Select(p => p?["text"]?.GetValue<string>()));
        if (string.IsNullOrWhiteSpace(text))
        {
            var blocked = json["promptFeedback"]?["blockReason"]?.GetValue<string>();
            throw new LlmException(blocked == null ? "Gemini no devolvió texto." : "Gemini bloqueó la petición (" + blocked + ").");
        }

        return text.Trim();
    }

    // Key in a header, not in the URL: URLs end up in logs and exception messages.
    HttpRequestMessage WithKey(HttpRequestMessage request)
    {
        request.Headers.Add("x-goog-api-key", _apiKey);
        return request;
    }
}

public sealed class ClaudeClient : LlmClientBase
{
    const string DefaultBaseUrl = "https://api.anthropic.com/v1";
    readonly string _apiKey;
    readonly string _baseUrl;

    /// <param name="baseUrl">Only for tests against a local mock; the real endpoint is the default.</param>
    public ClaudeClient(string apiKey, string baseUrl = null)
    {
        _apiKey = apiKey.Trim();
        _baseUrl = (baseUrl ?? DefaultBaseUrl).TrimEnd('/');
    }

    public override string DisplayName => "Claude";

    public override int MaxInputChars => 300_000;

    public override async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
    {
        var json = await SendAsync(Authorize(Json(HttpMethod.Get, _baseUrl + "/models?limit=1000")), TimeSpan.FromSeconds(30), ct);
        var data = json["data"]?.AsArray();
        if (data == null) return new List<string>();
        return data.Select(m => m?["id"]?.GetValue<string>()).Where(id => !string.IsNullOrWhiteSpace(id)).ToList();
    }

    public override async Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = 8192,
            ["temperature"] = temperature,
            ["system"] = system,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
        };

        var json = await SendAsync(Authorize(Json(HttpMethod.Post, _baseUrl + "/messages", body)), TimeSpan.FromMinutes(10), ct);
        var blocks = json["content"]?.AsArray();
        var text = blocks == null
            ? null
            : string.Concat(blocks.Where(b => b?["type"]?.GetValue<string>() == "text").Select(b => b?["text"]?.GetValue<string>()));
        return string.IsNullOrWhiteSpace(text) ? throw new LlmException("Claude no devolvió texto.") : text.Trim();
    }

    HttpRequestMessage Authorize(HttpRequestMessage request)
    {
        request.Headers.Add("x-api-key", _apiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");
        return request;
    }
}

public static class LlmClientFactory
{
    public const string LmStudio = "LmStudio";
    public const string Gemini = "Gemini";
    public const string Claude = "Claude";

    /// <param name="lmStudio">How to talk to LM Studio; null = its OpenAI-compatible API.</param>
    public static ILlmClient Create(string provider, string lmStudioUrl, string apiKeyOrToken, LmStudioOptions lmStudio = null)
    {
        switch (provider)
        {
            case LmStudio:
                if (string.IsNullOrWhiteSpace(lmStudioUrl)) throw new LlmException("Falta la URL de LM Studio.");
                return new LmStudioClient(lmStudioUrl, apiKeyOrToken, lmStudio);
            case Gemini:
                if (string.IsNullOrWhiteSpace(apiKeyOrToken)) throw new LlmException("Falta la clave de API de Gemini.");
                return new GeminiClient(apiKeyOrToken);
            case Claude:
                if (string.IsNullOrWhiteSpace(apiKeyOrToken)) throw new LlmException("Falta la clave de API de Claude.");
                return new ClaudeClient(apiKeyOrToken);
            default:
                throw new LlmException("Proveedor desconocido: " + provider);
        }
    }
}
