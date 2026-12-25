using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Search.Searching;

namespace Anaquel
{
    internal sealed class FolderEntry
    {
        public string FullPath { get; set; }
        public string Leaf { get; set; }
        /// <summary>Database name and parent folders, e.g. "_Pendiente › Revisar".</summary>
        public string Context { get; set; }
        /// <summary>Normalized (lower-case, no accents) text the filter box is compared against.</summary>
        public string Key { get; set; }
        /// <summary>Normalized folder name alone, so ranking by "name starts with" does not re-normalize on every keystroke.</summary>
        public string LeafKey { get; set; }
        /// <summary>"Favorita" or "Reciente" when the folder is pinned or was used lately; empty otherwise (set by the picker).</summary>
        public string Tag { get; set; } = "";
        /// <summary>Why a folder was suggested ("Se parece a: x, y"); shown as the row tooltip. Set by the picker.</summary>
        public string Reason { get; set; } = "";
        /// <summary>Ordering class set by the picker: 0 suggested, 1 favorite, 2 recent, 3 anything else.</summary>
        public int Rank { get; set; } = 3;
        public string ToolTipText => (Reason.Length > 0 ? Reason + "\n" : "") + FullPath;

        // WPF uses this as the row's accessible name (screen readers, UI automation)
        public override string ToString() => Leaf + (Tag.Length > 0 ? " [" + Tag + "]" : "");
    }

    /// <summary>
    /// Every folder of every database, kept in memory for the move/copy/go dialog. Scanning a large synced tree takes a while,
    /// so it runs in the background and the dialog opens at once with whatever is cached.
    /// </summary>
    internal sealed class FolderCatalog
    {
        const int MaxDepth = 40;
        const int MaxEntries = 300_000;

        readonly System.Windows.Threading.Dispatcher _ui;
        readonly object _gate = new object();
        List<FolderEntry> _entries = new List<FolderEntry>();
        int _scanId;

        public FolderCatalog(System.Windows.Threading.Dispatcher ui) { _ui = ui; }

        public bool Scanning { get; private set; }
        public DateTime LastScanUtc { get; private set; } = DateTime.MinValue;
        public event Action Changed;

        public IReadOnlyList<FolderEntry> Entries { get { lock (_gate) return _entries; } }

        public void Refresh(IEnumerable<string> roots)
        {
            var list = roots.ToList();
            var id = Interlocked.Increment(ref _scanId);
            Scanning = true;
            Task.Run(() =>
            {
                var result = new List<FolderEntry>();
                try
                {
                    foreach (var root in list)
                    {
                        if (!Directory.Exists(root)) continue;
                        var name = LeafName(root);
                        Add(result, root, name, "Base");
                        Walk(result, root, name, 1, id);
                    }
                }
                catch (Exception ex) { App.Log("FolderCatalog.Refresh", ex); }

                if (id != Volatile.Read(ref _scanId)) return; // a newer scan replaced this one
                lock (_gate) _entries = result;
                Scanning = false;
                LastScanUtc = DateTime.UtcNow;
                _ui.BeginInvoke(new Action(() => Changed?.Invoke()));
            });
        }

        void Walk(List<FolderEntry> result, string folder, string context, int depth, int id)
        {
            if (depth > MaxDepth || result.Count >= MaxEntries || id != Volatile.Read(ref _scanId)) return;
            string[] subfolders;
            try { subfolders = Directory.GetDirectories(folder); }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException) { return; }

            foreach (var sub in subfolders)
            {
                var leaf = Path.GetFileName(sub);
                // Hidden/system and the usual NAS and sync bookkeeping folders are noise in a destination list
                if (leaf.Length == 0 || leaf[0] == '.' || leaf[0] == '@' || leaf[0] == '#' || leaf[0] == '~') continue;
                try { if ((File.GetAttributes(sub) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue; }
                catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException) { continue; }

                Add(result, sub, context, null);
                Walk(result, sub, context + " › " + leaf, depth + 1, id);
            }
        }

        static void Add(List<FolderEntry> result, string path, string context, string rootLabel)
        {
            var leaf = rootLabel != null ? LeafName(path) : Path.GetFileName(path);
            var shownContext = rootLabel != null ? rootLabel : context;
            result.Add(new FolderEntry
            {
                FullPath = path,
                Leaf = leaf,
                Context = shownContext,
                Key = TermMatcher.Normalize(shownContext + " " + leaf),
                LeafKey = TermMatcher.Normalize(leaf),
            });
        }

        static string LeafName(string root)
        {
            var leaf = Path.GetFileName(root.TrimEnd('\\', '/'));
            return leaf.Length > 0 ? leaf : root;
        }
    }
}
