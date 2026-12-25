using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Anaquel.Search.Extraction;

namespace Anaquel
{
    public partial class MainWindow : Window
    {
        static readonly HashSet<string> Previewable = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".txt", ".log", ".json", ".xml", ".csv" };

        readonly Config _config = Config.Load();
        string _root;
        string _current = "";
        string _lastPreview;
        readonly InboxWatcher _watcher = new InboxWatcher(Config.InboxPath);
        // _catalog is created in the constructor: it needs this window's dispatcher

        public MainWindow()
        {
            SettingsWindow.ApplyLimits(_config.Search);
            _ocr = new OcrService(() => _config.Ocr);
            PdfViewerControl.Settings = () => _config.PdfAnnotations;
            Anaquel.Search.Extraction.ExtractionServices.Ocr = _ocr; // the indexer asks it for the text of PDFs that have none
            MigrateStartupEntry();
            ThemeService.Apply(_config.Theme);
            InitializeComponent();
            ApplyPreviewBackground();
            _catalog = new FolderCatalog(Dispatcher);
            _index = new IndexService(_config);
            Directory.CreateDirectory(Config.InboxPath);
            RestoreLayout();
            Closed += (_, __) => _watcher.Dispose();

            _watcher.Message += m => Dispatcher.BeginInvoke(new Action(() => Status.Text = m));
            ApplyWatch();

            InitFileList();

            Tree.SelectedItemChanged += (_, e) => OnTreeSelected(e.NewValue as FolderNode);
            AddBase.Click += (_, __) => AddBaseFolder();
            RemoveBase.Click += (_, __) => RemoveSelectedBase();
            Up.Click += (_, __) =>
            {
                var d = Directory.GetParent(_current);
                if (d != null && IsInside(d.FullName, _root)) Navigate(d.FullName);
            };
            Loaded += async (_, __) =>
            {
                RefreshRoots();
                GoTo(Config.InboxPath); // start on the Inbox
                await Preview.EnsureCoreWebView2Async(await WebEnvironment.GetAsync());
                HookPreviewNavigation();
                ApplyPreviewBackground();
            };
            InitSearch();
            InitShortcuts();
            InitDragDrop();
            InitTray();
            InitWeb();
            InitFeedKeys();
            InitMatches();
            InitNameSearch();
            InitFeeds();
            InitDevonthink();
            InitViewRefresh();
            LogButton.Click += (_, __) => OpenLog();
            QuitButton.Click += (_, __) => QuitFromUser();
            RulesButton.Click += async (_, __) => await RunRulesAsync();
            RulesButton.PreviewMouseRightButtonUp += (_, e) => { ShowRulesMenu(); e.Handled = true; };
            InitLayoutToggle();
            InitAudioNote();
            ShortcutsButton.Click += (_, __) => ShortcutsHelpWindow.ShowSingle(this, _config);
            AudioButton.Click += (_, __) => OpenAudio();
            VerifyButton.Click += (_, __) => OpenVerify();
            PdfAnnotateButton.Click += (_, __) => OpenPdfAnnotation();
            NotesViewButton.Click += (_, __) => OpenNotesBrowser();
            InitSimilar();
            InitInlineAnnotation();
            InitFindInPreview();
            Title = "Anaquel " + AppVersion.Text; // the version in the title bar
            DuplicatesButton.Click += (_, __) => OpenDuplicates();
            InitTranslatorButton();
            AskButton.Click += (_, __) => OpenAsk();
            AskSelectionButton.Click += (_, __) => OpenAskSelection();
            InboxRailButton.Click += (_, __) => GoTo(Config.InboxPath);
            FeedsRailButton.Click += (_, __) => ShowFeedsRoot();
            InitDocumentActions();
            InitEditor();
            OcrButton.Click += async (_, __) => await RunOcrAsync();
            OcrPdfButton.Click += async (_, __) => await RunOcrPdfAsync();
            TranslateDocButton.Click += async (_, __) => await TranslateDocumentsAsync();
            WebCaptureButton.Click += (_, __) => OpenWebCapture();
            FavoriteButton.Click += (_, __) => ToggleFavorite(FeedPanel.Visibility == Visibility.Visible ? null : _current);
        }

        static bool IsInside(string path, string root) => FileOps.IsSameOrInside(path, root);

