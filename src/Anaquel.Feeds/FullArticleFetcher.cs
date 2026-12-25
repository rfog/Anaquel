using System.Net.Http;
using Ganss.Xss;
using SmartReader;

namespace Anaquel.Feeds;

/// <summary>
/// Downloads the original page of a feed entry whose RSS only carries a summary, extracts the article body
/// (Readability algorithm, via SmartReader) and sanitizes it before it goes into the PDF or the preview.
/// </summary>
public sealed class FetchedArticle
{
    public string Title { get; set; }
    public string Author { get; set; }
    public DateTime? Published { get; set; }
    public string SiteName { get; set; }
    public string Html { get; set; }
}

public sealed class FullArticleFetcher
{
    const long MaxPageBytes = 10 * 1024 * 1024;

    readonly HttpClient _http;

    public FullArticleFetcher(HttpClient http) { _http = http; }

    /// <summary>Returns the sanitized article HTML. Throws <see cref="InvalidOperationException"/> when no article could be found.</summary>
    public async Task<string> FetchAsync(string url, CancellationToken ct = default) => (await FetchPageAsync(url, ct).ConfigureAwait(false)).Html;

    /// <summary>The article of a page with its title and byline (used to save a web page as a document).</summary>
    public async Task<FetchedArticle> FetchPageAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            throw new InvalidOperationException("La entrada no tiene una dirección web válida.");

        using (var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxPageBytes)
                throw new InvalidOperationException("La página es demasiado grande.");

            var html = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var article = new Reader(url, html).GetArticle();
            if (!article.IsReadable || string.IsNullOrWhiteSpace(article.Content))
                throw new InvalidOperationException("No se pudo extraer el artículo de la página (puede requerir inicio de sesión o JavaScript).");

            return new FetchedArticle
            {
                Title = article.Title,
                Author = article.Byline ?? article.Author,
                Published = article.PublicationDate,
                SiteName = article.SiteName,
                Html = Sanitize(article.Content, url),
            };
        }
    }

    /// <summary>
    /// Keeps the markup an article needs (text, lists, tables, images, links) and drops everything active:
    /// scripts, frames, forms, event handlers and non-http(s) URLs.
    /// </summary>
    public static string Sanitize(string html, string baseUrl)
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.Add("http");
        sanitizer.AllowedSchemes.Add("https");
        sanitizer.AllowedTags.Remove("form");
        sanitizer.AllowedTags.Remove("input");
        sanitizer.AllowedTags.Remove("button");
        return sanitizer.Sanitize(html, baseUrl);
    }
}
