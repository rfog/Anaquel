using System.Text.Json;

namespace Anaquel.Search.Indexing;

/// <summary>Sidecar stored inside each index folder, so the app can show when it was updated without opening Lucene.</summary>
public sealed class IndexMetadata
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public int SchemaVersion { get; set; }
    public string Name { get; set; } = "";
    public string BaseRoot { get; set; } = "";
    public DateTimeOffset LastUpdatedUtc { get; set; }
    public int DocumentCount { get; set; }
    public string LastUpdatedOnMachine { get; set; }

    public static IndexMetadata TryLoad(string indexDirectory)
    {
        var path = System.IO.Path.Combine(indexDirectory, IndexSchema.MetaFileName);
        if (!File.Exists(path)) path = System.IO.Path.Combine(indexDirectory, IndexSchema.LegacyMetaFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try { return JsonSerializer.Deserialize<IndexMetadata>(File.ReadAllText(path), Options); }
        catch (JsonException) { return null; }
    }

    public void Save(string indexDirectory)
    {
        AtomicFile.WriteAllText(System.IO.Path.Combine(indexDirectory, IndexSchema.MetaFileName), JsonSerializer.Serialize(this, Options));
        var legacy = System.IO.Path.Combine(indexDirectory, IndexSchema.LegacyMetaFileName);
        if (File.Exists(legacy)) File.Delete(legacy);
    }
}
