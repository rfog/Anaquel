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
using Anaquel.Ai;
using Anaquel.Audio;

namespace Anaquel.Core.Cli
{
    /// <summary>The «Audio» section of config.json (or of anaquel-shared.json), same names as the Windows app.</summary>
    internal sealed class AudioSettings
    {
        public string InputFolder { get; set; } = "";
        public bool CleanNoise { get; set; } = true;
        public bool Transcribe { get; set; } = true;
        public bool Summarize { get; set; } = true;
        public string Language { get; set; } = "es";
        public string WhisperModelFile { get; set; } = "ggml-large-v3-turbo.bin";
        public string ToolsFolder { get; set; } = "";
        public string SummaryPrompt { get; set; }
        public string ProcessedFolder { get; set; } = "";
        public bool CacheCleanAudio { get; set; } = true;

        public static AudioSettings Load(Env env)
        {
            var file = RulesStore.SharedFile(env);
            var local = Path.Combine(env.DataDir, "config.json");
            var settings = new AudioSettings();
            // Shared settings first (folders with {Alias}), then this computer's own file on top for the tools folder
            foreach (var path in new[] { file, local })
            {
                if (path == null || !File.Exists(path)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    if (!doc.RootElement.TryGetProperty("Audio", out var audio)) continue;
                    var loaded = JsonSerializer.Deserialize<AudioSettings>(audio.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (loaded == null) continue;
                    if (path == file || file == null) settings = loaded;
                    else settings.ToolsFolder = loaded.ToolsFolder;
                }
                catch (JsonException ex) { Console.Error.WriteLine("Audio: " + ex.Message); }
            }
            settings.InputFolder = PathAlias.Resolve(settings.InputFolder ?? "", env.Machine.Roots);
            settings.ProcessedFolder = PathAlias.Resolve(settings.ProcessedFolder ?? "", env.Machine.Roots);
            return settings;
        }
    }

    internal static partial class Commands
    {
        const string DeepFilterUrl = "https://github.com/Rikorose/DeepFilterNet/releases/download/v0.5.6/deep-filter-0.5.6-x86_64-unknown-linux-musl";
        const string ModelUrlFormat = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{0}";

        // ---- audio ----

        public static async Task<int> AudioAsync(Env env, Options o, CancellationToken ct)
        {
            var first = o.Words.Count > 0 ? o.Words[0].ToLowerInvariant() : "";
            if (first == "status" && !File.Exists(o.Words[0])) return await AudioStatusAsync(env, o, ct);
            if (first == "install" && !File.Exists(o.Words[0])) return await AudioInstallAsync(env, o, ct);
            if (first == "set" && !File.Exists(o.Words[0])) return AudioSet(env, o);
            return await AudioRunAsync(env, o, ct);
        }

        static AudioTools LocateAudioTools(Env env, AudioSettings settings, Options o) =>
            AudioTools.Locate(env.DataDir, settings.ToolsFolder, o.Get("model") ?? settings.WhisperModelFile);

        static async Task<int> AudioStatusAsync(Env env, Options o, CancellationToken ct)
        {
            var settings = AudioSettings.Load(env);
            var tools = LocateAudioTools(env, settings, o);
            if (o.Has("json"))
                return PrintJson(new
                {
                    ffmpeg = tools.Ffmpeg != null, deepFilter = tools.DeepFilter != null, model = tools.ModelExists, modelPath = tools.ModelPath,
                    inputFolder = settings.InputFolder, processedFolder = settings.ProcessedFolder, clean = settings.CleanNoise, transcribe = settings.Transcribe,
                    summarize = settings.Summarize, language = settings.Language, modelFile = settings.WhisperModelFile,
                });
            string Mark(bool ok) => ok ? "OK      " : "FALTA   ";
            Console.WriteLine(Mark(tools.Ffmpeg != null) + "ffmpeg       " + (tools.Ffmpeg ?? "(pacman -S ffmpeg)"));
            Console.WriteLine(Mark(tools.DeepFilter != null) + "deep-filter  " + (tools.DeepFilter ?? "(para limpiar ruido: «audio install»)"));
            Console.WriteLine(Mark(tools.ModelExists) + "modelo       " + tools.ModelPath + (tools.ModelExists ? "  (" + new FileInfo(tools.ModelPath).Length / 1048576 + " MB)" : "  (para transcribir: «audio install»)"));
            Console.WriteLine();
            Console.WriteLine("Carpeta de entrada: " + (settings.InputFolder.Length > 0 ? settings.InputFolder : "(ninguna)") + "   Procesados: " + (settings.ProcessedFolder.Length > 0 ? settings.ProcessedFolder : "(ninguna: sin numerar)"));
            Console.WriteLine("Pasos: limpiar=" + settings.CleanNoise + " transcribir=" + settings.Transcribe + " resumir=" + settings.Summarize + "   idioma: " + settings.Language);
            await Task.CompletedTask;
            return 0;
        }

