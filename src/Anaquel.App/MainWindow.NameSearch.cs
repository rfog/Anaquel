using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace Anaquel
{
    /// <summary>Ctrl+Shift+F: find files by name across all the bases; closing the window selects the chosen file in the main window.</summary>
    public partial class MainWindow
    {
        NameSearchWindow _nameSearch;

        void InitNameSearch()
        {
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.F && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { OpenNameSearch(); e.Handled = true; }
            };
        }

        void OpenNameSearch()
        {
            if (_nameSearch != null) { _nameSearch.Activate(); return; }
            _nameSearch = new NameSearchWindow(_config, _index) { Owner = this };
            _nameSearch.Closed += async (_, __) =>
            {
                var chosen = _nameSearch?.ChosenPath;
                _nameSearch = null;
                if (!string.IsNullOrEmpty(chosen)) await RevealFileAsync(chosen);
            };
            _nameSearch.Show();
        }

        /// <summary>Opens the folder of the file in the main window and selects it in the list.</summary>
        async Task RevealFileAsync(string path)
        {
            var folder = Path.GetDirectoryName(path);
            if (folder == null || !Directory.Exists(folder)) { Status.Text = "La carpeta ya no existe: " + folder; return; }
            GoTo(folder);

            // The folder is read a moment after navigating: wait until the file is in it, then select it
            for (var attempt = 0; attempt < 40; attempt++)
            {
                await Task.Delay(150);
                if (_list.SelectPath(path)) { _list.FocusList(); return; }
            }
            Status.Text = "Carpeta abierta; el fichero no aparece en la lista: " + Path.GetFileName(path);
        }
    }
}