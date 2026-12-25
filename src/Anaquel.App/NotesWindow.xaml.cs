using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Anaquel
{
    /// <summary>
    /// «Anotaciones de los PDF»: every highlight, underline, strike-out, note, free text and drawing of the PDFs of a folder (or the Inbox, or all the
    /// bases) in one searchable list. A double click opens the PDF at that page; the visible notes can be saved as a Markdown document.
    /// </summary>
    internal sealed partial class NotesWindow : Window
    {
        readonly ObservableCollection<CatalogNote> _notes = new ObservableCollection<CatalogNote>();
        readonly ICollectionView _view;
        readonly Func<string> _currentFolder;
        readonly Func<IEnumerable<string>> _allRoots;
        readonly Action<string, int> _open;
        readonly Action<string> _exported;
        CancellationTokenSource _scan;
        int _pdfsDone, _pdfsTotal;

        readonly Func<List<string>> _chosenBases;
        readonly Action<List<string>> _setChosenBases;
        int _scopeBefore;
        readonly Func<long> _getSeenUntil;
        readonly Action<long> _setSeenUntil;
        long _seenUntil;
        int _newCount;
        bool _settingScope; // the scope is being changed from code: the selection handler must not react (it would ask again, or restart the scan)

        public NotesWindow(Func<string> currentFolder, Func<IEnumerable<string>> allRoots, Action<string, int> open, Action<string> exported,
            Func<List<string>> chosenBases, Action<List<string>> setChosenBases, Func<long> seenUntil, Action<long> setSeenUntil)
        {
            InitializeComponent();
            _chosenBases = chosenBases;
            _setChosenBases = setChosenBases;
            _getSeenUntil = seenUntil;
            _setSeenUntil = setSeenUntil;
            _seenUntil = seenUntil();
            ShowSeenInfo();
            _currentFolder = currentFolder;
            _allRoots = allRoots;
            _open = open;
            _exported = exported;

            _view = CollectionViewSource.GetDefaultView(_notes);
            _view.SortDescriptions.Add(new SortDescription("Document", ListSortDirection.Ascending));
            _view.SortDescriptions.Add(new SortDescription("Page", ListSortDirection.Ascending));
            _view.Filter = Matches;
            NotesList.ItemsSource = _view;

            ScopeBox.SelectedIndex = Directory.Exists(currentFolder()) ? 0 : 1;
            KindBox.SelectedIndex = 0;
            _scopeBefore = ScopeBox.SelectedIndex;
            ScopeBox.SelectionChanged += (_, __) =>
            {
                if (_settingScope) return;
                // «Las bases elegidas…» asks which ones first; cancelling keeps the previous scope
                if (ScopeBox.SelectedIndex == 2 && !ChooseBases()) { SetScope(_scopeBefore); return; }
                _scopeBefore = ScopeBox.SelectedIndex;
                StartScan();
            };
            BasesButton.Click += (_, __) =>
            {
                if (!ChooseBases()) return;
                SetScope(2);
                StartScan();
            };
            NewOnlyBox.Checked += (_, __) => RefreshView();
            NewOnlyBox.Unchecked += (_, __) => RefreshView();
            SeenButton.Click += (_, __) => MarkAllSeen();
            KindBox.SelectionChanged += (_, __) => RefreshView();
            FilterBox.TextChanged += (_, __) => RefreshView();
            RefreshButton.Click += (_, __) => StartScan();
            CancelButton.Click += (_, __) => _scan?.Cancel();
            ExportButton.Click += (_, __) => Export();
            NotesList.MouseDoubleClick += (_, __) => OpenSelected();
            NotesList.KeyDown += (s, e) => { if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; } };
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
            Loaded += (_, __) => { StartScan(); FilterBox.Focus(); };
            Closed += (_, __) => _scan?.Cancel();
        }

        bool Matches(object item)
        {
            var note = (CatalogNote)item;
            if (NewOnlyBox.IsChecked == true && note.Seen <= _seenUntil) return false;
            var kind = (KindBox.SelectedItem as ComboBoxItem)?.Tag as string;
            if (kind != null && note.Kind != kind) return false;
            var text = FilterBox.Text.Trim();
            if (text.Length == 0) return true;
            // Every word must appear (in the text, the comment or the document name), without caring for accents or capitals
            return text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).All(word =>
                Contains(note.Text, word) || Contains(note.Document, word) || Contains(note.Kind, word));
        }

        static bool Contains(string text, string word) =>
            System.Globalization.CultureInfo.CurrentCulture.CompareInfo.IndexOf(text ?? "", word,
                System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;

        void RefreshView()
        {
            _view.Refresh();
            ShowStatus();
        }

        void ShowStatus()
        {
            var shown = _view.Cast<object>().Count();
            var documents = _notes.Select(n => n.Path).Distinct().Count();
            var scanning = CancelButton.Visibility == Visibility.Visible;
            StatusText.Text = (scanning ? "Leyendo los PDF: " + _pdfsDone + " de " + _pdfsTotal + " · " : "") +
                shown + (shown == 1 ? " anotación" : " anotaciones") + (shown != _notes.Count ? " de " + _notes.Count : "") + " en " + documents + (documents == 1 ? " PDF" : " PDF") +
                (_newCount > 0 ? " · " + _newCount + (_newCount == 1 ? " nueva" : " nuevas") : "");
        }

        IEnumerable<string> Folders()
        {
            switch (ScopeBox.SelectedIndex)
            {
                case 0: return new[] { _currentFolder() };
                case 1: return new[] { Config.InboxPath };
                case 2: return _chosenBases();
                default: return _allRoots();
            }
        }

        void SetScope(int index)
        {
            _settingScope = true;
            try { ScopeBox.SelectedIndex = index; }
            finally { _settingScope = false; }
            _scopeBefore = index;
        }

        IEnumerable<string> BasesOnly() => _allRoots().Where(r => !FileOps.SamePath(r, Config.InboxPath));

        /// <summary>Asks which bases to read; false when cancelled or none was ticked.</summary>
        bool ChooseBases()
        {
            var picked = PickBasesWindow.Ask(this, BasesOnly(), _chosenBases());
            if (picked == null || picked.Count == 0) return false;
            _setChosenBases(picked);
            return true;
        }

        void StartScan()
        {
            _scan?.Cancel();
            var source = _scan = new CancellationTokenSource();
            _notes.Clear();
            _newCount = 0;
            _pdfsDone = _pdfsTotal = 0;
            CancelButton.Visibility = Visibility.Visible;
            ShowStatus();

            var folders = Folders().ToList();
            var task = ScanAsync(folders, source);
        }

        async System.Threading.Tasks.Task ScanAsync(List<string> folders, CancellationTokenSource source)
        {
            try
            {
                await AnnotationCatalog.ScanAsync(folders,
                    found => Dispatcher.BeginInvoke(new Action(() => { if (source == _scan) foreach (var note in found) { _notes.Add(note); if (note.Seen > _seenUntil) _newCount++; } })),
                    (done, total) => Dispatcher.BeginInvoke(new Action(() => { if (source == _scan) { _pdfsDone = done; _pdfsTotal = total; ShowStatus(); } })),
                    source.Token);
            }
            catch (Exception ex) { App.Log("NotesWindow.Scan", ex); }
            finally
            {
                if (source == _scan)
                {
                    CancelButton.Visibility = Visibility.Collapsed;
                    ShowStatus();
                    if (_notes.Count == 0) StatusText.Text = source.IsCancellationRequested ? "Lectura detenida." : "No hay anotaciones en estos PDF (" + _pdfsTotal + " leídos).";
                }
            }
        }

        void ShowSeenInfo()
        {
            NewOnlyBox.ToolTip = _seenUntil == 0
                ? "Solo las anotaciones que han aparecido desde que Anaquel empezó a anotar cuándo se ven por primera vez. Aún no se ha exportado ninguna vez."
                : "Solo las anotaciones que han aparecido después de la última exportación o de marcarlas como vistas (" + new DateTime(_seenUntil, DateTimeKind.Utc).ToLocalTime().ToString("dd/MM/yyyy HH:mm") + ").";
        }

        bool Scanning => CancelButton.Visibility == Visibility.Visible;

        /// <summary>Everything found so far counts as seen from now on (what is read later, or changes in a PDF, is new again). Only when the reading is complete.</summary>
        void MarkAllSeen()
        {
            if (Scanning) { StatusText.Text = "Espera a que termine la lectura para marcar como vistas."; return; }
            AdvanceSeen();
            RefreshView();
            StatusText.Text = "Todas las anotaciones se han marcado como vistas. " + StatusText.Text;
        }

        void AdvanceSeen()
        {
            var latest = _notes.Count == 0 ? 0 : _notes.Max(n => n.Seen);
            if (latest > _seenUntil) { _seenUntil = latest; _setSeenUntil(latest); }
            _newCount = _notes.Count(n => n.Seen > _seenUntil);
            ShowSeenInfo();
        }

        void OpenSelected()
        {
            var note = NotesList.SelectedItem as CatalogNote;
            if (note != null && File.Exists(note.Path)) _open(note.Path, note.Page);
        }

        /// <summary>The notes in view, grouped by PDF, as a Markdown document in the Inbox.</summary>
        void Export()
        {
            var items = _view.Cast<CatalogNote>().ToList();
            if (items.Count == 0) { StatusText.Text = "No hay anotaciones que guardar."; return; }
            try
            {
                var md = new StringBuilder();
                md.Append("---\n").Append("generado: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append('\n')
                  .Append("anotaciones: ").Append(items.Count).Append('\n');
                var filter = FilterBox.Text.Trim();
                if (filter.Length > 0) md.Append("filtro: \"").Append(filter.Replace("\"", "'")).Append("\"\n");
                if (NewOnlyBox.IsChecked == true) md.Append("solo_nuevas: sí\n");
                md.Append("---\n\n# Anotaciones de los PDF\n");
                // Every PDF gets a link (anaquel://doc/<id>) and each page a link to that page, so the note can be used to go back to the document
                var ids = DocRelations.IdsFor(items.Select(n => n.Path).Distinct());
                foreach (var document in items.GroupBy(n => n.Path))
                {
                    string id;
                    ids.TryGetValue(document.Key, out id);
                    var name = Path.GetFileNameWithoutExtension(document.Key);
                    md.Append("\n## ").Append(id == null ? name : "[" + name + "](" + DocLinks.Compose(id, 0) + ")").Append("\n\n");
                    foreach (var note in document.OrderBy(n => n.Page))
                    {
                        md.Append("- ").Append(id == null ? "p. " + note.Page : "[p. " + note.Page + "](" + DocLinks.Compose(id, note.Page) + ")").Append(" — **").Append(note.Kind).Append(":**");
                        if (note.Quote.Length > 0) md.Append(" «").Append(note.Quote).Append('»');
                        if (note.Comment.Length > 0) md.Append(note.Quote.Length > 0 ? "  \n  Comentario: " : " ").Append(note.Comment);
                        md.Append('\n');
                    }
                }

                Directory.CreateDirectory(Config.InboxPath);
                var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, (NewOnlyBox.IsChecked == true ? "Anotaciones nuevas - " : "Anotaciones - ") + DateTime.Now.ToString("yyyy-MM-dd HH.mm") + ".md"), false);
                File.WriteAllText(target, md.ToString(), new UTF8Encoding(false));
                StatusText.Text = items.Count + " anotaciones guardadas en el Inbox: " + Path.GetFileName(target);
                _exported(target);

                // What was exported counts as seen, but only when the export held every new note (no text or kind filter) and the reading had finished
                var complete = FilterBox.Text.Trim().Length == 0 && (KindBox.SelectedItem as ComboBoxItem)?.Tag == null && !Scanning;
                if (complete) { AdvanceSeen(); RefreshView(); StatusText.Text = items.Count + " anotaciones guardadas en el Inbox: " + Path.GetFileName(target) + ". Quedan marcadas como vistas."; }
                else StatusText.Text += " (Con filtros activos o la lectura sin terminar no se marcan como vistas.)";
            }
            catch (Exception ex)
            {
                App.Log("NotesWindow.Export", ex);
                StatusText.Text = "No se pudo guardar: " + ex.Message;
            }
        }
    }
}
