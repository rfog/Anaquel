using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;

namespace Anaquel
{
    /// <summary>"Documentos parecidos": under the preview, the documents of the indexed bases that look like the one in view (Lucene MoreLikeThis).</summary>
    public partial class MainWindow
    {
        sealed class SimilarItem
        {
            public string Path { get; set; }
            public string Display => System.IO.Path.GetFileName(Path) + "   —   " + System.IO.Path.GetDirectoryName(Path);
        }

        CancellationTokenSource _similarCts;
        string _similarFile;

        void InitSimilar()
        {
            SimilarToggle.Click += (_, __) =>
            {
                _config.ShowSimilar = !_config.ShowSimilar;
                _config.Save();
                RefreshSimilar(_similarFile, true);
            };
            SimilarList.MouseDoubleClick += (_, __) => OpenSimilar();
            SimilarList.KeyDown += (_, e) => { if (e.Key == Key.Enter) { OpenSimilar(); e.Handled = true; } };
        }

        void OpenSimilar()
        {
            var item = SimilarList.SelectedItem as SimilarItem;
            if (item != null && File.Exists(item.Path)) { var ignored = RevealFileAsync(item.Path); }
        }

        /// <summary>Called when the file in view changes (null = nothing single to compare, e.g. search results or feeds).</summary>
        void RefreshSimilar(string file, bool force = false)
        {
            _similarCts?.Cancel();
            _similarFile = file;
            SimilarBar.Visibility = file == null ? Visibility.Collapsed : Visibility.Visible;
            SimilarArrow.Kind = _config.ShowSimilar ? MaterialDesignThemes.Wpf.PackIconKind.ChevronDown : MaterialDesignThemes.Wpf.PackIconKind.ChevronRight;
            SimilarList.Visibility = _config.ShowSimilar && file != null ? Visibility.Visible : Visibility.Collapsed;
            if (file == null || !_config.ShowSimilar) { SimilarList.ItemsSource = null; SimilarTitle.Text = "Documentos parecidos"; return; }

            var source = _similarCts = new CancellationTokenSource();
            SimilarList.ItemsSource = null;
            SimilarTitle.Text = "Documentos parecidos (buscando…)";
            var task = LoadSimilarAsync(file, source);
        }

        async System.Threading.Tasks.Task LoadSimilarAsync(string file, CancellationTokenSource source)
        {
            try
            {
                // Selecting quickly through a folder must not start a search per file
                await System.Threading.Tasks.Task.Delay(350);
                if (source.IsCancellationRequested) return;
                var found = await _index.SimilarDocumentsAsync(_config, file, 8);
                if (source.IsCancellationRequested) return;
                SimilarList.ItemsSource = found.Select(d => new SimilarItem { Path = d.Path }).ToList();
                SimilarTitle.Text = found.Count == 0 ? "Documentos parecidos (ninguno; ¿índices al día?)" : "Documentos parecidos (" + found.Count + ")";
            }
            catch (Exception ex)
            {
                App.Log("Similar " + file, ex);
                if (!source.IsCancellationRequested) SimilarTitle.Text = "Documentos parecidos (no disponible)";
            }
        }
    }
}
