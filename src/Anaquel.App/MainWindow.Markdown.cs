using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Anaquel
{
    /// <summary>
    /// .md files of the folder view are shown rendered (titles, lists, links), with a «Contenido» list of their headings; editing them still shows the source.
    /// Those of the Inbox reopen where the reading stopped, kept in the same file as the PDF pages (<see cref="PdfPositions"/>), so renames and moves carry it.
    /// </summary>
    public partial class MainWindow
    {
        string _positionMd;   // the Inbox note in the preview whose place is being followed (null = none)
        string _positionMdToken;
        int _positionMdBlock = -1, _positionMdTotal;
        double _positionMdWithin;

        async void ShowMarkdownPreview(string file)
        {
            var token = _previewToken = Guid.NewGuid().ToString();
            try
            {
                string reading = null, readingToken = null;
                if (PdfPositions.IsInboxMarkdown(file))
                {
                    var spot = await Task.Run(() => PdfPositions.SpotFor(file));
                    readingToken = Guid.NewGuid().ToString("N");
                    reading = readingToken + "/" + spot.Block + "/" + spot.Within.ToString("0.####", CultureInfo.InvariantCulture);
                }
                var page = await Task.Run(() =>
                {
                    var info = new FileInfo(file);
                    var text = info.Length > 5 * 1024 * 1024 ? "*Fichero demasiado grande para la vista previa.*" : File.ReadAllText(file);
                    var folder = Path.Combine(Config.Dir, "temp");
                    Directory.CreateDirectory(folder);
                    var path = Path.Combine(folder, "preview-" + Guid.NewGuid().ToString("N") + ".html");
                    File.WriteAllText(path, Anaquel.Feeds.MarkdownView.ToPage(text, Path.GetFileName(file), _config.MarkdownCss, true, reading), new UTF8Encoding(false));
                    return path;
                });
                if (token != _previewToken || file != _lastPreview) return;
                if (readingToken != null)
                {
                    _positionMd = file;
                    _positionMdToken = readingToken;
                    _positionMdBlock = -1; // nothing heard yet: leaving before the page reports keeps what was stored
                }
                Preview.CoreWebView2.Navigate(new Uri(page).AbsoluteUri);
            }
            catch (Exception ex)
            {
                App.Log("ShowMarkdownPreview " + file, ex);
                if (token == _previewToken) Preview.CoreWebView2.NavigateToString(Message("No se pudo leer el documento: " + ex.Message));
            }
        }

        /// <summary>The place message of the note: «mdpos:token/block/total/within». Messages of another page are ignored.</summary>
        bool HandleMarkdownPositionMessage(string message)
        {
            if (message == null || !message.StartsWith("mdpos:")) return false;
            var parts = message.Substring("mdpos:".Length).Split('/');
            int block, total;
            double within;
            if (_positionMd != null && parts.Length == 4 && parts[0] == _positionMdToken
                && int.TryParse(parts[1], out block) && int.TryParse(parts[2], out total)
                && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out within) && block >= 0 && total > 0)
            {
                _positionMdBlock = block;
                _positionMdTotal = total;
                _positionMdWithin = within;
            }
            return true;
        }

        /// <summary>Called with <see cref="FlushPdfPosition"/> when the preview leaves the note: its place is stored for next time.</summary>
        void FlushMarkdownPosition()
        {
            var file = _positionMd;
            if (file == null) return;
            _positionMd = null;
            if (_positionMdBlock >= 0 && File.Exists(file)) PdfPositions.RememberSpot(file, _positionMdBlock, _positionMdTotal, _positionMdWithin);
        }

        /// <summary>
        /// The «Contenido» drop-down of the Markdown and ePub previews (<see cref="Anaquel.Feeds.MarkdownView.ContentsCss"/>) closes after a jump, on Esc
        /// and on a click outside it; the pages forbid their own scripts, so the app injects this one in every page of the preview.
        /// </summary>
        const string ContentsScript =
            "(() => { const close = keep => { for (const d of document.querySelectorAll('details.aq-toc[open]')) if (d !== keep) d.open = false; };" +
            " document.addEventListener('click', e => { const t = e.target instanceof Element ? e.target : null; const d = t && t.closest('details.aq-toc');" +
            "   close(d && !t.closest('a') ? d : null); }, true);" +
            " document.addEventListener('keydown', e => { if (e.key === 'Escape') close(null); }, true); })();";

        /// <summary>
        /// Runs in every page of the preview but only acts on a note that carries the «aq-reading» meta (token/block/within, written by Anaquel; the
        /// note's own HTML is dropped by the sanitizer). The page's policy forbids scripts, which does not apply to this one injected by the app.
        /// Blocks are the body's top-level elements after the title bar and the «Contenido» list; the line read is just under the sticky title bar.
        /// </summary>
        const string MarkdownReadingScript =
            "(() => { const start = () => {" +
            " const meta = document.querySelector('meta[name=\"aq-reading\"]');" +
            " if (!meta || !window.chrome || !window.chrome.webview) return;" +
            " const [tok, b, w] = meta.content.split('/'); const block = +b || 0, within = +w || 0;" +
            " const blocks = () => Array.from(document.body.children).filter(e => e.tagName !== 'HEADER' && !e.classList.contains('aq-toc'));" +
            " const bar = () => { const h = document.querySelector('body > header'); return h ? h.getBoundingClientRect().height : 0; };" +
            " let moved = false;" +
            " for (const ev of ['wheel', 'keydown', 'mousedown', 'touchstart']) window.addEventListener(ev, () => moved = true, { passive: true, capture: true });" +
            " const restore = () => { if (moved || block <= 0) return; const list = blocks(); const el = list[Math.min(block, list.length) - 1]; if (!el) return;" +
            "   const r = el.getBoundingClientRect(); window.scrollTo(0, r.top + window.scrollY - bar() + within * r.height); };" +
            " const report = () => { const list = blocks(); if (!list.length) return; const line = bar() + 1; let i = 0;" +
            "   for (; i < list.length - 1; i++) if (list[i].getBoundingClientRect().bottom > line) break;" +
            "   const r = list[i].getBoundingClientRect(); const into = r.height > 0 ? Math.max(0, Math.min(1, (line - r.top) / r.height)) : 0;" +
            "   window.chrome.webview.postMessage('mdpos:' + tok + '/' + (window.scrollY <= 0 ? 0 : i + 1) + '/' + list.length + '/' + into.toFixed(4)); };" +
            " let timer = 0; window.addEventListener('scroll', () => { clearTimeout(timer); timer = setTimeout(report, 250); }, { passive: true });" +
            " restore(); window.addEventListener('load', restore); };" + // again once the images have their size
            " if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start(); })();";
    }
}
