using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace Anaquel.Feeds;

/// <summary>
/// The visible text of an HTML fragment as a list of segments that can be translated one by one and put back. Only text
/// nodes are touched, so every tag, attribute, image and link of the original survives exactly as it was.
/// </summary>
public sealed class HtmlTextSegments
{
    // Text that is not prose: code, scripts, styles. Translating it would break it.
    static readonly HashSet<string> Skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "noscript", "pre", "code", "kbd", "samp", "textarea", "svg", "math",
    };

    static readonly Regex Whitespace = new Regex(@"\s+", RegexOptions.Compiled);

    readonly IHtmlDocument _document;
    readonly List<(IText Node, string Lead, string Trail)> _nodes = new List<(IText, string, string)>();

    HtmlTextSegments(IHtmlDocument document, List<string> segments)
    {
        _document = document;
        Segments = segments;
    }

    /// <summary>The translatable texts, trimmed and with runs of whitespace collapsed, in document order.</summary>
    public IReadOnlyList<string> Segments { get; }

    /// <summary>A whole HTML document (head included, so its title is translated too), not a fragment.</summary>
    public static HtmlTextSegments ParseDocument(string html)
    {
        var document = new HtmlParser().ParseDocument(html);
        var segments = new List<string>();
        var result = new HtmlTextSegments(document, segments);
        if (document.Head != null) Walk(document.Head, result, segments);
        Walk(document.Body, result, segments);
        return result;
    }

    public static HtmlTextSegments Parse(string htmlFragment)
    {
        var document = new HtmlParser().ParseDocument("<!DOCTYPE html><html><body>" + htmlFragment + "</body></html>");
        var segments = new List<string>();
        var result = new HtmlTextSegments(document, segments);
        Walk(document.Body, result, segments);
        return result;
    }

    static void Walk(INode parent, HtmlTextSegments result, List<string> segments)
    {
        foreach (var child in parent.ChildNodes.ToList())
        {
            if (child is IText text)
            {
                var data = text.Data;
                var trimmed = data.Trim();

                // Whitespace between tags, and things like "—" or "2026", have nothing to translate.
                if (trimmed.Length == 0 || !trimmed.Any(char.IsLetter)) continue;

                var lead = data.Substring(0, data.Length - data.TrimStart().Length);
                var trail = data.Substring(data.TrimEnd().Length);
                result._nodes.Add((text, lead, trail));
                segments.Add(Whitespace.Replace(trimmed, " "));
            }
            else if (child is IElement element && !Skipped.Contains(element.LocalName))
            {
                Walk(element, result, segments);
            }
        }
    }

    /// <summary>Puts the translation of segment <paramref name="index"/> in place of the original text.</summary>
    public void Replace(int index, string translated)
    {
        var (node, lead, trail) = _nodes[index];
        node.Data = lead + translated.Trim() + trail;
    }

    public string ToHtml() => _document.Body.InnerHtml;

    /// <summary>The whole document, doctype included, declared as UTF-8 (it is written that way whatever it was before).</summary>
    public string ToDocumentHtml()
    {
        foreach (var meta in _document.QuerySelectorAll("meta"))
        {
            if (meta.HasAttribute("charset")) meta.SetAttribute("charset", "utf-8");
            else if (string.Equals(meta.GetAttribute("http-equiv"), "content-type", StringComparison.OrdinalIgnoreCase)) meta.SetAttribute("content", "text/html; charset=utf-8");
        }
        return "<!DOCTYPE html>\n" + _document.DocumentElement.OuterHtml;
    }

    public void SetLanguage(string language)
    {
        var root = _document.DocumentElement;
        if (root == null) return;
        root.SetAttribute("lang", language);
        if (root.HasAttribute("xml:lang")) root.SetAttribute("xml:lang", language);
    }

    public void AppendToBody(string fragment)
    {
        var holder = _document.CreateElement("div");
        holder.InnerHtml = fragment;
        foreach (var child in holder.ChildNodes.ToList()) _document.Body.AppendChild(child);
    }
}
