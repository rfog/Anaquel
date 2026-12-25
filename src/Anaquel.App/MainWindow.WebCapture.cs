using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Feeds;

namespace Anaquel
{
    /// <summary>Save a web page as a clean PDF and/or Markdown note in the Inbox (the same article extraction the feeds use for "Artículo completo").</summary>
    public partial class MainWindow
    {
        WebCaptureWindow _webCapture;

        void OpenWebCapture()
        {
            if (_webCapture != null) { _webCapture.Activate(); return; }
            _webCapture = new WebCaptureWindow(CaptureWebAsync) { Owner = this };
            _webCapture.Closed += (_, __) => _webCapture = null;
            _webCapture.Show();
        }

        async Task<string> CaptureWebAsync(string url, bool pdf, bool markdown, IProgress<string> progress, CancellationToken ct)
        {
            AppLog.Info("Capturar web: " + url + (pdf ? " [PDF]" : "") + (markdown ? " [Markdown]" : ""));
            progress.Report("Descargando la página…");
            var article = await _feeds.FetchPageAsync(url, ct);
            var title = string.IsNullOrWhiteSpace(article.Title) ? new Uri(url).Host : article.Title.Trim();
            var entry = new FeedEntry(url, title, url, article.Published.HasValue ? new DateTimeOffset(article.Published.Value) : (DateTimeOffset?)null, article.Author, article.Html, article.SiteName ?? "Web");

            Directory.CreateDirectory(Config.InboxPath);
            var baseName = Anaquel.Search.FileNames.Sanitize(Anaquel.Feeds.ArticleHtmlBuilder.SuggestFileName(entry));
            // One name for both files, free for both
            var chosen = baseName;
            for (var n = 2; File.Exists(Path.Combine(Config.InboxPath, chosen + ".pdf")) || File.Exists(Path.Combine(Config.InboxPath, chosen + ".md")); n++) chosen = baseName + " (" + n + ")";

            var saved = new List<string>();
            if (pdf)
            {
                progress.Report("Creando el PDF…");
                var target = Path.Combine(Config.InboxPath, chosen + ".pdf");
                var profile = _feeds.CurrentProfile;
                var css = await _feeds.LoadCssAsync(profile, _cssOverride);
                await _feeds.Renderer.RenderAsync(ArticleHtmlBuilder.Build(entry, css), target, profile, url, ct);
                saved.Add(target);
            }
            if (markdown)
            {
                progress.Report("Creando el Markdown…");
                var target = Path.Combine(Config.InboxPath, chosen + ".md");
                var text = await Task.Run(() => MarkdownExport.FromArticle(article, url), ct);
                var staging = Path.Combine(Config.InboxPath, "~" + Guid.NewGuid().ToString("N") + ".tmp");
                try { File.WriteAllText(staging, text, new UTF8Encoding(false)); File.Move(staging, target); }
                finally { if (File.Exists(staging)) File.Delete(staging); }
                saved.Add(target);
            }

            foreach (var file in saved)
            {
                CacheMirror.Copy(_config.CacheFolder, file, false);
                AppLog.Info("Capturar web: guardado " + file);
            }
            _ = IndexAfterTransferAsync(saved.ConvertAll(f => new KeyValuePair<string, string>(f, f)), false);
            Status.Text = "Página guardada en el Inbox: " + chosen;
            return "Guardado en el Inbox: " + string.Join(", ", saved.ConvertAll(Path.GetFileName));
        }
    }
}
