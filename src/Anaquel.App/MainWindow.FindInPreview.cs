using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace Anaquel
{
    /// <summary>
    /// A search box for the document in view (Markdown, text, web pages, ePub, texts extracted from Office files…), also while it is being edited. In reading mode
    /// the page is marked from here (the previews have no scripts of their own): every match is highlighted, ignoring case and accents, and Intro / F3 step
    /// through them. In editing mode the matches are selected in the text box. PDFs have the search of their own viewer.
    /// </summary>
    internal static class PreviewFind
    {
        /// <summary>Marks every match of <c>term</c> and moves to the next (1), previous (-1) or current (0) one; returns «n/total». Styles go inline (CSSOM) because the pages forbid style elements.</summary>
        public const string Script = @"
(function (term, step) {
  var hit = 'aq-hit', normal = '#ffe066', current = '#ff9f1a';
  function fold(s) { var o = ''; for (var i = 0; i < s.length; i++) { o += s[i].normalize('NFD')[0].toLowerCase(); } return o; }
  function paint(m, on) { m.style.background = on ? current : normal; m.style.color = '#000'; m.style.outline = on ? '2px solid ' + current : 'none'; }
  if (window.__aqFindTerm !== term) {
    document.querySelectorAll('mark.' + hit).forEach(function (m) { var p = m.parentNode; p.replaceChild(document.createTextNode(m.textContent), m); p.normalize(); });
    window.__aqFindTerm = term; window.__aqFindIdx = -1;
    var needle = fold(term);
    if (needle.length > 0) {
      var walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT), nodes = [], n;
      while ((n = walker.nextNode())) { var tag = n.parentNode && n.parentNode.nodeName; if (tag !== 'SCRIPT' && tag !== 'STYLE') nodes.push(n); }
      nodes.forEach(function (node) {
        var text = node.nodeValue, hay = fold(text), at = hay.indexOf(needle);
        if (at < 0) return;
        var frag = document.createDocumentFragment(), last = 0;
        while (at >= 0) {
          frag.appendChild(document.createTextNode(text.substring(last, at)));
          var mark = document.createElement('mark'); mark.className = hit; mark.textContent = text.substring(at, at + needle.length); paint(mark, false); frag.appendChild(mark);
          last = at + needle.length; at = hay.indexOf(needle, last);
        }
        frag.appendChild(document.createTextNode(text.substring(last)));
        node.parentNode.replaceChild(frag, node);
      });
    }
  }
  var marks = document.querySelectorAll('mark.' + hit);
  if (marks.length === 0) return '0/0';
  if (window.__aqFindIdx >= 0 && window.__aqFindIdx < marks.length) paint(marks[window.__aqFindIdx], false);
  window.__aqFindIdx = step === 0 ? Math.max(0, window.__aqFindIdx) : (window.__aqFindIdx + step + marks.length) % marks.length;
  var m = marks[window.__aqFindIdx]; paint(m, true); m.scrollIntoView({ block: 'center' });
  return (window.__aqFindIdx + 1) + '/' + marks.length;
})";
    }

    public partial class MainWindow
    {
        static readonly HashSet<string> PlainTextTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".txt", ".log", ".json", ".xml", ".csv" };

        bool _findable; // the document in view can be searched
        bool _findOpen; // the box is dropped down

        readonly DispatcherTimer _findTyping = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };

        void InitFindInPreview()
        {
            TextEditor.IsInactiveSelectionHighlightEnabled = true; // the match stays visible while the focus is in the search box
            RtfEditor.IsInactiveSelectionHighlightEnabled = true;
            _findTyping.Tick += async (_, __) => { _findTyping.Stop(); await FindAsync(0); };
            FindToggleButton.Click += (_, __) => SetFindOpen(!_findOpen);
            FindOnlyButton.Click += (_, __) => SetFindOpen(!_findOpen);
            FindBox.TextChanged += (_, __) => { _findTyping.Stop(); _findTyping.Start(); };
            FindBox.KeyDown += async (_, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; _findTyping.Stop(); await FindAsync(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); }
                else if (e.Key == Key.Escape) { e.Handled = true; if (FindBox.Text.Length > 0) FindBox.Text = ""; else SetFindOpen(false); } // first Esc clears, the next one puts the box away
            };
            FindNextButton.Click += async (_, __) => await FindAsync(1);
            FindPrevButton.Click += async (_, __) => await FindAsync(-1);
            PreviewKeyDown += async (_, e) =>
            {
                if (!_findable) return;
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; SetFindOpen(true); }
                else if (e.Key == Key.F3 && ResultsPanel.Visibility != Visibility.Visible) { e.Handled = true; await FindAsync(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); }
            };
        }

        /// <summary>Drops the search box down under the «Buscar» button (and puts the cursor in it), or puts it away; putting it away also clears what was marked.</summary>
        void SetFindOpen(bool open)
        {
            if (open && !_findable) return;
            _findOpen = open;
            ShowFindBox();
            if (open) { FindBox.Focus(); FindBox.SelectAll(); }
            else if (FindBox.Text.Length > 0) FindBox.Text = ""; // an empty term removes the marks
            FindCountText.Text = "";
        }

        void ShowFindBox() => FindBar.Visibility = _findable && _findOpen ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>A document whose preview is a page of text the bar can search (everything but PDFs and pictures).</summary>
        bool IsFindable(string file)
        {
            if (file == null) return false;
            var ext = Path.GetExtension(file);
            if (string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase) || IsHtmlFile(file) || IsEpub(file)) return true;
            if (PlainTextTypes.Contains(ext)) return true; // shown by the browser's own text viewer, which is an ordinary page
            return !Previewable.Contains(ext) && _index.Extractors.TryGet(ext, out var extractor);
        }

        /// <summary>
        /// The «Buscar» button sits in the reading/editing bar when that bar is showing (text and RTF of the Inbox); other documents get a line of their own
        /// with just the button, so no bar is added when one is already there. The box itself only takes room while it is open.
        /// </summary>
        void UpdateFindBar(string file)
        {
            _findable = IsEditing || IsFindable(file);
            FindToggleButton.Visibility = _findable ? Visibility.Visible : Visibility.Collapsed;
            FindOnlyBar.Visibility = _findable && EditBar.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
            ShowFindBox();
            if (!_findable) FindCountText.Text = "";
        }

        /// <summary>A new document finished loading: if something is being searched for, mark it there too.</summary>
        void OnPreviewLoadedForFind()
        {
            if (_findable && _findOpen && !IsEditing && FindBox.Text.Trim().Length > 0) { var ignored = FindAsync(0); }
        }

        async Task FindAsync(int step)
        {
            if (!_findable) return;
            var term = FindBox.Text.Trim(); // empty while the box is away: that clears the marks
            try
            {
                if (IsEditing) FindInEditor(term, step);
                else await FindInPageAsync(term, step);
            }
            catch (Exception ex) { App.Log("FindInPreview", ex); }
        }

        async Task FindInPageAsync(string term, int step)
        {
            if (Preview.CoreWebView2 == null) return;
            var quoted = "\"" + term.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            var answer = (await Preview.CoreWebView2.ExecuteScriptAsync(PreviewFind.Script + "(" + quoted + "," + step + ")")).Trim('"');
            FindCountText.Text = term.Length == 0 ? "" : answer == "0/0" ? "Sin coincidencias" : answer.Replace("/", " de ");
        }

        // ---- editing: the matches are selected in the text box ----

        void FindInEditor(string term, int step)
        {
            if (term.Length == 0) { FindCountText.Text = ""; return; }
            if (_editRtf) FindInRtf(term, step); else FindInText(term, step);
        }

        void FindInText(string term, int step)
        {
            var text = TextEditor.Text;
            var compare = CultureInfo.CurrentCulture.CompareInfo;
            const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            var starts = new List<int>();
            for (var at = compare.IndexOf(text, term, 0, options); at >= 0; at = at + term.Length < text.Length ? compare.IndexOf(text, term, at + term.Length, options) : -1) starts.Add(at);
            if (starts.Count == 0) { FindCountText.Text = "Sin coincidencias"; return; }

            var selectionStart = TextEditor.SelectionStart;
            var selectionEnd = selectionStart + TextEditor.SelectionLength;
            int index;
            if (step < 0) { index = starts.FindLastIndex(s => s < selectionStart); if (index < 0) index = starts.Count - 1; }
            else { index = starts.FindIndex(s => s >= (step > 0 ? selectionEnd : selectionStart)); if (index < 0) index = 0; }

            TextEditor.Select(starts[index], term.Length);
            TextEditor.ScrollToLine(TextEditor.GetLineIndexFromCharacterIndex(starts[index]));
            FindCountText.Text = (index + 1) + " de " + starts.Count;
        }

        void FindInRtf(string term, int step)
        {
            // A match inside one run of text (formatting changes split words, which this does not join)
            var found = new List<TextRange>();
            for (var p = RtfEditor.Document.ContentStart; p != null; p = p.GetNextContextPosition(LogicalDirection.Forward))
            {
                if (p.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text) continue;
                var run = p.GetTextInRun(LogicalDirection.Forward);
                for (var at = run.IndexOf(term, StringComparison.CurrentCultureIgnoreCase); at >= 0; at = run.IndexOf(term, at + term.Length, StringComparison.CurrentCultureIgnoreCase))
                {
                    var start = p.GetPositionAtOffset(at);
                    var end = start?.GetPositionAtOffset(term.Length);
                    if (start != null && end != null) found.Add(new TextRange(start, end));
                }
            }
            if (found.Count == 0) { FindCountText.Text = "Sin coincidencias"; return; }

            var selection = RtfEditor.Selection;
            int index;
            if (step < 0) { index = found.FindLastIndex(r => r.Start.CompareTo(selection.Start) < 0); if (index < 0) index = found.Count - 1; }
            else { index = found.FindIndex(r => r.Start.CompareTo(step > 0 ? selection.End : selection.Start) >= 0); if (index < 0) index = 0; }

            RtfEditor.Selection.Select(found[index].Start, found[index].End);
            found[index].Start.Paragraph?.BringIntoView();
            FindCountText.Text = (index + 1) + " de " + found.Count;
        }
    }
}
