using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace Anaquel
{
    /// <summary>The «Girar o extraer páginas» button: the thumbnails window for the selected PDF (see PdfPagesWindow).</summary>
    public partial class MainWindow
    {
        readonly Dictionary<string, PdfPagesWindow> _pagesWindows = new Dictionary<string, PdfPagesWindow>(StringComparer.OrdinalIgnoreCase);

        void OpenPdfPages()
        {
            var selected = SelectedPaths().Where(File.Exists).ToList();
            var pdf = selected.FirstOrDefault(p => string.Equals(Path.GetExtension(p), ".pdf", StringComparison.OrdinalIgnoreCase));
            if (pdf == null)
            {
                Status.Text = selected.Count == 0 ? "Selecciona primero un PDF." : "Lo seleccionado no es un PDF.";
                return;
            }

            if (_pagesWindows.TryGetValue(pdf, out var open)) { open.Activate(); if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal; return; }

            // The annotation window keeps the file and its unsaved marks: rewriting the PDF under it would lose them
            if (_pdfWindows.TryGetValue(pdf, out var annotating))
            {
                annotating.Activate();
                Status.Text = "«" + Path.GetFileName(pdf) + "» está abierto para anotar: ciérralo (guardando o descartando) antes de girar o extraer páginas.";
                return;
            }

            var window = new PdfPagesWindow(pdf, OnPdfSaved) { Owner = this };
            _pagesWindows[pdf] = window;
            window.Closed += (_, __) => _pagesWindows.Remove(pdf);
            window.Show();
        }
    }
}
