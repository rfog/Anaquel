using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using Anaquel.Search;
using Anaquel.Search.Indexing;
using Microsoft.VisualBasic.FileIO;

namespace Anaquel
{
    /// <summary>One index (the Inbox or a base) that can be searched for duplicates.</summary>
    internal sealed class ScopeItem
    {
        public IndexDefinition Definition { get; set; }
        public bool HasIndex { get; set; }
        public string Name => Definition.Name;
        public override string ToString() => Name;
        public string Info => HasIndex ? Definition.BaseRoot : "sin índice (créalo en Índices)";
    }

    /// <summary>A file that has at least one other copy with the same content.</summary>
    internal sealed class DuplicateFile
    {
        public string BaseName { get; set; }
        public string BaseRoot { get; set; }
        public string Relative { get; set; }
        public long Size { get; set; }
        public long Ticks { get; set; }
        public string Hash { get; set; }
        public string GroupTitle { get; set; }

        /// <summary>The user said these copies are wanted: they are not reported as duplicates.</summary>
        public bool Allowed { get; set; }
        public string AllowedText => Allowed ? "Permitido" : "";
        public string Key => Relative.Replace((char)92, (char)47);

        public string FullPath => Path.Combine(BaseRoot, Relative.Replace('/', Path.DirectorySeparatorChar));
        public string Name => Path.GetFileName(Relative);
        public string Folder => Path.GetDirectoryName(Relative.Replace('/', Path.DirectorySeparatorChar)) ?? "";
        public string SizeText => IndexStorage.FormatSize(Size);
        public override string ToString() => Name;
        public string DateText => new DateTime(Ticks, DateTimeKind.Utc).ToLocalTime().ToString("dd/MM/yyyy HH:mm");
    }

    /// <summary>Groups the files of the indexes by content hash and sends the extra copies to the Recycle Bin.</summary>
    internal sealed partial class DuplicatesWindow : Window
    {
        readonly Config _config;
        readonly IndexService _index;
        readonly Action<List<KeyValuePair<string, string>>> _deleted;
        readonly List<DuplicateFile> _files = new List<DuplicateFile>();
        ListCollectionView _view;

        public DuplicatesWindow(Config config, IndexService index, Action<List<KeyValuePair<string, string>>> deleted)
        {
            InitializeComponent();
            _config = config;
            _index = index;
            _deleted = deleted;

            FillScopes();
            SearchButton.Click += async (_, __) => await SearchAsync();
            SelectExtrasButton.Click += (_, __) => SelectExtras();
            TrashButton.Click += async (_, __) => await TrashSelectedAsync();
            NearButton.Click += (_, __) => new SimilarDuplicatesWindow(_config, _index, _deleted) { Owner = this }.Show();
            AllowButton.Click += (_, __) => SetAllowed(true);
            DisallowButton.Click += (_, __) => SetAllowed(false);
            ShowAllowedBox.Checked += async (_, __) => await SearchAsync();
            ShowAllowedBox.Unchecked += async (_, __) => await SearchAsync();
            RevealButton.Click += (_, __) =>
            {
                if (DuplicatesList.SelectedItem is DuplicateFile f && File.Exists(f.FullPath)) Process.Start("explorer.exe", "/select,\"" + f.FullPath + "\"");
            };
            Activated += (_, __) => { if (_files.Count == 0) FillScopes(); };
            StatusText.Text = "Elige dónde buscar y pulsa «Buscar duplicados».";
        }

        void FillScopes()
        {
            var selected = ScopeList.SelectedItems.Cast<ScopeItem>().Select(s => s.Definition.BaseRoot).ToList();
            var items = _index.Definitions(_config).Select(d => new ScopeItem { Definition = d, HasIndex = _index.MetadataFor(d) != null }).ToList();
            ScopeList.ItemsSource = items;
            foreach (var item in items.Where(i => i.HasIndex && (selected.Count == 0 || selected.Contains(i.Definition.BaseRoot, StringComparer.OrdinalIgnoreCase)))) ScopeList.SelectedItems.Add(item);
        }

