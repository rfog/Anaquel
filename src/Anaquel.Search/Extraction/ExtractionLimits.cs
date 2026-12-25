namespace Anaquel.Search.Extraction;

/// <summary>
/// Size limits of the extractors and the highlighter, set by the app from its settings. A value of 0 means "no limit" (the
/// real ceiling is then what .NET can hold: about 2 GB for a byte array and a billion characters for a string).
/// </summary>
public static class ExtractionLimits
{
    private const long Mb = 1024L * 1024;

    /// <summary>Plain text, HTML and RTF files, in MB.</summary>
    public static long TextMb { get; set; } = 500;

    /// <summary>One XML part of an Office or OpenDocument file, in MB.</summary>
    public static long XmlPartMb { get; set; } = 100;

    /// <summary>One chapter of an EPUB, in MB.</summary>
    public static long EpubChapterMb { get; set; } = 20;

    /// <summary>One entry of a zip, in MB.</summary>
    public static long ZipEntryMb { get; set; } = 2048;

    /// <summary>Everything read from one zip, in MB.</summary>
    public static long ZipTotalMb { get; set; } = 10240;

    /// <summary>Text taken from one zip, in millions of characters.</summary>
    public static long ZipCharsM { get; set; } = 50;

    /// <summary>Characters of a document the result highlighter analyses (beyond it, no snippets), in millions.</summary>
    public static long HighlightCharsM { get; set; } = 2;

    /// <summary>Characters shown in the text preview, in millions.</summary>
    public static long PreviewCharsM { get; set; } = 2;

    /// <summary>Extra extensions (with the dot) read as plain text.</summary>
    public static IReadOnlyList<string> ExtraTextExtensions { get; set; } = new List<string>();

    private static long Bytes(long mb) => mb <= 0 ? long.MaxValue : mb * Mb;

    private static int Chars(long millions) => millions <= 0 || millions >= 2000 ? int.MaxValue : (int)(millions * 1_000_000);

    public static long TextBytes => Bytes(TextMb);
    public static long XmlPartBytes => Bytes(XmlPartMb);
    public static long EpubChapterBytes => Bytes(EpubChapterMb);
    public static long ZipEntryBytes => Bytes(ZipEntryMb);
    public static long ZipTotalBytes => Bytes(ZipTotalMb);
    public static int ZipChars => Chars(ZipCharsM);
    public static int HighlightChars => Chars(HighlightCharsM);
    public static int PreviewChars => Chars(PreviewCharsM);
}
