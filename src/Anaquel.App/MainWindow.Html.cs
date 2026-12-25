using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Anaquel
{
    /// <summary>
    /// .html/.htm files of the folder view are shown as web pages (links, images, their own style) instead of the plain text the index holds.
    /// The page is third-party content: a copy is shown with a policy that forbids scripts, and with a base pointing to the original folder so
    /// relative images and style sheets still load. Links open in the system browser (HookPreviewNavigation).
    /// </summary>
    public partial class MainWindow
    {
        const long MaxHtmlPreviewBytes = 20L * 1024 * 1024;

        const string HtmlPreviewPolicy = "default-src 'none'; img-src * data: blob:; style-src * 'unsafe-inline'; font-src * data:; media-src *";

        static bool IsHtmlFile(string file)
        {
            var ext = Path.GetExtension(file);
            return string.Equals(ext, ".html", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".htm", StringComparison.OrdinalIgnoreCase);
        }

        async void ShowHtmlPreview(string file)
        {
            var token = _previewToken = Guid.NewGuid().ToString();
            try
            {
                var page = await Task.Run(() =>
                {
                    if (new FileInfo(file).Length > MaxHtmlPreviewBytes) return null;
                    var html = DecodeText(File.ReadAllBytes(file), out _, out _);
                    var folder = Path.Combine(Config.Dir, "temp");
                    Directory.CreateDirectory(folder);
                    var path = Path.Combine(folder, "preview-" + Guid.NewGuid().ToString("N") + ".html");
                    File.WriteAllText(path, WithPreviewPolicy(html, file), new UTF8Encoding(false));
                    return path;
                });
                if (token != _previewToken || file != _lastPreview) return;
                if (page == null) Preview.CoreWebView2.NavigateToString(Message("Fichero demasiado grande para la vista previa."));
                else Preview.CoreWebView2.Navigate(new Uri(page).AbsoluteUri);
            }
            catch (Exception ex)
            {
                App.Log("ShowHtmlPreview " + file, ex);
                if (token == _previewToken) Preview.CoreWebView2.NavigateToString(Message("No se pudo leer el documento: " + ex.Message));
            }
        }

        /// <summary>The page with a UTF-8 declaration, the no-scripts policy and (when it has none of its own) a base for relative addresses, all before anything else in the head.</summary>
        static string WithPreviewPolicy(string html, string file)
        {
            var folder = Path.GetDirectoryName(file).TrimEnd('\\', '/') + "\\";
            var inject = "<meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"" + HtmlPreviewPolicy + "\">";
            if (!Regex.IsMatch(html, "<base\\s", RegexOptions.IgnoreCase))
                inject += "<base href=\"" + new Uri(folder).AbsoluteUri + "\">";

            var head = Regex.Match(html, "<head[^>]*>", RegexOptions.IgnoreCase);
            if (head.Success) return html.Insert(head.Index + head.Length, inject);
            var root = Regex.Match(html, "<html[^>]*>", RegexOptions.IgnoreCase);
            if (root.Success) return html.Insert(root.Index + root.Length, "<head>" + inject + "</head>");
            return "<head>" + inject + "</head>" + html;
        }
    }
}
