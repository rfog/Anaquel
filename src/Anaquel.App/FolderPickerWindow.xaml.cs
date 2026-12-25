using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Anaquel.Search.Searching;

namespace Anaquel
{
    /// <summary>
    /// Type-to-filter list of every folder of every database; used to move, copy or jump to a folder. On top, when nothing is typed:
    /// the folders that hold documents similar to the one being filed, then favorites (pinned with Ctrl+D), then recent destinations.
    /// </summary>
    internal sealed partial class FolderPickerWindow : Window
    {
        const int MaxShown = 400;
        static readonly TimeSpan SuggestionTimeout = TimeSpan.FromSeconds(10);

        readonly FolderCatalog _catalog;
        readonly Config _config;
        readonly Action _save;
        readonly Task<IReadOnlyList<FolderSuggestion>> _suggestionTask;
        IReadOnlyList<FolderSuggestion> _suggestions = new List<FolderSuggestion>();
        bool _suggestionsPending;

        public string SelectedPath { get; private set; }

        public FolderPickerWindow(FolderCatalog catalog, Config config, Action save, string title, string prompt, string acceptLabel,
            Task<IReadOnlyList<FolderSuggestion>> suggestions = null)
        {
            InitializeComponent();
            _catalog = catalog;
            _config = config;
            _save = save;
            _suggestionTask = suggestions;
            _suggestionsPending = suggestions != null;
            Title = title;
            Prompt.Text = prompt;
            Accept.Content = acceptLabel;

            Filter.TextChanged += (_, __) => Refilter(false);
            Filter.PreviewKeyDown += OnFilterKey;
            FolderList.MouseDoubleClick += (_, __) => Confirm();
            FolderList.SelectionChanged += (_, __) => UpdateFavoriteButton();
            Accept.Click += (_, __) => Confirm();
            FavoriteButton.Click += (_, __) => { ToggleFavorite(); Filter.Focus(); };
            catalog.Changed += OnCatalogChanged;
            Closed += (_, __) => catalog.Changed -= OnCatalogChanged;
            Loaded += async (_, __) =>
            {
                Filter.Focus();
                Refilter(false);
                await WaitForSuggestionsAsync();
            };
        }

        /// <summary>The similarity search runs in the background while the picker is already usable; its answer is added when it arrives.</summary>
        async Task WaitForSuggestionsAsync()
        {
            if (_suggestionTask == null) return;
            try
            {
                var finished = await Task.WhenAny(_suggestionTask, Task.Delay(SuggestionTimeout));
                if (finished == _suggestionTask) _suggestions = await _suggestionTask;
            }
            catch (Exception ex) { App.Log("Suggestions", ex); } // no suggestions is a fine answer; the picker still works
            _suggestionsPending = false;
            Refilter(Filter.Text.Length > 0); // nothing typed: the best suggestion goes to the top and becomes the highlighted row
        }

        void OnCatalogChanged() => Refilter(true);

        void Confirm()
        {
            // Enter pressed before the suggestions arrived would file into whatever happens to be first: wait for them unless the
            // user is already typing a name of their own
            if (_suggestionsPending && Filter.Text.Length == 0) return;

            var entry = FolderList.SelectedItem as FolderEntry;
            if (entry == null) return;
            SelectedPath = entry.FullPath;
            DialogResult = true;
        }

        bool IsFavorite(string path) => _config.FavoriteFolders.Any(p => FileOps.SamePath(p, path));

        void ToggleFavorite()
        {
            var entry = FolderList.SelectedItem as FolderEntry;
            if (entry == null) return;
            if (IsFavorite(entry.FullPath)) _config.FavoriteFolders.RemoveAll(p => FileOps.SamePath(p, entry.FullPath));
            else _config.FavoriteFolders.Add(entry.FullPath);
            _save();
            Refilter(true);
        }

        void UpdateFavoriteButton()
        {
            var entry = FolderList.SelectedItem as FolderEntry;
            FavoriteButton.IsEnabled = entry != null;
            FavoriteButton.Content = entry != null && IsFavorite(entry.FullPath) ? "★ Quitar de favoritas" : "☆ Añadir a favoritas";
        }

        void OnFilterKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control)
            {
                ToggleFavorite();
                e.Handled = true;
                return;
            }

