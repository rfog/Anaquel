namespace Anaquel.Search.Extraction;

/// <summary>Text recognition for documents that have no text layer (scanned PDFs); implemented by the app, used while indexing.</summary>
public interface IOcrProvider
{
    /// <summary>The recognised text of a file, from the cache or by running OCR now (when it is enabled), or null when none is available.</summary>
    string? GetText(string path);

    /// <summary>True when <see cref="GetText"/> would give text that an earlier pass did not have: cached already, or OCR is on and never tried.</summary>
    bool CanProvide(string path);
}

public static class ExtractionServices
{
    public static IOcrProvider? Ocr { get; set; }
}
