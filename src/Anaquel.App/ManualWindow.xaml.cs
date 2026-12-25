using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Anaquel.Feeds;

namespace Anaquel
{
    /// <summary>
    /// The user manual (docs/MANUAL.md, embedded in the program so it always matches the version) in its own window, with a search box that marks every
    /// match and steps through them. The manual page has no scripts of its own (MarkdownView's policy); the marking is done from here.
    /// </summary>
    internal sealed partial class ManualWindow : Window
    {

        const string HitCss = "mark.aq-hit { background: #ffe066; color: #000; } mark.aq-cur { background: #ff9f1a; outline: 2px solid #ff9f1a; }";

        readonly DispatcherTimer _typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };

        public ManualWindow()
        {
            InitializeComponent();
            Loaded += async (_, __) => await LoadAsync();
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; } };
            _typing.Tick += async (_, __) => { _typing.Stop(); await SearchAsync(0); };
            SearchBox.TextChanged += (_, __) => { _typing.Stop(); _typing.Start(); };
            SearchBox.KeyDown += async (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                _typing.Stop();
                await SearchAsync((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
            };
            NextButton.Click += async (_, __) => await SearchAsync(1);
            PrevButton.Click += async (_, __) => await SearchAsync(-1);
        }

        static string ReadManual()
        {
            using (var stream = typeof(ManualWindow).Assembly.GetManifestResourceStream("Manual.md"))
            {
                if (stream == null) return "# Manual\n\nEste programa no lleva el manual incluido.";
                using (var reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
            }
        }

        async Task LoadAsync()
        {
            try
            {
                await Viewer.EnsureCoreWebView2Async(await WebEnvironment.GetAsync());
                Viewer.CoreWebView2.NewWindowRequested += OnNewWindow;
                Viewer.CoreWebView2.NavigationStarting += (s, e) =>
                {
                    // Links to other pages open in the browser; the manual's own index links scroll (handled in NewWindowRequested, as the page targets _blank)
                    if (e.IsUserInitiated && e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; Open(e.Uri); }
                };
                // The sanitiser drops the headings' ids, which the index links need: give them GitHub-style ones (lower case, no punctuation, hyphens)
                Viewer.CoreWebView2.NavigationCompleted += async (s, e) =>
                    await Viewer.CoreWebView2.ExecuteScriptAsync(
                        "document.querySelectorAll('h1,h2,h3,h4').forEach(function(h){h.id=h.textContent.trim().toLowerCase().replace(/[^\\p{L}\\p{N} \\-]/gu,'').replace(/ /g,'-');});");
                var css = MarkdownView.DefaultCss + "\n" + HitCss + "\nbody { max-width: 860px; margin: 0 auto; }";
                Viewer.NavigateToString(MarkdownView.ToPage(ReadManual(), "Manual de Anaquel", css));
                SearchBox.Focus();
            }
            catch (Exception ex)
            {
                App.Log("ManualWindow.Load", ex);
                MessageBox.Show(this, "No se pudo mostrar el manual:\n" + ex.Message, "Anaquel", MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
            }
        }

        void OnNewWindow(object sender, Microsoft.Web.WebView2.Core.CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
            var hash = e.Uri.IndexOf('#');
            if (e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase) && hash < 0) { Open(e.Uri); return; }
            if (hash >= 0)
            {
                var id = Uri.UnescapeDataString(e.Uri.Substring(hash + 1));
                var quoted = "'" + id.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
                var ignored = Viewer.CoreWebView2.ExecuteScriptAsync("var t=document.getElementById(" + quoted + ");if(t)t.scrollIntoView();");
            }
        }

        static void Open(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { App.Log("ManualWindow.Open " + url, ex); }
        }

        async Task SearchAsync(int step)
        {
            if (Viewer.CoreWebView2 == null) return;
            var term = SearchBox.Text.Trim();
            var quoted = "\"" + term.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            try
            {
                var answer = await Viewer.CoreWebView2.ExecuteScriptAsync(PreviewFind.Script + "(" + quoted + "," + step + ")");
                var text = answer.Trim('"');
                CountText.Text = term.Length == 0 ? "" : text == "0/0" ? "Sin coincidencias" : text.Replace("/", " de ");
            }
            catch (Exception ex) { App.Log("ManualWindow.Search", ex); }
        }
    }
}
