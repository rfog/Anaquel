using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MaterialDesignThemes.Wpf;

namespace Anaquel
{
    /// <summary>
    /// «Documentos relacionados» of the context menu: from a summary, a transcription, an OCR copy or a translation, «Ir al original»; from the original,
    /// each of the documents made from it (<see cref="DocRelations"/>). Shown only for a single selected file that takes part in a relation.
    /// </summary>
    public partial class MainWindow
    {
        void FillRelatedMenu(IList<FileEntry> entries)
        {
            _relatedItem.Items.Clear();
            _relatedItem.Visibility = System.Windows.Visibility.Collapsed;
            if (entries.Count != 1 || entries[0].IsFolder) return;

            var path = entries[0].FullPath;
            var origins = DocRelations.OriginsOf(path);
            var derivatives = DocRelations.DerivativesOf(path);
            if (origins.Count == 0 && derivatives.Count == 0) return;

            foreach (var origin in origins)
            {
                var target = origin.Key;
                var item = Entry(target == null ? "Original (" + origin.Value + "): ya no está" : "Ir al original (" + origin.Value + "): " + Path.GetFileName(target),
                    () => { var task = RevealFileAsync(target); }, PackIconKind.ArrowUpBoldCircleOutline);
                item.IsEnabled = target != null;
                _relatedItem.Items.Add(item);
            }
            if (origins.Count > 0 && derivatives.Count > 0) _relatedItem.Items.Add(new System.Windows.Controls.Separator());
            foreach (var derived in derivatives)
            {
                var target = derived.Key;
                _relatedItem.Items.Add(Entry("Derivado (" + derived.Value + "): " + Path.GetFileName(target), () => { var task = RevealFileAsync(target); }, PackIconKind.ArrowDownBoldCircleOutline));
            }
            _relatedItem.Visibility = System.Windows.Visibility.Visible;
        }
    }
}
