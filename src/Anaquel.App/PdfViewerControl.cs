using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Anaquel
{
    /// <summary>
    /// pdf.js viewer hosted in WebView2. Annotation saves arrive as pdf.js "downloads"; they are redirected to a temp file and then
    /// swapped over the original, so saving edits the file in place.
    /// </summary>
    internal sealed class PdfViewerControl : UserControl
    {
        readonly WebView2 _browser = new WebView2();
        LocalContentServer _server;
        string _currentPath;
        TaskCompletionSource<bool> _saveCompletion;
        bool _reloadAfterSave = true;

        /// <summary>Colors and defaults of the annotation tools, read each time a PDF is loaded so edits to the settings apply to the next one.</summary>
        public static Func<PdfAnnotationSettings> Settings { get; set; }

        string _settingsScriptId;

        public PdfViewerControl() { Content = _browser; }

        static readonly System.Text.RegularExpressions.Regex HexColor = new System.Text.RegularExpressions.Regex("^#[0-9A-Fa-f]{6}$");

        /// <summary>
        /// Script that runs before pdf.js starts: it writes the highlight palette into pdf.js' own preferences and, once the editor manager
        /// exists, sets the default color and size of each tool (what the toolbar pickers show when a PDF opens).
        /// </summary>
        internal static string BuildSettingsScript(PdfAnnotationSettings s)
        {
            if (s == null) return null;

            var palette = (s.HighlightColors ?? new System.Collections.Generic.Dictionary<string, string>())
                .Where(p => !string.IsNullOrWhiteSpace(p.Key) && p.Key.IndexOfAny(new[] { '=', ',' }) < 0 && HexColor.IsMatch(p.Value ?? "")).ToList();
            var parts = new System.Collections.Generic.List<string>();
            var defaults = new System.Collections.Generic.List<string>();

            // Parameter ids of pdf.js: FREETEXT_SIZE 11, FREETEXT_COLOR 12, INK_COLOR 21, INK_THICKNESS 22, HIGHLIGHT_COLOR 31
            string Quote(string v) => "\"" + v + "\"";
            if (HexColor.IsMatch(s.HighlightDefault ?? "")) defaults.Add("[31," + Quote(s.HighlightDefault) + "]");
            else if (palette.Count > 0) defaults.Add("[31," + Quote(palette[0].Value) + "]");
            if (HexColor.IsMatch(s.InkColor ?? "")) defaults.Add("[21," + Quote(s.InkColor) + "]");
            if (s.InkThickness > 0) defaults.Add("[22," + Math.Min(s.InkThickness, 100) + "]");
            if (HexColor.IsMatch(s.TextColor ?? "")) defaults.Add("[12," + Quote(s.TextColor) + "]");
            if (s.TextSize > 0) defaults.Add("[11," + Math.Min(s.TextSize, 200) + "]");

            var colors = palette.Count == 0 ? null
                : string.Join(",", palette.Select(p => p.Key + "=" + p.Value)) +
                  ",yellow_HCM=#FFFFCC,green_HCM=#53FFBC,blue_HCM=#80EBFF,pink_HCM=#F6B8FF,red_HCM=#C50043"; // high-contrast variants keep pdf.js' own

            var script = new System.Text.StringBuilder("(() => {");
            // Colours of the app's own underline and strike-out tools (MarkToolsScript reads them)
            script.Append("window.__aqColors = { underline: ").Append(Quote(HexColor.IsMatch(s.UnderlineColor ?? "") ? s.UnderlineColor : "#1E66D0"))
                  .Append(", strike: ").Append(Quote(HexColor.IsMatch(s.StrikeOutColor ?? "") ? s.StrikeOutColor : "#D92B2B")).Append(" };");
            if (colors != null)
                script.Append("try { const k = 'pdfjs.preferences'; const p = JSON.parse(localStorage.getItem(k) || '{}'); p.highlightEditorColors = ")
                      .Append(Quote(colors)).Append("; localStorage.setItem(k, JSON.stringify(p)); } catch (e) {}");
            if (defaults.Count > 0)
                script.Append("const defaults = [").Append(string.Join(",", defaults)).Append("];")
                      .Append("const hook = () => { const app = window.PDFViewerApplication; if (!app || !app.eventBus) { setTimeout(hook, 20); return; }")
                      // The editor types register when the first page layer renders: defaults set earlier are lost. The toolbar only learns of them from this event.
                      .Append(" let mgr = null, done = false; app.eventBus.on('annotationeditoruimanager', e => { mgr = e.uiManager; done = false; });")
                      .Append(" app.eventBus.on('annotationeditorlayerrendered', () => { if (done || !mgr) return; done = true;")
                      .Append(" for (const [t, v] of defaults) { try { mgr.updateParams(t, v); } catch (x) {} }")
                      .Append(" app.eventBus.dispatch('annotationeditorparamschanged', { source: app, details: defaults }); }); };")
                      .Append("hook();");
            script.Append("})();");
            return script.ToString();
        }

        /// <summary>Lets go of the document (the control stays alive for the next one): blank page, nothing remembered.</summary>
        public void Clear()
        {
            _currentPath = null;
            if (_browser.CoreWebView2 != null) _browser.CoreWebView2.Navigate("about:blank");
        }

        /// <summary>Raised with the path of the PDF after its annotations were written to disk.</summary>
        public event Action<string> Saved;

        public string CurrentPath => _currentPath;

        /// <summary>The page being read and the page count, or (0, 0) when the document is not ready.</summary>
        public async Task<(int Page, int Total)> GetPageAsync()
        {
            if (_browser.CoreWebView2 == null) return (0, 0);
            var json = await _browser.CoreWebView2.ExecuteScriptAsync("(() => { const a = window.PDFViewerApplication; return a && a.pdfDocument ? (a.page + '/' + a.pagesCount) : ''; })()");
            var parts = (json ?? "").Trim('"').Split('/');
            int page, total;
            return parts.Length == 2 && int.TryParse(parts[0], out page) && int.TryParse(parts[1], out total) ? (page, total) : (0, 0);
        }

        /// <summary>Scrolls the open document to the page (1-based).</summary>
        public async Task GoToPageAsync(int page)
        {
            if (_browser.CoreWebView2 == null || page < 1) return;
            await _browser.CoreWebView2.ExecuteScriptAsync("if (window.PDFViewerApplication && PDFViewerApplication.pdfDocument) PDFViewerApplication.page = " + page + ";");
        }

        /// <param name="page">Page to open at; 0 or 1 = the first.</param>
        public async Task LoadAsync(string pdfPath, int page = 0)
        {
            await EnsureInitializedAsync();
            _currentPath = pdfPath;
            _server.SetDocument(await Task.Run(() => File.ReadAllBytes(pdfPath)));

            if (_settingsScriptId != null) { _browser.CoreWebView2.RemoveScriptToExecuteOnDocumentCreated(_settingsScriptId); _settingsScriptId = null; }
            var settingsScript = BuildSettingsScript(Settings?.Invoke());
            if (settingsScript != null) _settingsScriptId = await _browser.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(settingsScript);
            _browser.CoreWebView2.Navigate(LocalContentServer.BuildViewerUrl(null, page));
        }

        /// <summary>
        /// True when the document has edits that are not in the file on disk. annotationStorage.size is NOT a valid signal: pdf.js keeps
        /// saved annotations in the storage and only clears its "modified" flag, so size stays above zero after a successful save.
        /// </summary>
        public async Task<bool> HasUnsavedChangesAsync()
        {
            if (_browser.CoreWebView2 == null) return false;

            // An annotation still being edited (typed text, a just-drawn stroke) only reaches the storage when committed
            const string script =
                "(() => {" +
                "  const app = window.PDFViewerApplication;" +
                "  if (!app || !app.pdfDocument) return false;" +
                "  app.pdfViewer?._layerProperties?.annotationEditorUIManager?.endCurrentEditing();" +
                "  return !!(app._annotationStorageModified || app.pdfThumbnailViewer?.hasStructuralChanges?.() || app._mergedDocumentNeedsSaving === true || (window.__aqMarks && window.__aqMarks.length > 0));" +
                "})()";
            return await _browser.CoreWebView2.ExecuteScriptAsync(script) == "true";
        }

        /// <summary>Saves through pdf.js' own save, which arrives as a download committed by <see cref="CommitSave"/>.</summary>
        public async Task<bool> SaveAsync(bool reloadAfterSave)
        {
            if (_browser.CoreWebView2 == null) return false;

            _reloadAfterSave = reloadAfterSave;
            var completion = _saveCompletion = new TaskCompletionSource<bool>();
            try
            {
                await _browser.CoreWebView2.ExecuteScriptAsync("PDFViewerApplication.downloadOrSave()");
                var finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(60)));
                if (finished != completion.Task)
                {
                    AppLog.Warn("Anotar PDF: tiempo agotado esperando el PDF guardado de pdf.js");
                    return false;
                }
                return completion.Task.Result;
            }
            finally
            {
                _saveCompletion = null;
                _reloadAfterSave = true;
            }
        }

        /// <summary>Asks what to do with unsaved edits before the document is closed. False only when the user chose to keep editing (or saving failed).</summary>
        public async Task<bool> ResolveUnsavedChangesAsync(Window owner)
        {
            if (!await HasUnsavedChangesAsync()) return true;

            var answer = MessageBox.Show(owner, "Este PDF tiene cambios sin guardar.\n\nSí: guardarlos en el PDF\nNo: descartarlos\nCancelar: seguir editando",
                "Anaquel", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return false;
            if (answer == MessageBoxResult.No) return true;

            if (await SaveAsync(false)) return true;
            MessageBox.Show(owner, "No se pudo guardar el PDF. Los cambios siguen sin guardar.", "Anaquel", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        async Task EnsureInitializedAsync()
        {
            if (_server != null) return;

            var environment = await WebEnvironment.GetAsync();
            await _browser.EnsureCoreWebView2Async(environment);

            _server = new LocalContentServer(environment, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pdfjs"));
            _server.Attach(_browser.CoreWebView2);
            _browser.CoreWebView2.DownloadStarting += OnDownloadStarting;

            // pdf.js registers a beforeunload handler whenever it holds annotations. Without this, the reload after a save raises a
            // "leave site?" prompt that can cancel the navigation. Unsaved edits are handled before anything navigates away.
            _browser.CoreWebView2.ScriptDialogOpening += (_, e) =>
            {
                if (e.Kind == CoreWebView2ScriptDialogKind.Beforeunload) e.Accept();
            };
            _browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
            await _browser.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(HighlightFollowsTextScript);
            await _browser.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(MarkToolsScript);
        }

        /// <summary>
        /// Underline and strike-out buttons for the toolbar of pdf.js, which has no such tools. With text selected, a click records a mark (page, kind,
        /// colour and the quadrilaterals of the selected lines in PDF units) in <c>window.__aqMarks</c> and draws it over the page at once (an SVG per page,
        /// redrawn when the page is rendered again); saving writes them into the file as real /Underline and /StrikeOut annotations (<see cref="ApplyPendingMarksAsync"/>).
        /// The third button takes back the last mark made since the last save.
        /// </summary>
        const string MarkToolsScript =
            "(() => { if (location.pathname.indexOf('/pdfjs/') !== 0) return; window.__aqMarks = [];" +
            " const colorOf = kind => Object.assign({ underline: '#1e66d0', strike: '#d92b2b' }, window.__aqColors || {})[kind];" +
            " const app = () => window.PDFViewerApplication;" +
            " const toast = text => { let t = document.getElementById('aqToast'); if (!t) { t = document.createElement('div'); t.id = 'aqToast';" +
            "   t.style.cssText = 'position:fixed;top:56px;left:50%;transform:translateX(-50%);background:#323232;color:#fff;padding:7px 14px;border-radius:6px;font:13px Segoe UI,sans-serif;z-index:99999;transition:opacity .3s'; document.body.appendChild(t); }" +
            "   t.textContent = text; t.style.opacity = 1; clearTimeout(t._h); t._h = setTimeout(() => { t.style.opacity = 0; }, 2200); };" +
            // the rectangles of the text nodes of one page that the selection covers, one per run of text
            " const textRects = (layer, range) => { const out = []; const walker = document.createTreeWalker(layer, NodeFilter.SHOW_TEXT); let n;" +
            "   while ((n = walker.nextNode())) { if (!range.intersectsNode(n)) continue; const r = document.createRange(); r.selectNodeContents(n);" +
            "     if (n === range.startContainer) r.setStart(n, range.startOffset); if (n === range.endContainer) r.setEnd(n, range.endOffset); if (r.collapsed) continue;" +
            "     for (const c of r.getClientRects()) if (c.width > 0.5 && c.height > 0.5) out.push({ l: c.left, t: c.top, r: c.right, b: c.bottom }); } return out; };" +
            // runs on the same line are joined into one rectangle
            " const lines = rects => { rects.sort((a, b) => (a.t - b.t) || (a.l - b.l)); const out = [];" +
            "   for (const q of rects) { const last = out[out.length - 1]; const h = q.b - q.t;" +
            "     if (last && Math.min(last.b, q.b) - Math.max(last.t, q.t) > 0.6 * h && q.l - last.r < h) { last.r = Math.max(last.r, q.r); last.t = Math.min(last.t, q.t); last.b = Math.max(last.b, q.b); } else out.push({ l: q.l, t: q.t, r: q.r, b: q.b }); } return out; };" +
            " const draw = pageNumber => { const a = app(); const view = a && a.pdfViewer && a.pdfViewer.getPageView(pageNumber - 1); if (!view || !view.div || !view.viewport) return;" +
            "   const layer = view.div.querySelector('.textLayer'); if (!layer) return; const old = view.div.querySelector('.aqMarks'); if (old) old.remove();" +
            "   const mine = window.__aqMarks.filter(m => m.page === pageNumber); if (!mine.length) return; const vp = view.viewport; const ns = 'http://www.w3.org/2000/svg';" +
            "   const svg = document.createElementNS(ns, 'svg'); svg.setAttribute('class', 'aqMarks');" +
            "   svg.style.cssText = 'position:absolute;pointer-events:none;z-index:3;left:' + layer.offsetLeft + 'px;top:' + layer.offsetTop + 'px;width:' + layer.offsetWidth + 'px;height:' + layer.offsetHeight + 'px';" +
            "   for (const m of mine) for (const q of m.quads) {" +
            // quad = TL, TR, BL, BR in PDF units; an underline runs along BL→BR, a strike-out along the middle of the line
            "     const TL = vp.convertToViewportPoint(q[0], q[1]), TR = vp.convertToViewportPoint(q[2], q[3]), BL = vp.convertToViewportPoint(q[4], q[5]), BR = vp.convertToViewportPoint(q[6], q[7]);" +
            "     const from = m.kind === 'strike' ? [(TL[0] + BL[0]) / 2, (TL[1] + BL[1]) / 2] : BL; const to = m.kind === 'strike' ? [(TR[0] + BR[0]) / 2, (TR[1] + BR[1]) / 2] : BR;" +
            "     const line = document.createElementNS(ns, 'line'); line.setAttribute('x1', from[0]); line.setAttribute('y1', from[1]); line.setAttribute('x2', to[0]); line.setAttribute('y2', to[1]);" +
            "     line.setAttribute('stroke', m.color); line.setAttribute('stroke-width', '1.6'); svg.appendChild(line); }" +
            "   view.div.appendChild(svg); };" +
            " const refreshUndo = () => { const b = document.getElementById('aqMarkUndo'); if (b) b.classList.toggle('aqHidden', !window.__aqMarks.length); };" +
            " const addMark = kind => { const sel = getSelection(); if (!sel || sel.rangeCount === 0 || sel.isCollapsed) { toast('Selecciona primero el texto'); return; }" +
            "   const a = app(); const range = sel.getRangeAt(0); let added = 0;" +
            "   for (const page of document.querySelectorAll('.page[data-page-number]')) { const layer = page.querySelector('.textLayer'); if (!layer) continue;" +
            "     const number = parseInt(page.getAttribute('data-page-number'), 10); const view = a.pdfViewer.getPageView(number - 1); if (!view || !view.viewport) continue;" +
            "     const box = layer.getBoundingClientRect(); const found = lines(textRects(layer, range)); if (!found.length) continue; const vp = view.viewport;" +
            "     const quads = found.map(q => { const x1 = q.l - box.left, x2 = q.r - box.left, y1 = q.t - box.top, y2 = q.b - box.top;" +
            "       const tl = vp.convertToPdfPoint(x1, y1), tr = vp.convertToPdfPoint(x2, y1), bl = vp.convertToPdfPoint(x1, y2), br = vp.convertToPdfPoint(x2, y2);" +
            "       return [tl[0], tl[1], tr[0], tr[1], bl[0], bl[1], br[0], br[1]]; });" +
            "     window.__aqMarks.push({ page: number, kind: kind, color: colorOf(kind), quads: quads }); draw(number); added++; }" +
            "   if (!added) { toast('Selecciona texto del documento'); return; } sel.removeAllRanges(); refreshUndo(); toast((kind === 'strike' ? 'Tachado' : 'Subrayado') + ' añadido; se guarda con el PDF'); };" +
            " const undo = () => { const last = window.__aqMarks.pop(); if (last) draw(last.page); refreshUndo(); };" +
            " document.addEventListener('DOMContentLoaded', () => {" +
            // The viewer's policy refuses inline <style>: the styles are a file of its own origin
            "   if (!document.getElementById('aqCss')) { const l = document.createElement('link'); l.id = 'aqCss'; l.rel = 'stylesheet'; l.href = '/pdfjs/web/anaquel.css'; document.head.appendChild(l); }" +
            "   const host = document.getElementById('editorModeButtons'); if (!host || !host.parentNode) return;" +
            "   const make = (id, title, html, click) => { const b = document.createElement('button'); b.type = 'button'; b.id = id; b.className = 'toolbarButton aqMarkButton'; b.title = title; b.innerHTML = html;" +
            "     b.addEventListener('mousedown', e => e.preventDefault()); b.addEventListener('click', click); return b; };" + // mousedown is cancelled so the selection survives the click
            "   const group = document.createElement('div'); group.className = 'splitToolbarButton'; group.id = 'aqMarkButtons';" +
            "   group.appendChild(make('aqUnderline', 'Subrayar el texto seleccionado', '<span class=\"aqU\">U</span>', () => addMark('underline')));" +
            "   group.appendChild(make('aqStrike', 'Tachar el texto seleccionado', '<span class=\"aqS\">S</span>', () => addMark('strike')));" +
            "   group.appendChild(make('aqMarkUndo', 'Quitar el último subrayado o tachado (sin guardar)', '<span>&#8630;</span>', undo)); group.lastChild.classList.add('aqHidden');" +
            "   host.parentNode.insertBefore(group, host);" +
            "   const hook = () => { const a = app(); if (!a || !a.eventBus) { setTimeout(hook, 50); return; } a.eventBus.on('pagerendered', e => draw(e.pageNumber)); }; hook(); });" +
            "})();";

        /// <summary>
        /// pdf.js' highlighter has two modes: it follows the text when a drag starts on a word, but it paints a freehand marker (meant for images) when the
        /// drag starts anywhere else: between lines, in the margin, on the picture of a scanned page. A person highlighting a book wants the first one
        /// always, so a press that would start the freehand marker is let through to the browser instead, which starts a text selection there. With the pen
        /// the browser keeps only the word under it (the pen is handled like a finger), so the pen drags the selection itself, with touch scrolling
        /// switched off only while a pen is the pointer in use (the pen is seen hovering before it touches).
        /// </summary>
        const string HighlightFollowsTextScript =
            "(() => { if (location.pathname.indexOf('/pdfjs/') !== 0) return;" +
            " document.addEventListener('DOMContentLoaded', () => { if (!document.getElementById('aqCss')) { const l = document.createElement('link'); l.id = 'aqCss'; l.rel = 'stylesheet';" +
            "   l.href = '/pdfjs/web/anaquel.css'; document.head.appendChild(l); } });" + // the viewer's policy refuses inline <style>, so these rules come from a file
            " const root = document.documentElement;" +
            " const mark = e => root.classList.toggle('aq-pen', e.pointerType === 'pen');" +
            " for (const type of ['pointerover', 'pointermove', 'pointerdown']) document.addEventListener(type, mark, true);" +
            " const caret = (x, y) => { if (document.caretPositionFromPoint) { const p = document.caretPositionFromPoint(x, y); return p ? { node: p.offsetNode, off: p.offset } : null; }" +
            "   const r = document.caretRangeFromPoint && document.caretRangeFromPoint(x, y); return r ? { node: r.startContainer, off: r.startOffset } : null; };" +
            " let pen = null;" +
            " document.addEventListener('pointerdown', e => {" +
            "   const t = e.target; const layer = t && t.closest ? t.closest('.textLayer.highlighting') : null; if (!layer || e.button !== 0) return;" +
            "   const blank = t === layer || t.classList.contains('endOfContent') || t.classList.contains('textLayerImages') || t.classList.contains('textLayerImagePlaceholder') || t.getAttribute('role') === 'img';" +
            "   if (blank) e.stopPropagation();" + // pdf.js would start the freehand marker here; the default action (a text selection) stays
            "   if (e.pointerType === 'pen') { const c = caret(e.clientX, e.clientY); if (c && c.node) { pen = { id: e.pointerId, node: c.node, off: c.off };" +
            "     getSelection().setBaseAndExtent(c.node, c.off, c.node, c.off); } } }, true);" +
            " document.addEventListener('pointermove', e => { if (!pen || e.pointerId !== pen.id) return; const c = caret(e.clientX, e.clientY);" +
            "   if (c && c.node) getSelection().setBaseAndExtent(pen.node, pen.off, c.node, c.off); }, true);" +
            " const end = e => { if (pen && e.pointerId === pen.id) pen = null; };" +
            " document.addEventListener('pointerup', end, true); document.addEventListener('pointercancel', end, true);" +
            "})();";

        void OnDownloadStarting(object sender, CoreWebView2DownloadStartingEventArgs e)
        {
            var target = _currentPath;
            if (target == null) { e.Cancel = true; return; }

            var folder = Path.Combine(Config.Dir, "temp");
            Directory.CreateDirectory(folder);
            var temp = Path.Combine(folder, "annot-" + Guid.NewGuid().ToString("N") + ".pdf");
            e.ResultFilePath = temp;

            // Suppresses the browser download flyout: for the user this is a save, not a download
            e.Handled = true;

            var operation = e.DownloadOperation;
            operation.StateChanged += (_, __) =>
            {
                switch (operation.State)
                {
                    case CoreWebView2DownloadState.Completed:
                        CommitSave(temp, target);
                        break;
                    case CoreWebView2DownloadState.Interrupted:
                        AppLog.Warn("Anotar PDF: guardado interrumpido: " + operation.InterruptReason);
                        _saveCompletion?.TrySetResult(false);
                        break;
                }
            };
        }

        async void CommitSave(string temp, string target)
        {
            try
            {
                // Copy next to the target and replace it in one step: the original is never left half written
                var marks = await ApplyPendingMarksAsync(temp);
                var staging = Path.Combine(Path.GetDirectoryName(target), "~" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(temp, staging, true);
                    File.Replace(staging, target, null);
                }
                finally { if (File.Exists(staging)) File.Delete(staging); }
                TryDelete(temp);
                AppLog.Info("Anotar PDF: guardado " + target + (marks > 0 ? " (con " + marks + " subrayado(s) o tachado(s))" : ""));
                Saved?.Invoke(target);
            }
            catch (Exception ex)
            {
                _saveCompletion?.TrySetResult(false);
                AppLog.Error("Anotar PDF: no se pudo guardar " + target, ex);
                MessageBox.Show("No se pudieron guardar las anotaciones en:\n" + target + "\n\n" + ex.Message + "\n\nLa copia está en:\n" + temp,
                    "Anaquel", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // The file is on disk from here on: whatever happens next must not report the save as failed
            var reload = _reloadAfterSave;
            _saveCompletion?.TrySetResult(true);
            if (!reload) return;

            try
            {
                // Reloading from disk proves the save round-trips and resets pdf.js' modified tracking. Its beforeunload guard is
                // switched off first: unsaved state is already handled by this control.
                await _browser.CoreWebView2.ExecuteScriptAsync("if (window.PDFViewerApplication) PDFViewerApplication._hasChanges = () => false;");
                var position = await GetPageAsync(); // the reload must not send the reader back to the first page
                _server.SetDocument(await Task.Run(() => File.ReadAllBytes(target)));
                _browser.CoreWebView2.Navigate(LocalContentServer.BuildViewerUrl(null, position.Page));
            }
            catch (Exception ex)
            {
                AppLog.Warn("Anotar PDF: guardado, pero no se pudo recargar el visor", ex);
            }
        }

        /// <summary>
        /// The underlines and strike-outs the person made since the last save live in the page (<c>window.__aqMarks</c>); they are written into the file pdf.js
        /// just produced as real annotations. A failure is reported but does not lose the rest of the save.
        /// </summary>
        async Task<int> ApplyPendingMarksAsync(string pdfPath)
        {
            try
            {
                if (_browser.CoreWebView2 == null) return 0;
                var raw = await _browser.CoreWebView2.ExecuteScriptAsync("JSON.stringify(window.__aqMarks || [])");
                var json = System.Text.Json.JsonSerializer.Deserialize<string>(raw);
                if (string.IsNullOrEmpty(json) || json == "[]") return 0;
                var marks = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.List<Anaquel.Search.PdfMark>>(json,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                return await Task.Run(() => Anaquel.Search.PdfMarks.Apply(pdfPath, marks));
            }
            catch (Exception ex)
            {
                AppLog.Error("Anotar PDF: no se pudieron añadir los subrayados y tachados", ex);
                MessageBox.Show("El PDF se guardó, pero no se pudieron añadir los subrayados y tachados:\n" + ex.Message, "Anaquel", MessageBoxButton.OK, MessageBoxImage.Warning);
                return 0;
            }
        }

        static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { } // left for later
        }
    }
}
