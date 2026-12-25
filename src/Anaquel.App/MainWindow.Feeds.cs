using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Anaquel.Feeds;

namespace Anaquel
{
    public partial class MainWindow
    {
        FeedsService _feeds;
        readonly ObservableCollection<FeedItem> _feedItems = new ObservableCollection<FeedItem>();
        List<FeedItem> _feedLoaded = new List<FeedItem>();
        List<string> _feedErrors = new List<string>();
        FolderNode _feedNode;
        int _feedLoadId;
        bool _loadingProfiles;
        readonly SecretStore _secrets = new SecretStore();
        System.Threading.CancellationTokenSource _translateCts;

        void InitFeeds()
        {
            _feeds = new FeedsService(_config);
            // At start, not only when a style sheet is first read: a copy that is an old built-in version is brought up to date (see OldBuiltIns)
            try { FeedsService.EnsureCss(); } catch (Exception ex) { App.Log("EnsureCss", ex); }
            FeedList.ItemsSource = _feedItems;
            RefreshProfileBox();

            FeedRefresh.Click += async (_, __) => await LoadFeedAsync(true);
            FeedShowRead.Checked += (_, __) => ApplyFeedFilter();
            FeedShowRead.Unchecked += (_, __) => ApplyFeedFilter();
            FeedList.SelectionChanged += (_, __) => { UpdateFeedButtons(); PreviewFeedItem(); };
            FeedList.MouseDoubleClick += (_, __) => OpenFeedLink();
            FeedFull.Click += async (_, __) => await ToggleFullArticleAsync();
            FeedSummarize.Click += (_, __) => OpenSummary();
            FeedTranslate.Click += async (_, __) => await ToggleTranslationAsync();
            FeedPdf.Click += async (_, __) => await CreateFeedPdfAsync();
            FeedFavorite.Click += async (_, __) => await SaveFeedFavoriteAsync();
            FeedMarkRead.Click += (_, __) => ToggleFeedRead();
            FeedOpenLink.Click += (_, __) => OpenFeedLink();
            FeedProfileBox.SelectionChanged += (_, __) =>
            {
                if (_loadingProfiles || !(FeedProfileBox.SelectedItem is string name)) return;
                _config.FeedProfile = name;
                try { _config.Save(); } catch (Exception ex) { App.Log("FeedProfile", ex); }
                PreviewFeedItem(); // the style depends on the profile
            };
            Closed += (_, __) => { _feeds.SaveReadState(); _feeds.Dispose(); };
            UpdateFeedButtons();
        }

        void RefreshProfileBox()
        {
            _loadingProfiles = true;
            FeedProfileBox.ItemsSource = _feeds.Profiles.Select(p => p.Name).ToList();
            FeedProfileBox.SelectedItem = _feeds.CurrentProfile.Name;
            _loadingProfiles = false;
        }

        void ShowFeedPanel()
        {
            ListHost.Visibility = Visibility.Collapsed; // the file list gives way to the feed entries
            ResultsPanel.Visibility = Visibility.Collapsed;
            DevonthinkPanel.Visibility = Visibility.Collapsed;
            FeedPanel.Visibility = Visibility.Visible;
            UpdateDocButtons();
        }

        void OnFeedNodeSelected(FolderNode node)
        {
            _root = null;
            _feedNode = node;
            ShowFeedPanel();
            FeedTitle.Text = node.IsFeedRoot ? "Todas las fuentes" : node.Name;
            var ignored = LoadFeedAsync(false);
        }

