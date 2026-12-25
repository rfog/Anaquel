using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Anaquel.Feeds;
using Microsoft.Web.WebView2.Core;

namespace Anaquel
{
    /// <summary>
    /// ePub books: the preview shows them with their own format (<see cref="EpubPage"/>: chapters in order, style sheets, images, fonts), and the context
    /// menu opens them in the reader of Calibre (ebook-viewer.exe), which does what a preview cannot: pages, search, bookmarks, font size, dictionary.
    /// </summary>
    public partial class MainWindow
    {
        static readonly string[] CalibreFormats = { ".epub", ".mobi", ".azw", ".azw3", ".kepub", ".fb2" };

        string _epubHost; // the virtual host name mapped to the book on screen

        /// <summary>The address is the book on screen (its virtual host), which the app itself navigates to: it is not a link to send to the browser.</summary>
        bool IsBookHost(string uri) => _epubHost != null && uri.StartsWith("https://" + _epubHost + "/", StringComparison.OrdinalIgnoreCase);

        static bool IsEpub(string file) => string.Equals(Path.GetExtension(file), ".epub", StringComparison.OrdinalIgnoreCase);

        async void ShowEpubPreview(string file)
        {
            var token = _previewToken = Guid.NewGuid().ToString();
            Preview.CoreWebView2.NavigateToString(Message("Preparando el libro…"));
            try
            {
                var cache = Path.Combine(Config.Dir, "temp");
                Directory.CreateDirectory(cache);
                var book = await Task.Run(() => EpubPage.Prepare(file, cache));
                if (token != _previewToken || file != _lastPreview) return;

                if (_epubHost != book.Host)
                {
                    if (_epubHost != null) Preview.CoreWebView2.ClearVirtualHostNameToFolderMapping(_epubHost);
                    Preview.CoreWebView2.SetVirtualHostNameToFolderMapping(book.Host, book.Folder, CoreWebView2HostResourceAccessKind.Allow);
                    _epubHost = book.Host;
                }
                Preview.CoreWebView2.Navigate("https://" + book.Host + "/" + EpubPage.PageName);
            }
            catch (Exception ex)
            {
                App.Log("ShowEpubPreview " + file, ex);
                // Not a book the page builder understands: the text the index holds is still better than nothing
                if (token == _previewToken && _index.Extractors.TryGet(".epub", out var extractor)) ShowTextPreview(file, extractor);
                else if (token == _previewToken) Preview.CoreWebView2.NavigateToString(Message("No se pudo leer el libro: " + ex.Message));
            }
        }

        /// <summary>Calibre's reader: Program Files (64 and 32 bit), the user's programs, or what its uninstaller registered. Null when Calibre is not installed.</summary>
        static string FindCalibreViewer()
        {
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Calibre2", "ebook-viewer.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Calibre2", "ebook-viewer.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Calibre2", "ebook-viewer.exe"),
            };
            var found = candidates.FirstOrDefault(File.Exists);
            if (found != null) return found;
            foreach (var path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                try { var exe = Path.Combine(path.Trim('"'), "ebook-viewer.exe"); if (File.Exists(exe)) return exe; }
                catch (ArgumentException) { }
            }
            return null;
        }

