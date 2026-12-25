using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Anaquel.Feeds;

namespace Anaquel
{
    /// <summary>"Favorito": a copy of the open article as an HTML page in the Inbox, with the style it has in the preview, so it can be filed and found like any document.</summary>
    public partial class MainWindow
    {
        async Task SaveFeedFavoriteAsync()
        {
            var item = SelectedFeedItem;
            if (item == null) return;

            FeedFavorite.IsEnabled = false;
            try
            {
                var entry = item.ForRender; // the translated or full article when there is one
                var css = await _feeds.LoadCssAsync(_feeds.CurrentProfile, _cssOverride);
                var html = ArticleHtmlBuilder.Build(entry, css);

                Directory.CreateDirectory(Config.InboxPath);
                var name = Anaquel.Search.FileNames.Sanitize(ArticleHtmlBuilder.SuggestFileName(entry)) + ".html";
                var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, name), false);

                // Temp file + rename, like every file the app drops into synced folders
                var temp = Path.Combine(Config.Dir, "temp");
                Directory.CreateDirectory(temp);
                var staging = Path.Combine(temp, "~" + Guid.NewGuid().ToString("N") + ".html");
                await Task.Run(() => File.WriteAllText(staging, html, new UTF8Encoding(false)));
                File.Move(staging, target);
                CacheMirror.Copy(_config.CacheFolder, target, false);

                AppLog.Info("Favorito de feed «" + entry.Title + "»: " + target);
                FeedStatus.Text = "Favorito guardado en el Inbox: " + Path.GetFileName(target);
                _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(target, target) }, false);
            }
            catch (Exception ex)
            {
                App.Log("FeedFavorite", ex);
                FeedStatus.Text = "No se pudo guardar el favorito: " + ex.Message;
            }
            finally { FeedFavorite.IsEnabled = SelectedFeedItem != null; }
        }
    }
}