            // The text box keeps the focus so typing never stops; arrows only move the highlighted row
            int step = e.Key == Key.Down ? 1 : e.Key == Key.Up ? -1 : e.Key == Key.PageDown ? 8 : e.Key == Key.PageUp ? -8 : 0;
            if (step == 0 || FolderList.Items.Count == 0) return;
            var index = Math.Max(0, Math.Min(FolderList.Items.Count - 1, FolderList.SelectedIndex + step));
            FolderList.SelectedIndex = index;
            FolderList.ScrollIntoView(FolderList.SelectedItem);
            e.Handled = true;
        }

        FolderEntry Resolve(Dictionary<string, FolderEntry> byPath, string path)
        {
            if (byPath.TryGetValue(path, out var known)) return known;
            if (!Directory.Exists(path)) return null; // a folder that no longer exists is not offered
            var leaf = Path.GetFileName(path.TrimEnd('\\', '/'));
            if (leaf.Length == 0) leaf = path;
            return new FolderEntry
            {
                FullPath = path, Leaf = leaf, Context = Path.GetDirectoryName(path.TrimEnd('\\', '/')) ?? "",
                Key = TermMatcher.Normalize(path), LeafKey = TermMatcher.Normalize(leaf),
            };
        }

        /// <summary>
        /// Sets Rank, Tag and Reason on every folder that is suggested, pinned or recent, and returns them in display order:
        /// suggested (best first), favorites, recents. Everything else keeps the defaults.
        /// </summary>
        List<FolderEntry> Highlighted(Dictionary<string, FolderEntry> byPath)
        {
            var result = new List<FolderEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var suggestion in _suggestions)
            {
                var entry = Resolve(byPath, suggestion.Folder);
                if (entry == null || !seen.Add(entry.FullPath)) continue;
                entry.Rank = 0;
                entry.Reason = "Se parece a: " + string.Join(", ", suggestion.Examples);
                entry.Tag = "≈ " + suggestion.Count + (suggestion.Count == 1 ? " parecido" : " parecidos");
                result.Add(entry);
            }

            foreach (var path in _config.FavoriteFolders)
            {
                var entry = Resolve(byPath, path);
                if (entry == null) continue;
                if (seen.Add(entry.FullPath)) { entry.Rank = 1; result.Add(entry); }
                entry.Tag = entry.Tag.Length > 0 ? entry.Tag + " · ★" : "★ Favorita";
            }

            foreach (var path in _config.RecentFolders.Where(p => !IsFavorite(p)))
            {
                var entry = Resolve(byPath, path);
                if (entry == null) continue;
                if (seen.Add(entry.FullPath)) { entry.Rank = 2; result.Add(entry); }
                entry.Tag = entry.Tag.Length > 0 ? entry.Tag + " · reciente" : "Reciente";
            }
            return result;
        }

        void Refilter(bool keepSelection)
        {
            var tokens = TermMatcher.Normalize(Filter.Text).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var all = _catalog.Entries;

            var byPath = new Dictionary<string, FolderEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in all) { e.Tag = ""; e.Reason = ""; e.Rank = 3; if (!byPath.ContainsKey(e.FullPath)) byPath[e.FullPath] = e; }
            var highlighted = Highlighted(byPath);
            var highlightedPaths = new HashSet<string>(highlighted.Select(p => p.FullPath), StringComparer.OrdinalIgnoreCase);

            List<FolderEntry> ordered;
            int total;
            if (tokens.Length == 0)
            {
                // Nothing typed: suggestions, favorites, recents, then every folder alphabetically
                var rest = all.Where(e => !highlightedPaths.Contains(e.FullPath)).OrderBy(e => e.Key, StringComparer.Ordinal);
                ordered = highlighted.Concat(rest).Take(MaxShown).ToList();
                total = highlighted.Count + all.Count(e => !highlightedPaths.Contains(e.FullPath));
            }
            else
            {
                var pool = all.Where(e => !highlightedPaths.Contains(e.FullPath)).Concat(highlighted);
                var matches = pool.Where(e => tokens.All(t => e.Key.Contains(t))).ToList();
                var first = tokens[0];

                // A folder whose own name matches comes first; among equals, suggested, favorites and recents win, then paths nearer the root
                ordered = matches
                    .OrderBy(e => e.LeafKey.StartsWith(first, StringComparison.Ordinal) ? 0 : e.LeafKey.Contains(first) ? 1 : 2)
                    .ThenBy(e => e.Rank)
                    .ThenBy(e => e.Key.Length)
                    .ThenBy(e => e.Key, StringComparer.Ordinal)
                    .Take(MaxShown).ToList();
                total = matches.Count;
            }

            var previous = keepSelection ? (FolderList.SelectedItem as FolderEntry)?.FullPath : null; // while typing, the best match must win
            FolderList.ItemsSource = ordered;
            var keep = previous == null ? -1 : ordered.FindIndex(e => string.Equals(e.FullPath, previous, StringComparison.OrdinalIgnoreCase));
            FolderList.SelectedIndex = keep >= 0 ? keep : (ordered.Count > 0 ? 0 : -1);
            if (FolderList.SelectedItem != null) FolderList.ScrollIntoView(FolderList.SelectedItem);

            var suggested = highlighted.Count(h => h.Rank == 0);
            var status = _catalog.Scanning && all.Count == 0 && highlighted.Count == 0
                ? "Cargando carpetas…"
                : (total > ordered.Count ? ordered.Count + " de " + total + " carpetas" : total + " carpetas") + (_catalog.Scanning ? " (actualizando…)" : "");
            if (_suggestionsPending) status += " · buscando carpetas parecidas…";
            else if (_suggestionTask != null) status += suggested > 0 ? " · " + suggested + " sugerida(s) por parecido" : " · sin sugerencias por parecido";
            Count.Text = status;
            Accept.IsEnabled = ordered.Count > 0;
            UpdateFavoriteButton();
        }
    }
}