        /// <summary>Calibre's converter (ebook-convert.exe, beside its reader), or null when Calibre is not installed.</summary>
        static string FindCalibreConverter() => CalibreConverter.Find(new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Calibre2", "ebook-convert.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Calibre2", "ebook-convert.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Calibre2", "ebook-convert.exe"),
        });

        bool SelectionHasConvertible() => _list.SelectedEntries.Any(e => !e.IsFolder && CalibreConverter.CanConvert(e.FullPath));

        System.Threading.CancellationTokenSource _epubCts;

        /// <summary>
        /// «Convertir a ePub»: the selected files become ePubs in the Inbox with Calibre. One file, or files of different types: one ePub each. Several of the
        /// same type: the person chooses between a single ePub with all of them (in the order of the list) and one per file. A second use while it runs cancels.
        /// </summary>
        async Task ConvertToEpubAsync()
        {
            if (_epubCts != null) { _epubCts.Cancel(); return; }
            var converter = FindCalibreConverter();
            if (converter == null) { Status.Text = "Calibre no está instalado (https://calibre-ebook.com): hace falta ebook-convert.exe."; return; }

            var files = _list.SelectedEntries.Where(e => !e.IsFolder).Select(e => e.FullPath).ToList();
            if (files.Count == 0) return;
            var single = false;
            var sameType = files.Count > 1 && files.All(f => string.Equals(Path.GetExtension(f), Path.GetExtension(files[0]), StringComparison.OrdinalIgnoreCase));
            if (sameType)
            {
                var answer = System.Windows.MessageBox.Show(this,
                    "Has elegido " + files.Count + " ficheros del mismo tipo (" + Path.GetExtension(files[0]).ToLowerInvariant() + ").\n\n¿Quieres hacer UN solo ePub con todos, en el orden de la lista, o uno por fichero?\n\nSí: un solo ePub\nNo: uno por fichero\nCancelar: no hacer nada",
                    "Convertir a ePub", System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Question);
                if (answer == System.Windows.MessageBoxResult.Cancel) return;
                single = answer == System.Windows.MessageBoxResult.Yes;
            }

            _epubCts = new System.Threading.CancellationTokenSource();
            var ct = _epubCts.Token;
            var created = new List<string>();
            var problems = new List<string>();
            try
            {
                Directory.CreateDirectory(Config.InboxPath);
                Action<string> progress = message => Dispatcher.BeginInvoke(new Action(() => Status.Text = "ePub: " + message));
                if (single)
                {
                    var parts = files.Where(CalibreConverter.CanMerge).ToList();
                    if (parts.Count < 2) { Status.Text = "Calibre no convierte este tipo de fichero."; return; }
                    var title = CalibreConverter.MergedName(parts);
                    var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, Anaquel.Search.FileNames.Sanitize(title) + ".epub"), false);
                    var work = Path.Combine(Config.Dir, "temp");
                    Directory.CreateDirectory(work);
                    AppLog.Info("ePub: " + parts.Count + " ficheros en uno (" + title + ")");
                    await CalibreConverter.MergeAsync(converter, parts, target, title, work, ct, progress);
                    created.Add(target);
                    foreach (var part in parts) DocRelations.Add(target, part, "epub");
                }
                else
                {
                    foreach (var file in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        var name = Path.GetFileName(file);
                        if (string.Equals(Path.GetExtension(file), ".epub", StringComparison.OrdinalIgnoreCase)) { problems.Add(name + ": ya es un ePub"); continue; }
                        if (!CalibreConverter.CanConvert(file)) { problems.Add(name + ": Calibre no convierte este tipo de fichero"); continue; }
                        var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, Anaquel.Search.FileNames.Sanitize(Path.GetFileNameWithoutExtension(file)) + ".epub"), false);
                        try
                        {
                            Dispatcher.Invoke(() => Status.Text = "ePub: convirtiendo «" + name + "» (" + (created.Count + problems.Count + 1) + "/" + files.Count + ")…");
                            await CalibreConverter.ConvertAsync(converter, file, target, null, ct, line => progress("«" + name + "»: " + line));
                            created.Add(target);
                            DocRelations.Add(target, file, "epub");
                            AppLog.Info("ePub: «" + name + "» → " + target);
                        }
                        catch (InvalidOperationException ex) { AppLog.Warn("ePub «" + name + "»: " + ex.Message); problems.Add(name + ": " + ex.Message); }
                    }
                }
            }
            catch (OperationCanceledException) { problems.Add("cancelado"); }
            catch (Exception ex) { App.Log("ConvertToEpub", ex); problems.Add(ex.Message); }
            finally { _epubCts.Dispose(); _epubCts = null; }

            foreach (var target in created) CacheMirror.Copy(_config.CacheFolder, target, false);
            if (created.Count > 0) _ = IndexAfterTransferAsync(created.ConvertAll(f => new KeyValuePair<string, string>(f, f)), false);
            Status.Text = (created.Count > 0 ? created.Count + " ePub creado(s) en el Inbox" : "No se creó ningún ePub") + (problems.Count > 0 ? " — " + string.Join("; ", problems) : ".");
        }

        bool SelectionHasBooks() => _list.SelectedEntries.Any(e => !e.IsFolder && CalibreFormats.Contains(Path.GetExtension(e.Name).ToLowerInvariant()));

        void OpenWithCalibre()
        {
            var viewer = FindCalibreViewer();
            if (viewer == null) { Status.Text = "Calibre no está instalado (https://calibre-ebook.com): hace falta su lector, ebook-viewer.exe."; return; }

            var books = _list.SelectedEntries.Where(e => !e.IsFolder && CalibreFormats.Contains(Path.GetExtension(e.Name).ToLowerInvariant())).Select(e => e.FullPath).ToList();
            if (books.Count == 0) { Status.Text = "Selecciona un libro (ePub, mobi, azw3, fb2…)."; return; }
            try
            {
                // One viewer window per book; Calibre's own viewer remembers the position of each one
                foreach (var book in books.Take(5))
                    Process.Start(new ProcessStartInfo(viewer, "\"" + book + "\"") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(viewer) });
                AppLog.Info("Calibre: " + string.Join(", ", books.Take(5).Select(Path.GetFileName)));
                Status.Text = books.Count == 1 ? "Abierto en el lector de Calibre: " + Path.GetFileName(books[0]) : books.Count + " libros abiertos en el lector de Calibre" + (books.Count > 5 ? " (los 5 primeros)." : ".");
            }
            catch (Exception ex)
            {
                App.Log("OpenWithCalibre", ex);
                Status.Text = "No se pudo abrir el lector de Calibre: " + ex.Message;
            }
        }
    }
}
