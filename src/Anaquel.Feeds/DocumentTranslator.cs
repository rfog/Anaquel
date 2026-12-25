using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Anaquel.Ai;

namespace Anaquel.Feeds;

public enum DocumentKind { None, Html, Text, Markdown }

public sealed class DocumentTranslationOutcome
{
    /// <summary>The whole translated document in the same format as the original; null when nothing was translated (then <see cref="Status"/> says why).</summary>
    public string Text { get; set; }
    public string Language { get; set; }
    public string Provider { get; set; }
    public int Untranslated { get; set; }
    public string Status { get; set; }
}

/// <summary>A text file read with its encoding worked out: UTF-8 (with or without BOM), UTF-16 with BOM, or Latin-1 when the bytes are not UTF-8.</summary>
public sealed class TextFileContent
{
    public string Text { get; set; }
    public bool Bom { get; set; }
    /// <summary>"\r\n" or "\n": the line ending the file used, so the translation keeps it.</summary>
    public string NewLine { get; set; }
}

public static class TextFileIo
{
    public static TextFileContent Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        string text;
        var bom = false;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) { text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3); bom = true; }
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) { text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2); bom = true; }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) { text = Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2); bom = true; }
        else
        {
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { text = Encoding.GetEncoding("iso-8859-1").GetString(bytes); }
        }

        var crlf = Regex.Matches(text, "\r\n").Count;
        var lf = Regex.Matches(text, "\n").Count - crlf;
        return new TextFileContent { Text = text.Replace("\r\n", "\n"), Bom = bom, NewLine = crlf > lf ? "\r\n" : "\n" };
    }

    /// <summary>Always UTF-8 (a Latin-1 original would not hold every character a translation can bring), with the BOM the original had.</summary>
    public static void Write(string path, string text, bool bom, string newLine) =>
        File.WriteAllText(path, newLine == "\r\n" ? text.Replace("\n", "\r\n") : text, new UTF8Encoding(bom));
}

/// <summary>
/// Translates a whole document to Spanish keeping its format: HTML to HTML (every tag, image and link untouched), plain text to plain text and
/// Markdown to Markdown (headings, lists, quotes, tables, code and link addresses untouched). Only the prose goes to the model, as a numbered
/// list of segments (see <see cref="FeedTranslator.TranslateSegmentsAsync"/>), and the answers are put back in place.
/// </summary>
public static class DocumentTranslator
{
    const int MinChars = 80;

    public static DocumentKind KindOf(string extension)
    {
        switch ((extension ?? "").TrimStart('.').ToLowerInvariant())
        {
            case "html": case "htm": case "xhtml": return DocumentKind.Html;
            case "txt": case "log": return DocumentKind.Text;
            case "md": case "markdown": return DocumentKind.Markdown;
            default: return DocumentKind.None;
        }
    }

    public static async Task<DocumentTranslationOutcome> TranslateAsync(
        ILlmClient client, string model, string template, double temperature, DocumentKind kind, string text, CancellationToken ct,
        Action<string> progress = null, Action<string> log = null)
    {
        if (kind == DocumentKind.Html) return await TranslateHtmlAsync(client, model, template, temperature, text, ct, progress, log);

        var pieces = new List<Piece>();
        var segments = new List<string>();
        if (kind == DocumentKind.Markdown) SplitMarkdown(text, pieces, segments);
        else SplitText(text, pieces, segments);

        if (segments.Sum(s => s.Length) < MinChars) return new DocumentTranslationOutcome { Status = "Hay muy poco texto para traducir." };
        var run = await FeedTranslator.TranslateSegmentsAsync(client, model, template, temperature, segments, ct, progress, log);
        if (run.Translated == null) return new DocumentTranslationOutcome { Status = run.Failure, Language = run.Language };

        var untranslated = run.Untranslated;
        var rebuilt = new StringBuilder();
        foreach (var piece in pieces)
        {
            if (piece.Segment < 0) { rebuilt.Append(piece.Literal); }
            else
            {
                var answer = (run.Translated[piece.Segment] ?? "").Trim();
                var restored = answer.Length == 0 ? null : Restore(answer, piece.Tokens);
                if (restored == null && answer.Length > 0) { untranslated++; log?.Invoke("Traducción: un fragmento perdió sus marcas protegidas y se deja como estaba."); }
                rebuilt.Append(piece.Prefix).Append(restored ?? piece.Original).Append(piece.Suffix);
            }
            rebuilt.Append(piece.Eol);
        }

        var note = "Este documento ha sido traducido del " + run.Language.Trim().ToLowerInvariant() + " con " + run.Provider + ".";
        var body = rebuilt.ToString().TrimEnd('\n');
        body += kind == DocumentKind.Markdown ? "\n\n*" + note + "*\n" : "\n\n[" + note + "]\n";
        return new DocumentTranslationOutcome
        {
            Text = body, Language = run.Language, Provider = run.Provider, Untranslated = untranslated,
            Status = "Traducido del " + run.Language + " con " + run.Provider + "." + (untranslated > 0 ? " " + untranslated + " fragmento(s) se han quedado sin traducir." : ""),
        };
    }

