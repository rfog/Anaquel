using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Anaquel.Search.Extraction;

namespace Anaquel
{
    internal enum FileSortKey { Name, Modified, Type, Size }
    internal enum FileViewMode { List, Icons }

    /// <summary>
    /// The middle column of the main window: the files and folders of one folder, in columns (name, date, type, size) or as icons, sorted by the column that was
    /// clicked. It is plain WPF, so keys, mouse and focus behave like the rest of the window (the Explorer view it replaces was a native window that kept
    /// swallowing them). It only shows and selects; what to do with the files (open, copy, paste, delete, rename) is asked of the owner through events.
    /// </summary>
    internal sealed partial class FileListView : UserControl
    {
        readonly ObservableCollection<FileEntry> _items = new ObservableCollection<FileEntry>();
        GridView _details;
        readonly double[] _widths = { 220, 130, 140, 120 };
        readonly string[] _titles = { "Nombre", "Fecha", "Tipo", "Tamaño" };
        CancellationTokenSource _loading;
        Point _dragStart;
        bool _mouseDownOnItem;
        FileEntry _pendingSelect;
        string _folder = "";

        public FileSortKey SortKey { get; private set; }
        public bool SortDescending { get; private set; }
        public FileViewMode Mode { get; private set; }

        public string Folder { get { return _folder; } }
        public int ItemCount { get { return _items.Count; } }

        /// <summary>The folder was read and is on screen.</summary>
        public event Action<string> NavigationComplete;
        public event EventHandler SelectionChanged;
        /// <summary>Double click or Enter on an item.</summary>
        public event Action<FileEntry> ItemInvoked;
        /// <summary>«open», «copy», «cut», «paste», «delete», «rename», «refresh», «up»: keys the list understands but does not carry out.</summary>
        public event Action<string> CommandRequested;
        /// <summary>Files dropped on the list (destination = the folder shown, or the folder row they were dropped on).</summary>
        public event Action<string[], string, DragDropEffects> FilesDropped;
        /// <summary>The sort order or the view mode changed by the user (to remember it).</summary>
        public event EventHandler ViewChanged;

        /// <summary>Right click on a row: the menu for items; right click on the empty part: the other one.</summary>
        public ContextMenu ItemMenu { get; set; }
        public ContextMenu BackgroundMenu { get; set; }

        ListView List;

        public FileListView()
        {
            InitializeComponent();
            ListModeButton.Click += (_, __) => SetMode(FileViewMode.List, true);
            IconsModeButton.Click += (_, __) => SetMode(FileViewMode.Icons, true);
            BuildList();
            UpdateHeaders();
        }

        GridView CreateDetails()
        {
            var view = new GridView { AllowsColumnReorder = false };
            view.Columns.Add(new GridViewColumn { Width = _widths[0], CellTemplate = (DataTemplate)Resources["NameCell"] });
            view.Columns.Add(new GridViewColumn { Width = _widths[1], DisplayMemberBinding = new System.Windows.Data.Binding("ModifiedText") });
            view.Columns.Add(new GridViewColumn { Width = _widths[2], DisplayMemberBinding = new System.Windows.Data.Binding("TypeText") });
            view.Columns.Add(new GridViewColumn { Width = _widths[3], CellTemplate = (DataTemplate)Resources["SizeCell"] });
            for (var i = 0; i < view.Columns.Count; i++) view.Columns[i].Header = HeaderText(i);
            return view;
        }

        /// <summary>The column title, left-aligned like its cells, with the arrow of the sort order on the column it sorts by.</summary>
        object HeaderText(int column)
        {
            var text = _titles[column] + (column == (int)SortKey ? (SortDescending ? " ▼" : " ▲") : "");
            var block = new TextBlock { Text = text, HorizontalAlignment = HorizontalAlignment.Left, TextTrimming = TextTrimming.CharacterEllipsis };
            System.Windows.Automation.AutomationProperties.SetName(block, text);
            return block;
        }

        /// <summary>
        /// The list control is made again for each view mode: a ListView that changes its View on the fly keeps the item containers of the other mode and
        /// ends up showing bare text, so a fresh one (same items, same handlers) replaces it.
        /// </summary>
        void BuildList()
        {
            // The columns belong to one ListView at a time, so each list gets its own, with the widths the user left
            if (_details != null) for (var i = 0; i < _details.Columns.Count; i++) if (_details.Columns[i].ActualWidth > 20) _widths[i] = _details.Columns[i].ActualWidth;
            _details = CreateDetails();
            var list = new ListView { SelectionMode = SelectionMode.Extended, AllowDrop = true, BorderThickness = new Thickness(0), ItemsSource = _items };
            System.Windows.Automation.AutomationProperties.SetAutomationId(list, "FileList");
            System.Windows.Automation.AutomationProperties.SetName(list, "Ficheros de la carpeta");
            TextSearch.SetTextPath(list, "Name");
            VirtualizingPanel.SetIsVirtualizing(list, true);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);

