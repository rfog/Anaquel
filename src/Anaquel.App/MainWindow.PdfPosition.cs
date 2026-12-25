using System;
using System.IO;
using System.Threading.Tasks;

namespace Anaquel
{
    /// <summary>
    /// The PDFs of the Inbox open in pdf.js (not in the browser's own viewer, which cannot be asked where it is) so the page being read is known:
    /// leaving the PDF stores it (<see cref="PdfPositions"/>) and the next time it opens there. Elsewhere the browser viewer is still used.
    /// </summary>
    public partial class MainWindow
    {
        string _positionPdf;   // the Inbox PDF in the preview whose page is being followed (null = none)
        string _positionToken; // identifies its document in the messages of the page
        int _positionPage, _positionTotal;

        /// <summary>Shows an Inbox PDF in pdf.js at the page where the reading stopped. False when it cannot (too large): the caller uses the browser viewer.</summary>
        async Task<bool> ShowInboxPdfAsync(string file, string token)
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > MaxPdfInViewerBytes) return false;

            if (_previewServer == null)
            {
                _previewServer = new LocalContentServer(await WebEnvironment.GetAsync(), Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pdfjs"));
                _previewServer.Attach(Preview.CoreWebView2);
            }
            var bytes = await Task.Run(() => File.ReadAllBytes(file)); // in memory: the file stays free for the sync client
            if (token != _previewToken || file != _lastPreview) return true; // another file was chosen meanwhile

            var viewerToken = Guid.NewGuid().ToString("N");
            _positionPdf = file;
            _positionToken = viewerToken;
            _positionPage = _positionTotal = 0;
            SetMatchMode(MatchMode.None);
            _previewServer.SetDocument(bytes);
            Preview.CoreWebView2.Navigate(LocalContentServer.BuildViewerUrl(null, PdfPositions.PageFor(file), viewerToken));
            return true;
        }

        /// <summary>Opens the Inbox PDF in pdf.js; if that is not possible, in the browser's own viewer as before.</summary>
        async void ShowInboxPdf(string file)
        {
            var token = _previewToken = Guid.NewGuid().ToString();
            var shown = false;
            try { shown = await ShowInboxPdfAsync(file, token); }
            catch (Exception ex) { App.Log("ShowInboxPdf " + file, ex); }
            if (!shown && token == _previewToken && file == _lastPreview)
                Preview.CoreWebView2.Navigate(new Uri(file).AbsoluteUri);
        }

        /// <summary>The page message of pdf.js: «pdfpage:N/total/token». Messages of another document are ignored.</summary>
        bool HandlePageMessage(string message)
        {
            if (message == null || !message.StartsWith("pdfpage:")) return false;
            var parts = message.Substring("pdfpage:".Length).Split('/');
            int page, total;
            if (_positionPdf != null && parts.Length == 3 && parts[2] == _positionToken && int.TryParse(parts[0], out page) && int.TryParse(parts[1], out total) && page > 0)
            {
                _positionPage = page;
                _positionTotal = total;
            }
            return true;
        }

        /// <summary>Called when the preview leaves the PDF (another file, search results, a feed, closing the window): the page is stored for next time.</summary>
        void FlushPdfPosition()
        {
            FlushMarkdownPosition();
            var file = _positionPdf;
            if (file == null) return;
            _positionPdf = null;
            if (_positionPage > 0 && _positionTotal > 0 && File.Exists(file)) PdfPositions.Remember(file, _positionPage, _positionTotal);
        }
    }
}
