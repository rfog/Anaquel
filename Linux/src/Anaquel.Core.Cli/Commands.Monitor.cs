using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Anaquel.Core.Cli
{
    /// <summary>
    /// Applies the rules marked «al llegar al Inbox» to files that arrive in the Inbox (moved in by the folder monitor, captures, a save, a drop).
    /// Only arrivals are handled: what was in the Inbox when it started is never touched, what a rule produces is never processed again, and a file waits until it stops growing.
    /// </summary>
    internal sealed class InboxRuleWatcher : IDisposable
    {
        readonly Env _env;
        readonly string _inbox;
        readonly Func<string, string> _content;
        readonly Action<string, bool> _report;
        readonly object _gate = new object();
        readonly Dictionary<string, long> _queue = new Dictionary<string, long>(StringComparer.Ordinal);   // path → size seen last time
        readonly Dictionary<string, int> _waits = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly HashSet<string> _handled = new HashSet<string>(StringComparer.Ordinal);
        FileSystemWatcher _fsw;
        Timer _timer;
        bool _busy;

        public InboxRuleWatcher(Env env, Func<string, string> content, Action<string, bool> report)
        {
            _env = env;
            _inbox = env.InboxPath;
            _content = content;
            _report = report;
        }

        public void Start()
        {
            Directory.CreateDirectory(_inbox);
            _timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
            _fsw = new FileSystemWatcher(_inbox) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            _fsw.Created += (_, e) => Enqueue(e.FullPath);
            _fsw.Renamed += (_, e) => Enqueue(e.FullPath);
            _fsw.EnableRaisingEvents = true;
        }

        void Enqueue(string path)
        {
            var name = Path.GetFileName(path);
            if (name.Length == 0 || name[0] == '~' || name[0] == '.') return;
            lock (_gate)
            {
                if (_handled.Contains(path) || !File.Exists(path)) return;
                if (!_queue.ContainsKey(path)) _queue[path] = -1;
            }
            _timer?.Change(500, 2000);
        }

        static bool CanOpenExclusively(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        void Tick()
        {
            lock (_gate) { if (_busy) return; _busy = true; }
            try
            {
                var ready = new List<string>();
                lock (_gate)
                {
                    foreach (var path in _queue.Keys.ToList())
                    {
                        long size;
                        try { size = new FileInfo(path).Length; } catch (Exception) { _queue.Remove(path); continue; }
                        if (!File.Exists(path)) { _queue.Remove(path); continue; }

                        var settled = _queue[path] == size && CanOpenExclusively(path);
                        _queue[path] = size;
                        _waits.TryGetValue(path, out var waits);
                        _waits[path] = waits + 1;
                        if (settled) ready.Add(path);
                        else if (waits > 30) { _queue.Remove(path); _waits.Remove(path); } // never settled: give up
                    }
                    if (_queue.Count == 0) _timer?.Change(Timeout.Infinite, Timeout.Infinite);
                    foreach (var path in ready) { _queue.Remove(path); _waits.Remove(path); _handled.Add(path); }
                }
                if (ready.Count == 0) return;

                // Read the rules at every batch, so «rules add» takes effect without restarting the monitor
                var rules = RulesStore.Enabled(RulesStore.Load(_env), autoOnly: true);
                if (rules.Count == 0) return;
                var outcome = RuleRunner.Apply(ready, rules, "", "", _env.Machine.Roots, _content, dryRun: false);
                lock (_gate) foreach (var pair in outcome.Moved.Concat(outcome.Copied).Concat(outcome.Renamed)) _handled.Add(pair.Value);
                if (outcome.Applied == 0 && outcome.Errors.Count == 0) return;

                RuleRunner.RememberForUndo(_env, outcome);
                foreach (var line in outcome.Lines) _report(line, false);
                foreach (var error in outcome.Errors) _report("error: " + error, true);
            }
            catch (Exception ex) { _report("error en las reglas automáticas: " + ex.Message, true); }
            finally { lock (_gate) _busy = false; }
        }

        public void Dispose()
        {
            _timer?.Dispose();
            if (_fsw != null) { _fsw.EnableRaisingEvents = false; _fsw.Dispose(); }
        }
    }

    internal static partial class Commands
    {
        static string WatchFolderOf(Env env)
        {
            var file = Path.Combine(env.DataDir, "config.json");
            if (!File.Exists(file)) return "";
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                return doc.RootElement.TryGetProperty("WatchFolder", out var folder) ? folder.GetString() ?? "" : "";
            }
            catch (JsonException) { return ""; }
        }

        static void SetWatchFolder(Env env, string folder)
        {
            var file = Path.Combine(env.DataDir, "config.json");
            var root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
            root["WatchFolder"] = folder;
            Directory.CreateDirectory(env.DataDir);
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staging, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
        }

        // ---- monitor ----

        /// <summary>
        /// Stays running: moves whatever lands in the watched folder (downloads, say) into the Inbox, and applies the automatic rules to what arrives in the Inbox.
        /// «monitor set-folder RUTA» chooses the folder (or --clear); with no folder only the rules are watched.
        /// </summary>
        public static async Task<int> MonitorAsync(Env env, Options o, CancellationToken ct)
        {
            if (o.Words.Count > 0 && o.Words[0].ToLowerInvariant() == "set-folder")
            {
                if (o.Has("clear")) { SetWatchFolder(env, ""); Console.WriteLine("Carpeta monitorizada quitada."); return 0; }
                if (o.Words.Count != 2) { Console.Error.WriteLine("Uso: monitor set-folder CARPETA   |   monitor set-folder --clear"); return 2; }
                var chosen = Path.GetFullPath(o.Words[1]);
                var problem = InboxWatcher.Validate(chosen, env.InboxPath);
                if (problem != null) { Console.Error.WriteLine(problem); return 2; }
                SetWatchFolder(env, chosen);
                Console.WriteLine("Carpeta monitorizada: " + chosen + "  (lo que llegue se mueve al Inbox: " + env.InboxPath + ")");
                return 0;
            }

            var notify = o.Has("notify") && Tools.Exists("notify-send");
            void Report(string message, bool warning)
            {
                Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + message);
                if (notify) _ = Tools.RunAsync("notify-send", new[] { "-a", "Anaquel", "-i", warning ? "dialog-warning" : "folder-download", warning ? "Anaquel: aviso" : "Anaquel", message }, TimeSpan.FromSeconds(10), CancellationToken.None);
            }

            Directory.CreateDirectory(env.InboxPath);
            var folder = o.Get("folder") ?? WatchFolderOf(env);
            using var watcher = new InboxWatcher(env.InboxPath);
            watcher.Message += m => Report(m, false);
            var watching = false;
            if (!string.IsNullOrWhiteSpace(folder))
            {
                var problem = InboxWatcher.Validate(folder, env.InboxPath);
                if (problem != null) Console.Error.WriteLine("Carpeta monitorizada «" + folder + "»: " + problem);
                else { watcher.Start(folder); watching = true; }
            }

            using var rules = new InboxRuleWatcher(env, RuleContentReader(env), Report);
            rules.Start();
            var auto = RulesStore.Enabled(RulesStore.Load(env), autoOnly: true);
            Console.WriteLine("Monitor en marcha. Carpeta vigilada: " + (watching ? folder : "(ninguna: «monitor set-folder CARPETA»)") + " → Inbox " + env.InboxPath);
            Console.WriteLine("Reglas automáticas: " + (auto.Count == 0 ? "ninguna (marca una con «rules add … --auto»)" : string.Join(", ", auto.Select(r => r.Name))) + ". Ctrl+C para parar.");
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
            return 0;
        }
    }
}
