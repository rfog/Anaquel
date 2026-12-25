using System.Collections.Generic;
using System.IO;
using System.Windows;

namespace Anaquel
{
    /// <summary>"Anotaciones de los PDF": the annotations of every PDF of a folder, the Inbox or all the bases in one searchable window.</summary>
    public partial class MainWindow
    {
        NotesWindow _notesWindow;

        void OpenNotesBrowser()
        {
            if (_notesWindow != null)
            {
                _notesWindow.Activate();
                if (_notesWindow.WindowState == WindowState.Minimized) _notesWindow.WindowState = WindowState.Normal;
                return;
            }

            _notesWindow = new NotesWindow(
                () => Directory.Exists(_current) ? _current : "",
                Roots,
                OpenPdfInAnnotator,
                path => { _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(path, path) }, false); },
                () => new List<string>(_config.NotesBases),
                chosen => { _config.NotesBases = chosen; _config.Save(); },
                () => _config.NotesSeenUntil,
                until => { _config.NotesSeenUntil = until; _config.Save(); })
            { Owner = this };
            _notesWindow.Closed += (_, __) => _notesWindow = null;
            _notesWindow.Show();
        }
    }
}
