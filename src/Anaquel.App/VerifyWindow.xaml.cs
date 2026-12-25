using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Anaquel
{
    /// <summary>A base in the list: its short name and its full path.</summary>
    internal sealed class BaseItem
    {
        public BaseItem(string path)
        {
            Path = path;
            var leaf = System.IO.Path.GetFileName(path.TrimEnd((char)92, (char)47));
            Name = leaf.Length > 0 ? leaf : path;
        }

        public string Path { get; }
        public string Name { get; }
    }

    /// <summary>Verify one base or all of them against their saved state, list the changes and accept them (all or the selected ones).</summary>
    internal sealed partial class VerifyWindow : Window
    {
        readonly Config _config;
        readonly ObservableCollection<FileChange> _changes = new ObservableCollection<FileChange>();
        CancellationTokenSource _cts;

        public bool IsBusy => _cts != null;

        public VerifyWindow(Config config)
        {
            InitializeComponent();
            _config = config;
            ChangesList.ItemsSource = _changes;

            FillBases(null);

            VerifyButton.Click += async (_, __) => await RunAsync(BasesList.SelectedItems.Cast<BaseItem>().Select(b => b.Path).Where(Directory.Exists).ToList(), true);
            VerifyAllButton.Click += async (_, __) => await RunAsync(_config.Bases.Where(Directory.Exists).ToList(), false);
            CancelButton.Click += (_, __) => { _cts?.Cancel(); CancelButton.IsEnabled = false; };
            AcceptSelectedButton.Click += async (_, __) => await AcceptAsync(ChangesList.SelectedItems.Cast<FileChange>().ToList());
            AcceptAllButton.Click += async (_, __) => await AcceptAsync(_changes.ToList());
            Closing += (_, e) =>
            {
                if (!IsBusy) return;
                if (MessageBox.Show(this, "Hay una verificación en curso. ¿Cancelarla y cerrar?", "Verificar ficheros", MessageBoxButton.YesNo) != MessageBoxResult.Yes) { e.Cancel = true; return; }
                _cts?.Cancel();
            };
            Activated += (_, __) => { if (!IsBusy) RefreshBases(); };
            Update();
        }

        /// <summary>A base added or removed in the main window shows up here without reopening it.</summary>
        void FillBases(HashSet<string> keep)
        {
            BasesList.ItemsSource = _config.Bases.Select(b => new BaseItem(b)).ToList();
            if (keep == null) { if (BasesList.Items.Count > 0) BasesList.SelectedIndex = 0; return; }
            foreach (BaseItem item in BasesList.Items) if (keep.Contains(item.Path)) BasesList.SelectedItems.Add(item);
        }

        void RefreshBases()
        {
            FillBases(new HashSet<string>(BasesList.SelectedItems.Cast<BaseItem>().Select(b => b.Path), StringComparer.OrdinalIgnoreCase));
            // Changes of a base that was removed no longer mean anything
            foreach (var orphan in _changes.Where(c => !_config.Bases.Any(b => FileOps.SamePath(b, c.BaseRoot))).ToList()) _changes.Remove(orphan);
            Update();
        }

        void SetBusy(bool busy)
        {
            foreach (var control in new System.Windows.Controls.Control[] { BasesList, VerifyButton, VerifyAllButton, AcceptSelectedButton, AcceptAllButton }) control.IsEnabled = !busy;
            CancelButton.IsEnabled = busy;
            if (!busy) Update();
        }

        void Update()
        {
            var none = _config.Bases.Count == 0;
            VerifyButton.IsEnabled = VerifyAllButton.IsEnabled = !none && !IsBusy;
            AcceptSelectedButton.IsEnabled = AcceptAllButton.IsEnabled = _changes.Count > 0 && !IsBusy;
            if (none) StatusText.Text = "No hay bases: añade una en la ventana principal.";
        }

        async Task RunAsync(List<string> roots, bool fromSelection)
        {
            if (roots.Count == 0) { StatusText.Text = fromSelection ? "Selecciona primero una o más bases." : "No hay ninguna base que verificar."; return; }

            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            SetBusy(true);
            var progress = new Progress<string>(m => StatusText.Text = m);
            var summary = new List<string>();
            try
            {
                var n = 0;
                foreach (var root in roots)
                {
                    n++;
                    var name = BaseName(root);
                    StatusText.Text = "Verificando «" + name + "» (" + n + "/" + roots.Count + ")…";
                    AppLog.Info("Verificar ficheros: «" + name + "» " + root);
                    var started = System.Diagnostics.Stopwatch.StartNew();
                    var result = await Task.Run(() => FileVerifier.Verify(name, root, progress, ct), ct);

                    // Fresh result for this base replaces what was listed for it
                    foreach (var old in _changes.Where(c => FileOps.SamePath(c.BaseRoot, root)).ToList()) _changes.Remove(old);
                    foreach (var change in result.Changes) _changes.Add(change);

                    if (result.BaselineCreated)
                    {
                        AppLog.Info("Verificar ficheros «" + name + "»: primera vez, estado guardado con " + result.Files + " ficheros");
                        summary.Add(name + ": estado inicial guardado (" + result.Files + " ficheros)");
                    }
                    else
                    {
                        var added = result.Changes.Count(c => c.Kind == ChangeKind.Added);
                        var changed = result.Changes.Count(c => c.Kind == ChangeKind.SizeChanged || c.Kind == ChangeKind.DateChanged);
                        var deleted = result.Changes.Count(c => c.Kind == ChangeKind.Deleted);
                        AppLog.Info("Verificar ficheros «" + name + "»: " + result.Files + " ficheros, " + added + " nuevos, " + changed + " cambiados (tamaño o fecha), " + deleted + " borrados (" + started.Elapsed.TotalSeconds.ToString("0.0") + " s)");
                        foreach (var change in result.Changes.Take(300)) AppLog.Info("  " + change.KindText + ": " + Path.Combine(root, change.Relative));
                        summary.Add(name + ": " + (result.Changes.Count == 0 ? "sin cambios" : added + " nuevos, " + changed + " cambiados (tamaño o fecha), " + deleted + " borrados"));
                    }
                }
                StatusText.Text = string.Join(" · ", summary);
            }
            catch (OperationCanceledException)
            {
                AppLog.Warn("Verificar ficheros: cancelado");
                StatusText.Text = "Verificación cancelada.";
            }
            catch (Exception ex)
            {
                AppLog.Error("Verificar ficheros", ex);
                StatusText.Text = "Error al verificar: " + ex.Message;
            }
            finally
            {
                _cts.Dispose();
                _cts = null;
                SetBusy(false);
            }
        }

        async Task AcceptAsync(List<FileChange> chosen)
        {
            if (chosen.Count == 0) { StatusText.Text = "Selecciona primero los cambios a aceptar."; return; }
            SetBusy(true);
            try
            {
                await Task.Run(() =>
                {
                    foreach (var group in chosen.GroupBy(c => c.BaseRoot, StringComparer.OrdinalIgnoreCase))
                    {
                        FileVerifier.Accept(group.Key, group);
                        AppLog.Info("Verificar ficheros «" + BaseName(group.Key) + "»: " + group.Count() + " cambio(s) aceptados");
                    }
                });
                foreach (var change in chosen) _changes.Remove(change);
                StatusText.Text = chosen.Count + " cambio(s) aceptados; ya forman parte del estado guardado.";
            }
            catch (Exception ex)
            {
                AppLog.Error("Verificar ficheros: aceptar", ex);
                StatusText.Text = "No se pudieron guardar los cambios: " + ex.Message;
            }
            finally { SetBusy(false); }
        }

        static string BaseName(string root)
        {
            var leaf = Path.GetFileName(root.TrimEnd((char)92, (char)47));
            return leaf.Length > 0 ? leaf : root;
        }
    }
}
