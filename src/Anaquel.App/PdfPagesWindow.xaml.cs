using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Anaquel.Search;
using Windows.Storage.Streams;
using WPdf = Windows.Data.Pdf;

namespace Anaquel
{
    /// <summary>One page of the PDF in the thumbnails grid.</summary>
    internal sealed class PageThumb : INotifyPropertyChanged
    {
        BitmapSource _image;
        public int Number { get; set; }
        public BitmapSource Image { get { return _image; } set { _image = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Image")); } }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>
    /// «Organizar páginas»: the pages of a PDF as thumbnails; pick some (together or not) and turn them or extract them to a new PDF. Both operations are
    /// lossless (PdfPages): the page's /Rotate entry changes, or the pages are copied as they are, so the scan keeps its quality and its text layer.
    /// </summary>
    internal sealed partial class PdfPagesWindow : Window
    {
        const uint ThumbnailHeight = 280;

        readonly string _path;
        readonly Action<string> _changed;
        readonly ObservableCollection<PageThumb> _pages = new ObservableCollection<PageThumb>();
        readonly CancellationTokenSource _closing = new CancellationTokenSource();
        CancellationTokenSource _rendering;
        WPdf.PdfDocument _document;
        PdfPagesInfo _info;
        string _password;
        bool _busy;

        /// <param name="changed">Called with every file this window writes (the PDF turned in place, a copy, an extract) so the caller can reindex it and refresh its preview.</param>
        public PdfPagesWindow(string path, Action<string> changed)
        {
            InitializeComponent();
            _path = path;
            _changed = changed;
            Title = "Organizar páginas — " + Path.GetFileName(path);
            Thumbs.ItemsSource = _pages;

            RotateLeftButton.Click += async (_, __) => await RotateAsync(-90);
            RotateRightButton.Click += async (_, __) => await RotateAsync(90);
            Rotate180Button.Click += async (_, __) => await RotateAsync(180);
            ExtractButton.Click += async (_, __) => await ExtractAsync();
            MoveLeftButton.Click += (_, __) => MoveSelected(-1);
            MoveRightButton.Click += (_, __) => MoveSelected(1);
            DropButton.Click += (_, __) => DropSelected();
            SaveOrderButton.Click += async (_, __) => await SaveOrderAsync();
            SelectAllButton.Click += (_, __) => Thumbs.SelectAll();
            SelectNoneButton.Click += (_, __) => Thumbs.UnselectAll();
            Thumbs.PreviewMouseLeftButtonDown += OnThumbMouseDown;
            Thumbs.PreviewMouseMove += OnThumbMouseMove;
            Thumbs.PreviewMouseLeftButtonUp += OnThumbMouseUp;
            Thumbs.DragOver += OnThumbDragOver;
            Thumbs.Drop += OnThumbDrop;
            Closing += OnClosing;
            Loaded += async (_, __) => await OpenAsync();
            Closed += (_, __) => { _closing.Cancel(); _rendering?.Cancel(); };
        }

        List<int> SelectedNumbers()
        {
            return Thumbs.SelectedItems.Cast<PageThumb>().Select(p => p.Number).OrderBy(n => n).ToList();
        }

        void SetBusy(bool busy)
        {
            _busy = busy;
            foreach (var button in new[] { RotateLeftButton, RotateRightButton, Rotate180Button, ExtractButton, MoveLeftButton, MoveRightButton, DropButton, SaveOrderButton }) button.IsEnabled = !busy;
            Mouse.OverrideCursor = busy ? Cursors.Wait : null;
        }

        // ---- opening and thumbnails ----

        async Task OpenAsync()
        {
            SetBusy(true);
            try
            {
                StatusText.Text = "Leyendo el PDF…";
                try { _info = await Task.Run(() => PdfPages.Inspect(_path, _password)); }
                catch (PdfPagesException ex) { MessageBox.Show(this, ex.Message, "Organizar páginas"); Close(); return; }

                while (_info.NeedsPassword)
                {
                    _password = AskPassword();
                    if (_password == null) { Close(); return; }
                    try { _info = await Task.Run(() => PdfPages.Inspect(_path, _password)); }
                    catch (PdfPagesException ex) { MessageBox.Show(this, ex.Message, "Organizar páginas"); _password = null; _info = new PdfPagesInfo { NeedsPassword = true }; }
                }

                await LoadDocumentAsync();
                for (var i = 1; i <= _info.PageCount; i++) _pages.Add(new PageThumb { Number = i });
                StatusText.Text = _info.PageCount + " páginas" + (_info.Signed ? " · firmado digitalmente: solo se pueden guardar copias" : "") + (_info.ReadOnly ? " · solo lectura: solo se pueden guardar copias" : "");
                StartRendering(Enumerable.Range(1, _info.PageCount), force: false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                App.Log("PdfPagesWindow.Open " + _path, ex);
                MessageBox.Show(this, "No se pudo abrir el PDF: " + ex.Message, "Organizar páginas");
                Close();
            }
            finally { SetBusy(false); }
        }

        /// <summary>The viewer reads from a copy in memory, so the file itself is never held open: it can be replaced while the thumbnails are on screen.</summary>
        async Task LoadDocumentAsync()
        {
            var bytes = await Task.Run(() => File.ReadAllBytes(_path));
            var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            _document = string.IsNullOrEmpty(_password) ? await WPdf.PdfDocument.LoadFromStreamAsync(stream) : await WPdf.PdfDocument.LoadFromStreamAsync(stream, _password);
        }

        /// <summary>Renders thumbnails one after another, in the order given; a new call replaces the one in progress. With force the pages that already have one are redone (after turning).</summary>
        void StartRendering(IEnumerable<int> order, bool force)
        {
            _rendering?.Cancel();
            var source = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            _rendering = source;
            var document = _document;
            var list = order.ToList();
            var ignored = RenderAsync(document, list, force, source.Token);
        }

        async Task RenderAsync(WPdf.PdfDocument document, List<int> numbers, bool force, CancellationToken ct)
        {
            foreach (var number in numbers)
            {
                if (ct.IsCancellationRequested) return;
                var item = _pages.FirstOrDefault(p => p.Number == number); // the view may be reordered, or have pages left out
                if (item == null) continue;
                if (!force && item.Image != null) continue;
                try
                {
                    using (var page = document.GetPage((uint)(number - 1)))
                    using (var stream = new InMemoryRandomAccessStream())
                    {
                        await page.RenderToStreamAsync(stream, new WPdf.PdfPageRenderOptions { DestinationHeight = ThumbnailHeight });
                        if (ct.IsCancellationRequested) return;
                        stream.Seek(0);
                        var bytes = new byte[(int)stream.Size];
                        using (var reader = new DataReader(stream)) { await reader.LoadAsync((uint)bytes.Length); reader.ReadBytes(bytes); reader.DetachStream(); }
                        var image = new BitmapImage();
                        image.BeginInit();
                        image.CacheOption = BitmapCacheOption.OnLoad;
                        image.StreamSource = new MemoryStream(bytes);
                        image.EndInit();
                        image.Freeze();
                        item.Image = image;
                    }
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    App.Log("PdfPagesWindow.Thumbnail " + number, ex);
                }
            }
        }

        string AskPassword()
        {
            var box = new PasswordBox { Margin = new Thickness(0, 6, 0, 12) };
            var ok = new Button { Content = "Aceptar", IsDefault = true, Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 4, 0) };
            var cancel = new Button { Content = "Cancelar", IsCancel = true, Padding = new Thickness(14, 3, 14, 3) };
            var window = new Window { Title = "PDF protegido", Width = 380, SizeToContent = SizeToContent.Height, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize };
            ok.Click += (_, __) => window.DialogResult = true;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok); buttons.Children.Add(cancel);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = "Este PDF pide una contraseña:" });
            panel.Children.Add(box); panel.Children.Add(buttons);
            window.Content = panel;
            window.Loaded += (_, __) => box.Focus();
            return window.ShowDialog() == true ? box.Password : null;
        }