    // ---------- HTML ----------

    static async Task<DocumentTranslationOutcome> TranslateHtmlAsync(
        ILlmClient client, string model, string template, double temperature, string html, CancellationToken ct, Action<string> progress, Action<string> log)
    {
        var document = HtmlTextSegments.ParseDocument(html);
        if (document.Segments.Sum(s => s.Length) < MinChars) return new DocumentTranslationOutcome { Status = "Hay muy poco texto para traducir." };
        var all = document.Segments.ToList();
        var run = await FeedTranslator.TranslateSegmentsAsync(client, model, template, temperature, all, ct, progress, log);
        if (run.Translated == null) return new DocumentTranslationOutcome { Status = run.Failure, Language = run.Language };

        for (var i = 0; i < all.Count; i++)
            if (!string.IsNullOrEmpty(run.Translated[i])) document.Replace(i, run.Translated[i]);

        document.SetLanguage("es");
        document.AppendToBody("<p class=\"dp-translation-note\"><em>Este documento ha sido traducido del " + WebUtility.HtmlEncode(run.Language.Trim().ToLowerInvariant()) +
                              " con " + WebUtility.HtmlEncode(run.Provider) + ".</em></p>");
        return new DocumentTranslationOutcome
        {
            Text = document.ToDocumentHtml(), Language = run.Language, Provider = run.Provider, Untranslated = run.Untranslated,
            Status = "Traducido del " + run.Language + " con " + run.Provider + "." + (run.Untranslated > 0 ? " " + run.Untranslated + " fragmento(s) se han quedado sin traducir." : ""),
        };
    }

    // ---------- shared pieces ----------

    sealed class Piece
    {
        public string Literal = "";
        public int Segment = -1;
        public string Prefix = "", Suffix = "", Original = "";
        public List<string> Tokens;
        public string Eol = "\n";
    }

    static bool HasLetters(string text) => Regex.Replace(text, "⟦\\d+⟧", "").Any(char.IsLetter);

    static void Literal(List<Piece> pieces, string text) => pieces.Add(new Piece { Literal = text });

    /// <summary>A stretch of prose: becomes a segment when it has words, a literal when it has none (numbers, rules, bare addresses).</summary>
    static void Prose(List<Piece> pieces, List<string> segments, string prefix, string core, string suffix, bool protect)
    {
        var tokens = new List<string>();
        var shown = protect ? Protect(core, tokens) : core;
        if (!HasLetters(shown)) { Literal(pieces, prefix + core + suffix); return; }
        pieces.Add(new Piece { Segment = segments.Count, Prefix = prefix, Suffix = suffix, Original = core, Tokens = tokens });
        segments.Add(shown);
    }

    // Markdown spans the model must not touch: they are swapped for numbered marks and put back after, and an answer that loses one is dropped
    static readonly Regex[] Protected =
    {
        new Regex(@"`+[^`\n]+`+", RegexOptions.Compiled),
        new Regex(@"!\[[^\]]*\]\([^)]*\)", RegexOptions.Compiled),
        new Regex(@"(?<=\])\([^)\s]*(?:\s+""[^""]*"")?\)", RegexOptions.Compiled),
        new Regex(@"<(?:https?://|mailto:)[^>\s]+>", RegexOptions.Compiled),
        new Regex(@"</?[A-Za-z][^>]*>", RegexOptions.Compiled),
        new Regex(@"https?://[^\s)\]>]+", RegexOptions.Compiled),
        new Regex(@"\[\^[^\]]+\]", RegexOptions.Compiled),
    };

