using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Anaquel.Search;

namespace Anaquel
{
    /// <summary>«Unir los PDF seleccionados…» of the context menu: two or more PDFs become one new PDF in the Inbox (the sources are not touched); the result is related to each of them.</summary>
    public partial class MainWindow
    {
        async Task MergeSelectedPdfsAsync()
        {
            var pdfs = SelectedPdfs();
            if (pdfs.Count < 2) { Status.Text = "Selecciona dos o más PDF para unirlos."; return; }

            var chosen = MergePdfWindow.Ask(this, pdfs, Path.GetFileNameWithoutExtension(pdfs[0]) + " (unido)");
            if (chosen == null) return;

            Directory.CreateDirectory(Config.InboxPath);
            var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, Anaquel.Search.FileNames.Sanitize(chosen.Value.Name) + ".pdf"), false);
            Status.Text = "Uniendo " + chosen.Value.Paths.Count + " PDF…";
            try
            {
                var sources = chosen.Value.Paths;
                var pages = await Task.Run(() => PdfPages.Merge(sources, target));
                CacheMirror.Copy(_config.CacheFolder, target, false);
                foreach (var source in sources) DocRelations.Add(target, source, "unido");
                AppLog.Info("PDF unido: " + string.Join(" + ", sources.Select(Path.GetFileName)) + " → " + target + " (" + pages + " páginas)");
                Status.Text = "PDF unido en el Inbox: " + Path.GetFileName(target) + " (" + pages + " páginas).";
                _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(target, target) }, false);
                _ = _list.RefreshAsync();
            }
            catch (PdfPagesException ex) { Status.Text = ex.Message; System.Windows.MessageBox.Show(this, ex.Message, "Unir PDF", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning); }
            catch (Exception ex)
            {
                App.Log("MergePdfs", ex);
                Status.Text = "No se pudieron unir los PDF: " + ex.Message;
            }
        }
    }
}
