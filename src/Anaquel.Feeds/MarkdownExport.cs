using System.Globalization;
using System.Text;

namespace Anaquel.Feeds;

/// <summary>A captured web page as a Markdown note: a small YAML header, the title and the article converted from its sanitized HTML.</summary>
#pragma warning disable CS0618 // the new ReverseMarkdown option groups are not needed for these three
public static class MarkdownExport
{
    public static string FromArticle(FetchedArticle article, string url)
    {
        var converter = new ReverseMarkdown.Converter(new ReverseMarkdown.Config
        {
            UnknownTags = ReverseMarkdown.Config.UnknownTagsOption.Bypass, // keep the text of tags it does not know
            GithubFlavored = true,
            RemoveComments = true,
            SmartHrefHandling = true,
        });
        var body = converter.Convert(article.Html ?? "").Trim();
        var title = string.IsNullOrWhiteSpace(article.Title) ? url : article.Title.Trim();

        var builder = new StringBuilder();
        builder.AppendLine("---");
        builder.AppendLine("titulo: \"" + title.Replace("\"", "'") + "\"");
        builder.AppendLine("url: " + url);
        if (!string.IsNullOrWhiteSpace(article.SiteName)) builder.AppendLine("fuente: " + article.SiteName.Trim());
        if (!string.IsNullOrWhiteSpace(article.Author)) builder.AppendLine("autor: " + article.Author.Trim());
        if (article.Published.HasValue) builder.AppendLine("publicado: " + article.Published.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        builder.AppendLine("capturado: " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        builder.AppendLine("---");
        builder.AppendLine();
        builder.AppendLine("# " + title);
        builder.AppendLine();
        builder.AppendLine(body);
        return builder.ToString();
    }
}