            // Compact rows and headers: the theme's are made for touch and show half as many files. They are built on the theme's own styles, looked up here
            // because a style declared in this control's resources under the same key would find itself. A GridView has its own row style (the one that holds
            // the column presenter): putting another one in its place leaves bare text.
            var rowBase = Mode == FileViewMode.List ? Application.Current.TryFindResource(GridView.GridViewItemContainerStyleKey) as Style : Application.Current.TryFindResource(typeof(ListViewItem)) as Style;
            var rowStyle = new Style(typeof(ListViewItem), rowBase);
            rowStyle.Setters.Add(new Setter(MinHeightProperty, 26.0));
            rowStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(6, 2, 6, 2)));
            if (Mode == FileViewMode.Icons || rowBase != null) list.ItemContainerStyle = rowStyle;

            if (Mode == FileViewMode.List)
            {
                list.View = _details;
                ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            }
            else
            {
                list.ItemsPanel = (ItemsPanelTemplate)Resources["TilesPanel"];
                list.ItemTemplate = (DataTemplate)Resources["IconTile"];
                ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            }

            list.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnHeaderClick));
            // Dragging the edge of a header resizes its column: remember the new widths
            list.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent, new System.Windows.Controls.Primitives.DragCompletedEventHandler((_, e) =>
            {
                if (FindAncestor<GridViewColumnHeader>(e.OriginalSource as DependencyObject) != null) RaiseViewChanged();
            }));
            list.SelectionChanged += (_, __) => { UpdateCount(); var handler = SelectionChanged; if (handler != null) handler(this, EventArgs.Empty); };
            list.MouseDoubleClick += OnDoubleClick;
            list.PreviewKeyDown += OnKeyDown;
            list.PreviewMouseLeftButtonDown += OnMouseDown;
            list.PreviewMouseLeftButtonUp += OnMouseUp;
            list.PreviewMouseMove += OnMouseMove;
            list.PreviewMouseRightButtonDown += OnRightDown;
            list.DragOver += OnDragOver;
            list.Drop += OnDrop;

            List = list;
            ListHolder.Child = list;
            ListModeButton.Opacity = Mode == FileViewMode.List ? 1 : 0.45;
            IconsModeButton.Opacity = Mode == FileViewMode.Icons ? 1 : 0.45;
        }
        // ---- reading the folder ----

        public async Task NavigateAsync(string folder)
        {
            _folder = folder;
            await LoadAsync(folder, null);
        }

        /// <summary>Reads the folder again keeping what was selected.</summary>
        public Task RefreshAsync()
        {
            var keep = SelectedPaths;
            return LoadAsync(_folder, keep);
        }

        async Task LoadAsync(string folder, IList<string> keepSelected)
        {
            if (_loading != null) _loading.Cancel();
            var source = new CancellationTokenSource();
            _loading = source;

            List<FileEntry> entries;
            try { entries = await Task.Run(() => Read(folder, source.Token), source.Token); }
            catch (OperationCanceledException) { return; }
            if (source.IsCancellationRequested) return;

            Sort(entries);
            var selected = keepSelected == null ? null : new HashSet<string>(keepSelected, StringComparer.OrdinalIgnoreCase);
            _items.Clear();
            foreach (var entry in entries) _items.Add(entry);
            if (selected != null && selected.Count > 0)
                foreach (var entry in _items.Where(e => selected.Contains(e.FullPath))) List.SelectedItems.Add(entry);
            UpdateCount();
            if (keepSelected == null) { var handler = NavigationComplete; if (handler != null) handler(folder); }
        }

        static List<FileEntry> Read(string folder, CancellationToken ct)
        {
            var result = new List<FileEntry>();
            try
            {
                var directory = new DirectoryInfo(folder);
                foreach (var info in directory.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        // The app's own staging files of a write in progress are not documents
                        if (info.Name.StartsWith("~", StringComparison.Ordinal) && info.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                        result.Add(FileEntry.From(info));
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return result;
        }

        // ---- sorting ----

        void Sort(List<FileEntry> entries)
        {
            Comparison<FileEntry> compare;
            switch (SortKey)
            {
                case FileSortKey.Modified: compare = (a, b) => a.Modified.CompareTo(b.Modified); break;
                case FileSortKey.Type: compare = (a, b) => string.Compare(a.TypeText, b.TypeText, StringComparison.CurrentCultureIgnoreCase); break;
                case FileSortKey.Size: compare = (a, b) => a.Size.CompareTo(b.Size); break;
                default: compare = (a, b) => 0; break;
            }
            var direction = SortDescending ? -1 : 1;
            // Folders stay together at the top; ties fall back to the name (natural order: 2 before 10), always ascending
            var ordered = entries.Select((e, i) => new { e, i }).ToList();
            ordered.Sort((x, y) =>
            {
                if (x.e.IsFolder != y.e.IsFolder) return x.e.IsFolder ? -1 : 1;
                var c = SortKey == FileSortKey.Name ? ImageFolder.NaturalCompare(x.e.Name, y.e.Name) * direction : compare(x.e, y.e) * direction;
                if (c == 0) c = ImageFolder.NaturalCompare(x.e.Name, y.e.Name);
                return c != 0 ? c : x.i.CompareTo(y.i);
            });
            for (var i = 0; i < entries.Count; i++) entries[i] = ordered[i].e;
        }

        void ReSort()
        {
            var keep = SelectedPaths;
            var entries = _items.ToList();
            Sort(entries);
            _items.Clear();
            foreach (var entry in entries) _items.Add(entry);
            var selected = new HashSet<string>(keep, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _items.Where(e => selected.Contains(e.FullPath))) List.SelectedItems.Add(entry);
            UpdateHeaders();
        }

        /// <summary>First click on a column sorts by it ascending; clicking the same column again reverses it.</summary>
        void OnHeaderClick(object sender, RoutedEventArgs e)
        {
            var header = e.OriginalSource as GridViewColumnHeader;
            if (header == null || header.Column == null || header.Role == GridViewColumnHeaderRole.Padding) return;
            SortBy(_details.Columns.IndexOf(header.Column));
        }

        void SortBy(int column)
        {
            if (column < 0 || column > 3) return;
            var key = (FileSortKey)column;
            SortDescending = key == SortKey ? !SortDescending : false;
            SortKey = key;
            ReSort();
            RaiseViewChanged();
        }

        /// <summary>
        /// A header only answers where its text is (the theme gives it no background to hit), so a click on the empty part of the header row is turned into
        /// the click on the column under it.
        /// </summary>
        bool TryClickEmptyHeader(MouseButtonEventArgs e)
        {
            if (Mode != FileViewMode.List || IsHeader(e.OriginalSource as DependencyObject) && e.OriginalSource is GridViewColumnHeader) return false;
            var presenter = FindDescendant<GridViewHeaderRowPresenter>(List);
            if (presenter == null) return false;
            var point = e.GetPosition(presenter);
            if (point.X < 0 || point.Y < 0 || point.Y > presenter.ActualHeight || point.X > presenter.ActualWidth) return false;
            if (e.OriginalSource is System.Windows.Controls.Primitives.Thumb || FindAncestor<GridViewColumnHeader>(e.OriginalSource as DependencyObject) != null) return false;
            double edge = 0;
            for (var i = 0; i < _details.Columns.Count; i++)
            {
                edge += _details.Columns[i].ActualWidth;
                if (point.X < edge) { SortBy(i); return true; }
            }
            return false;
        }

        static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) return null;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var found = child as T ?? FindDescendant<T>(child);
                if (found != null) return found;
            }
            return null;
        }

        static T FindAncestor<T>(DependencyObject source) where T : DependencyObject
        {
            while (source != null && !(source is T)) source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            return source as T;
        }
        void UpdateHeaders()
        {
            for (var i = 0; i < _details.Columns.Count; i++)
                _details.Columns[i].Header = HeaderText(i);
        }

        public void SetSort(FileSortKey key, bool descending)
        {
            SortKey = key; SortDescending = descending;
            UpdateHeaders();
            if (_items.Count > 0) ReSort();
        }

        // ---- view mode ----

        public void SetMode(FileViewMode mode, bool byUser = false)
        {
            if (Mode == mode && !byUser) return;
            var keep = SelectedPaths;
            Mode = mode;
            BuildList();
            var selected = new HashSet<string>(keep, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _items.Where(e => selected.Contains(e.FullPath))) List.SelectedItems.Add(entry);
            if (byUser) { List.Focus(); RaiseViewChanged(); }
        }
        /// <summary>The column widths as they are now (or were when the list last showed columns), «220,130,140,120».</summary>
        public string ColumnWidthsText
        {
            get
            {
                if (_details != null && Mode == FileViewMode.List) for (var i = 0; i < _details.Columns.Count; i++) if (_details.Columns[i].ActualWidth > 20) _widths[i] = _details.Columns[i].ActualWidth;
                return string.Join(",", _widths.Select(w => Math.Round(w).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        public void SetColumnWidths(string text)
        {
            var parts = (text ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != _widths.Length) return;
            var parsed = new double[_widths.Length];
            for (var i = 0; i < parts.Length; i++)
                if (!double.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out parsed[i]) || parsed[i] < 30 || parsed[i] > 2000) return;
            for (var i = 0; i < parsed.Length; i++) { _widths[i] = parsed[i]; if (_details != null) _details.Columns[i].Width = parsed[i]; }
        }

        void RaiseViewChanged() { var handler = ViewChanged; if (handler != null) handler(this, EventArgs.Empty); }

        // ---- selection ----

        public List<string> SelectedPaths
        {
            get { return List.SelectedItems.Cast<FileEntry>().Select(e => e.FullPath).ToList(); }
        }

        public List<FileEntry> SelectedEntries
        {
            get { return List.SelectedItems.Cast<FileEntry>().ToList(); }
        }

        /// <summary>Index of the item with the keyboard focus (the last one clicked), or -1.</summary>
        public int FocusedIndex
        {
            get
            {
                var focused = Keyboard.FocusedElement as ListViewItem;
                if (focused != null) return List.ItemContainerGenerator.IndexFromContainer(focused);
                return List.SelectedItems.Count > 0 ? _items.IndexOf((FileEntry)List.SelectedItems[List.SelectedItems.Count - 1]) : -1;
            }
        }

        public bool Contains(string path) { return _items.Any(e => string.Equals(e.FullPath, path, StringComparison.OrdinalIgnoreCase)); }

        public bool SelectPath(string path)
        {
            var entry = _items.FirstOrDefault(e => string.Equals(e.FullPath, path, StringComparison.OrdinalIgnoreCase));
            if (entry == null) return false;
            List.SelectedItems.Clear();
            List.SelectedItems.Add(entry);
            List.ScrollIntoView(entry);
            return true;
        }

        public void SelectIndex(int index)
        {
            if (_items.Count == 0) return;
            index = Math.Max(0, Math.Min(index, _items.Count - 1));
            List.SelectedItems.Clear();
            List.SelectedItems.Add(_items[index]);
            List.ScrollIntoView(_items[index]);
        }

        public void FocusList() { List.Focus(); }

        void UpdateCount()
        {
            var selected = List.SelectedItems.Count;
            var text = _items.Count + (_items.Count == 1 ? " elemento" : " elementos");
            if (selected > 0)
            {
                var size = List.SelectedItems.Cast<FileEntry>().Where(e => !e.IsFolder).Sum(e => e.Size);
                text += "  ·  " + selected + (selected == 1 ? " seleccionado" : " seleccionados") + (size > 0 ? " (" + FileEntry.FormatSize(size) + ")" : "");
            }
            CountText.Text = text;
        }

        // ---- keys ----

        void OnKeyDown(object sender, KeyEventArgs e)
        {
            var control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            string command = null;
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) command = "open";
            else if (control && e.Key == Key.C) command = "copy";
            else if (control && e.Key == Key.X) command = "cut";
            else if (control && e.Key == Key.V) command = "paste";
            else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None) command = "delete";
            else if (e.Key == Key.F2) command = "rename";
            else if (e.Key == Key.F5) command = "refresh";
            else if (e.Key == Key.Back && Keyboard.Modifiers == ModifierKeys.None) command = "up";
            else if (control && e.Key == Key.A) { List.SelectAll(); e.Handled = true; return; }
            if (command == null) return;

            e.Handled = true;
            var handler = CommandRequested;
            if (handler != null) handler(command);
        }

        // ---- mouse: open, drag out, context menus ----

        FileEntry EntryAt(DependencyObject source)
        {
            while (source != null && !(source is ListViewItem))
                source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            var item = source as ListViewItem;
            return item == null ? null : item.DataContext as FileEntry;
        }

        void OnDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var entry = EntryAt(e.OriginalSource as DependencyObject);
            if (entry == null) return;
            var handler = ItemInvoked;
            if (handler != null) handler(entry);
            e.Handled = true;
        }

        /// <summary>Clicking an item that is already part of a multiple selection keeps the selection (it may be about to be dragged); a plain click settles it on release.</summary>
        void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (TryClickEmptyHeader(e)) { e.Handled = true; return; }
            _dragStart = e.GetPosition(null);
            var entry = EntryAt(e.OriginalSource as DependencyObject);
            _mouseDownOnItem = entry != null;
            _pendingSelect = null;
            if (entry != null && List.SelectedItems.Count > 1 && List.SelectedItems.Contains(entry) && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1)
            {
                _pendingSelect = entry;
                e.Handled = true;
                List.Focus();
            }
            else if (entry == null && Keyboard.Modifiers == ModifierKeys.None && !(e.OriginalSource is System.Windows.Controls.Primitives.Thumb) && !IsHeader(e.OriginalSource as DependencyObject))
                List.SelectedItems.Clear(); // a click on the empty part clears the selection
        }

        static bool IsHeader(DependencyObject source)
        {
            while (source != null && !(source is GridViewColumnHeader) && !(source is ScrollBar))
                source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            return source != null;
        }

        void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_pendingSelect != null)
            {
                var entry = _pendingSelect;
                _pendingSelect = null;
                List.SelectedItems.Clear();
                List.SelectedItems.Add(entry);
            }
            _mouseDownOnItem = false;
        }

        void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || !_mouseDownOnItem) return;
            var delta = e.GetPosition(null) - _dragStart;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            _mouseDownOnItem = false;
            _pendingSelect = null;
            var paths = SelectedPaths;
            if (paths.Count == 0) return;
            var data = new DataObject(DataFormats.FileDrop, paths.ToArray());
            DragDrop.DoDragDrop(List, data, DragDropEffects.Copy | DragDropEffects.Move);
        }

        void OnRightDown(object sender, MouseButtonEventArgs e)
        {
            var entry = EntryAt(e.OriginalSource as DependencyObject);
            if (entry != null && !List.SelectedItems.Contains(entry))
            {
                List.SelectedItems.Clear();
                List.SelectedItems.Add(entry);
            }
            List.ContextMenu = entry != null ? ItemMenu : BackgroundMenu;
        }

        // ---- dropping files on the list ----

        string DropDestination(DragEventArgs e)
        {
            var target = EntryAt(e.OriginalSource as DependencyObject);
            return target != null && target.IsFolder ? target.FullPath : _folder;
        }

        void OnDragOver(object sender, DragEventArgs e)
        {
            var sources = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
            var destination = DropDestination(e);
            var effect = DropEffect(e, destination, sources);
            e.Effects = effect;
            e.Handled = true;
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            var sources = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
            var destination = DropDestination(e);
            var effect = DropEffect(e, destination, sources);
            e.Handled = true;
            // The owner carries it out (undo, index…), so the source is told nothing happened and never deletes the originals itself
            e.Effects = DragDropEffects.None;
            if (effect == DragDropEffects.None || sources == null) return;
            var handler = FilesDropped;
            if (handler != null) handler(sources, destination, effect);
        }

        /// <summary>Windows' default: move within a volume, copy across volumes; Ctrl forces copy, Shift forces move.</summary>
        static DragDropEffects DropEffect(DragEventArgs e, string destination, string[] sources)
        {
            if (sources == null || sources.Length == 0 || string.IsNullOrEmpty(destination)) return DragDropEffects.None;
            if (sources.Any(s => Directory.Exists(s) && FileOps.IsSameOrInside(destination, s))) return DragDropEffects.None; // a folder into itself

            var effect = (e.KeyStates & DragDropKeyStates.ControlKey) != 0 ? DragDropEffects.Copy
                : (e.KeyStates & DragDropKeyStates.ShiftKey) != 0 ? DragDropEffects.Move
                : string.Equals(Path.GetPathRoot(sources[0]), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase) ? DragDropEffects.Move : DragDropEffects.Copy;
            if ((e.AllowedEffects & effect) == 0)
                effect = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : (e.AllowedEffects & DragDropEffects.Move) != 0 ? DragDropEffects.Move : DragDropEffects.None;
            if (effect == DragDropEffects.Move && sources.All(s => FileOps.SamePath(Path.GetDirectoryName(s.TrimEnd('\\', '/')) ?? "", destination))) return DragDropEffects.None;
            return effect;
        }
    }
}
