using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Anaquel.Feeds;
using Forms = System.Windows.Forms;

namespace Anaquel
{
    internal sealed partial class SettingsWindow
    {
        const string NoCssLabel = "(ninguno)";

        ObservableCollection<FeedSource> _feedSources;
        string _feedPdfFolder = "";
        string _feedCss = "";

        void InitFeedsTab()
        {
            _feedSources = new ObservableCollection<FeedSource>(_config.FeedSources.Select(s => new FeedSource { Name = s.Name, Url = s.Url }));
            _feedPdfFolder = _config.FeedPdfFolder ?? "";
            _feedCss = _config.FeedCustomCss ?? "";
            FeedSourcesList.ItemsSource = _feedSources;

            var css = new System.Collections.Generic.List<string> { NoCssLabel };
            css.AddRange(FeedsService.CssFiles());
            FeedCssBox.ItemsSource = css;
            FeedCssBox.SelectedItem = css.Contains(_feedCss) ? _feedCss : NoCssLabel;
            FeedCssBox.SelectionChanged += (_, __) => _feedCss = FeedCssBox.SelectedItem as string == NoCssLabel ? "" : (FeedCssBox.SelectedItem as string ?? "");

            FeedAddButton.Click += (_, __) =>
            {
                var dialog = new FeedSourceDialog(null) { Owner = this };
                if (dialog.ShowDialog() == true) AddSource(dialog.Result);
            };
            FeedEditButton.Click += (_, __) => EditSelectedSource();
            FeedSourcesList.MouseDoubleClick += (_, __) => EditSelectedSource();
            FeedRemoveButton.Click += (_, __) =>
            {
                if (FeedSourcesList.SelectedItem is FeedSource selected) _feedSources.Remove(selected);
            };
            FeedImportButton.Click += (_, __) => ImportFromDeskPanel();

            FeedPdfInboxButton.Click += (_, __) => { _feedPdfFolder = ""; ShowFeedPdfFolder(); };
            FeedPdfChooseButton.Click += (_, __) =>
            {
                var dialog = new Forms.FolderBrowserDialog { Description = "Carpeta donde guardar los PDF de los artículos", SelectedPath = _feedPdfFolder };
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                _feedPdfFolder = dialog.SelectedPath.TrimEnd('\\', '/');
                ShowFeedPdfFolder();
            };
            FeedCssFolderButton.Click += (_, __) =>
            {
                FeedsService.CssFiles(); // creates the folders and shares the custom sheets this computer already had
                try { Directory.CreateDirectory(FeedsService.CustomCssFolder); Process.Start("explorer.exe", "\"" + FeedsService.CustomCssFolder + "\""); }
                catch (Exception ex) { App.Log("OpenCssFolder", ex); }
            };
            FeedOldestBox.IsChecked = _config.FeedOldestFirst;
            FeedAutoReadBox.IsChecked = _config.FeedAutoReadOnNext;
            ShowFeedPdfFolder();
        }

        void ShowFeedPdfFolder() =>
            FeedPdfBox.Text = _feedPdfFolder.Length == 0 ? Config.InboxPath + "  (el Inbox)" : _feedPdfFolder;

        void AddSource(FeedSource source)
        {
            if (_feedSources.Any(s => string.Equals(s.Url, source.Url, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "Esa dirección ya está en la lista.", "Feeds");
                return;
            }
            _feedSources.Add(source);
        }

        void EditSelectedSource()
        {
            if (!(FeedSourcesList.SelectedItem is FeedSource selected)) return;
            var dialog = new FeedSourceDialog(selected) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            var index = _feedSources.IndexOf(selected);
            _feedSources[index] = dialog.Result;
        }

        /// <summary>Brings in the RSS sources of a DeskPanel configuration file (Feeds › Sources).</summary>
        void ImportFromDeskPanel()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "deskpanel.json de DeskPanel", Filter = "deskpanel.json|*.json|Todos los ficheros|*.*" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
                using (var document = JsonDocument.Parse(File.ReadAllText(dialog.FileName), options))
                {
                    if (!document.RootElement.TryGetProperty("Feeds", out var feeds) || !feeds.TryGetProperty("Sources", out var sources))
                    {
                        MessageBox.Show(this, "No encuentro las fuentes (Feeds › Sources) en ese fichero.", "Importar");
                        return;
                    }
                    var added = 0;
                    foreach (var element in sources.EnumerateArray())
                    {
                        var url = element.TryGetProperty("Url", out var u) ? u.GetString() : null;
                        if (string.IsNullOrWhiteSpace(url) || _feedSources.Any(s => string.Equals(s.Url, url, StringComparison.OrdinalIgnoreCase))) continue;
                        var name = element.TryGetProperty("Name", out var n) ? n.GetString() : null;
                        _feedSources.Add(new FeedSource { Name = string.IsNullOrWhiteSpace(name) ? url : name, Url = url });
                        added++;
                    }
                    MessageBox.Show(this, added + " fuente(s) importada(s).", "Importar");
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is InvalidOperationException)
            {
                MessageBox.Show(this, "No se pudo leer el fichero: " + ex.Message, "Importar");
            }
        }
    }
}
