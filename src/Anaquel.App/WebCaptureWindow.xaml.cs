using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Anaquel
{
    /// <summary>Asks for a web address and what to keep (PDF, Markdown); the work is done by the main window.</summary>
    internal sealed partial class WebCaptureWindow : Window
    {
        readonly Func<string, bool, bool, IProgress<string>, CancellationToken, Task<string>> _capture;
        CancellationTokenSource _cts;

        public WebCaptureWindow(Func<string, bool, bool, IProgress<string>, CancellationToken, Task<string>> capture)
        {
            InitializeComponent();
            _capture = capture;

            try
            {
                // An address already on the clipboard is the usual case: fill it in
                var clip = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
                if (clip.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || clip.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) UrlBox.Text = clip.Split('\n')[0].Trim();
            }
            catch (Exception) { } // the clipboard can be busy

            CaptureButton.Click += async (_, __) => await RunAsync();
            CloseButton.Click += (_, __) => Close(); // a window shown without ShowDialog is not closed by IsCancel (nor by Esc)
            Closing += (_, __) => _cts?.Cancel();
            Loaded += (_, __) => { UrlBox.Focus(); UrlBox.SelectAll(); };
        }

        async Task RunAsync()
        {
            if (_cts != null) { _cts.Cancel(); return; } // while it runs, the button cancels

            var url = UrlBox.Text.Trim();
            if (!(Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))) { StatusText.Text = "Escribe una dirección que empiece por http:// o https://."; return; }
            if (PdfBox.IsChecked != true && MarkdownBox.IsChecked != true) { StatusText.Text = "Marca PDF, Markdown o los dos."; return; }

            _cts = new CancellationTokenSource();
            CaptureButton.Content = "Cancelar";
            Progress.Visibility = Visibility.Visible;
            UrlBox.IsEnabled = PdfBox.IsEnabled = MarkdownBox.IsEnabled = false;
            var saved = false;
            try
            {
                StatusText.Text = await _capture(url, PdfBox.IsChecked == true, MarkdownBox.IsChecked == true, new Progress<string>(m => StatusText.Text = m), _cts.Token);
                saved = true;
            }
            catch (OperationCanceledException) { StatusText.Text = "Cancelado."; }
            catch (Exception ex)
            {
                AppLog.Warn("Capturar web " + url + ": " + ex.Message);
                StatusText.Text = "No se pudo guardar la página: " + ex.Message;
            }
            finally
            {
                _cts.Dispose();
                _cts = null;
                CaptureButton.Content = "Guardar";
                Progress.Visibility = Visibility.Collapsed;
                UrlBox.IsEnabled = PdfBox.IsEnabled = MarkdownBox.IsEnabled = true;
            }

            // Done: the main window's status line says what was saved. A failure keeps the window open, with the reason, to correct the address and try again.
            if (saved) Close();
        }
    }
}
