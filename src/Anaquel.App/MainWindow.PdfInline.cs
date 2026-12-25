using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using MaterialDesignThemes.Wpf;

namespace Anaquel
{
    /// <summary>
    /// «Anotar» in the preview: the pdf.js viewer of the annotation window (<see cref="PdfViewerControl"/>: same bar, same saving into the file, same
    /// unsaved-changes check) shown over the preview pane when asked for, and put away again afterwards. Like the text editor, it keeps its file while the
    /// folder is browsed; picking another file to preview, opening search results or a feed, or leaving the program asks about unsaved changes first.
    /// </summary>
    public partial class MainWindow
    {
        bool _annotating;
        string _annotPath;

        void InitInlineAnnotation()
        {
            InlineAnnotateButton.Click += async (_, __) => await ToggleInlineAnnotationAsync();
            InlineWindowButton.Click += async (_, __) =>
            {
                var file = _annotating ? _annotPath : _lastPreview;
                if (file == null) return;
                if (_annotating && !await LeaveAnnotatingAsync()) return; // one editor per PDF: the window takes over
                OpenPdfInAnnotator(file, 0);
            };
            InlineViewer.Saved += OnPdfSaved;
        }

        static bool IsPdfFile(string file) => file != null && string.Equals(Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase);

        /// <summary>The bar over the preview is for a single PDF; while annotating it stays for the file being annotated.</summary>
        void UpdatePdfBar(string file)
        {
            if (_annotating) return;
            PdfBar.Visibility = IsPdfFile(file) ? Visibility.Visible : Visibility.Collapsed;
            SetInlineButton(false);
        }

        void SetInlineButton(bool annotating)
        {
            InlineAnnotateIcon.Kind = annotating ? PackIconKind.CheckBold : PackIconKind.FileEditOutline;
            InlineAnnotateText.Text = annotating ? "Terminar" : "Anotar";
            InlineAnnotateButton.ToolTip = annotating
                ? "Dejar de anotar y volver a la vista previa (pregunta si hay cambios sin guardar)"
                : "Anotar este PDF aquí mismo: aparece la barra de anotaciones (resaltar, subrayar, tachar, texto, dibujo) y se guarda en el propio PDF";
            InlineStateText.Text = annotating ? "Anotando: los cambios se guardan en el PDF con el botón de guardar de la barra." : "";
        }

        async Task ToggleInlineAnnotationAsync()
        {
            if (_annotating) { await LeaveAnnotatingAsync(); return; }

            var file = _lastPreview;
            if (!IsPdfFile(file) || !File.Exists(file) || IsEditing) return;
            if (_pdfWindows.TryGetValue(file, out var open)) { open.Activate(); return; } // already being annotated in its window

            if (new FileInfo(file).Length > MaxPdfInViewerBytes)
            {
                Status.Text = "El PDF es demasiado grande para anotarlo aquí: se abre en la ventana de anotar.";
                OpenPdfInAnnotator(file, 0);
                return;
            }

            try
            {
                // Resume on the page being read: pdf.js reports it for Inbox PDFs; otherwise the remembered one (or the first)
                var page = _positionPdf == file && _positionPage > 0 ? _positionPage : PdfPositions.PageFor(file);
                FlushPdfPosition();
                _annotating = true;
                _annotPath = file;
                SetInlineButton(true);
                Preview.Visibility = Visibility.Collapsed; // a WebView2 is a native window: it is hidden, not covered
                if (Preview.CoreWebView2 != null) Preview.CoreWebView2.NavigateToString("");
                InlineViewer.Visibility = Visibility.Visible;
                await InlineViewer.LoadAsync(file, page);
                AppLog.Info("Anotar en la vista previa: " + file);
            }
            catch (Exception ex)
            {
                App.Log("InlineAnnotate " + file, ex);
                Status.Text = "No se pudo abrir el visor de anotaciones: " + ex.Message;
                await ShowPreviewAgainAsync();
            }
        }

        /// <summary>Asks about unsaved changes and puts the normal preview back. False when the user chose to keep annotating.</summary>
        async Task<bool> LeaveAnnotatingAsync()
        {
            if (!_annotating) return true;
            if (!await InlineViewer.ResolveUnsavedChangesAsync(this)) return false;

            var path = _annotPath;
            try
            {
                var position = await InlineViewer.GetPageAsync();
                if (position.Page > 0 && File.Exists(path)) PdfPositions.Remember(path, position.Page, position.Total);
            }
            catch (Exception ex) { AppLog.Warn("Anotar en la vista previa: no se pudo guardar la página de lectura: " + ex.Message); }

            await ShowPreviewAgainAsync();
            return true;
        }

        async Task ShowPreviewAgainAsync()
        {
            _annotating = false;
            _annotPath = null;
            InlineViewer.Clear();
            InlineViewer.Visibility = Visibility.Collapsed;
            Preview.Visibility = Visibility.Visible;
            SetInlineButton(false);
            _lastPreview = null; // the file may have changed: show it again as it is now
            UpdatePreview();
            await Task.CompletedTask;
        }

        /// <summary>The selection moved while a PDF is open for annotation: only picking another single file ends it (asking about unsaved changes).</summary>
        async void SelectionChangedWhileAnnotating()
        {
            string selected = null;
            try { var sel = _list.SelectedPaths; if (sel.Count == 1) selected = sel[0]; } catch (Exception) { }
            if (selected == null || string.Equals(selected, _annotPath, StringComparison.OrdinalIgnoreCase) || !File.Exists(selected)) return;
            await LeaveAnnotatingAsync(); // on Cancel the viewer stays on its PDF
        }

        /// <summary>Runs <paramref name="proceed"/> once the PDF is settled; on Cancel the viewer stays and the tree goes back to its folder.</summary>
        async void LeaveAnnotatingThen(Action proceed)
        {
            var folder = _annotPath == null ? null : Path.GetDirectoryName(_annotPath);
            if (!await LeaveAnnotatingAsync())
            {
                if (folder != null && Directory.Exists(folder)) GoTo(folder);
                return;
            }
            proceed();
        }

        async void ExitAfterAnnotation()
        {
            if (await LeaveAnnotatingAsync()) ExitApp(true);
        }
    }
}
