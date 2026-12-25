using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MaterialDesignThemes.Wpf;

namespace Anaquel
{
    /// <summary>What the middle column does with the files it shows: open, copy, cut, paste, delete, rename, and its context menus.</summary>
    public partial class MainWindow
    {
        FileListView _list { get { return ListHost; } }

        // ---- the list reports what the user asked for ----

        void InitFileList()
        {
            ListHost.NavigationComplete += path =>
            {
                _current = _navTarget = path;
                Status.Text = _current;
                WatchCurrentFolder(_current);
                UpdateFavoriteButton();
                SyncTreeToCurrent();
            };
            ListHost.SelectionChanged += (_, __) => UpdatePreview();
            ListHost.ItemInvoked += entry => OpenEntry(entry);
            ListHost.CommandRequested += OnListCommand;
            ListHost.FilesDropped += (sources, destination, effect) => { var task = Transfer(sources.ToList(), destination, effect == DragDropEffects.Copy); };
            ListHost.ViewChanged += (_, __) => CaptureView();
            BuildListMenus();
            Tree.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Delete || Keyboard.Modifiers != ModifierKeys.None) return;
                var node = Tree.SelectedItem as FolderNode;
                if (!CanDeleteTreeNode(node)) return;
                e.Handled = true;
                DeleteTreeNode(node);
            };
            ApplyView();
        }

        void CaptureView()
        {
            var mode = _list.Mode == FileViewMode.Icons ? "icons" : "list";
            var sort = _list.SortKey.ToString().ToLowerInvariant() + (_list.SortDescending ? ":desc" : ":asc");
            var widths = _list.ColumnWidthsText;
            if (mode == _config.ViewMode && sort == _config.Sort && widths == _config.ListColumnWidths) return;
            _config.ViewMode = mode;
            _config.Sort = sort;
            _config.ListColumnWidths = widths;
            SaveConfigQuietly();
        }

        /// <summary>The view mode, sort order and column widths the user left last time (values from the old Explorer view are ignored).</summary>
        void ApplyView()
        {
            _list.SetColumnWidths(_config.ListColumnWidths);
            _list.SetMode(_config.ViewMode == "icons" ? FileViewMode.Icons : FileViewMode.List);
            var parts = (_config.Sort ?? "").Split(':');
            FileSortKey key;
            if (parts.Length == 2 && Enum.TryParse(parts[0], true, out key) && Enum.IsDefined(typeof(FileSortKey), key)) _list.SetSort(key, parts[1] == "desc");
        }

        void OnListCommand(string command)
        {
            switch (command)
            {
                case "open": foreach (var entry in _list.SelectedEntries.Take(1)) OpenEntry(entry); break;
                case "copy": PutOnClipboard(move: false); break;
                case "cut": PutOnClipboard(move: true); break;
                case "paste": PasteFromClipboard(); break;
                case "delete": var deleting = DeleteSelectedAsync(); break;
                case "rename": RenameSelected(); break;
                case "refresh": var refreshing = _list.RefreshAsync(); break;
                case "up": Up.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); break;
            }
        }

        /// <summary>A file opens with the program Windows has for it; a folder opens in the Explorer.</summary>
        void OpenEntry(FileEntry entry)
        {
            try
            {
                if (entry.IsFolder) GoTo(entry.FullPath); // enter it here (the tree follows); «Mostrar en el Explorador» is the way out
                else Process.Start(new ProcessStartInfo(entry.FullPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                App.Log("OpenEntry " + entry.FullPath, ex);
                Status.Text = "No se pudo abrir «" + entry.Name + "»: " + ex.Message;
            }
        }

        void ShowInExplorer(FileEntry entry)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + entry.FullPath + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { App.Log("ShowInExplorer " + entry.FullPath, ex); }
        }

        // ---- clipboard (the same format as the Explorer: files + «Preferred DropEffect»), so it works with the Explorer too ----

        void PutOnClipboard(bool move)
        {
            var paths = _list.SelectedPaths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
            if (paths.Count == 0) { Status.Text = "Selecciona primero uno o más elementos."; return; }
            try
            {
                var files = new StringCollection();
                files.AddRange(paths.ToArray());
                var data = new DataObject();
                data.SetFileDropList(files);
                data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(move ? 2 : 1)));
                Clipboard.SetDataObject(data, true);
                Status.Text = (move ? "Cortado: " : "Copiado: ") + (paths.Count == 1 ? "«" + Path.GetFileName(paths[0]) + "»" : paths.Count + " elementos") + " (Ctrl+V para pegar)";
            }
            catch (Exception ex) { App.Log("PutOnClipboard", ex); Status.Text = "No se pudo usar el portapapeles: " + ex.Message; }
        }

        void PasteFromClipboard()
        {
            if (string.IsNullOrEmpty(_current) || !Directory.Exists(_current)) return;
            try
            {
                if (!Clipboard.ContainsFileDropList()) { Status.Text = "No hay ficheros en el portapapeles."; return; }
                var sources = Clipboard.GetFileDropList().Cast<string>().Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
                if (sources.Count == 0) return;

                var move = false;
                var data = Clipboard.GetDataObject();
                var stream = data == null ? null : data.GetData("Preferred DropEffect") as MemoryStream;
                if (stream != null && stream.Length >= 4) move = (BitConverter.ToInt32(stream.ToArray(), 0) & 2) != 0;
                if (sources.Any(s => Directory.Exists(s) && FileOps.IsSameOrInside(_current, s))) { Status.Text = "No se puede pegar una carpeta dentro de sí misma."; return; }
                if (move && sources.All(s => FileOps.SamePath(Path.GetDirectoryName(s.TrimEnd('\\', '/')) ?? "", _current))) { Status.Text = "Ya están en esta carpeta."; return; }

                var transfer = PasteAsync(sources, move);
            }
            catch (Exception ex) { App.Log("PasteFromClipboard", ex); Status.Text = "No se pudo pegar: " + ex.Message; }
        }

        async Task PasteAsync(List<string> sources, bool move)
        {
            var done = await Transfer(sources, _current, copy: !move);
            if (move && done > 0) { try { Clipboard.Clear(); } catch (Exception) { } } // a cut can be pasted once, as in the Explorer
            await _list.RefreshAsync();
        }

        // ---- delete and rename ----

        async Task DeleteSelectedAsync()
        {
            var paths = _list.SelectedPaths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
            await DeletePathsAsync(paths, Math.Max(0, _list.FocusedIndex - (paths.Count - 1)));
        }

        /// <summary>Asks, then sends the files and folders (with everything inside) to the Recycle Bin. <paramref name="selectIndex"/> &lt; 0 = nothing to select afterwards.</summary>
        async Task DeletePathsAsync(List<string> paths, int selectIndex)
        {
            if (paths.Count == 0) return;
            var folders = paths.Count(Directory.Exists);
            string what;
            if (paths.Count == 1) what = (folders == 1 ? "la carpeta «" : "«") + Path.GetFileName(paths[0].TrimEnd('\\', '/')) + "»" + (folders == 1 ? " y todo su contenido" : "");
            else what = paths.Count + " elementos" + (folders > 0 ? " (las carpetas, con todo su contenido)" : "");
            if (MessageBox.Show(this, "¿Enviar " + what + " a la Papelera de reciclaje?", "Eliminar", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            var index = selectIndex;
            var removed = new List<KeyValuePair<string, string>>();
            var errors = new List<string>();
            await Task.Run(() =>
            {
                foreach (var path in paths)
                {
                    try
                    {
                        if (Directory.Exists(path))
                            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                        else
                            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                        removed.Add(new KeyValuePair<string, string>(path, path));
                        App.Info("A la Papelera: " + path);
                    }
                    catch (Exception ex) { errors.Add(Path.GetFileName(path) + ": " + ex.Message); App.Log("Delete " + path, ex); }
                }
            });

            Status.Text = removed.Count + " elemento(s) enviados a la Papelera" + (errors.Count > 0 ? " — " + errors.Count + " con error: " + errors[0] : ".");
            if (!string.IsNullOrEmpty(_current) && !Directory.Exists(_current))
            {
                // The folder being shown went to the Bin with its parent: show the nearest one that is left
                var up = _current;
                while (!string.IsNullOrEmpty(up) && !Directory.Exists(up)) up = Path.GetDirectoryName(up.TrimEnd('\\', '/'));
                if (!string.IsNullOrEmpty(up)) { RefreshTreeFolders(up); GoTo(up); }
            }
            RefreshTreeFolders(_current);
            await _list.RefreshAsync();
            if (index >= 0) _list.SelectIndex(index); // the item after the deleted ones, so the next one can be dealt with at once
            if (removed.Count > 0) _ = IndexAfterTransferAsync(removed, true);
        }

        /// <summary>A real folder of the tree (not a base, the Inbox, a feed, a saved search or a branch heading) can be deleted from the tree itself.</summary>
        bool CanDeleteTreeNode(FolderNode node) =>
            node != null && !node.IsFavoritesRoot && !node.IsSavedRoot && !node.IsFeedRoot && node.Feed == null && node.Saved == null
            && !IsRootNode(node) && Directory.Exists(node.FullPath) && !FileOps.SamePath(node.FullPath, Config.InboxPath);

        void DeleteTreeNode(FolderNode node)
        {
            if (!CanDeleteTreeNode(node)) { Status.Text = "Esta carpeta no se puede eliminar desde aquí."; return; }
            var deleting = DeletePathsAsync(new List<string> { node.FullPath }, -1);
        }

        void RenameSelected()
        {
            var entries = _list.SelectedEntries;
            if (entries.Count != 1) { Status.Text = "Selecciona un solo elemento para cambiarle el nombre."; return; }
            var entry = entries[0];
            var name = PromptWindow.Ask(this, "Cambiar nombre", "Nuevo nombre:", entry.Name,
                entry.IsFolder ? -1 : Path.GetFileNameWithoutExtension(entry.Name).Length); // the extension stays out of the selection
            if (name == null) return;
            RenameEntry(entry, name);
        }

        /// <summary>
        /// Ctrl+Alt+I with text selected in the preview ("set name as" of DEVONthink): the file selected in the list takes that text as its name,
        /// keeping its extension. With several files selected (or none) nothing is renamed.
        /// </summary>
        void SetNameFromSelection(string selectedText)
        {
            if (!IsActive || ResultsPanel.Visibility == Visibility.Visible || FeedPanel.Visibility == Visibility.Visible || InDevonthink) return;
            var entries = _list.SelectedEntries;
            if (entries.Count != 1) return;
            var entry = entries[0];

            // A name is one line: line breaks and runs of blanks (pdf.js breaks a sentence at every line end) become one space
            var text = System.Text.RegularExpressions.Regex.Replace(selectedText ?? "", @"\s+", " ");
            foreach (var bad in Path.GetInvalidFileNameChars()) text = text.Replace(bad, ' ');
            text = System.Text.RegularExpressions.Regex.Replace(text, @" {2,}", " ").Trim().TrimEnd('.', ' ');
            if (text.Length == 0) return;
            if (text.Length > 150) text = text.Substring(0, 150).TrimEnd('.', ' ');

            var extension = entry.IsFolder ? "" : Path.GetExtension(entry.Name);
            if (extension.Length > 0 && text.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) text = text.Substring(0, text.Length - extension.Length);
            RenameEntry(entry, text + extension);
        }

        void RenameEntry(FileEntry entry, string name)
        {
            name = name.Trim();
            if (name.Length == 0 || name == entry.Name) return;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { Status.Text = "El nombre tiene caracteres no permitidos."; return; }

            var target = Path.Combine(Path.GetDirectoryName(entry.FullPath), name);
            if (File.Exists(target) || Directory.Exists(target)) { Status.Text = "Ya existe «" + name + "» en esta carpeta."; return; }
            try
            {
                if (entry.IsFolder) Directory.Move(entry.FullPath, target); else File.Move(entry.FullPath, target);
                App.Info("Renombrar: " + entry.FullPath + " → " + target);
            }
            catch (Exception ex) { App.Log("Rename " + entry.FullPath, ex); Status.Text = "No se pudo cambiar el nombre: " + ex.Message; return; }

            Status.Text = "«" + entry.Name + "» ahora se llama «" + name + "».";
            RefreshTreeFolders(_current);
            var done = _list.RefreshAsync().ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() => _list.SelectPath(target))));
            _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(entry.FullPath, target) }, true);
        }

        // ---- context menus: the toolbar actions plus the usual ones ----

        ContextMenu _itemMenu, _backgroundMenu;
        MenuItem _ocrLanguageItem, _mergeItem, _linkItem, _relatedItem, _calibreItem, _epubItem, _pdfNotesItem, _renameItem, _cutItem, _copyItem, _deleteItem;

        MenuItem Entry(string header, Action action, PackIconKind icon, string gesture = null)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture, Icon = new PackIcon { Kind = icon, Width = 16, Height = 16 } };
            item.Click += (_, __) => action();
            return item;
        }

        /// <summary>A menu entry that does what a toolbar button does, and is available exactly when that button is.</summary>
        MenuItem Linked(string header, ButtonBase button, PackIconKind icon, List<KeyValuePair<MenuItem, ButtonBase>> links)
        {
            var item = Entry(header, () => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)), icon);
            links.Add(new KeyValuePair<MenuItem, ButtonBase>(item, button));
            return item;
        }

        /// <summary>«Nuevo ▸ Texto, Markdown»: the two formats the app can edit.</summary>
        MenuItem NewMenu()
        {
            var menu = new MenuItem { Header = "Nuevo", Icon = new PackIcon { Kind = PackIconKind.FilePlusOutline, Width = 16, Height = 16 } };
            menu.Items.Add(Entry("Carpeta", CreateFolder, PackIconKind.FolderPlusOutline));
            menu.Items.Add(Entry("Documento de texto (.txt)", () => CreateDocument(".txt", "Nuevo documento de texto"), PackIconKind.FileDocumentOutline));
            menu.Items.Add(Entry("Documento Markdown (.md)", () => CreateDocument(".md", "Nuevo documento Markdown"), PackIconKind.LanguageMarkdownOutline));
            return menu;
        }

        /// <summary>«Nuevo ▸ Carpeta»: asks for the name (nothing is created if it is cancelled) and creates the folder in the one shown.</summary>
        async void CreateFolder()
        {
            if (string.IsNullOrEmpty(_current) || !Directory.Exists(_current)) { Status.Text = "Abre primero una carpeta."; return; }
            var name = PromptWindow.Ask(this, "Nueva carpeta", "Nombre de la carpeta:", "Nueva carpeta");
            if (name == null) return;
            name = name.Trim().TrimEnd('.', ' ');
            if (name.Length == 0) return;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { Status.Text = "El nombre tiene caracteres no permitidos."; return; }

            var path = Path.Combine(_current, name);
            if (File.Exists(path) || Directory.Exists(path)) { Status.Text = "Ya existe «" + name + "» en esta carpeta."; return; }
            try
            {
                Directory.CreateDirectory(path);
                App.Info("Carpeta nueva: " + path);
            }
            catch (Exception ex) { App.Log("CreateFolder", ex); Status.Text = "No se pudo crear la carpeta: " + ex.Message; return; }

            Status.Text = "Carpeta «" + name + "» creada.";
            RefreshTreeFolders(_current);
            await _list.RefreshAsync();
            _list.SelectPath(path);
        }

        /// <summary>Creates an empty document in the folder shown (UTF-8, no byte order mark), selects it and asks for its name, as the Explorer does.</summary>
        async void CreateDocument(string extension, string suggestedName)
        {
            if (string.IsNullOrEmpty(_current) || !Directory.Exists(_current)) { Status.Text = "Abre primero una carpeta."; return; }
            string path;
            try
            {
                path = FileOps.UniquePath(Path.Combine(_current, suggestedName + extension), false);
                File.WriteAllText(path, "", new System.Text.UTF8Encoding(false));
                App.Info("Documento nuevo: " + path);
            }
            catch (Exception ex) { App.Log("CreateDocument", ex); Status.Text = "No se pudo crear el documento: " + ex.Message; return; }

            await _list.RefreshAsync();
            _list.SelectPath(path);
            _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(path, path) }, false);
            RenameSelected(); // asks for the real name; cancelling keeps the suggested one
        }

        void BuildListMenus()
        {
            var links = new List<KeyValuePair<MenuItem, ButtonBase>>();
            Action<string> run = command => OnListCommand(command);

            _cutItem = Entry("Cortar", () => run("cut"), PackIconKind.ContentCut, "Ctrl+X");
            _copyItem = Entry("Copiar", () => run("copy"), PackIconKind.ContentCopy, "Ctrl+C");
            var paste = Entry("Pegar", () => run("paste"), PackIconKind.ContentPaste, "Ctrl+V");
            _renameItem = Entry("Cambiar nombre", () => run("rename"), PackIconKind.RenameBox, "F2");
            _deleteItem = Entry("Eliminar (a la Papelera)", () => run("delete"), PackIconKind.DeleteOutline, "Supr");

            var itemMenu = new ContextMenu();
            itemMenu.Items.Add(NewMenu());
            itemMenu.Items.Add(new Separator());
            itemMenu.Items.Add(Entry("Abrir", () => run("open"), PackIconKind.OpenInApp, "Intro"));
            itemMenu.Items.Add(Entry("Mostrar en el Explorador", () => { var entry = _list.SelectedEntries.FirstOrDefault(); if (entry != null) ShowInExplorer(entry); }, PackIconKind.FolderSearchOutline));
            itemMenu.Items.Add(new Separator());
            itemMenu.Items.Add(_cutItem); itemMenu.Items.Add(_copyItem); itemMenu.Items.Add(paste);
            itemMenu.Items.Add(new Separator());
            itemMenu.Items.Add(_renameItem); itemMenu.Items.Add(_deleteItem);
            itemMenu.Items.Add(new Separator());
            itemMenu.Items.Add(Linked("Mover a…", MoveButton, PackIconKind.FolderMove, links));
            itemMenu.Items.Add(Linked("Copiar a…", CopyButton, PackIconKind.FolderMultipleOutline, links));
            itemMenu.Items.Add(new Separator());
            itemMenu.Items.Add(Linked("Resumir con IA", DocSummaryButton, PackIconKind.TextBoxCheckOutline, links));
            itemMenu.Items.Add(Linked("Crear PDF", DocPdfButton, PackIconKind.FilePdfBox, links));
            itemMenu.Items.Add(Linked("OCR (reconocer el texto)", OcrButton, PackIconKind.TextRecognition, links));
            itemMenu.Items.Add(Linked("OCR a PDF", OcrPdfButton, PackIconKind.FileSearchOutline, links));
            _ocrLanguageItem = new MenuItem { Header = "OCR en un idioma concreto", Icon = new PackIcon { Kind = PackIconKind.Translate, Width = 16, Height = 16 } };
            _ocrLanguageItem.Items.Add(new MenuItem { Header = "…", IsEnabled = false }); // gives the submenu something to open; the real entries are made when it opens
            // SubmenuOpened bubbles up from the language entries inside it: rebuilding then would destroy the submenu that is opening
            _ocrLanguageItem.SubmenuOpened += (_, e) => { if (ReferenceEquals(e.OriginalSource, _ocrLanguageItem)) FillOcrLanguageMenu(); };
            itemMenu.Items.Add(_ocrLanguageItem);
            itemMenu.Items.Add(Linked("Traducir a mismo formato", TranslateDocButton, PackIconKind.Translate, links));
            itemMenu.Items.Add(Linked("Girar o extraer páginas del PDF…", PdfPagesButton, PackIconKind.FileRotateRightOutline, links));
            _mergeItem = Entry("Unir los PDF seleccionados…", () => { var task = MergeSelectedPdfsAsync(); }, PackIconKind.CallMerge);
            itemMenu.Items.Add(_mergeItem);
            _pdfNotesItem = new MenuItem { Header = "Anotaciones del PDF", Icon = new PackIcon { Kind = PackIconKind.CommentTextMultipleOutline, Width = 16, Height = 16 } };
            _pdfNotesItem.Items.Add(Entry("Extraer las anotaciones a Markdown", () => { var task = ExtractPdfNotesToMarkdownAsync(); }, PackIconKind.LanguageMarkdownOutline));
            _pdfNotesItem.Items.Add(Entry("Extraer las páginas con anotaciones a un PDF", () => { var task = ExtractAnnotatedPagesAsync(); }, PackIconKind.FilePdfBox));
            itemMenu.Items.Add(_pdfNotesItem);
            _calibreItem = Entry("Abrir con el lector de Calibre", OpenWithCalibre, PackIconKind.BookOpenPageVariantOutline);
            itemMenu.Items.Add(_calibreItem);
            _epubItem = Entry("Convertir a ePub (Calibre)", () => { var task = ConvertToEpubAsync(); }, PackIconKind.BookOpenPageVariantOutline);
            itemMenu.Items.Add(_epubItem);
            _relatedItem = new MenuItem { Header = "Documentos relacionados", Icon = new PackIcon { Kind = PackIconKind.LinkVariant, Width = 16, Height = 16 } };
            itemMenu.Items.Add(_relatedItem);
            _linkItem = new MenuItem { Header = "Copiar enlace al documento", Icon = new PackIcon { Kind = PackIconKind.LinkPlus, Width = 16, Height = 16 } };
            _linkItem.Items.Add(Entry("Enlace (anaquel://…)", () => CopyDocumentLink(false), PackIconKind.Link));
            _linkItem.Items.Add(Entry("Enlace en Markdown, para pegar en una nota", () => CopyDocumentLink(true), PackIconKind.LanguageMarkdownOutline));
            itemMenu.Items.Add(_linkItem);
            itemMenu.Items.Add(new Separator());
            itemMenu.Items.Add(Linked("Deshacer lo último", UndoButton, PackIconKind.Undo, links));

            var backgroundMenu = new ContextMenu();
            backgroundMenu.Items.Add(NewMenu());
            backgroundMenu.Items.Add(new Separator());
            backgroundMenu.Items.Add(Entry("Pegar", () => run("paste"), PackIconKind.ContentPaste, "Ctrl+V"));
            backgroundMenu.Items.Add(Entry("Actualizar", () => run("refresh"), PackIconKind.Refresh, "F5"));
            backgroundMenu.Items.Add(new Separator());
            backgroundMenu.Items.Add(Linked("Subir a la carpeta superior", Up, PackIconKind.ArrowUp, links));
            backgroundMenu.Items.Add(Linked("Ir a una carpeta…", GoButton, PackIconKind.ArrowRightCircleOutline, links));
            backgroundMenu.Items.Add(Linked("Añadir esta carpeta a favoritos", FavoriteButton, PackIconKind.StarOutline, links));
            backgroundMenu.Items.Add(Linked("Deshacer lo último", UndoButton, PackIconKind.Undo, links));
            backgroundMenu.Items.Add(new Separator());
            backgroundMenu.Items.Add(Entry("Abrir la carpeta en el Explorador", () => { if (Directory.Exists(_current)) Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _current + "\"") { UseShellExecute = true }); }, PackIconKind.FolderSearchOutline));

            // Enabled state follows the toolbar buttons, and the entries that need an item or a folder follow the selection
            Action refresh = () =>
            {
                foreach (var link in links) link.Key.IsEnabled = link.Value.IsEnabled;
                var entries = _list.SelectedEntries;
                _renameItem.IsEnabled = entries.Count == 1;
                _ocrLanguageItem.IsEnabled = OcrButton.IsEnabled;
                _pdfNotesItem.IsEnabled = entries.Any(e => !e.IsFolder && OcrService.IsPdf(e.FullPath));
                _mergeItem.Visibility = entries.Count(e => !e.IsFolder && OcrService.IsPdf(e.FullPath)) >= 2 ? Visibility.Visible : Visibility.Collapsed;
                // Only for books; without Calibre it stays visible but off, with the reason in its tooltip
                _calibreItem.Visibility = SelectionHasBooks() ? Visibility.Visible : Visibility.Collapsed;
                var calibre = FindCalibreViewer();
                _calibreItem.IsEnabled = calibre != null;
                _calibreItem.ToolTip = calibre != null ? "Abre el libro en ebook-viewer.exe de Calibre" : "Calibre no está instalado (calibre-ebook.com)";
                // «Convertir a ePub»: for anything Calibre reads; without Calibre it stays visible but off
                _epubItem.Visibility = SelectionHasConvertible() ? Visibility.Visible : Visibility.Collapsed;
                var converter = FindCalibreConverter();
                _epubItem.IsEnabled = converter != null;
                _epubItem.ToolTip = converter != null ? "Convierte a ePub con Calibre; con varios del mismo tipo pregunta si quieres uno solo o uno por fichero" : "Calibre no está instalado (calibre-ebook.com)";
                FillRelatedMenu(entries);
            };
            itemMenu.Opened += (_, __) => refresh();
            backgroundMenu.Opened += (_, __) => refresh();
            _itemMenu = itemMenu; _backgroundMenu = backgroundMenu;
            ListHost.ItemMenu = itemMenu;
            ListHost.BackgroundMenu = backgroundMenu;
        }
    }
}
