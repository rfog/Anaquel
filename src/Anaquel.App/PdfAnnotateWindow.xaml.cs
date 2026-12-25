using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Anaquel
{
    /// <summary>The PDF with pdf.js: annotations (text, drawing, highlight), search, and saving into the same file.</summary>
    internal partial class PdfAnnotateWindow : Window
    {
        readonly string _pdfPath;
        readonly int _startPage;
        readonly Action<string> _summarize;
        readonly Action<string> _saved;
        bool _closeConfirmed;

        public string PdfPath => _pdfPath;

        public PdfAnnotateWindow(string pdfPath, Action<string> summarize, Action<string> saved, int startPage = 0)
        {
            _startPage = startPage;
            _pdfPath = pdfPath;
            _summarize = summarize;
            _saved = saved;
            InitializeComponent();

            Title = Path.GetFileName(pdfPath) + " — Anotar PDF";
            FileLabel.Text = Path.GetFileName(pdfPath);
            Loaded += OnLoaded;
            Closing += OnClosing;
            Viewer.Saved += path =>
            {
                FileLabel.Text = Path.GetFileName(_pdfPath) + "  (guardado " + DateTime.Now.ToString("HH:mm:ss") + ")";
                _saved?.Invoke(path);
            };
            SummarizeButton.Click += (_, __) => _summarize?.Invoke(_pdfPath);
            RevealButton.Click += (_, __) => Process.Start("explorer.exe", "/select,\"" + _pdfPath + "\"");
            OpenExternalButton.Click += (_, __) => Process.Start(new ProcessStartInfo(_pdfPath) { UseShellExecute = true });
        }

        public System.Threading.Tasks.Task GoToPageAsync(int page) => Viewer.GoToPageAsync(page);

        async void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                var started = Stopwatch.StartNew();
                await Viewer.LoadAsync(_pdfPath, _startPage > 0 ? _startPage : PdfPositions.PageFor(_pdfPath)); // an Inbox PDF resumes where it was left
                AppLog.Info("Anotar PDF: abierto " + _pdfPath + " (" + started.ElapsedMilliseconds + " ms hasta empezar a mostrarlo)");
            }
            catch (Exception ex)
            {
                AppLog.Error("Anotar PDF: no se pudo abrir " + _pdfPath, ex);
                MessageBox.Show(this, "No se pudo abrir el PDF:\n" + ex.Message, "Anaquel", MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
            }
        }

        async void OnClosing(object sender, CancelEventArgs e)
        {
            if (_closeConfirmed) return;

            // Closing must be cancelled synchronously; the async check re-issues Close once it knows the answer
            e.Cancel = true;

            // Yield first: a synchronous completion would otherwise call Close() from inside the Closing event
            await System.Windows.Threading.Dispatcher.Yield();
            if (!await Viewer.ResolveUnsavedChangesAsync(this)) return;

            try
            {
                var position = await Viewer.GetPageAsync();
                if (position.Page > 0 && File.Exists(_pdfPath)) PdfPositions.Remember(_pdfPath, position.Page, position.Total);
            }
            catch (Exception ex) { AppLog.Warn("Anotar PDF: no se pudo guardar la página de lectura: " + ex.Message); }

            _closeConfirmed = true;
            Close();
        }
    }
}
