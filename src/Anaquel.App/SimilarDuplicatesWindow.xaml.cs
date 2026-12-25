using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using Anaquel.Search;
using Anaquel.Search.Indexing;
using Microsoft.VisualBasic.FileIO;

namespace Anaquel
{
    /// <summary>A document in a group of near-duplicates.</summary>
    internal sealed class NearFile
    {
        public NearDuplicateFile Source { get; set; }
        public string GroupTitle { get; set; }
        public string BaseName => Source.IndexName;
        public string FullPath => Path.Combine(Source.BaseRoot, Source.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        public string Name => Path.GetFileName(Source.RelativePath);
        public string Folder => Path.GetDirectoryName(Source.RelativePath.Replace('/', Path.DirectorySeparatorChar)) ?? "";
        public long Size => Source.Size;
        public long Ticks => Source.ModifiedTicks;
        public string SizeText => IndexStorage.FormatSize(Source.Size);
        public string DateText => new DateTime(Source.ModifiedTicks, DateTimeKind.Utc).ToLocalTime().ToString("dd/MM/yyyy HH:mm");
        public string SimilarityText => (Source.Similarity * 100).ToString("0", CultureInfo.CurrentCulture) + " %";
        public override string ToString() => Name;
    }

    /// <summary>
    /// «Casi iguales»: groups the documents of the indexes that have almost the same text (another name, retouched, another format, scanned again) from the text the
    /// indexes already store. The reading is long the first time and can be stopped; what was read is remembered. Sends the surplus to the Recycle Bin.
    /// </summary>
    internal sealed partial class SimilarDuplicatesWindow : Window
    {
        readonly Config _config;
        readonly IndexService _index;
        readonly Action<List<KeyValuePair<string, string>>> _deleted;
        readonly List<NearFile> _files = new List<NearFile>();
        CancellationTokenSource _running;

        static string CacheFile => Path.Combine(Config.Dir, "neardup-cache.bin");

        public SimilarDuplicatesWindow(Config config, IndexService index, Action<List<KeyValuePair<string, string>>> deleted)
        {
            InitializeComponent();
            _config = config;
            _index = index;
            _deleted = deleted;

            FillScopes();
            SearchButton.Click += async (_, __) => { if (_running != null) _running.Cancel(); else await SearchAsync(); };
            SelectExtrasButton.Click += (_, __) => SelectExtras();
            TrashButton.Click += async (_, __) => await TrashSelectedAsync();
            OpenButton.Click += (_, __) => OpenSelected();
            NearList.MouseDoubleClick += (_, __) => OpenSelected();
            RevealButton.Click += (_, __) =>
            {
                if (NearList.SelectedItem is NearFile f && File.Exists(f.FullPath)) Process.Start("explorer.exe", "/select,\"" + f.FullPath + "\"");
            };
            Closed += (_, __) => _running?.Cancel();
            StatusText.Text = "Elige dónde buscar y cuánto tienen que parecerse; después pulsa «Buscar casi iguales».";
        }

        void FillScopes()
        {
            var items = _index.Definitions(_config).Select(d => new ScopeItem { Definition = d, HasIndex = _index.MetadataFor(d) != null }).ToList();
            ScopeList.ItemsSource = items;
            foreach (var item in items.Where(i => i.HasIndex)) ScopeList.SelectedItems.Add(item);
        }

        void OpenSelected()
        {
            if (NearList.SelectedItem is NearFile f && File.Exists(f.FullPath))
            {
                try { Process.Start(new ProcessStartInfo(f.FullPath) { UseShellExecute = true }); }
                catch (Exception ex) { AppLog.Warn("Casi iguales: no se pudo abrir " + f.FullPath, ex); StatusText.Text = "No se pudo abrir: " + ex.Message; }
            }
        }

        void SetRunning(bool running)
        {
            SearchText.Text = running ? "Parar" : "Buscar casi iguales";
            SearchIcon.Kind = running ? MaterialDesignThemes.Wpf.PackIconKind.StopCircleOutline : MaterialDesignThemes.Wpf.PackIconKind.FileCompare;
            Progress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            ScopeList.IsEnabled = LevelBox.IsEnabled = SelectExtrasButton.IsEnabled = TrashButton.IsEnabled = !running;
        }

        async Task SearchAsync()
        {
            var scopes = ScopeList.SelectedItems.Cast<ScopeItem>().Where(s => s.HasIndex).ToList();
            if (scopes.Count == 0) { StatusText.Text = "Elige al menos un índice (los que no tienen índice no se pueden usar)."; return; }
            var threshold = double.Parse((LevelBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "0.65", CultureInfo.InvariantCulture);
            var sources = scopes.Select(s => new NearDuplicateSource { Name = s.Name, BaseRoot = s.Definition.BaseRoot, IndexDirectory = _index.DirectoryFor(s.Definition) }).ToList();

            var source = _running = new CancellationTokenSource();
            SetRunning(true);
            var started = Stopwatch.StartNew();
            StatusText.Text = "Leyendo el texto de los documentos…";
            try
            {
                var groups = await Task.Run(() => NearDuplicateFinder.Find(sources, CacheFile, threshold,
                    (done, total) => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Progress.Maximum = Math.Max(1, total);
                        Progress.Value = done;
                        StatusText.Text = "Leyendo el texto de los documentos: " + done + " de " + total;
                    })), source.Token));

