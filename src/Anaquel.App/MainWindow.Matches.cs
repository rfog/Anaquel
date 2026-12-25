using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace Anaquel
{
    /// <summary>
    /// A search result opens at its first match and lets you jump between the matches: PDFs in pdf.js (find with the search terms), any other
    /// document in the text preview. The bar above the preview and F3 / Shift+F3 move between them.
    /// </summary>
    public partial class MainWindow
    {
        enum MatchMode { None, Pdf, Text }

        const long MaxPdfInViewerBytes = 400L * 1024 * 1024;

        MatchMode _matchMode = MatchMode.None;
        LocalContentServer _previewServer;

        void InitMatches()
        {
            MatchPrevButton.Click += (_, __) => StepMatch(-1);
            MatchNextButton.Click += (_, __) => StepMatch(1);
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.F3 || ResultsPanel.Visibility != Visibility.Visible || _matchMode == MatchMode.None) return;
                StepMatch(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
                e.Handled = true;
            };
            SetMatchMode(MatchMode.None);
        }

        void SetMatchMode(MatchMode mode, string text = "")
        {
            _matchMode = mode;
            MatchBar.Visibility = mode == MatchMode.None ? Visibility.Collapsed : Visibility.Visible;
            MatchCountText.Text = text;
        }

        /// <summary>The page script of a text preview and pdf.js report "n/total"; the label follows.</summary>
        bool HandleMatchMessage(string message)
        {
            if (message == null) return false;
            var isPdf = message.StartsWith("pdfmatch:");
            if (!isPdf && !message.StartsWith("textmatch:")) return false;
            if (ResultsPanel.Visibility != Visibility.Visible || _matchMode != (isPdf ? MatchMode.Pdf : MatchMode.Text)) return true;

            var parts = message.Substring(message.IndexOf(':') + 1).Split('/');
            int current, total;
            if (parts.Length == 2 && int.TryParse(parts[0], out current) && int.TryParse(parts[1], out total))
                MatchCountText.Text = total == 0 ? "sin coincidencias" : (current > 0 ? current + " de " + total : total + " coincidencias");
            return true;
        }

        void StepMatch(int delta)
        {
            if (Preview.CoreWebView2 == null) return;
            if (_matchMode == MatchMode.Text) _ = Preview.CoreWebView2.ExecuteScriptAsync("window.__aqStep && window.__aqStep(" + delta + ")");
            else if (_matchMode == MatchMode.Pdf)
                _ = Preview.CoreWebView2.ExecuteScriptAsync(
                    "(() => { const a = window.PDFViewerApplication; if (!a || !a.findController) return; const s = a.findController.state || {};" +
                    " a.eventBus.dispatch('find', { source: window, type: 'again', query: s.query, phraseSearch: !!s.phraseSearch, caseSensitive: false, entireWord: false," +
                    " highlightAll: true, findPrevious: " + (delta < 0 ? "true" : "false") + ", matchDiacritics: false }); })()");
        }

        /// <summary>Opens a PDF result in pdf.js, which jumps to the first match of the terms. False when it cannot (very large file): the caller falls back to the browser viewer.</summary>
        async Task<bool> ShowPdfHitAsync(HitItem hit, string token)
        {
            var info = new FileInfo(hit.FullPath);
            if (!info.Exists || info.Length > MaxPdfInViewerBytes) return false;

            if (_previewServer == null)
            {
                _previewServer = new LocalContentServer(await WebEnvironment.GetAsync(), Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pdfjs"));
                _previewServer.Attach(Preview.CoreWebView2);
            }
            var bytes = await Task.Run(() => File.ReadAllBytes(hit.FullPath));
            if (token != _previewToken) return true; // another result was chosen meanwhile

            _previewServer.SetDocument(bytes);
            SetMatchMode(MatchMode.Pdf, "buscando…");
            Preview.CoreWebView2.Navigate(LocalContentServer.BuildViewerUrl(string.Join(" ", hit.Terms ?? new string[0])));
            return true;
        }

        /// <summary>
        /// Injected into every page of the preview by the browser: reports the match counter of pdf.js and hides what has no place in a preview
        /// (editing, saving, printing: a PDF is only read here; «Anotar PDF» is the editor).
        /// </summary>
        const string PdfPreviewScript =
            "(() => { if (location.pathname.indexOf('/pdfjs/') !== 0) return;" +
            " const hide = () => { for (const id of ['editorModeButtons', 'editorModeSeparator', 'downloadButton', 'printButton', 'secondaryDownload', 'secondaryPrint', 'secondaryOpenFile'])" +
            "   { const e = document.getElementById(id); if (e) e.style.setProperty('display', 'none', 'important'); } };" +
            " document.addEventListener('DOMContentLoaded', hide);" +
            " const hook = () => { const a = window.PDFViewerApplication; if (!a || !a.eventBus || !a.findController) { setTimeout(hook, 50); return; } hide();" +
            "   const send = e => { const m = e.matchesCount || {}; window.chrome.webview.postMessage('pdfmatch:' + (m.current || 0) + '/' + (m.total || 0)); };" +
            "   a.eventBus.on('updatefindmatchescount', send); a.eventBus.on('updatefindcontrolstate', send);" +
            // The page being read, with the token of the document (the «v» of its address), so a late message of a previous PDF is recognised
            "   const tok = ((new URLSearchParams(location.search).get('file') || '').split('v=')[1] || '');" +
            "   const page = () => window.chrome.webview.postMessage('pdfpage:' + a.page + '/' + a.pagesCount + '/' + tok);" +
            "   a.eventBus.on('pagechanging', page); a.eventBus.on('pagesloaded', page); };" +
            " hook(); })();";
    }
}