        /// <summary>«Añadir feed…» from the Feeds branch of the tree: the same dialog as Configuración › Feeds, saved at once.</summary>
        void AddFeedFromTree()
        {
            var dialog = new FeedSourceDialog(null) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            var source = dialog.Result;
            if (_config.FeedSources.Any(s => string.Equals(s.Url, source.Url, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "Esa dirección ya está en la lista.", "Feeds");
                return;
            }
            _config.FeedSources.Add(source);
            _config.Save();
            AppLog.Info("Feed añadido: " + source.Name + " " + source.Url);
            if (FeedPanel.Visibility == Visibility.Visible) ShowFolder();
            _feedNode = null;
            RefreshRoots();
            Status.Text = "Feed «" + source.Name + "» añadido.";
        }

        string FeedSignature() => string.Join(";", _config.FeedSources.Select(s => s.Name + "|" + s.Url));

        FolderNode FeedRootNode => (Tree.ItemsSource as IEnumerable<FolderNode>)?.FirstOrDefault(n => n.IsFeedRoot);

        async Task LoadFeedAsync(bool force)
        {
            var node = _feedNode;
            if (node == null) return;
            var id = ++_feedLoadId;
            var sources = node.IsFeedRoot ? _config.FeedSources.ToList() : new List<FeedSource> { node.Feed };
            if (sources.Count == 0)
            {
                _feedItems.Clear();
                FeedStatus.Text = "No hay fuentes RSS. Añádelas en Configuración › Feeds.";
                return;
            }

            FeedStatus.Text = "Descargando…";
            FeedRefresh.IsEnabled = false;
            var entries = new List<FeedEntry>();
            var errors = new List<string>();
            await Task.WhenAll(sources.Select(async source =>
            {
                try
                {
                    var fetched = await _feeds.FetchAsync(source, force);
                    lock (entries) entries.AddRange(fetched);
                }
                catch (Exception ex)
                {
                    lock (errors) errors.Add(source.Name + ": " + ex.Message);
                    App.Log("Feed " + source.Url, ex);
                }
            }));
            FeedRefresh.IsEnabled = true;
            if (id != _feedLoadId) return; // another feed was chosen meanwhile

            _feeds.ReadState.Merge(); // what another computer marked since the last look
            _feedErrors = errors;
            var ordered = _config.FeedOldestFirst
                ? entries.OrderBy(e => e.Published ?? DateTimeOffset.MaxValue) // entries without a date go last
                : entries.OrderByDescending(e => e.Published ?? DateTimeOffset.MinValue);
            _feedLoaded = ordered
                .Select(e => new FeedItem(e, _feeds.ReadState.IsRead(e.Id)))
                .ToList();
            UpdateUnreadSuffixes();
            ApplyFeedFilter();
        }

        void ApplyFeedFilter()
        {
            var selectedId = (FeedList.SelectedItem as FeedItem)?.Entry.Id;
            var showRead = FeedShowRead.IsChecked == true;
            _feedItems.Clear();
            foreach (var item in _feedLoaded.Where(i => showRead || !i.IsRead)) _feedItems.Add(item);

            var again = selectedId == null ? null : _feedItems.FirstOrDefault(i => i.Entry.Id == selectedId);
            if (again != null) FeedList.SelectedItem = again;
            else if (_feedItems.Count > 0 && _config.FeedOldestFirst) FeedList.SelectedIndex = 0; // reading starts at the oldest unread

            var unread = _feedLoaded.Count(i => !i.IsRead);
            FeedStatus.Text = unread + " sin leer de " + _feedLoaded.Count +
                              (_feedErrors.Count > 0 ? " · " + _feedErrors.Count + " fuente(s) con error: " + _feedErrors[0] : "");
        }

        void UpdateUnreadSuffixes()
        {
            var root = FeedRootNode;
            if (root == null) return;
            var total = 0;
            foreach (var child in root.Children)
            {
                var unread = child.Feed == null ? -1 : _feeds.UnreadCount(child.Feed);
                child.Suffix = unread >= 0 ? "(" + unread + ")" : "";
                if (unread > 0) total += unread;
            }
            root.Suffix = total > 0 ? "(" + total + ")" : "";
        }

        FeedItem SelectedFeedItem => FeedList.SelectedItem as FeedItem;

        void UpdateFeedButtons()
        {
            var item = SelectedFeedItem;
            var has = item != null;
            FeedFull.IsEnabled = FeedPdf.IsEnabled = FeedFavorite.IsEnabled = FeedMarkRead.IsEnabled = FeedOpenLink.IsEnabled = FeedSummarize.IsEnabled = has;
            FeedTranslate.IsEnabled = has || _translateCts != null;
            SetFeedButton(FeedTranslate, _translateCts != null ? "Cancelar la traducción" : has && item.Translation != null ? "Ver el original" : "Traducir el artículo al español conservando imágenes y enlaces",
                _translateCts != null ? "Close" : has && item.Translation != null ? "TranslateOff" : "Translate");
            SetFeedButton(FeedMarkRead, has && item.IsRead ? "Marcar la entrada como no leída" : "Marcar la entrada como leída", has && item.IsRead ? "EmailOutline" : "EmailOpenOutline");
            SetFeedButton(FeedFull, has && item.FullHtml != null ? "Volver al resumen del feed" : "Descargar el artículo completo cuando el feed solo trae un resumen",
                has && item.FullHtml != null ? "FileUndoOutline" : "FileDocumentPlusOutline");
        }

        /// <summary>The feed bar is icon-only: state changes the tooltip and the icon.</summary>
        static void SetFeedButton(System.Windows.Controls.Button button, string tip, string icon)
        {
            button.ToolTip = tip;
            if (button.Content is MaterialDesignThemes.Wpf.PackIcon pack) pack.Kind = (MaterialDesignThemes.Wpf.PackIconKind)Enum.Parse(typeof(MaterialDesignThemes.Wpf.PackIconKind), icon);
        }

        /// <summary>The article as it will be printed (same builder and style) plus screen-only rules, with scripts blocked by policy.</summary>
        async void PreviewFeedItem()
        {
            var item = SelectedFeedItem;
            if (item == null || Preview.CoreWebView2 == null) return;
            var token = _previewToken = Guid.NewGuid().ToString();
            try
            {
                var css = await _feeds.LoadCssAsync(_feeds.CurrentProfile, _cssOverride);
                css += "\nbody { box-sizing: border-box; max-width: 860px; margin: 0 auto; padding: 20px 28px; }\n";
                var html = ArticleHtmlBuilder.Build(item.ForRender, css, ArticleHtmlBuilder.PreviewPolicy);

                var page = await Task.Run(() =>
                {
                    var folder = Path.Combine(Config.Dir, "temp");
                    Directory.CreateDirectory(folder);
                    foreach (var old in Directory.GetFiles(folder, "feed-*.html"))
                    {
                        try { if (File.GetCreationTimeUtc(old) < DateTime.UtcNow.AddMinutes(-2)) File.Delete(old); } catch { }
                    }
                    var path = Path.Combine(folder, "feed-" + Guid.NewGuid().ToString("N") + ".html");
                    File.WriteAllText(path, html, new UTF8Encoding(false));
                    return path;
                });
                if (token == _previewToken) Preview.CoreWebView2.Navigate(new Uri(page).AbsoluteUri);
            }
            catch (Exception ex) { App.Log("PreviewFeedItem", ex); }
        }

        async Task ToggleFullArticleAsync()
        {
            var item = SelectedFeedItem;
            if (item == null) return;
            if (item.FullHtml != null)
            {
                item.FullHtml = null;
                UpdateFeedButtons();
                PreviewFeedItem();
                return;
            }
            if (string.IsNullOrEmpty(item.Entry.Link)) { FeedStatus.Text = "La entrada no tiene enlace al artículo."; return; }

            AppLog.Info("Artículo completo: descargando " + item.Entry.Link);
            FeedFull.IsEnabled = false;
            FeedStatus.Text = "Descargando el artículo completo…";
            try
            {
                item.FullHtml = await _feeds.FullArticleAsync(item.Entry);
                AppLog.Info("Artículo completo: cargado «" + item.Entry.Title + "»");
                FeedStatus.Text = "Artículo completo cargado.";
                PreviewFeedItem();
            }
            catch (Exception ex)
            {
                FeedStatus.Text = "No se pudo obtener el artículo completo: " + ex.Message;
                App.Log("FullArticle " + item.Entry.Link, ex);
            }
            finally { UpdateFeedButtons(); }
        }

        async Task CreateFeedPdfAsync()
        {
            var item = SelectedFeedItem;
            if (item == null) return;
            var entry = item.ForRender; // a translated article is printed translated
            var profile = _feeds.CurrentProfile;
            var folder = string.IsNullOrWhiteSpace(_config.FeedPdfFolder) ? Config.InboxPath : _config.FeedPdfFolder;

            FeedPdf.IsEnabled = false;
            FeedStatus.Text = "Generando el PDF…";
            try
            {
                Directory.CreateDirectory(folder);
                var name = Anaquel.Search.FileNames.Sanitize(ArticleHtmlBuilder.SuggestFileName(entry)) + ".pdf";
                var target = FileOps.UniquePath(Path.Combine(folder, name), false);
                var css = await _feeds.LoadCssAsync(profile, _cssOverride);
                await _feeds.Renderer.RenderAsync(ArticleHtmlBuilder.Build(entry, css), target, profile, entry.Link);
                CacheMirror.Copy(_config.CacheFolder, target, false);

                item.IsRead = true; // converting an article is how it gets handled, as in DeskPanel
                _feeds.ReadState.MarkRead(item.Entry.Id);
                _feeds.SaveReadState();
                UpdateUnreadSuffixes();
                UpdateFeedButtons();
                var where = FileOps.SamePath(folder, Config.InboxPath) ? "el Inbox" : folder;
                FeedStatus.Text = "PDF creado en " + where + ": " + Path.GetFileName(target);
                App.Info("PDF de feed «" + entry.Title + "»: " + target);
            }
            catch (Exception ex)
            {
                FeedStatus.Text = "No se pudo crear el PDF: " + ex.Message;
                App.Log("FeedPdf", ex);
            }
            finally { FeedPdf.IsEnabled = SelectedFeedItem != null; }
        }

        void ToggleFeedRead()
        {
            var item = SelectedFeedItem;
            if (item == null) return;
            item.IsRead = !item.IsRead;
            AppLog.Info((item.IsRead ? "Marcada como leída: " : "Marcada como no leída: ") + item.Entry.Title);
            if (item.IsRead) _feeds.ReadState.MarkRead(item.Entry.Id); else _feeds.ReadState.MarkUnread(item.Entry.Id);
            _feeds.SaveReadState();
            UpdateUnreadSuffixes();
            UpdateFeedButtons();
            var unread = _feedLoaded.Count(i => !i.IsRead);
            FeedStatus.Text = unread + " sin leer de " + _feedLoaded.Count;
        }

        void OpenFeedLink()
        {
            var link = SelectedFeedItem?.Entry.Link;
            if (!string.IsNullOrEmpty(link)) OpenExternal(link);
        }

        /// <summary>Links clicked inside any preview (articles, extracted text) open in the default browser instead of replacing the preview.</summary>
        // null = the configured extra stylesheet, "" = none, otherwise a file of the styles folder. Session-only, shared by all entries.
        string _cssOverride;

        /// <summary>Right-click on a feed article offers the styles folder as a submenu; other previews keep the browser's menu.</summary>
        void HookStyleMenu()
        {
            Preview.CoreWebView2.ContextMenuRequested += (s, e) =>
            {
                if (FeedPanel.Visibility != Visibility.Visible || SelectedFeedItem == null) return;
                try
                {
                    var env = Preview.CoreWebView2.Environment;
                    var configured = string.IsNullOrWhiteSpace(_config.FeedCustomCss) ? "ninguno" : _config.FeedCustomCss;
                    var menu = env.CreateContextMenuItem("Estilo del artículo (CSS)", null, Microsoft.Web.WebView2.Core.CoreWebView2ContextMenuItemKind.Submenu);

                    void Add(string label, string value)
                    {
                        var item = env.CreateContextMenuItem(label, null, Microsoft.Web.WebView2.Core.CoreWebView2ContextMenuItemKind.Radio);
                        item.IsChecked = string.Equals(_cssOverride, value, StringComparison.OrdinalIgnoreCase);
                        item.CustomItemSelected += (_, __) => { _cssOverride = value; AppLog.Info("Estilo de feeds: " + (value ?? "por defecto")); PreviewFeedItem(); };
                        menu.Children.Add(item);
                    }
                    Add("Por defecto (" + configured + ")", null);
                    Add("Solo el CSS del perfil", "");
                    foreach (var file in FeedsService.CssFiles()) Add(file, file);

                    e.MenuItems.Insert(0, env.CreateContextMenuItem("", null, Microsoft.Web.WebView2.Core.CoreWebView2ContextMenuItemKind.Separator));
                    e.MenuItems.Insert(0, menu);
                }
                catch (Exception ex) { App.Log("StyleMenu", ex); }
            };
        }

        void HookPreviewNavigation()
        {
            HookStyleMenu();
            Preview.CoreWebView2.NavigationStarting += (s, e) =>
            {
                if (DocLinks.IsLink(e.Uri)) { e.Cancel = true; OpenLink(e.Uri); return; } // a link to a document, written in a note
                // Navigate() from code also counts as user-initiated, so the app's own viewer origin must be let through
                if (e.IsUserInitiated && !e.Uri.StartsWith(LocalContentServer.Origin, StringComparison.OrdinalIgnoreCase) && !IsBookHost(e.Uri) && (e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                {
                    e.Cancel = true;
                    OpenExternal(e.Uri);
                }
            };
            Preview.CoreWebView2.NavigationCompleted += (s, e) =>
            {
                if (!e.IsSuccess) AppLog.Warn("Vista previa: la navegación falló (" + e.WebErrorStatus + ") en " + Preview.CoreWebView2.Source);
                else OnPreviewLoadedForFind();
            };
            Preview.CoreWebView2.NewWindowRequested += (s, e) =>
            {
                e.Handled = true; // target="_blank" links: never open a second WebView window
                if (DocLinks.IsLink(e.Uri)) OpenLink(e.Uri); else OpenExternal(e.Uri);
            };
        }

        static void OpenExternal(string url)
        {
            if (!(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { App.Log("OpenExternal " + url, ex); }
        }
    }
}
