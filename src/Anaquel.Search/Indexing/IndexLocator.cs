using System.Security.Cryptography;
using System.Text;

namespace Anaquel.Search.Indexing;

public static class IndexLocator
{
    /// <summary>
    /// Folder name plus a short hash of the base's identity: two bases called "Docs" in different places must not share an index.
    /// The identity is the portable form ({Cloud}/Docs) when there is one, so the same folder copied to another computer is found there;
    /// <paramref name="absolute"/> asks for the old name, made from the full local path, to migrate indexes created before.
    /// </summary>
    public static string GetIndexDirectory(string storageFolder, IndexDefinition definition, bool absolute = false)
    {
        var key = absolute || string.IsNullOrEmpty(definition.PortableId) ? definition.BaseRoot : definition.PortableId;
        using var sha = SHA1.Create();
        var hash = Compat.ToHex(sha.ComputeHash(Encoding.UTF8.GetBytes(key.ToUpperInvariant()))).Substring(0, 8);
        return Path.Combine(storageFolder, FileNames.Sanitize(definition.Name, 60) + "-" + hash);
    }
}