        // ---- operations ----

        async Task RotateAsync(int degrees)
        {
            var pages = SelectedNumbers();
            if (pages.Count == 0) { StatusText.Text = "Elige primero una o varias páginas."; return; }
            if (_busy) return;

            string copy = null;
            if (_info.Signed || _info.ReadOnly)
            {
                var reason = _info.Signed ? "El PDF está firmado digitalmente: girarlo en su sitio invalidaría la firma." : "El PDF es de solo lectura.";
                if (MessageBox.Show(this, reason + "\n\n¿Guardar una copia con las páginas giradas? El original no se toca.", "Girar páginas", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Guardar la copia girada", Filter = "PDF|*.pdf", FileName = Path.GetFileNameWithoutExtension(_path) + " (girado).pdf",
                    InitialDirectory = Path.GetDirectoryName(_path), OverwritePrompt = true,
                };
                if (dialog.ShowDialog(this) != true) return;
                copy = dialog.FileName;
                try { if (File.Exists(copy)) File.Delete(copy); } catch (IOException ex) { MessageBox.Show(this, ex.Message, "Girar páginas"); return; }
            }

            SetBusy(true);
            try
            {
                StatusText.Text = "Girando " + pages.Count + " página(s)…";
                while (true)
                {
                    try { await Task.Run(() => PdfPages.Rotate(_path, pages, degrees, _password, copy)); break; }
                    catch (PdfPagesException ex) when (ex.Problem == PdfPagesProblem.PasswordRequired || ex.Problem == PdfPagesProblem.WrongPassword)
                    {
                        _password = AskPassword();
                        if (_password == null) { StatusText.Text = "Cancelado."; return; }
                    }
                }

                var side = degrees == 180 ? "180°" : degrees > 0 ? "a la derecha" : "a la izquierda";
                if (copy != null) { StatusText.Text = "Copia guardada: " + Path.GetFileName(copy); _changed(copy); return; }

                StatusText.Text = pages.Count + " página(s) giradas " + side + ".";
                _changed(_path);
                await LoadDocumentAsync();
                // The turned pages are redone first; the rest keep the thumbnail they have
                foreach (var number in pages) { var thumb = _pages.FirstOrDefault(p => p.Number == number); if (thumb != null) thumb.Image = null; }
                StartRendering(pages.Concat(_pages.Select(p => p.Number).Except(pages)), force: false);
            }
            catch (PdfPagesException ex) { StatusText.Text = ex.Message; MessageBox.Show(this, ex.Message, "Girar páginas", MessageBoxButton.OK, MessageBoxImage.Warning); }
            catch (Exception ex)
            {
                App.Log("PdfPagesWindow.Rotate " + _path, ex);
                StatusText.Text = "No se pudo girar: " + ex.Message;
            }
            finally { SetBusy(false); }
        }

        // ---- order: the view can be rearranged (and pages left out) before a new PDF is written with that order ----

        /// <summary>The pages in the order of the view are the order of the PDF to save; the original is untouched until then, and never changed by this.</summary>
        void MoveSelected(int delta)
        {
            if (_busy) return;
            var selected = Thumbs.SelectedItems.Cast<PageThumb>().ToList();
            if (selected.Count == 0) { StatusText.Text = "Elige primero una o varias páginas."; return; }

            // Each selected page swaps with its neighbour; moving the leading ones first keeps a block together
            var ordered = delta < 0 ? selected.OrderBy(p => _pages.IndexOf(p)).ToList() : selected.OrderByDescending(p => _pages.IndexOf(p)).ToList();
            foreach (var page in ordered)
            {
                var index = _pages.IndexOf(page);
                var target = index + delta;
                if (target < 0 || target >= _pages.Count || selected.Contains(_pages[target])) continue;
                _pages.Move(index, target);
            }
            foreach (var page in selected) if (!Thumbs.SelectedItems.Contains(page)) Thumbs.SelectedItems.Add(page);
            if (selected.Count > 0) Thumbs.ScrollIntoView(selected[0]);
            StatusText.Text = "Orden cambiado: guarda con el botón del disquete para crear el PDF.";
        }

        // ---- drag and drop: the dragged pages (the selection, if the pressed page is in it) go before the page they are dropped on ----

        const string DragFormat = "Anaquel.PdfPages";
        Point _dragStart;
        PageThumb _pressed;
        bool _pressedKeptSelection;

        static ListBoxItem ItemAt(ListBox box, Point point)
        {
            var element = box.InputHitTest(point) as DependencyObject;
            while (element != null && !(element is ListBoxItem))
                element = element is System.Windows.Media.Visual || element is System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            return element as ListBoxItem;
        }

        void OnThumbMouseDown(object sender, MouseButtonEventArgs e)
        {
            _dragStart = e.GetPosition(Thumbs);
            var item = ItemAt(Thumbs, _dragStart);
            _pressed = item == null ? null : item.DataContext as PageThumb;
            _pressedKeptSelection = false;

            // Pressing a page that is already in a multiple selection must not collapse the selection: it may be the start of a drag
            var modifiers = Keyboard.Modifiers;
            if (_pressed != null && Thumbs.SelectedItems.Count > 1 && Thumbs.SelectedItems.Contains(_pressed) && (modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0)
            {
                _pressedKeptSelection = true;
                e.Handled = true;
            }
        }

        void OnThumbMouseUp(object sender, MouseButtonEventArgs e)
        {
            // A plain click (no drag) on one of several selected pages picks only that page, as usual
            if (_pressedKeptSelection && _pressed != null)
            {
                Thumbs.SelectedItems.Clear();
                Thumbs.SelectedItems.Add(_pressed);
            }
            _pressed = null;
            _pressedKeptSelection = false;
        }

        void OnThumbMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _pressed == null || _busy) return;
            var position = e.GetPosition(Thumbs);
            if (Math.Abs(position.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(position.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            if (!Thumbs.SelectedItems.Contains(_pressed)) { Thumbs.SelectedItems.Clear(); Thumbs.SelectedItems.Add(_pressed); }
            var dragged = Thumbs.SelectedItems.Cast<PageThumb>().OrderBy(p => _pages.IndexOf(p)).ToList();
            _pressed = null;
            _pressedKeptSelection = false;
            DragDrop.DoDragDrop(Thumbs, new DataObject(DragFormat, dragged), DragDropEffects.Move);
        }

        void OnThumbDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;

            // Near the top or bottom edge the grid scrolls by itself, so far-away positions can be reached
            var y = e.GetPosition(Thumbs).Y;
            var scroller = FindScroller(Thumbs);
            if (scroller == null) return;
            if (y < 40) scroller.ScrollToVerticalOffset(scroller.VerticalOffset - 30);
            else if (y > Thumbs.ActualHeight - 40) scroller.ScrollToVerticalOffset(scroller.VerticalOffset + 30);
        }

        static ScrollViewer FindScroller(DependencyObject root)
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                var found = child as ScrollViewer ?? FindScroller(child);
                if (found != null) return found;
            }
            return null;
        }

