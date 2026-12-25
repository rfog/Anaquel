using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Threading;

namespace Anaquel
{
    /// <summary>
    /// Applies the rules marked "automatic" to files that arrive in the Inbox (downloads moved in by the watcher, captures, notes saved by the app, a drop).
    /// Only arrivals are handled: what was already in the Inbox when the app started is never touched. A file is processed once it has stopped changing.
    /// </summary>
    public partial class MainWindow
    {
        FileSystemWatcher _ruleWatcher;
        DispatcherTimer _ruleTimer;
        readonly Dictionary<string, long> _ruleQueue = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase); // path → size seen last time
        readonly Dictionary<string, int> _ruleWaits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _ruleHandled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string _ruleWatchedFolder;
        bool _ruleBusy;

        void ApplyRuleWatcher()
        {
            var wanted = EnabledRules(true).Count > 0;
            var folder = Config.InboxPath;
            if (wanted && _ruleWatcher != null && FileOps.SamePath(_ruleWatchedFolder, folder)) return;

            _ruleWatcher?.Dispose();
            _ruleWatcher = null;
            _ruleWatchedFolder = null;
            if (!wanted) { _ruleTimer?.Stop(); return; }

            try
            {
                Directory.CreateDirectory(folder);
                _ruleWatcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                _ruleWatcher.Created += (_, e) => EnqueueForRules(e.FullPath);
                _ruleWatcher.Renamed += (_, e) => EnqueueForRules(e.FullPath);
                _ruleWatcher.EnableRaisingEvents = true;
                _ruleWatchedFolder = folder;
                if (_ruleTimer == null)
                {
                    _ruleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    _ruleTimer.Tick += async (_, __) => await ProcessRuleQueueAsync();
                }
                AppLog.Info("Reglas automáticas activas en " + folder + ": " + string.Join(", ", EnabledRules(true).Select(r => r.Name)));
            }
            catch (Exception ex) { App.Log("ApplyRuleWatcher", ex); }
        }

        // Raised on a thread-pool thread
        void EnqueueForRules(string path)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var name = Path.GetFileName(path);
                if (name.Length == 0 || name[0] == '~' || name[0] == '.' || _ruleHandled.Contains(path)) return;
                if (!File.Exists(path)) return; // folders and files already gone
                if (!_ruleQueue.ContainsKey(path)) _ruleQueue[path] = -1;
                _ruleTimer?.Start();
            }));
        }

        async Task ProcessRuleQueueAsync()
        {
            if (_ruleBusy) return;
            _ruleBusy = true;
            try
            {
                var ready = new List<string>();
                foreach (var path in _ruleQueue.Keys.ToList())
                {
                    long size;
                    try { size = new FileInfo(path).Length; }
                    catch (Exception) { _ruleQueue.Remove(path); continue; }
                    if (!File.Exists(path)) { _ruleQueue.Remove(path); continue; }

                    var settled = _ruleQueue[path] == size && CanOpenExclusively(path);
                    _ruleQueue[path] = size;
                    _ruleWaits.TryGetValue(path, out var waits);
                    _ruleWaits[path] = waits + 1;
                    if (settled) ready.Add(path);
                    else if (waits > 30) { _ruleQueue.Remove(path); _ruleWaits.Remove(path); } // never settled: give up
                }
                if (_ruleQueue.Count == 0) _ruleTimer.Stop();
                if (ready.Count == 0) return;

                foreach (var path in ready) { _ruleQueue.Remove(path); _ruleWaits.Remove(path); _ruleHandled.Add(path); }
                var rules = EnabledRules(true);
                if (rules.Count == 0) return;

                var outcome = await Task.Run(() => ApplyRules(ready, rules, null));
                foreach (var pair in outcome.Moved.Concat(outcome.Copied).Concat(outcome.Renamed)) _ruleHandled.Add(pair.Value); // results are never processed again
                if (outcome.Applied == 0 && outcome.Errors.Count == 0) return;

                // A rule that makes a document (OCR, summary, translation, transcription) moves nothing: its file is the one that arrived. Taking the
                // first moved file here used to throw for a single file, and the job was never queued
                var touched = outcome.Moved.Concat(outcome.Copied).Concat(outcome.Renamed).Select(p => p.Value).FirstOrDefault() ?? ready[0];
                var summary = outcome.Applied == 1
                    ? Path.GetFileName(touched) + " — regla «" + outcome.FirstRule + "»"
                    : outcome.Applied + " ficheros — reglas automáticas";
                if (outcome.Errors.Count > 0) summary += " (" + outcome.Errors.Count + " con error)";
                AppLog.Info("Reglas automáticas: " + summary);
                if (IsVisible) Status.Text = "Reglas automáticas: " + summary;
                _tray?.ShowBalloonTip(3000, "Reglas automáticas", summary, outcome.Errors.Count > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
                FinishRules(outcome, outcome.FirstRule ?? "reglas");
            }
            catch (Exception ex) { App.Log("ProcessRuleQueue", ex); }
            finally { _ruleBusy = false; }
        }

        static bool CanOpenExclusively(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}