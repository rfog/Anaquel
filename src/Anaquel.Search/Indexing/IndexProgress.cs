namespace Anaquel.Search.Indexing;

public sealed record IndexProgress(string Phase, int Processed, int Total, string? CurrentFile);

public sealed class IndexUpdateResult
{
    // Public fields rather than properties: the indexer updates them with Interlocked from parallel workers.
    public int Added;
    public int Updated;
    public int MetadataOnly;
    public int Unchanged;
    public int Removed;
    public int Ocr;

    /// <summary>Online-only files left as they were in the index (not downloaded).</summary>
    public int OnlineKept;

    /// <summary>Files written by name only in the first phase of a names-first pass (their content follows).</summary>
    public int NameOnly;

    /// <summary>Online-only files that were new or changed and had to be downloaded to be indexed.</summary>
    public int OnlineDownloaded;
    public List<string> Failures { get; } = new();

    /// <summary>Files indexed without problem but without any text (a scanned PDF, an empty document): they are found by name only.</summary>
    public List<string> Warnings { get; } = new();
    public TimeSpan Elapsed { get; set; }

    public override string ToString() =>
        $"Nuevos {Added}, actualizados {Updated}, solo fecha {MetadataOnly}, sin cambios {Unchanged}, " +
        $"eliminados {Removed}, sin texto {Warnings.Count}, por OCR {Ocr}, errores {Failures.Count}" +
        (NameOnly > 0 ? $", nombres primero {NameOnly}" : "") + (OnlineKept + OnlineDownloaded > 0 ? $", solo en la nube {OnlineKept} (conservados), descargados {OnlineDownloaded}" : "") + $" ({Elapsed:mm\\:ss})";
}
