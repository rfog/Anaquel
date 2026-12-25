namespace Anaquel.Feeds;

/// <summary>Page geometry and style for printing an article. Millimetres are converted to inches at the WebView2 boundary.</summary>
public sealed class PdfProfile
{
    public string Name { get; set; } = "";

    /// <summary>File name inside the css folder (e.g. "default.css").</summary>
    public string CssFile { get; set; } = "default.css";

    public double PageWidthMm { get; set; } = 210;
    public double PageHeightMm { get; set; } = 297;
    public double MarginTopMm { get; set; } = 15;
    public double MarginBottomMm { get; set; } = 15;
    public double MarginLeftMm { get; set; } = 15;
    public double MarginRightMm { get; set; } = 15;
    public double Scale { get; set; } = 1.0;
    public bool PrintBackgrounds { get; set; } = true;

    /// <summary>Header with the article URL and footer with creation date and "n de total". Needs top/bottom margins of about 10 mm or more.</summary>
    public bool ShowHeaderFooter { get; set; } = true;

    public static List<PdfProfile> Defaults() => new List<PdfProfile>
    {
        new PdfProfile { Name = "A4", CssFile = "default.css" },
        new PdfProfile
        {
            Name = "A5 lectura", CssFile = "reader.css", PageWidthMm = 148, PageHeightMm = 210,
            MarginTopMm = 12, MarginBottomMm = 12, MarginLeftMm = 12, MarginRightMm = 12, PrintBackgrounds = false,
        },
    };
}
