using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Anaquel
{
    /// <summary>
    /// Feed reader keys, from the list and from the article preview (the cheat sheet is the "?" button of the feed bar):
    /// J next, K previous, G first, Shift+G last, Space page down (and next at the end), W full article, F favorite copy (HTML), P PDF,
    /// M read/unread, Shift+A mark the whole feed read, O original in the browser, S summarise, T translate, R refresh.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>Key names the preview script reports: the letter as typed (Shift makes "G" and "A") or "space".</summary>
        static string FeedKeyName(KeyEventArgs e)
        {
            var shift = Keyboard.Modifiers == ModifierKeys.Shift;
            // Shift (or Caps Lock) must not disable the letters; only G and A mean something different with Shift
            if (Keyboard.Modifiers != ModifierKeys.None && !shift) return null;
            switch (e.Key)
            {
                case Key.J: return "j";
                case Key.K: return "k";
                case Key.W: return "w";
                case Key.F: return "f";
                case Key.P: return "p";
                case Key.M: return "m";
                case Key.O: return "o";
                case Key.S: return "s";
                case Key.T: return "t";
                case Key.R: return "r";
                case Key.G: return shift ? "G" : "g";
                case Key.A: return shift ? "A" : null;
                case Key.Space: return "space";
                default: return null;
            }
        }

        void InitFeedKeys()
        {
            PreviewKeyDown += (_, e) =>
            {
                if (e.Handled || TypingInATextField() || FeedPanel.Visibility != Visibility.Visible) return;
                var key = FeedKeyName(e);
                if (key != null && HandleFeedKey(key)) e.Handled = true;
            };
            FeedHelpButton.Click += (_, __) => FeedKeysHelpWindow.ShowSingle(this);
            Loaded += (_, __) => HookPreviewKeys();
        }

        /// <summary>
        /// The browser that shows the article keeps the keyboard while it has the focus (and plain letters do not reach WPF nor the accelerator event),
        /// so a small script runs in every page of the preview and reports the feed keys. It is injected by the browser itself: the pages stay script-free.
        /// </summary>
        async void HookPreviewKeys()
        {
            try
            {
                await Preview.EnsureCoreWebView2Async(await WebEnvironment.GetAsync());
                await Preview.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                    "document.addEventListener('keydown', e => {" +
                    " if (e.ctrlKey && e.altKey && !e.metaKey && e.key.toLowerCase() === 'i') {" +
                    "   e.preventDefault(); const s = String(window.getSelection()); if (s.trim()) window.chrome.webview.postMessage('setname:' + s); return; }" +
                    " if (e.ctrlKey && e.shiftKey && !e.altKey && !e.metaKey && e.key.toLowerCase() === 'i') { e.preventDefault(); window.chrome.webview.postMessage('gotoinbox'); return; }" +
                    " if (e.ctrlKey || e.altKey || e.metaKey) return;" +
                    " const t = e.target; if (t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;" +
                    " let k = null;" +
                    " const l = e.key.length === 1 ? e.key.toLowerCase() : '';" +
                    " if (e.key === ' ') k = 'space';" +
                    " else if (l === 'g' || l === 'a') { k = e.shiftKey ? l.toUpperCase() : (l === 'g' ? 'g' : null); }" +
                    " else if (l && 'jkwfpmostr'.indexOf(l) >= 0) k = l;" +
                    " if (k) { e.preventDefault(); window.chrome.webview.postMessage('feedkey:' + k); }" +
                    "}, true);");
                await Preview.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(PdfPreviewScript);
                await Preview.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(MarkdownReadingScript);
                await Preview.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(ContentsScript);
                Preview.CoreWebView2.WebMessageReceived += (_, e) =>
                {
                    string message;
                    try { message = e.TryGetWebMessageAsString(); } catch (ArgumentException) { return; }
                    if (message == "gotoinbox") { GoTo(Config.InboxPath); return; }
                    if (message != null && message.StartsWith("setname:")) { SetNameFromSelection(message.Substring("setname:".Length)); return; }
                    if (HandlePageMessage(message)) return;
                    if (HandleMarkdownPositionMessage(message)) return;
                    if (HandleMatchMessage(message)) return;
                    if (message == null || !message.StartsWith("feedkey:") || FeedPanel.Visibility != Visibility.Visible) return;
                    HandleFeedKey(message.Substring("feedkey:".Length));
                };
            }
            catch (Exception ex) { App.Log("HookPreviewKeys", ex); }
        }

        bool TypingInATextField()
        {
            var focused = Keyboard.FocusedElement as DependencyObject;
            return focused is TextBoxBase || (focused is ComboBox box && box.IsEditable) || focused is PasswordBox;
        }

        /// <summary>True when the key was a feed key and was used.</summary>
        bool HandleFeedKey(string key)
        {
            if (FeedPanel.Visibility != Visibility.Visible) return false;

            // These work even with nothing in the list (everything read and hidden, a feed that failed)
            if (key == "r") { var refresh = LoadFeedAsync(true); return true; }
            if (key == "A") { var all = MarkCurrentFeedReadAsync(); return true; }

            if (FeedList.Items.Count == 0) return false;
            var item = SelectedFeedItem;
            switch (key)
            {
                case "j": ReadAndMove(1); return true;
                case "k": MoveFeedSelection(-1); return true;
                case "g": SelectFeedAt(0); return true;
                case "G": SelectFeedAt(FeedList.Items.Count - 1); return true;
                case "space": var page = PageDownOrNextAsync(); return true;
                case "w": if (item == null) return false; var full = ToggleFullArticleAsync(); return true;
                case "f": if (item == null) return false; var favorite = SaveFeedFavoriteAsync(); return true;
                case "p": if (item == null) return false; var pdf = CreateFeedPdfAsync(); return true;
                case "m": if (item == null) return false; ToggleFeedRead(); return true;
                case "o": if (item == null) return false; OpenFeedLink(); return true;
                case "s": if (item == null) return false; OpenSummary(); return true;
                case "t": if (item == null) return false; var translate = ToggleTranslationAsync(); return true;
                default: return false;
            }
        }

        /// <summary>Next entry; with «marcar como leída al pasar» the one being left is marked read first.</summary>
        void ReadAndMove(int delta)
        {
            var item = SelectedFeedItem;
            // Also the last entry: there is nowhere to go, but reading it and pressing J still means "done with this one"
            if (delta > 0 && _config.FeedAutoReadOnNext && item != null && !item.IsRead)
            {
                MarkFeedItemRead(item);
                if (FeedList.SelectedIndex >= FeedList.Items.Count - 1) FeedStatus.Text = "Última entrada marcada como leída.";
            }
            MoveFeedSelection(delta);
        }

        void MarkFeedItemRead(FeedItem item)
        {
            item.IsRead = true;
            _feeds.ReadState.MarkRead(item.Entry.Id);
            _feeds.SaveReadState();
            UpdateUnreadSuffixes();
        }

        void MoveFeedSelection(int delta)
        {
            var next = Math.Max(0, Math.Min(FeedList.Items.Count - 1, (FeedList.SelectedIndex < 0 ? (delta > 0 ? -1 : FeedList.Items.Count) : FeedList.SelectedIndex) + delta));
            SelectFeedAt(next);
        }

        void SelectFeedAt(int index)
        {
            if (index < 0 || index >= FeedList.Items.Count || index == FeedList.SelectedIndex) return;
            FeedList.SelectedIndex = index;
            FeedList.ScrollIntoView(FeedList.SelectedItem);
        }

        /// <summary>Space: a page down in the article; when it is already at the end, the next entry.</summary>
        async System.Threading.Tasks.Task PageDownOrNextAsync()
        {
            if (Preview.CoreWebView2 == null) { ReadAndMove(1); return; }
            var atEnd = await Preview.CoreWebView2.ExecuteScriptAsync(
                "(() => { const e = document.scrollingElement || document.documentElement; const end = e.scrollTop + e.clientHeight >= e.scrollHeight - 2;" +
                " if (!end) window.scrollBy(0, Math.round(window.innerHeight * 0.9)); return end; })()");
            if (atEnd == "true") ReadAndMove(1);
        }

        /// <summary>Shift+A: every entry of the open feed (or of all of them) is marked read.</summary>
        async System.Threading.Tasks.Task MarkCurrentFeedReadAsync()
        {
            var node = _feedNode;
            if (node == null) return;
            var sources = node.IsFeedRoot ? _config.FeedSources.ToList() : new System.Collections.Generic.List<Anaquel.Feeds.FeedSource> { node.Feed };
            await MarkFeedsReadAsync(sources);
            ApplyFeedFilter();
        }
    }
}