        async Task SearchAsync()
        {
            var scopes = ScopeList.SelectedItems.Cast<ScopeItem>().Where(s => s.HasIndex).ToList();
            if (scopes.Count == 0) { StatusText.Text = "Elige al menos un índice (los que no tienen índice no se pueden usar)."; return; }
            if (!long.TryParse(MinSizeBox.Text.Trim(), out var minKb) || minKb < 0) { StatusText.Text = "El tamaño mínimo es un número entero de KB."; return; }

            SearchButton.IsEnabled = false;
            StatusText.Text = "Leyendo los índices…";
            var started = Stopwatch.StartNew();
            try
            {
                var showAllowed = ShowAllowedBox.IsChecked == true;
                var found = await Task.Run(() =>
                {
                    var all = new List<DuplicateFile>();
                    foreach (var scope in scopes)
                    {
                        var allowed = IntegrityStore.LoadAllowed(scope.Definition.BaseRoot);
                        foreach (var f in IndexInventory.Read(_index.DirectoryFor(scope.Definition)))
                            if (f.Size > 0 && f.Size >= minKb * 1024)
                            {
                                var isAllowed = allowed.Contains(f.RelativePath.Replace((char)92, (char)47));
                                if (isAllowed && !showAllowed) continue; // wanted copies are not duplicates
                                all.Add(new DuplicateFile { BaseName = scope.Name, BaseRoot = scope.Definition.BaseRoot, Relative = f.RelativePath, Size = f.Size, Ticks = f.ModifiedTicks, Hash = f.Hash, Allowed = isAllowed });
                            }
                    }

                    // Only the groups with more than one file, and only files that are still on disk
                    return all.GroupBy(f => f.Size + ":" + f.Hash)
                              .Where(g => g.Count() > 1)
                              .SelectMany(g => g.Where(f => File.Exists(f.FullPath)).ToList() is var alive && alive.Count > 1 ? alive : new List<DuplicateFile>())
                              .ToList();
                });

                _files.Clear();
                _files.AddRange(found);
                foreach (var group in _files.GroupBy(f => f.Size + ":" + f.Hash))
                {
                    var first = group.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).First();
                    var title = group.Count() + " copias de «" + first.Name + "» · " + IndexStorage.FormatSize(first.Size) + " c/u (sobran " + IndexStorage.FormatSize(first.Size * (group.Count() - 1)) + ")";
                    foreach (var f in group) f.GroupTitle = title;
                }

                _view = new ListCollectionView(_files.OrderBy(f => f.GroupTitle, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).ToList());
                _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DuplicateFile.GroupTitle)));
                DuplicatesList.ItemsSource = _view;
                ShowSummary(started.Elapsed.TotalSeconds);
                AppLog.Info("Duplicados: " + StatusText.Text);
            }
            catch (Exception ex)
            {
                AppLog.Error("Duplicados", ex);
                StatusText.Text = "Error al buscar: " + ex.Message;
            }
            finally { SearchButton.IsEnabled = true; }
        }

        void ShowSummary(double seconds = 0)
        {
            var groups = _files.GroupBy(f => f.Size + ":" + f.Hash).ToList();
            var wasted = groups.Sum(g => g.First().Size * (g.Count() - 1));
            StatusText.Text = groups.Count == 0 ? "No hay duplicados en los índices elegidos." + (seconds > 0 ? " (" + seconds.ToString("0.0") + " s)" : "")
                : groups.Count + " grupo(s) de duplicados, " + _files.Count + " ficheros; sobran " + IndexStorage.FormatSize(wasted) + (seconds > 0 ? " (" + seconds.ToString("0.0") + " s)" : "");
        }

        /// <summary>In every group, selects all the copies but the one to keep (oldest, newest or shortest path).</summary>
        /// <summary>Marks the selected files as wanted copies (or takes the mark away): they stop being reported, and the choice is kept with the verify state of their base.</summary>
        void SetAllowed(bool allow)
        {
            var chosen = DuplicatesList.SelectedItems.Cast<DuplicateFile>().ToList();
            if (chosen.Count == 0) { StatusText.Text = "Selecciona primero los ficheros."; return; }

            foreach (var byBase in chosen.GroupBy(f => f.BaseRoot, StringComparer.OrdinalIgnoreCase))
            {
                var set = IntegrityStore.LoadAllowed(byBase.Key);
                foreach (var f in byBase) { if (allow) set.Add(f.Key); else set.Remove(f.Key); f.Allowed = allow; }
                try { IntegrityStore.SaveAllowed(byBase.Key, set); }
                catch (Exception ex) { AppLog.Error("Duplicados: no se pudo guardar los permitidos de " + byBase.Key, ex); StatusText.Text = "No se pudo guardar: " + ex.Message; return; }
            }
            AppLog.Info("Duplicados: " + chosen.Count + " fichero(s) " + (allow ? "marcados como duplicado permitido" : "sin permiso de duplicado") + ": " + string.Join(", ", chosen.Take(5).Select(f => f.Name)));

            if (allow && ShowAllowedBox.IsChecked != true)
            {
                foreach (var f in chosen) _files.Remove(f);
                DropSingles();
            }
            Rebuild();
            ShowSummary();
            StatusText.Text = chosen.Count + (allow ? " fichero(s) marcados como duplicado permitido. " : " fichero(s) sin permiso. ") + StatusText.Text;
        }

        /// <summary>A group left with one file is not a duplicate any more.</summary>
        void DropSingles()
        {
            foreach (var single in _files.GroupBy(f => f.GroupTitle).Where(g => g.Count() < 2).SelectMany(g => g).ToList()) _files.Remove(single);
        }

        void Rebuild()
        {
            _view = new ListCollectionView(_files.OrderBy(f => f.GroupTitle, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).ToList());
            _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DuplicateFile.GroupTitle)));
            DuplicatesList.ItemsSource = _view;
        }

        void SelectExtras()
        {
            var rule = (KeepBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "oldest";
            DuplicatesList.SelectedItems.Clear();
            foreach (var group in _files.GroupBy(f => f.GroupTitle))
            {
                DuplicateFile keep = rule == "newest" ? group.OrderByDescending(f => f.Ticks).First()
                    : rule == "shortest" ? group.OrderBy(f => f.FullPath.Length).First()
                    : group.OrderBy(f => f.Ticks).First();
                foreach (var f in group.Where(f => f != keep && !f.Allowed)) DuplicatesList.SelectedItems.Add(f); // wanted copies are never offered for the Recycle Bin
            }
            StatusText.Text = DuplicatesList.SelectedItems.Count + " fichero(s) seleccionados; se conserva una copia de cada grupo.";
        }

        async Task TrashSelectedAsync()
        {
            var chosen = DuplicatesList.SelectedItems.Cast<DuplicateFile>().ToList();
            if (chosen.Count == 0) { StatusText.Text = "Selecciona primero los ficheros a enviar a la Papelera."; return; }

            // At least one copy of each group must stay
            var allGone = chosen.GroupBy(f => f.GroupTitle).FirstOrDefault(g => g.Count() >= _files.Count(f => f.GroupTitle == g.Key));
            if (allGone != null)
            {
                MessageBox.Show(this, "Has seleccionado todas las copias de «" + allGone.First().Name + "». Deja al menos una de cada grupo.", "Duplicados");
                return;
            }

            var size = chosen.Sum(f => f.Size);
            if (MessageBox.Show(this, "Se enviarán " + chosen.Count + " fichero(s) (" + IndexStorage.FormatSize(size) + ") a la Papelera de reciclaje.\n\n¿Continuar?", "Duplicados",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

            SetBusy(true);
            var removed = new List<DuplicateFile>();
            var problems = new List<string>();
            await Task.Run(() =>
            {
                foreach (var f in chosen)
                {
                    try
                    {
                        var info = new FileInfo(f.FullPath);
                        // The hash comes from the index: do not delete a file that changed since it was indexed
                        if (!info.Exists) { removed.Add(f); continue; }
                        if (info.Length != f.Size || info.LastWriteTimeUtc.Ticks != f.Ticks) { problems.Add(f.Name + ": ha cambiado desde la última actualización del índice"); continue; }
                        FileSystem.DeleteFile(f.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        AppLog.Info("Duplicados: a la Papelera " + f.FullPath + " (" + IndexStorage.FormatSize(f.Size) + ")");
                        removed.Add(f);
                    }
                    catch (Exception ex)
                    {
                        problems.Add(f.Name + ": " + ex.Message);
                        AppLog.Warn("Duplicados: no se pudo enviar a la Papelera " + f.FullPath, ex);
                    }
                }
            });

            foreach (var f in removed) _files.Remove(f);
            // A group left with a single file is no longer a duplicate
            foreach (var single in _files.GroupBy(f => f.GroupTitle).Where(g => g.Count() < 2).SelectMany(g => g).ToList()) _files.Remove(single);
            _view = new ListCollectionView(_files.OrderBy(f => f.GroupTitle, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).ToList());
            _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DuplicateFile.GroupTitle)));
            DuplicatesList.ItemsSource = _view;
            SetBusy(false);

            _deleted(removed.Select(f => new KeyValuePair<string, string>(f.FullPath, f.FullPath)).ToList());
            ShowSummary();
            StatusText.Text = removed.Count + " fichero(s) enviados a la Papelera (" + IndexStorage.FormatSize(removed.Sum(f => f.Size)) + "). " + StatusText.Text +
                              (problems.Count > 0 ? " · " + problems.Count + " omitido(s): " + problems[0] : "");
        }

        void SetBusy(bool busy) => SearchButton.IsEnabled = SelectExtrasButton.IsEnabled = TrashButton.IsEnabled = !busy;
    }
}
