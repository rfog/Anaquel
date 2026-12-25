using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Audio;

namespace Anaquel.Core.Cli
{
    /// <summary>Folders of a cloud drive kept in local with rclone («Available offline»). Per computer: the local copy lives in this one's disk.</summary>
    internal sealed class OfflineSettings
    {
        /// <summary>An rclone remote («gdrive:») or, for tests, any folder.</summary>
        public string Remote { get; set; } = "gdrive:";
        public string LocalRoot { get; set; } = "";
        public int IntervalMinutes { get; set; } = 15;
        public List<string> Folders { get; set; } = new List<string>();
    }

    internal sealed class OfflineFolderState
    {
        public bool Initialized { get; set; }
        public DateTime? LastSyncUtc { get; set; }
        public string LastResult { get; set; } = "";
    }

    internal static partial class Commands
    {
        static string OfflineStateFile(Env env) => Path.Combine(env.DataDir, "offline-state.json");

        static OfflineSettings LoadOffline(Env env)
        {
            var file = Path.Combine(env.DataDir, "config.json");
            var settings = new OfflineSettings { LocalRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "GDriveLocal") };
            if (!File.Exists(file)) return settings;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.TryGetProperty("Offline", out var section))
                {
                    var loaded = JsonSerializer.Deserialize<OfflineSettings>(section.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (loaded != null)
                    {
                        loaded.Folders = loaded.Folders ?? new List<string>();
                        if (string.IsNullOrWhiteSpace(loaded.LocalRoot)) loaded.LocalRoot = settings.LocalRoot;
                        return loaded;
                    }
                }
            }
            catch (JsonException ex) { Console.Error.WriteLine("Offline: " + ex.Message); }
            return settings;
        }

        static void SaveOffline(Env env, OfflineSettings settings)
        {
            var file = Path.Combine(env.DataDir, "config.json");
            var root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
            root["Offline"] = JsonNode.Parse(JsonSerializer.Serialize(settings));
            Directory.CreateDirectory(env.DataDir);
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staging, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
        }

        static Dictionary<string, OfflineFolderState> LoadOfflineState(Env env)
        {
            try { if (File.Exists(OfflineStateFile(env))) return JsonSerializer.Deserialize<Dictionary<string, OfflineFolderState>>(File.ReadAllText(OfflineStateFile(env))) ?? new Dictionary<string, OfflineFolderState>(); }
            catch (JsonException) { }
            return new Dictionary<string, OfflineFolderState>();
        }

        static void SaveOfflineState(Env env, Dictionary<string, OfflineFolderState> state)
        {
            Directory.CreateDirectory(env.DataDir);
            File.WriteAllText(OfflineStateFile(env), JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        }

        /// <summary>«gdrive:» + «Documentos» → «gdrive:Documentos»; a plain folder gets a «/».</summary>
        static string RemoteOf(OfflineSettings settings, string folder) =>
            settings.Remote.EndsWith(":", StringComparison.Ordinal) || settings.Remote.EndsWith("/", StringComparison.Ordinal) ? settings.Remote + folder : settings.Remote + "/" + folder;

        static string LocalOf(OfflineSettings settings, string folder) => Path.Combine(settings.LocalRoot, folder);

        // ---- offline ----

        public static async Task<int> OfflineAsync(Env env, Options o, CancellationToken ct)
        {
            var sub = o.Words.Count > 0 ? o.Words[0].ToLowerInvariant() : "status";
            var args = o.Words.Skip(1).ToList();
            if (Tools.Find("rclone") == null) { Console.Error.WriteLine("Falta rclone (pacman -S rclone)."); return 2; }
            switch (sub)
            {
                case "status": case "list": return await OfflineStatusAsync(env, o, ct);
                case "set": return OfflineSet(env, o);
                case "add": return await OfflineAddAsync(env, o, args, ct);
                case "remove": return OfflineRemove(env, o, args);
                case "sync": return await OfflineSyncAsync(env, o, args, ct);
                default: Console.Error.WriteLine("Subórdenes de «offline»: status, set, add, remove, sync."); return 2;
            }
        }

        static int OfflineSet(Env env, Options o)
        {
            var settings = LoadOffline(env);
            if (o.Has("remote")) settings.Remote = o.Get("remote");
            if (o.Has("root")) settings.LocalRoot = Path.GetFullPath(o.Get("root"));
            if (o.Has("interval")) settings.IntervalMinutes = Math.Max(5, o.GetInt("interval", 15));
            SaveOffline(env, settings);
            Console.WriteLine("Remoto: " + settings.Remote + "   copia local en: " + settings.LocalRoot + "   cada " + settings.IntervalMinutes + " min");
            return 0;
        }

        static async Task<int> OfflineStatusAsync(Env env, Options o, CancellationToken ct)
        {
            var settings = LoadOffline(env);
            var state = LoadOfflineState(env);
            if (o.Has("json"))
                return PrintJson(new
                {
                    remote = settings.Remote, root = settings.LocalRoot, interval = settings.IntervalMinutes,
                    folders = settings.Folders.Select(f => { state.TryGetValue(f, out var s); return new { folder = f, local = LocalOf(settings, f), exists = Directory.Exists(LocalOf(settings, f)), synced = s != null && s.Initialized, last = s?.LastSyncUtc?.ToLocalTime().ToString("g"), result = s?.LastResult }; }).ToArray(),
                });
            Console.WriteLine("Remoto: " + settings.Remote + "   copia local en: " + settings.LocalRoot + "   cada " + settings.IntervalMinutes + " min");
            if (settings.Folders.Count == 0) { Console.WriteLine("\nNo hay carpetas en local. Añade una con: offline add CARPETA   (ruta dentro del remoto, p. ej. Documentos)"); return 0; }
            foreach (var folder in settings.Folders)
            {
                state.TryGetValue(folder, out var s);
                var local = LocalOf(settings, folder);
                Console.WriteLine();
                Console.WriteLine("  " + folder + "   →  " + local + (Directory.Exists(local) ? "" : "   (aún no existe)"));
                Console.WriteLine("      " + (s == null || !s.Initialized ? "sin sincronizar todavía (offline sync " + folder + " --yes)" : "última sincronización: " + (s.LastSyncUtc?.ToLocalTime().ToString("g") ?? "?") + "  — " + s.LastResult));
            }
            await Task.CompletedTask;
            return 0;
        }

        static async Task<int> OfflineAddAsync(Env env, Options o, List<string> folders, CancellationToken ct)
        {
            if (folders.Count == 0) { Console.Error.WriteLine("Uso: offline add CARPETA… (ruta dentro del remoto)"); return 2; }
            var settings = LoadOffline(env);
            foreach (var raw in folders)
            {
                var folder = raw.Trim('/');
                if (folder.Length == 0 || folder.Contains("..")) { Console.Error.WriteLine("Carpeta no válida: " + raw); return 2; }
                if (settings.Folders.Contains(folder, StringComparer.Ordinal)) { Console.WriteLine("Ya estaba: " + folder); continue; }

                // rclone names its bisync state files after both paths, and a file name cannot pass 255 bytes
                if ((RemoteOf(settings, folder) + ".." + LocalOf(settings, folder)).Length + 30 > 250)
                { Console.Error.WriteLine("La ruta de «" + folder + "» es demasiado larga para rclone bisync (sus ficheros de estado se nombran con las dos rutas). Añade una carpeta de más arriba o acorta la ruta de la copia local (offline set --root)."); return 2; }
                // Read-only checks on the remote: it exists, and how much it would bring
                var exists = await Tools.RunAsync("rclone", new[] { "lsf", RemoteOf(settings, folder), "--max-depth", "1" }, TimeSpan.FromMinutes(2), ct);
                if (!exists.Ok) { Console.Error.WriteLine("No se encontró «" + folder + "» en " + settings.Remote + ": " + FirstLineOf(exists.Error)); return 1; }
                var line = "Añadida: " + folder;
                if (!o.Has("no-size"))
                {
                    var size = await Tools.RunAsync("rclone", new[] { "size", "--json", "--drive-skip-gdocs", RemoteOf(settings, folder) }, TimeSpan.FromMinutes(5), ct);
                    if (size.Ok)
                        try { using var doc = JsonDocument.Parse(size.Output); line += "   (" + doc.RootElement.GetProperty("count").GetInt64() + " ficheros, " + Size(doc.RootElement.GetProperty("bytes").GetInt64()) + ")"; } catch (JsonException) { }
                }
                settings.Folders.Add(folder);
                Console.WriteLine(line);
            }
            SaveOffline(env, settings);
            Console.WriteLine("\nLa primera sincronización la haces tú: offline sync --yes. Luego el temporizador las mantiene al día.");
            return 0;
        }

        static int OfflineRemove(Env env, Options o, List<string> folders)
        {
            if (folders.Count == 0) { Console.Error.WriteLine("Uso: offline remove CARPETA… [--delete-local]"); return 2; }
            var settings = LoadOffline(env);
            var state = LoadOfflineState(env);
            foreach (var raw in folders)
            {
                var folder = raw.Trim('/');
                if (!settings.Folders.Remove(folder)) { Console.Error.WriteLine("No estaba en la lista: " + folder); continue; }
                state.Remove(folder);
                Console.WriteLine("Quitada de las carpetas en local: " + folder + "  (la copia de " + LocalOf(settings, folder) + " " + (o.Has("delete-local") ? "se manda a la papelera" : "se conserva") + ")");
                if (o.Has("delete-local") && Directory.Exists(LocalOf(settings, folder)))
                    Console.WriteLine(Tools.RunAsync("gio", new[] { "trash", "--", LocalOf(settings, folder) }, TimeSpan.FromMinutes(5), CancellationToken.None).GetAwaiter().GetResult().Ok ? "  A la papelera." : "  No se pudo mandar a la papelera: bórrala tú.");
            }
            SaveOffline(env, settings);
            SaveOfflineState(env, state);
            return 0;
        }

        static async Task<int> OfflineSyncAsync(Env env, Options o, List<string> only, CancellationToken ct)
        {
            var settings = LoadOffline(env);
            var folders = only.Count > 0 ? only.Select(f => f.Trim('/')).ToList() : settings.Folders.ToList();
            if (folders.Count == 0) { if (!o.Has("scheduled")) Console.Error.WriteLine("No hay carpetas en local (offline add CARPETA)."); return o.Has("scheduled") ? 0 : 2; }
            foreach (var f in folders.Where(f => !settings.Folders.Contains(f))) { Console.Error.WriteLine("«" + f + "» no está en la lista (offline add)."); return 2; }

            // One run at a time: the timer and a manual run must not meet on the same folder
            Directory.CreateDirectory(env.DataDir);
            FileStream gate;
            try { gate = new FileStream(Path.Combine(env.DataDir, "offline.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { Console.Error.WriteLine("Ya hay una sincronización en marcha."); return o.Has("scheduled") ? 0 : 1; }
            using var _ = gate;

            var state = LoadOfflineState(env);
            var failures = 0;
            foreach (var folder in folders)
            {
                ct.ThrowIfCancellationRequested();
                state.TryGetValue(folder, out var s);
                s = s ?? new OfflineFolderState();
                var remote = RemoteOf(settings, folder);
                var local = LocalOf(settings, folder);
                var first = !s.Initialized || o.Has("resync");

                if (first)
                {
                    // The first run brings the whole folder down (and merges what is already in local), so it needs a yes, and the timer never does it
                    if (o.Has("scheduled")) { Console.WriteLine(folder + ": sin sincronizar todavía; se espera a una primera sincronización manual (--yes)."); continue; }
                    var size = await Tools.RunAsync("rclone", new[] { "size", "--json", "--drive-skip-gdocs", remote }, TimeSpan.FromMinutes(10), ct);
                    var info = "";
                    if (size.Ok) try { using var doc = JsonDocument.Parse(size.Output); info = " (" + doc.RootElement.GetProperty("count").GetInt64() + " ficheros, " + Size(doc.RootElement.GetProperty("bytes").GetInt64()) + ")"; } catch (JsonException) { }
                    Console.WriteLine(folder + ": primera sincronización" + info + ": se une " + remote + " con " + local + " (nada se borra en este paso).");
                    if (!o.Has("yes") && !o.Has("dry-run")) { Console.WriteLine("  No se ha hecho nada. Añade --yes para continuar."); continue; }
                    Directory.CreateDirectory(local);
                }

                var arguments = new List<string> { "bisync", remote, local, "--drive-skip-gdocs", "--resilient", "--recover", "--max-delete", "25", "--transfers", "4", "--checkers", "8" };
                if (first) { arguments.Add("--resync"); arguments.Add("--resync-mode"); arguments.Add("newer"); }
                else { arguments.Add("--conflict-resolve"); arguments.Add("newer"); arguments.Add("--conflict-loser"); arguments.Add("num"); }
                if (o.Has("dry-run")) arguments.Add("--dry-run");
                if (!Console.IsOutputRedirected && !o.Has("quiet")) { arguments.Add("--stats"); arguments.Add("10s"); arguments.Add("--stats-one-line"); }

                Console.WriteLine(folder + ": " + (first ? "uniendo" : "sincronizando") + (o.Has("dry-run") ? " (prueba, no cambia nada)" : "") + "…");
                var tail = new Queue<string>();
                int exit;
                try
                {
                    exit = await ProcessRunner.RunAsync(Tools.Find("rclone"), arguments, line => { tail.Enqueue(line); if (tail.Count > 6) tail.Dequeue(); if (!o.Has("quiet")) Console.WriteLine("  " + line); }, ct);
                }
                catch (OperationCanceledException) { throw; }

                if (o.Has("dry-run")) { Console.WriteLine("  (prueba terminada: exit " + exit + ")"); continue; }
                s.LastSyncUtc = DateTime.UtcNow;
                if (exit == 0) { s.Initialized = true; s.LastResult = "correcta"; Console.WriteLine("  ✓ " + folder + " sincronizada."); }
                else
                {
                    failures++;
                    s.LastResult = "falló (código " + exit + "): " + string.Join(" | ", tail.Skip(Math.Max(0, tail.Count - 2)));
                    Console.Error.WriteLine("  ✗ " + folder + ": " + s.LastResult + (exit == 2 ? "\n    rclone pide volver a unir las dos copias: offline sync " + folder + " --resync --yes" : ""));
                }
                state[folder] = s;
                SaveOfflineState(env, state);
            }
            return failures == 0 ? 0 : 1;
        }
    }
}