                _files.Clear();
                var number = 0;
                foreach (var group in groups)
                {
                    // Only what is still on disk can be compared or removed
                    var alive = group.Files.Where(f => File.Exists(Path.Combine(f.BaseRoot, f.RelativePath.Replace('/', Path.DirectorySeparatorChar)))).ToList();
                    if (alive.Count < 2) continue;
                    number++;
                    var title = "Grupo " + number + " · " + alive.Count + " documentos · «" + Path.GetFileName(alive[0].RelativePath) + "»";
                    foreach (var f in alive) _files.Add(new NearFile { Source = f, GroupTitle = title });
                }
                Rebuild();
                ShowSummary(started.Elapsed.TotalSeconds);
                AppLog.Info("Casi iguales (" + threshold.ToString("0.00", CultureInfo.InvariantCulture) + "): " + StatusText.Text);
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Búsqueda detenida. Lo leído queda guardado: vuelve a buscar para continuar donde se quedó.";
            }
            catch (Exception ex)
            {
                AppLog.Error("Casi iguales", ex);
                StatusText.Text = "Error al buscar: " + ex.Message;
            }
            finally
            {
                _running = null;
                SetRunning(false);
            }
        }

        void ShowSummary(double seconds = 0)
        {
            var groups = _files.GroupBy(f => f.GroupTitle).ToList();
            StatusText.Text = groups.Count == 0
                ? "No hay documentos casi iguales con esta tolerancia." + (seconds > 0 ? " (" + seconds.ToString("0.0") + " s)" : "")
                : groups.Count + " grupo(s), " + _files.Count + " documentos" + (seconds > 0 ? " (" + seconds.ToString("0.0") + " s)" : "") + ". Ábrelos para compararlos antes de borrar nada.";
        }

        void Rebuild()
        {
            var view = new ListCollectionView(_files.OrderBy(f => GroupNumber(f.GroupTitle)).ThenByDescending(f => f.Source.Similarity).ThenByDescending(f => f.Size).ToList());
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NearFile.GroupTitle)));
            NearList.ItemsSource = view;
        }

        static int GroupNumber(string title) => int.TryParse(title.Split(' ')[1], out var n) ? n : 0;

        void SelectExtras()
        {
            var rule = (KeepBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "largest";
            NearList.SelectedItems.Clear();
            foreach (var group in _files.GroupBy(f => f.GroupTitle))
            {
                var keep = rule == "newest" ? group.OrderByDescending(f => f.Ticks).First()
                         : rule == "oldest" ? group.OrderBy(f => f.Ticks).First()
                         : group.OrderByDescending(f => f.Size).First();
                foreach (var f in group.Where(f => f != keep)) NearList.SelectedItems.Add(f);
            }
            StatusText.Text = NearList.SelectedItems.Count + " documento(s) seleccionados; se conserva uno de cada grupo. Compáralos antes de enviarlos a la Papelera: «casi iguales» no es «iguales».";
        }

        async Task TrashSelectedAsync()
        {
            var chosen = NearList.SelectedItems.Cast<NearFile>().ToList();
            if (chosen.Count == 0) { StatusText.Text = "Selecciona primero los documentos a enviar a la Papelera."; return; }

            var allGone = chosen.GroupBy(f => f.GroupTitle).FirstOrDefault(g => g.Count() >= _files.Count(f => f.GroupTitle == g.Key));
            if (allGone != null)
            {
                MessageBox.Show(this, "Has seleccionado todos los documentos de un grupo («" + allGone.First().Name + "»). Deja al menos uno de cada grupo.", "Casi iguales");
                return;
            }

            if (MessageBox.Show(this, "Se enviarán " + chosen.Count + " documento(s) (" + IndexStorage.FormatSize(chosen.Sum(f => f.Size)) + ") a la Papelera de reciclaje.\n\nSon casi iguales, no idénticos: asegúrate de que no pierdes nada que solo esté en ellos.\n\n¿Continuar?",
                    "Casi iguales", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

            TrashButton.IsEnabled = false;
            var removed = new List<NearFile>();
            var problems = new List<string>();
            await Task.Run(() =>
            {
                foreach (var f in chosen)
                {
                    try
                    {
                        var info = new FileInfo(f.FullPath);
                        if (!info.Exists) { removed.Add(f); continue; }
                        // The text came from the index: do not delete a file that changed since it was indexed
                        if (info.Length != f.Size || info.LastWriteTimeUtc.Ticks != f.Ticks) { problems.Add(f.Name + ": ha cambiado desde la última actualización del índice"); continue; }
                        FileSystem.DeleteFile(f.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        AppLog.Info("Casi iguales: a la Papelera " + f.FullPath + " (" + IndexStorage.FormatSize(f.Size) + ")");
                        removed.Add(f);
                    }
                    catch (Exception ex)
                    {
                        problems.Add(f.Name + ": " + ex.Message);
                        AppLog.Warn("Casi iguales: no se pudo enviar a la Papelera " + f.FullPath, ex);
                    }
                }
            });

            foreach (var f in removed) _files.Remove(f);
            foreach (var single in _files.GroupBy(f => f.GroupTitle).Where(g => g.Count() < 2).SelectMany(g => g).ToList()) _files.Remove(single);
            Rebuild();
            TrashButton.IsEnabled = true;

            _deleted(removed.Select(f => new KeyValuePair<string, string>(f.FullPath, f.FullPath)).ToList());
            ShowSummary();
            StatusText.Text = removed.Count + " documento(s) enviados a la Papelera (" + IndexStorage.FormatSize(removed.Sum(f => f.Size)) + "). " + StatusText.Text +
                              (problems.Count > 0 ? " · " + problems.Count + " omitido(s): " + problems[0] : "");
        }
    }
}