        void OnThumbDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            var dragged = e.Data.GetData(DragFormat) as List<PageThumb>;
            if (dragged == null || dragged.Count == 0 || _busy) return;

            // Drop on the left half of a page = before it, on the right half = after it; below the last page = at the end
            var point = e.GetPosition(Thumbs);
            var item = ItemAt(Thumbs, point);
            int target;
            if (item == null) target = _pages.Count;
            else
            {
                var over = item.DataContext as PageThumb;
                target = _pages.IndexOf(over);
                if (e.GetPosition(item).X > item.ActualWidth / 2) target++;
            }

            // Removing the dragged pages first shifts the target by the number of them that sat before it
            target -= dragged.Count(p => _pages.IndexOf(p) < target);
            foreach (var page in dragged) _pages.Remove(page);
            target = Math.Max(0, Math.Min(target, _pages.Count));
            foreach (var page in dragged) _pages.Insert(target++, page);

            Thumbs.SelectedItems.Clear();
            foreach (var page in dragged) Thumbs.SelectedItems.Add(page);
            StatusText.Text = "Orden cambiado: guarda con el botón del disquete para crear el PDF.";
        }

        void DropSelected()
        {
            if (_busy) return;
            var selected = Thumbs.SelectedItems.Cast<PageThumb>().ToList();
            if (selected.Count == 0) { StatusText.Text = "Elige primero una o varias páginas."; return; }
            if (selected.Count >= _pages.Count) { StatusText.Text = "No se pueden dejar fuera todas las páginas."; return; }
            foreach (var page in selected) _pages.Remove(page);
            StatusText.Text = selected.Count + " página(s) fuera del resultado; quedan " + _pages.Count + ". El original no cambia.";
        }

