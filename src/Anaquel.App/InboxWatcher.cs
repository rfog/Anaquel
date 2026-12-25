using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Anaquel
{
    /// <summary>
    /// Moves whatever lands in the watched folder into the global inbox. A periodic scan does the work (the FileSystemWatcher only
    /// makes it start sooner), because sync clients and browsers create temporary names and write in several steps: an entry is
    /// moved only once it looks the same on two consecutive scans and can be opened exclusively.
    /// </summary>
    internal sealed class InboxWatcher : IDisposable
    {
        static readonly HashSet<string> TempExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".tmp", ".part", ".partial", ".crdownload", ".download", ".filepart", ".opdownload" };

        string _inbox;
        readonly object _gate = new object();
        readonly Dictionary<string, string> _seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        FileSystemWatcher _fsw;
        Timer _timer;
        string _watch;
        bool _scanning;

        public event Action<string> Message;

        public InboxWatcher(string inbox) { _inbox = inbox; }

        public void SetInbox(string inbox) { _inbox = inbox; }

        /// <summary>Returns an error message when the folder cannot be used, otherwise null.</summary>
        public static string Validate(string watch, string inbox)
        {
            if (string.IsNullOrWhiteSpace(watch) || !Directory.Exists(watch)) return "La carpeta no existe.";
            var w = Path.GetFullPath(watch).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var i = Path.GetFullPath(inbox).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (w.StartsWith(i, StringComparison.OrdinalIgnoreCase)) return "La carpeta monitorizada no puede estar dentro del inbox.";
            if (i.StartsWith(w, StringComparison.OrdinalIgnoreCase)) return "La carpeta monitorizada no puede contener al inbox.";
            return null;
        }

        public string WatchFolder => _watch;

        public void Start(string watch)
        {
            Stop();
            if (string.IsNullOrWhiteSpace(watch) || Validate(watch, _inbox) != null) return;
            _watch = watch;
            try
            {
                _fsw = new FileSystemWatcher(watch) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
                _fsw.Created += (_, __) => Kick();
                _fsw.Renamed += (_, __) => Kick();
                _fsw.EnableRaisingEvents = true;
            }
            catch (Exception ex) { App.Log("InboxWatcher.fsw", ex); }
            _timer = new Timer(_ => Scan(), null, 1000, 4000);
        }

        public void Stop()
        {
            _timer?.Dispose(); _timer = null;
            if (_fsw != null) { _fsw.EnableRaisingEvents = false; _fsw.Dispose(); _fsw = null; }
            lock (_gate) _seen.Clear();
            _watch = null;
        }

        void Kick() => _timer?.Change(1500, 4000);

        void Scan()
        {
            var watch = _watch;
            if (watch == null) return;
            lock (_gate)
            {
                if (_scanning) return;
                _scanning = true;
            }
            try
            {
                if (!Directory.Exists(watch)) return;
                Directory.CreateDirectory(_inbox);
                var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in Directory.EnumerateFileSystemEntries(watch))
                {
                    if (watch != _watch) return;
                    present.Add(path);
                    try { Process(path); }
                    catch (Exception ex) { App.Log("InboxWatcher.Process " + path, ex); }
                }
                lock (_gate) foreach (var gone in _seen.Keys.Where(k => !present.Contains(k)).ToList()) _seen.Remove(gone);
            }
            catch (Exception ex) { App.Log("InboxWatcher.Scan", ex); }
            finally { lock (_gate) _scanning = false; }
        }

        static bool IsIgnored(string path, bool isDir)
        {
            var name = Path.GetFileName(path);
            if (name.Length == 0 || name[0] == '~' || name[0] == '.' || name[0] == '@' || name[0] == '#') return true;
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) return true;
            if (!isDir && TempExtensions.Contains(Path.GetExtension(name))) return true;
            var attr = File.GetAttributes(path);
            return (attr & (FileAttributes.Hidden | FileAttributes.System)) != 0;
        }

        void Process(string path)
        {
            var isDir = Directory.Exists(path);
            if (IsIgnored(path, isDir)) return;

            var signature = isDir ? DirectorySignature(path) : FileSignature(path);
            string previous;
            lock (_gate) _seen.TryGetValue(path, out previous);
            if (previous != signature)
            {
                lock (_gate) _seen[path] = signature;
                return; // changed or new: wait for the next scan to confirm it is settled
            }
            if (!isDir && !CanOpenExclusively(path)) return;

            var target = FileOps.Move(path, _inbox);
            lock (_gate) _seen.Remove(path);
            var msg = "Movido al inbox: " + Path.GetFileName(target);
            App.Info("Monitor: " + path + " → " + target);
            Message?.Invoke(msg);
        }

        static string FileSignature(string path)
        {
            var fi = new FileInfo(path);
            return fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
        }

        static string DirectorySignature(string path)
        {
            long count = 0, size = 0, newest = 0;
            foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                count++; size += f.Length; newest = Math.Max(newest, f.LastWriteTimeUtc.Ticks);
                if (TempExtensions.Contains(f.Extension)) return "busy|" + count; // never settles while a download is inside
            }
            return count + "|" + size + "|" + newest;
        }

        static bool CanOpenExclusively(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public void Dispose() => Stop();
    }
}