    static string Protect(string text, List<string> tokens)
    {
        foreach (var pattern in Protected)
            text = pattern.Replace(text, m => { tokens.Add(m.Value); return "⟦" + (tokens.Count - 1) + "⟧"; });
        return text;
    }

    /// <summary>The translation with its protected spans back, or null when the model dropped or repeated one.</summary>
    static string Restore(string translated, List<string> tokens)
    {
        if (tokens == null || tokens.Count == 0) return translated;
        for (var i = 0; i < tokens.Count; i++)
        {
            var mark = "⟦" + i + "⟧";
            var first = translated.IndexOf(mark, StringComparison.Ordinal);
            if (first < 0 || translated.IndexOf(mark, first + mark.Length, StringComparison.Ordinal) >= 0) return null;
        }
        return Regex.Replace(translated, "⟦(\\d+)⟧", m => tokens[int.Parse(m.Groups[1].Value)]);
    }

    // ---------- plain text ----------

    static void SplitText(string text, List<Piece> pieces, List<string> segments)
    {
        var lines = text.Split('\n');
        var block = new List<string>();

        void Flush()
        {
            if (block.Count == 0) return;
            // A run of short lines is a list or verse: each line stays on its own. Long lines are a wrapped paragraph: one segment.
            var shortLines = block.Count > 1 && block.Max(l => l.Trim().Length) < 50;
            if (block.Count == 1 || shortLines)
            {
                foreach (var line in block) TextLine(pieces, segments, line, true);
            }
            else
            {
                var indent = block[0].Substring(0, block[0].Length - block[0].TrimStart().Length);
                var joined = string.Join(" ", block.Select(l => l.Trim()));
                Prose(pieces, segments, indent, joined, "", false);
                pieces[pieces.Count - 1].Eol = "\n";
            }
            block.Clear();
        }

        foreach (var line in lines)
        {
            if (line.Trim().Length == 0) { Flush(); Literal(pieces, line); }
            else block.Add(line);
        }
        Flush();
        if (pieces.Count > 0) pieces[pieces.Count - 1].Eol = "";
    }

    static void TextLine(List<Piece> pieces, List<string> segments, string line, bool eol)
    {
        var trimmed = line.Trim();
        var lead = line.Substring(0, line.Length - line.TrimStart().Length);
        var trail = line.Substring(line.TrimEnd().Length);
        Prose(pieces, segments, lead, trimmed, trail, false);
        pieces[pieces.Count - 1].Eol = eol ? "\n" : "";
    }

    // ---------- Markdown ----------

    static readonly Regex Fence = new Regex(@"^\s{0,3}(`{3,}|~{3,})", RegexOptions.Compiled);
    static readonly Regex Rule = new Regex(@"^\s{0,3}([-*_])(\s*\1){2,}\s*$", RegexOptions.Compiled);
    static readonly Regex Heading = new Regex(@"^(\s{0,3}#{1,6}[ \t]+)(.*?)([ \t]+#+[ \t]*)?$", RegexOptions.Compiled);
    static readonly Regex Setext = new Regex(@"^\s{0,3}(=+|-+)\s*$", RegexOptions.Compiled);
    static readonly Regex TableSeparator = new Regex(@"^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$", RegexOptions.Compiled);
    static readonly Regex TableRow = new Regex(@"^\s*\|.*\|\s*$", RegexOptions.Compiled);
    static readonly Regex HtmlBlock = new Regex(@"^\s{0,3}</?[A-Za-z][^>]*>", RegexOptions.Compiled);
    static readonly Regex Reference = new Regex(@"^\s{0,3}\[[^\]]+\]:\s", RegexOptions.Compiled);
    static readonly Regex Quote = new Regex(@"^(\s{0,3}(?:>\s?)+)(.*)$", RegexOptions.Compiled);
    static readonly Regex ListItem = new Regex(@"^(\s*(?:[-*+]|\d{1,9}[.)])[ \t]+(?:\[[ xX]\][ \t]+)?)(.*)$", RegexOptions.Compiled);