        List<int> _savedOrder;
        bool _closeConfirmed;

        /// <summary>The view's order or its left-out pages differ from the original (or from the last saved PDF) and nothing has been written yet.</summary>
        bool OrderDirty => _info != null && !_pages.Select(p => p.Number).SequenceEqual(_savedOrder ?? Enumerable.Range(1, _info.PageCount).ToList());

        async void OnClosing(object sender, CancelEventArgs e)
        {
            if (_closeConfirmed || !OrderDirty) return;
            e.Cancel = true; // decided asynchronously below; Close is issued again once the answer is known
            var answer = MessageBox.Show(this, "Has cambiado el orden (o quitado páginas) y no lo has guardado.\n\n¿Guardar el PDF reordenado antes de cerrar?", "Organizar páginas",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.Yes && !await SaveOrderAsync()) return;
            _closeConfirmed = true;
            await System.Windows.Threading.Dispatcher.Yield(); // Close() cannot be called while this very Closing event is still being handled
            Close();
        }

        async Task<bool> SaveOrderAsync()
        {
            if (_busy) return false;
            var order = _pages.Select(p => p.Number).ToList();
            if (order.SequenceEqual(Enumerable.Range(1, order.Count)) && order.Count == _info.PageCount) { StatusText.Text = "El orden es el del original: no hay nada que guardar."; return false; }

            SetBusy(true);
            try
            {
                Directory.CreateDirectory(Config.InboxPath);
                var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, Anaquel.Search.FileNames.Sanitize(Path.GetFileNameWithoutExtension(_path)) + " (reordenado).pdf"), false);
                StatusText.Text = "Guardando " + order.Count + " página(s) en el nuevo orden…";
                while (true)
                {
                    try { await Task.Run(() => PdfPages.Arrange(_path, order, target, _password)); break; }
                    catch (PdfPagesException ex) when (ex.Problem == PdfPagesProblem.PasswordRequired || ex.Problem == PdfPagesProblem.WrongPassword)
                    {
                        _password = AskPassword();
                        if (_password == null) { StatusText.Text = "Cancelado."; return false; }
                    }
                }
                StatusText.Text = "PDF reordenado en el Inbox: " + Path.GetFileName(target);
                DocRelations.Add(target, _path, "reordenado");
                _savedOrder = order;
                _changed(target);
                return true;
            }
            catch (PdfPagesException ex) { StatusText.Text = ex.Message; MessageBox.Show(this, ex.Message, "Reordenar páginas", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            catch (Exception ex)
            {
                App.Log("PdfPagesWindow.SaveOrder " + _path, ex);
                StatusText.Text = "No se pudo guardar: " + ex.Message;
                return false;
            }
            finally { SetBusy(false); }
        }

        async Task ExtractAsync()
        {
            var pages = SelectedNumbers();
            if (pages.Count == 0) { StatusText.Text = "Elige primero una o varias páginas."; return; }
            if (_busy) return;

            SetBusy(true);
            try
            {
                Directory.CreateDirectory(Config.InboxPath);
                var stem = Anaquel.Search.FileNames.Sanitize(Path.GetFileNameWithoutExtension(_path)) + " (p. " + PdfPages.DescribePages(pages) + ")";
                var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, stem + ".pdf"), false);
                StatusText.Text = "Extrayendo " + pages.Count + " página(s)…";
                while (true)
                {
                    try { await Task.Run(() => PdfPages.Extract(_path, pages, target, _password)); break; }
                    catch (PdfPagesException ex) when (ex.Problem == PdfPagesProblem.PasswordRequired || ex.Problem == PdfPagesProblem.WrongPassword)
                    {
                        _password = AskPassword();
                        if (_password == null) { StatusText.Text = "Cancelado."; return; }
                    }
                }
                StatusText.Text = pages.Count + " página(s) extraídas al Inbox: " + Path.GetFileName(target);
                _changed(target);
            }
            catch (PdfPagesException ex) { StatusText.Text = ex.Message; MessageBox.Show(this, ex.Message, "Extraer páginas", MessageBoxButton.OK, MessageBoxImage.Warning); }
            catch (Exception ex)
            {
                App.Log("PdfPagesWindow.Extract " + _path, ex);
                StatusText.Text = "No se pudo extraer: " + ex.Message;
            }
            finally { SetBusy(false); }
        }
    }
}