        void RestoreLayout()
        {
            TreeCol.Width = new GridLength(Math.Max(120, _config.TreeWidth));
            ListCol.Width = new GridLength(Math.Max(250, _config.ListWidth));
            RestoreVerticalLayout();
            var w = _config.Window;
            if (w == null || w.Width < 400 || w.Height < 250) return;
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            // Ignore a saved position that is now off every monitor (e.g. an unplugged screen)
            if (!new Rect(w.Left, w.Top, w.Width, w.Height).IntersectsWith(screen)) return;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = w.Left; Top = w.Top; Width = w.Width; Height = w.Height;
            if (w.Maximized) WindowState = WindowState.Maximized;
        }

        void SaveLayout()
        {
            try
            {
                CaptureView();
                FlushPdfPosition();
                var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
                _config.Window = new WindowSettings { Left = b.Left, Top = b.Top, Width = b.Width, Height = b.Height, Maximized = WindowState == WindowState.Maximized };
                _config.TreeWidth = TreeCol.ActualWidth;
                RememberPaneSizes();
                _config.Save();
            }
            catch (Exception ex) { App.Log("SaveLayout", ex); }
        }

        void ChooseWatchFolder()
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "Carpeta cuyo contenido se moverá al inbox" };
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            var p = dlg.SelectedPath.TrimEnd(Path.DirectorySeparatorChar);
            var error = InboxWatcher.Validate(p, Config.InboxPath);
            if (error != null) { MessageBox.Show(this, error, "Carpeta monitorizada"); return; }
            _config.WatchFolder = p;
            _config.Save();
            ApplyWatch();
        }

        void ApplyWatch()
        {
            if (string.IsNullOrEmpty(_config.WatchFolder)) { _watcher.Stop(); WatchInfo.Text = "Sin carpeta monitorizada"; }
            else
            {
                _watcher.Start(_config.WatchFolder);
                WatchInfo.Text = _watcher.WatchFolder == null ? "Monitor no disponible: " + _config.WatchFolder : "Monitorizando: " + _config.WatchFolder;
            }
            ApplyRuleWatcher();
        }

        void Navigate(string path)
        {
            _navTarget = path;
            var navigating = _list.NavigateAsync(path);
        }

        void RefreshRoots()
        {
            var nodes = new List<FolderNode> { new FolderNode(Config.InboxPath, "Inbox") };
            var devonthink = CreateDevonthinkTreeNode(); // right under the Inbox, as on the Mac
            if (devonthink != null) nodes.Add(devonthink);
            _favoritesNode = FolderNode.CreateFavoritesRoot(_config.FavoriteFolders);
            nodes.Add(_favoritesNode);
            _savedNode = FolderNode.CreateSavedRoot(_config.SavedSearches);
            nodes.Add(_savedNode);
            nodes.AddRange(_config.Bases.Where(Directory.Exists).Select(b => new FolderNode(b)));
            nodes.Add(FolderNode.CreateFeedRoot(_config.FeedSources)); // RSS as one more database
            Tree.ItemsSource = nodes;
            _catalog.Refresh(Roots()); // the move/copy/go dialog lists every folder of every base
        }

        void OnTreeSelected(FolderNode node)
        {
            if (node == null) return;
            if (node.IsFavoritesRoot || node.IsSavedRoot) return;
            if (_annotating && (node.Saved != null || node.IsVirtual))
            {
                // Search results and feeds drive the preview pane, which the annotation viewer is covering: settle the PDF first
                LeaveAnnotatingThen(() => OnTreeSelected(node));
                return;
            }
            if (IsEditing && (node.Saved != null || node.IsVirtual))
            {
                // Search results and feeds drive the preview pane, which the editor is covering: settle the edit first
                LeaveEditorThen(() => OnTreeSelected(node));
                return;
            }
            if (node.IsDevonthinkNode) { OnDevonthinkNodeSelected(node); return; }
            if (node.Saved != null) { DevonthinkPanel.Visibility = Visibility.Collapsed; RunSavedSearch(node.Saved); return; }
            if (node.IsVirtual) { OnFeedNodeSelected(node); return; }
            if (FeedPanel.Visibility == Visibility.Visible || InDevonthink) ShowFolder(); // coming back from a feed or DEVONthink to a real folder
            _root = RootForNode(node);
            if (!FileOps.SamePath(node.FullPath, _navTarget)) Navigate(node.FullPath); // GoTo may already be heading there
        }

        void AddBaseFolder()
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "Elige la carpeta de la nueva base" };
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            var p = dlg.SelectedPath.TrimEnd(Path.DirectorySeparatorChar);
            if (_config.Bases.Contains(p, StringComparer.OrdinalIgnoreCase)) return;
            _config.Bases.Add(p);
            AppLog.Info("Base añadida: " + p);
            _config.Save();
            RefreshRoots();
        }

        void RemoveSelectedBase()
        {
            var b = _config.Bases.FirstOrDefault(x => x.Equals(_root, StringComparison.OrdinalIgnoreCase));
            if (b == null) { Status.Text = "Selecciona una carpeta dentro de una base (el inbox no se puede quitar)."; return; }
            _config.Bases.Remove(b);
            AppLog.Info("Base quitada de la lista: " + b);
            try { if (IntegrityStore.Delete(b)) AppLog.Info("Estado de verificación borrado: " + IntegrityStore.FileFor(b)); }
            catch (Exception ex) { AppLog.Warn("No se pudo borrar el estado de verificación de " + b, ex); }
            _config.Save();
            _root = null;
            RefreshRoots();

            // The base is gone from the list, so its index is useless: drop it too (rebuilding it later is just an update)
            var freed = _index.DeleteIndexOf(b, out var problem);
            Status.Text = freed > 0 ? "Base quitada y su índice borrado (" + IndexStorage.FormatSize(freed) + " liberados)."
                        : freed < 0 ? "Base quitada, pero no se pudo borrar su índice: " + problem + ". Se puede borrar a mano en la carpeta de índices."
                        : "Base quitada.";
        }

        /// <summary>EPUB, Office, HTML, RTF, ZIP…: the text the index holds, as plain reading (no layout), like DeskPanel.</summary>
        async void ShowTextPreview(string file, ITextExtractor extractor)
        {
            var token = _previewToken = Guid.NewGuid().ToString();
            Preview.CoreWebView2.NavigateToString(Message("Cargando…"));
            try
            {
                var page = await Task.Run(() => BuildTextPreview(file, Path.GetFileName(file), null, extractor));
                if (token == _previewToken && file == _lastPreview) Preview.CoreWebView2.Navigate(new Uri(page).AbsoluteUri);
            }
            catch (Exception ex)
            {
                App.Log("ShowTextPreview " + file, ex);
                if (token == _previewToken) Preview.CoreWebView2.NavigateToString(Message("No se pudo leer el documento: " + ex.Message));
            }
        }

        void UpdatePreview()
        {
            if (IsEditing) { SelectionChangedWhileEditing(); return; }
            if (_annotating) { SelectionChangedWhileAnnotating(); return; }
            if (ResultsPanel.Visibility == Visibility.Visible || FeedPanel.Visibility == Visibility.Visible || InDevonthink) { FlushPdfPosition(); RefreshSimilar(null); UpdateEditBar(null); UpdatePdfBar(null); return; } // search results and feed entries drive the preview
            string file = null;
            try
            {
                var sel = _list.SelectedPaths;
                if (sel.Count == 1 && File.Exists(sel[0])) file = sel[0];
            }
            catch { }
            if (file == _lastPreview) return;
            FlushPdfPosition(); // leaving an Inbox PDF: where it stopped is stored
            _lastPreview = file;
            RefreshSimilar(file);
            UpdateEditBar(file);
            UpdatePdfBar(file);
            if (Preview.CoreWebView2 == null) return;
            if (file != null && string.Equals(Path.GetExtension(file), ".md", StringComparison.OrdinalIgnoreCase))
                ShowMarkdownPreview(file);
            else if (file != null && IsHtmlFile(file))
                ShowHtmlPreview(file);
            else if (file != null && PdfPositions.IsInboxPdf(file))
                ShowInboxPdf(file);
            else if (file != null && IsEpub(file))
                ShowEpubPreview(file);
            else if (file != null && Previewable.Contains(Path.GetExtension(file)))
                Preview.CoreWebView2.Navigate(new Uri(file).AbsoluteUri);
            else if (file != null && _index.Extractors.TryGet(Path.GetExtension(file), out var extractor))
                ShowTextPreview(file, extractor);
            else
                Preview.CoreWebView2.NavigateToString(file == null ? "" :
                    "<p style='font-family:Segoe UI;color:#666'>Sin vista previa para " + System.Net.WebUtility.HtmlEncode(Path.GetFileName(file)) + "</p>");
        }
    }
}
