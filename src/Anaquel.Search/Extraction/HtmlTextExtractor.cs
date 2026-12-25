using System.Net;
using System.Text.RegularExpressions;

namespace Anaquel.Search.Extraction;

public sealed class HtmlTextExtractor : ITextExtractor
{
    // Script and style bodies are code, not content; left in they would pollute every search with identifiers.
    static readonly Regex NonContent = new(@"<(script|style)\b.*?</\1\s*>|<!--.*?-->", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex BlockBreak = new(@"</?(p|div|br|li|tr|h[1-6]|section|article|table)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Tag = new(@"<[^>]*>", RegexOptions.Singleline | RegexOptions.Compiled);

    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".html", ".htm", ".xhtml" };

    public string Extract(Stream stream, string fileName) => StripTags(TextDecoding.ReadStreamSmart(stream));

    public static string StripTags(string html)
    {
        var text = NonContent.Replace(html, " ");
        text = BlockBreak.Replace(text, "\n");
        text = Tag.Replace(text, " ");
        return WebUtility.HtmlDecode(text);
    }
}