        static int AudioSet(Env env, Options o)
        {
            bool? Flag(string name) => !o.Has(name) ? (bool?)null : string.Equals(o.Get(name), "true", StringComparison.OrdinalIgnoreCase) || o.Get(name) == "on" ? true : string.Equals(o.Get(name), "false", StringComparison.OrdinalIgnoreCase) || o.Get(name) == "off" ? false : (bool?)null;
            // With shared settings the audio section lives in the shared file (folders as {Alias}/sub, so the other computers resolve them); the tools folder is this computer's own
            var sharedFile = RulesStore.SharedFile(env);
            var file = sharedFile ?? Path.Combine(env.DataDir, "config.json");
            var root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
            var audio = root["Audio"] as JsonObject ?? new JsonObject();
            var localFile = Path.Combine(env.DataDir, "config.json");
            foreach (var (option, property) in new[] { ("input-folder", "InputFolder"), ("processed-folder", "ProcessedFolder"), ("language", "Language"), ("model", "WhisperModelFile") })
                if (o.Has(option)) audio[property] = sharedFile != null && property.EndsWith("Folder") && o.Get(option).Length > 0 ? PathAlias.MakePortable(Path.GetFullPath(o.Get(option)).TrimEnd('/') + "/", env.Machine.Roots) : o.Get(option);
            if (o.Has("tools-folder"))
            {
                var local = File.Exists(localFile) ? JsonNode.Parse(File.ReadAllText(localFile)) as JsonObject ?? new JsonObject() : new JsonObject();
                var localAudio = local["Audio"] as JsonObject ?? new JsonObject();
                localAudio["ToolsFolder"] = o.Get("tools-folder");
                local["Audio"] = localAudio;
                Directory.CreateDirectory(env.DataDir);
                File.WriteAllText(localFile, local.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            }
            foreach (var (option, property) in new[] { ("clean", "CleanNoise"), ("transcribe", "Transcribe"), ("summarize", "Summarize") })
            {
                var value = Flag(option);
                if (o.Has(option) && value == null) { Console.Error.WriteLine("--" + option + " admite true/false (o on/off)."); return 2; }
                if (value != null) audio[property] = value.Value;
            }
            root["Audio"] = audio;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staging, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
            Console.WriteLine("Guardado en " + file);
            return 0;
        }

        /// <summary>Downloads deep-filter and the Whisper model into {datos}/tools. Nothing is downloaded without --yes: without it the plan is shown.</summary>
        static async Task<int> AudioInstallAsync(Env env, Options o, CancellationToken ct)
        {
            var settings = AudioSettings.Load(env);
            var modelFile = o.Get("model") ?? settings.WhisperModelFile;
            if (!System.Text.RegularExpressions.Regex.IsMatch(modelFile, @"^ggml-[A-Za-z0-9._-]+\.bin$")) { Console.Error.WriteLine("El modelo debe llamarse como los de whisper.cpp: ggml-small.bin, ggml-large-v3-turbo.bin…"); return 2; }

            var tools = AudioTools.Locate(env.DataDir, settings.ToolsFolder, modelFile);
            var plan = new List<(string Name, string Url, string Target, bool Exec)>();
            if (tools.DeepFilter == null && !o.Has("no-clean")) plan.Add(("deep-filter 0.5.6", DeepFilterUrl, Path.Combine(tools.ToolsFolder, "deep-filter"), true));
            if (!tools.ModelExists) plan.Add((modelFile, string.Format(ModelUrlFormat, modelFile), Path.Combine(tools.ToolsFolder, "models", modelFile), false));
            if (tools.Ffmpeg == null) Console.Error.WriteLine("Falta ffmpeg: instálalo con tu gestor de paquetes (pacman -S ffmpeg).");
            if (plan.Count == 0) { Console.WriteLine("No falta nada que descargar."); return 0; }

            using var http = new HttpClient { Timeout = TimeSpan.FromHours(2) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Anaquel/1.0");
            Console.WriteLine("Se descargaría en " + tools.ToolsFolder + ":");
            foreach (var item in plan)
            {
                long size = 0;
                try { using var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, item.Url), ct); size = head.Content.Headers.ContentLength ?? 0; } catch (HttpRequestException) { }
                Console.WriteLine("  " + item.Name.PadRight(24) + (size > 0 ? (size / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB" : "tamaño desconocido") + "   " + item.Url);
            }
            if (!o.Has("yes")) { Console.WriteLine("\nNo se ha descargado nada. Añade --yes para hacerlo."); return 0; }

            foreach (var item in plan)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(item.Target));
                var staging = item.Target + "." + Guid.NewGuid().ToString("N") + ".part";
                try
                {
                    Console.WriteLine("Descargando " + item.Name + "…");
                    using (var response = await http.GetAsync(item.Url, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        response.EnsureSuccessStatusCode();
                        var total = response.Content.Headers.ContentLength ?? 0;
                        var expected = await PublishedSha256Async(item.Url, ct);
                        using var input = await response.Content.ReadAsStreamAsync(ct);
                        using var output = File.Create(staging);
                        using var sha = SHA256.Create();
                        var buffer = new byte[1 << 20];
                        long done = 0; var last = DateTime.MinValue; int read;
                        while ((read = await input.ReadAsync(buffer, ct)) > 0)
                        {
                            await output.WriteAsync(buffer.AsMemory(0, read), ct);
                            sha.TransformBlock(buffer, 0, read, null, 0);
                            done += read;
                            if (!Console.IsErrorRedirected && DateTime.UtcNow - last > TimeSpan.FromSeconds(1)) { last = DateTime.UtcNow; Console.Error.Write("\r  " + (done / 1048576) + (total > 0 ? " / " + total / 1048576 : "") + " MB   "); }
                        }
                        sha.TransformFinalBlock(buffer, 0, 0);
                        if (!Console.IsErrorRedirected) Console.Error.Write("\r".PadRight(40) + "\r");
                        var actual = Convert.ToHexString(sha.Hash).ToLowerInvariant();
                        if (expected != null && expected.Length == 64 && !string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("la suma SHA-256 no coincide (esperada " + expected + ", obtenida " + actual + ")");
                        Console.WriteLine("  SHA-256 " + actual + (expected != null && expected.Length == 64 ? "  (coincide con la publicada)" : ""));
                    }
                    File.Move(staging, item.Target, overwrite: true);
                    if (item.Exec && !OperatingSystem.IsWindows()) File.SetUnixFileMode(item.Target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    Console.WriteLine("  Guardado: " + item.Target);
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is InvalidOperationException || ex is IOException)
                {
                    Console.Error.WriteLine("No se pudo descargar " + item.Name + ": " + ex.Message);
                    return 1;
                }
                finally { if (File.Exists(staging)) File.Delete(staging); }
            }
            return await AudioStatusAsync(env, o, ct);
        }

        /// <summary>Hugging Face states the SHA-256 of a file in x-linked-etag of the first response (the one before the redirect to its CDN), so redirects are not followed.</summary>
        static async Task<string> PublishedSha256Async(string url, CancellationToken ct)
        {
            try
            {
                using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
                using var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), ct);
                return head.Headers.TryGetValues("x-linked-etag", out var etag) ? etag.First().Trim('"') : null;
            }
            catch (HttpRequestException) { return null; }
        }

        static async Task<int> AudioRunAsync(Env env, Options o, CancellationToken ct)
        {
            var settings = AudioSettings.Load(env);
            var files = o.Words.Select(Path.GetFullPath).ToList();
            if (files.Count == 0)
            {
                if (settings.InputFolder.Length == 0 || !Directory.Exists(settings.InputFolder)) { Console.Error.WriteLine("Indica los audios, o fija la carpeta de entrada: audio set --input-folder CARPETA"); return 2; }
                files = Directory.EnumerateFiles(settings.InputFolder).Where(AudioFileTypes.IsAudio).OrderBy(f => f, StringComparer.Ordinal).ToList();
                if (files.Count == 0) { Console.WriteLine("No hay audios en " + settings.InputFolder); return 0; }
            }

            bool Step(string noFlag, bool configured) => !o.Has(noFlag) && configured;
            var clean = Step("no-clean", settings.CleanNoise);
            var transcribe = Step("no-transcribe", settings.Transcribe);
            var summarize = Step("no-summary", settings.Summarize);
            var language = o.Get("lang") ?? settings.Language;
            var tools = LocateAudioTools(env, settings, o);

            var missing = new List<string>();
            if (tools.Ffmpeg == null) missing.Add("ffmpeg (pacman -S ffmpeg)");
            if (clean && tools.DeepFilter == null) missing.Add("deep-filter (audio install, o --no-clean)");
            if ((transcribe || summarize) && !tools.ModelExists) missing.Add("el modelo de Whisper " + tools.ModelPath + " (audio install, o --no-transcribe --no-summary)");
            if (missing.Count > 0) { Console.Error.WriteLine("Faltan: " + string.Join("; ", missing)); return 2; }
            if (!clean && !transcribe && !summarize) { Console.Error.WriteLine("No queda ningún paso activo."); return 2; }

            ILlmClient llm = null; string llmModel = null; double temperature = 0.4;
            if (summarize)
            {
                try { (llm, llmModel, var ai) = await AiSetup.CreateAsync(env, AiTasks.Summary, ct, o.Get("llm-model")); temperature = ai.Temperature; }
                catch (LlmException ex) { Console.Error.WriteLine("IA: " + ex.Message + " (o --no-summary)"); return 2; }
            }

            Directory.CreateDirectory(env.InboxPath);
            var failures = 0;
            for (var i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var input = files[i];
                Console.WriteLine("[" + (i + 1) + "/" + files.Count + "] " + Path.GetFileName(input));
                if (!File.Exists(input)) { Console.Error.WriteLine("  no existe"); failures++; continue; }

                // An audio without a leading number gets the next one of the processed library (only when the noise-free m4a is kept there)
                if (clean) input = AudioNumbering.EnsureNumbered(input, settings.ProcessedFolder, m => Console.WriteLine(m));

                var lastReport = DateTime.MinValue; var lastStep = "";
                var progress = new SyncProgress<AudioProgress>(p =>
                {
                    if (o.Has("progress"))
                    {
                        // Machine-readable progress for the shell: «@progreso FRACCIÓN|PASO», at most twice a second
                        if (DateTime.UtcNow - lastReport < TimeSpan.FromMilliseconds(400)) return;
                        lastReport = DateTime.UtcNow;
                        Console.WriteLine("@progreso " + (p.Fraction.HasValue ? p.Fraction.Value.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "-1") + "|" + p.Step + (p.StepCount > 0 ? " (" + p.StepNumber + "/" + p.StepCount + ")" : ""));
                        return;
                    }
                    if (Console.IsErrorRedirected) return;
                    var text = p.Step + (p.StepCount > 0 ? " (" + p.StepNumber + "/" + p.StepCount + ")" : "") + (p.Fraction.HasValue ? " " + (int)(p.Fraction.Value * 100) + " %" : "");
                    if (text == lastStep || DateTime.UtcNow - lastReport < TimeSpan.FromMilliseconds(800)) return;
                    lastStep = text; lastReport = DateTime.UtcNow;
                    Console.Error.Write("\r  " + text.PadRight(60));
                });

                var job = new AudioJobOptions
                {
                    InputPath = input, TempRoot = Path.GetTempPath(), Tools = tools,
                    CleanNoise = clean, Transcribe = transcribe, Summarize = summarize,
                    OutputFolder = env.InboxPath, Language = language,
                    Llm = llm, LlmModel = llmModel, Temperature = temperature, SummaryPrompt = settings.SummaryPrompt,
                    // The cleaned audio is also filed in the processed library, never overwriting (a repeated name gets «(2)»)
                    OutputWritten = path =>
                    {
                        if (!string.Equals(Path.GetExtension(path), ".m4a", StringComparison.OrdinalIgnoreCase) || settings.ProcessedFolder.Length == 0 || !Directory.Exists(settings.ProcessedFolder)) return;
                        File.Copy(path, UniquePath(settings.ProcessedFolder, Path.GetFileNameWithoutExtension(path), ".m4a"));
                    },
                };

                try
                {
                    var result = await AudioPipeline.RunAsync(job, progress, m => { if (!Console.IsErrorRedirected) Console.Error.Write("\r".PadRight(70) + "\r"); Console.WriteLine("  " + m); }, ct);
                    if (!Console.IsErrorRedirected) Console.Error.Write("\r".PadRight(70) + "\r");
                    foreach (var produced in result.Outputs) Relate(env, produced, input, "transcripción");
                    Console.WriteLine("  Terminado: " + result.Outputs.Count + " fichero(s) en el Inbox.");
                    if (o.Has("trash-original"))
                        Console.WriteLine(await TrashQuietlyAsync(input, ct) ? "  Original enviado a la papelera." : "  No se pudo enviar el original a la papelera (¿está en /tmp o en un sistema de ficheros sin papelera?). Se conserva.");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { failures++; Console.Error.WriteLine("  Falló: " + ex.Message + " (el audio original se conserva)"); }
            }
            return failures == 0 ? 0 : 1;
        }
    }
}
