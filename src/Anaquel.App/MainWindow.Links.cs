using System;
using System.IO;
using System.Linq;
using System.Windows;

namespace Anaquel
{
    /// <summary>
    /// Document links (<see cref="DocLinks"/>): «Copiar enlace» in the context menu, and opening a link that comes from a note (Markdown preview) or from
    /// another program (the running Anaquel is woken up with the link in a small file).
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>The link of the selected document, plain or as a Markdown link ready to paste into a note.</summary>
        void CopyDocumentLink(bool markdown)
        {
            var path = SelectedPaths().FirstOrDefault(p => File.Exists(p) || Directory.Exists(p));
            if (path == null) return;
            var url = DocLinks.Url(path);
            if (url == null) { Status.Text = "No se pudo crear el enlace de «" + Path.GetFileName(path) + "»."; return; }
            try
            {
                Clipboard.SetText(markdown ? "[" + Path.GetFileNameWithoutExtension(path) + "](" + url + ")" : url);
                Status.Text = "Enlace copiado: " + url;
            }
            catch (System.Runtime.InteropServices.ExternalException ex) { Status.Text = "No se pudo copiar al portapapeles: " + ex.Message; }
        }

        /// <summary>Opens the document a link points to: a PDF with a page goes to that page in the annotator, anything else is shown in its folder.</summary>
        public void OpenLink(string url)
        {
            string id;
            int page;
            if (!DocLinks.TryParse(url, out id, out page)) { Status.Text = "Enlace no válido: " + url; return; }
            var path = DocRelations.PathOfId(id);
            if (path == null)
            {
                Status.Text = "El documento enlazado no está en este equipo (se ha borrado, o su carpeta no está configurada aquí).";
                AppLog.Info("Enlace sin destino: " + url);
                return;
            }

            AppLog.Info("Enlace abierto: " + url + " → " + path);
            if (page > 0 && string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) OpenPdfInAnnotator(path, page);
            else { var task = RevealFileAsync(path); }
        }

        /// <summary>A second launch left its link in a file before waking this instance.</summary>
        public void OpenPendingLink()
        {
            string link = null;
            try
            {
                if (File.Exists(SingleInstance.LinkFile))
                {
                    link = File.ReadAllText(SingleInstance.LinkFile).Trim();
                    File.Delete(SingleInstance.LinkFile);
                }
            }
            catch (IOException ex) { AppLog.Warn("Enlace pendiente: " + ex.Message); }
            if (DocLinks.IsLink(link)) OpenLink(link);
        }
    }
}
