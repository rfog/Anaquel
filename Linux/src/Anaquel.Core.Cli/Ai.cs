using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Ai;

namespace Anaquel.Core.Cli
{
    /// <summary>The «Ai» section of config.json, same names as the Windows app. Local to each computer; the keys are not here.</summary>
    internal sealed class AiSettings
    {
        public string Provider { get; set; } = LlmClientFactory.LmStudio;
        public string LmStudioUrl { get; set; } = "http://localhost:1234/v1";
        public string LmStudioModel { get; set; } = "";
        public string GeminiModel { get; set; } = "gemini-2.5-pro";
        public string ClaudeModel { get; set; } = "claude-sonnet-5-5";
        public double Temperature { get; set; } = 0.4;
        public string Language { get; set; } = "español";
        public Dictionary<string, string> TaskModels { get; set; } = new Dictionary<string, string>();

        /// <summary>LM Studio's own API (reasoning, sampling profiles per model, cut-off detection); the OpenAI-compatible one is used when it is off.</summary>
        public bool LmStudioNativeApi { get; set; } = true;

        /// <summary>When the model of a task does not answer, ask before using the default one (the shell shows the question; run alone, the default is used and a warning is written).</summary>
        public bool AskBeforeFallback { get; set; } = true;

        /// <summary>Sampling and reasoning per model (null = the built-in ones, <see cref="LmStudioProfile.Defaults"/>).</summary>
        public List<LmStudioProfile> LmStudioProfiles { get; set; }

        public static AiSettings Load(Env env)
        {
            var file = Path.Combine(env.DataDir, "config.json");
            if (!File.Exists(file)) return new AiSettings();
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.TryGetProperty("Ai", out var ai))
                {
                    var loaded = JsonSerializer.Deserialize<AiSettings>(ai.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new AiSettings();
                    loaded.TaskModels = loaded.TaskModels ?? new Dictionary<string, string>();
                    return loaded;
                }
            }
            catch (JsonException ex) { Console.Error.WriteLine("config.json: " + ex.Message); }
            return new AiSettings();
        }

