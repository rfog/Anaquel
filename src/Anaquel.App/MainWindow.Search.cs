using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Anaquel.Search.Extraction;
using Anaquel.Search.Searching;

namespace Anaquel
{
    public partial class MainWindow
    {
        static readonly HashSet<string> FilePreviewTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg" };


        IndexService _index; // created in the constructor: it needs the loaded config
        IndexesWindow _indexesWindow;
        CancellationTokenSource _searchCts;
        string _previewToken;
        IReadOnlyList<SearchHit> _lastHits;
        IReadOnlyList<string> _lastTerms;

        void InitSearch()
        {
            // Preview (tunnelling) event so Intro is caught before any control can consume it; handled so it never beeps or bubbles
            SearchBox.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter || e.Key == Key.Return) { e.Handled = true; RunSearch(); }
                else if (e.Key == Key.Escape) { e.Handled = true; ShowFolder(); }
            };
            SearchButton.Click += (_, __) => RunSearch();
            SaveSearchButton.Click += (_, __) => SaveCurrentSearch();
            SearchHelpButton.Click += (_, __) => SearchHelpWindow.ShowSingle(this);
            OpenIndexes.Click += (_, __) => OpenIndexesWindow();
            UpdateIndexesButton.Click += async (_, __) => await UpdateAllIndexesAsync();
            BackToFolder.Click += (_, __) => ShowFolder();
            GoToFolder.Click += (_, __) => GoToResultFolder();
            Results.SelectionChanged += (_, __) => PreviewSelectedHit();
            Results.MouseDoubleClick += (_, __) => OpenSelectedHit();
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                    e.Handled = true;
                }
            };
        }

        void OpenIndexesWindow()
        {
            if (_indexesWindow != null) { _indexesWindow.Activate(); return; }
            _indexesWindow = new IndexesWindow(_config, _index) { Owner = this };
            _indexesWindow.Closed += (_, __) => _indexesWindow = null;
            _indexesWindow.Show();
        }

        void ShowResults()
        {
            ListHost.Visibility = Visibility.Collapsed; // the file list is replaced by the results
            FeedPanel.Visibility = Visibility.Collapsed;
            DevonthinkPanel.Visibility = Visibility.Collapsed;
            ResultsPanel.Visibility = Visibility.Visible;
            UpdateDocButtons(); // after the panels changed: it looks at which one is showing
        }

        void ShowFolder()
        {
            SetMatchMode(MatchMode.None);
            _searchCts?.Cancel();
            ResultsPanel.Visibility = Visibility.Collapsed;
            FeedPanel.Visibility = Visibility.Collapsed;
            DevonthinkPanel.Visibility = Visibility.Collapsed;
            ListHost.Visibility = Visibility.Visible;
            UpdateDocButtons(); // after the panels changed: it looks at which one is showing
            _lastPreview = null;
            UpdatePreview();
        }

        async void RunSearch(string onlyBase = null, string onlyFolder = null)
        {
            var text = SearchBox.Text.Trim();
            if (InDevonthink)
            {
                // While DEVONthink is listed, the box searches it (its own syntax), not the indexes of this computer
                if (text.Length == 0) await ListDevonthinkAsync(_devonthinkListed);
                else SearchDevonthink(text);
                return;
            }
            if (text.Length == 0) { ShowFolder(); return; }
            if (IsEditing && !await LeaveEditingAsync()) return; // the results use the preview pane the editor covers
            if (_annotating && !await LeaveAnnotatingAsync()) return; // ...and the one the annotation viewer covers

            var definitions = _index.Definitions(_config);
            string prefix = null, scopeRoot = null;
            List<string> onlyFiles = null, onlyFolders = null;
            if (onlyBase != null) { scopeRoot = onlyBase; prefix = FolderPrefixOf(onlyBase, onlyFolder); } // a saved search
            else if (SearchScope == ScopeSelection)
            {
                // Just the files and folders selected (in the list, or among the results when those are showing); they must lie in one base
                var chosen = SelectedPaths();
                if (chosen.Count == 0) { Status.Text = "Selecciona primero los ficheros o carpetas en los que buscar."; return; }
                scopeRoot = _root != null && IsInside(chosen[0], _root) ? _root : MostSpecificRoot(chosen[0]);
                if (scopeRoot == null) { Status.Text = "Lo seleccionado no está en ninguna base ni en el Inbox."; return; }
                onlyFiles = new List<string>();
                onlyFolders = new List<string>();
                foreach (var path in chosen)
                {
                    var key = FolderPrefixOf(scopeRoot, path); // relative to the base; null for the base itself or something outside it
                    if (key == null) continue;
                    if (Directory.Exists(path)) onlyFolders.Add(key); else onlyFiles.Add(key);
                }
                if (onlyFiles.Count + onlyFolders.Count == 0) { Status.Text = "Lo seleccionado no está dentro de la base: elige ficheros o carpetas de una misma base."; return; }
            }
            else if (SearchScope != ScopeAll && _root != null) { scopeRoot = _root; if (SearchScope == ScopeFolder) prefix = FolderPrefixOf(_root, _current); }
            if (scopeRoot != null) definitions = definitions.Where(d => string.Equals(d.BaseRoot, scopeRoot, StringComparison.OrdinalIgnoreCase)).ToList();
            var scopeText = onlyFiles != null ? " en lo seleccionado (" + (onlyFiles.Count + onlyFolders.Count) + (onlyFiles.Count + onlyFolders.Count == 1 ? " elemento)" : " elementos)")
                : scopeRoot == null ? "" : prefix != null ? " en la carpeta «" + prefix.Replace((char)47, (char)92) + "»" : " en «" + (definitions.FirstOrDefault()?.Name ?? scopeRoot) + "»";

            var targets = _index.Targets(definitions);
            if (targets.Count == 0)
            {
                // A line in the status bar is easy to miss and made the search look dead: say it where the results go
                Results.ItemsSource = null;
                _lastHits = null;
                ResultsTitle.Text = scopeRoot != null
                    ? "Esta base todavía no tiene índice."
                    : "Todavía no hay ningún índice, así que no hay dónde buscar.";
                Status.Text = "Crea o actualiza los índices desde «Índices…» (Configuración › Índices).";
                ShowResults();
                if (MessageBox.Show(this, ResultsTitle.Text + "\n\n¿Abrir la ventana de índices para crearlos ahora?", "Buscar",
                        MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                    OpenIndexesWindow();
                return;
            }

            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var ct = _searchCts.Token;
            Status.Text = "Buscando…";
            try
            {
                var result = await _index.SearchAsync(targets, text, 200, ct, prefix, onlyFiles, onlyFolders);
                if (ct.IsCancellationRequested) return;
                _lastHits = result.Hits;
                _lastTerms = result.HighlightTerms;
                var items = result.Hits.Select(h => new HitItem(h, result.HighlightTerms)).ToList();
                Results.ItemsSource = items;
                ResultsTitle.Text = items.Count == 0
                    ? "Sin resultados para «" + text + "»" + scopeText
                    : (result.TotalHits > items.Count ? items.Count + " de " + result.TotalHits : items.Count.ToString()) + " resultados para «" + text + "»" + scopeText;
                AppLog.Info("Búsqueda «" + text + "»" + scopeText + " en " + targets.Count + " índice(s): " + items.Count + " resultado(s)" + (result.TotalHits > items.Count ? " (de " + result.TotalHits + ")" : ""));
                Status.Text = "Búsqueda en " + targets.Count + " índice(s). Los resultados dependen de la última actualización de cada índice.";
                ShowResults();
                if (items.Count > 0) Results.SelectedIndex = 0;
                else if (Preview.CoreWebView2 != null) Preview.CoreWebView2.NavigateToString("");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Log("RunSearch", ex);
                Status.Text = "Error al buscar: " + ex.Message;
            }
        }

        void OpenSelectedHit()
        {
            if (!(Results.SelectedItem is HitItem hit)) return;
            if (!File.Exists(hit.FullPath)) { Status.Text = "El fichero ya no existe: " + hit.FullPath; return; }
            try { Process.Start(new ProcessStartInfo(hit.FullPath) { UseShellExecute = true }); }
            catch (Exception ex) { Status.Text = "No se pudo abrir: " + ex.Message; }
        }

        void GoToResultFolder()
        {
            if (!(Results.SelectedItem is HitItem hit)) return;
            var folder = Path.GetDirectoryName(hit.FullPath);
            if (folder == null || !Directory.Exists(folder)) { Status.Text = "La carpeta ya no existe."; return; }
            GoTo(folder);
        }

        /// <summary>After files were moved, results that pointed to them must show as gone instead of looking openable.</summary>
        void RefreshResultsAvailability()
        {
            if (_lastHits == null) return;
            var selected = Results.SelectedIndex;
            Results.ItemsSource = _lastHits.Select(h => new HitItem(h, _lastTerms)).ToList();
            Results.SelectedIndex = selected;
        }

        async void PreviewSelectedHit()
        {
            if (!(Results.SelectedItem is HitItem hit) || Preview.CoreWebView2 == null) return;
            FlushPdfPosition(); // a result replaces the PDF that was being read
            var token = _previewToken = Guid.NewGuid().ToString();

            if (hit.Missing)
            {
                Preview.CoreWebView2.NavigateToString(Message("Este fichero ya no está en esa ruta. Actualiza el índice desde «Índices…»."));
                return;
            }

            SetMatchMode(MatchMode.None);
            if (string.Equals(hit.Extension, ".pdf", StringComparison.OrdinalIgnoreCase) && hit.Terms != null && hit.Terms.Count > 0)
            {
                try { if (await ShowPdfHitAsync(hit, token)) return; }
                catch (Exception ex) { App.Log("ShowPdfHit " + hit.FullPath, ex); }
            }
            if (FilePreviewTypes.Contains(hit.Extension))
            {
                Preview.CoreWebView2.Navigate(new Uri(hit.FullPath).AbsoluteUri);
                return;
            }

            if (!_index.Extractors.TryGet(hit.Extension, out var extractor))
            {
                Preview.CoreWebView2.NavigateToString(Message("Sin vista previa para este tipo de fichero."));
                return;
            }

            Preview.CoreWebView2.NavigateToString(Message("Cargando…"));
            try
            {
                var page = await Task.Run(() => BuildTextPreview(hit, extractor));
                if (token == _previewToken)
                {
                    if (hit.Terms != null && hit.Terms.Count > 0) SetMatchMode(MatchMode.Text, "…");
                    Preview.CoreWebView2.Navigate(new Uri(page).AbsoluteUri);
                }
            }
            catch (Exception ex)
            {
                App.Log("PreviewSelectedHit " + hit.FullPath, ex);
                if (token == _previewToken) Preview.CoreWebView2.NavigateToString(Message("No se pudo leer el documento: " + ex.Message));
            }
        }

        static string NormalizeSpace(string text)
        {
            text = Regex.Replace(text, @"[ \t ]*\r?\n[ \t ]*", "\n");
            text = Regex.Replace(text, @"[ \t ]{2,}", " ");
            return Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
        }

        static string Message(string text) =>
            "<body style=\"font-family:Segoe UI;color:#666;margin:16px\">" + WebUtility.HtmlEncode(text) + "</body>";

        /// <summary>
        /// Extracted text with every match marked, written to a temp file (NavigateToString is capped at 2 MB). The page
        /// scrolls to the first match. No layout: it is the same text the index holds.
        /// </summary>
        /// <summary>The index already has the extracted text of an indexed, unchanged file: use it, otherwise extract again.</summary>
        string PreviewText(string fullPath, ITextExtractor extractor) => _index.TryGetIndexedContent(fullPath) ?? extractor.ExtractFile(fullPath);

        string BuildTextPreview(HitItem hit, ITextExtractor extractor) => BuildTextPreview(hit.FullPath, hit.Name, hit.Terms, extractor);

        /// <param name="terms">Words to mark; empty for a plain reading preview (a file picked in the folder view).</param>
        string BuildTextPreview(string fullPath, string name, IReadOnlyList<string> terms, ITextExtractor extractor) =>
            // Extractors keep source layout (EPUB and PDF text is full of blank lines and runs of spaces), which looks broken in pre-wrap
            BuildTextPage(NormalizeSpace(PreviewText(fullPath, extractor)), name, terms);

        /// <summary>The reading page of a text that is already at hand (extracted here, or sent by DEVONthink), written to a temp file.</summary>
        static string BuildTextPage(string text, string name, IReadOnlyList<string> terms)
        {
            var truncated = text.Length > ExtractionLimits.PreviewChars;
            if (truncated) text = text.Substring(0, ExtractionLimits.PreviewChars);

            var matches = terms == null || terms.Count == 0 ? new List<(int, int)>() : TermMatcher.FindAll(text, terms);
            var html = new StringBuilder(text.Length + 4096);
            html.Append("<!doctype html><meta charset=\"utf-8\"><style>:root{color-scheme:light dark}")
                .Append("body{font:14px/1.55 'Segoe UI',sans-serif;margin:0 16px 16px;white-space:pre-wrap;word-wrap:break-word;background:Canvas;color:CanvasText}")
                .Append("header{position:sticky;top:0;background:Canvas;color:GrayText;padding:8px 0;border-bottom:1px solid GrayText;margin-bottom:12px;white-space:normal}")
                .Append("mark{background:#ffe066;color:#000}mark.cur{outline:2px solid #e07000;background:#ffb347}</style><body><header>")
                .Append(WebUtility.HtmlEncode(name)).Append(matches.Count > 0 || (terms != null && terms.Count > 0) ? " — " + matches.Count + " coincidencias" : "")
                .Append(truncated ? " (texto recortado a 2 millones de caracteres)" : "")
                .Append("</header>");

            var position = 0;
            for (var i = 0; i < matches.Count; i++)
            {
                var (offset, length) = matches[i];
                html.Append(WebUtility.HtmlEncode(text.Substring(position, offset - position)));
                html.Append("<mark").Append(i == 0 ? " id=\"m0\"" : "").Append('>')
                    .Append(WebUtility.HtmlEncode(text.Substring(offset, length))).Append("</mark>");
                position = offset + length;
            }
            html.Append(WebUtility.HtmlEncode(text.Substring(position)));
            html.Append("<script>var marks=document.querySelectorAll('mark'),cur=-1;" +
                "function show(i){if(!marks.length){window.chrome.webview.postMessage('textmatch:0/0');return;}if(cur>=0)marks[cur].classList.remove('cur');" +
                "cur=(i+marks.length)%marks.length;marks[cur].classList.add('cur');marks[cur].scrollIntoView({block:'center'});" +
                "window.chrome.webview.postMessage('textmatch:'+(cur+1)+'/'+marks.length);}" +
                "window.__aqStep=function(d){show(cur<0?(d>0?0:marks.length-1):cur+d);};" +
                "document.addEventListener('keydown',function(e){if(e.key==='F3'){e.preventDefault();window.__aqStep(e.shiftKey?-1:1);}});" +
                "show(0);</script>");

            var folder = Path.Combine(Config.Dir, "temp");
            Directory.CreateDirectory(folder);
            foreach (var old in Directory.GetFiles(folder, "preview-*.html"))
            {
                try { if (File.GetCreationTimeUtc(old) < DateTime.UtcNow.AddMinutes(-2)) File.Delete(old); } catch { }
            }

            var path = Path.Combine(folder, "preview-" + Guid.NewGuid().ToString("N") + ".html");
            File.WriteAllText(path, html.ToString(), new UTF8Encoding(false));
            return path;
        }
    }
}