    static void SplitMarkdown(string text, List<Piece> pieces, List<string> segments)
    {
        var lines = text.Split('\n');
        var start = 0;

        // YAML front matter stays as it is
        if (lines.Length > 2 && lines[0].TrimEnd() == "---")
        {
            for (var i = 1; i < lines.Length; i++)
                if (lines[i].TrimEnd() == "---" || lines[i].TrimEnd() == "...") { for (var k = 0; k <= i; k++) Literal(pieces, lines[k]); start = i + 1; break; }
        }

        string fence = null;
        var openLines = new List<string>();
        string openPrefix = "";
        var previousBlank = true;
        var inList = false;

        void Close()
        {
            if (openLines.Count == 0) return;
            Prose(pieces, segments, openPrefix, string.Join(" ", openLines), "", true);
            openLines.Clear();
        }

        for (var i = start; i < lines.Length; i++)
        {
            var line = lines[i];

            if (fence != null)
            {
                Literal(pieces, line);
                var m = Fence.Match(line);
                if (m.Success && m.Groups[1].Value[0] == fence[0] && m.Groups[1].Value.Length >= fence.Length && line.Trim().Length == m.Groups[1].Value.Length) fence = null;
                continue;
            }

            if (line.Trim().Length == 0) { Close(); Literal(pieces, line); previousBlank = true; continue; }

            var fenceMatch = Fence.Match(line);
            if (fenceMatch.Success) { Close(); fence = fenceMatch.Groups[1].Value; Literal(pieces, line); previousBlank = false; continue; }

            var wasBlank = previousBlank;
            previousBlank = false;

            var indented = line.StartsWith("    ", StringComparison.Ordinal) || line.StartsWith("\t", StringComparison.Ordinal);
            if (indented && wasBlank && !inList) { Close(); Literal(pieces, line); continue; }

            if (Rule.IsMatch(line) || (Setext.IsMatch(line) && openLines.Count > 0 && openPrefix.Trim().Length == 0 && !ListItem.IsMatch(line)))
            {
                Close(); Literal(pieces, line); inList = false; continue;
            }

            var heading = Heading.Match(line);
            if (heading.Success)
            {
                Close(); inList = false;
                Prose(pieces, segments, heading.Groups[1].Value, heading.Groups[2].Value, heading.Groups[3].Value, true);
                continue;
            }

            if (Reference.IsMatch(line) || HtmlBlock.IsMatch(line)) { Close(); Literal(pieces, line); continue; }

            if (TableSeparator.IsMatch(line) && line.Contains("-") && line.Contains("|")) { Close(); Literal(pieces, line); continue; }
            if (TableRow.IsMatch(line)) { Close(); inList = false; TableRowPieces(pieces, segments, line); continue; }

            var quote = Quote.Match(line);
            if (quote.Success)
            {
                Close(); inList = false;
                Prose(pieces, segments, quote.Groups[1].Value, quote.Groups[2].Value, "", true);
                continue;
            }

            var item = ListItem.Match(line);
            if (item.Success)
            {
                Close(); inList = true;
                openPrefix = item.Groups[1].Value;
                openLines.Add(item.Groups[2].Value.Trim());
                if (EndsWithBreak(line)) Close();
                continue;
            }

            // A line of prose: it continues the open paragraph or item, or starts a paragraph
            if (openLines.Count == 0)
            {
                openPrefix = line.Substring(0, line.Length - line.TrimStart().Length);
                if (!inList || openPrefix.Length == 0) inList = false;
            }
            openLines.Add(line.Trim());
            if (EndsWithBreak(line)) Close();
        }
        Close();
        if (pieces.Count > 0) pieces[pieces.Count - 1].Eol = "";
    }

    /// <summary>A hard line break (two spaces or a backslash) must not be joined away.</summary>
    static bool EndsWithBreak(string line) => line.EndsWith("  ", StringComparison.Ordinal) || line.EndsWith("\\", StringComparison.Ordinal);

    static void TableRowPieces(List<Piece> pieces, List<string> segments, string line)
    {
        // The cells go one by one; the bars and the spaces around them stay
        var cells = line.Split('|');
        for (var i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            var core = cell.Trim();
            var lead = cell.Substring(0, cell.Length - cell.TrimStart().Length);
            var trail = cell.Substring(cell.TrimEnd().Length);
            if (core.Length == 0) Literal(pieces, cell + (i < cells.Length - 1 ? "|" : ""));
            else Prose(pieces, segments, lead, core, trail + (i < cells.Length - 1 ? "|" : ""), true);
            pieces[pieces.Count - 1].Eol = "";
        }
        pieces[pieces.Count - 1].Eol = "\n";
    }
}
