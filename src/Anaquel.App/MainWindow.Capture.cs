using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace Anaquel
{
    /// <summary>Global shortcuts that save something to the Inbox without opening the window.</summary>
    public partial class MainWindow
    {
        bool _capturing;

        async System.Threading.Tasks.Task QuickCaptureAsync()
        {
            if (_capturing) return;
            _capturing = true;
            try
            {
                var (path, message) = await QuickCapture.CaptureAsync(_config);
                Announce(path, message);
            }
            catch (Exception ex) { App.Log("QuickCapture", ex); Announce(null, "No se pudo capturar: " + ex.Message); }
            finally { _capturing = false; }
        }

        void QuickScreenshot()
        {
            if (_capturing) return;
            _capturing = true;
            try
            {
                var (path, message) = QuickCapture.CaptureScreenRegion(_config);
                Announce(path, message);
            }
            catch (Exception ex) { App.Log("QuickScreenshot", ex); Announce(null, "No se pudo capturar la pantalla: " + ex.Message); }
            finally { _capturing = false; }
        }

        /// <summary>Tells where the capture went (the window may be hidden) and brings the new file into the index.</summary>
        void Announce(string path, string message)
        {
            _tray.ShowBalloonTip(3000, path == null ? "Captura" : "Captura guardada", message, path == null ? ToolTipIcon.Warning : ToolTipIcon.Info);
            if (IsVisible) Status.Text = message;
            if (path != null) _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(path, path) }, false);
        }
    }
}