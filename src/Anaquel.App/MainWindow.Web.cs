using System;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Anaquel
{
    /// <summary>The read-only web interface for phones and tablets (Configuración › Web).</summary>
    public partial class MainWindow
    {
        WebServerManager _web;

        void InitWeb()
        {
            _web = new WebServerManager(() => new WebBackend(_config, _index, _secrets, CaptureForWebAsync, WebReceived, this),
                (title, text) => _tray?.ShowBalloonTip(6000, title, text, ToolTipIcon.Warning));
            Closed += (_, __) => _web.Dispose();
            _web.Apply();
            // Anaquel can run for weeks: the HTTPS certificate is checked again (renewed before it ends, or for a new address) without a restart
            var check = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(12) };
            check.Tick += (_, __) => _web.Apply();
            check.Start();
        }

        /// <summary>A page sent from the browser extension: captured on the interface thread, where the renderer lives.</summary>
        System.Threading.Tasks.Task<string> CaptureForWebAsync(string url, bool pdf, bool markdown) =>
            Dispatcher.InvokeAsync(() => CaptureWebAsync(url, pdf, markdown, new Progress<string>(_ => { }), System.Threading.CancellationToken.None)).Task.Unwrap();

        /// <summary>Something arrived in the Inbox through the web interface (a phone, the extension): the cache, the index and the status line follow.</summary>
        void WebReceived(string path, string how)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                CacheMirror.Copy(_config.CacheFolder, path, false);
                _ = IndexAfterTransferAsync(new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>> { new System.Collections.Generic.KeyValuePair<string, string>(path, path) }, false);
                Status.Text = how + ": " + System.IO.Path.GetFileName(path);
                AppLog.Info(how + ": " + path);
            }));
        }
    }
}