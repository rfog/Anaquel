using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaterialDesignThemes.Wpf;

namespace Anaquel
{
    /// <summary>
    /// DEVONthink of the Mac as one more branch of the tree, right under the Inbox, read over the network through its MCP server (read-only tools),
    /// as AnaquelMac does locally. Databases and groups are browsed in the tree and in a list of their own, documents are previewed as the text
    /// DEVONthink sends, and the search box searches DEVONthink while the list is showing. No file action of Anaquel (move, rename, OCR, rules, drag)
    /// reaches these records: they are not files of this computer.
    /// </summary>
    public partial class MainWindow
    {
        FolderNode _devonthinkNode;
        DevonthinkGroup _devonthinkListed; // the group whose content the list shows (null = the databases)
        readonly Stack<DevonthinkGroup> _devonthinkBack = new Stack<DevonthinkGroup>(); // groups entered from the list, for «up»
        int _devonthinkListId; // the newest listing or search: an older answer arriving later is dropped
        string _devonthinkPreviewUuid;
        bool _devonthinkSearchShown;

        bool InDevonthink => DevonthinkPanel.Visibility == Visibility.Visible;

        void InitDevonthink()
        {
            DevonthinkList.SelectionChanged += (_, __) => { var ignored = PreviewDevonthinkAsync(DevonthinkList.SelectedItem as DevonthinkItem); };
            DevonthinkList.MouseDoubleClick += (_, e) =>
            {
                if ((e.OriginalSource as DependencyObject) is DependencyObject source && ItemsControl.ContainerFromElement(DevonthinkList, source) is ListViewItem row
                    && row.DataContext is DevonthinkItem item)
                    EnterDevonthinkItem(item);
            };
            DevonthinkList.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && DevonthinkList.SelectedItem is DevonthinkItem item) { e.Handled = true; EnterDevonthinkItem(item); }
                else if (e.Key == Key.Back) { e.Handled = true; DevonthinkGoUp(); }
            };
            DevonthinkList.ContextMenuOpening += OnDevonthinkContextMenu;
            DevonthinkUp.Click += (_, __) => DevonthinkGoUp();
            DevonthinkRefresh.Click += async (_, __) =>
            {
                if (_devonthinkSearchShown) { RunSearch(); return; }
                if (_devonthinkListed == null && _devonthinkNode != null) { _config.Devonthink.Databases.Clear(); _devonthinkNode.ResetVirtual(); }
                await ListDevonthinkAsync(_devonthinkListed);
            };
        }

        /// <summary>The «DEVONthink» root for <see cref="RefreshRoots"/>; null when it is switched off.</summary>
        FolderNode CreateDevonthinkTreeNode()
        {
            _devonthinkNode = _config.Devonthink.Enabled ? FolderNode.CreateDevonthinkRoot(node => { var ignored = LoadDevonthinkNodeAsync(node); }) : null;
            return _devonthinkNode;
        }

        /// <summary>Fills a branch when it is expanded: the databases under the root, the subgroups under a database or group.</summary>
        async Task LoadDevonthinkNodeAsync(FolderNode node)
        {
            List<DevonthinkGroup> groups;
            if (node.IsDevonthinkRoot)
            {
                if (_config.Devonthink.Databases.Count == 0 && !await ReadDevonthinkDatabasesAsync()) { node.ResetVirtual(); return; }
                groups = VisibleDevonthinkDatabases().ToList();
            }
            else
            {
                var group = node.Devonthink;
                var children = await RunDevonthinkAsync((settings, token, ct) => DevonthinkService.ChildrenAsync(settings, token, group.GroupUuid, ct));
                if (children == null) { node.ResetVirtual(); return; }
                groups = children.Where(item => item.IsGroup).Select(item => new DevonthinkGroup(group.DatabaseUuid, group.DatabaseName, item.Uuid, item.Name, false)).ToList();
            }
            node.Children.Clear();
            foreach (var group in groups) node.Children.Add(FolderNode.CreateDevonthinkGroup(group, child => { var ignored = LoadDevonthinkNodeAsync(child); }));
        }

        IEnumerable<DevonthinkGroup> VisibleDevonthinkDatabases() =>
            _config.Devonthink.Databases.Where(database => database.Show && database.RootUuid.Length > 0)
                .Select(database => new DevonthinkGroup(database.Uuid, database.Name, database.RootUuid, database.Name, true));

        /// <summary>Reads the open databases into the settings (all shown) and saves them; false when DEVONthink could not be reached.</summary>
        async Task<bool> ReadDevonthinkDatabasesAsync()
        {
            var databases = await RunDevonthinkAsync(DevonthinkService.ReadDatabasesAsync);
            if (databases == null) return false;
            _config.Devonthink.Databases = databases;
            SaveConfigQuietly();
            return true;
        }

        /// <summary>A DEVONthink branch was selected in the tree: its content goes to the list in the centre.</summary>
        void OnDevonthinkNodeSelected(FolderNode node)
        {
            _root = null;
            ShowDevonthinkPanel();
            _devonthinkBack.Clear();
            var ignored = ListDevonthinkAsync(node.Devonthink);
        }

        void ShowDevonthinkPanel()
        {
            SetMatchMode(MatchMode.None);
            _searchCts?.Cancel();
            FlushPdfPosition();
            ListHost.Visibility = Visibility.Collapsed; // the file list gives way to DEVONthink's records
            ResultsPanel.Visibility = Visibility.Collapsed;
            FeedPanel.Visibility = Visibility.Collapsed;
            DevonthinkPanel.Visibility = Visibility.Visible;
            UpdateDocButtons();
            UpdateEditBar(null);
            UpdatePdfBar(null);
            RefreshSimilar(null);
            _lastPreview = null;
        }

        /// <summary>Lists a group (null = the databases) in the centre.</summary>
        async Task ListDevonthinkAsync(DevonthinkGroup group)
        {
            var id = ++_devonthinkListId;
            _devonthinkSearchShown = false;
            _devonthinkPreviewUuid = null;
            DevonthinkUp.IsEnabled = _devonthinkBack.Count > 0;
            if (group == null)
            {
                _devonthinkListed = null;
                DevonthinkTitle.Text = "DEVONthink";
                if (_config.Devonthink.Databases.Count == 0)
                {
                    DevonthinkStatus.Text = "Leyendo las bases de datos de DEVONthink…";
                    if (!await ReadDevonthinkDatabasesAsync()) { if (id == _devonthinkListId) DevonthinkList.ItemsSource = null; return; }
                }
                if (!InDevonthink || id != _devonthinkListId) return;
                var databases = VisibleDevonthinkDatabases()
                    .Select(database => new DevonthinkItem(database.GroupUuid, database.Title, "group", DevonthinkService.DatabaseKind, DateTime.MinValue, database.DatabaseUuid, database.DatabaseName, "/"))
                    .ToList();
                DevonthinkList.ItemsSource = databases;
                DevonthinkStatus.Text = Count(databases.Count, "base de datos", "bases de datos") + ". Escribe arriba para buscar en todas con la búsqueda de DEVONthink.";
                PreviewMessage("Elige una base de datos de DEVONthink.");
                return;
            }

            DevonthinkTitle.Text = "DEVONthink › " + group.Path;
            DevonthinkStatus.Text = "Leyendo «" + group.Title + "»…";
            var children = await RunDevonthinkAsync((settings, token, ct) => DevonthinkService.ChildrenAsync(settings, token, group.GroupUuid, ct));
            if (children == null || !InDevonthink || id != _devonthinkListId) return;
            _devonthinkListed = group;
            DevonthinkList.ItemsSource = children;
            DevonthinkStatus.Text = Count(children.Count(item => item.IsGroup), "grupo", "grupos") + " y " + Count(children.Count(item => !item.IsGroup), "documento", "documentos") + ". La búsqueda de arriba busca en «" + group.Title + "».";
            PreviewMessage(children.Count == 0 ? "Este grupo de DEVONthink está vacío." : "Selecciona un documento para leer su texto. Doble clic o Intro en un grupo: entrar.");
        }

        /// <summary>Double click or Intro: into a group; a document has nothing more to open here (DEVONthink is on the Mac).</summary>
        void EnterDevonthinkItem(DevonthinkItem item)
        {
            if (!item.IsGroup) return;
            _devonthinkBack.Push(_devonthinkListed);
            var database = _config.Devonthink.Databases.FirstOrDefault(d => d.Uuid == item.DatabaseUuid);
            var ignored = ListDevonthinkAsync(new DevonthinkGroup(item.DatabaseUuid, database?.Name ?? item.DatabaseName, item.Uuid, item.Name, item.IsDatabase));
        }

        void DevonthinkGoUp()
        {
            if (_devonthinkBack.Count == 0) return;
            var ignored = ListDevonthinkAsync(_devonthinkBack.Pop());
        }

        /// <summary>The search box while the DEVONthink list is showing: DEVONthink's own search, in the database or group shown (all of them on the root).</summary>
        async void SearchDevonthink(string query)
        {
            var id = ++_devonthinkListId;
            var scope = _devonthinkListed;
            var where = scope == null ? "todas las bases" : "«" + scope.Title + "»";
            DevonthinkStatus.Text = "Buscando «" + query + "» en DEVONthink…";
            var result = await RunDevonthinkAsync((settings, token, ct) => DevonthinkService.SearchAsync(settings, token, query,
                scope?.DatabaseUuid, scope == null || scope.IsDatabase ? null : scope.GroupUuid, ct));
            if (result == null || !InDevonthink || id != _devonthinkListId) return;
            _devonthinkSearchShown = true;
            _devonthinkPreviewUuid = null;
            DevonthinkList.ItemsSource = result.Items;
            DevonthinkTitle.Text = "DEVONthink › búsqueda en " + (scope == null ? "todas las bases" : scope.Path);
            DevonthinkStatus.Text = Count(result.Items.Count, "resultado", "resultados") + (result.Total > result.Items.Count ? " de " + result.Total : "") + " para «" + query + "» en " + where +
                                    ". Borra la búsqueda para volver al contenido.";
            AppLog.Info("DEVONthink: búsqueda «" + query + "» en " + where + ": " + result.Items.Count + " resultados");
            PreviewMessage(result.Items.Count == 0 ? "DEVONthink no encontró nada." : "Selecciona un resultado para leer su texto.");
        }

        /// <summary>A document's text, sent by DEVONthink, as the usual reading page (no layout, no images: its file is on the Mac).</summary>
        async Task PreviewDevonthinkAsync(DevonthinkItem item)
        {
            if (item == null || item.IsGroup) return;
            if (item.Uuid == _devonthinkPreviewUuid) return;
            _devonthinkPreviewUuid = item.Uuid;
            var token = _previewToken = Guid.NewGuid().ToString();
            Preview.CoreWebView2?.NavigateToString(Message("Pidiendo el texto a DEVONthink…"));
            var text = await RunDevonthinkAsync((settings, secret, ct) => DevonthinkService.TextAsync(settings, secret, item.Uuid, ct), quiet: true);
            if (token != _previewToken || !InDevonthink || item.Uuid != _devonthinkPreviewUuid) return;
            if (string.IsNullOrWhiteSpace(text))
            {
                PreviewMessage("DEVONthink no dio texto de «" + item.Name + "» (" + item.Kind + "). Una imagen o un PDF sin texto no tienen nada que leer aquí.");
                return;
            }
            try
            {
                var page = await Task.Run(() => BuildTextPage(NormalizeSpace(text), item.Name + " — DEVONthink", null));
                if (token == _previewToken) Preview.CoreWebView2.Navigate(new Uri(page).AbsoluteUri);
            }
            catch (Exception ex)
            {
                App.Log("PreviewDevonthink " + item.Name, ex);
                PreviewMessage("No se pudo mostrar el texto: " + ex.Message);
            }
        }

        static string Count(int n, string one, string many) => n + " " + (n == 1 ? one : many);

        void PreviewMessage(string text)
        {
            _previewToken = Guid.NewGuid().ToString();
            Preview.CoreWebView2?.NavigateToString(Message(text));
        }

        void OnDevonthinkContextMenu(object sender, ContextMenuEventArgs e)
        {
            var item = (e.OriginalSource as FrameworkElement)?.DataContext as DevonthinkItem;
            if (item == null) { e.Handled = true; return; }
            var menu = new ContextMenu { PlacementTarget = DevonthinkList, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            if (item.IsGroup)
            {
                var enter = new MenuItem { Header = "Entrar en el grupo", Icon = new PackIcon { Kind = PackIconKind.FolderOpenOutline } };
                enter.Click += (_, __) => EnterDevonthinkItem(item);
                menu.Items.Add(enter);
            }
            var link = new MenuItem { Header = "Copiar enlace de DEVONthink", Icon = new PackIcon { Kind = PackIconKind.LinkVariant } };
            link.Click += (_, __) =>
            {
                try { Clipboard.SetText(item.ItemUrl); Status.Text = "Enlace copiado: " + item.ItemUrl; }
                catch (Exception ex) { Status.Text = "No se pudo copiar: " + ex.Message; }
            };
            menu.Items.Add(link);
            DevonthinkList.ContextMenu = menu;
            menu.IsOpen = true;
            e.Handled = true;
        }

        /// <summary>Tree menu «Volver a leer»: the branch forgets what it read (the root, also the list of databases) and lists again if it is shown.</summary>
        void ReloadDevonthinkNode(FolderNode node)
        {
            if (node.IsDevonthinkRoot) _config.Devonthink.Databases.Clear();
            node.ResetVirtual();
            if (InDevonthink && Tree.SelectedItem == node) { _devonthinkBack.Clear(); var ignored = ListDevonthinkAsync(node.Devonthink); }
        }

        /// <summary>What decides the branch: on or off, which Mac, and which databases it shows.</summary>
        string DevonthinkSignature()
        {
            var settings = _config.Devonthink;
            return settings.Enabled + "|" + settings.Host + "|" + settings.Port + "|" + _secrets.Get(DevonthinkService.TokenSecret)?.GetHashCode() + "|" +
                   string.Join(";", settings.Databases.Select(d => d.Uuid + (d.Show ? "+" : "-")));
        }

        /// <summary>
        /// One DEVONthink operation with this computer's settings and token, giving up after a minute. Several may run at once (the tree and the list
        /// read together when the branch opens); the callers drop answers that arrive too late. Failures go to the
        /// list's status line (not with <paramref name="quiet"/>, used by the preview, which says it itself) and to the log. Null when it could not be done.
        /// </summary>
        async Task<T> RunDevonthinkAsync<T>(Func<DevonthinkSettings, string, CancellationToken, Task<T>> operation, bool quiet = false) where T : class
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(1)))
            try
            {
                var settings = _config.Devonthink;
                var token = await Task.Run(() => _secrets.Get(DevonthinkService.TokenSecret));
                return await Task.Run(() => operation(settings, token, cts.Token), cts.Token);
            }
            catch (Exception ex)
            {
                var message = ex is OperationCanceledException ? "DEVONthink no respondió en un minuto." : ex.Message;
                AppLog.Warn("DEVONthink: " + message);
                if (!quiet) DevonthinkStatus.Text = message;
                if (quiet && InDevonthink) PreviewMessage(message);
                return null;
            }
        }
    }
}