        public string ModelFor(string provider) =>
            provider == LlmClientFactory.Gemini ? GeminiModel : provider == LlmClientFactory.Claude ? ClaudeModel : LmStudioModel;
    }

    /// <summary>
    /// API keys. The desktop's Secret Service (KWallet implements it) through secret-tool when it works; otherwise a file only this user can read.
    /// The Windows app's DPAPI file is not usable here, and nothing is ever written to config.json.
    /// </summary>
    internal sealed class SecretStore
    {
        public const string LmStudioToken = "lmstudio-token", GeminiKey = "gemini-key", ClaudeKey = "claude-key";
        readonly string _fallbackFile;

        public SecretStore(Env env) { _fallbackFile = Path.Combine(env.DataDir, "secrets.json"); }

        public static string NameFor(string provider) =>
            provider == LlmClientFactory.Gemini ? GeminiKey : provider == LlmClientFactory.Claude ? ClaudeKey : LmStudioToken;

        static bool ForceFile => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANAQUEL_SECRETS_FILE"));

        public async Task<string> GetAsync(string name, CancellationToken ct)
        {
            if (!ForceFile && Tools.Exists("secret-tool"))
            {
                var run = await Tools.RunAsync("secret-tool", new[] { "lookup", "application", "anaquel", "name", name }, TimeSpan.FromSeconds(20), ct);
                if (run.Ok && run.Output.Length > 0) return run.Output;
            }
            return ReadFile().TryGetValue(name, out var value) ? value : null;
        }

        /// <summary>Stores a secret (or removes it when empty); returns where it went.</summary>
        public async Task<string> SetAsync(string name, string value, CancellationToken ct)
        {
            if (!ForceFile && Tools.Exists("secret-tool"))
            {
                var run = string.IsNullOrEmpty(value)
                    ? await Tools.RunAsync("secret-tool", new[] { "clear", "application", "anaquel", "name", name }, TimeSpan.FromSeconds(20), ct)
                    : await Tools.RunAsync("secret-tool", new[] { "store", "--label=Anaquel: " + name, "application", "anaquel", "name", name }, TimeSpan.FromSeconds(30), ct, stdin: value);
                if (run.Ok) { RemoveFromFile(name); return "el llavero del escritorio (Secret Service)"; }
            }

            var secrets = ReadFile();
            if (string.IsNullOrEmpty(value)) secrets.Remove(name); else secrets[name] = value;
            Directory.CreateDirectory(Path.GetDirectoryName(_fallbackFile));
            File.WriteAllText(_fallbackFile, JsonSerializer.Serialize(secrets));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_fallbackFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return _fallbackFile + " (permisos 600; sin llavero disponible)";
        }

        Dictionary<string, string> ReadFile()
        {
            try { if (File.Exists(_fallbackFile)) return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_fallbackFile)) ?? new Dictionary<string, string>(); }
            catch (JsonException) { }
            return new Dictionary<string, string>();
        }

        void RemoveFromFile(string name)
        {
            var secrets = ReadFile();
            if (secrets.Remove(name)) File.WriteAllText(_fallbackFile, JsonSerializer.Serialize(secrets));
        }
    }

    internal static class AiSetup
    {
        /// <summary>The question «use the default model?» goes to the shell, which started this process with ANAQUEL_FALLBACK_PROMPT=1 and answers on the standard input; without it, the answer is yes.</summary>
        static async Task<bool> AskTheShell(string question)
        {
            if (Environment.GetEnvironmentVariable("ANAQUEL_FALLBACK_PROMPT") != "1") return true;
            Console.Error.WriteLine("@pregunta-modelo " + Convert.ToBase64String(Encoding.UTF8.GetBytes(question)));
            var answer = await Console.In.ReadLineAsync();
            return answer != null && answer.Trim() == "s";
        }

        /// <summary>The client and model for a task (summary, translate, ask): its own model when one is set, with the default behind it.</summary>
        public static async Task<(ILlmClient Client, string Model, AiSettings Settings)> CreateAsync(Env env, string task, CancellationToken ct, string modelOverride = null)
        {
            var ai = AiSettings.Load(env);
            var secrets = new SecretStore(env);
            var model = !string.IsNullOrWhiteSpace(modelOverride) ? modelOverride : ai.ModelFor(ai.Provider);
            if (string.IsNullOrWhiteSpace(model)) throw new LlmException("No hay modelo de IA elegido: «ai models» lista los disponibles y «ai set --model NOMBRE» lo fija.");

            ILlmClient Make(string provider, string key)
            {
                // The task (also for the default model) picks the reasoning of the model's profile
                var options = new LmStudioOptions { NativeApi = ai.LmStudioNativeApi, Profiles = ai.LmStudioProfiles ?? LmStudioProfile.Defaults(), Task = task };
                try { return LlmClientFactory.Create(provider, ai.LmStudioUrl, key, options); }
                catch (LlmException ex) { throw new LlmException(ex.Message + " (guarda la clave con «ai key»)", ex); }
            }

            var main = Make(ai.Provider, await secrets.GetAsync(SecretStore.NameFor(ai.Provider), ct));
            if (task == null || !string.IsNullOrWhiteSpace(modelOverride) || ai.TaskModels == null || !ai.TaskModels.TryGetValue(task, out var spec) || string.IsNullOrWhiteSpace(spec)) return (main, model, ai);
            if (!AiModels.TryParse(spec, out var provider, out var taskModel)) return (main, model, ai);
            if (provider == ai.Provider && taskModel == model) return (main, model, ai);

            try { return (new FallbackLlmClient(Make(provider, await secrets.GetAsync(SecretStore.NameFor(provider), ct)), main, model, ai.AskBeforeFallback ? AskTheShell : (Func<string, Task<bool>>)null), taskModel, ai); }
            catch (LlmException ex)
            {
                AppLog.Warn("no se pudo preparar " + AiModels.Label(spec) + " para «" + task + "»; se usa el modelo por defecto", ex);
                return (main, model, ai);
            }
        }
    }

    internal static partial class Commands
    {
        /// <summary>Changes only the «Ai» object of config.json (the rest of the file is kept).</summary>
        static void UpdateAi(Env env, Action<JsonObject> change)
        {
            var file = Path.Combine(env.DataDir, "config.json");
            var root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
            var ai = root["Ai"] as JsonObject ?? new JsonObject();
            change(ai);
            root["Ai"] = ai;
            Directory.CreateDirectory(env.DataDir);
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staging, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
        }

        // ---- ai ----

        public static async Task<int> AiAsync(Env env, Options o, CancellationToken ct)
        {
            var sub = o.Words.Count > 0 ? o.Words[0].ToLowerInvariant() : "show";
            try
            {
                switch (sub)
                {
                    case "show": return o.Has("json") ? await AiShowJsonAsync(env, ct) : await AiShowAsync(env, ct);
                    case "set": return AiSet(env, o);
                    case "key": return await AiKeyAsync(env, o, ct);
                    case "models":
                    {
                        var (client, _, _) = await AiSetup.CreateAsync(env, null, ct, modelOverride: "-");
                        foreach (var model in await client.ListModelsAsync(ct)) Console.WriteLine("  " + model);
                        return 0;
                    }
                    case "test":
                    {
                        var (client, model, _) = await AiSetup.CreateAsync(env, null, ct);
                        var timer = System.Diagnostics.Stopwatch.StartNew();
                        var answer = await client.CompleteAsync("Responde de forma muy breve.", "Di «hola» en una palabra.", model, 0.0, ct);
                        Console.WriteLine(client.DisplayName + " · " + model + " (" + timer.ElapsedMilliseconds + " ms): " + answer.Trim());
                        return 0;
                    }
                    default: Console.Error.WriteLine("Subórdenes de «ai»: show, set, key, models, test."); return 2;
                }
            }
            catch (LlmException ex) { Console.Error.WriteLine("IA: " + ex.Message); return 1; }
        }

        static async Task<int> AiShowJsonAsync(Env env, CancellationToken ct)
        {
            var ai = AiSettings.Load(env);
            var secrets = new SecretStore(env);
            return PrintJson(new
            {
                provider = ai.Provider, lmStudioUrl = ai.LmStudioUrl, lmStudioModel = ai.LmStudioModel, geminiModel = ai.GeminiModel, claudeModel = ai.ClaudeModel,
                language = ai.Language, temperature = ai.Temperature, taskModels = ai.TaskModels, askBeforeFallback = ai.AskBeforeFallback, lmStudioNativeApi = ai.LmStudioNativeApi, lmStudioProfiles = ai.LmStudioProfiles ?? LmStudioProfile.Defaults(),
                keys = new { lmstudio = await secrets.GetAsync(SecretStore.LmStudioToken, ct) != null, gemini = await secrets.GetAsync(SecretStore.GeminiKey, ct) != null, claude = await secrets.GetAsync(SecretStore.ClaudeKey, ct) != null },
            });
        }

        static async Task<int> AiShowAsync(Env env, CancellationToken ct)
        {
            var ai = AiSettings.Load(env);
            var secrets = new SecretStore(env);
            Console.WriteLine("Proveedor:    " + AiModels.ProviderName(ai.Provider) + "   (" + ai.Provider + ")");
            Console.WriteLine("LM Studio:    " + ai.LmStudioUrl + "   modelo: " + (string.IsNullOrEmpty(ai.LmStudioModel) ? "(sin elegir)" : ai.LmStudioModel));
            Console.WriteLine("Gemini:       modelo: " + ai.GeminiModel);
            Console.WriteLine("Claude:       modelo: " + ai.ClaudeModel);
            Console.WriteLine("API de LM Studio: " + (ai.LmStudioNativeApi ? "propia (/api/v1/chat, con razonamiento y perfiles por modelo)" : "compatible con OpenAI (/v1/chat/completions)"));
            Console.WriteLine("Idioma de los resúmenes: " + ai.Language + "   temperatura: " + ai.Temperature.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var task in AiTasks.All) Console.WriteLine("Tarea «" + task + "»: " + (ai.TaskModels.TryGetValue(task, out var spec) && spec.Length > 0 ? AiModels.Label(spec) : "el modelo por defecto"));
            foreach (var name in new[] { SecretStore.LmStudioToken, SecretStore.GeminiKey, SecretStore.ClaudeKey })
                Console.WriteLine("Clave " + name.PadRight(15) + (await secrets.GetAsync(name, ct) != null ? "guardada" : "no hay"));
            return 0;
        }

        static int AiSet(Env env, Options o)
        {
            string provider = null;
            if (o.Has("provider"))
            {
                provider = new[] { LlmClientFactory.LmStudio, LlmClientFactory.Gemini, LlmClientFactory.Claude }.FirstOrDefault(p => string.Equals(p, o.Get("provider"), StringComparison.OrdinalIgnoreCase));
                if (provider == null) { Console.Error.WriteLine("--provider admite LmStudio, Gemini o Claude."); return 2; }
            }
            var temperature = 0.0;
            if (o.Has("temperature") && !double.TryParse(o.Get("temperature"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out temperature)) { Console.Error.WriteLine("--temperature necesita un número (0.3)."); return 2; }
            if (o.Has("native-api") && o.Get("native-api") != "on" && o.Get("native-api") != "off" && o.Get("native-api") != "true" && o.Get("native-api") != "false") { Console.Error.WriteLine("--native-api admite on u off."); return 2; }
            if (o.Has("task") && !AiTasks.All.Contains(o.Get("task"))) { Console.Error.WriteLine("--task admite " + string.Join(", ", AiTasks.All) + "."); return 2; }
            if (o.Has("task-model") && !AiModels.TryParse(o.Get("task-model"), out _, out _)) { Console.Error.WriteLine("--task-model es «Proveedor|modelo», p. ej. Claude|claude-haiku-5-5."); return 2; }

            UpdateAi(env, ai =>
            {
                if (provider != null) ai["Provider"] = provider;
                if (o.Has("url")) ai["LmStudioUrl"] = o.Get("url");
                if (o.Has("model")) ai[(provider ?? AiSettings.Load(env).Provider) == LlmClientFactory.Gemini ? "GeminiModel" : (provider ?? AiSettings.Load(env).Provider) == LlmClientFactory.Claude ? "ClaudeModel" : "LmStudioModel"] = o.Get("model");
                if (o.Has("language")) ai["Language"] = o.Get("language");
                if (o.Has("ask-fallback")) ai["AskBeforeFallback"] = o.Get("ask-fallback") == "on" || o.Get("ask-fallback") == "true";
                if (o.Has("native-api")) ai["LmStudioNativeApi"] = o.Get("native-api") == "on" || o.Get("native-api") == "true";
                if (o.Has("temperature")) ai["Temperature"] = temperature;
                if (o.Has("task"))
                {
                    var tasks = ai["TaskModels"] as JsonObject ?? new JsonObject();
                    if (o.Has("task-model")) tasks[o.Get("task")] = o.Get("task-model"); else tasks.Remove(o.Get("task"));
                    ai["TaskModels"] = tasks;
                }
            });
            Console.WriteLine("Guardado en " + Path.Combine(env.DataDir, "config.json"));
            return 0;
        }

        static async Task<int> AiKeyAsync(Env env, Options o, CancellationToken ct)
        {
            var provider = new[] { LlmClientFactory.LmStudio, LlmClientFactory.Gemini, LlmClientFactory.Claude }.FirstOrDefault(p => o.Words.Count > 1 && string.Equals(p, o.Words[1], StringComparison.OrdinalIgnoreCase));
            if (provider == null) { Console.Error.WriteLine("Uso: ai key lmstudio|gemini|claude [--remove]   (la clave se pide sin mostrarla o se lee de la entrada estándar)"); return 2; }

            var value = "";
            if (!o.Has("remove"))
            {
                Console.Error.Write("Clave de " + AiModels.ProviderName(provider) + ": ");
                if (Console.IsInputRedirected) value = (Console.In.ReadLine() ?? "").Trim();
                else
                {
                    var typed = new StringBuilder();
                    ConsoleKeyInfo key;
                    while ((key = Console.ReadKey(intercept: true)).Key != ConsoleKey.Enter)
                    {
                        if (key.Key == ConsoleKey.Backspace) { if (typed.Length > 0) typed.Length--; }
                        else if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
                    }
                    Console.Error.WriteLine();
                    value = typed.ToString().Trim();
                }
                if (value.Length == 0) { Console.Error.WriteLine("Clave vacía: no se guarda nada."); return 2; }
            }
            var where = await new SecretStore(env).SetAsync(SecretStore.NameFor(provider), value, ct);
            Console.WriteLine(o.Has("remove") ? "Clave quitada (" + where + ")." : "Clave guardada en " + where);
            return 0;
        }
    }
}
