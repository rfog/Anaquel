using System.Collections.Generic;
using System.IO;
using Anaquel.Search.Searching;

namespace Anaquel
{
    internal sealed class HitItem
    {
        public HitItem(SearchHit hit, IReadOnlyList<string> terms)
        {
            Name = hit.FileName;
            FullPath = hit.FullPath;
            Extension = hit.Extension;
            Snippet = hit.Snippet;
            Terms = terms;
            var folder = Path.GetDirectoryName(hit.RelativePath.Replace('/', Path.DirectorySeparatorChar)) ?? "";
            Location = folder.Length == 0 ? hit.IndexName : hit.IndexName + " › " + folder.Replace(Path.DirectorySeparatorChar, '›');
            // The index is only refreshed from its own window, so a result can point to a file that was moved or deleted since.
            Missing = !File.Exists(hit.FullPath);
        }

        public override string ToString() => Name;

        public string Name { get; }
        public string FullPath { get; }
        public string Extension { get; }
        public string Snippet { get; }
        public string Location { get; }
        public bool Missing { get; }
        public IReadOnlyList<string> Terms { get; }
        public double Opacity => Missing ? 0.45 : 1.0;
        public string Tooltip => Missing ? "Este fichero ya no está en esa ruta (el índice está desactualizado)." : FullPath;
    }
}
