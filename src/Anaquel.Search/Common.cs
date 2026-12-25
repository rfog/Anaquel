using System.Text;

namespace Anaquel.Search;

/// <summary>One searchable root (a "database" in Anaquel: a folder with its own index).</summary>
public sealed class IndexDefinition
{
    public string Name { get; set; } = "";
    public string BaseRoot { get; set; } = "";

    /// <summary>Machine-independent identity of the base ({Alias}/sub, or "{Inbox}"); names the index folder so a copied index is found on another computer. Empty = BaseRoot.</summary>
    public string PortableId { get; set; } = "";
    public List<string> IncludedFolders { get; set; } = new();
    public List<string> Extensions { get; set; } = new();
    public bool Recursive { get; set; } = true;
    public bool SkipCloudPlaceholders { get; set; } = true;

    /// <summary>
    /// Online-only files (cloud placeholders) are never removed from the index just because they are not on disk. With this on, one that is
    /// new or changed is downloaded (by reading it) and indexed; off, it is left out until it is available locally.
    /// </summary>
    public bool DownloadOnlineFiles { get; set; }

    /// <summary>
    /// A full pass first writes every new file by name only (no reading, so search by name works at once) and then fills in the content,
    /// newest and smallest first, saving as it goes: a huge or slow base (a cloud mount) becomes usable early and a pause loses nothing.
    /// </summary>
    public bool NamesFirst { get; set; }
}

public static class FileNames
{
    static readonly HashSet<char> Invalid = new(Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*"));

    public static string Sanitize(string name, int maxLength = 120)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var c in name.Trim())
        {
            builder.Append(Invalid.Contains(c) || char.IsControl(c) ? '_' : c);
        }

        var result = builder.ToString().Trim(' ', '.');
        if (result.Length > maxLength)
        {
            result = result.Substring(0, maxLength).TrimEnd(' ', '.');
        }

        return result.Length == 0 ? "untitled" : result;
    }
}

internal static class AtomicFile
{
    /// <summary>Temp file plus rename, so a sync client or a crash never sees a half-written file.</summary>
    public static void WriteAllText(string path, string content)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, "~" + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}

/// <summary>Replacements for APIs that only exist on modern .NET.</summary>
internal static class Compat
{
    public static string RelativePath(string root, string fullPath)
    {
        var r = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var f = Path.GetFullPath(fullPath);
        return f.StartsWith(r, StringComparison.OrdinalIgnoreCase) ? f.Substring(r.Length) : f;
    }

    public static string ToHex(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes) sb.Append(b.ToString("X2"));
        return sb.ToString();
    }

    public static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
    public static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

    public static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
}
